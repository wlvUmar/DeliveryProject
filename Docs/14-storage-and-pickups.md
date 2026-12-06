# 14. Warehouses, storage and pickups (design, not built)

Status: **PROPOSED** (2026-11-21). Nothing here is approved yet. The open decisions are listed in `10`. Build only after the user answers them.

## Why
The brief asks for a complex system, not a route drawing. A van that only visits stops is a travelling salesperson problem. Adding warehouses, a limited load and pickups makes the van's state change over time, and the planner has to respect limits. That is the complex part.

## What exists now
- The van visits 10 stops in an order chosen by ACO, starting and ending at the depot (`DeliveryAgent`, `06`).
- The depot is spot 0. A stop is a spot with dwell time (2 s) and no load.
- There is no storage, no load limit and no pickup.

## Proposed state machine (the van)
```
            +--------- Idle
            |             |  start run (depot or warehouse)
            v             v
      AtWarehouse ---> Moving ---> AtStop ---> Moving ...
      (load parcels)     ^          (drop 1 parcel, or collect k)
            |            |             |
            |            +-------------+
            |   load = 0 and stops left: go to a warehouse (refill)
            +--------------------------------------> Finished (back at depot)
```
- **Idle**: no route yet.
- **AtWarehouse**: loads parcels from the warehouse stock, up to the van's capacity. Dwell time per load.
- **Moving**: follows the planned route. Fails over to replan if a road closes.
- **AtStop**: delivers one parcel (load -1) and/or collects pickups (load +k, capped at capacity). Dwell time.
- **Finished**: no stops left, back at the depot.
- Extra transition: a van with no parcels and stops left must go to a warehouse before the next stop.

## Storage rules (the numbers are the user's choice)
- **Capacity C**: the van holds at most C parcels. A pickup that would exceed C is refused, or the van must unload first.
- **Delivery**: load -1 at a delivery stop.
- **Pickup**: load +k at a pickup stop, k parcels collected (k is set per stop).
- **Warehouse stock**: each warehouse has a stock S. Loading takes min(C - load, S) and reduces S. A warehouse with S = 0 cannot be used until it restocks.
- **Restock**: optional. A warehouse restocks at a fixed rate (for example +1 parcel every N seconds) so the system does not run dry.

## How the planner changes (the important part)
ACO picks the order of stops. With capacity, an order is only valid if the load never goes below 0 or above C, and each pickup comes before its delivery.
- **Workshop base kept:** the ant still picks the next node with the highest pheromone x visibility value (`06`).
- **Extension:** an ant may only pick a node that keeps the load legal. Infeasible nodes get probability 0. If an ant has no feasible node but stops are left, it must pick a warehouse next.
- The tour is then a feasible route through stops and warehouses, not a plain closed loop of stops.

## Visual
- Warehouses are visible on the map: a large building at the end of a dead-end spur (`13` R5.2). Its stock is shown as a number above it.
- The van shows its load as a bar or a number on its panel, and as a count of parcels on the van model (optional).
- The panel shows the state (Idle, AtWarehouse, Moving, AtStop, Finished), the load and capacity, and the next stop.
- Each stop shows whether it is a delivery or a pickup (two colours).

## Options (decide before building)
1. **Warehouses**: how many, and where? Option A: one warehouse only (the depot). Option B: three to four warehouses at dead-end spurs, and the depot is one of them. **Recommended: B**, because it gives the state machine something to visit.
2. **Pickups**: what is picked up, and where? Option A: deliveries only (the van loads at the warehouse and drops at stops). Option B: deliveries and pickups (some stops also hand parcels back to the van, for example returns). **Recommended: B**, because it is the more complex system and matches "pickups + something".
3. **Capacity C**: a number, for example 10 parcels. (The user chooses.)
4. **Warehouse stock**: fixed at the start, or restocked over time? **Recommended: restock at a fixed rate**, so the run can go on.
5. **Rules when the load is wrong**: if a pickup does not fit, does the van (a) skip it and do it later, (b) go to a warehouse and unload first, or (c) refuse the run? **Recommended: (b)**.
6. **Multiple vans**: one van for now (recommended). Two or more vans sharing stock is a later extension.

## Stages (one at a time, after approval)
- S1: warehouses in the road generator: pick dead-end spurs, add a warehouse model at each, and record them in `CityLayout`. Verify the network still connects.
- S2: storage data: capacity, load, warehouse stock. A small test in Play with stock and load in the log.
- S3: state machine in `DeliveryAgent` with the states above. Load and unload at warehouses. Log each state change.
- S4: ~~capacity-aware ACO~~ replaced on 2026-12-06: the workshop ACO picks the stop order and `LoadPlanner` adds the warehouse visits afterwards (`06`). The ACO itself is not changed, to keep to the brief.
- S5: visuals: warehouse stock labels, the van panel, pickup and delivery colours.
- S6: restock and events (optional): restock rate, a warehouse closed for a time.

## Checks
- COMPILED: `Tools\check-scripts.ps1`.
- RAN: a Play run that logs each state change, shows the load never goes outside 0..C, and ends at the depot.
- SEEN: screenshots of a warehouse, the van panel and a pickup stop.
- NOT CHECKED: anything else, said plainly.

## Links
- `13` R5.2 (warehouse at dead ends, the open question about the depot).
- `06` (ACO base and the planner).
- `05` (van states and driving).

## Where stops may be placed (2026-12-06, user request)
Stage 3 (`CityGenerator.PlaceSpots`) applies hard rules before the spacing rule:
1. The stop and the road tile the van stops on are at least `SignalClearTiles` (3) tiles from any junction with traffic lights. No pickup or delivery happens at a light.
2. The van's road tile is not inside a crossing (a junction or a corner of two streets).
3. No two stops share a road tile.
The console prints how many candidates each rule rejected (seed 2026: 7 near lights, 2 at crossings, 0 shared). The closest stop to a light pole is now 2.4 tiles. RAN.

## Stops view (P key), 2026-12-06
- `SpotsView.cs` on the van. Beacons by job: blue depot, purple warehouse, orange delivery, green pickup, grey served. A line joins each stop to the road tile the van parks on.
- Small squares on every sidewalk tile Stage 3 considered: green if a stop may go there (passes the rules above), red if a rule excludes it. Stage 3 stores them in `CityLayout.SpotCandidates` and `CityLayout.SpotRejected` (365 and 169 for seed 2026).
