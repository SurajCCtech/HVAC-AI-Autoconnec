using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace HVACAutoConnect
{
    // Service responsible for collecting HVAC elements and creating simplified duct connections
    // between VAV units and diffusers. This class contains helper methods to locate family
    // connectors, choose the best connector for connections, and to create simple duct runs.
    internal class HvacConnectionService
    {
        // Collect VAV (Variable Air Volume) units from the document. Filters mechanical equipment
        // families by family name to find likely VAV/terminal unit families.
        public List<FamilyInstance> CollectVAVUnits(Document doc)
        {
            var vavUnits = new List<FamilyInstance>();
            var collector = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_MechanicalEquipment)
                .WhereElementIsNotElementType();

            foreach (Element equip in collector)
            {
                FamilyInstance fi = equip as FamilyInstance;
                if (fi != null)
                {
                    string familyName = fi.Symbol.FamilyName.ToLower();
                    // Check common naming conventions for VAV units
                    if (familyName.Contains("vav") || familyName.Contains("terminal unit"))
                    {
                        vavUnits.Add(fi);
                    }
                }
            }
            return vavUnits;
        }

        // Collect supply and return air terminals (diffusers). Categorizes terminals by
        // family or type name containing 'supply' or 'return'. If ambiguous, defaults to supply.
        public void CollectAirTerminals(Document doc, List<FamilyInstance> supplyDiffusers, List<FamilyInstance> returnDiffusers)
        {
            var collector = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_DuctTerminal)
                .WhereElementIsNotElementType();

            foreach (Element terminal in collector)
            {
                FamilyInstance fi = terminal as FamilyInstance;
                if (fi != null)
                {
                    string familyName = fi.Symbol.FamilyName.ToLower();
                    string typeName = fi.Symbol.Name.ToLower();

                    if (familyName.Contains("supply") || typeName.Contains("supply"))
                    {
                        supplyDiffusers.Add(fi);
                    }
                    else if (familyName.Contains("return") || typeName.Contains("return"))
                    {
                        returnDiffusers.Add(fi);
                    }
                    else
                    {
                        // When unclear, conservatively treat as supply
                        supplyDiffusers.Add(fi); // Default to supply
                    }
                }
            }
        }

        // Collect elements that should be considered obstructions when routing ducts (walls,
        // structural columns and framing). Returns a combined list of elements.
        public List<Element> CollectObstructions(Document doc)
        {
            var obstructions = new List<Element>();

            // Collect walls
            obstructions.AddRange(new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Walls)
                .WhereElementIsNotElementType()
                .ToElements());

            // Collect structural columns
            obstructions.AddRange(new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_StructuralColumns)
                .WhereElementIsNotElementType()
                .ToElements());

            // Collect structural framing (beams)
            obstructions.AddRange(new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_StructuralFraming)
                .WhereElementIsNotElementType()
                .ToElements());

            return obstructions;
        }

        // Main processing routine for a VAV unit. Attempts to identify supply and return connectors
        // and then create duct connections to diffusers located on the same level as the VAV.
        // Returns a tuple with counts of (created, failed) connections and appends progress text
        // to the provided StringBuilder for logging.
        public Tuple<int, int> ProcessVAVUnit(Document doc, FamilyInstance vav,
            List<FamilyInstance> supplyDiffusers, List<FamilyInstance> returnDiffusers,
            List<Element> obstructions, StringBuilder sb)
        {
            int created = 0;
            int failed = 0;

            XYZ vavLocation = (vav.Location as LocationPoint).Point;
            ElementId vavLevelId = vav.LevelId;
            ConnectorSet vavConnectors = GetConnectors(vav);

            // Filter diffusers to only those on the same level as the VAV
            List<FamilyInstance> sameLevelSupply = supplyDiffusers
                .Where(d => d.LevelId.Value == vavLevelId.Value)
                .ToList();
            List<FamilyInstance> sameLevelReturn = returnDiffusers
                .Where(d => d.LevelId.Value == vavLevelId.Value)
                .ToList();

            sb.AppendLine($"VAV {vav.Id} at {vavLocation} on Level {doc.GetElement(vavLevelId).Name}");
            sb.AppendLine($"  Supply diffusers on same level: {sameLevelSupply.Count} (filtered from {supplyDiffusers.Count} total)");
            sb.AppendLine($"  Return diffusers on same level: {sameLevelReturn.Count} (filtered from {returnDiffusers.Count} total)");

            Connector supplyOutlet = null;
            Connector returnInlet = null;
            List<Connector> allHvacConnectors = new List<Connector>();

            if (vavConnectors != null)
            {
                sb.AppendLine($"VAV has {vavConnectors.Size} connector(s)");

                foreach (Connector conn in vavConnectors)
                {
                    try
                    {
                        if (conn.Domain != Domain.DomainHvac)
                            continue; // Skip non-HVAC connectors

                        allHvacConnectors.Add(conn);

                        // Try to get direction, but catch exception if not supported
                        FlowDirectionType direction = FlowDirectionType.Bidirectional;
                        try
                        {
                            direction = conn.Direction;
                        }
                        catch
                        {
                            // Connector doesn't support direction - skip it
                            sb.AppendLine($"  Connector at {conn.Origin} - Direction not supported (generic connector)");
                            continue;
                        }

                        sb.AppendLine($"  Connector: Domain={conn.Domain}, Direction={direction}, Connected={conn.IsConnected}");

                        if (direction == FlowDirectionType.Out)
                            supplyOutlet = conn;
                        else if (direction == FlowDirectionType.In)
                            returnInlet = conn;
                    }
                    catch (Exception ex)
                    {
                        // Log connector errors but continue processing
                        sb.AppendLine($"  Error reading connector: {ex.Message}");
                    }
                }

                // If no directional connectors found, use location-based fallback
                if (supplyOutlet == null && returnInlet == null && allHvacConnectors.Count > 0)
                {
                    sb.AppendLine("  Using location-based connector assignment (no directional info)");

                    // Assume the connector closest to diffusers is the supply outlet
                    if (sameLevelSupply.Count > 0 && allHvacConnectors.Count > 0)
                    {
                        supplyOutlet = FindClosestConnectorToGroup(allHvacConnectors, sameLevelSupply);
                        sb.AppendLine($"  Assigned supply outlet based on proximity to same-level diffusers");
                    }

                    if (sameLevelReturn.Count > 0 && allHvacConnectors.Count > 1)
                    {
                        // Use the other connector for return
                        returnInlet = allHvacConnectors.FirstOrDefault(c => c != supplyOutlet);
                        sb.AppendLine($"  Assigned return inlet as remaining connector");
                    }
                }
            }
            else
            {
                sb.AppendLine("VAV has no connectors!");
                sb.AppendLine("This VAV may not be an MEP family or connectors are not defined.");
            }

            // Process Supply System
            if (supplyOutlet != null && sameLevelSupply.Count > 0)
            {
                sb.AppendLine($"=== VAV {vav.Id} - SUPPLY SYSTEM (Same Level Only) ===");
                var result = ProcessDiffuserSystem(doc, vav, supplyOutlet, sameLevelSupply,
                    obstructions, true, sb);
                created += result.Item1;
                failed += result.Item2;
            }
            else
            {
                if (sameLevelSupply.Count > 0)
                {
                    sb.AppendLine($"Cannot process supply system - no valid supply outlet found");
                    // Try to connect from VAV location directly if no connectors
                    if (vavConnectors == null || vavConnectors.Size == 0)
                    {
                        sb.AppendLine("Attempting direct duct creation from VAV location...");
                        var result = ProcessDiffuserSystemFromLocation(doc, vav, vavLocation,
                            sameLevelSupply, obstructions, true, sb);
                        created += result.Item1;
                        failed += result.Item2;
                    }
                }
                else
                {
                    sb.AppendLine($"No supply diffusers on same level as VAV - skipping supply connections");
                }
            }

            // Process Return System
            if (returnInlet != null && sameLevelReturn.Count > 0)
            {
                sb.AppendLine($"=== VAV {vav.Id} - RETURN SYSTEM (Same Level Only) ===");
                var result = ProcessDiffuserSystem(doc, vav, returnInlet, sameLevelReturn,
                    obstructions, false, sb);
                created += result.Item1;
                failed += result.Item2;
            }
            else if (sameLevelReturn.Count == 0)
            {
                sb.AppendLine($"No return diffusers on same level as VAV - skipping return connections");
            }

            sb.AppendLine();
            return Tuple.Create(created, failed);
        }

        // Find the connector from a set that is closest to the average position of a group of targets
        public Connector FindClosestConnectorToGroup(List<Connector> connectors, List<FamilyInstance> targets)
        {
            if (connectors.Count == 0 || targets.Count == 0)
                return null;

            // Calculate average position of all targets
            XYZ avgPosition = XYZ.Zero;
            foreach (var target in targets)
            {
                LocationPoint loc = target.Location as LocationPoint;
                if (loc != null)
                    avgPosition += loc.Point;
            }
            avgPosition = avgPosition / targets.Count;

            // Find closest connector to this average position
            Connector closest = null;
            double minDist = double.MaxValue;

            foreach (var conn in connectors)
            {
                double dist = conn.Origin.DistanceTo(avgPosition);
                if (dist < minDist)
                {
                    minDist = dist;
                    closest = conn;
                }
            }

            return closest;
        }

        // Create connections starting directly from a point (VAV center) to a diffuser connector when
        // the VAV family does not expose connectors. This will create a duct and attempt to connect it
        // to the diffuser connector.
        public Tuple<int, int> ProcessDiffuserSystemFromLocation(Document doc, FamilyInstance vav,
            XYZ vavLocation, List<FamilyInstance> diffusers, List<Element> obstructions,
            bool isSupply, StringBuilder sb)
        {
            int created = 0;
            int failed = 0;

            List<FamilyInstance> connectedDiffusers = new List<FamilyInstance>();

            // Connect closest diffuser to VAV location
            FamilyInstance closestDiffuser = FindClosestDiffuser(vavLocation, diffusers);
            if (closestDiffuser != null)
            {
                Connector diffuserConn = GetBestConnectorForConnection(closestDiffuser, null);

                if (diffuserConn != null)
                {
                    bool connected = CreateDuctFromPointToConnector(doc, vavLocation,
                        diffuserConn, vav.LevelId, isSupply, obstructions, sb);

                    if (connected)
                    {
                        connectedDiffusers.Add(closestDiffuser);
                        created++;
                        sb.AppendLine($"✓ Connected Diffuser {closestDiffuser.Id} to VAV location");
                    }
                    else
                    {
                        failed++;
                        sb.AppendLine($"✗ Failed: Diffuser {closestDiffuser.Id}");
                    }
                }
            }

            // Connect remaining diffusers to each other
            List<FamilyInstance> remaining = diffusers.Where(d => !connectedDiffusers.Contains(d)).ToList();

            while (remaining.Count > 0 && connectedDiffusers.Count > 0)
            {
                bool anyConnected = false;

                foreach (FamilyInstance diffuser in remaining.ToList())
                {
                    XYZ diffuserLocation = (diffuser.Location as LocationPoint).Point;
                    FamilyInstance nearest = FindClosestDiffuser(diffuserLocation, connectedDiffusers);

                    if (nearest != null)
                    {
                        Connector currentConn = GetBestConnectorForConnection(diffuser, null);
                        Connector nearestConn = GetBestConnectorForConnection(nearest, null);

                        if (currentConn != null && nearestConn != null)
                        {
                            bool connected = CreateSimplifiedDuctRoute(doc, nearestConn, currentConn,
                                obstructions, isSupply, sb);

                            if (connected)
                            {
                                connectedDiffusers.Add(diffuser);
                                remaining.Remove(diffuser);
                                created++;
                                anyConnected = true;
                                sb.AppendLine($"✓ Connected Diffuser {diffuser.Id} to {nearest.Id}");
                            }
                        }
                    }
                }

                if (!anyConnected) break;
            }

            return Tuple.Create(created, failed);
        }

        // Create a duct element between a start point and a connector. Attempts to find a default
        // duct type and mechanical system type appropriate for supply/return systems.
        public bool CreateDuctFromPointToConnector(Document doc, XYZ startPoint,
            Connector endConnector, ElementId levelId, bool isSupply,
            List<Element> obstructions, StringBuilder sb)
        {
            try
            {
                XYZ endPoint = endConnector.Origin;

                DuctType ductType = new FilteredElementCollector(doc)
                    .OfClass(typeof(DuctType))
                    .FirstElement() as DuctType;

                if (ductType == null)
                    return false; // No duct types available

                MechanicalSystemType systemType = new FilteredElementCollector(doc)
                    .OfClass(typeof(MechanicalSystemType))
                    .Cast<MechanicalSystemType>()
                    .FirstOrDefault(st => isSupply ?
                        st.SystemClassification == MEPSystemClassification.SupplyAir :
                        st.SystemClassification == MEPSystemClassification.ReturnAir);

                if (systemType == null)
                {
                    systemType = new FilteredElementCollector(doc)
                        .OfClass(typeof(MechanicalSystemType))
                        .FirstElement() as MechanicalSystemType;
                }

                if (systemType == null)
                    return false;

                // Create duct
                Duct duct = Duct.Create(doc, systemType.Id, ductType.Id, levelId, startPoint, endPoint);

                if (duct != null)
                {
                    doc.Regenerate();

                    // Connect to the diffuser
                    ConnectorSet ductConnectors = duct.ConnectorManager.Connectors;
                    Connector closestDuctConn = null;
                    double minDist = double.MaxValue;

                    foreach (Connector conn in ductConnectors)
                    {
                        double dist = conn.Origin.DistanceTo(endPoint);
                        if (dist < minDist)
                        {
                            minDist = dist;
                            closestDuctConn = conn;
                        }
                    }

                    if (closestDuctConn != null && !closestDuctConn.IsConnected && !endConnector.IsConnected)
                    {
                        closestDuctConn.ConnectTo(endConnector);
                    }

                    return true;
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"  Error creating duct: {ex.Message}");
            }

            return false;
        }

        // Process a diffuser system when there is a VAV connector available. Connects the closest
        // diffuser first and then chains remaining diffusers to already connected ones.
        public Tuple<int, int> ProcessDiffuserSystem(Document doc, FamilyInstance vav,
            Connector vavConnector, List<FamilyInstance> diffusers, List<Element> obstructions,
            bool isSupply, StringBuilder sb)
        {
            int created = 0;
            int failed = 0;

            XYZ vavLocation = (vav.Location as LocationPoint).Point;
            List<FamilyInstance> connectedDiffusers = new List<FamilyInstance>();

            // Connect closest diffuser to VAV
            FamilyInstance closestDiffuser = FindClosestDiffuser(vavLocation, diffusers);
            if (closestDiffuser != null)
            {
                Connector diffuserConn = GetBestConnectorForConnection(closestDiffuser, vavConnector);
                sb.AppendLine($"Closest diffuser: {closestDiffuser.Id}, Distance: {vavLocation.DistanceTo((closestDiffuser.Location as LocationPoint).Point):F2} ft");

                if (diffuserConn != null)
                {
                    bool connected = CreateSimplifiedDuctRoute(doc, vavConnector, diffuserConn,
                        obstructions, isSupply, sb);

                    if (connected)
                    {
                        connectedDiffusers.Add(closestDiffuser);
                        created++;
                        sb.AppendLine($"✓ Connected Diffuser {closestDiffuser.Id} to VAV {vav.Id}");
                    }
                    else
                    {
                        failed++;
                        sb.AppendLine($"✗ Failed: Diffuser {closestDiffuser.Id}");
                    }
                }
                else
                {
                    failed++;
                    sb.AppendLine($"✗ Failed: Diffuser {closestDiffuser.Id} - No connector");
                }
            }

            // Connect remaining diffusers
            List<FamilyInstance> remaining = diffusers.Where(d => !connectedDiffusers.Contains(d)).ToList();

            while (remaining.Count > 0 && connectedDiffusers.Count > 0)
            {
                bool anyConnected = false;

                foreach (FamilyInstance diffuser in remaining.ToList())
                {
                    XYZ diffuserLocation = (diffuser.Location as LocationPoint).Point;
                    FamilyInstance nearest = FindClosestDiffuser(diffuserLocation, connectedDiffusers);

                    if (nearest != null)
                    {
                        Connector currentConn = GetBestConnectorForConnection(diffuser, null);
                        Connector nearestConn = GetBestConnectorForConnection(nearest, null);

                        if (currentConn != null && nearestConn != null)
                        {
                            bool connected = CreateSimplifiedDuctRoute(doc, nearestConn, currentConn,
                                obstructions, isSupply, sb);

                            if (connected)
                            {
                                connectedDiffusers.Add(diffuser);
                                remaining.Remove(diffuser);
                                created++;
                                anyConnected = true;
                                sb.AppendLine($"✓ Connected Diffuser {diffuser.Id} to {nearest.Id}");
                            }
                        }
                    }
                }

                if (!anyConnected) break;
            }

            return Tuple.Create(created, failed);
        }

        // Create a simplified duct route between two connectors. This implementation attempts a
        // direct straight duct and connects the duct's ends to the provided connectors. It logs
        // actions to the supplied StringBuilder for debugging.
        public bool CreateSimplifiedDuctRoute(Document doc, Connector start, Connector end,
            List<Element> obstructions, bool isSupply, StringBuilder sb)
        {
            try
            {
                XYZ startPoint = start.Origin;
                XYZ endPoint = end.Origin;

                double distance = startPoint.DistanceTo(endPoint);
                sb.AppendLine($"  Route distance: {distance:F2} ft");

                DuctType ductType = new FilteredElementCollector(doc)
                    .OfClass(typeof(DuctType))
                    .FirstElement() as DuctType;

                if (ductType == null)
                {
                    sb.AppendLine("  ✗ No duct type found");
                    return false;
                }

                MechanicalSystemType systemType = new FilteredElementCollector(doc)
                    .OfClass(typeof(MechanicalSystemType))
                    .Cast<MechanicalSystemType>()
                    .FirstOrDefault(st => isSupply ?
                        st.SystemClassification == MEPSystemClassification.SupplyAir :
                        st.SystemClassification == MEPSystemClassification.ReturnAir);

                if (systemType == null)
                {
                    systemType = new FilteredElementCollector(doc)
                        .OfClass(typeof(MechanicalSystemType))
                        .FirstElement() as MechanicalSystemType;
                }

                // Try direct connection
                sb.AppendLine("  Attempting direct duct...");
                Duct duct = Duct.Create(doc, systemType.Id, ductType.Id,
                    start.Owner.LevelId, startPoint, endPoint);

                if (duct != null)
                {
                    doc.Regenerate();

                    // Connect both ends
                    ConnectorSet ductConnectors = duct.ConnectorManager.Connectors;
                    Connector conn1 = null;
                    Connector conn2 = null;

                    foreach (Connector c in ductConnectors)
                    {
                        if (conn1 == null)
                            conn1 = c;
                        else
                            conn2 = c;
                    }

                    if (conn1 != null && conn2 != null)
                    {
                        double dist1 = conn1.Origin.DistanceTo(startPoint);
                        double dist2 = conn2.Origin.DistanceTo(startPoint);

                        try
                        {
                            // Attempt to match the duct connector ends to the start/end connectors
                            if (dist1 < dist2)
                            {
                                if (!start.IsConnected && !conn1.IsConnected)
                                    start.ConnectTo(conn1);
                                if (!end.IsConnected && !conn2.IsConnected)
                                    end.ConnectTo(conn2);
                            }
                            else
                            {
                                if (!start.IsConnected && !conn2.IsConnected)
                                    start.ConnectTo(conn2);
                                if (!end.IsConnected && !conn1.IsConnected)
                                    end.ConnectTo(conn1);
                            }
                        }
                        catch (Exception ex)
                        {
                            // Connection calls can throw depending on family types; capture warning
                            sb.AppendLine($"  Connection warning: {ex.Message}");
                        }
                    }

                    sb.AppendLine("  ✓ Duct created successfully");
                    return true;
                }

                sb.AppendLine("  ✗ Failed to create duct");
                return false;
            }
            catch (Exception ex)
            {
                sb.AppendLine($"  ✗ Exception: {ex.Message}");
                return false;
            }
        }

        // Find the closest diffuser in a list to a reference point.
        public FamilyInstance FindClosestDiffuser(XYZ referencePoint, List<FamilyInstance> diffusers)
        {
            FamilyInstance closest = null;
            double minDistance = double.MaxValue;

            foreach (FamilyInstance diffuser in diffusers)
            {
                LocationPoint locPoint = diffuser.Location as LocationPoint;
                if (locPoint != null)
                {
                    double distance = referencePoint.DistanceTo(locPoint.Point);
                    if (distance < minDistance)
                    {
                        minDistance = distance;
                        closest = diffuser;
                    }
                }
            }

            return closest;
        }

        // Helper to retrieve connectors for a family instance. Returns null if not an MEP family
        // or if connector manager is unavailable.
        public ConnectorSet GetConnectors(FamilyInstance familyInstance)
        {
            try
            {
                MEPModel mepModel = familyInstance.MEPModel;
                if (mepModel != null && mepModel.ConnectorManager != null)
                {
                    return mepModel.ConnectorManager.Connectors;
                }
            }
            catch
            {
                // Not an MEP family or unexpected access - return null
            }
            return null;
        }

        // Choose the best connector from a family instance for making a duct connection. Prefers
        // unconnected HVAC connectors but returns any HVAC connector if none are free.
        public Connector GetBestConnectorForConnection(FamilyInstance familyInstance, Connector otherConnector)
        {
            ConnectorSet connectors = GetConnectors(familyInstance);
            if (connectors == null)
                return null;

            // First, try to find an unconnected HVAC connector
            foreach (Connector conn in connectors)
            {
                if (conn.Domain == Domain.DomainHvac && !conn.IsConnected)
                {
                    return conn;
                }
            }

            // Return any HVAC connector
            foreach (Connector conn in connectors)
            {
                if (conn.Domain == Domain.DomainHvac)
                {
                    return conn;
                }
            }

            return null;
        }
    }
}
