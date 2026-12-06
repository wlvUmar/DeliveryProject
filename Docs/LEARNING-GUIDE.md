# Learning guide: how the delivery simulation works

This guide is for learning the project well enough to explain it in the video and rebuild it without help. Read it top to bottom once. Then read the code in the folder order below (`City` first, `Debug Views` last). Unity lists the folders alphabetically, so use this list for the order. Each section says:

- **Idea**: the concept in one or two sentences.
- **Where**: the file and the functions to read.
- **Try it**: a small change to make in Unity to see it work. Undo it afterwards.
- **Rebuild it**: what you would need to write it yourself.

The folders are listed here in the order data flows: city, then traffic, then the van, which uses the route planner, the AI, the app, the cameras and the debug views.

```
Assets/Scripts/
  City              the grid, the roads, which moves are legal, shortest paths
  Traffic           traffic light timing, the light models, street lamps
  Van               the delivery van's driving and its job list
  Route Planning    the workshop ACO, and the load planner extension
  AI                MobileNet (parcels and dashcam), Gemini chatbot, knowledge base
  App and UI        the main controller, buttons, panels, day and night
  Cameras           camera switching, free camera, the walking character
  Debug Views       V (ACO), P (stops), the road graph overlay, route line
Assets/Editor/
  City Builder      the menu items that generate the city (Docs/08), the optimiser, the text map export
  Test Scenes       the van setup and the separate car physics test
```

---

## 1. The tile grid (Docs/01)

- **Idea:** the city is a 47 x 47 grid of square tiles. Everything is placed on whole tiles `(x, z)`. World position = `(x, 0, z) * CityLayout.Tile`. The simulation pretends one tile is 8 m (`DeliveryAgent.TileMetres`).
- **Where:** `City/CityLayout.cs`: the lists of road tiles, house lots, spots (stops), warehouses. Every later stage reads this one object instead of guessing from object names.
- **Try it:** run `Delivery/Export - City as text map`, then open `Docs/data/city-map.txt`. It is the whole city as letters.
- **Rebuild it:** a `MonoBehaviour` holding `List<Vector2Int>` fields, saved in the scene.

## 2. Procedural city generation (Docs/02, Docs/04, Docs/08)

- **Idea:** streets sit on a lattice every 9 tiles (`StreetPitch`), 2 tiles wide. Some lattice edges are left out at random (seeded, so the same seed gives the same city), dead ends are kept short, and only the biggest connected piece is kept. Then houses fill the gaps, then stops are placed with rules.
- **Where:** `Editor/City Builder/CityGenerator.cs`
  - roads: `GenerateRoads`, `BuildLattice`, `AddLatticeEdge`, `LargestPiece`;
  - choosing a road model per tile: `OpeningsOf` (which sides connect), `PickPiece`, `Rotate`;
  - houses: `AddHouses`, `PickBuilding`, `PlaceFitted`;
  - stops: `PlaceSpots`. Its hard rules: not within 3 tiles of a traffic light, never inside a crossing, one stop per road tile.
- **Concepts to learn:** seeded random numbers (`System.Random(seed)`), flood fill / breadth-first search (connected pieces), bit masks for the 4 sides of a tile.
- **Try it:** `Delivery/Stage 1 - Build Roads (next random seed)` then Stages 2, 3, 4, 6, L, 9 (Docs/08). A new city.

## 3. The road graph: which moves are legal (Docs/02, Docs/13)

- **Idea:** every road tile is a node. A step to a neighbouring tile is an edge, but only if it is legal: UK left-hand lanes (each 2-wide street has one lane per direction), no lane changes along a street, U-turns only at dead ends. Small local streets are made one-way so the whole network stays connected.
- **Where:**
  - `City/RoadGraph.cs`: `CanStep` (the lane rule for one step), `SignalArms` (counts real streets at a crossing).
  - `City/OneWayRules.cs`: gives every local street one direction with a depth-first search (Tarjan's bridge idea: a graph without bridges can be made one-way and still reach everywhere).
  - `City/RoadNetwork.cs`: combines both, plus closed roads (B key). `CanDrive`, `BlockRoad`, `WouldTrap`.
- **Concepts:** directed graph, strongly connected (every tile can reach every other), bridges.
- **Try it:** in Play, press **G** (the road graph overlay, `RoadGraphOverlay`): arrows show the legal directions.

## 4. Shortest paths: BFS and Dijkstra (Docs/02, Docs/03)

- **Idea:** to know how far stop A is from stop B by road, search the graph from A.
  - Breadth-first search (`Search`): every step costs 1, so the first time you reach a tile is the shortest.
  - Dijkstra (`CostSearch`): steps can cost different amounts. Entering a traffic-light junction costs extra (the expected wait), so routes avoid lights when a detour is cheap.
  - `Path(from, to)` follows the `parent` links back from `to` to get the tiles in order.
  - `CostMatrix` runs the search from every stop and fills a table: cost from stop i to stop j. This table is what the ACO reads.
- **Where:** `City/RoadNetwork.cs`.
- **Rebuild it:** a queue (BFS) or a priority queue / "pick the cheapest unfinished tile" loop (Dijkstra), a `Dictionary<Vector2Int, double>` of costs, and a `Dictionary<Vector2Int, Vector2Int>` of parents.

## 5. Traffic lights (Docs/03)

- **Idea:** one shared clock. Every light computes its state from `Time.time`, so no light needs to talk to another. UK sequence: green 8 s, amber 3 s, red 11.5 s, red and amber 1.5 s (24 s cycle). North-south is half a cycle behind east-west, which leaves a short all-red gap at each change.
- **Where:**
  - `Traffic/TrafficSignals.cs`: `StateFor` (the state now), `GreenSecondsLeft`, `SecondsInState`, `SameMeaning` (red and amber counts as stop), `IsSignalTile`.
  - `Traffic/TrafficLightSetup.cs` (editor menu, Stage 6): which junctions get lights (3 or more real streets, `SignalArms`), where each pole stands (on the kerb corner, facing the traffic it controls), the lens discs (`MakeLamp`).
  - `Traffic/TrafficLightVisual.cs`: switches the three lenses each frame.
- **Concepts:** modular arithmetic (`Time.time % CycleSeconds`), state machine.
- **Try it:** change `GreenSeconds` in `TrafficSignals.cs` to 3 and watch the van stop more often.

## 6. Driving the van (Docs/05)

- **Idea:** the van follows a line through the centres of its route tiles, rounded at corners. Each frame it aims at a point a little ahead on that line (pure pursuit), and sets its speed from three limits, taking the lowest:
  1. the speed limit (`SpeedLimit`);
  2. slower before corners (`TargetSpeed`, `CornerSpeedFactor`);
  3. a traffic light ahead (`SignalSpeedCap`).
- **Braking physics:** to stop in distance `d` with deceleration `a`, the fastest you may go now is `v = sqrt(2 a d)`. That one formula gives smooth stops at the line. `MaxBrake` is the hard (backup) braking, `ComfortBrake` the gentle one used when the dashcam saw the light early.
- **Where:** `Van/DeliveryAgent.cs`
  - setup and planning: `BeginDeliveries`, `Solve`, `Replan`, `BuildPath`;
  - each frame: `Update` (steer, speed, move), `ClampToLane`, `CheckForStall`;
  - lights: `SignalSpeedCap`, with the stop line `StopLineTiles` (1.5 tiles before the junction) and the look-ahead `SignalLookAheadTiles` (6);
  - jobs: `Arrive`, `VisitWarehouse`, `LoadFromStock`, `StartDwell`, `Finish`, `ReportMetrics`.
- **Note:** `Van/CarController.cs` is a separate physics car (WheelColliders, keys W/A/S/D) for the `CarTest` scene. The delivery van does not use physics.
- **Try it:** in the van's Inspector, set `ComfortBrake` to 1.5 and watch it stop late and hard.

## 7. Ant Colony Optimisation: the stop order (Docs/06) - core feature

- **Idea:** the travelling salesman problem: visit all stops once and come back, as short as possible. Ants build tours one stop at a time. From stop i, an ant scores every unvisited stop j with the weight `trail[i,j]^alpha * (1/cost[i,j])^beta` and goes to the highest score (as in the workshop; textbook ACO instead picks at random in proportion to the weights). After a round, every trail fades (`* (1 - rho)`), and each ant adds `Q / tourLength` to the legs it used. Short tours get more trail, so later ants follow them. The best tour found is the answer.
- **Where:** `Route Planning/AntColonyOptimizer.cs`, written to follow the workshop: `Solve` (the rounds), `BuildTour` (one ant), `ChooseNextNode` (the choice rule), `TourLength`, `RotateToStart`. Parameters with their workshop names: `RoutesPerRound` (TotalNumAnts), `Rounds` (IterationThreshold), `TrailWeight` (alpha), `DistanceWeight` (beta), `TrailDecayRate` (rho), `TrailDepositAmount` (Q).
- **Input:** the cost table from section 4. **Output:** the order of stops.
- **Try it:** press **V** in Play. Line thickness and colour (blue to red) show the trail on each leg, round by round; the green line is the best tour so far. Set `Rounds` to 2 and see a worse route in the log.
- **Rebuild it:** two `double[n,n]` arrays (trail, cost), a loop over rounds, a loop over ants, and the choice rule above.

## 8. Load planning: an extension, not part of the ACO (Docs/14)

- **Idea:** the van carries at most 10 parcels. Deliveries need a parcel on board; pickups need free space. After the ACO has chosen the order, `LoadPlanner` walks that order with a running load count and adds a warehouse visit only where the van would run out of parcels or space.
- **Where:** `Route Planning/LoadPlanner.cs`: `Plan`, `Visit`, `NearestWarehouse`. The van does the same arithmetic in `DeliveryAgent.VisitWarehouse`.
- **Why separate:** the brief caps the mark at 40% for "other versions" of the workshop algorithms. Keeping the ACO exactly as taught and adding the load rules as a separate, labelled step keeps the ACO a workshop version.

## 9. MobileNet image recognition (core feature)

- **Idea:** MobileNetV2 is a neural network trained on ImageNet (1,000 object classes). Give it a 224 x 224 picture, it returns 1,000 probabilities. The project follows the workshop: centre-crop the image to a square, resize to 224, scale the colours as the model expects, run the model, apply softmax, print the top 3.
- **Where:** `AI/ParcelRecognizer.cs`: `EnsureLoaded` (builds the model graph: input, colour scale and shift, the network, softmax), `Classify` (crop, resize, run, top 3), `MapToParcelCategory` (ImageNet label to a parcel type), `ConfidenceOf` (probability of one label).
- **Concepts:** convolutional neural network, softmax, pre-processing must match training, Unity Inference Engine (`Functional` graph, `Worker`).
- **Try it:** the Recognise button scans `parcel_sample.jpg`; the console prints the top 3.

## 10. The dashcam: MobileNet sees the traffic lights (Docs/03) - extension

- **Idea:** a small camera on the van renders 640 x 360 pictures 4 times a second. ImageNet has a "traffic light" class but no red/green classes, so it is done in two steps:
  1. **Colour:** find groups of very bright, strongly coloured pixels (a lit lens). Their hue says red, amber or green (`FindLampGroups`, a flood fill).
  2. **Check:** cut a square around each group and ask MobileNet. It only counts if MobileNet says "traffic light" (at least 15%). This stops, for example, a red car or a sunset counting as a red light.
- **Decision:** a red or amber sighting makes the van brake gently (`ComfortBrake`) once it needs to, about 20 m before the line, and stop 5.6 m before the light. The camera is fixed (it never turns): its view (60 degrees, tilted up 14) is set so that at the stop line the light sits just inside the top edge of the picture, so the van can watch it turn green. If the camera missed, the signal system brakes it hard (backup), and the log says so. The run report counts camera vs backup.
- **Where:** `AI/DashCam.cs` (`LateUpdate` places the camera on the van's front and takes pictures, `Analyse`, `FindLampGroups`, `CropAround`, `TryGetSeen`, the K-key picture in `OnGUI`); the decision is in `DeliveryAgent.SignalSpeedCap`.
- **Concepts:** perception -> decision -> safety backup; HSV colour (hue, saturation, brightness).
- **Try it:** press **K** in Play to see what the van sees, with a box around the confirmed light.

## 11. The Gemini chatbot (core feature)

- **Idea:** retrieval-augmented generation in its simplest form. Find the pieces of a small knowledge base whose keywords appear in the question, add the van's live state and the weather, and send it all with the question to Gemini. The model answers using that knowledge.
- **Where:**
  - `AI/KnowledgeDatabase.cs`: the topics and keywords; `RetrieveRelevantInfo` (keyword match, as in the workshop).
  - `AI/DeliveryChatbot.cs`: `Ask` / `AskRoutine` (the web request to Gemini), `BuildPrompt` (the workshop prompt shape), `FetchWeather` / `ParseWeather` (Open-Meteo), `LearnPreference` (remembers "I prefer ..."), `ReadApiKey` (from `StreamingAssets/gemini_api_key.txt`, never in the code).
  - `App and UI/DeliveryDemoController.cs`: `LiveStatusForChatbot` (stops left, load, next stop, closures).
- **Concepts:** REST request with JSON (`UnityWebRequest`, coroutine), prompt building, API keys kept out of code.
- **Try it:** ask "how many stops are left?" during a run.

## 12. The app, the UI and the cameras

- `App and UI/DeliveryDemoController.cs` (+ `.Ui.cs`, same class in two files): starts the run (Space), handles the keys (B close the road ahead, V, P, K), builds the panels and buttons, and adds the debug views at startup.
- `App and UI/DayNightCycle.cs`: dims the sun and lights the street lamps.
- `Cameras/CameraSwitcher.cs`: number keys show one camera at a time. `CameraRig.cs`: free camera and follow-the-van. `WalkCharacter.cs`: walk the city on foot.
- **Concepts:** Unity's `Update` / `LateUpdate` / `OnGUI` order, `[SerializeField]` and public fields in the Inspector, partial classes.

## 13. Debug views

- **V** `Debug Views/AcoView.cs`: the ACO trail per round and the best tour, drawn along the real roads (`RoadPaths` uses the same Dijkstra as the planner).
- **P** `Debug Views/SpotsView.cs`: every stop as a coloured beacon (blue depot, purple warehouse, orange delivery, green pickup, grey done), and every tile the generator considered (green allowed, red rejected).
- **G** `RoadGraphOverlay.cs`: legal directions. `RouteHighlight.cs`: the van's planned route line.

## 14. Performance (Docs/08, Stage 9)

- **Static batching:** parts that never move are marked static, so Unity merges ~1,800 objects into a few big meshes and draws them in fewer calls (`Editor/City Builder/SceneOptimizer.cs`).
- **Shadows:** flat things (roads, sidewalks) do not cast shadows; every shadow caster is drawn twice.
- **No real lights for lenses:** the traffic lamps are unlit discs, not 102 point lights.
- **Editor:** "Enter Play Mode Options" skips the script reload when pressing Play (safe because no script keeps static data that changes), so Play starts in about 2 s instead of 16 s. MSAA 2x, 2 shadow cascades, VSync on.

---

## Suggested order to rebuild it yourself

1. A grid and a hand-made road list; draw cubes for roads.
2. BFS between two tiles; draw the path.
3. The workshop ACO on a cost table of 5 points; print the order.
4. Join them: cost table from BFS, ACO order, a cube that moves along the path.
5. Speed control with `v = sqrt(2 a d)` and a light that cycles on a timer.
6. MobileNet on one picture (workshop), then the chatbot (workshop).
7. Only then: lane rules, one-way streets, the load planner, the dashcam, the debug views.
