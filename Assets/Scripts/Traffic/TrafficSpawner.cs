using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Creates the traffic cars when Play starts and keeps traffic moving (Docs\15).
    ///   - Each car is placed on a free road tile (not inside a crossing, not near the van), with a random model.
    ///   - A car stuck for StuckSeconds (a rare gridlock loop) is moved to a free tile elsewhere.
    ///   - The van has priority: a car that has blocked it for VanPrioritySeconds is moved away.
    /// Added to the scene by the menu item "Delivery/Stage 7 - Add Traffic Cars (scene)".
    /// </summary>
    public class TrafficSpawner : MonoBehaviour
    {
        [Tooltip("Car models (Kenney car-kit). One is picked at random for each car.")]
        public GameObject[] CarModels;
        [Tooltip("How many traffic cars drive around the city.")]
        public int CarCount = 60;
        [Tooltip("Length of a car, in tiles (one tile is 8 m, so 0.55 is about 4.4 m). Used only when ModelsInMetres is off.")]
        public float CarLengthTiles = 0.55f;
        [Tooltip("On: the car models are modelled in metres (the Generic Passenger Cars pack) and keep their real size. " +
                 "Off: every model is scaled to CarLengthTiles (the Kenney cars, which have no real-world size).")]
        public bool ModelsInMetres = true;
        [Tooltip("Metres in one tile (the same as DeliveryAgent.TileMetres).")]
        public float MetresPerTile = 8f;
        [Tooltip("Size of the cars compared with their real size. The Kenney houses and roads are drawn larger than " +
                 "life (a lane is a whole 8 m tile), so real-size cars look small: 1.82 (1.3 x 1.4, asked for on " +
                 "2026-12-06) fits them. The van uses the same factor (VanSetup).")]
        public float CarSizeScale = 1.82f;
        [Tooltip("Seed for the car places, models and goals, so every run starts the same.")]
        public int Seed = 7;
        [Tooltip("A car standing still this long is moved to a free tile elsewhere (gridlock relief).")]
        public float StuckSeconds = 40f;
        [Tooltip("A car that has blocked the van this long is moved away (the van has priority).")]
        public float VanPrioritySeconds = 10f;

        /// <summary>Cars moved because they were stuck (for the run report).</summary>
        public int MovedWhenStuck { get; private set; }
        /// <summary>Cars moved because they blocked the van too long (for the run report).</summary>
        public int MovedForVan { get; private set; }

        [Tooltip("Seconds a crashed car stands still before it drives on again from the same lane.")]
        public float WreckSeconds = 4f;

        /// <summary>Crashes so far (each one turns two cars into wrecks).</summary>
        public int Crashes { get; private set; }
        /// <summary>The cars, for the run report and the debug views.</summary>
        public readonly List<TrafficCar> Cars = new List<TrafficCar>();

        private RoadNetwork _network;
        private DeliveryAgent _van;
        private System.Random _random;

        private void Start()
        {
            _network = FindObjectOfType<RoadNetwork>();
            _van = FindObjectOfType<DeliveryAgent>();
            Spawn();
        }

        /// <summary>Makes the cars and places them on the road. Start calls it; the soak test calls it directly.</summary>
        public void Spawn()
        {
            if (_network == null) _network = FindObjectOfType<RoadNetwork>();
            if (_network == null || CarModels == null || CarModels.Length == 0 || CarCount <= 0) return;
            _random = new System.Random(RunSeeds.Traffic ?? Seed);
            for (int carIndex = 0; carIndex < CarCount; carIndex++)
            {
                var car = CreateCar(carIndex);
                if (!PlaceSomewhere(car, 4)) { Destroy(car.gameObject); break; }
                Cars.Add(car);
            }
            _carsMade = CarCount;
            if (_van != null) _van.Report($"Traffic: {Cars.Count} cars on the road");
        }

        private void Update()
        {
            Step(Time.deltaTime);
        }

        /// <summary>One step for all cars: crashes, wrecks, stuck cars and the van's priority. Update calls it in Play mode.</summary>
        public void Step(float deltaTime)
        {
            CheckCrashes(deltaTime);
            // Every car moves here, in list order, so the same run gives the same result every time.
            foreach (var car in Cars) car.Step(deltaTime);
            // StuckSeconds does not count waiting at a red light, so only real gridlock moves a car.
            foreach (var car in Cars)
            {
                if (car.Wrecked || car.StuckSeconds < StuckSeconds) continue;
                string reason = WaitChain(car);
                if (PlaceSomewhere(car, 6))
                {
                    MovedWhenStuck++;
                    if (_van != null) _van.Report($"Traffic: {car.name} stuck {StuckSeconds:F0} s ({reason}), moved elsewhere");
                }
            }
            // Van priority: only a car that is itself stuck (not one waiting at a light or in a moving queue).
            var blocker = _van != null ? _van.BlockingCar : null;
            if (blocker != null && !blocker.Wrecked && _van.CarBlockedSeconds >= VanPrioritySeconds && blocker.StuckSeconds >= VanPrioritySeconds)
            {
                string reason = blocker.WaitReason;
                if (PlaceSomewhere(blocker, 6))
                {
                    MovedForVan++;
                    _van.Report($"Traffic: {blocker.name} blocked the van for {VanPrioritySeconds:F0} s ({reason}), moved away");
                }
            }
        }

        private int _carsMade;   // counts every car made, so each replacement gets a new name

        /// <summary>
        /// Crash handling, run every frame. Two living cars that overlap both become wrecks (physics bodies that push
        /// each other). A wreck is removed after WreckSeconds and replaced by a new car on a free tile.
        /// </summary>
        /// <summary>Combined speed (tiles per second) of two cars that touch, above which they crash.</summary>
        public const float CrashSpeed = 2.5f;

        private static Vector3 Flat(Vector3 vector) => new Vector3(vector.x, 0f, vector.z);

        private void CheckCrashes(float deltaTime)
        {
            float tile = _network.Layout.Tile;
            for (int i = 0; i < Cars.Count; i++)
            {
                var car = Cars[i];
                if (car.Wrecked) continue;
                for (int j = i + 1; j < Cars.Count; j++)
                {
                    var other = Cars[j];
                    if (other.Wrecked) continue;
                    // Positions in tiles, flat. Cars that are far apart cannot touch.
                    Vector3 offset = Flat(other.transform.position - car.transform.position) / tile;
                    float reach = car.CarHalfLength + other.CarHalfLength;
                    if (offset.sqrMagnitude > reach * reach * 4f + 1f) continue;
                    if (!BodiesOverlap(car, other, offset)) continue;
                    // Only a real impact wrecks cars. Slow contact (queues, nose to tail) does not count.
                    // Closing speed: how fast the two cars approach each other along the line between them. Two cars
                    // driving the same way at the same speed close at 0 and never crash; a head-on hit counts fully.
                    if (offset.sqrMagnitude < 1e-6f) continue;
                    Vector3 toOther = offset.normalized;
                    Vector3 relativeVelocity = Flat(car.Heading) * (float)car.Speed - Flat(other.Heading) * (float)other.Speed;
                    double closingSpeed = Vector3.Dot(relativeVelocity, toOther);
                    if (closingSpeed < CrashSpeed) continue;
                    if (Crashes < 40)
                        Debug.Log($"[Crash] {car.name} at {car.Tile} speed={car.Speed:F2} heading={car.Heading} and {other.name} at {other.Tile} speed={other.Speed:F2} heading={other.Heading} closing={closingSpeed:F2} gap={offset.magnitude:F2} routeA={car.RouteText} routeB={other.RouteText}");
                    car.Wreck();
                    other.Wreck();
                    Crashes++;
                    if (_van != null) _van.Report($"Traffic: {car.name} and {other.name} crashed");
                    break;
                }
            }

            // A crashed car waits WreckSeconds where it stopped, then drives on from the same lane.
            foreach (var car in Cars)
            {
                if (!car.Wrecked) continue;
                car.AddWreckedTime(deltaTime);
                if (car.WreckedSeconds >= WreckSeconds) car.Recover();
            }
        }

        /// <summary>Half the width of a car, in tiles (cars are about 0.4 tile wide once scaled).</summary>
        private const float CarHalfWidthTiles = 0.2f;

        /// <summary>
        /// True if the two car bodies overlap, both measured in the frame of each car: a car's body is a rectangle
        /// CarHalfLength along its heading and CarHalfWidthTiles across it. 'offset' is from car to other, in tiles.
        /// No physics is used, so the answer is the same in Play mode and in the soak test.
        /// </summary>
        private static bool BodiesOverlap(TrafficCar car, TrafficCar other, Vector3 offset)
        {
            return BodyContains(car, other, offset) && BodyContains(other, car, -offset);
        }

        private static bool BodyContains(TrafficCar body, TrafficCar other, Vector3 offsetFromBody)
        {
            Vector3 heading = Flat(body.Heading);
            float along = Vector3.Dot(offsetFromBody, heading);
            float across = (offsetFromBody - heading * along).magnitude;
            float reachAlong = body.CarHalfLength + other.CarHalfLength;
            return Mathf.Abs(along) < reachAlong && across < 2f * CarHalfWidthTiles;
        }

        /// <summary>Makes one car: an empty object with TrafficCar, and a random model under it scaled to CarLengthTiles.</summary>
        private TrafficCar CreateCar(int carIndex)
        {
            var carObject = new GameObject($"Car {carIndex}");
            carObject.transform.SetParent(transform, false);
            var model = Instantiate(CarModels[_random.Next(CarModels.Length)], carObject.transform);
            // The models face +z and stand on the ground at their pivot.
            float tile = _network.Layout.Tile;
            float lengthTiles = CarLengthTiles;
            if (ModelsInMetres)
            {
                // Real size (metres -> world units) times CarSizeScale. The car's own length (along +z) is then its
                // length in the traffic rules.
                model.transform.localScale *= CarSizeScale * tile / MetresPerTile;
                var bounds = BoundsOf(model);
                if (bounds.size.z > 0f) lengthTiles = bounds.size.z / tile;
            }
            else
            {
                // No real size: scale so the longest side is CarLengthTiles.
                var bounds = BoundsOf(model);
                float length = Mathf.Max(bounds.size.x, bounds.size.z);
                if (length > 0f) model.transform.localScale *= CarLengthTiles * tile / length;
            }
            // The wheels turn as the car moves (WheelSpin). The tile size turns the wheel radius into tiles.
            // Cars are driven by the traffic rules, not by physics: any Rigidbody in the model is switched off.
            foreach (var body in model.GetComponentsInChildren<Rigidbody>())
            {
                body.isKinematic = true;
                body.useGravity = false;
            }
            var wheelSpin = model.AddComponent<WheelSpin>();
            wheelSpin.TileSize = tile;
            Paint(model);
            var car = carObject.AddComponent<TrafficCar>();
            car.Network = _network;
            car.CarHalfLength = lengthTiles * 0.5f;
            return car;
        }

        /// <summary>
        /// Puts the car on a random free road tile at least 'minDistanceFromVan' tiles from the van,
        /// outside crossings, facing a legal direction. Returns false if no tile was found.
        /// </summary>
        private bool PlaceSomewhere(TrafficCar car, int minDistanceFromVan)
        {
            var roads = _network.Layout.Roads;
            var occupancy = RoadOccupancy.For(_network);
            Vector2Int vanTile = _van != null
                ? new Vector2Int(Mathf.RoundToInt(_van.transform.position.x / _network.Layout.Tile),
                                 Mathf.RoundToInt(_van.transform.position.z / _network.Layout.Tile))
                : new Vector2Int(-100, -100);
            // Every road tile is tried, in a shuffled order, so a car is only left out when there really is no room.
            var order = new List<Vector2Int>(roads);
            for (int i = order.Count - 1; i > 0; i--)
            {
                int swap = _random.Next(i + 1);
                (order[i], order[swap]) = (order[swap], order[i]);
            }
            foreach (var tile in order)
            {
                // Only plain lane tiles with no vehicle on them or next to them (no crossings, merges or spurs).
                if (occupancy.IsConflict(tile) || !Clear(occupancy, tile, car)) continue;
                if (Mathf.Abs(tile.x - vanTile.x) + Mathf.Abs(tile.y - vanTile.y) < minDistanceFromVan) continue;
                // heading: a legal first step from this tile (lane direction or one-way street).
                Vector2Int heading = Vector2Int.zero;
                foreach (var step in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                    if (_network.CanDrive(tile, tile + step) && Clear(occupancy, tile + step, car)) { heading = step; break; }   // room ahead to drive on; the car behind does not matter
                if (heading == Vector2Int.zero) continue;
                car.Place(tile, heading, _random.Next());
                return true;
            }
            return false;
        }

        /// <summary>
        /// Who waits for whom, for the log: "Car 4 (behind Car 7) -> Car 7 (waiting at (9, 27): ...) -> ...".
        /// Follows WaitingFor up to 8 vehicles, or until the chain loops back or reaches the van.
        /// </summary>
        private static string WaitChain(TrafficCar car)
        {
            var text = new System.Text.StringBuilder();
            var seen = new HashSet<TrafficCar>();
            IRoadUser current = car;
            for (int step = 0; step < 8 && current != null; step++)
            {
                if (step > 0) text.Append(" -> ");
                if (!(current is TrafficCar link)) { text.Append(current.Name); break; }
                if (!seen.Add(link)) { text.Append(link.name + " (loop)"); break; }
                text.Append($"{link.name} at {link.Tile} ({link.WaitReason})");
                current = link.WaitingFor;
            }
            return text.ToString();
        }

        /// <summary>
        /// Gives the car a random colour from CarPalette (the list shared with the garage scene).
        /// </summary>
        private void Paint(GameObject model)
        {
            var colours = CarPalette.Colours;
            CarPalette.Paint(model, colours[_random.Next(colours.Length)]);
        }

        /// <summary>World-space box around every renderer of a model.</summary>
        private static Bounds BoundsOf(GameObject model)
        {
            var bounds = new Bounds(model.transform.position, Vector3.zero);
            foreach (var part in model.GetComponentsInChildren<Renderer>()) bounds.Encapsulate(part.bounds);
            return bounds;
        }

        /// <summary>True if no vehicle other than 'car' has its centre on this tile.</summary>
        private static bool Clear(RoadOccupancy occupancy, Vector2Int tile, TrafficCar car)
        {
            foreach (var user in occupancy.UsersOn(tile)) if (!ReferenceEquals(user, car)) return false;
            // Cars can be longer than a tile: also keep clear of any vehicle whose body reaches this tile.
            var layout = occupancy.GetComponent<RoadNetwork>().Layout;
            Vector3 centre = layout.WorldOf(tile);
            foreach (var other in occupancy.Users)
            {
                if (ReferenceEquals(other, car)) continue;
                Vector3 offset = other.Position - centre;
                offset.y = 0f;
                if (offset.magnitude / layout.Tile < other.HalfLength + car.CarHalfLength + occupancy.StandstillGap) return false;
            }
            return true;
        }
    }
}
