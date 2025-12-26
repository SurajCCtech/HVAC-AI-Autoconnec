using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using System.IO;


namespace HVACAutoConnect
{
    // Service to extract floor and level geometry from a Revit Document and export it to
    // a JSON file. The output contains polygonal boundaries for each floor level which
    // are consumed by the OpenAI placement analysis.
    internal class FloorExportService
    {
        // Classes for JSON serialization
        public class FloorData
        {
            public string FloorName { get; set; }
            public int FloorId { get; set; }
            public double Elevation { get; set; }
            public double HeightToNextFloor { get; set; }
            public List<PolygonData> FloorBoundaries { get; set; }
        }

        public class PolygonData
        {
            public List<PointData> Points { get; set; }
        }

        public class PointData
        {
            public double X { get; set; }
            public double Y { get; set; }
            public double Z { get; set; }
        }

        public class BuildingFloorInfo
        {
            public string ProjectName { get; set; }
            public string ExportDate { get; set; }
            public List<FloorData> Floors { get; set; }
        }

        // Extract floor geometry and level information from the Revit Document and save a
        // JSON file next to the Revit file. Returns the path to the JSON file on success.
        public string ExportFloorDataToJson(Document doc)
        {
            try
            {
                // Collect all floors
                var floorCollector = new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_Floors)
                    .WhereElementIsNotElementType()
                    .ToElements();

                // Get all levels sorted by elevation
                var levels = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .OrderBy(l => l.Elevation)
                    .ToList();

                // Create dictionary to store level heights
                Dictionary<ElementId, double> levelHeights = new Dictionary<ElementId, double>();
                for (int i = 0; i < levels.Count; i++)
                {
                    if (i < levels.Count - 1)
                    {
                        double height = levels[i + 1].Elevation - levels[i].Elevation;
                        levelHeights[levels[i].Id] = height;
                    }
                    else
                    {
                        // For top floor, use average height or default
                        double avgHeight = levelHeights.Count > 0 ? levelHeights.Values.Average() : 10.0;
                        levelHeights[levels[i].Id] = avgHeight;
                    }
                }

                // Build floor data
                BuildingFloorInfo buildingInfo = new BuildingFloorInfo
                {
                    ProjectName = doc.Title,
                    ExportDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Floors = new List<FloorData>()
                };

                // Group floors by level to avoid duplicates
                var floorsByLevel = new Dictionary<ElementId, List<Floor>>();
                foreach (Floor floor in floorCollector.Cast<Floor>())
                {
                    Level level = doc.GetElement(floor.LevelId) as Level;
                    if (level == null) continue;

                    if (!floorsByLevel.ContainsKey(level.Id))
                    {
                        floorsByLevel[level.Id] = new List<Floor>();
                    }
                    floorsByLevel[level.Id].Add(floor);
                }

                // Process each level once
                foreach (var levelGroup in floorsByLevel)
                {
                    ElementId levelId = levelGroup.Key;
                    List<Floor> floorsInLevel = levelGroup.Value;
                    Level level = doc.GetElement(levelId) as Level;

                    FloorData floorData = new FloorData
                    {
                        FloorName = level.Name,
                        FloorId = (int)levelId.Value,
                        Elevation = level.Elevation,
                        HeightToNextFloor = levelHeights.ContainsKey(level.Id) ? levelHeights[level.Id] : 0,
                        FloorBoundaries = new List<PolygonData>()
                    };

                    // Collect boundaries from all floors on this level
                    foreach (Floor floor in floorsInLevel)
                    {
                        // Extract floor boundary geometry
                        Options geomOptions = new Options
                        {
                            ComputeReferences = true,
                            DetailLevel = ViewDetailLevel.Fine
                        };

                        GeometryElement geomElement = floor.get_Geometry(geomOptions);
                        if (geomElement != null)
                        {
                            foreach (GeometryObject geomObj in geomElement)
                            {
                                Solid solid = geomObj as Solid;
                                if (solid != null && solid.Faces.Size > 0)
                                {
                                    // Get top face of the floor
                                    foreach (Face face in solid.Faces)
                                    {
                                        PlanarFace planarFace = face as PlanarFace;
                                        if (planarFace != null)
                                        {
                                            // Check if this is a top face (normal pointing up)
                                            XYZ normal = planarFace.FaceNormal;
                                            if (normal.Z > 0.9) // Approximately pointing up
                                            {
                                                // Get edge loops (boundaries)
                                                EdgeArrayArray edgeLoops = planarFace.EdgeLoops;
                                                foreach (EdgeArray edgeLoop in edgeLoops)
                                                {
                                                    PolygonData polygon = new PolygonData
                                                    {
                                                        Points = new List<PointData>()
                                                    };

                                                    foreach (Edge edge in edgeLoop)
                                                    {
                                                        Curve curve = edge.AsCurve();
                                                        XYZ startPoint = curve.GetEndPoint(0);

                                                        polygon.Points.Add(new PointData
                                                        {
                                                            X = startPoint.X,
                                                            Y = startPoint.Y,
                                                            Z = startPoint.Z
                                                        });
                                                    }

                                                    if (polygon.Points.Count > 0)
                                                    {
                                                        floorData.FloorBoundaries.Add(polygon);
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        // If no boundaries found from geometry, try getting from sketch
                        if (floorData.FloorBoundaries.Count == 0)
                        {
                            Sketch sketch = doc.GetElement(floor.SketchId) as Sketch;
                            if (sketch != null)
                            {
                                foreach (CurveArray curveArray in sketch.Profile)
                                {
                                    PolygonData polygon = new PolygonData
                                    {
                                        Points = new List<PointData>()
                                    };

                                    foreach (Curve curve in curveArray)
                                    {
                                        XYZ startPoint = curve.GetEndPoint(0);
                                        polygon.Points.Add(new PointData
                                        {
                                            X = startPoint.X,
                                            Y = startPoint.Y,
                                            Z = startPoint.Z
                                        });
                                    }

                                    if (polygon.Points.Count > 0)
                                    {
                                        floorData.FloorBoundaries.Add(polygon);
                                    }
                                }
                            }
                        }
                    }

                    buildingInfo.Floors.Add(floorData);
                }

                // Sort floors by elevation
                buildingInfo.Floors = buildingInfo.Floors.OrderBy(f => f.Elevation).ToList();

                // Save to JSON file in the same directory as the Revit file
                string revitFilePath = doc.PathName;
                string directory = Path.GetDirectoryName(revitFilePath);
                if (string.IsNullOrEmpty(directory))
                {
                    directory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                }

                string jsonFileName = Path.GetFileNameWithoutExtension(revitFilePath) + "_FloorData.json";
                string jsonFilePath = Path.Combine(directory, jsonFileName);

                // Serialize to JSON with formatting
                string jsonContent = JsonConvert.SerializeObject(buildingInfo, Formatting.Indented);

                // Write to file
                File.WriteAllText(jsonFilePath, jsonContent);

                TaskDialog.Show("Floor Extractor Agent",
                    $"Floor Extractor Agent has successfully completed the export process.\n\n" +
                    $"Exported data can be found at: {jsonFilePath}\n\n" +
                    $"Total number of floors extracted: {buildingInfo.Floors.Count}\n\n");


                return jsonFilePath;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Error", $"Failed to export floor data:\n{ex.Message}");
                return null;
            }
        }

    }
}
