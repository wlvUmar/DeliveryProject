# 13. UK road rules for the city

Status: **APPROVED in part** (2026-11-21, user answers). Items marked **OPEN** still need a decision. Stage 2 (roads) is built in code and checked by a Python port over 1,000 seeds, with 0 failures. It is **not yet run in Unity** (NOT CHECKED). Each rule says what the code does now and what it must do.

Sources: The Highway Code (gov.uk, "Using the road", rules 159 to 203 and "Road junctions", rules 170 to 183). Where a rule number is given, check the current Highway Code wording on gov.uk before relying on it in the report.

## 1. Driving side
- **R1.1 Keep left.** All vehicles drive on the left of the road. Built into `RoadGraph.CanStep`.
- **R1.2 Lane discipline.** No driving against a lane, and no lane change along an avenue. Built.

## 2. Roads
- **R2.1 Avenues.** Two lanes wide, one lane for each direction. Built (Stage 1).
- **R2.2 Local streets are two-way.** APPROVED (user, 2026-11-21). Built: lanes in `RoadGraph.LaneDirection`, two-tile streets in `CityGenerator.AddLocalStreet`.
  - **APPROVED, width (user chose (a), 2026-11-21):** local streets are two tiles wide, one lane each way, like UK residential roads. This changes the Stage 1 layout, so Stages 2 and 3 are regenerated.
    - (Rejected: (b) one tile with passing places, realistic only for rural roads.)
- **R2.3 Dead ends.** Every dead end must allow a U-turn. See section 5.

## 3. Junctions
- **R3.1 Left turn.** Turn into the nearside lane. Give way to pedestrians and cyclists on the road you enter. The van follows the signal on its approach (R4.4). Built for the physical turn. Give-way to pedestrians: not built (no pedestrians yet).
- **R3.2 Right turn.** Cross the oncoming lane and give way to oncoming traffic that is going straight on or turning. Wait in the middle of the junction if the gap is not there. Highway Code rules 170 to 183.
  - Not built. Current `CanStep` forbids a right turn across the oncoming lane mid-block.
  - **OPEN (Docs\10 item 3):** the rules as written allow it at junctions with give-way. Confirm before building.
- **R3.3 Straight on.** Always allowed where the lane continues. Built.
- **R3.4 U-turn.** APPROVED (user, 2026-11-21): a U-turn is allowed **at junctions** and **at turning heads**. Not in the middle of a lane on a local street or avenue. Not built. Currently `CanStep` forbids all U-turns inside a lane, which stays true mid-block.
- **R3.5 Turning at a junction on red.** The van must not enter a junction on red. A turn on green or amber follows the same rule as straight on, unless a later rule says otherwise.

## 4. Traffic signals
- **R4.1 A four-way junction** (two equal roads crossing) has a signal head on **every approach**, so four heads in total. BUILT in `TrafficLightSetup.PlanHeads` (one head per arm), NOT CHECKED in Unity.
- **R4.2 Near side.** APPROVED (user, 2026-11-21). BUILT in `TrafficLightSetup.PlanHeads`, NOT CHECKED in Unity. Each head is on the **left kerb** of its approach (the nearside for a van coming in that direction), facing the oncoming traffic, so the driver sees it straight on.
  - "Facing the opposite way to the track" in the user's words means: the lamp faces the traffic that must stop, which is the way the approaching driver is looking.
- **R4.3 Phases.** The existing timing is kept: east-west and north-south alternate, 20 s cycle (`TrafficSignals`, `Docs\03`). Built.
- **R4.4 Stop line.** Stop at the first white line on red or amber. The van brakes half a tile before the crossing (`DeliveryAgent.SignalSpeedCap`). Built for the approach, but it checks only the next tile, not the turn.
- **R4.5 Junctions without a signal.** Any T-junction or crossroad that has no signal is give-way to the right. OPEN (which junctions get signals, `Docs\10` item 5).

## 5. Dead ends and the warehouse
- **R5.1 Turning head.** APPROVED (user, 2026-11-21): every dead end ends in a turning head (a widened circle) so the van can turn round.
- **R5.2 Warehouse.** The user wants the dead ends connected to a large warehouse-style building used for pickups. Design:
  - The warehouse sits at the end of a spur, with its loading bay on the turning head.
  - OPEN (`Docs\10` item 1): is the warehouse the depot (the place the van starts and ends), or a pickup point the van visits? The current depot is spot 0.
- **R5.3 Entrance.** Each building has one entrance from the road, on its road side.

## 6. What the code must enforce
| Rule | Where | Status |
|---|---|---|
| R1.1, R1.2, R3.3 | `RoadGraph.CanStep` | Built |
| R2.2 two-way local streets | `RoadGraph.LaneDirection`, `OneWayRules` (flag on) | Built, NOT CHECKED in Unity |
| R2.2 width (two tiles) | `CityGenerator.AddLocalStreet` | Built, NOT CHECKED in Unity |
| R3.2 right turn with give-way | `RoadGraph.CanStep` and `DeliveryAgent` | Not built |
| R3.4 U-turn at junctions and turning heads | `RoadGraph.LaneDirection` (no lane = free move) | Built, NOT CHECKED in Unity |
| R4.1, R4.2 heads per approach, near side | `TrafficLightSetup.cs`, `TrafficLightVisual.cs` | To change |
| R4.4 stop at red | `DeliveryAgent.SignalSpeedCap` | Built for approach only |
| R5.1 turning heads | `RoadGraph.LaneDirection` (zone); round piece on dead-end tiles in `CityGenerator` (`_deadEndCaps`) | Built 2026-11-21 with `road-end-round`. Screenshot shows a rounded head with a small notch. Van run not finished on this layout. |
| R5.2 warehouse at dead ends | `CityGenerator` | To build |

## 7. Checks for each stage
1. `Tools\check-scripts.ps1` must pass (COMPILED).
2. `Verify` connectivity must say OK.
3. A Play run must show the van obeying each rule. Label it RAN or SEEN, not "works".
4. A screenshot of each junction type: plain crossroads, T-junction, dead end with turning head, warehouse.
