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
        [Tooltip("Paint colours. Each car gets one at random. The car models have light grey paint, so this colour " +
                 "is the colour you see. Repeat a colour to make it more common (as on real roads: white, grey, black).")]
        public Color[] PaintColours =
        {
            // Roughly how common each colour is on real roads: white, black, grey and silver are most of them.
            new Color(0.90f, 0.90f, 0.89f), new Color(0.90f, 0.90f, 0.89f), new Color(0.90f, 0.90f, 0.89f),   // white
            new Color(0.07f, 0.07f, 0.08f), new Color(0.07f, 0.07f, 0.08f),                                       // black
            new Color(0.32f, 0.33f, 0.35f), new Color(0.32f, 0.33f, 0.35f),                                       // dark grey
            new Color(0.62f, 0.64f, 0.66f), new Color(0.62f, 0.64f, 0.66f),                                       // silver
            new Color(0.10f, 0.17f, 0.33f),                                                                       // dark blue
            new Color(0.25f, 0.36f, 0.52f),                                                                       // mid blue
            new Color(0.45f, 0.07f, 0.08f),                                                                       // dark red
            new Color(0.62f, 0.12f, 0.10f),                                                                       // red
            new Color(0.14f, 0.24f, 0.18f),                                                                       // dark green
            new Color(0.62f, 0.57f, 0.47f),                                                                       // beige
            new Color(0.32f, 0.22f, 0.16f),                                                                       // brown
        };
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
        /// <summary>The cars, for the run report and the debug views.</summary>
        public readonly List<TrafficCar> Cars = new List<TrafficCar>();

        private RoadNetwork _network;
        private DeliveryAgent _van;
        private System.Random _random;

        private void Start()
        {
            _network = FindObjectOfType<RoadNetwork>();
            _van = FindObjectOfType<DeliveryAgent>();
            if (_network == null || CarModels == null || CarModels.Length == 0 || CarCount <= 0) return;
            _random = new System.Random(Seed);
            for (int carIndex = 0; carIndex < CarCount; carIndex++)
            {
                var car = CreateCar(carIndex);
                if (!PlaceSomewhere(car, 4)) { Destroy(car.gameObject); break; }
                Cars.Add(car);
            }
            if (_van != null) _van.Report($"Traffic: {Cars.Count} cars on the road");
        }

        private void Update()
        {
            // StuckSeconds does not count waiting at a red light, so only real gridlock moves a car.
            foreach (var car in Cars)
            {
                if (car.StuckSeconds < StuckSeconds) continue;
                string reason = WaitChain(car);
                if (PlaceSomewhere(car, 6))
                {
                    MovedWhenStuck++;
                    if (_van != null) _van.Report($"Traffic: {car.name} stuck {StuckSeconds:F0} s ({reason}), moved elsewhere");
                }
            }
            // Van priority: only a car that is itself stuck (not one waiting at a light or in a moving queue).
            var blocker = _van != null ? _van.BlockingCar : null;
            if (blocker != null && _van.CarBlockedSeconds >= VanPrioritySeconds && blocker.StuckSeconds >= VanPrioritySeconds)
            {
                string reason = blocker.WaitReason;
                if (PlaceSomewhere(blocker, 6))
                {
                    MovedForVan++;
                    _van.Report($"Traffic: {blocker.name} blocked the van for {VanPrioritySeconds:F0} s ({reason}), moved away");
                }
            }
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
            for (int attempt = 0; attempt < 200; attempt++)
            {
                var tile = roads[_random.Next(roads.Count)];
                // Only plain lane tiles with no vehicle on them or next to them (no crossings, merges or spurs).
                if (occupancy.IsConflict(tile) || !Clear(occupancy, tile, car)) continue;
                if (Mathf.Abs(tile.x - vanTile.x) + Mathf.Abs(tile.y - vanTile.y) < minDistanceFromVan) continue;
                // heading: a legal first step from this tile (lane direction or one-way street).
                Vector2Int heading = Vector2Int.zero;
                foreach (var step in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                    if (_network.CanDrive(tile, tile + step) && Clear(occupancy, tile + step, car) && Clear(occupancy, tile - step, car)) { heading = step; break; }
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
        /// Gives the car a random colour from PaintColours. Only the body paint changes (material slots whose material
        /// is called "Body_..."), not the glass, lights or wheels. A MaterialPropertyBlock sets the colour for this one
        /// car without making a new material per car.
        /// </summary>
        private void Paint(GameObject model)
        {
            if (PaintColours == null || PaintColours.Length == 0) return;
            var colour = PaintColours[_random.Next(PaintColours.Length)];
            var block = new MaterialPropertyBlock();
            foreach (var part in model.GetComponentsInChildren<Renderer>())
            {
                var slots = part.sharedMaterials;
                for (int slot = 0; slot < slots.Length; slot++)
                {
                    if (slots[slot] == null || !slots[slot].name.StartsWith("Body_")) continue;
                    part.GetPropertyBlock(block, slot);
                    block.SetColor("_BaseColor", colour);
                    part.SetPropertyBlock(block, slot);
                }
            }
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
