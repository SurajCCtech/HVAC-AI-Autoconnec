using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using OpenAI;
using OpenAI.Chat;
using System.ClientModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;

namespace HVACAutoConnect
{
    // Service that communicates with OpenAI (GPT-4o) to analyze exported floor geometry
    // and return recommended HVAC component placements. The prompt builder enforces a
    // strict JSON output format which is parsed back into strongly-typed classes.
    internal class OpenAIPlacementService
    {
        // Classes for placement JSON returned by OpenAI
        public class ComponentPlacement
        {
            public string ComponentType { get; set; } // "SupplyDiffuser", "ReturnDiffuser", or "VAV"
            public double X { get; set; }
            public double Y { get; set; }
            public double Z { get; set; }
            public string FloorName { get; set; }
            public double FloorElevation { get; set; }
            public string Notes { get; set; } // Reason for placement
        }

        public class FloorPlacement
        {
            public string FloorName { get; set; }
            public List<ComponentPlacement> SupplyDiffusers { get; set; }
            public List<ComponentPlacement> ReturnDiffusers { get; set; }
            public List<ComponentPlacement> VAVUnits { get; set; }
        }

        public class PlacementResult
        {
            public string ProjectName { get; set; }
            public string AnalysisDate { get; set; }
            public string AIModel { get; set; }
            public List<FloorPlacement> Floors { get; set; }
        }

        // Entry point: given a path to floor JSON data and an OpenAI API key, call GPT-4o to
        // generate optimal HVAC component placements. Progress updates are sent to the
        // optional ProgressWindow for UI feedback. Returns the path to the saved placement JSON.
        public async Task<string> GenerateOptimalPlacementsAsync(string floorJsonPath, string openAIApiKey, ProgressWindow progressWindow = null)
        {
            try
            {
                System.Diagnostics.Debug.WriteLine("[OpenAI] Starting GenerateOptimalPlacementsAsync");
                progressWindow?.UpdateStatus("Reading floor data...");
                progressWindow?.AppendResponse($"Floor JSON path: {floorJsonPath}\n\n");

                // Read the floor data JSON
                if (!File.Exists(floorJsonPath))
                {
                    throw new FileNotFoundException($"Floor data file not found: {floorJsonPath}");
                }

                System.Diagnostics.Debug.WriteLine("[OpenAI] Reading floor data file");
                string floorJsonContent = File.ReadAllText(floorJsonPath);
                progressWindow?.AppendResponse($"Floor data loaded ({floorJsonContent.Length} characters)\n\n");

                var floorData = JsonConvert.DeserializeObject<FloorExportService.BuildingFloorInfo>(floorJsonContent);

                if (floorData == null || floorData.Floors == null || floorData.Floors.Count == 0)
                {
                    throw new InvalidOperationException("No floor data found in JSON file");
                }

                System.Diagnostics.Debug.WriteLine($"[OpenAI] Found {floorData.Floors.Count} floors");
                progressWindow?.UpdateStatus("Filtering floors...");
                progressWindow?.AppendResponse($"Total floors found: {floorData.Floors.Count}\n");

                // Filter out floors with elevation 0 (first floor/ground floor)
                var floorsToProcess = floorData.Floors.Where(f => Math.Abs(f.Elevation) > 0.01).ToList();

                if (floorsToProcess.Count == 0)
                {
                    System.Diagnostics.Debug.WriteLine("[OpenAI] No floors to process");
                    progressWindow?.SetComplete(false, "No floors to process (all at ground level)");
                    TaskDialog.Show("Info", "No floors to process (all floors are at ground level with elevation 0).");
                    return null;
                }

                System.Diagnostics.Debug.WriteLine($"[OpenAI] Processing {floorsToProcess.Count} floors");
                progressWindow?.UpdateStatus($"Processing {floorsToProcess.Count} floor(s)...");
                progressWindow?.AppendResponse($"Floors to analyze: {string.Join(", ", floorsToProcess.Select(f => f.FloorName))}\n\n");

                // Create OpenAI client
                System.Diagnostics.Debug.WriteLine("[OpenAI] Creating OpenAI client");
                progressWindow?.AppendResponse("Creating OpenAI client...\n");
                var client = new OpenAIClient(new ApiKeyCredential(openAIApiKey));

                // Build the prompt for OpenAI
                System.Diagnostics.Debug.WriteLine("[OpenAI] Building prompt");
                progressWindow?.UpdateStatus("Building analysis prompt...");
                string prompt = BuildHVACPlacementPrompt(floorData.ProjectName, floorsToProcess);
                progressWindow?.AppendResponse($"Prompt created ({prompt.Length} characters)\n\n");

                progressWindow?.AppendResponse("Sending request to OpenAI GPT-4o...\n");
                progressWindow?.AppendResponse("───────────────────────────────────────\n\n");

                // Call OpenAI API with streaming
                System.Diagnostics.Debug.WriteLine("[OpenAI] Getting chat client");
                var chatClient = client.GetChatClient("gpt-4o");

                List<ChatMessage> messages = new List<ChatMessage>
                {
                    new SystemChatMessage("You are a senior HVAC design engineer with 20+ years of experience in commercial building mechanical systems. Your expertise includes: air distribution design, VAV system layout, diffuser placement optimization, ASHRAE standards compliance, and energy-efficient HVAC design. You analyze floor plans and provide precise component placements with engineering rationale."),
                    new UserChatMessage(prompt)
                };

                System.Diagnostics.Debug.WriteLine("[OpenAI] Starting streaming request");
                progressWindow?.UpdateStatus("Receiving AI analysis (streaming)...");
                progressWindow?.AppendResponse("Waiting for AI response...\n\n");

                // Use streaming to show real-time response
                string responseContent = "";
                int tokenCount = 0;
                await foreach (var update in chatClient.CompleteChatStreamingAsync(messages))
                {
                    foreach (var contentPart in update.ContentUpdate)
                    {
                        string text = contentPart.Text;
                        responseContent += text;
                        tokenCount++;
                        progressWindow?.AppendResponse(text);

                        if (tokenCount % 10 == 0)
                        {
                            System.Diagnostics.Debug.WriteLine($"[OpenAI] Received {tokenCount} tokens");
                        }
                    }
                }

                System.Diagnostics.Debug.WriteLine($"[OpenAI] Streaming complete. Total tokens: {tokenCount}");

                progressWindow?.AppendResponse("\n\n───────────────────────────────────────\n");
                progressWindow?.UpdateStatus("Parsing AI response...");

                // Parse the JSON response from OpenAI
                PlacementResult placementResult = ParseOpenAIResponse(responseContent, floorData.ProjectName, floorsToProcess);

                progressWindow?.UpdateStatus("Saving placement data...");

                // Save placement JSON
                string placementJsonPath = floorJsonPath.Replace("_FloorData.json", "_HVACPlacement.json");
                string placementJson = JsonConvert.SerializeObject(placementResult, Formatting.Indented);
                File.WriteAllText(placementJsonPath, placementJson);

                progressWindow?.AppendResponse($"\n\nPlacement file saved: {placementJsonPath}\n");
                progressWindow?.AppendResponse($"\nCOMPONENT SUMMARY:\n");
                progressWindow?.AppendResponse($"  Supply Diffusers: {placementResult.Floors.Sum(f => f.SupplyDiffusers.Count)}\n");
                progressWindow?.AppendResponse($"  Return Diffusers: {placementResult.Floors.Sum(f => f.ReturnDiffusers.Count)}\n");
                progressWindow?.AppendResponse($"  VAV Units: {placementResult.Floors.Sum(f => f.VAVUnits.Count)}\n");
                progressWindow?.AppendResponse($"  Total Components: {placementResult.Floors.Sum(f => f.SupplyDiffusers.Count) + placementResult.Floors.Sum(f => f.ReturnDiffusers.Count) + placementResult.Floors.Sum(f => f.VAVUnits.Count)}\n");

                progressWindow?.SetComplete(true, "Analysis complete!");

                return placementJsonPath;
            }
            catch (Exception ex)
            {
                progressWindow?.SetComplete(false, "Analysis failed");
                progressWindow?.AppendResponse($"\n\nERROR: {ex.Message}\n{ex.StackTrace}");
                TaskDialog.Show("Error", $"Failed to generate HVAC placements:\n{ex.Message}");
                return null;
            }
        }

        // Build the prompt used to request HVAC placements from OpenAI. The prompt includes a
        // detailed description of HVAC design rules and strict JSON output requirements.
        private string BuildHVACPlacementPrompt(string projectName, List<FloorExportService.FloorData> floors)
        {
            var prompt = new System.Text.StringBuilder();
            prompt.AppendLine($"Project: {projectName}");
            prompt.AppendLine();
            prompt.AppendLine("ROLE: You are a senior HVAC design engineer with 20+ years of experience in commercial building HVAC systems.");
            prompt.AppendLine();
            prompt.AppendLine("TASK: Analyze floor layouts and provide specific X, Y, Z coordinates for optimal placement of HVAC components.");
            prompt.AppendLine();
            prompt.AppendLine("HVAC DESIGN PRINCIPLES:");
            prompt.AppendLine();
            prompt.AppendLine("SUPPLY DIFFUSERS:");
            prompt.AppendLine("- Primary purpose: Deliver conditioned air evenly across the space");
            prompt.AppendLine("- Spacing: 10-15 feet apart for typical office spaces (adjust based on floor area)");
            prompt.AppendLine("- Coverage: Each diffuser serves approximately 150-250 sq ft");
            prompt.AppendLine("- Placement: Distribute evenly across the floor area to avoid hot/cold spots");
            prompt.AppendLine("- Avoid: Corners, walls, and areas near return diffusers");
            prompt.AppendLine("- Z-position: 0.5-1.0 feet BELOW the floor elevation (ceiling space)");
            prompt.AppendLine();
            prompt.AppendLine("RETURN DIFFUSERS:");
            prompt.AppendLine("- Primary purpose: Extract air back to the HVAC system for reconditioning");
            prompt.AppendLine("- Quantity: Typically 1 return for every 3-5 supply diffusers");
            prompt.AppendLine("- Placement: Positioned strategically to create proper air circulation");
            prompt.AppendLine("- Best locations: Near perimeter walls, corridors, or central locations");
            prompt.AppendLine("- Avoid: Too close to supply diffusers (minimum 6-8 feet away)");
            prompt.AppendLine("- Z-position: 0.5-1.0 feet BELOW the floor elevation (ceiling space)");
            prompt.AppendLine();
            prompt.AppendLine("VAV (Variable Air Volume) UNITS:");
            prompt.AppendLine("- Primary purpose: Control and distribute air to multiple diffusers in a zone");
            prompt.AppendLine("- Quantity: Typically 1 VAV per 800-1500 sq ft, or 1 per 6-10 diffusers");
            prompt.AppendLine("- Placement: Central location to minimize duct run lengths");
            prompt.AppendLine("- Best locations: Near building core, mechanical shafts, or geometric center");
            prompt.AppendLine("- Consider: Accessibility for maintenance, structural support");
            prompt.AppendLine("- Z-position: 1.5-1.0 feet BELOW the floor elevation (needs more clearance)");
            prompt.AppendLine();
            prompt.AppendLine("MINIMUM REQUIREMENTS PER FLOOR:");
            prompt.AppendLine("- At least 3 supply diffusers");
            prompt.AppendLine("- At least 3 return diffusers");
            prompt.AppendLine("- At least 1 VAV unit");
            prompt.AppendLine();
            prompt.AppendLine("FLOOR DATA:");
            prompt.AppendLine();

            foreach (var floor in floors)
            {
                prompt.AppendLine($"Floor: {floor.FloorName}");
                prompt.AppendLine($"  Elevation: {floor.Elevation} feet");
                prompt.AppendLine($"  Height to next floor: {floor.HeightToNextFloor} feet");
                prompt.AppendLine($"  Boundaries (polygons):");

                foreach (var boundary in floor.FloorBoundaries)
                {
                    prompt.AppendLine($"    Polygon with {boundary.Points.Count} points:");
                    foreach (var point in boundary.Points.Take(10)) // Limit points to avoid too long prompts
                    {
                        prompt.AppendLine($"      ({point.X:F2}, {point.Y:F2}, {point.Z:F2})");
                    }
                    if (boundary.Points.Count > 10)
                    {
                        prompt.AppendLine($"      ... and {boundary.Points.Count - 10} more points");
                    }

                    // Calculate approximate area
                    double minX = boundary.Points.Min(p => p.X);
                    double maxX = boundary.Points.Max(p => p.X);
                    double minY = boundary.Points.Min(p => p.Y);
                    double maxY = boundary.Points.Max(p => p.Y);
                    double width = maxX - minX;
                    double length = maxY - minY;
                    prompt.AppendLine($"    Approximate dimensions: {width:F2} ft x {length:F2} ft");
                }
                prompt.AppendLine();
            }

            prompt.AppendLine("OUTPUT FORMAT:");
            prompt.AppendLine();
            prompt.AppendLine("YOU MUST PROVIDE A COMPLETE JSON RESPONSE FOR ALL FLOORS.");
            prompt.AppendLine("DO NOT SKIP ANY FLOORS - EVERY FLOOR LISTED ABOVE MUST HAVE COMPONENTS.");
            prompt.AppendLine();
            prompt.AppendLine("MANDATORY MINIMUM PER FLOOR:");
            prompt.AppendLine("- EXACTLY 3 or MORE supply diffusers");
            prompt.AppendLine("- EXACTLY 2 or MORE return diffusers");
            prompt.AppendLine("- EXACTLY 1 or MORE VAV units");
            prompt.AppendLine();
            prompt.AppendLine("Respond with a JSON object in EXACTLY this format:");
            prompt.AppendLine();
            prompt.AppendLine("{");
            prompt.AppendLine("  \"Floors\": [");
            prompt.AppendLine("    {");
            prompt.AppendLine("      \"FloorName\": \"Level 1\",");
            prompt.AppendLine("      \"SupplyDiffusers\": [");
            prompt.AppendLine("        {");
            prompt.AppendLine("          \"ComponentType\": \"SupplyDiffuser\",");
            prompt.AppendLine("          \"X\": 25.5,");
            prompt.AppendLine("          \"Y\": 30.2,");
            prompt.AppendLine("          \"Z\": 12.5,");
            prompt.AppendLine("          \"FloorName\": \"Level 1\",");
            prompt.AppendLine("          \"FloorElevation\": 13.0,");
            prompt.AppendLine("          \"Notes\": \"Northwest zone coverage\"");
            prompt.AppendLine("        },");
            prompt.AppendLine("        {");
            prompt.AppendLine("          \"ComponentType\": \"SupplyDiffuser\",");
            prompt.AppendLine("          \"X\": 45.5,");
            prompt.AppendLine("          \"Y\": 30.2,");
            prompt.AppendLine("          \"Z\": 12.5,");
            prompt.AppendLine("          \"FloorName\": \"Level 1\",");
            prompt.AppendLine("          \"FloorElevation\": 13.0,");
            prompt.AppendLine("          \"Notes\": \"Northeast zone coverage\"");
            prompt.AppendLine("        },");
            prompt.AppendLine("        {");
            prompt.AppendLine("          \"ComponentType\": \"SupplyDiffuser\",");
            prompt.AppendLine("          \"X\": 35.0,");
            prompt.AppendLine("          \"Y\": 15.0,");
            prompt.AppendLine("          \"Z\": 12.5,");
            prompt.AppendLine("          \"FloorName\": \"Level 1\",");
            prompt.AppendLine("          \"FloorElevation\": 13.0,");
            prompt.AppendLine("          \"Notes\": \"South zone coverage\"");
            prompt.AppendLine("        }");
            prompt.AppendLine("      ],");
            prompt.AppendLine("      \"ReturnDiffusers\": [");
            prompt.AppendLine("        {");
            prompt.AppendLine("          \"ComponentType\": \"ReturnDiffuser\",");
            prompt.AppendLine("          \"X\": 20.0,");
            prompt.AppendLine("          \"Y\": 20.0,");
            prompt.AppendLine("          \"Z\": 12.5,");
            prompt.AppendLine("          \"FloorName\": \"Level 1\",");
            prompt.AppendLine("          \"FloorElevation\": 13.0,");
            prompt.AppendLine("          \"Notes\": \"West perimeter return\"");
            prompt.AppendLine("        },");
            prompt.AppendLine("        {");
            prompt.AppendLine("          \"ComponentType\": \"ReturnDiffuser\",");
            prompt.AppendLine("          \"X\": 50.0,");
            prompt.AppendLine("          \"Y\": 20.0,");
            prompt.AppendLine("          \"Z\": 12.5,");
            prompt.AppendLine("          \"FloorName\": \"Level 1\",");
            prompt.AppendLine("          \"FloorElevation\": 13.0,");
            prompt.AppendLine("          \"Notes\": \"East perimeter return\"");
            prompt.AppendLine("        }");
            prompt.AppendLine("      ],");
            prompt.AppendLine("      \"VAVUnits\": [");
            prompt.AppendLine("        {");
            prompt.AppendLine("          \"ComponentType\": \"VAV\",");
            prompt.AppendLine("          \"X\": 35.0,");
            prompt.AppendLine("          \"Y\": 25.0,");
            prompt.AppendLine("          \"Z\": 11.5,");
            prompt.AppendLine("          \"FloorName\": \"Level 1\",");
            prompt.AppendLine("          \"FloorElevation\": 13.0,");
            prompt.AppendLine("          \"Notes\": \"Central location serves all diffusers\"");
            prompt.AppendLine("        }");
            prompt.AppendLine("      ]");
            prompt.AppendLine("    },");
            prompt.AppendLine("    {");
            prompt.AppendLine("      \"FloorName\": \"Level 2\",");
            prompt.AppendLine("      \"SupplyDiffusers\": [");
            prompt.AppendLine("        { ... 3 or more supply diffusers for Level 2 ... }");
            prompt.AppendLine("      ],");
            prompt.AppendLine("      \"ReturnDiffusers\": [");
            prompt.AppendLine("        { ... 2 or more return diffusers for Level 2 ... }");
            prompt.AppendLine("      ],");
            prompt.AppendLine("      \"VAVUnits\": [");
            prompt.AppendLine("        { ... 1 or more VAV units for Level 2 ... }");
            prompt.AppendLine("      ]");
            prompt.AppendLine("    }");
            prompt.AppendLine("    ... CONTINUE FOR ALL REMAINING FLOORS ...");
            prompt.AppendLine("  ]");
            prompt.AppendLine("}");
            prompt.AppendLine();
            prompt.AppendLine("CRITICAL REQUIREMENTS:");
            prompt.AppendLine("1. MANDATORY: Generate components for EVERY SINGLE FLOOR provided in the floor data");
            prompt.AppendLine("2. MANDATORY: Each floor MUST have AT LEAST 3 supply diffusers, 2 return diffusers, and 1 VAV unit");
            prompt.AppendLine("3. ALL X,Y coordinates MUST be real numbers within the floor's boundary polygon points");
            prompt.AppendLine("4. Z coordinates MUST be floor elevation minus 0.5-1.0 for diffusers, minus 1.5-2.0 for VAV");
            prompt.AppendLine("5. Distribute components evenly across the floor area");
            prompt.AppendLine("6. Maintain 6-8 feet minimum spacing between supply and return diffusers");
            prompt.AppendLine("7. Every component MUST have a descriptive 'Notes' field explaining placement reason");
            prompt.AppendLine("8. Do not place all componets in one part of floor make it even");
            prompt.AppendLine();
            prompt.AppendLine("IMPORTANT: Generate a COMPLETE, DETAILED JSON response with ALL floors and ALL components.");
            prompt.AppendLine("RESPOND WITH ONLY THE JSON - NO MARKDOWN CODE BLOCKS, NO EXPLANATIONS, JUST RAW JSON.");

            return prompt.ToString();
        }

        // Parse the raw response string from OpenAI into a PlacementResult. Handles removal of
        // markdown code fences and basic validation of the resulting JSON structure. Adds
        // metadata for project name and timestamp.
        private PlacementResult ParseOpenAIResponse(string response, string projectName, List<FloorExportService.FloorData> floors)
        {
            try
            {
                // Clean the response - remove markdown code blocks if present
                string cleanedResponse = response.Trim();
                if (cleanedResponse.StartsWith("```json"))
                {
                    cleanedResponse = cleanedResponse.Substring(7);
                }
                else if (cleanedResponse.StartsWith("```"))
                {
                    cleanedResponse = cleanedResponse.Substring(3);
                }
                if (cleanedResponse.EndsWith("```"))
                {
                    cleanedResponse = cleanedResponse.Substring(0, cleanedResponse.Length - 3);
                }
                cleanedResponse = cleanedResponse.Trim();

                // Parse the JSON response
                var openAIResult = JsonConvert.DeserializeObject<PlacementResult>(cleanedResponse);

                if (openAIResult == null)
                {
                    throw new InvalidOperationException("Failed to parse OpenAI response");
                }

                // Ensure all required fields are set
                if (openAIResult.Floors == null) openAIResult.Floors = new List<FloorPlacement>();

                foreach (var floor in openAIResult.Floors)
                {
                    if (floor.SupplyDiffusers == null) floor.SupplyDiffusers = new List<ComponentPlacement>();
                    if (floor.ReturnDiffusers == null) floor.ReturnDiffusers = new List<ComponentPlacement>();
                    if (floor.VAVUnits == null) floor.VAVUnits = new List<ComponentPlacement>();
                }

                // Add metadata
                openAIResult.ProjectName = projectName;
                openAIResult.AnalysisDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                openAIResult.AIModel = "gpt-4o";

                return openAIResult;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to parse OpenAI response: {ex.Message}\n\nResponse content:\n{response}", ex);
            }
        }
    }
}
