# 03. Traffic signals

There are two separate parts. Keep them separate.
- **Logic**: `TrafficSignals.cs` decides the colour. The van reads it. Nothing else.
- **Visual**: `TrafficLightVisual.cs` shows the colour on a post. It reads `TrafficSignals`, and has no timer of its own.

## Timing (`TrafficSignals`)
- UK sequence (changed 2026-12-06; before, red jumped straight to green): **green -> amber -> red -> red and amber -> green**. Red and amber together means "stop, green is next".
- Cycle: **40 seconds** (`TrafficSignals.CycleSeconds`). Each approach: green 20 s, amber 3 s, red 15.5 s, red and amber 1.5 s. (Was 32 s with 12 s green; changed because the 32 s cycle still queued up with 192 cars.) (Was 24 s with 8 s green; changed 2026-12-10 because at 195 cars the 8 s green let queues lock across crossings. 36 s with 14 s green was no better.)
- North-south runs the same pattern shifted by half a cycle (16 s). Because the red of one side lasts longer than the green and amber of the other, both sides are red together for about 1 s each change (an all-red safety gap).
- The clock is `Time.time` (game time). Pausing the game pauses the lights.
- `TrafficSignals.StateFor(bool eastWestApproach)` returns the colour. Use it; do not write another timer.

## Which tiles have signals
- `TrafficSignals.IsSignalTile(t)` is true for tiles where the avenues cross: `x % 15` is 0 or 1 **and** `z % 15` is 0 or 1.
- So a signal tile is a 2 x 2 avenue crossing.

## What the van does
- In `DeliveryAgent.SignalSpeedCap()`:
  - The van looks at the **next** tile on its path.
  - If the next tile is a signal tile, the van is not already on one, and that approach is **red**, it brakes so it stops at the stop line (half a tile before the crossing).
  - Amber and green: it goes through.
- The stop uses the normal braking limit (`MaxBrake`).
- Known limit: the rule checks only the approach direction on the next tile. Right turns across an oncoming lane are not handled here (see the road rules in `02`).

## Traffic posts (`TrafficLightSetup.cs`, menu `Delivery/Stage 6 - Add Traffic Lights (scene)`)
- **Stage 3 change (2026-11-21, Docs R4.1, R4.2):** every arm of a crossing with three or more arms gets its own head on the **near-side kerb** (the driver's left). The head faces outward, towards the drivers coming in on that arm. Near-side corners: N arm east (x0+2, z0+2), S arm west (x0-1, z0-1), E arm south (x0+2, z0-1), W arm north (x0-1, z0+2). A corner just off the 47-tile grid is still used (the ground extends past the grid). Checked by a Python port over 300 seeds: no near-side corner is a road tile. NOT CHECKED in Unity.
- The notes below on the older one-post-per-crossing layout are kept for history.
- Model: Kenney `traffic-light.fbx` (`Assets/Art/Kenney/city-kit-roads/...`). Scaled to **0.7 tile** tall (`PostHeightTiles`).
- Placement rule before 2026-11-21 (history): **one post per crossing**, on the sidewalk corner (block origin plus (-1, -1)), turned to face the block centre. Each post had one lamp head, so it showed one approach only.
- The setup script lives in `Assets/Scripts/` (not `Assets/Editor/`) because the editor copy did not compile. It is wrapped in `#if UNITY_EDITOR`.
- Earlier build (handoff): 12 junctions, 40 heads on 32 poles, one head per approach arm. That layout was replaced by the one-post-per-crossing layout. Both descriptions are kept here because the decision on which layout to use is still open (see `10`).

## Night lighting
- Each head has three lens discs (green, amber, red) in `TrafficLightVisual.Lamps[3]`, switched on and off by the signal clock. They are flat unlit quads facing the road, not real lights (2026-12-06: the 102 point lights were removed for speed; a lens sphere glowed sideways and the dashcam saw the crossing street's red, so they are one-sided discs).
- Not checked visually. Point lights are heavy on the test machine's integrated GPU.

## Open
- Decided 2026-11-21: one head per arm on the near-side kerb (Stage 3 above). Only the crossings with three or more arms get heads.
- Verify in Play: every arm shows its own light, and the van stops at red and goes at green. Not yet checked.


## Changes on 2026-12-06
- Poles are 1 tile tall (`TrafficLightSetup.PostHeightTiles`, was 0.7) and stand 0.4 tile from the corner tile centre towards the junction, on the kerb (`KerbOffsetTiles`).
- If an arm's near-side corner is road or off the map, the head goes on the far-side kerb corner of that arm (before, the "other corner" was the same tile, so 3 poles stood outside the city).
- Van (`DeliveryAgent.SignalSpeedCap`): looks `SignalLookAheadTiles` (6) ahead for a signal junction; stops at red, and at amber if it can stop before the line; logs every stop and departure; a light that turns red when the van has just turned the corner and cannot brake is logged as "too close to stop after a turn, crossing". The run report has "Traffic light stops: N, waited S s".
- Routing: `RoadNetwork.CostSearch` / `CostMatrix` (Dijkstra) add `SignalWaitTiles` (4 tiles, about the expected 3.6 s wait) for each signal junction entered. The ACO minimises this cost and the van drives the same cheapest routes. `Search` (breadth-first) is still used for reachability only.
- **Which junctions get lights (2026-12-06, user request):** an arm counts only if it is a real street, two tiles wide, that leads on to another crossing (`RoadGraph.SignalArms`). A dead-end spur or a warehouse/depot driveway does not count, so a straight road with a driveway is not a junction. Three or more such arms = lights. Result for seed 2026: 10 junctions, 34 heads on 33 poles (was 18 junctions, 59 heads). The poles (`TrafficLightSetup`), the van and the route costs (`RoadNetwork.IsJunctionTile`) all use this one rule. RAN: 3 stops, all released at the same junction.
- **Stop line (2026-12-06, user report "stops after the light"):** the van used to stop with its centre on the junction edge, so its front was past the pole. `DeliveryAgent.StopLineTiles` = 1.0: the van's centre stops 1 tile before the first junction tile (the van is 0.68 tiles long), so it waits behind the pole. SEEN (`Screenshots/fix-stopline.png`).
- **Seeing the light in time:** look-ahead raised to 5 tiles (`SignalLookAheadTiles`; the scene value was still 3). If a green will end before the van reaches the line and it can still stop, it slows down already (`TrafficSignals.GreenSecondsLeft`). RAN at normal speed: 7 red stops, all released on green at the same junction, 2 amber crossings when too close, no red crossed.

- **Stop line moved back (2026-12-06, user report "still stopping a bit close"):** `StopLineTiles` 1.0 -> 1.5 (van centre 1.5 tiles from the junction tile centre, so the front is about 0.6 tiles behind the junction edge and the pole). Look-ahead 5 -> 6 tiles for the extra braking room. Both set on the scene's van and saved. SEEN (`Screenshots/stopline-1p5.png`, van centre measured 1.42 tiles from the junction centre). RAN: full run, 6 red stops each released on green at the same junction, 4 ambers passed because too close to stop, no red crossed.

## Dashcam: the van sees the lights with MobileNet (2026-12-06, user request)
- **Decision (user):** camera first, signal system as backup; the picture as a small inset, K to toggle.
- **Why the backup:** MobileNet (ImageNet) has one "traffic light" class and no colours. Tests: from 1.5 tiles facing the lit side it says "traffic light" 38-69%; from behind it says "beacon". It cannot be trusted alone, and the van must never run a red.
- `DashCam.cs` on the van: a 640 x 360 camera on the van's front (0.35 high, 8 degrees up, FOV 40). Every 0.25 s:
  1. Find groups of lit-lamp pixels: brightness >= 0.9, saturation >= 0.6, hue red / amber / green. The group's hue is the light's colour.
  2. Cut a square around each group (9 x the lamp's width, moved towards the middle of the head), give it to the workshop MobileNet (`ParcelRecognizer.Classify`, quiet mode), and keep it only if "traffic light" >= 15%. This rules out a yellow sky and other bright colours.
  - While the van waits at a light, the camera turns 50 degrees left and 30 up: the light stands on the left kerb beside the stop line (UK), outside the forward view.
- `DeliveryAgent.SignalSpeedCap`: a sighting counts for 0.6 s and only if taken after the light's last change. If the camera's colour matches the light: red or amber -> gentle braking (`ComfortBrake` 0.5) from where it was seen; green while waiting -> go. Not seen (or wrong colour): the backup brakes late and hard (`MaxBrake`), and releases on green after 0.8 s. Each case is logged; the run report has a "Dashcam" line.
- Offline test (RAN): saved dashcam pictures, red confirmed at 1.5 / 2.5 / 3.5 / 5 tiles (92 / 63 / 76 / 21%); six lights at 2 and 4 tiles through a cycle: 36 of 36 red/green correct, amber 53%.
- Full run (RAN): 9 red stops, all seen first by the camera (2.8-4.9 tiles before the line), 8 of 9 greens seen by the camera, 1 released by the backup, 0 wrong colours, no red crossed. 1,117 pictures, 480 lamps given to MobileNet (about 30 ms each), 377 confirmed.
- SEEN: `Screenshots/dashcam-inset-red.png` (red box, "RED light, MobileNet 'traffic light' 93%"), `dashcam-waiting.png` (camera turned to the light at the stop line).

### Light sequence and approach tuning (2026-12-06, user report: "red jumping to green without yellow", "car waits for a distance then stops, or barely stops if it turns green")

- Sequence: UK order with red and amber, 32 s cycle (above). The van treats red and amber as red (`TrafficSignals.SameMeaning`).
- Approach (superseded the same day, see "Fixed dashcam" below): when the dashcam sees red or amber, the van slows to `ApproachSpeed` (0.8 tiles/s) straight away and then brakes gently (`ComfortBrake` 0.35) to the line. Before, it kept full speed until the braking point, so a light that turned green just before that point meant it barely slowed. Now it is already slow and creeps up; if the light turns green on the way it drives on from the slow speed.
- Lens test after the change (RAN): 3 sweeps of six lights at 2 and 4 tiles: every light found showed the right colour (33 of 33), 3 not found at 4 tiles.
- Full run (RAN): 10 red or amber stops, all seen first by the dashcam; 10 greens seen by the dashcam; 0 backup stops or starts; 0 wrong colours; 2 ambers passed because too close to stop; no red crossed. 5 delivered, 10 collected, 350 s, 2,721 m.

### Fixed dashcam and stop distance (2026-12-06, user report: "stopped at the red light 200 m away just because it saw it"; "stop 5-6 m before, no need for the camera to move, light on the top border of the view")

- Cause: `ApproachSpeed` capped the van at 0.8 tiles/s from the moment the dashcam saw red, up to 6 tiles ahead, so it crawled from far away. Removed. The van now brakes with v = sqrt(2 x ComfortBrake x d), so it keeps its speed until about 2.6 tiles (20 m) before the line. `ComfortBrake` 0.35 -> 0.5 (also set on the scene's van).
- The camera no longer turns left and up while waiting (`SideLookDegrees`, `SideLookPitchUp`, `TurnSpeed`, `WaitingAtLight` removed). Measured at a stop with the old settings: the controlling light was 0.5 tiles ahead and 0.6 tiles left of the camera, 35 degrees up, outside a 40 degree view.
- New: `StopLineTiles` 1.5 -> 1.7 (scene too), dashcam view 40 -> 60 degrees, tilt 8 -> 14 degrees, picture 640 x 360 -> 960 x 540 (so far lights keep their size in pixels).
- Measured at stops (RAN): 5.5-5.6 m to the light; in the picture the head top is at 0.95-0.96 of the height, red lens 0.88-0.89, green 0.74. SEEN: `Screenshots/dashcam-stop-46.png`.
- Full run (RAN): first sightings 1.9-4.7 tiles before the line; 11 stops and 11 greens all seen by the dashcam, 0 backup, 0 wrong colours, no red crossed, 2 ambers passed (too close to stop). 5 delivered, 10 collected, 350 s.
