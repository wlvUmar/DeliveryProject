# 10. Status and decisions

This is the **current** status. It was rebuilt on 2026-11-19 from `..\HANDOFF.md` and the code. When the two disagree, the code wins, and the disagreement is noted here.

Labels: **APPROVED** (user said so), **BUILT** (compiles or built, not approved), **VERIFIED** (run in Play or seen in a screenshot, see `CLAUDE.md`), **UNVERIFIED** (not checked).

## Stages
| Stage | What | Status |
|---|---|---|
| 1 | Roads, seeded (now seed 2028; 2026 had only one dead end, so no room for 4 warehouses, 2026-11-21) | APPROVED ("looks fine") for the old one-tile layout. REBUILT 2026-11-21 for two-tile two-way local streets and turning heads (`13`). BUILT in code; checked by a Python port (1,000 seeds, 0 failures), NOT run in Unity. Build menus must be run again from Stage 1. |
| 2 | Sidewalks, houses, trees | APPROVED ("great approved") |
| 3 | Depot and delivery spots | Placement OK'd by the user. Not formally approved. |
| 4 | Van on lanes, cameras, overlays | User said "stage 4 pass". Known issues below. |
| 5 | Van physics tuning | User said the physics feel is good. No changes kept. |
| 6 | Traffic signals and posts | BUILT, UNVERIFIED in Play. Stage 3 (2026-11-21): one head per arm on the near-side kerb (`13` R4.1, R4.2, `03`). Built, not checked in Unity. |
| L | Street lamps (170) | BUILT, close-up UNVERIFIED, not approved |
| D | Day and night, route line (T), van dwell (2 s), restart and day/night buttons | BUILT. Night lights not checked visually. Frame rate on the test machine not checked. |
| W | Walking character (Cam 4) | BUILT and compiles. UNVERIFIED in Play. |

Car physics (`CarTest.unity`, `CarController`) is a separate experiment. The user said to drop it ("forget the car"). Nothing from it is wired into the delivery city.

## Decided on 2026-11-21 (APPROVED, see `13-uk-road-rules.md`)
- **Local streets are two-way and two tiles wide** (one lane each way). Replaces the one-way, one-tile build. Changes the Stage 1 layout, so Stages 2 and 3 are regenerated (`13` R2.2).
- **U-turns** are allowed at junctions and at turning heads. Not mid-block.
- **Turning heads** at every dead end.
- **Signal heads** on the near side, one per approach, facing the oncoming traffic.
- Work order: spec (`13`), then generator, then signals, then van rules, then verification. One stage at a time.

## Open decisions (the user must answer)
1. **Dead ends and warehouse**: is the warehouse at each dead end the depot (the start and end point of the van), or a pickup point the van visits? (`13` R5.2). The turning head itself is decided.
3. **Right turns**: allow a right turn across the oncoming lane at junctions as a give-way move? The rules as written say yes; confirm before building. (`13` R3.2.)
4. **Which junctions get signals** (the earlier build had 12 junctions). Every four-way crossing gets heads on all four approaches (`13` R4.1). Which T-junctions, if any, get signals?
6. **Across-street spots**: should spots on opposite sides of a 1-tile street count as "close" for the spacing rule? (The user thinks not.)
7. **Pixelation**: cause not found. Needed: a screenshot of the Game view toolbar and the Quality/Graphics settings. MSAA was already changed from 1 to 4 on `PC_RPAsset.asset`.
8. **ACO visual**: what to show (per-round ant paths, a fading trail, or only the best route so far). The `OnRound` event exists.
9. **Camera presets** for presenting: overview, van, and a junction close-up, on keys.
10. **Warehouses (`14`)**: one warehouse (the depot) or three to four at dead-end spurs, with the depot as one of them? (Recommended: several.)
11. **Pickups (`14`)**: deliveries only, or deliveries and pickups at stops? (Recommended: both.)
12. **Van capacity (`14`)**: how many parcels can the van carry? (For example 10.)
13. **Warehouse stock (`14`)**: fixed, or restocked over time? (Recommended: restocked at a fixed rate.)
14. **Overload rule (`14`)**: a pickup that does not fit: skip it, go to a warehouse and unload first, or refuse the run? (Recommended: unload at a warehouse.)
10. **Stop feel**: add a braking ramp for the van at stops?
11. **Comments**: remove all comments from the project, or keep them? The user asked earlier; not decided for the whole project.
12. **Tutor** agreement for the Task 2 topic, and the report title mismatch (grid says "Interactive 3D Applications", brief says "Complex Systems").
13. **Parcel photo** for recognition (`Assets/StreamingAssets/parcel_sample.jpg`). Missing. A freely licensed photo is needed.
14. **Workshop examples**: now in `CS\Workshops\`. The assessment requires ACO, chatbot and MobileNet to be based on them, with extensions allowed. ACO now uses the workshop base (see `06`). Chatbot and MobileNet were brought in line with their workshops on 2026-12-06 (MobileNet: graph normalisation, centre crop, top 3; chatbot: `KnowledgeDatabase` keyword retrieval and the workshop prompt). Extras on top are labelled in the code comments. Weather is an optional extension (the assessment does not name OpenWeather), so Open-Meteo stays.

## Known bugs (not fixed)
1. **Stranding after a closure**: closing a road can cut the van off from stops. Stops that cannot be reached are dropped, and the run ends with "Stops left 0" while the van is mid-road. Seen at tile (44, 31). Planned fix: refuse a closure that makes any remaining stop unreachable, and show "no route to stop N" on the van panel.
2. **Two stops on one road tile** make the planner return no route ("ACO found no route").
3. **Stuck after B** (the van does not turn round): a fix was made for a target directly behind the van. The replan trigger may never fire if the closed road is ahead. Not verified in Play.
4. **Benchmark junction count** (692) is wrong. Do not quote it.
5. **Gemini** model is `gemini-3.5-flash` (2026-12-06: 2.5 returns 404, 3.8 timed out). Chatbot RAN with knowledge retrieval, live van state and the last parcel scan. Key file exists at `Assets/StreamingAssets/gemini_api_key.txt`.
6. **MobileNet** (`ParcelRecognizer`) not tested, because the sample photo is missing.
7. **Van model direction**: the handoff asks to check that the van drives forward, and to rotate the `Model` child 180 degrees on Y if it drives backwards. Not confirmed.
8. **Log noise**: old STALL lines are hard to tell apart from new ones. Clear the console before a test.

## Next steps (in order, after the user's decisions)
1. User checks the walker (Cam 4) in Play and reports mouse and walk feel.
2. Run the van in Play: a full run back to the depot, a road closure (B) with replan, and the traffic lights (stop at red, go at green). Record results in the status table above.
3. Decide open items 1 to 4 (they change the layout).
4. Fix the stranding bug.
5. Stage 7 (background traffic), Stage 8 (traffic-aware ACO), Stage 9 (chatbot and recognition connected), Stage 10 (presentation and polish).

## Hand-in items (not done)
- "Assets and Tutorials Used" document: add the Kenney packs (suburban, roads, commercial, car, nature) and the parcel photo source. Say that no tutorials were used.
- Task 2 report: re-check MobileNet figures (V1 about 70.6% top-1, 4.2M parameters; V2 72.0% and 3.4M) against the papers. Check the He et al. citation (arXiv or CVPR) and the Bojarski et al. author list.
- Presentation: update after the final build. The narrated video is recorded by the user.
- Project zip: exclude `Library`, `Temp`, `Logs`, `obj`, and `Screenshots`.
- Delete the leftover `DeliveryRoutingAgent` folder. Done on 2026-11-19 at the user's request.

## Working log (recent)
- 2026-11-19: deleted the duplicate `DeliveryRoutingAgent` folder (CS). Added the walking character (Cam 4), mouse look with cursor lock, arrow-key look. Fixed the walker so it respects 2 x 2 house lots. Added `Tools/check-scripts.ps1`. Wrote `CLAUDE.md` and this `Docs` folder.
