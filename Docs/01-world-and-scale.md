# 01. World and scale

## Grid
- The city is a square grid of **47 x 47 tiles** (`CityGenerator.Size = 47`). Tile indices run from 0 to 46 on both axes.
- Axes: **X** runs east, **Z** runs north. North is +Z, east is +X (verified by top-down calibration, see the road piece notes in `02`).
- A tile at `(x, z)` sits at world position `(x * Tile, 0, z * Tile)`. The tile is centred on that point. `CityLayout.WorldOf(tile)` does this conversion.
- To find the tile under a world point, round `x / Tile` and `z / Tile` to the nearest whole number. The walker does this in `WalkCharacter.CanStandAt`.
- `Tile` is the width of a road piece (`MeasureWidth("road-straight")` in `CityGenerator`). Its numeric value was not confirmed here; read it from `DeliveryCity` in the Inspector.

## Units
- Unity units are used in the scene. The simulation uses **8 metres per tile** (`DeliveryAgent.TileMetres = 8`). This is a stylised scale: a lane is about 1 tile, an avenue is 2 tiles, a sidewalk is 1 tile. It is not an exact map.
- The van is about 5 m long (the handoff notes give 5.4 m and 4.95 m; the value in `VanSetup` is the one that counts).
- Speeds in the simulation are in tiles per second (`SpeedLimit = 1.6` tiles/s, about 46 km/h at 8 m per tile). The van panel converts to km/h.

## Layout data: `CityLayout` (on `DeliveryCity`)
| Field | Meaning |
|---|---|
| `Seed` | The random seed used to build the city. Same seed, same city. |
| `Size` | 47. Number of tiles along one side. |
| `Tile` | Width of one tile in Unity units. |
| `Roads` | Every road tile, as `(x, z)`. |
| `Houses` | The **corner** of each 2 x 2 house lot, as `(x, z)`. The lot covers `x..x+1` and `z..z+1`. |
| `Spots` | Delivery spots. Index 0 is the **depot**. Indices 1 to 10 are delivery stops. |

Always use these lists to decide where things go. Do not guess from the scene.

## Seed 2026 (the approved city)
- 934 road tiles, 1,338 directed lane links, all tiles strongly connected (from the handoff; `RoadGraph.Verify` prints this check).
- 79 buildings (from the handoff's Stage 2 numbers), 153 trees, 778 sidewalk tiles.
- Depot plus 10 stops. Stop placement is in `02` and `04`.

## Building the city
Run the stages in order. See `08-build-pipeline.md`. Changing the seed changes every stage after it.
