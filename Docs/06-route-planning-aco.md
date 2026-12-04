# 06. Route planning (ACO)

## What it does
- Chooses the **order** in which the van visits its delivery stops, starting and ending at the depot. This is a Travelling Salesman problem.
- Implemented in `AntColonyOptimizer.cs`. The **base** is the module workshop example (ACO workbook, `Workshops\Unity_ws_ACO_v2.pdf`): random start per ant, highest pheromone x visibility rule, evaporate then deposit Q/L. The **extensions** are: the tour is rotated to start and end at the depot, and Q is set in road-tile units. The assessment requires the base, and says extensions are rewarded (see `Course\`).

## Inputs
- A distance matrix between the depot and the stops, in **road tiles** (`RoadNetwork.DistanceMatrix`). Unreachable pairs are infinite.
- The random seed (`DeliveryAgent.RandomSeed`, default 42), so a run can be repeated.

## Parameters (`AntColonyOptimizer`)
| Name | Default in class | Set by `DeliveryAgent` | Meaning |
|---|---|---|---|
| `RoutesPerRound` | 20 | 25 | Ants that build a tour each round |
| `Rounds` | 100 | 120 | Number of rounds |
| `TrailWeight` | 1.0 | | Influence of trails (alpha) |
| `DistanceWeight` | 1.0 | | Influence of distance (beta). Workshop value. |
| `TrailDecayRate` | 0.5 | | Share of trail that evaporates each round (rho). Workshop value. |
| `TrailDepositAmount` | 100.0 | | Q: each ant adds Q / tour length per leg. Scaled to road tiles (the workshop uses 0.1 in Unity units). |
| `InitialTrail` | 1.0 | | Starting trail on every edge |

Names are plain on purpose. Do not rename them to biological terms.

## Outputs
- `BestTour` (list of stop indices, starting at 0 = depot) and `BestLength` (total road distance).
- `ElapsedMilliseconds` for the report.
- Event `OnRound(round, bestLength)` fires after each round. It is the hook for a future visual.

## Performance
- Planned on about 10 stops in about 40 ms (handoff, seed 2026, road distance 2,032 m).
- An earlier benchmark (before the lane rules) was 276 ms for 50 ants x 200 iterations on 11 spots. This needs re-measuring.

## Limits
- No turn costs yet. The user's decision: add turn costs later, with the other route weights.
- No traffic awareness yet. Planned as "Stage 8" in the handoff.
- Two stops on the same road tile give no route (see `05` and `10`).
- The ACO is not yet visualised (the open item in `10`).

## Changing the planner
1. Keep the function signature so `DeliveryAgent` still compiles.
2. Re-check the best route on the seed 2026 city and on at least one other seed (see `08`), and record the times and tour lengths.
3. Say which seeds were tried. One seed proves little.
