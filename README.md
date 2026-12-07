# Delivery Project

A Unity-based delivery simulation set in a procedurally generated UK-style city. A delivery van plans routes between depots, warehouses, pickups and delivery stops while navigating roads, traffic lights and other traffic.

## Features

- Seeded city generation with a road network, buildings, stops and traffic signals
- Ant Colony Optimisation (ACO) for choosing a delivery-stop order, with road-network pathfinding
- Van driving, parcel loading and delivery/pickup tasks
- Traffic-light awareness, including a dashcam-based recognition extension
- MobileNet parcel recognition and a Gemini-powered chatbot integration
- Camera controls and in-game visualisations for routes, stops and the road graph

## Getting started

1. Install **Unity 6000.0.58f2** (Unity 6).
2. In Unity Hub, choose **Add** and select this repository's project folder.
3. Open the project and let Unity import the assets and resolve packages.
4. Open the project's main scene from the Unity Editor and press **Play**.

Some integrations that use external services require local configuration. Keep API keys and other secrets out of the repository.

## Controls

| Key | Action |
|---|---|
| `Space` | Start a delivery run |
| `1`-`4` | Switch camera views |
| `B` | Close a road ahead and trigger replanning |
| `V` | Show the ACO route visualisation |
| `P` | Show stop locations and placement candidates |
| `K` | Show the dashcam view |
| `G` | Toggle the road-graph overlay |
| `/` | Show the in-game help panel |

## Project guide

- [`Docs/README.md`](Docs/README.md) — documentation index
- [`Docs/LEARNING-GUIDE.md`](Docs/LEARNING-GUIDE.md) — systems explained in reading order, with a code map
- [`Docs/08-build-pipeline.md`](Docs/08-build-pipeline.md) — editor build stages and regeneration workflow
- [`Docs/TODO.md`](Docs/TODO.md) — current hand-in checklist and known follow-up work

The project targets Unity 6. Check the documentation for build-stage details and current verification status before making changes.
