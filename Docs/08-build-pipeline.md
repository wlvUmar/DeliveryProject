# 08. Build pipeline (editor menu order)

The city is built by menu items under `Delivery/` in the Unity editor. Each stage rebuilds only its own group. Stages depend on the ones before them, so **run them in order**.

## Order
| # | Menu item | Script | What it does |
|---|---|---|---|
| 1 | `Delivery/Stage 1 - Build Roads (seed 2026)` | `Assets/Editor/CityGenerator.cs` | **Creates a new scene** `DeliveryDemo.unity`. Builds roads, the ground (collider removed), `DeliveryCity` with `CityLayout`, and the first cameras. Everything in the scene is replaced. |
| 1b | `Delivery/Stage 1 - Build Roads (next random seed)` | same | As 1, with a new seed. Remember the seed; the other stages depend on it. |
| 2 | `Delivery/Stage 2 - Add Houses (scene seed)` | same | Opens the scene. Adds `Sidewalks`, `Houses`, `Trees`. |
| 3 | `Delivery/Stage 3 - Place Depot and Delivery Spots (scene seed)` | same | Opens the scene. Adds `Spots` (depot + 10 stops). |
| 4 | `Delivery/Stage 4 - Add Van and Demo Controller (scene)` | `Assets/Editor/VanSetup.cs` | Adds `RoadNetwork`, the `Van`, `DeliveryDemoController`, and the cameras. Safe to rerun. |
| 6 | `Delivery/Stage 6 - Add Traffic Lights (scene)` | `Assets/Scripts/TrafficLightSetup.cs` | Adds the `TrafficLights` group. |
| L | `Delivery/Lighting - Add Street Lights (scene)` | `Assets/Scripts/StreetLightSetup.cs` | Adds the `StreetLights` group. |
| X | `Delivery/Export - City as text map (open scene)` | `Assets/Editor/CityTextExporter.cs` | Writes `Docs/data/city-map.txt`: a 47 x 47 text map, a legend, block counts and the post and lamp lists. Read only. The header says whether the scene has unsaved changes. |

- There is no Stage 5 menu item. Stage 5 (van tuning) changes code, not the scene. The car physics test is separate (`Delivery/Car Test - Build Scene`, scene `CarTest.unity`).
- Each menu item saves the scene when it finishes.

## Rules
1. Changing the seed or anything in stage 1 means rerunning **every** later stage.
2. Stage 2 and 3 open the saved scene and rebuild only their own groups.
3. The walker (`07`) is not a menu item. It is created at Play start by `DeliveryDemoController`.
4. Stop Play mode before running any menu item.
5. A menu item that fails to compile does nothing. Check the Console first.

## Debug menu items (read-only or draw-only, safe anytime)
- `Delivery/Debug - Spot Capacity (open scene)`: counts how many spots fit at road gaps 6 to 15. Seed 2026 gives 29 at gap 10 and 19 at gap 15 (greedy, so these are lower bounds).
- `Delivery/Debug - Show Road Graph (open scene)`: draws the lane graph as `RoadGraphDebug` and attaches `RoadGraphOverlay`.
- `Delivery/Debug - Benchmark Road Graph and ACO (open scene)`: times the planner. **Its junction count (692) is wrong**: two-tile avenues make most tiles look like junctions. Do not quote that number.

## Other
- `Delivery/Car Test - Build Scene` (`CarTestSetup.cs`): builds `CarTest.unity`, a separate test of the car physics. It does not touch the delivery city. Rebuild it after any change to its setup.

## Testing a new seed
1. Run Stage 1 with the new seed.
2. Run stages 2, 3, 4, 6 and the lights, in order.
3. Run the compile check and a short Play test.
4. Record the seed, the number of road tiles, the links, the ACO time and the tour length in `10-status-and-decisions.md`.
