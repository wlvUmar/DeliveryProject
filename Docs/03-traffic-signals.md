# 03. Traffic signals

There are two separate parts. Keep them separate.
- **Logic**: `TrafficSignals.cs` decides the colour. The van reads it. Nothing else.
- **Visual**: `TrafficLightVisual.cs` shows the colour on a post. It reads `TrafficSignals`, and has no timer of its own.

## Timing (`TrafficSignals`)
- Cycle: **20 seconds** (`CycleSeconds`).
- East-west approach: **green 0 to 8 s**, **amber 8 to 10 s**, **red 10 to 20 s**.
- North-south approach: the same pattern, shifted by 10 seconds, so it is green when east-west is red.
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
- At night each post has three point lights (green, amber, red) in `Lamps[3]`. They show only the current state.
- Not checked visually. Point lights are heavy on the test machine's integrated GPU.

## Open
- Decided 2026-11-21: one head per arm on the near-side kerb (Stage 3 above). Only the crossings with three or more arms get heads.
- Verify in Play: every arm shows its own light, and the van stops at red and goes at green. Not yet checked.
