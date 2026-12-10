# 16. Remaining work (handoff, 2026-12-08)

Deadline: **Monday 14 December 2026, before 2:00 pm**, Canvas Portfolio portal.
`10-status-and-decisions.md` is the authoritative status and decisions file. This page lists only what is still open. If the two disagree, `10` wins.
Upload checklist: `..\..\Submission-6CS014\UPLOAD-CHECKLIST.md`.

Status key: **DONE** = built and checked. **BUILT** = built, not checked in Play or on the phone. **OPEN** = not started or not solved.

---

## 1. Submission

| Status | Item | Who | Notes |
|---|---|---|---|
| OPEN | Three full simulation runs, recorded with console visible | you | For the Performance slide. |
| OPEN | Clips `overview.mp4`, `extension1.mp4`, `extension2.mp4`, `extension3.mp4` | you | Save in `Submission-6CS014\clips\`. Record with `Video-Recording\screen-recorder.py`. |
| OPEN | Performance slide with measured run figures | me | Blocked on section 2. Do not invent figures. |
| BUILT | Presentation v3 on the provided template | me | `Submission-6CS014\6CS014_Task1_Presentation_v3.pptx`. Clip slots not filled yet. v2 and the original (locked by LibreOffice) are superseded. |
| OPEN | Narrated video, about 5 min | you | Narrate the slides with clips embedded. Unity can be closed during narration. Script: `Video-Recording\VIDEO-SCRIPT.md` (its OBS lines are out of date). |
| OPEN | Update `VIDEO-SCRIPT.md` for `screen-recorder.py`; remove the corrupted backtick line | me | |
| OPEN | Confirm "No tutorials were followed" or list tutorials | you | `Assets_and_Tutorials_Used.docx` |
| OPEN | Check MobileNetV2 and ImageNet label source rows | you | P2 |
| OPEN | Task 2 report: check 18.9% top-5 error (Krizhevsky 2012) and 30 fps (Bojarski 2016) | you | |
| OPEN | Task 2 report: pick one post-2018 and one complex-systems source | you | Then I add them. |
| OPEN | Check Gemini model name `gemini-3.8-flash` with one live question | you | Fix the name if it fails. |
| OPEN | Rebuild `DeliveryProject-UnityProject.zip` last; check no key or cache file is inside | me | |
| OPEN | Delete `Assets/Art/Showroom` (10 duplicate materials) and `Assets/Screenshots` (about 22 images) | you or me | Needs your explicit go-ahead. Nothing references the showroom copies. |

---

## 2. Performance check (blocks the slide)

- **Resolved 2026-12-10 (from `Editor-prev.log`, the run that ended 21:55):** the planned route is **2,032 m**, not 2,832 m (the 11 `[Leg]` plans add up to 2,032 m). The run finished with 5 deliveries, 10 parcels collected, **297.00 s** and **1,964.0 m**. That is 3.4% under the plan, so the distance counter agrees with the route. The 643.6 s / 3,914 m run came from an older build and is not reproduced here. Every delivered or picked-up leg was within a few metres of its `[Leg]` plan.
- **Still open:** three runs for slide 7. The current build has only one full run in the log. Each run prints `=== DELIVERY RUN COMPLETE ===` to `~/.config/unity3d/Editor.log`.

---

## 3. Traffic

| Status | Item | Notes |
|---|---|---|
| BUILT | Crashed cars drive again on their road (glide, no delete or respawn) | Only count stability checked. Watch one glide. |
| BUILT | Crash needs combined speed ≥ 2.5 tiles/s (`CrashSpeed`) | Crashes dropped. Slow contacts just stop. |
| BUILT | Obstacle sensor off by default (`ObstacleSensorOn`) | No false braking in a short run. |
| BUILT | Platoon: a car follows its leader through a junction (same lane and heading) | Green-light throughput not measured. |
| OPEN | Junction deadlock at 5× speed (about 11 cars stuck over 20 s) | Not traced. May be the van holding a lane. Test at 1× for about 2 min first. |
| OPEN | One crash after the platoon change | Not reproduced. |
| OPEN | Van stalls at junctions and crosses red lights | Seen in the log. |
| OPEN | Van drives through parked or stopped cars (the Lamborghini case) | The van checks only booked tiles. Option: a physics box in front of the van. Needs your go-ahead. |
| OPEN | Teleport "pops": long-stuck teleport and van-priority move | You don't want pops. Removing them may cause permanent jams. Needs a decision. |
| DONE | Off-road cars through buildings | Cause: junction curve over long runs. Verified 30 s at 5×. Re-check in a longer run. |

---

## 4. Vehicles, materials, layout

| Status | Item | Notes |
|---|---|---|
| BUILT | Car colours from `Assets\Scripts\Traffic\CarPalette.cs`, shared by traffic and the garage (`Assets\Scenes\CarGarage.unity`) | Confirm in Play. |
| BUILT | Glass tinted to about 45%; tyres light grey rubber | Confirm visually. |
| BUILT | Van body material `Body_Van.mat` (white) | Van is the Minivan size (5.19 m) and doesn't look like a delivery van. **Decision:** (1) van from the new car pack, (2) Kenney delivery van, or (3) keep and make it bigger (state the length). |
| OPEN | New car model pack | User is switching packs; re-check traffic, colours and materials after the switch. |
| BUILT | Edge lines (2 per edge), dashed centre lines, stop lines; bend lines added | Re-check close up at bends and junctions. Junctions still have no lines. |
| BUILT | Street lamps (170, `StreetLightSetup.cs`) | Close-up not checked. Possible frame-rate cost. |
| OPEN | Day/night cycle | Not checked visually (`DayNightCycle.cs`). |
| OPEN | Traffic light placement (12 junctions, 40 heads on 32 poles) | Visual check; decide which junctions get signals. |
| OPEN | Pixelation in the Game view | Cause unknown. Needs a screenshot of the Game view toolbar and Quality settings. |
| OPEN | ACO visual | `AntColonyOptimizer.OnRound` can drive it. Decide what to show. |
| OPEN | Stranding: two stops on one tile makes ACO return nothing | Log: "ACO found no route". |
| OPEN | Route rules | Two-way local streets and U-turns at junctions are decided (`10`, `13`). Check the build in Unity; it is not run yet. |
| OPEN | Camera presets for presenting (overview, van, junction close-up) on keys 1–3 | |
| OPEN | Van stop feel: instant stop at each stop | Optional braking ramp. |

---

## 5. Phone app and recorder

| Status | Item | Notes |
|---|---|---|
| BUILT | Earphones mic option asks Android for the Bluetooth input by name | Past tests still recorded the phone mic. Test with `adb logcat -s PcRemoteMic` while speaking. APK in the phone's Downloads. |
| BUILT | "Default mic" not recording: the switch now waits for the old recording to stop | Test on the phone. |
| BUILT | Noise suppressor off in the APK | |
| BUILT | Screen stream toggle stops the stream on the PC (client test: 33 frames on, 0 off) | Reopen the app on the phone. Touch and scroll blocked when off. |
| OPEN | Phone mic latency about 500 ms to 1 s | Restart PipeWire to apply the smaller buffer. Audio cuts out briefly; never while recording. |
| BUILT | Recorder: noise gate slider (default off), clean-up chain, meter at 50 ms | Gate tested on synthetic audio only. Set by ear. Check the meter responds. |
| OPEN | Recorder: input device picker | Not confirmed. |
| DONE | Desktop launcher `~\Desktop\6cs014-recorder.desktop` | |

---

## 6. Environment

- **Unity MCP:** registered as `UnityMCP` (`claude mcp list`). Bridge answers on port 8080. Tools load only after `/mcp`. If the tool list times out, check Unity is idle and retry.
- **Memory guard:** stopped and disabled by the user. Config is notify-only (`~\.config\mem-guard\config.json`, backup `.bak`). Don't re-enable without reading its behaviour; it paused and killed Unity before.
- **Sudo password:** it was posted in chat. Change it.
- **Screen capture:** Wayland blocks background capture. Record with `screen-recorder.py`.

---

## Suggested order

1. `/mcp` to reconnect Unity.
2. One full simulation run to the end; read `[Leg]` and `[Van]` in `Editor.log`. Close section 2.
3. Record the three runs and four clips (user). Put them in `clips\`.
4. Performance slide with measured figures; embed clips; rebuild the deck; check it renders.
5. Timed script; update `VIDEO-SCRIPT.md`.
6. Task 2 report and Assets doc (user).
7. Zip last.
8. Traffic and vehicle items only where they don't block the submission. Decide the van model and junction signals first, since they change the recording.

## Decisions needed from the user

1. Van model: option 1, 2 or 3 (section 4).
2. Keep or remove the teleport pops (section 3).
3. Add a physics check so the van stops for parked cars (section 3)?
4. Restart PipeWire now to cut mic latency (section 5)?
5. Delete `Assets\Art\Showroom` and `Assets\Screenshots` (section 1)?
