HVAC AI Autoconnect1

====================

Overview
--------
`HVAC AI Autoconnect` is a Revit add-in that automates placement and simplified connection of HVAC components (VAV units, supply and return diffusers) using AI-assisted analysis. It extracts floor geometry from a Revit model, asks an OpenAI model (GPT-4o) to propose optimal component placements per floor, saves the AI-generated placement file, and then places families and creates simplified duct runs in the Revit document. The tool also provides UI windows for progress streaming and vertical adjustment before finalizing connections.

Problem it solves
-----------------
Manual HVAC layout and initial duct routing are repetitive and time-consuming, especially for preliminary design and zoning. This tool addresses those tasks by:

- Extracting building floor boundaries and level data automatically.
- Generating recommended diffuser and VAV locations using an AI model that follows simple HVAC design rules.
- Automatically placing family instances in the Revit model and performing simplified duct connections between VAVs and diffusers.
- Providing a UI to monitor progress and adjust vertical offsets before committing placements.

How it works (high level)
-------------------------
1. Export floor geometry
   - `FloorExportService` collects floor-level geometry and level elevations and exports a `_FloorData.json` file.

2. AI analysis
   - `OpenAIPlacementService` loads the `_FloorData.json`, builds a detailed prompt with HVAC placement rules, and sends it to an OpenAI chat model (GPT-4o).
   - The service streams the AI response into a `ProgressWindow` UI and expects a strict JSON response describing placements per floor.
   - The placement result is saved as `_HVACPlacement.json` next to the floor export.

3. Place components
   - `HVACPlacementService` reads the `_HVACPlacement.json`, locates or matches family symbols in the project, activates them (if needed), and creates family instances at the provided coordinates on matching Revit levels.

4. Adjust and connect
   - `VerticalAdjustmentWindow` allows the user to fine-tune Z offsets for placed components.
   - `HvacConnectionService` scans for VAVs and diffusers, attempts to locate MEP connectors, and creates simplified duct runs between components. The service logs progress and attempts safe fallbacks when connectors or types are missing.

Files of interest
-----------------
- `FloorExportService.cs` – exports floor/level geometry into JSON.
- `OpenAIPlacementService.cs` – builds prompts, calls OpenAI, and parses placement results.
- `HVACPlacementService.cs` – creates family instances based on AI placements.
- `HvacConnectionService.cs` – creates simplified duct routes between VAVs and diffusers.
- `ProgressWindow.xaml.cs`, `VerticalAdjustmentWindow.xaml.cs` – UI windows for streaming progress and vertical adjustment.

Requirements and dependencies
-----------------------------
- Revit API (runs as a Revit add-in)
- .NET 8 / C# 12 (project targets .NET 8)
- NuGet packages used in the project: `Newtonsoft.Json`, OpenAI client packages compatible with the API usage in the code.
- OpenAI API key with access to a model used in the code (the project references `gpt-4o`).
- Typical Revit families for VAV, supply and return diffusers installed or available in the project (matching family/type names improve placement success).

Configuration
-------------
1. Install required Revit families (or adjust family/type name constants in `HVACPlacementService.cs`).
2. Provide an OpenAI API key (how to provide the key depends on the host UI you use; the code expects an API key string passed to `OpenAIPlacementService.GenerateOptimalPlacementsAsync`).
3. Build the add-in and ensure `HVACAutoConnect.addin` is installed in Revit's add-in folder.

Usage
-----
1. In Revit, run the add-in command (the exact menu location depends on the add-in registration).
2. Export floor data: the add-in will generate a `_FloorData.json` file containing floor polygons and levels.
3. Start AI analysis: the tool will send the floor data to OpenAI and stream the response in the `ProgressWindow`.
4. Review and save placement JSON: the tool writes a `_HVACPlacement.json` file.
5. Place components: the add-in places family instances per the JSON.
6. Adjust vertical positions (optional) using the vertical adjustment window and save.
7. Create simplified duct connections. Review logs for any components that failed to connect.

