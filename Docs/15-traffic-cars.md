# 15. Traffic cars and the safety zone

Extension (brief example: "other vehicles, safety zone"). Approved by the user on 2026-12-06: dashcam first with a rule-based backup; many cars ("u can fit 100 cars here").

## No physics: following plus booking at conflict tiles

The city has no colliders (CLAUDE.md), and the van does not use physics. Cars do not use physics either. Two rules in the shared traffic table (`RoadOccupancy`, on the RoadNetwork object) keep every vehicle apart:

1. **Car-following on normal lane tiles.** A lane tile is one-way with one way in, so vehicles on it can only be one behind another. Each vehicle finds the nearest vehicle in front on its own route (the leader, `FindLeader`) and limits its speed to `v = sqrt(vLeader^2 + 2 a d)` (`SafeSpeed`), where d is the bumper-to-bumper gap minus a standstill gap (0.12 tiles, about 1 m) and a time headway (0.5 s x speed). It can always stop behind the leader, and a queue moves off together on green instead of one car at a time.
2. **Booking at conflict tiles**, where two paths can meet: junction crossings (2 x 2 lattice areas), merges (more than one tile can drive into it) and two-way single-lane spurs. A run of conflict tiles is booked all at once, only if nobody is in it and there is room for the vehicle on the exit tile after it, so two vehicles never meet in it and nobody stops inside a crossing.
3. **Lights:** a vehicle may book a signal junction's crossing only on green, or on amber when it is too close to stop (Docs/03). If it had booked it and the light changes while it can still stop, it gives the booking back and stops at its stop line (cars 1.0 tiles before the junction tile centre, the van 1.7 so its dashcam sees the light).

History (2026-12-06): the first version booked every tile, one vehicle per 8 m tile. The user saw queues move off one car at a time ("first car moves, second waits for it to make the distance") and vehicles kept a whole tile apart; it was replaced by the two rules above. A bug in the first version also let two cars overlap after a dead-end U-turn.

## Traffic cars (`Traffic/TrafficCar.cs`)

- Models (since 2026-12-06): the 10 cars of "Generic passenger car pack" by Comrade1280 (Sketchfab, Creative Commons, credit the author; see `Assets/Art/GenericCars/CREDITS.txt`) (`Assets/Art/GenericCars`, about 4-5k triangles each, textured). The pack is one showroom FBX; `Delivery/Stage 7a - Build Generic Car Prefabs` (`Editor/City Builder/GenericCarPrefabs.cs`) cuts it into one prefab per car facing +z, and Stage 7 uses those prefabs (Kenney car-kit as fallback). They are modelled in metres and drawn 1.82 times real size (`TrafficSpawner.CarSizeScale`; the Kenney city is larger than life, a lane is a whole 8 m tile; 1.3 first, then 1.4 times that at the user's request), so 6.7-10.6 m: some are longer than one tile. For that, the room check after a crossing also looks at the tile after the exit, and cars are placed at the start with a distance check, not one per tile. Each car's own length is its length in the following rules. Before: Kenney car-kit (CC0), all scaled to 4.4 m.
- Paint: plain matte colour, no texture, no specular highlights or reflections (`GenericCarPrefabs.Matte`), so the cars match the flat Kenney city (the pack's own textured, shiny paint was black or dark olive on several cars and did not fit). Each car gets a random colour from `TrafficSpawner.PaintColours` (white, silver, grey, black, red, blue, green, beige, yellow, orange; white and silver twice as common). (`Textures/Paint/` holds grey copies of the pack textures from an earlier try; not used.)
- The van is the pack's minivan in plain white, 9.5 m (1.82 x 5.2 m), added by `Delivery/Stage 4b - Replace Van Model (scene)`, which keeps the van's settings and moves its stop line so its front stops where it did (1.36 tiles before the junction centre). The dashcam sits `MountBehindFront` (0.04 tiles) behind the van's front, so it stays 5.6 m from the light at a stop, and `MountHeight` 0.5 tiles, just above the bigger van's roof.
- Each car picks a random road tile as its goal, drives there on the network's cheapest legal route (same lane rules, one-way streets and closures as the van), then picks a new goal.
- Movement: one curve per tile, from the middle of the edge it entered by, through the tile centre, to the middle of the edge it leaves by (a quadratic Bezier curve: straight on a straight road, a smooth quarter turn at a corner).
- Stuck for 40 s (a rare gridlock loop): the car is moved to a free tile elsewhere. Waiting at a red light, or in a queue behind such a vehicle (`QueueDepth`, see below), does not count as stuck. The van has priority: a car that has blocked the van for 10 s and is itself stuck is moved too. Each move is logged with the reason.

## Deadlock rules (found in test runs, 2026-12-06)

- **Only the first vehicle in a line books the next crossing.** A car may not book past the vehicle in front of it, and gives back any booking past it. (A second car in a queue had booked the crossing before the first one; each then waited for the other.)
- **A crossing counts as booked only if every tile of it is booked**, and bookings are only given back as whole crossings. (A half-booked crossing let two cars drive in.)
- **A vehicle may drive only up to the next crossing it has not booked**, even when it is following close behind another car.
- **Two vehicles that each see the other as "in front"** (crossing at an angle on one tile) use a fixed tie-break: one goes first.
- **Queue depth.** A vehicle counts as queued (not stuck) only if the queue traces back to a real cause: a red light or the van stopped at a delivery. A loop of cars waiting for each other has no cause, so it is treated as stuck after 40 s and one car is moved. Each move is logged with the full chain of who waits for whom.
- Result: car moves when stuck went 26 -> 3 -> 0 over three full 60-car runs.

## The van and the dashcam

- The van uses the same rules as the cars (following and crossing booking): this is the backup that always stops it in time.
- **Dashcam first, by region proposal (sensor fusion).** The traffic table works like a radar: it says where the vehicle in front is. The dashcam projects a car-sized box at that spot, cuts out that part of the picture (2.2 times the car's size) and MobileNet checks it. If the ImageNet vehicle classes together reach 30 %, the car is confirmed: the van then brakes gently (`ComfortBrake`) on the camera's distance, and the K picture shows a magenta box around the car.
- The dashcam picture is rendered without the debug overlays (route line, ACO view, stop view, van marker). The blue route line was drawn over the cars and MobileNet then guessed "container ship" or "stretcher".
- **Measured limit (for the Task 2 report):** on real dashcam crops, MobileNet recognises low-poly cars seen from the side or at an angle (38-74 % vehicle), but not seen straight from behind (1-13 %; it guesses "crane", "joystick"). It was trained on photos, and cartoon cars from behind are far from that data (domain shift). Counting all of ImageNet's wheeled-vehicle classes (forklift, golf cart, ...) doubled the cars found. Close up and from behind, the following rule stops the van.
- **Generic cars vs Kenney (2026-12-06, same dashcam crops on a real road, crop 1.5 x the car):** average vehicle score from behind 6 % -> 23 %, from the front 6 % -> 38 %; cars at or above the 30 % threshold from behind 0/8 -> 3/10, from the front 0/8 -> 7/10. Textured cars close a large part of the domain gap; from behind it is still the weak view. The crop was tightened from 2.2 to 1.6 x the car (the box now uses each car's real length).
- Earlier version (replaced): fixed windows straight ahead in the van's lane at set distances. It found 1 car in 1,743 checks: cars ahead were usually around a corner or closer than the picture shows.

## Build

`Delivery/Stage 7 - Add Traffic Cars (scene)` (`Editor/City Builder/TrafficCarSetup.cs`) adds the `TrafficCars` object with `TrafficSpawner` (car models, `CarCount`). Run it after Stage 6; then Stage 9.
