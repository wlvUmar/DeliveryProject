# 05. The van and how it drives

The van is `DeliveryAgent` (on the `Van` object, made by `Delivery/Stage 4 - Add Van and Demo Controller`). It is driven by code, not by physics.

## Inputs
- A **planned route**: an ordered list of tiles from `RoadNetwork`, built by `BuildPath` / `BuildPlannedRoute` after the ACO picks the stop order (see `06`).
- The **lane graph** (`RoadGraph`) through `RoadNetwork`. The van only follows legal steps.

## Driving method: pure pursuit
- Each frame the van picks a **target point** a little way ahead on the lane-centre line. It steers toward that point.
- The steering angle is capped at `MaxSteerDeg` (35 degrees).
- Corner rounding uses `CornerRadius` (0.4 tile) so the path bends smoothly.
- `ClampToLane` keeps the van within `LaneMargin` (0.38 tile) of the lane centre. This is a hard clamp, so the van cannot drift across the road.

## Speed
| Setting | Value | Meaning |
|---|---|---|
| `SpeedLimit` | 1.6 tiles/s | Top speed (about 46 km/h at 8 m per tile) |
| `MaxAccel` | 0.5 tiles/s² | How fast it speeds up |
| `MaxBrake` | 0.9 tiles/s² | How fast it slows down |
| `CornerSpeedFactor` | 0.45 | Speed is reduced in corners |
| `DeliveryDwellSeconds` | 2.0 s | Wait at each delivery stop |

- `MaxAccel` is back at 0.5 after tuning; the user said the physics feel is good as it is (handoff, Stage 5).
- Traffic light braking is added on top (see `03`).

## Stops
- The van goes to each stop in the ACO order, waits `DeliveryDwellSeconds`, then the stop's marker is hidden (`OnStopReached`).
- It returns to the depot at the end (`StartSpot`).
- Known feel issue: the van stops instantly at each stop. A braking ramp may look better (not done).

## Turning round
- When the next target is directly **behind** the van (after a dead end), the steering formula gives no turn. The van now turns hard toward the target and creeps at 0.3 tiles/s (`targetBehind`). The handoff says this fix was not verified in Play.

## Replanning when a road closes
- `HandleNetworkChanged` runs when a road is blocked (B). The van replans from its current tile (`Replan`).
- Replans run when the van reaches a tile. If the closed road is ahead, the van may not reach a tile to trigger the replan. The handoff lists this as a possible cause of the stuck van.
- Stops that cannot be reached are dropped with a log line ("No legal road ... skipped"). Known problem; see `02` and `10`.

## Stall detection
- If no tile is reached for **8 seconds** (`CheckForStall`), the van panel gets `STALL` lines: tile, path left, speed, position, heading.
- Check these first when the van stops moving.

## Logs and metrics
- The van panel (press H) shows: state, stops left, time, distance, speed, replans, and the last ACO time.
- `[Van]` lines go to the Unity console. They do not show while Play mode is starting. Clear the console before a test.
- Metrics used in the report: total time (s), total distance (m), ACO planning time (ms).

## Known problems (summary)
1. Stranding after a closure (drops stops, ends with "Stops left 0" while mid-road).
2. Stop on the same tile twice makes the ACO return nothing.
3. Dead ends have no turning circle or warehouse node yet (decision pending).
4. Stopping feel is abrupt.
