using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Delivery van (Docs\14). It starts and ends at the depot (warehouse 0), loads parcels from warehouse stock,
    /// delivers to stops, collects pickups and returns them to a warehouse. Its route is planned with capacitated ACO
    /// on legal road distances, then driven along the streets:
    ///   - the route is a lane-centre line through the tile centres, with rounded corners;
    ///   - steering is pure pursuit with a steering-angle limit (a bicycle model: wheelbase, max steer);
    ///   - speed is limited by acceleration, braking and corners;
    ///   - a hard lane clamp keeps the van inside its lane (LaneMargin from the centreline).
    /// Spot labels are CityLayout.Spots indices. Depot and warehouses are in Warehouses; the rest are stops.
    /// Distances in tiles (1 tile = TileMetres). The van is a stylised car, not a physics body yet.
    /// </summary>
    public class DeliveryAgent : MonoBehaviour
    {
        public RoadNetwork Network;

        [Header("Vehicle (tiles, tiles per second)")]
        [Tooltip("Speed limit in tiles per second. 1 tile = about 8 m, so 1.6 is about 46 km/h.")]
        public float SpeedLimit = 1.6f;
        [Tooltip("Acceleration in tiles per second squared.")]
        public float MaxAccel = 0.5f;
        [Tooltip("Braking in tiles per second squared.")]
        public float MaxBrake = 0.9f;
        [Tooltip("Fraction of the speed limit allowed through a 90 degree corner.")]
        public float CornerSpeedFactor = 0.45f;
        [Tooltip("Wheelbase in tiles (about 2.7 m).")]
        public float Wheelbase = 0.34f;
        [Tooltip("Maximum steering angle in degrees.")]
        public float MaxSteerDeg = 35f;
        [Tooltip("Distance from the lane centreline to the van centre (tiles). 0.5 is the tile edge; the van's half width is subtracted.")]
        public float LaneMargin = 0.38f;
        [Tooltip("Corner rounding radius in tiles.")]
        public float CornerRadius = 0.4f;
        [Tooltip("Height of the van above the road (world units).")]
        public float GroundY = 0.02f;
        [Tooltip("Metres per tile, used only for reports.")]
        public float TileMetres = 8f;

        [Header("Stops")]
        [Tooltip("How long the van waits at each delivery or pickup stop, in seconds. Set to 0 to disable.")]
        public float DeliveryDwellSeconds = 2.0f;

        [Header("Storage (Docs\\14)")]
        [Tooltip("Parcels the van can carry, deliveries and returns together.")]
        public int Capacity = 10;
        [Tooltip("Parcels collected at each pickup stop.")]
        public int PickupParcels = 2;
        [Tooltip("Chance that a stop is a pickup stop rather than a delivery stop.")]
        [Range(0f, 1f)] public float PickupChance = 0.3f;
        [Tooltip("Parcels in each warehouse when a run starts.")]
        public int WarehouseStartStock = 20;
        [Tooltip("Most parcels a warehouse can hold when it is restocked.")]
        public int WarehouseMaxStock = 20;
        [Tooltip("Seconds between restocks. Each warehouse gains one parcel per restock, up to the maximum. 0 turns restocking off.")]
        public float RestockEverySeconds = 15f;
        [Tooltip("Seconds the van waits at a warehouse to load or unload.")]
        public float WarehouseDwellSeconds = 3f;

        [Header("Planning")]
        public int RoutesPerRound = 25;
        public int Rounds = 120;
        public int RandomSeed = 42;
        [Tooltip("Share of ant moves chosen at random (an extension to the workshop ACO). See CapacitatedAco.")]
        [Range(0f, 1f)] public double ExploreChance = 0.1;

        /// <summary>Spot indices of the delivery and pickup stops. The depot and warehouses are not stops.</summary>
        public List<int> Stops = new List<int>();

        /// <summary>Spot indices of the warehouses. Index 0 is the depot. Set by the demo controller (Docs\14).</summary>
        public List<int> Warehouses = new List<int>();

        public enum State { Idle, Moving, Finished }
        public State CurrentState { get; private set; } = State.Idle;

        /// <summary>What the van is doing right now, for the panel.</summary>
        public enum Phase { Idle, Driving, Loading, Delivering, Picking, Finished }
        public Phase CurrentPhase { get; private set; } = Phase.Idle;

        public float TotalDistance => (float)(_totalTiles * TileMetres);
        public float TotalTime { get; private set; }
        public int Replans { get; private set; }
        public long LastPlanMs { get; private set; }
        public double LastPlanLength { get; private set; }   // metres
        public int DeliveriesCompleted { get; private set; }
        public int ParcelsCollected { get; private set; }
        public int StopsRemaining => _order.Count;
        public float SpeedKmh => (float)(_speed * TileMetres * 3.6);

        /// <summary>Parcels on board for delivery, and parcels collected that go back to a warehouse.</summary>
        public int OnBoardDeliveries { get; private set; }
        public int OnBoardReturns { get; private set; }
        public int Load => OnBoardDeliveries + OnBoardReturns;

        /// <summary>Parcels in a warehouse right now (0 if the spot is not a warehouse).</summary>
        public int StockOf(int warehouse) => _stock.TryGetValue(warehouse, out int s) ? s : 0;
        public bool IsWarehouse(int spot) => Warehouses.Contains(spot);

        /// <summary>Spot indices the van still has to visit, in order. The depot is last while the run has to return.</summary>
        public IReadOnlyList<int> PendingSpots => _order;

        /// <summary>Stops the van could not reach, so it will not deliver them. Shown on the van panel.</summary>
        public IReadOnlyList<int> UnreachableStops => _unreachable;

        /// <summary>Raised with the spot index each time a stop is served (delivery or pickup). Not raised for warehouses.</summary>
        public event Action<int> OnStopReached;

        public IReadOnlyList<string> LogLines => _log;

        private readonly List<int> _order = new List<int>();                // spot indices still to visit
        private readonly List<int> _unreachable = new List<int>();          // spots set aside, not delivered
        private readonly List<Vector2Int> _planned = new List<Vector2Int>(); // full planned route, tile by tile
        private readonly Dictionary<int, int> _stock = new Dictionary<int, int>();        // warehouse spot -> parcels
        private readonly Dictionary<int, PlanKind> _kind = new Dictionary<int, PlanKind>(); // spot -> what it is for
        private float _restockTimer;
        public int StartSpot { get; private set; }                          // spot the van starts and returns to

        /// <summary>The planned route, tile by tile, for drawing it on the ground.</summary>
        public IReadOnlyList<Vector2Int> PlannedRoute => _planned;

        /// <summary>Raised when a new route has been planned (start of a run, or a replan).</summary>
        public event Action OnPlanned;
        private readonly List<Vector2Int> _path = new List<Vector2Int>();   // tiles still to drive; [0] is the next tile
        private readonly List<string> _log = new List<string>();
        private readonly List<Vector3> _poly = new List<Vector3>();         // lane-centre line, rounded corners
        private Vector2Int _tile;                                           // last tile reached
        private bool _replanPending;
        private float _startTime;
        private float _legStartTime;
        private double _legTiles;
        private double _totalTiles;
        private double _speed;                                              // tiles per second
        private int _polyIdx;
        private float _lastProgressTime;   // game time of the last tile reached (used by the stall check)
        private bool _dwelling;            // true while the van waits at a stop or warehouse
        private float _dwellLeft;          // seconds of waiting still to do

        /// <summary>How many tiles are left on the current route.</summary>
        public int PathTilesLeft => _path.Count;

        private void Start()
        {
            if (Network == null) Network = FindObjectOfType<RoadNetwork>();
            if (Network != null) Network.OnNetworkChanged += HandleNetworkChanged;
        }

        private void OnDestroy()
        {
            if (Network != null) Network.OnNetworkChanged -= HandleNetworkChanged;
        }

        /// <summary>The next two tiles on the van's route, for closing the road ahead in the demo.</summary>
        public bool UpcomingEdge(out Vector2Int from, out Vector2Int to)
        {
            if (_path.Count >= 2)
            {
                from = _path[0];
                to = _path[1];
                return true;
            }
            from = to = default;
            return false;
        }

        public void BeginDeliveries()
        {
            if (Network == null || Stops.Count == 0 || Warehouses.Count == 0)
            {
                Log("Network, stops or warehouses missing.");
                return;
            }

            // The run starts and ends at the depot, which is warehouse 0 (Docs\14).
            int start = Warehouses[0];
            StartSpot = start;
            if (!Network.TryEntryTile(start, out var depot))
            {
                Log($"Depot {LabelOf(start)} touches no road.");
                return;
            }

            TotalTime = 0;
            Replans = 0;
            DeliveriesCompleted = 0;
            ParcelsCollected = 0;
            _totalTiles = 0;
            _speed = 0;
            _dwelling = false;
            _replanPending = false;
            _log.Clear();
            _order.Clear();
            _unreachable.Clear();
            _path.Clear();
            _poly.Clear();
            _startTime = Time.time;
            _lastProgressTime = Time.time;
            _legStartTime = Time.time;
            _legTiles = 0;
            _restockTimer = 0;
            OnBoardDeliveries = 0;
            OnBoardReturns = 0;

            // Stock and stop kinds for this run. Seeded, so the same seed gives the same run.
            _stock.Clear();
            _kind.Clear();
            foreach (int w in Warehouses)
            {
                _stock[w] = WarehouseStartStock;
                _kind[w] = PlanKind.Warehouse;
            }
            var kindRng = new System.Random(RandomSeed);
            foreach (int s in Stops)
                _kind[s] = kindRng.NextDouble() < PickupChance ? PlanKind.Pickup : PlanKind.Delivery;

            _tile = depot;
            transform.position = Center(depot);

            // Loading at the depot happens before the first leg. The plan starts from the loaded van.
            LoadFromStock(start, CountDeliveries(Stops));

            var nodes = new List<(int label, Vector2Int tile, PlanKind kind)> { (start, depot, PlanKind.Warehouse) };
            var fromDepot = Network.Search(depot);
            foreach (int s in Stops)
            {
                if (!Network.TryEntryTile(s, out var t))
                {
                    SetAside(s, "it touches no road");
                }
                else if (!fromDepot.ContainsKey(t))
                {
                    SetAside(s, "no legal route from the depot");
                }
                else
                {
                    nodes.Add((s, t, _kind[s]));
                }
            }
            foreach (int w in Warehouses)
            {
                if (w == start) continue;
                if (Network.TryEntryTile(w, out var t) && fromDepot.ContainsKey(t)) nodes.Add((w, t, PlanKind.Warehouse));
            }
            if (nodes.Count < 2)
            {
                Log("No reachable stops.");
                return;
            }

            // Start and end are both node 0 (the depot).
            var tour = Solve(nodes, 0, 0, OnBoardDeliveries, OnBoardReturns, out long ms, out double len);
            if (tour == null)
            {
                Log("Capacitated ACO found no feasible route.");
                return;
            }
            LastPlanMs = ms;
            LastPlanLength = len;
            _order.AddRange(tour.Skip(1)); // the last label is the depot again
            BuildPlannedRoute(nodes, tour);
            Log($"ACO route planned in {ms} ms, road distance {len:F1} m: {FormatRoute(tour)}");
            OnPlanned?.Invoke();

            CurrentState = State.Moving;
            CurrentPhase = Phase.Driving;
            Continue();
            if (_poly.Count >= 2)
            {
                var f = _poly[1] - _poly[0];
                f.y = 0;
                if (f.sqrMagnitude > 0.0001f) transform.rotation = Quaternion.LookRotation(f.normalized, Vector3.up);
            }
        }

        private void Update()
        {
            if (CurrentState == State.Moving) RestockTick();
            if (CurrentState == State.Moving && _dwelling)
            {
                UpdateDwell();
                return;
            }
            if (CurrentState == State.Moving) CheckForStall();
            // Safety: a moving van with no route left must ask for its next route, or it would sit still forever.
            if (CurrentState == State.Moving && _path.Count == 0)
            {
                Continue();
                return;
            }
            if (CurrentState != State.Moving || _path.Count == 0 || _poly.Count < 2) return;
            float dt = Time.deltaTime;
            float tile = Network.Layout.Tile;

            // Where the van is on the lane line, and the point it steers toward.
            var nearest = NearestOnLine(transform.position);
            _polyIdx = nearest.index;
            float lookahead = 0.3f + 0.35f * (float)_speed;
            Vector3 target = PointAhead(nearest.point, _polyIdx, lookahead);

            // Pure pursuit steering with a limited steering angle (bicycle model).
            Vector3 local = transform.InverseTransformPoint(target);
            float maxSteer = MaxSteerDeg * Mathf.Deg2Rad;
            bool targetBehind = local.z < 0f;
            float steer;
            if (targetBehind)
            {
                // The steering formula gives zero when the target is exactly behind, so the van would drive
                // straight on (for example into a dead end). Turn as hard as possible toward the side it is on.
                steer = (local.x < 0f ? -1f : 1f) * maxSteer;
            }
            else
            {
                float alpha = Mathf.Atan2(local.x, local.z);
                steer = Mathf.Clamp(Mathf.Atan(2f * Wheelbase * Mathf.Sin(alpha) / lookahead), -maxSteer, maxSteer);
            }
            float yawRate = (float)(_speed * Mathf.Tan(steer) / Wheelbase);     // radians per second
            transform.Rotate(0f, yawRate * Mathf.Rad2Deg * dt, 0f);

            // Speed: accelerate up to the target, brake down to it.
            // While turning round, creep: a three-point turn needs a small speed.
            double vTarget = targetBehind ? 0.3 : TargetSpeed(_polyIdx, transform.position);
            vTarget = Math.Min(vTarget, SignalSpeedCap());
            if (_speed < vTarget) _speed = Math.Min(vTarget, _speed + MaxAccel * dt);
            else _speed = Math.Max(vTarget, _speed - MaxBrake * dt);

            // Move forward, then hold the van inside its lane.
            Vector3 before = transform.position;
            Vector3 pos = before + transform.forward * (float)(_speed * tile * dt);
            pos.y = GroundY;
            transform.position = pos;
            ClampToLane();

            double moved = PlanarDistance(before, transform.position) / tile;
            _legTiles += moved;
            _totalTiles += moved;

            // Tiles passed on the route.
            while (CurrentState == State.Moving && !_dwelling && _path.Count > 0 && PassedTile(_path[0]))
            {
                _tile = _path[0];
                _path.RemoveAt(0);
                _lastProgressTime = Time.time;
                Continue();
            }
        }

        /// <summary>
        /// Safety check for bugs, not normal driving. If the van has not reached a tile for a while, it logs what
        /// it knows and rebuilds its lane line, so the log shows the state when it stopped.
        /// </summary>
        private void CheckForStall()
        {
            const float limit = 8f;   // seconds of game time without reaching a tile
            if (Time.time - _lastProgressTime < limit) return;

            // Short lines: the console cuts long lines.
            Log($"STALL {limit:F0}s: tile {_tile}, path left {_path.Count}");
            Log($"STALL speed {_speed:F2} tiles/s, pos {transform.position.x:F1},{transform.position.z:F1}");
            Log($"STALL line points {_poly.Count}, index {_polyIdx}, heading {transform.eulerAngles.y:F0}");
            _lastProgressTime = Time.time;
            if (_path.Count > 0)
            {
                // Recovery: move the van onto the next route tile so it can carry on. Only after a real stall.
                var next = _path[0];
                _tile = next;
                _path.RemoveAt(0);
                transform.position = Center(next);
                _lastProgressTime = Time.time;
                Log($"STALL recovery: moved onto tile {next}");
                Continue();
            }
        }

        /// <summary>
        /// Runs at every tile the van reaches (and once at the start). Serves the stops here, replans if a road
        /// closed, and builds the route to the next stop when the current one is done.
        /// </summary>
        private void Continue()
        {
            while (_order.Count > 0 && EntryOf(_order[0]) == _tile) Arrive();
            if (_order.Count == 0)
            {
                Finish();
                return;
            }

            if (_replanPending) Replan();
            else if (_path.Count == 0) BuildPath();

            if (_order.Count == 0 || _path.Count == 0)
            {
                Finish();
                return;
            }
            RebuildLine();
        }

        /// <summary>
        /// The van is at the next node of its order. A warehouse loads or unloads parcels. A pickup stop adds
        /// parcels to the van. A delivery stop takes one parcel off it.
        /// </summary>
        private void Arrive()
        {
            int s = _order[0];
            _order.RemoveAt(0);
            float legTime = Time.time - _legStartTime;
            TotalTime = Time.time - _startTime;
            bool last = _order.Count == 0;

            if (IsWarehouse(s))
            {
                VisitWarehouse(s, last);
            }
            else if (_kind.TryGetValue(s, out var kind) && kind == PlanKind.Pickup)
            {
                OnBoardReturns += PickupParcels;
                ParcelsCollected += PickupParcels;
                Log($"Picked up {PickupParcels} at {LabelOf(s)} | on board {Load}/{Capacity} | total {TotalTime:F2} s, {TotalDistance:F1} m");
                OnStopReached?.Invoke(s);
                StartDwell(DeliveryDwellSeconds, Phase.Picking, LabelOf(s));
            }
            else
            {
                if (OnBoardDeliveries <= 0)
                {
                    Log($"ERROR: no parcel on board for {LabelOf(s)} (the plan should prevent this)");
                }
                else
                {
                    OnBoardDeliveries--;
                    DeliveriesCompleted++;
                }
                Log($"Delivered at {LabelOf(s)} | on board {Load}/{Capacity} | leg {legTime:F2} s, {_legTiles * TileMetres:F1} m | total {TotalTime:F2} s, {TotalDistance:F1} m");
                OnStopReached?.Invoke(s);
                StartDwell(DeliveryDwellSeconds, Phase.Delivering, LabelOf(s));
            }
            _legStartTime = Time.time;
            _legTiles = 0;
        }

        /// <summary>
        /// Unloads returns into the warehouse, then loads deliveries from its stock up to Capacity. On the last
        /// visit (the depot at the end of the run) nothing is loaded; leftover parcels go back to stock.
        /// This must match CapacitatedAco.Apply.
        /// </summary>
        private void VisitWarehouse(int w, bool last)
        {
            int unloaded = OnBoardReturns;
            _stock[w] += OnBoardReturns;
            OnBoardReturns = 0;

            int taken = 0, leftover = 0;
            if (last)
            {
                leftover = OnBoardDeliveries;
                _stock[w] += leftover;
                OnBoardDeliveries = 0;
            }
            else
            {
                taken = LoadAmount(_stock[w], CountDeliveries(_order));
                OnBoardDeliveries += taken;
                _stock[w] -= taken;
            }
            Log($"Warehouse {LabelOf(w)}: unloaded {unloaded}, loaded {taken}, returned {leftover}, stock {_stock[w]}, on board {Load}/{Capacity}");
            if (!last && (unloaded > 0 || taken > 0))
                StartDwell(WarehouseDwellSeconds, Phase.Loading, LabelOf(w));
        }

        /// <summary>Loads the van at the depot before a run. Used at the start only.</summary>
        private void LoadFromStock(int w, int pendingDeliveries)
        {
            int taken = LoadAmount(_stock[w], pendingDeliveries);
            OnBoardDeliveries += taken;
            _stock[w] -= taken;
            Log($"Loaded {taken} at {LabelOf(w)}: on board {Load}/{Capacity}, stock {_stock[w]}");
        }

        /// <summary>
        /// Deliveries taken at a warehouse: up to capacity, up to the stock, and no more than the remaining delivery
        /// stops need (CapacitatedAco.LoadAmount does the same in the plan).
        /// </summary>
        private int LoadAmount(int stock, int pendingDeliveries)
        {
            int take = Math.Min(Capacity - OnBoardDeliveries, Math.Min(stock, pendingDeliveries - OnBoardDeliveries));
            return Math.Max(0, take);
        }

        /// <summary>Number of delivery stops among these labels (pickups and warehouses do not count).</summary>
        private int CountDeliveries(IEnumerable<int> labels)
        {
            int n = 0;
            foreach (int x in labels)
                if (!IsWarehouse(x) && _kind.TryGetValue(x, out var k) && k == PlanKind.Delivery) n++;
            return n;
        }

        /// <summary>Each warehouse gains one parcel per RestockEverySeconds, up to WarehouseMaxStock.</summary>
        private void RestockTick()
        {
            if (RestockEverySeconds <= 0f) return;
            _restockTimer += Time.deltaTime;
            if (_restockTimer < RestockEverySeconds) return;
            _restockTimer -= RestockEverySeconds;
            foreach (int w in Warehouses)
                if (_stock.ContainsKey(w) && _stock[w] < WarehouseMaxStock) _stock[w]++;
        }

        /// <summary>
        /// Stops the van for a while (a stop or a warehouse). Only one wait per arrival: if the van is already
        /// waiting (two stops on one tile), the second stop is served without a second wait.
        /// </summary>
        private void StartDwell(float seconds, Phase phase, string who)
        {
            if (seconds <= 0f || _dwelling) return;
            _dwelling = true;
            _dwellLeft = seconds;
            _speed = 0;
            CurrentPhase = phase;
            _lastProgressTime = Time.time;   // a normal wait must not trigger the stall check
            Log($"{phase} at {who} for {seconds:F1} s");
        }

        /// <summary>Keeps the van still while it waits. When the time is up, the route carries on as before.</summary>
        private void UpdateDwell()
        {
            _speed = 0;
            _lastProgressTime = Time.time;
            _dwellLeft -= Time.deltaTime;
            if (_dwellLeft > 0f) return;
            _dwelling = false;
            CurrentPhase = Phase.Driving;
        }

        private void Finish()
        {
            if (CurrentState == State.Finished) return;
            CurrentState = State.Finished;
            CurrentPhase = Phase.Finished;
            _path.Clear();
            _poly.Clear();
            _speed = 0;
            _dwelling = false;
            TotalTime = Time.time - _startTime;
            ReportMetrics();
        }

        /// <summary>Called when a road closes. The replan happens at the next tile the van reaches.</summary>
        private void HandleNetworkChanged()
        {
            if (CurrentState != State.Moving) return;
            _replanPending = true;
            Log($"Road change detected at tile {_tile} (closed roads {Network.BlockedRoads.Count}). Replanning at the next tile.");
        }

        private void Replan()
        {
            _replanPending = false;

            // The van's current tile is the start node (label -1). It keeps its load. The pending stops and every
            // reachable warehouse are nodes; the depot is the end.
            var nodes = new List<(int label, Vector2Int tile, PlanKind kind)> { (-1, _tile, PlanKind.Here) };
            var reach = Network.Search(_tile);
            foreach (int s in _order.Where(x => !IsWarehouse(x)).Distinct().ToList())
            {
                if (!Network.TryEntryTile(s, out var t))
                {
                    SetAside(s, "it touches no road");
                }
                else if (!reach.ContainsKey(t))
                {
                    SetAside(s, $"no legal route from tile {_tile}");
                }
                else
                {
                    nodes.Add((s, t, _kind[s]));
                }
            }
            foreach (int w in Warehouses)
            {
                if (Network.TryEntryTile(w, out var t) && reach.ContainsKey(t)) nodes.Add((w, t, PlanKind.Warehouse));
            }
            int endIdx = nodes.FindIndex(n => n.label == StartSpot);
            if (endIdx < 0 || nodes.Count < 3)
            {
                Log("Replan: no route back to the depot from here. Keeping the current order.");
                BuildPath();
                return;
            }

            var tour = Solve(nodes, 0, endIdx, OnBoardDeliveries, OnBoardReturns, out long ms, out double len);
            if (tour == null)
            {
                Log("Replan failed: no feasible route. Keeping the current order.");
                BuildPath();
                return;
            }

            // tour = [-1, ..., depot]; keep everything after the start.
            _order.Clear();
            _order.AddRange(tour.Skip(1));
            BuildPlannedRoute(nodes, tour);
            OnPlanned?.Invoke();
            Replans++;
            LastPlanMs = ms;
            LastPlanLength = len;
            Log($"Replan #{Replans} in {ms} ms. New order: {FormatRoute(_order)}");
            BuildPath();
        }

        /// <summary>
        /// Route tiles to the next node. A node with no legal route is set aside and logged, never dropped silently.
        /// A node on the van's own tile is served at once.
        /// </summary>
        private void BuildPath()
        {
            _path.Clear();
            while (_order.Count > 0)
            {
                int s = _order[0];
                if (EntryOf(s) == _tile)
                {
                    Arrive();
                    continue;
                }
                var p = Network.Path(_tile, EntryOf(s));
                if (p.Count >= 2)
                {
                    _path.AddRange(p.Skip(1));
                    return;
                }
                int reach = Network.Search(_tile).Count;
                SetAside(s, $"no legal route from tile {_tile} (reach {reach})");
            }
        }

        /// <summary>
        /// Takes a stop off the run because the van cannot reach it. It is logged and kept in UnreachableStops,
        /// so the van panel can show it.
        /// </summary>
        private void SetAside(int s, string reason)
        {
            _order.RemoveAll(x => x == s);
            if (!_unreachable.Contains(s)) _unreachable.Add(s);
            Log($"NOT delivered: {LabelOf(s)}, {reason}.");
        }

        /// <summary>Adds a message to the van panel and the console. Used by the demo controller (closure refused).</summary>
        public void Report(string message) => Log(message);

        /// <summary>Turns the chosen order into a tile-by-tile route, for drawing it on the ground.</summary>
        private void BuildPlannedRoute(List<(int label, Vector2Int tile, PlanKind kind)> nodes, List<int> tour)
        {
            _planned.Clear();
            var tiles = tour.Select(label => nodes.First(n => n.label == label).tile).ToList();
            if (tiles.Count == 0) return;
            _planned.Add(tiles[0]);
            for (int i = 0; i + 1 < tiles.Count; i++)
            {
                foreach (var t in Network.Path(tiles[i], tiles[i + 1]).Skip(1)) _planned.Add(t);
            }
        }

        // ----- lane line -----

        /// <summary>Builds the lane-centre line from the current tile through the route, rounding the corners.</summary>
        private void RebuildLine()
        {
            _poly.Clear();
            _polyIdx = 0;
            // Start the line where the van is now, not at the centre of the last tile it passed.
            // Starting at the old tile centre made the lane clamp pull the van back to that point.
            var c = new List<Vector3> { transform.position };
            foreach (var t in _path) c.Add(Center(t));
            if (c.Count < 2) return;

            _poly.Add(c[0]);
            for (int i = 1; i < c.Count - 1; i++)
            {
                Vector3 inDir = Flat(c[i] - c[i - 1]);
                Vector3 outDir = Flat(c[i + 1] - c[i]);
                if (Vector3.Dot(inDir, outDir) > 0.999f)
                {
                    _poly.Add(c[i]);
                    continue;
                }
                float lenIn = (c[i] - c[i - 1]).magnitude;
                float lenOut = (c[i + 1] - c[i]).magnitude;
                float r = Mathf.Min(CornerRadius * Network.Layout.Tile, 0.5f * lenIn, 0.5f * lenOut);
                Vector3 s = c[i] - inDir * r;
                Vector3 e = c[i] + outDir * r;
                _poly.Add(s);
                _poly.Add(0.25f * s + 0.5f * c[i] + 0.25f * e);   // quadratic curve through the corner
                _poly.Add(e);
            }
            _poly.Add(c[c.Count - 1]);
        }

        /// <summary>Closest point on the lane line, searching forward from the last known segment.</summary>
        private (int index, Vector3 point) NearestOnLine(Vector3 p)
        {
            int best = _polyIdx;
            float bestD = float.MaxValue;
            Vector3 bestP = _poly[_polyIdx];
            int end = Math.Min(_poly.Count - 1, _polyIdx + 12);
            for (int i = _polyIdx; i < end; i++)
            {
                Vector3 q = ProjectOnSegment(p, _poly[i], _poly[i + 1]);
                float d = PlanarDistance(p, q);
                if (d < bestD) { bestD = d; best = i; bestP = q; }
            }
            return (best, bestP);
        }

        /// <summary>Point on the line 'distance' tiles ahead of 'from' (segment index 'index').</summary>
        private Vector3 PointAhead(Vector3 from, int index, float distance)
        {
            float tile = Network.Layout.Tile;
            float remaining = distance * tile;
            Vector3 cur = from;
            for (int i = index; i < _poly.Count - 1; i++)
            {
                float seg = PlanarDistance(cur, _poly[i + 1]);
                if (remaining <= seg) return cur + Flat(_poly[i + 1] - cur) * remaining;
                remaining -= seg;
                cur = _poly[i + 1];
            }
            return _poly[_poly.Count - 1];
        }

        /// <summary>Speed the van may carry now: the limit, reduced by the total turning in the next 1.2 tiles.</summary>
        private double TargetSpeed(int index, Vector3 pos)
        {
            float tile = Network.Layout.Tile;
            float window = 1.2f * tile;
            float travelled = 0f;
            float turnDeg = 0f;
            Vector3 prevDir = Vector3.zero;
            for (int i = index; i < _poly.Count - 1 && travelled < window; i++)
            {
                Vector3 dir = Flat(_poly[i + 1] - _poly[i]);
                if (prevDir != Vector3.zero && dir != Vector3.zero)
                    turnDeg += Vector3.Angle(prevDir, dir);
                prevDir = dir;
                travelled += PlanarDistance(_poly[i], _poly[i + 1]);
            }
            float ratio = Mathf.Clamp01(turnDeg / 90f);
            return SpeedLimit * (1d - (1d - CornerSpeedFactor) * ratio);
        }

        /// <summary>True on a tile of a real junction (three or more arms) that has signal heads.</summary>
        private bool IsSignalJunction(Vector2Int t)
        {
            return TrafficSignals.IsSignalTile(t) && Network.IsJunctionTile(t);
        }

        private double SignalSpeedCap()
        {
            if (_path.Count == 0) return double.MaxValue;
            if (!IsSignalJunction(_path[0]) || IsSignalJunction(_tile)) return double.MaxValue;

            bool eastWest = _path[0].y == _tile.y;
            if (TrafficSignals.StateFor(eastWest) != LightState.Red) return double.MaxValue;

            float tile = Network.Layout.Tile;
            float stopLine = 0.5f * tile;
            float remaining = PlanarDistance(transform.position, Center(_path[0])) - stopLine;
            if (remaining <= 0.05f * tile)
            {
                _lastProgressTime = Time.time;
                return 0d;
            }
            return Math.Sqrt(2d * MaxBrake * (remaining / tile));
        }

        /// <summary>Hard lane clamp: the van cannot drift further than LaneMargin from the lane centreline.</summary>
        private void ClampToLane()
        {
            var nearest = NearestOnLine(transform.position);
            float tile = Network.Layout.Tile;
            float maxOff = LaneMargin * tile;
            Vector3 p = transform.position;
            float d = PlanarDistance(p, nearest.point);
            if (d <= maxOff) return;
            Vector3 dir = Flat(p - nearest.point);
            Vector3 fixedPos = nearest.point + dir * maxOff;
            fixedPos.y = GroundY;
            transform.position = fixedPos;
        }

        /// <summary>True once the van has passed the centre of 'tile' (in the direction of travel).</summary>
        private bool PassedTile(Vector2Int tile)
        {
            Vector3 c = Center(tile);
            // Close enough to the tile centre counts as reached. This stops the van circling a corner or a
            // dead-end turn when it never crosses the exact line through the centre.
            if (PlanarDistance(transform.position, c) < 0.4f * Network.Layout.Tile) return true;
            Vector3 inDir = Flat(c - Center(_tile));
            if (inDir == Vector3.zero) return true;
            return Vector3.Dot(transform.position - c, inDir) >= 0f;
        }

        // ----- planning -----

        /// <summary>
        /// Runs capacitated ACO over the nodes. Returns the labels of the best route, starting at node 'startIdx'
        /// and finishing at node 'endIdx'. Null if no feasible route is found.
        /// </summary>
        private List<int> Solve(List<(int label, Vector2Int tile, PlanKind kind)> nodes, int startIdx, int endIdx,
                                int onBoardDeliveries, int onBoardReturns, out long ms, out double len)
        {
            ms = 0;
            len = 0;
            var distance = Network.DistanceMatrix(nodes.Select(n => n.tile).ToList());
            var kinds = nodes.Select(n => n.kind).ToArray();
            var stock = nodes.Select(n => n.kind == PlanKind.Warehouse ? StockOf(n.label) : 0).ToArray();
            var opt = new CapacitatedAco(RandomSeed)
            {
                RoutesPerRound = RoutesPerRound,
                Rounds = Rounds,
                TrailWeight = 1.0,
                DistanceWeight = 1.0,
                TrailDecayRate = 0.5,
                TrailDepositAmount = 100.0,
                ExploreChance = ExploreChance,
                Capacity = Capacity,
                PickupParcels = PickupParcels
            };
            var tour = opt.Solve(distance, kinds, startIdx, endIdx, onBoardDeliveries, onBoardReturns, stock);
            ms = opt.ElapsedMilliseconds;
            len = opt.BestLength * TileMetres;
            if (tour == null || tour.Count == 0) return null;
            return tour.Select(k => nodes[k].label).ToList();
        }

        private Vector2Int EntryOf(int spot)
        {
            Network.TryEntryTile(spot, out var t);
            return t;
        }

        private Vector3 Center(Vector2Int tile)
        {
            return Network.WorldOf(tile) + Vector3.up * GroundY;
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0;
            return v.sqrMagnitude > 0f ? v.normalized : Vector3.zero;
        }

        private Vector3 ProjectOnSegment(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            ab.y = 0;
            float len2 = ab.sqrMagnitude;
            if (len2 < 1e-6f) return a;
            Vector3 ap = p - a;
            ap.y = 0;
            float t = Mathf.Clamp01(Vector3.Dot(ap, ab) / len2);
            Vector3 q = a + ab * t;
            q.y = GroundY;
            return q;
        }

        private static float PlanarDistance(Vector3 a, Vector3 b)
        {
            a.y = 0;
            b.y = 0;
            return Vector3.Distance(a, b);
        }

        private string LabelOf(int spot)
        {
            if (spot < 0) return "current tile";
            if (spot == StartSpot) return "depot";
            if (IsWarehouse(spot)) return $"warehouse {Warehouses.IndexOf(spot)}";
            return $"stop {spot:00}";
        }

        private void ReportMetrics()
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== DELIVERY RUN COMPLETE ===");
            sb.AppendLine($"Deliveries completed : {DeliveriesCompleted}");
            sb.AppendLine($"Parcels collected    : {ParcelsCollected}");
            sb.AppendLine($"Total time           : {TotalTime:F2} s");
            sb.AppendLine($"Total distance       : {TotalDistance:F1} m");
            sb.AppendLine($"Average speed        : {(TotalTime > 0 ? TotalDistance / TotalTime : 0):F2} m/s");
            sb.AppendLine($"Route replans        : {Replans}");
            sb.AppendLine($"Last ACO planning    : {LastPlanMs} ms, road length {LastPlanLength:F1} m");
            sb.AppendLine($"Parcels on board     : {Load} (at end)");
            Debug.Log(sb.ToString());
            _log.Add(sb.ToString());
        }

        private string FormatRoute(IEnumerable<int> route)
        {
            return string.Join(" -> ", route.Select(LabelOf));
        }

        private void Log(string message)
        {
            Debug.Log($"[Van] {message}");
            _log.Add(message);
            if (_log.Count > 200) _log.RemoveAt(0);
        }
    }
}
