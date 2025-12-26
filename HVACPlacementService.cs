using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HVACAutoConnect
{
    // Service responsible for placing HVAC family instances in the Revit document based on
    // an OpenAI-generated placement JSON. It looks up family symbols, activates them, and
    // creates family instances at specified coordinates on matching levels.
    internal class HVACPlacementService
    {
        // Family and type names for components
        private const string VAV_FAMILY_NAME = "VAV Unit - Parallel Fan Powered";
        private const string VAV_TYPE_NAME = "Size 2 - 6 inch Inlet";

        private const string SUPPLY_DIFFUSER_FAMILY_NAME = "Supply Diffuser";
        private const string SUPPLY_DIFFUSER_TYPE_NAME = "24 x 24 Face 12 x 12 Connection";

        private const string RETURN_DIFFUSER_FAMILY_NAME = "Return Diffuser";
        private const string RETURN_DIFFUSER_TYPE_NAME = "24 x 24 Face 12 x 12 Connection";

        public class PlacementStats
        {
            public int SupplyDiffusersPlaced { get; set; }
            public int ReturnDiffusersPlaced { get; set; }
            public int VAVUnitsPlaced { get; set; }
            public int TotalPlaced => SupplyDiffusersPlaced + ReturnDiffusersPlaced + VAVUnitsPlaced;
            public List<string> Errors { get; set; } = new List<string>();
            public List<FamilyInstance> PlacedComponents { get; set; } = new List<FamilyInstance>();
        }

        // Reads placement JSON and creates family instances in the document. Returns stats
        // including counts and any errors that occurred during placement.
        public PlacementStats PlaceHVACComponents(Document doc, string placementJsonPath)
        {
            PlacementStats stats = new PlacementStats();

            try
            {
                // Read placement JSON
                if (!File.Exists(placementJsonPath))
                {
                    stats.Errors.Add($"Placement file not found: {placementJsonPath}");
                    return stats;
                }

                string jsonContent = File.ReadAllText(placementJsonPath);
                var placementData = JsonConvert.DeserializeObject<OpenAIPlacementService.PlacementResult>(jsonContent);

                if (placementData == null || placementData.Floors == null)
                {
                    stats.Errors.Add("Invalid placement data");
                    return stats;
                }

                // Find family symbols
                FamilySymbol vavSymbol = FindFamilySymbol(doc, VAV_FAMILY_NAME, VAV_TYPE_NAME, BuiltInCategory.OST_MechanicalEquipment);
                FamilySymbol supplyDiffuserSymbol = FindFamilySymbol(doc, SUPPLY_DIFFUSER_FAMILY_NAME, SUPPLY_DIFFUSER_TYPE_NAME, BuiltInCategory.OST_DuctTerminal);
                FamilySymbol returnDiffuserSymbol = FindFamilySymbol(doc, RETURN_DIFFUSER_FAMILY_NAME, RETURN_DIFFUSER_TYPE_NAME, BuiltInCategory.OST_DuctTerminal);

                if (vavSymbol == null)
                {
                    stats.Errors.Add($"VAV family not found: {VAV_FAMILY_NAME} - {VAV_TYPE_NAME}");
                }
                if (supplyDiffuserSymbol == null)
                {
                    stats.Errors.Add($"Supply diffuser family not found: {SUPPLY_DIFFUSER_FAMILY_NAME} - {SUPPLY_DIFFUSER_TYPE_NAME}");
                }
                if (returnDiffuserSymbol == null)
                {
                    stats.Errors.Add($"Return diffuser family not found: {RETURN_DIFFUSER_FAMILY_NAME} - {RETURN_DIFFUSER_TYPE_NAME}");
                }

                // If any family is missing, return early
                if (vavSymbol == null || supplyDiffuserSymbol == null || returnDiffuserSymbol == null)
                {
                    return stats;
                }

                // Activate symbols if needed
                if (!vavSymbol.IsActive)
                {
                    vavSymbol.Activate();
                    doc.Regenerate();
                }
                if (!supplyDiffuserSymbol.IsActive)
                {
                    supplyDiffuserSymbol.Activate();
                    doc.Regenerate();
                }
                if (!returnDiffuserSymbol.IsActive)
                {
                    returnDiffuserSymbol.Activate();
                    doc.Regenerate();
                }

                // Get all levels for reference
                var levels = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .ToList();

                // Place components floor by floor
                foreach (var floor in placementData.Floors)
                {
                    // Find matching level
                    Level level = levels.FirstOrDefault(l => l.Name == floor.FloorName);
                    if (level == null)
                    {
                        stats.Errors.Add($"Level not found: {floor.FloorName}");
                        continue;
                    }

                    // Place supply diffusers
                    if (floor.SupplyDiffusers != null)
                    {
                        foreach (var component in floor.SupplyDiffusers)
                        {
                            try
                            {
                                XYZ location = new XYZ(component.X, component.Y, component.Z);
                                FamilyInstance instance = doc.Create.NewFamilyInstance(
                                    location,
                                    supplyDiffuserSymbol,
                                    level,
                                    Autodesk.Revit.DB.Structure.StructuralType.NonStructural);

                                stats.SupplyDiffusersPlaced++;
                                stats.PlacedComponents.Add(instance);
                            }
                            catch (Exception ex)
                            {
                                stats.Errors.Add($"Failed to place supply diffuser at ({component.X:F2}, {component.Y:F2}, {component.Z:F2}): {ex.Message}");
                            }
                        }
                    }

                    // Place return diffusers
                    if (floor.ReturnDiffusers != null)
                    {
                        foreach (var component in floor.ReturnDiffusers)
                        {
                            try
                            {
                                XYZ location = new XYZ(component.X, component.Y, component.Z);
                                FamilyInstance instance = doc.Create.NewFamilyInstance(
                                    location,
                                    returnDiffuserSymbol,
                                    level,
                                    Autodesk.Revit.DB.Structure.StructuralType.NonStructural);

                                stats.ReturnDiffusersPlaced++;
                                stats.PlacedComponents.Add(instance);
                            }
                            catch (Exception ex)
                            {
                                stats.Errors.Add($"Failed to place return diffuser at ({component.X:F2}, {component.Y:F2}, {component.Z:F2}): {ex.Message}");
                            }
                        }
                    }

                    // Place VAV units
                    if (floor.VAVUnits != null)
                    {
                        foreach (var component in floor.VAVUnits)
                        {
                            try
                            {
                                XYZ location = new XYZ(component.X, component.Y, component.Z);
                                FamilyInstance instance = doc.Create.NewFamilyInstance(
                                    location,
                                    vavSymbol,
                                    level,
                                    Autodesk.Revit.DB.Structure.StructuralType.NonStructural);

                                stats.VAVUnitsPlaced++;
                                stats.PlacedComponents.Add(instance);
                            }
                            catch (Exception ex)
                            {
                                stats.Errors.Add($"Failed to place VAV unit at ({component.X:F2}, {component.Y:F2}, {component.Z:F2}): {ex.Message}");
                            }
                        }
                    }
                }

                return stats;
            }
            catch (Exception ex)
            {
                stats.Errors.Add($"Placement failed: {ex.Message}");
                return stats;
            }
        }

        // Find a family symbol by family and type name with progressively relaxed matching.
        private FamilySymbol FindFamilySymbol(Document doc, string familyName, string typeName, BuiltInCategory category)
        {
            // Find all family symbols of the specified category
            var symbols = new FilteredElementCollector(doc)
                .OfCategory(category)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .ToList();

            // Try exact match first
            var symbol = symbols.FirstOrDefault(s =>
                s.FamilyName.Equals(familyName, StringComparison.OrdinalIgnoreCase) &&
                s.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase));

            if (symbol != null)
                return symbol;

            // Try family name only
            symbol = symbols.FirstOrDefault(s =>
                s.FamilyName.Equals(familyName, StringComparison.OrdinalIgnoreCase));

            if (symbol != null)
                return symbol;

            // Try partial match
            symbol = symbols.FirstOrDefault(s =>
                s.FamilyName.Contains(familyName, StringComparison.OrdinalIgnoreCase) ||
                familyName.Contains(s.FamilyName, StringComparison.OrdinalIgnoreCase));

            return symbol;
        }
    }
}
