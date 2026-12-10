# 08. Build pipeline (editor menu order)

The city is built by menu items under `Delivery/` in the Unity editor. Each stage rebuilds only its own group. Stages depend on the ones before them, so **run them in order**.

## Order
| # | Menu item | Script | What it does |
|---|---|---|---|
| 1 | `Delivery/Stage 1 - Build Roads (seed 2026)` | `Assets/Editor/City Builder/CityGenerator.cs` | **Creates a new scene** `DeliveryDemo.unity`. Builds roads, the ground (collider removed), `DeliveryCity` with `CityLayout`, and the first cameras. Everything in the scene is replaced. |
| 1b | `Delivery/Stage 1 - Build Roads (next random seed)` | same | As 1, with a new seed. Remember the seed; the other stages depend on it. |
| 2 | `Delivery/Stage 2 - Add Houses (scene seed)` | same | Opens the scene. Adds `Sidewalks`, `Houses`, `Trees`. |
| 3 | `Delivery/Stage 3 - Place Depot and Delivery Spots (scene seed)` | same | Opens the scene. Adds `Spots` (depot + 10 stops). |
| 4 | `Delivery/Stage 4 - Add Van and Demo Controller (scene)` | `Assets/Editor/Test Scenes/VanSetup.cs` | Adds `RoadNetwork`, the `Van`, `DeliveryDemoController`, and the cameras. Safe to rerun. |
| 4b | `Delivery/Stage 4b - Replace Van Model (scene)` | `Assets/Editor/Test Scenes/VanSetup.cs` | Swaps only the van model (white minivan from Stage 7a) and keeps the van's settings; sets its half length and stop line. |
| 6 | `Delivery/Stage 6 - Add Traffic Lights (scene)` | `Assets/Scripts/Traffic/TrafficLightSetup.cs` | Adds the `TrafficLights` group. |
| L | `Delivery/Lighting - Add Street Lights (scene)` | `Assets/Scripts/Traffic/StreetLightSetup.cs` | Adds the `StreetLights` group. |
| 7a | `Delivery/Stage 7a - Build Generic Car Prefabs` | `Assets/Editor/City Builder/GenericCarPrefabs.cs` | One-off: builds the 10 car prefabs from the Generic Passenger Cars FBX. |
| 7 | `Delivery/Stage 7 - Add Traffic Cars (scene)` | `Assets/Editor/City Builder/TrafficCarSetup.cs` | Adds the `TrafficCars` group (60 cars, generic car prefabs from Stage 7a; Kenney cars if those are missing). |
| 1d | `Delivery/Stage 1d - Add Road Markings` | `Assets/Editor/City Builder/RoadMarkings.cs` | Paints white road markings from `CityLayout.Roads`: edge lines on the outer edge of each street, a dashed centre line, and a thicker stop line on the inbound lane at each signal junction. One mesh (`Assets/Art/Road/RoadMarkings.asset`) and one material (`Assets/Art/Road/RoadMarking.mat`). Re-runnable. Run after Stage 1c. |
| 7b | `Delivery/Stage 7b - Add Car Colliders (scene)` | `Assets/Editor/City Builder/CarSensors.cs` | Adds a box collider and a kinematic Rigidbody to every car prefab in `Assets/Art/GenericCars/Prefabs` (the cars are spawned from these when Play starts) and to the van in the scene. Kinematic: code still moves the cars; physics does not. Used by the proximity sensor. Re-runnable. Run after Stage 7a when the car pack changes. |
| 9 | `Delivery/Stage 9 - Optimise Scene (static batching, shadows)` | `Assets/Editor/City Builder/SceneOptimizer.cs` | **Run last**, and again after any stage that rebuilds a group. Marks the city groups that never move as static (Unity merges them into fewer draw calls) and turns off shadows on flat things (roads, sidewalks, ground, stop markers). Saves the scene. |
| X | `Delivery/Export - City as text map (open scene)` | `Assets/Editor/City Builder/CityTextExporter.cs` | Writes `Docs/data/city-map.txt`: a 47 x 47 text map, a legend, block counts and the post and lamp lists. Read only. The header says whether the scene has unsaved changes. |

- There is no Stage 5 menu item. Stage 5 (van tuning) changes code, not the scene. The car physics test is separate (`Delivery/Car Test - Build Scene`, scene `CarTest.unity`).
- Each menu item saves the scene when it finishes.

## One-click rebuild (added 2026-12-09)
- `Delivery/Rebuild City (new seed, all stages)` (`Assets/Editor/City Builder/CityRebuild.cs`) runs stages 1, 1b, 2, 3, 4, 4b, 6, L, 7, 1d, 7b and 9 in order. The seed is the last seed plus one (stage 1's "next random seed" rule). Stage 7a (car prefabs) is not run.
- It replaces `DeliveryDemo.unity`. Stop Play and save any scene changes first.
- The N key in Play does not rebuild the city. It only changes the traffic and van seeds (`RunSeeds`).
- Verified 2026-12-09: all 12 stages ran, seed 2027, no errors. The city was checked in Play.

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

- **Stage 1c - Plain Asphalt Roads (scene)** (`Editor/City Builder/PlainAsphalt.cs`): the city uses one tile per lane, but each Kenney road piece is a whole two-lane road, so lanes got T-junction pieces and junctions crossroad pieces, whose corner kerb squares showed up in the middle of the road. The dead-end rows (road-bend-square) and the rounded corners (road-bend, which left grass showing in the outer corner) are included. This swaps those tiles' mesh for a flat square of plain asphalt (same colour texture and asphalt spot as Kenney's piece). Stage 1 calls it too. Safe to run again (2026-12-06).
