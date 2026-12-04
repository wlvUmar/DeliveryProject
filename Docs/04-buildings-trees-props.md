# 04. Buildings, trees and props

Each stage in the city builder adds one group under `DeliveryCity`. Groups are rebuilt by their own menu item, so rerunning one stage does not change the others.

## Sidewalks (Stage 2, group `Sidewalks`)
- Model: `tile-low` (a flat 1 x 1 tile).
- Placed on every free tile that touches a road, including diagonal touches.
- Seed 2026: 778 sidewalk tiles.

## Houses (Stage 2, group `Houses`)
- The city is divided into **2 x 2 lots**. A lot is only used if all four of its tiles are:
  - not road,
  - not already used,
  - at least **2 tiles** from any road (so a sidewalk and a yard sit in front of it).
- Each candidate lot gets a building with a chance set by `HouseChance` (90%).
- The building type depends on distance from the centre of the map:
  - **Downtown** (within 9 tiles of centre): 60% skyscraper, 40% commercial.
  - **Middle ring** (within 18 tiles): 35% commercial, 65% house.
  - **Outskirts**: houses only.
- Buildings are scaled to a **1.8-tile footprint**, centred on the lot, and turned to face the nearest road.
- Layout record: `CityLayout.Houses` stores the **corner** `(x, z)` of each lot. The lot covers `x..x+1, z..z+1`. Any code that checks houses must check all four tiles (the walker does this).
- Seed 2026: 79 buildings (handoff).

### Known issues (not checked)
- Facing: the building front is assumed to be +Z. Not checked at street level.
- Many lots stay empty because of the 2-tile setback. Trees fill some of the gaps.

## Trees (Stage 2, group `Trees`)
- Placed on unbuilt tiles that are not road, sidewalk or house, with an 85% chance per tile.
- Models: the suburban pack's `tree-small` and `tree-large` (`CityGenerator`). The `nature-kit` pack (658 tree models) is in the project but unused.
- Seed 2026: 153 trees.

## Delivery spots (Stage 3, group `Spots`)
- Index 0 of `CityLayout.Spots` is the **depot** (blue cylinder marker). Indices 1 to 10 are **delivery stops** (orange markers).
- Spots go on free sidewalk tiles, outside house lots.
- Placement order: a seeded shuffle (seed + 2000), then a greedy pass.
- Soft closeness rule: two spots closer than 10 road tiles (by `RoadGraph.RoadDistance`) are accepted only 10% of the time.
- Markers are placeholders. In Play, depot and stop markers are scaled up 3 times (`EnlargeMarker`) so they can be seen.
- Open: spots on opposite sides of a 1-tile street count as "close" by road distance. The user thinks they should not be penalised. Not decided (see `10`).

## Street lamps (group `StreetLights`)
- Built by `Delivery/Lighting - Add Street Lights (scene)` (`StreetLightSetup.cs`).
- Model: Kenney `light-square.fbx`, scaled to 0.9 tile high.
- One lamp every 4 tiles on straight road runs; not on corners, depot, stops, or within 2 tiles of a traffic post.
- Last build: 170 lamps (log `[StreetLights] Added 170`). The handoff also mentions 76 lamps from an earlier density; the 170 build is the current one.
- The arm of each lamp was calibrated from the mesh (log: "Arm yaw offset 180.0 deg"). Not checked at close range.
- Status: built, not approved, close-up not checked.

## Props not yet placed
- Barriers and street props from `city-kit-roads` are in the project but unused.
- Commercial pack detail buildings are unused.
- Dead-end "warehouse" nodes are an open design decision (see `10`).

## Rules for adding a new prop
1. Check the layout lists first (`Roads`, `Houses`, `Spots`).
2. Keep the depot, stop tiles, and the sidewalks clear unless the prop is meant for them.
3. Put the new prop under its own group under `DeliveryCity`, with its own menu item that clears and rebuilds only that group.
4. Record the rule in this file.
