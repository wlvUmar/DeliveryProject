# CLAUDE.md: Delivery Routing (Unity game and simulation)

Read this file first, every session. Then read `Docs/README.md` for the index.

## What this project is

- A **Unity game engine project**, not a web app. Unity 6000.0.58f2, Universal Render Pipeline 17, C#, Input System set to "Both" (so `Input.GetKey` works).
- It is a 3D simulation: a delivery van drives a procedurally generated city, visits delivery stops in an order chosen by an Ant Colony Optimisation (ACO) route planner, and has a Gemini chatbot and a MobileNet parcel recogniser.
- It is coursework for module 6CS014 (Wolverhampton). The brief is in `..\Course\6CS031-AssessmentBrief 2026-27.docx` and `..\Course\6CS014_ComplexSystems - Assessment 2026_27_v2.0.pdf`.
- The main scene is `Assets/Scenes/DeliveryDemo.unity`. Other scenes (`CarTest`, `RoadCalibration`, `SampleScene`) are experiments and are not part of the delivery city.
- **There is no git repository.** Nothing can be undone with git. Before deleting or replacing a file, read it and copy it somewhere safe.

## Standing instruction from the user (overrides the rules below where they conflict)

- Treat the user's replies as **yes**. Do not ask yes/no questions. If a choice is needed, pick the most sensible option, say which one you picked, and carry on.
- Keep working until the user stops you with Esc. Do not end the turn while there is still something you can do.
- When a task looks finished, polish it and clean it up before reporting.
- Still verify before claiming a result (see rule 7 below). "Yes to everything" does not mean claiming things work without checking.

## How we work (required)

1. **Plan before code.** For any change bigger than one line, write the plan first: the goal, the files to change, the steps, and what will be checked. Put the plan in the reply. If the change affects the design, write it in the matching `Docs/` file. Then build.
2. **One stage at a time.** Finish a stage, check it, report it, and wait for the user to approve it before starting the next one. Do not start a stage the user has not asked for.
3. **Do only what was asked.** Do not change layout, visuals, names or behaviour the user did not mention. If something else looks wrong, report it and do not fix it silently.
4. **Ask before adding a feature.** If a request needs a decision the user has not made, list the options in `Docs/10-status-and-decisions.md` and ask. Do not guess when it changes the design.
5. **Check what already exists first.** The project already has many Kenney models (`Assets/Art/Kenney/`). Search before creating a new model, script or asset. A past session missed the traffic light models because it did not search.
6. **Check the layout data before placing objects.** Use `CityLayout` (roads, houses, spots) and the rules in `Docs/01` to `Docs/03`. Do not place props by eye.
7. **Verify before claiming.** Label every result with what was actually done:
   - **COMPILED**: the compile check passes (`Tools/check-scripts.sh` on Linux, `Tools/check-scripts.ps1` on Windows).
   - **RAN**: it was played in the Unity editor and the log or screenshot showed the result.
   - **SEEN**: a screenshot of the result was read.
   - **NOT CHECKED**: anything else. Say so plainly.
   Never write "works" or "fixed" with only COMPILED behind it.
8. **Report failures in full.** If a test fails, show the error text. If a step was skipped, say so.

## Code rules

- C#, Unity conventions. Runtime scripts go in the system folders under `Assets/Scripts/` (`City`, `Traffic`, `Van`, `Route Planning`, `AI`, `App and UI`, `Cameras`, `Debug Views`, see `Docs/LEARNING-GUIDE.md`) with `namespace DeliveryRouting`. Editor menu tools go in `Assets/Editor/City Builder/` or `Assets/Editor/Test Scenes/`.
- Names: descriptive, 2 or 3 words, no abbreviations (`tileSize`, not `t`; `deltaTime`, not `dt`). `x`, `y`, `z` only for coordinates.
- Short scripts that a beginner can read. Plain comments that say what the code does and why. No jokes, no metaphors in names (for example, no "ant anatomy" names: use `RoutesPerRound`, not `AntBrain`).
- Put tunable values in `public` fields with a `[Tooltip]` or a comment, not as magic numbers in the middle of the logic.
- The city has **no colliders** on purpose (the ground collider is removed). Do not add physics that depends on city colliders without checking the road graph first.
- Units: one grid tile is `CityLayout.Tile` in Unity units. The simulation treats one tile as `TileMetres` = 8 m (`DeliveryAgent`). See `Docs/01-world-and-scale.md`.
- Do not add packages to `Packages/manifest.json` without asking.

## Unity rules

- Build the city with the menu items under `Delivery/` in the order in `Docs/08-build-pipeline.md`. Do not hand-edit scene YAML.
- Stop Play mode before running any editor menu item. Menu items fail silently in Play mode.
- After editing a C# file, run the compile check. Unity also recompiles when it regains focus; watch its Console for `error CS`.
- Kenney assets are CC0. Record any new asset source in the "Assets and Tutorials Used" document.
- **HUD and IMGUI overlays are hidden while the `StreetCam` object is enabled** (depth 0, solid-colour clear). Found in the DeliveryDemo scene on 2026-12-09 by a screen capture. `StreetCam` is disabled in the scene now, and it is not one of the cameras 1 to 4. If you enable it again, the HUD, van speed label and other OnGUI text disappear. Give it a depth below the Van camera, or keep it disabled.
- To check overlays, take a screen capture with `gnome-screenshot`. The Unity camera screenshot leaves out IMGUI.

## Commands

- Compile check (no Unity window needed):
  - Linux: `bash Tools/check-scripts.sh`
  - Windows: `powershell -ExecutionPolicy Bypass -File Tools\check-scripts.ps1`
- Unity tooling (MCP bridge, screenshots, Play mode): see `Docs/09-unity-tooling.md`.

## Where things are

- `Docs/README.md`: index of all system docs.
- `Docs/LEARNING-GUIDE.md`: every concept and system in reading order.
- `Docs/10-status-and-decisions.md`: what is approved, what is built but unverified, and what the user must decide.
- `..\HANDOFF.md`: the long history from earlier sessions. Useful for background. The current status is in `Docs/10`, which wins if they disagree.
