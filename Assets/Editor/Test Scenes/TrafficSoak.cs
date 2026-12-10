using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Headless traffic test (Docs\10, traffic fix). Run it in batch mode with no Unity window open:
    ///   Unity -batchmode -nographics -projectPath <project> -executeMethod DeliveryRouting.TrafficSoak.Run -logFile <log>
    /// Optional environment variables: SOAK_CARS (default 200), SOAK_SECONDS (default 300), SOAK_LABEL (file name part).
    /// It opens DeliveryDemo, turns the van off (in memory only, the scene is never saved), steps every car at a fixed
    /// 30 steps per second, and writes the counts to Logs\soak-<label>.txt. The numbers are what the traffic does
    /// on its own rules; the van is not part of this test.
    /// </summary>
    public static class TrafficSoak
    {
        private const float StepSeconds = 1f / 30f;
        private const float LongStopSeconds = 15f;     // a stop this long, away from a red light, counts as a stall
        private const int OffRoadEverySteps = 15;      // how often the off-road check runs

        public static void Run()
        {
            int carCount = EnvInt("SOAK_CARS", 200);
            int seconds = EnvInt("SOAK_SECONDS", 300);
            string label = Environment.GetEnvironmentVariable("SOAK_LABEL") ?? "run";

            EditorSceneManager.OpenScene("Assets/Scenes/DeliveryDemo.unity", OpenSceneMode.Single);
            var network = UnityEngine.Object.FindObjectOfType<RoadNetwork>();
            var spawner = UnityEngine.Object.FindObjectOfType<TrafficSpawner>();
            var van = UnityEngine.Object.FindObjectOfType<DeliveryAgent>();
            if (network == null || spawner == null)
            {
                Debug.LogError("[Soak] RoadNetwork or TrafficSpawner missing in DeliveryDemo.");
                EditorApplication.Exit(1);
                return;
            }
            if (van != null) van.gameObject.SetActive(false);

            // Awake does not run outside Play mode: build the road set the same way Play would.
            var awake = typeof(RoadNetwork).GetMethod("Awake", BindingFlags.NonPublic | BindingFlags.Instance);
            awake.Invoke(network, null);

            // The clock and the frame counter are driven by this loop, not by Unity.
            float now = 0f;
            int frame = 0;
            TrafficSignals.Clock = () => now;
            TrafficSignals.FrameNumber = () => frame;

            string clearOverride = Environment.GetEnvironmentVariable("SOAK_CLEAR_PAST_EXIT");
            if (int.TryParse(clearOverride, out int clearTiles)) RoadOccupancy.For(network).ClearTilesPastExit = clearTiles;
            spawner.CarCount = carCount;
            spawner.Spawn();
            var layout = network.Layout;
            var roadSet = new HashSet<Vector2Int>(layout.Roads);

            var stats = new Stats { Label = label, Cars = spawner.Cars.Count, Seconds = seconds };
            var previousTile = new Dictionary<TrafficCar, Vector2Int>();
            var stallSeconds = new Dictionary<TrafficCar, float>();
            int steps = Mathf.RoundToInt(seconds / StepSeconds);

            for (int step = 0; step < steps; step++)
            {
                frame++;
                now += StepSeconds;
                spawner.Step(StepSeconds);
                Measure(spawner.Cars, network, roadSet, layout.Tile, previousTile, stallSeconds, stats);

                if ((step + 1) % (30 * 30) == 0)
                    Debug.Log($"[Soak] {label} t={now:F0}s on road={stats.CarsOnRoad(spawner.Cars)} wrecked={stats.WreckedNow(spawner.Cars)} " +
                              $"crashes={spawner.Crashes} stuckMoves={spawner.MovedWhenStuck} redEntries={stats.RedEntries} " +
                              $"amberEntries={stats.AmberEntries} stalls={stats.Stalls} offRoad={stats.OffRoadSamples} tilesMoved={stats.TilesMoved:F0}");
            }

            Debug.Log($"[Soak] booked={RoadOccupancy.For(network).BookedCount}");
            // Diagnostic: who holds each booked crossing tile.
            foreach (var pair in RoadOccupancy.For(network).Bookings)
            {
                var owner = pair.Value as TrafficCar;
                Debug.Log(owner == null
                    ? $"[Soak] booking {pair.Key} owner {pair.Value.Name}"
                    : $"[Soak] booking {pair.Key} owner {owner.name} route {owner.RouteText} speed={owner.Speed:F3} wrecked={owner.Wrecked} " +
                      $"booking={owner.LastBookingCap:F2} follow={owner.LastFollowCap:F2} gap={owner.LastLeaderGap:F2} waitingFor={(owner.WaitingFor == null ? "none" : owner.WaitingFor.Name)} reason={owner.WaitReason}");
            }
            // Diagnostic: cars standing inside a crossing, and the car each one follows.
            var occupancyDiag = RoadOccupancy.For(network);
            foreach (var car in spawner.Cars)
            {
                if (car == null || car.Wrecked || !occupancyDiag.IsConflict(car.Tile)) continue;
                var sb = new System.Text.StringBuilder();
                sb.Append($"[Soak] inside {car.name} at {car.Tile} speed={car.Speed:F3} caps booking={car.LastBookingCap:F2} follow={car.LastFollowCap:F2} gap={car.LastLeaderGap:F2} waitingFor={(car.WaitingFor == null ? "none" : car.WaitingFor.Name)}");
                Debug.Log(sb.ToString());
            }
            // Diagnostic: clock, light states, and how many cars are still moving.
            int movingNow = 0;
            foreach (var car in spawner.Cars) if (car != null && !car.Wrecked && car.Speed > 0.02) movingNow++;
            Debug.Log($"[Soak] end clock={now:F1}s EW={TrafficSignals.StateFor(true)} NS={TrafficSignals.StateFor(false)} movingCars={movingNow} booked={RoadOccupancy.For(network).BookedCount}");
            // Diagnostic: who is stopped at the end, and what each one waits for.
            int shown = 0;
            foreach (var car in spawner.Cars)
            {
                if (car == null || car.Wrecked || car.Speed >= 0.02 || shown >= 6) continue;
                shown++;
                var chain = new System.Text.StringBuilder();
                IRoadUser current = car;
                for (int step = 0; step < 6 && current != null; step++)
                {
                    if (!(current is TrafficCar link)) { chain.Append(" -> " + current.Name); break; }
                    chain.Append($" -> {link.name} at {link.Tile} q={link.QueueDepth} light={link.WaitingAtLight} wrecked={link.Wrecked} ({link.WaitReason})");
                    current = link.WaitingFor;
                }
                Debug.Log($"[Soak] stopped {car.name}: {chain}");
                Debug.Log($"[Soak] {car.name} speed={car.Speed:F3} caps: booking={car.LastBookingCap:F3} follow={car.LastFollowCap:F3} leaderGap={car.LastLeaderGap:F3} queue={car.QueueDepth} atLight={car.WaitingAtLight}");
            }

            stats.Crashes = spawner.Crashes;
            stats.MovedWhenStuck = spawner.MovedWhenStuck;
            stats.CarsAtEnd = stats.CarsOnRoad(spawner.Cars);
            string text = stats.ToText();
            Debug.Log(text);
            string folder = Path.Combine(Application.dataPath, "..", "Logs");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, $"soak-{label}.txt"), text);
            EditorApplication.Exit(0);
        }

        /// <summary>Counts the events of one step: entries into signal crossings, stalls, time moved, off-road cars.</summary>
        private static void Measure(List<TrafficCar> cars, RoadNetwork network, HashSet<Vector2Int> roadSet, float tile,
                                    Dictionary<TrafficCar, Vector2Int> previousTile, Dictionary<TrafficCar, float> stallSeconds, Stats stats)
        {
            const float dt = StepSeconds;
            bool checkOffRoad = stats.StepCount % OffRoadEverySteps == 0;
            stats.StepCount++;
            foreach (var car in cars)
            {
                if (car == null) continue;
                if (car.Wrecked) { stats.WreckedSeconds += dt; continue; }

                // Moved along the road.
                stats.TilesMoved += car.Speed * dt;

                // Entering a signal crossing: which light did it see?
                var tileNow = car.Tile;
                if (previousTile.TryGetValue(car, out var before) && before != tileNow
                    && TrafficSignals.IsSignalTile(tileNow) && network.IsJunctionTile(tileNow)
                    && !(TrafficSignals.IsSignalTile(before) && network.IsJunctionTile(before)))
                {
                    bool eastWest = tileNow.y == before.y;
                    var state = TrafficSignals.StateFor(eastWest);
                    if (state == LightState.Red || state == LightState.RedAmber)
                    {
                        stats.RedEntries++;
                        if (stats.RedEntries <= 12)
                            Debug.Log($"[RedEntry] {car.name} from {before} into {tileNow} state={state} speed={car.Speed:F2} booking={car.LastBookingCap:F2} follow={car.LastFollowCap:F2} gap={car.LastLeaderGap:F2} route {car.RouteText} t={TrafficSignals.Clock():F1}");
                    }
                    else if (state == LightState.Amber) stats.AmberEntries++;
                    else stats.GreenEntries++;
                }
                previousTile[car] = tileNow;

                // Stalls: stopped for a long time when not held by a red light.
                // A stop with no real cause: not at a red light, and not in a queue behind one. This is the
                // hesitation and gridlock count.
                bool stoppedNow = car.Speed < 0.02 && !car.WaitingAtLight && car.QueueDepth < 0;
                if (stoppedNow)
                {
                    stallSeconds.TryGetValue(car, out float seconds);
                    stallSeconds[car] = seconds + dt;
                    if (seconds < LongStopSeconds && seconds + dt >= LongStopSeconds) stats.Stalls++;
                }
                else stallSeconds.Remove(car);

                // Off the road: the car's centre is not near a road tile centre.
                if (checkOffRoad)
                {
                    var position = car.Position;
                    var cell = new Vector2Int(Mathf.RoundToInt(position.x / tile), Mathf.RoundToInt(position.z / tile));
                    var centre = new Vector3(cell.x * tile, 0f, cell.y * tile);
                    var offset = new Vector3(position.x - centre.x, 0f, position.z - centre.z);
                    if (!roadSet.Contains(cell) || offset.magnitude > 0.75f * tile)
                    {
                        stats.OffRoadSamples++;
                    }
                }
            }
        }

        private static int EnvInt(string name, int fallback)
        {
            string text = Environment.GetEnvironmentVariable(name);
            return int.TryParse(text, out int value) ? value : fallback;
        }

        private class Stats
        {
            public string Label;
            public int Cars, Seconds, StepCount;
            public int RedEntries, AmberEntries, GreenEntries, Stalls, OffRoadSamples;
            public double TilesMoved;
            public double WreckedSeconds;
            public int Crashes, MovedWhenStuck, CarsAtEnd;

            public int CarsOnRoad(List<TrafficCar> cars)
            {
                int count = 0;
                foreach (var car in cars) if (car != null && !car.Wrecked) count++;
                return count;
            }

            public int WreckedNow(List<TrafficCar> cars)
            {
                int count = 0;
                foreach (var car in cars) if (car != null && car.Wrecked) count++;
                return count;
            }

            public string ToText()
            {
                return $"[Soak] {Label}: cars={Cars} seconds={Seconds}\n" +
                       $"crashes={Crashes}\n" +
                       $"wreckedCarSeconds={WreckedSeconds:F0}\n" +
                       $"redLightEntries={RedEntries}\n" +
                       $"amberEntries={AmberEntries}\n" +
                       $"greenEntries={GreenEntries}\n" +
                       $"stallsOver{LongStopSeconds:F0}s={Stalls}   (stopped, no red light, no queue cause)\n" +
                       $"stuckMoves={MovedWhenStuck}\n" +
                       $"offRoadSamples={OffRoadSamples}\n" +
                       $"tilesMoved={TilesMoved:F0}\n" +
                       $"carsOnRoadAtEnd={CarsAtEnd}\n";
            }
        }
    }
}
