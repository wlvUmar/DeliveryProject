# 07. Cameras and the walking character

## Camera numbers (order in `CameraSwitcher.Cameras`)
The number keys and the on-screen buttons use the order in the list. The walker is appended at the end at Play start.

| Key | Camera | Set up by | Controls |
|---|---|---|---|
| 1 | Cam 1 Overview | Stage 1 | Fixed view of the city |
| 2 | Cam 2 Free camera | Stage 4 (`CameraRig`) | Fly camera (below) |
| 3 | Cam 3 Van camera | Stage 4 (`CameraRig`, follows the van) | Follows the van. Opens on this one. |
| 4 | Cam 4 Walk | `DeliveryDemoController.CreateWalkCamera` at Play start | Walker (below) |

- `CameraSwitcher` handles keys 1 to 9. Only the selected camera is enabled, and it gets the `MainCamera` tag.
- The on-screen buttons show the camera names. The active one is in brackets.

## Free camera (`CameraRig`, Cam 2)
- W/S forward/back, A/D left/right, Z/X up/down, Q/E turn, right-drag to look, mouse wheel to move, Shift faster, R reset, F follow the van.

## Walking character (`WalkCharacter`, Cam 4)
Seen from eye height, on the ground. First person.

| Input | Action |
|---|---|
| W / S | Walk forward / back |
| A / D | Walk left / right |
| Shift | Run (2 times faster) |
| Mouse | Look around. The cursor locks while Cam 4 is active. |
| Esc | Free the cursor (to click the buttons). Press again to lock it. |
| Right mouse, drag | Look around (works with the cursor free) |
| Left / Right, Q / E | Turn |
| Up / Down | Look up / down |

- Starts at the depot. Eye height `EyeHeight` = 1.6 scene units (a guess; tune it).
- Walk speed `WalkSpeed` = 3 units/s (a guess; tune it).
- **Cannot enter a house lot.** It checks all four tiles of each 2 x 2 lot (`Houses` stores the corner). It slides along walls.
- **Does not collide with** lamps, traffic posts, the van, or other props. The city has no colliders.
- The map edge stops it.
- Status: built and compiled; **not yet run in Play**. Mouse speed (`LookSensitivity` 0.4) and walk speed are untested.

## Adding a camera
1. Add it to `CameraSwitcher.Cameras` (at the end, so existing keys do not change).
2. Give it a name with its number, for example "Cam 5 ...", so the button matches its key.
3. Update the table in this file and the key help row list (`HelpRows`) in `DeliveryDemoController.Ui.cs`.
