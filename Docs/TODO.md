# TODO

Deadline: **Mon 14/12/26, before 2 pm** (Canvas). Task 1 = 60%, Task 2 = 40%.
Brief: `..\..\Course\6CS014_ComplexSystems - Assessment 2026_27_v2.0.pdf` (the `6CS031` docx is a different module).
Task 1 grid: Environment 20%, Agent functionality 50%, Extensions 20%, Presentation 10%.

Compile check on Linux: `bash Tools/check-scripts.sh`.

Tick an item only with a verify label from `CLAUDE.md` (RAN or SEEN). COMPILED is not done.

## 1. Assessment compliance (marks at risk first)
- [x] **ACO must be the workshop version.** Brief, Task 1 section: "You should not implement other versions ... limited to the passing 40% grading range." The van uses `CapacitatedAco` (capacity + 10% random pick), which differs from the workshop. Decided 2026-12-06: workshop ACO + extras. **BUILT, COMPILED** (`DeliveryAgent.Solve` → `AntColonyOptimizer`, then `LoadPlanner`; `CapacitatedAco` removed; 2,000 random load tests pass outside Unity). **RAN 2026-12-06**: full run depot → 10 stops → depot, 5 delivered, 10 collected, load stayed within 0..10, 2,324 m in 236 s, ACO 11 nodes in 18-46 ms. Not yet tested: a road-closure replan with the new planner.
- [x] Gemini chatbot: RAN 2026-12-06. `gemini-3.8-flash` timed out (no answer in 60 s); switched to `gemini-3.5-flash` (about 3 s). Reply included live Open-Meteo weather. Gap (fixed later the same day, see below): it did not know the van's live state (stops left) - add it to the prompt.
- [x] MobileNet: RAN 2026-12-06 on `parcel_sample.jpg`: "crate" 13% -> Parcel - box / crate. Low confidence: the image is squashed to 224 x 224 without the workshop's centre crop; only top 1 is printed (workshop prints top 3).
- [x] Full van run: depot → all stops → depot, with time and distance printed. RAN 2026-12-06 (see above).
- [x] Chatbot and MobileNet brought in line with the workshops (2026-12-06). **MobileNet** (`ParcelRecognizer`): workshop graph normalisation (`FunctionalGraph`), centre crop + resize, top 3 printed as "Prediction n: label (index) - x%". Extra: Softmax in the graph (mobilenetv2-7.onnx outputs raw scores) and the parcel-category mapping. **RAN**: crate 23%, volleyball 11%, packet 10% -> Parcel - box / crate (was 13% top 1). **Chatbot**: workshop `KnowledgeDatabase` with `RetrieveRelevantInfo` keyword matching and the workshop prompt shape ("Here is some knowledge: ... Answer this question: ..."). Extras: keywords per topic, live van state, weather, preferences. **RAN**: "Is the depot open on Sunday...?" retrieved the depot and traffic-light entries; answer "No, the depot is closed on Sunday...".

## 2. City (Environment 20%)
- [x] **Dead ends:** bulb / U-shaped ends replaced by two square corner pieces (`road-bend-square`), a straight kerb. 11 dead ends + 6 street ends at the map edge (34 tiles) in the scene; generator rule `IsStreetEndBend` does the same on a rebuild. SEEN 2026-12-06.
- [x] Review the whole city from screenshots (2026-12-06). Fixed: dead ends, traffic light size and placement, street lamps were missing from the scene (added 50). Open: nothing major seen; ask the user for any area they dislike.
- [x] Traffic light placement: lights only where 3+ real streets meet (spurs to dead ends, warehouses and the depot do not count): 10 junctions, 34 heads on 33 poles. Poles 1 tile tall (were 0.7, too small to see), moved to the kerb corner; heads whose near-side corner is off the map go on the far-side corner (3 were on the grass outside the city). SEEN 2026-12-06.

## 3. Traffic lights in the agent (Extensions 20%)
- [x] Van: stops at red and at amber when it can stop; looks 3 tiles ahead (it used to see the light only 1 tile ahead and ran reds). RAN 2026-12-06: 14 stops, all released at the same junction, 61 s waiting.
- [x] ACO: cost matrix = tiles + `RoadNetwork.SignalWaitTiles` (4) per signal junction entered; the van's path uses the same cost (Dijkstra). ACO algorithm unchanged. RAN 2026-12-06.
- [x] Console line when the van stops/goes at a light, and a "Traffic light stops" line in the run report. RAN.

- [x] Van stops before the light, not after it: stop line 1.5 tiles from the junction centre (was 1.0, user said still too close; front now about 0.6 tiles behind the junction edge); look-ahead 6 tiles; slows down when a green is about to end. SEEN + RAN 2026-12-06 (7 stops, none crossed on red).
- [x] Stop placement rules: no pickup/delivery within 3 tiles of a junction with lights, not at a crossing, one stop per road tile (Stage 3). RAN 2026-12-06. Stops moved, so the route differs from earlier runs.

## 4. Debug and visual tools
- [x] **ACO view (V)**: `AcoView.cs`. Replays the last plan round by round: a line per pair of ACO nodes, drawn along its road route (cheapest legal route from `RoadNetwork.CostSearch`, not straight; changed after user feedback), thicker and redder with more pheromone; best tour so far in green; numbered node pins; round counter and legend on screen. First 15 rounds at 3/s, then 20/s. Data from a read-only `AntColonyOptimizer.OnTrailUpdated` event (ACO logic unchanged), recorded in `DeliveryAgent.LastAco`. Replays again after each replan. **SEEN** 2026-12-06 (`Screenshots/aco-cam-round1.png`, `aco-view-final.png`).
- [x] **All stops and possible stop tiles (P)**: `SpotsView.cs`. Beacons coloured by job (blue depot, purple warehouse, orange delivery, green pickup, grey done) with labels, a line to the road tile the van parks on, and small squares on every sidewalk tile: green = 365 tiles that pass the stop rules, red = 169 excluded (near lights or at a crossing). Candidate lists are stored by Stage 3 (`CityLayout.SpotCandidates`, `SpotRejected`); Stage 3 re-run, same stops. **SEEN** 2026-12-06 (`spots-view.png`, `spots-cam.png`).
- [x] **Dashcam (K)**: van camera + workshop MobileNet confirm traffic lights; colour from the lit lamp pixels; the van brakes on what the camera sees, signal system as backup (user decision). RAN: 9/9 red stops seen by the camera, 8/9 greens, 0 wrong colours, no red crossed. SEEN: inset with box. Details in `Docs/03`.
- [x] Add the new keys to the help panel (`/`): V, P, K.

## 5. Extensions (pick what time allows)
- [x] Image recognition result passed to the chatbot: the live status in every prompt includes "last scanned parcel: <category> (MobileNet top 3: ...)". **RAN** 2026-12-06: asked "what kind of parcel did I just scan?", answer "...the last scanned parcel was a box / crate."
- [ ] Weather (already fetched) changes route cost or speed.
- [ ] Other vehicles / safety-zone slowdown (brief example) — only if time.
- [ ] Fix known bugs: stuck after closure (`Docs/10`). Two stops on one tile: fixed in code with the ACO change (shared node), NOT RAN.

## 6. Hand-in
- [ ] Narrated video, about 5 min, show console output.
- [ ] Slides: replace the "[Insert screen recording]" placeholders.
- [ ] Assets and Tutorials Used: fill the tutorials section.
- [ ] Task 2: tutor-agreed title; trim to about 1,500 words (now ~1,557).
- [ ] Unity zip rebuilt after the final build (exclude Library, Temp, Logs, obj, Screenshots, API key files).
- [ ] Update `Docs/10` (out of date since 22 Nov).

## Done 2026-12-06 (code tidy-up and speed)
- [x] UK light sequence with red and amber, 24 s cycle; van slows early when the dashcam sees red (RAN: 10/10 stops and greens seen by the camera, 0 wrong, no red crossed).
- [x] Scripts moved into system folders (City, Traffic, Van, Route Planning, AI, App and UI, Cameras, Debug Views); short names replaced with 2-3 word names in all 31 scripts (COMPILED, RAN).
- [x] `Docs/LEARNING-GUIDE.md`: concepts and systems in reading order.
- [x] Unused packages removed (10); Play starts without a script reload (about 2 s, was 16 s).
- [x] Dashcam fixed (no turning); van stops 5.6 m before the light, which sits at the top of the camera picture; no early crawl (RAN, SEEN).
- [x] Scene: Stage 9 optimiser (static batching, no shadows on flat things); 102 lamp point lights replaced by lens discs; MSAA 2x, 2 shadow cascades, VSync on.

## Traffic cars (extension, Docs/15)
- [x] 60 traffic cars: car-following, crossing booking, lights, no overlaps (RAN, 2026-12-06).
- [x] Dashcam confirms the vehicle in front with MobileNet (region proposal) and draws a box on the K picture (RAN).
- [ ] Add the Kenney car-kit (CC0) to "Assets and Tutorials Used".
- [ ] Add to "Assets and Tutorials Used": **"Generic passenger car pack" by Comrade1280**, Sketchfab, Creative Commons (credit the author): https://sketchfab.com/3d-models/generic-passenger-car-pack-20f9af9b8a404d5cb022ac6fe87f21f5 (traffic cars and the van; note also in `Assets/Art/GenericCars/CREDITS.txt`).
- [ ] Task 2 report: mention the measured limit (low-poly cars from behind are not recognised; domain shift). Numbers in Docs/15.

## Ideas for later (not part of the brief)
- **Video outro: staged nuclear blast** (user idea, 2026-12-06). A separate cinematic only for the end of the video, not part of the simulation: bright flash, expanding fireball and mushroom cloud (Unity particle systems), a shockwave ring, camera shake, then buildings and cars thrown outwards. Realistic look is hard; a stylised low-poly version to match the Kenney art is about half a day to a day. Pre-break the buildings into pieces, or push whole objects with physics at the moment of the blast. Do it only after the hand-in items are done.
