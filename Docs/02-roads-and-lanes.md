# 02. Roads and lanes

## Road pieces (Kenney `city-kit-roads`)
Each piece is placed by `CityGenerator.PickPiece` from the set of open sides (its "openings") on each road tile.

| Piece | Model | Opens to (default, before rotation) |
|---|---|---|
| Straight | `road-straight` | East and west |
| Bend | `road-bend` | North and east |
| T-junction | `road-intersection` | East, west and north |
| Crossroad | `road-crossroad` | All four sides |
| Dead end | `road-end` | West |

Rotation is set by the yaw in the generator. The calibration was checked from the top down (north = +Z, east = +X).

## Two kinds of road
1. **Avenues**: two lanes wide (two tiles). They run on the lines where `x % 15` is 0 or 1, and `z % 15` is 0 or 1.
   - Vertical avenue: the west column (`x % 15 == 0`) runs **north**; the east column (`x % 15 == 1`) runs **south**.
   - Horizontal avenue: the north row (`z % 15 == 1`) runs **east**; the south row (`z % 15 == 0`) runs **west**.
   - Where an avenue crosses another avenue, any move is allowed.
2. **Local streets**: two tiles wide, **one lane each way**, two-way (APPROVED 2026-11-21, `13` R2.2). Each avenue block (15 tiles) has at most one vertical and one horizontal local street, on the pair 6-7 (mod 15). Each may end in a dead end 3 to 8 tiles in. (Changed 2026-11-21 from one street every 5 tiles, which left no room for houses and put junctions next to each other.)
   - Lanes: the lower column (6 or 11) runs north and the upper (7 or 12) runs south. The lower row (6 or 11) runs west and the upper (7 or 12) runs east.
   - Where two local streets cross, the tile has no lane and allows any move (a junction).
   - The last tile of a dead-end lane has no lane and no road beyond it: that is the turning head. The van turns round there, from the north lane into the south lane (and the same for the rows).
   - The one-way build (`OneWayRules`, depth-first) is no longer used: `OneWayRules.LocalStreetsTwoWay` is true, so the lane rules decide the directions.
   - The two end tiles of a dead end use the round `road-end-round` piece, turned to open toward the street (2026-11-21). A screenshot shows a rounded head with a small notch where the two pieces meet. Lanes are unchanged: they come from the road graph, not the model.

## The lane rule: `RoadGraph.CanStep(roads, a, b)`
This is the one function that decides whether the van may move from tile `a` to tile `b`.
- It **forbids** driving against a lane.
- It **forbids** changing lanes along a street (avenue or local).
- It **forbids** a U-turn inside a lane.
- It **allows** turning off the road, and merging.
- It **allows** a turn from one street into a crossing street, if the step does not go against either lane.
- U-turns are possible only on tiles with no lane: junctions and turning heads (`13` R3.4).
- Left-hand traffic (Wolverhampton, UK). The van keeps to the left of the travel direction.
- No turn costs yet. The user has decided to add turn costs later with the route weights.

The rules are the source for the van, not only for the drawing. If you change the rule, check that the van still obeys it.

## Graph structures
- `RoadGraph`: the directed lane graph. Nodes are road tiles. Built once from `CityLayout.Roads`. Holds `DistanceField` (breadth-first search from a spot's access tiles) and `RoadDistance` (road steps between spots).
- `RoadNetwork` (on `DeliveryCity`): the drivable network the van uses. Builds one edge per legal step (length 1 tile). Provides `Path`, `Search`, `DistanceMatrix` (unreachable = infinity), `TryEntryTile(spot)`, `BlockRoad` and `ClearBlocks`.
- `OneWayRules`: builds the list of legal directed steps. Since 2026-11-21 local streets are two-way, so the lane rules set the directions. The depth-first one-way pass is kept but switched off (`LocalStreetsTwoWay`).

## Closing roads
- Press **B** in Play to close the road ahead of the van. The van replans from its current tile.
- Press **C** to reopen all closed roads. A run start (SPACE) also clears closures.
- Known problem: a closure can cut the van off from stops. Stops that become unreachable are silently dropped ("No legal road ... skipped"). The planned fix is to refuse a closure that cuts off any remaining stop. Not yet done.

## Stops on roads
- A stop is a spot's access tile: the closest road tile to the spot (`TryEntryTile`).
- Two stops on the same road tile can make the planner return no route ("ACO found no route"). Open issue (see `10`).

## Checks to run after any road change
1. `Verify` prints connectivity (all tiles strongly connected). It must say OK.
2. Run the van on the new layout and read the log for "No legal road" or "Replan failed".
3. The road graph overlay (press G in Play) shows the lane links for a visual check.
