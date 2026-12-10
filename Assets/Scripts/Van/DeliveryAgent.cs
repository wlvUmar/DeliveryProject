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
    public class DeliveryAgent : MonoBehaviour, IRoadUser
    {
        public RoadNetwork Network;   // the road graph: tiles, legal moves, closures and route searches

        [Header("Vehicle (tiles, tiles per second)")]
        [Tooltip("Speed limit in tiles per second. 1 tile = about 8 m, so 1.6 is about 46 km/h.")]
        public float SpeedLimit = 1.6f;
        [Tooltip("Acceleration in tiles per second squared.")]
        public float MaxAccel = 0.5f;
        [Tooltip("Braking in tiles per second squared.")]
        public float MaxBrake = 0.9f;
        [Tooltip("How many route tiles ahead the van looks for a traffic light. From full speed it needs about 1.4 tiles to stop, and the stop line is 1.5 tiles before the junction centre.")]
        public int SignalLookAheadTiles = 6;
        [Tooltip("Where the van's centre stops before a red light, in tiles from the centre of the first junction tile. " +
                 "The junction edge is 0.5 and the pole stands at it; the van is 0.68 tiles long (front 0.34 ahead of its centre). " +
                 "1.5 leaves about 0.65 tiles between the front of the van and the junction edge, well behind the pole.")]
        public float StopLineTiles = 1.7f;

        [Header("Dashcam (camera first, signal system as backup; Docs\\03)")]
        [Tooltip("Gentle braking used when the dashcam has seen a red or amber light, in tiles per second squared. " +
                 "From the speed limit (1.6) the van needs 1.6 x 1.6 / (2 x 0.5) = 2.6 tiles (about 20 m) to stop, " +
                 "so it keeps its speed until then, like a driver, and speeds up again if the light turns green.")]
        public float ComfortBrake = 0.5f;
        [Tooltip("A dashcam sighting counts for this many seconds.")]
        public float CameraMemorySeconds = 0.6f;
        [Tooltip("While waiting, if the light is green this long and the dashcam has not seen it, the backup lets the van go.")]
        public float BackupGreenDelay = 0.8f;

        [Header("Traffic cars (Docs\\15)")]
        [Tooltip("A dashcam sighting of a car counts for this many seconds.")]
        public float CameraCarMemorySeconds = 0.8f;
        [Tooltip("Half the van's length, in tiles.")]
        public float VanHalfLength = 0.34f;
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
        public int RoutesPerRound = 25;   // ACO: routes (ants) built in each round
        public int Rounds = 120;          // ACO: number of rounds before the best route is kept
        public int RandomSeed = 42;       // same seed gives the same stop kinds and the same ACO result

        /// <summary>Spot indices of the delivery and pickup stops. The depot and warehouses are not stops.</summary>
        public List<int> Stops = new List<int>();

        /// <summary>Spot indices of the warehouses. Index 0 is the depot. Set by the demo controller (Docs\14).</summary>
        public List<int> Warehouses = new List<int>();

        /// <summary>Overall state of a run: not started, driving the route, or done.</summary>
        public enum State { Idle, Moving, Finished }
        public State CurrentState { get; private set; } = State.Idle;

        /// <summary>What the van is doing right now, for the panel.</summary>
        public enum Phase { Idle, Driving, Loading, Delivering, Picking, Finished }
        public Phase CurrentPhase { get; private set; } = Phase.Idle;

        public float TotalDistance => (float)(_totalTiles * TileMetres);   // metres driven this run
        public float TotalTime { get; private set; }                        // seconds since the run began
        public int Replans { get; private set; }                            // times the route was replanned after a road closed
        public int SignalStops { get; private set; }            // times the van stopped at a light this run
        public float SignalWaitSeconds { get; private set; }    // total time waiting at lights this run
        public int CameraStops { get; private set; }            // red/amber stops the dashcam saw first
        public int BackupStops { get; private set; }            // stops made by the backup (dashcam missed the light)
        public int CameraGreenStarts { get; private set; }      // departures on a green the dashcam saw
        public int BackupGreenStarts { get; private set; }      // departures the backup allowed (dashcam missed the green)
        public int CameraWrong { get; private set; }            // dashcam colour differed from the real light
        public int CarsAhead { get; private set; }              // times a traffic car was close ahead in the van's lane
        public int CarsSeenByCamera { get; private set; }       // of those, how many the dashcam saw (confirmed by the bookings)
        public int CameraCarFalseAlarms { get; private set; }   // dashcam said "car" but no vehicle was there
        public TrafficCar BlockingCar { get; private set; }     // the car the van is standing behind, if any
        public float CarBlockedSeconds { get; private set; }    // how long the van has stood behind that car

        // IRoadUser: what the shared traffic table needs to know about the van (Docs\15).
        public Vector3 Position => transform.position;
        public Vector3 Heading { get { var forward = transform.forward; forward.y = 0f; return forward.normalized; } }
        public Vector2Int Tile => _currentTile;
        public double Speed => _speed;
        public float HalfLength => VanHalfLength;
        public string Name => "the van";
        // QueueDepth: 0 at a red light or a stop, one more than the car in front when queued behind it, else -1.
        public int QueueDepth => _waitingAtSignal || _dwelling ? 0 : RoadOccupancy.DepthBehind(BlockingCar);
        public long LastPlanMs { get; private set; }            // how long the last ACO plan took, milliseconds
        public double LastPlanLength { get; private set; }   // metres
        public int DeliveriesCompleted { get; private set; }    // parcels handed over at delivery stops
        public int ParcelsCollected { get; private set; }       // parcels picked up at pickup stops
        public int StopsRemaining => _order.Count;              // spots still to visit, warehouses included
        public float SpeedKmh => (float)(_speed * TileMetres * 3.6);   // tiles/s to m/s (x TileMetres), then to km/h (x 3.6)

        /// <summary>Parcels on board for delivery, and parcels collected that go back to a warehouse.</summary>
        public int OnBoardDeliveries { get; private set; }
        public int OnBoardReturns { get; private set; }
        public int Load => OnBoardDeliveries + OnBoardReturns;   // all parcels on board; never more than Capacity

        /// <summary>Parcels in a warehouse right now (0 if the spot is not a warehouse).</summary>
        public int StockOf(int warehouse) => _stock.TryGetValue(warehouse, out int parcels) ? parcels : 0;
        /// <summary>True if this spot is a warehouse (the depot counts as one).</summary>
        public bool IsWarehouse(int spot) => Warehouses.Contains(spot);

        /// <summary>Spot indices the van still has to visit, in order. The depot is last while the run has to return.</summary>
        public IReadOnlyList<int> PendingSpots => _order;

        /// <summary>Stops the van could not reach, so it will not deliver them. Shown on the van panel.</summary>
        public IReadOnlyList<int> UnreachableStops => _unreachable;

        /// <summary>Raised with the spot index each time a stop is served (delivery or pickup). Not raised for warehouses.</summary>
        public event Action<int> OnStopReached;

        public IReadOnlyList<string> LogLines => _log;   // recent log messages, shown on the van panel

        private readonly List<int> _order = new List<int>();                // spot indices still to visit
        private readonly List<int> _unreachable = new List<int>();          // spots set aside, not delivered
        private readonly List<Vector2Int> _plannedTiles = new List<Vector2Int>(); // full planned route, tile by tile
        private readonly Dictionary<int, int> _stock = new Dictionary<int, int>();        // warehouse spot -> parcels
        private readonly Dictionary<int, PlanKind> _spotKind = new Dictionary<int, PlanKind>(); // spot -> what it is for
        private float _restockTimer;                                        // seconds since the last restock
        public int StartSpot { get; private set; }                          // spot the van starts and returns to

        /// <summary>The planned route, tile by tile, for drawing it on the ground.</summary>
        public IReadOnlyList<Vector2Int> PlannedRoute => _plannedTiles;

        /// <summary>What the workshop ACO did in the last plan, round by round. Drawn by AcoView (V key).</summary>
        public class AcoRecord
        {
            public List<Vector2Int> Tiles = new List<Vector2Int>();   // road tile of each ACO node; [0] is the start
            // Every stop the van plans this run (depot, warehouses, deliveries, pickups), for the ACO view's pillars.
            public List<(Vector2Int tile, PlanKind kind)> StopPoints = new List<(Vector2Int, PlanKind)>();
            public List<(double[,] trail, List<int> best)> Rounds = new List<(double[,], List<int>)>();
            // For each round, the tour of every ant that round (indices into Tiles). Used by the ant debug view.
            public List<List<List<int>>> AntTours = new List<List<List<int>>>();
            public double BestLength;   // cost of the best tour the ACO found
            // The planner's full route, tile by tile, in drive order: the same tiles the van follows.
            public List<Vector2Int> PlannedTiles = new List<Vector2Int>();
        }
        public AcoRecord LastAco { get; private set; }   // record of the last plan, or null before the first plan

        /// <summary>The tiles the van still has to drive, next tile first. Changes after every stop.</summary>
        public IReadOnlyList<Vector2Int> RemainingTiles => _path;

        /// <summary>What a spot is used for in this run: "delivery", "pickup", "warehouse", or "" if unknown.</summary>
        public string KindName(int spot) => _spotKind.TryGetValue(spot, out var kind) ? kind.ToString().ToLowerInvariant() : "";

        /// <summary>Raised when a new route has been planned (start of a run, or a replan).</summary>
        public event Action OnPlanned;
        private readonly List<Vector2Int> _path = new List<Vector2Int>();   // tiles still to drive; [0] is the next tile
        private readonly List<string> _log = new List<string>();            // messages for the panel, newest last
        // Lane line: the list of world points the van follows, from where it is now to the next stop.
        // It runs through the tile centres, with three extra points at each corner to round it.
        private readonly List<Vector3> _laneLine = new List<Vector3>();     // lane-centre line, rounded corners
        private Vector2Int _currentTile;                                    // last tile reached
        private bool _replanPending;                                        // a road changed; replan at the next tile
        private float _startTime;                                           // game time the run began
        private float _legStartTime;                                        // game time the current leg (stop to stop) began
        private double _legTiles;                                           // tiles driven on the current leg
        private double _totalTiles;                                         // tiles driven this run
        private double _speed;                                              // tiles per second
        private int _lineIndex;                                             // segment of _laneLine the van is on (from point _lineIndex to the next one)
        private float _lastProgressTime;   // game time of the last tile reached (used by the stall check)
        private bool _dwelling;            // true while the van waits at a stop or warehouse
        private float _dwellSecondsLeft;   // seconds of waiting still to do
        private bool _waitingAtSignal;     // true while the van is stopped at a red or amber light
        private float _signalWaitStart;    // game time the current wait at a light began
        private Vector2Int? _passOnAmber;  // junction the van decided to cross on amber
        private Vector2Int? _cameraStopAt;  // junction whose red/amber the dashcam saw (gentle braking)
        private Vector2Int? _cameraWrongAt; // junction where the dashcam's colour was wrong (logged once)
        private DashCam _dashcam;           // the van's camera that looks for traffic lights (found on first use)
        private RoadOccupancy _occupancy;   // the tile booking table shared with the traffic cars (Docs\15)
        private Vector2Int? _tileBehind;    // the tile the van just left, held until its rear is out of it
        private TrafficCar _carAhead;       // the car of the current "car ahead" event, so each one is counted once
        private bool _carAheadSeen;         // the dashcam saw the current car ahead
        private float _lastCameraCarTime = -100f;   // time of the last dashcam car sighting already judged
        private TrafficSpawner _spawner;    // the traffic cars (found on first use)

        /// <summary>How many tiles are left on the current route.</summary>
        public int PathTilesLeft => _path.Count;

        /// <summary>Finds the road network and listens for road changes (closures), so the van can replan.</summary>
        private void Start()
        {
            if (Network == null) Network = FindObjectOfType<RoadNetwork>();
            if (Network != null) Network.OnNetworkChanged += HandleNetworkChanged;
        }

        /// <summary>Stops listening for road changes when the van is removed.</summary>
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

        /// <summary>
        /// Starts a new run. Resets the counters, sets each stop to delivery or pickup, loads the van at the depot,
        /// plans the order with Solve and starts driving. Called by the demo controller.
        /// </summary>
        public void BeginDeliveries()
        {
            if (Network == null || Stops.Count == 0 || Warehouses.Count == 0)
            {
                Log("Network, stops or warehouses missing.");
                return;
            }

            // The run starts and ends at the depot, which is warehouse 0 (Docs\14).
            int depotSpot = Warehouses[0];
            StartSpot = depotSpot;
            if (!Network.TryEntryTile(depotSpot, out var depotTile))
            {
                Log($"Depot {LabelOf(depotSpot)} touches no road.");
                return;
            }

            TotalTime = 0;
            Replans = 0;
            SignalStops = 0;
            SignalWaitSeconds = 0;
            CameraStops = BackupStops = CameraGreenStarts = BackupGreenStarts = CameraWrong = 0;
            _waitingAtSignal = false;
            _passOnAmber = null;
            _cameraStopAt = null;
            _cameraWrongAt = null;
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
            _laneLine.Clear();
            _startTime = Time.time;
            _lastProgressTime = Time.time;
            _legStartTime = Time.time;
            _legTiles = 0;
            _restockTimer = 0;
            OnBoardDeliveries = 0;
            OnBoardReturns = 0;

            // Stock and stop kinds for this run. Seeded, so the same seed gives the same run.
            _stock.Clear();
            _spotKind.Clear();
            foreach (int warehouse in Warehouses)
            {
                _stock[warehouse] = WarehouseStartStock;
                _spotKind[warehouse] = PlanKind.Warehouse;
            }
            var kindRandom = new System.Random(RunSeeds.Van ?? RandomSeed);
            foreach (int stop in Stops)
                _spotKind[stop] = kindRandom.NextDouble() < PickupChance ? PlanKind.Pickup : PlanKind.Delivery;

            _currentTile = depotTile;
            transform.position = Center(depotTile);

            // Loading at the depot happens before the first leg. The plan starts from the loaded van.
            LoadFromStock(depotSpot, CountDeliveries(Stops));

            // Nodes for the planner: (label = spot index, tile = road tile the van stops on, kind = what it is for).
            // fromDepot holds every tile the van can reach legally from the depot.
            var nodes = new List<(int label, Vector2Int tile, PlanKind kind)> { (depotSpot, depotTile, PlanKind.Warehouse) };
            var fromDepot = Network.Search(depotTile);
            foreach (int stop in Stops)
            {
                if (!Network.TryEntryTile(stop, out var entryTile))
                {
                    SetAside(stop, "it touches no road");
                }
                else if (!fromDepot.ContainsKey(entryTile))
                {
                    SetAside(stop, "no legal route from the depot");
                }
                else
                {
                    nodes.Add((stop, entryTile, _spotKind[stop]));
                }
            }
            foreach (int warehouse in Warehouses)
            {
                if (warehouse == depotSpot) continue;
                if (Network.TryEntryTile(warehouse, out var entryTile) && fromDepot.ContainsKey(entryTile)) nodes.Add((warehouse, entryTile, PlanKind.Warehouse));
            }
            if (nodes.Count < 2)
            {
                Log("No reachable stops.");
                return;
            }

            // Start and end are both node 0 (the depot).
            var tour = Solve(nodes, 0, 0, OnBoardDeliveries, OnBoardReturns, out long planMilliseconds, out double planLength);
            if (tour == null)
            {
                Log("ACO found no route.");
                return;
            }
            LastPlanMs = planMilliseconds;
            LastPlanLength = planLength;
            _order.AddRange(tour.Skip(1)); // the last label is the depot again
            BuildPlannedRoute(nodes, tour);
            Log($"Route with warehouse visits, road distance {planLength:F1} m: {FormatRoute(tour)}");
            OnPlanned?.Invoke();

            CurrentState = State.Moving;
            CurrentPhase = Phase.Driving;
            Continue();
            if (_laneLine.Count >= 2)
            {
                var firstDirection = _laneLine[1] - _laneLine[0];
                firstDirection.y = 0;
                if (firstDirection.sqrMagnitude > 0.0001f) transform.rotation = Quaternion.LookRotation(firstDirection.normalized, Vector3.up);
            }
        }

        /// <summary>
        /// Runs every frame while the van drives. It finds the van's place on the lane line, steers with pure pursuit,
        /// sets the speed (corners and traffic lights), moves the van, keeps it in its lane, and ticks off passed tiles.
        /// </summary>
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
            if (CurrentState != State.Moving || _path.Count == 0 || _laneLine.Count < 2) return;
            float deltaTime = Time.deltaTime;
            float tileSize = Network.Layout.Tile;

            // Where the van is on the lane line, and the point it steers toward.
            // lookahead: how far ahead (tiles) the steering target is. It grows with speed, so steering is calmer when fast.
            var nearest = NearestOnLine(transform.position);
            _lineIndex = nearest.index;
            float lookahead = 0.3f + 0.35f * (float)_speed;
            Vector3 target = PointAhead(nearest.point, _lineIndex, lookahead);

            // Pure pursuit steering with a limited steering angle (bicycle model).
            // Pure pursuit: steer toward a point a fixed distance ahead on the path, along the arc that reaches it.
            //   localTarget: the target point seen from the van (x = to the right, z = straight ahead).
            //   targetAngle: angle from the van's nose to the target, in radians (0 = straight ahead).
            //   steer = atan(2 x wheelbase x sin(targetAngle) / lookahead), limited to MaxSteerDeg.
            // Bicycle model: the van turns at yawRate = speed x tan(steer) / wheelbase.
            Vector3 localTarget = transform.InverseTransformPoint(target);
            float maxSteer = MaxSteerDeg * Mathf.Deg2Rad;
            bool targetBehind = localTarget.z < 0f;
            float steer;
            if (targetBehind)
            {
                // The steering formula gives zero when the target is exactly behind, so the van would drive
                // straight on (for example into a dead end). Turn as hard as possible toward the side it is on.
                steer = (localTarget.x < 0f ? -1f : 1f) * maxSteer;
            }
            else
            {
                float targetAngle = Mathf.Atan2(localTarget.x, localTarget.z);
                steer = Mathf.Clamp(Mathf.Atan(2f * Wheelbase * Mathf.Sin(targetAngle) / lookahead), -maxSteer, maxSteer);
            }
            float yawRate = (float)(_speed * Mathf.Tan(steer) / Wheelbase);     // radians per second
            transform.Rotate(0f, yawRate * Mathf.Rad2Deg * deltaTime, 0f);

            // Speed: accelerate up to the target, brake down to it.
            // targetSpeed: the speed the van wants now, the lowest of the corner limit and the traffic light limit.
            // While turning round, creep: a three-point turn needs a small speed.
            double targetSpeed = targetBehind ? 0.3 : TargetSpeed(_lineIndex, transform.position);
            targetSpeed = Math.Min(targetSpeed, SignalSpeedCap());
            targetSpeed = Math.Min(targetSpeed, TrafficSpeedCap());
            if (_speed < targetSpeed) _speed = Math.Min(targetSpeed, _speed + MaxAccel * deltaTime);
            else _speed = Math.Max(targetSpeed, _speed - MaxBrake * deltaTime);

            // Move forward, then hold the van inside its lane.
            Vector3 positionBefore = transform.position;
            Vector3 newPosition = positionBefore + transform.forward * (float)(_speed * tileSize * deltaTime);
            newPosition.y = GroundY;
            transform.position = newPosition;
            ClampToLane();

            // Distance moved this frame, in tiles, added to the leg and run totals.
            double moved = PlanarDistance(positionBefore, transform.position) / tileSize;
            _legTiles += moved;
            RollWheels((float)moved);
            _totalTiles += moved;

            // Tiles passed on the route.
            while (CurrentState == State.Moving && !_dwelling && _path.Count > 0 && PassedTile(_path[0]))
            {
                // The older tile behind is freed by TrafficSpeedCap (KeepOnly), unless the route needs it again (U-turn).
                _tileBehind = _currentTile;
                _currentTile = _path[0];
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
            const float stallSeconds = 8f;   // seconds of game time without reaching a tile
            if (Time.time - _lastProgressTime < stallSeconds) return;

            // Short lines: the console cuts long lines.
            Log($"STALL {stallSeconds:F0}s: tile {_currentTile}, path left {_path.Count}");
            Log($"STALL speed {_speed:F2} tiles/s, pos {transform.position.x:F1},{transform.position.z:F1}");
            Log($"STALL line points {_laneLine.Count}, index {_lineIndex}, heading {transform.eulerAngles.y:F0}");
            _lastProgressTime = Time.time;
            // Never jump onto a tile a traffic car holds (the car moves on, or TrafficSpawner moves it).
            if (_path.Count > 0 && _occupancy != null)
                foreach (var user in _occupancy.UsersOn(_path[0])) if (user is TrafficCar) return;
            if (_path.Count > 0)
            {
                // Recovery: move the van onto the next route tile so it can carry on. Only after a real stall.
                var nextTile = _path[0];
                _currentTile = nextTile;
                _path.RemoveAt(0);
                transform.position = Center(nextTile);
                _lastProgressTime = Time.time;
                Log($"STALL recovery: moved onto tile {nextTile}");
                Continue();
            }
        }

        /// <summary>
        /// Runs at every tile the van reaches (and once at the start). Serves the stops here, replans if a road
        /// closed, and builds the route to the next stop when the current one is done.
        /// </summary>
        private void Continue()
        {
            while (_order.Count > 0 && EntryOf(_order[0]) == _currentTile) Arrive();
            if (_order.Count == 0)
            {
                Log($"Run ends: no stops left (path {_path.Count} tiles, at {_currentTile}).");   // diagnostic: why the run ended
                Finish();
                return;
            }

            if (_replanPending) Replan();
            else if (_path.Count == 0) BuildPath();

            if (_order.Count == 0 || _path.Count == 0)
            {
                Log($"Run ends: no path to the next stop (stops left {_order.Count}, path {_path.Count} tiles, at {_currentTile}).");   // diagnostic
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
            int spot = _order[0];
            _order.RemoveAt(0);
            float legTime = Time.time - _legStartTime;
            TotalTime = Time.time - _startTime;
            bool isLastVisit = _order.Count == 0;

            if (IsWarehouse(spot))
            {
                VisitWarehouse(spot, isLastVisit);
            }
            else if (_spotKind.TryGetValue(spot, out var kind) && kind == PlanKind.Pickup)
            {
                OnBoardReturns += PickupParcels;
                ParcelsCollected += PickupParcels;
                Log($"Picked up {PickupParcels} at {LabelOf(spot)} | on board {Load}/{Capacity} | total {TotalTime:F2} s, {TotalDistance:F1} m");
                OnStopReached?.Invoke(spot);
                StartDwell(DeliveryDwellSeconds, Phase.Picking, LabelOf(spot));
            }
            else
            {
                if (OnBoardDeliveries <= 0)
                {
                    Log($"ERROR: no parcel on board for {LabelOf(spot)} (the plan should prevent this)");
                }
                else
                {
                    OnBoardDeliveries--;
                    DeliveriesCompleted++;
                }
                Log($"Delivered at {LabelOf(spot)} | on board {Load}/{Capacity} | leg {legTime:F2} s, {_legTiles * TileMetres:F1} m | total {TotalTime:F2} s, {TotalDistance:F1} m");
                OnStopReached?.Invoke(spot);
                StartDwell(DeliveryDwellSeconds, Phase.Delivering, LabelOf(spot));
            }
            _legStartTime = Time.time;
            _legTiles = 0;
        }

        /// <summary>
        /// Unloads returns into the warehouse, then loads deliveries from its stock up to Capacity. On the last
        /// visit (the depot at the end of the run) nothing is loaded; leftover parcels go back to stock.
        /// This must match LoadPlanner.Visit.
        /// </summary>
        private void VisitWarehouse(int warehouse, bool isLastVisit)
        {
            int unloaded = OnBoardReturns;
            _stock[warehouse] += OnBoardReturns;
            OnBoardReturns = 0;

            int taken = 0, leftover = 0;
            if (isLastVisit)
            {
                leftover = OnBoardDeliveries;
                _stock[warehouse] += leftover;
                OnBoardDeliveries = 0;
            }
            else
            {
                taken = LoadAmount(_stock[warehouse], CountDeliveries(_order));
                OnBoardDeliveries += taken;
                _stock[warehouse] -= taken;
            }
            Log($"Warehouse {LabelOf(warehouse)}: unloaded {unloaded}, loaded {taken}, returned {leftover}, stock {_stock[warehouse]}, on board {Load}/{Capacity}");
            if (!isLastVisit && (unloaded > 0 || taken > 0))
                StartDwell(WarehouseDwellSeconds, Phase.Loading, LabelOf(warehouse));
        }

        /// <summary>Loads the van at the depot before a run. Used at the start only.</summary>
        private void LoadFromStock(int warehouse, int pendingDeliveries)
        {
            int taken = LoadAmount(_stock[warehouse], pendingDeliveries);
            OnBoardDeliveries += taken;
            _stock[warehouse] -= taken;
            Log($"Loaded {taken} at {LabelOf(warehouse)}: on board {Load}/{Capacity}, stock {_stock[warehouse]}");
        }

        /// <summary>
        /// Deliveries taken at a warehouse: up to capacity, up to the stock, and no more than the remaining delivery
        /// stops need (LoadPlanner.Visit does the same in the plan).
        /// </summary>
        private int LoadAmount(int stock, int pendingDeliveries)
        {
            int take = Math.Min(Capacity - OnBoardDeliveries, Math.Min(stock, pendingDeliveries - OnBoardDeliveries));
            return Math.Max(0, take);
        }

        /// <summary>Number of delivery stops among these labels (pickups and warehouses do not count).</summary>
        private int CountDeliveries(IEnumerable<int> labels)
        {
            int count = 0;
            foreach (int label in labels)
                if (!IsWarehouse(label) && _spotKind.TryGetValue(label, out var kind) && kind == PlanKind.Delivery) count++;
            return count;
        }

        /// <summary>Each warehouse gains one parcel per RestockEverySeconds, up to WarehouseMaxStock.</summary>
        private void RestockTick()
        {
            if (RestockEverySeconds <= 0f) return;
            _restockTimer += Time.deltaTime;
            if (_restockTimer < RestockEverySeconds) return;
            _restockTimer -= RestockEverySeconds;
            foreach (int warehouse in Warehouses)
                if (_stock.ContainsKey(warehouse) && _stock[warehouse] < WarehouseMaxStock) _stock[warehouse]++;
        }

        /// <summary>
        /// Stops the van for a while (a stop or a warehouse). Only one wait per arrival: if the van is already
        /// waiting (two stops on one tile), the second stop is served without a second wait.
        /// </summary>
        private void StartDwell(float seconds, Phase phase, string who)
        {
            if (seconds <= 0f || _dwelling) return;
            _dwelling = true;
            _dwellSecondsLeft = seconds;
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
            _dwellSecondsLeft -= Time.deltaTime;
            if (_dwellSecondsLeft > 0f) return;
            _dwelling = false;
            CurrentPhase = Phase.Driving;
        }

        /// <summary>Ends the run: stops the van, clears the route and writes the final report.</summary>
        private void Finish()
        {
            if (CurrentState == State.Finished) return;
            CurrentState = State.Finished;
            CurrentPhase = Phase.Finished;
            // A finished van is parked at the depot, which can be on a live lane. Take it out of the traffic table so the
            // cars behind it are not held for ever (a finished van holds no tiles, so nothing else waits for it).
            if (_occupancy != null)
            {
                _occupancy.Unregister(this);
                // Forget the table, so the next run registers the van again (TrafficSpeedCap registers only when this is null).
                _occupancy = null;
            }
            _path.Clear();
            _laneLine.Clear();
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
            Log($"Road change detected at tile {_currentTile} (closed roads {Network.BlockedRoads.Count}). Replanning at the next tile.");
        }

        /// <summary>
        /// Plans a new order from where the van is now, after a road closed. Stops that can no longer be reached
        /// are set aside. If no new route is found, the van keeps its old order.
        /// </summary>
        private void Replan()
        {
            _replanPending = false;

            // The van's current tile is the start node (label -1). It keeps its load. The pending stops and every
            // reachable warehouse are nodes; the depot is the end.
            var nodes = new List<(int label, Vector2Int tile, PlanKind kind)> { (-1, _currentTile, PlanKind.Here) };
            var reachable = Network.Search(_currentTile);
            foreach (int stop in _order.Where(spot => !IsWarehouse(spot)).Distinct().ToList())
            {
                if (!Network.TryEntryTile(stop, out var entryTile))
                {
                    SetAside(stop, "it touches no road");
                }
                else if (!reachable.ContainsKey(entryTile))
                {
                    SetAside(stop, $"no legal route from tile {_currentTile}");
                }
                else
                {
                    nodes.Add((stop, entryTile, _spotKind[stop]));
                }
            }
            foreach (int warehouse in Warehouses)
            {
                if (Network.TryEntryTile(warehouse, out var entryTile) && reachable.ContainsKey(entryTile)) nodes.Add((warehouse, entryTile, PlanKind.Warehouse));
            }
            // The start node is index 0 (the van's tile). endIndex is the position of the depot in 'nodes'.
            int endIndex = nodes.FindIndex(node => node.label == StartSpot);
            if (endIndex < 0 || nodes.Count < 3)
            {
                Log("Replan: no route back to the depot from here. Keeping the current order.");
                BuildPath();
                return;
            }

            var tour = Solve(nodes, 0, endIndex, OnBoardDeliveries, OnBoardReturns, out long planMilliseconds, out double planLength);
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
            LastPlanMs = planMilliseconds;
            LastPlanLength = planLength;
            Log($"Replan #{Replans} in {planMilliseconds} ms. New order: {FormatRoute(_order)}");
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
                int spot = _order[0];
                if (EntryOf(spot) == _currentTile)
                {
                    Arrive();
                    continue;
                }
                var route = Network.Path(_currentTile, EntryOf(spot));
                if (route.Count >= 2)
                {
                    // Per-leg check: planned length of this leg, to compare with the metres actually driven on it.
                    Log($"[Leg] to {spot}: planned {(route.Count - 1) * TileMetres:F0} m over {route.Count - 1} tiles, from {_currentTile}");
                    _path.AddRange(route.Skip(1));
                    return;
                }
                int reachCount = Network.Search(_currentTile).Count;
                SetAside(spot, $"no legal route from tile {_currentTile} (reach {reachCount})");
            }
        }

        /// <summary>
        /// Takes a stop off the run because the van cannot reach it. It is logged and kept in UnreachableStops,
        /// so the van panel can show it.
        /// </summary>
        private void SetAside(int spot, string reason)
        {
            _order.RemoveAll(label => label == spot);
            if (!_unreachable.Contains(spot)) _unreachable.Add(spot);
            Log($"NOT delivered: {LabelOf(spot)}, {reason}.");
        }

        /// <summary>Adds a message to the van panel and the console. Used by the demo controller (closure refused).</summary>
        public void Report(string message) => Log(message);

        /// <summary>Turns the chosen order into a tile-by-tile route, for drawing it on the ground.</summary>
        private void BuildPlannedRoute(List<(int label, Vector2Int tile, PlanKind kind)> nodes, List<int> tour)
        {
            _plannedTiles.Clear();
            var tiles = tour.Select(label => nodes.First(node => node.label == label).tile).ToList();
            if (tiles.Count == 0) return;
            _plannedTiles.Add(tiles[0]);
            for (int i = 0; i + 1 < tiles.Count; i++)
            {
                foreach (var routeTile in Network.Path(tiles[i], tiles[i + 1]).Skip(1)) _plannedTiles.Add(routeTile);
            }
        }

        // ----- lane line -----

        /// <summary>Builds the lane-centre line from the current tile through the route, rounding the corners.</summary>
        private void RebuildLine()
        {
            _laneLine.Clear();
            _lineIndex = 0;
            // Start the line where the van is now, not at the centre of the last tile it passed.
            // Starting at the old tile centre made the lane clamp pull the van back to that point.
            var centres = new List<Vector3> { transform.position };
            foreach (var routeTile in _path) centres.Add(Center(routeTile));
            if (centres.Count < 2) return;

            // Each middle point is either straight on (kept as it is) or a corner (replaced by a short curve).
            //   inDir / outDir:     direction of travel into and out of the corner (length 1, flat).
            //   lengthIn/lengthOut: length of the straight pieces either side of the corner.
            //   radius:             how far before and after the corner the curve starts and ends. It is at most
            //                       half of each straight piece, so two corners close together do not overlap.
            //   curveStart/curveEnd: where the curve leaves and rejoins the straight line.
            // The middle point is a quadratic Bezier curve at its halfway point: 1/4 start + 1/2 corner + 1/4 end.
            _laneLine.Add(centres[0]);
            for (int i = 1; i < centres.Count - 1; i++)
            {
                Vector3 inDir = Flat(centres[i] - centres[i - 1]);
                Vector3 outDir = Flat(centres[i + 1] - centres[i]);
                if (Vector3.Dot(inDir, outDir) > 0.999f)
                {
                    _laneLine.Add(centres[i]);
                    continue;
                }
                float lengthIn = (centres[i] - centres[i - 1]).magnitude;
                float lengthOut = (centres[i + 1] - centres[i]).magnitude;
                float radius = Mathf.Min(CornerRadius * Network.Layout.Tile, 0.5f * lengthIn, 0.5f * lengthOut);
                Vector3 curveStart = centres[i] - inDir * radius;
                Vector3 curveEnd = centres[i] + outDir * radius;
                _laneLine.Add(curveStart);
                _laneLine.Add(0.25f * curveStart + 0.5f * centres[i] + 0.25f * curveEnd);   // quadratic curve through the corner
                _laneLine.Add(curveEnd);
            }
            _laneLine.Add(centres[centres.Count - 1]);
        }

        /// <summary>
        /// Closest point on the lane line, searching forward from the last known segment.
        /// Returns the segment number ('index', segment from point index to index + 1) and the closest point on it.
        /// Only the next 12 segments are checked, so the van never jumps to a far part of the line that passes nearby.
        /// </summary>
        private (int index, Vector3 point) NearestOnLine(Vector3 position)
        {
            int bestIndex = _lineIndex;
            float bestDistance = float.MaxValue;
            Vector3 bestPoint = _laneLine[_lineIndex];
            int lastSegment = Math.Min(_laneLine.Count - 1, _lineIndex + 12);
            for (int segment = _lineIndex; segment < lastSegment; segment++)
            {
                Vector3 projected = ProjectOnSegment(position, _laneLine[segment], _laneLine[segment + 1]);
                float distance = PlanarDistance(position, projected);
                if (distance < bestDistance) { bestDistance = distance; bestIndex = segment; bestPoint = projected; }
            }
            return (bestIndex, bestPoint);
        }

        /// <summary>
        /// Point on the line 'distance' tiles ahead of 'from' (segment index 'index').
        /// It walks along the line segment by segment, using up the distance, and stops part way along the segment
        /// where the distance runs out. If the line ends first, it returns the last point.
        /// </summary>
        private Vector3 PointAhead(Vector3 from, int index, float distance)
        {
            float tileSize = Network.Layout.Tile;
            float remaining = distance * tileSize;
            Vector3 current = from;
            for (int segment = index; segment < _laneLine.Count - 1; segment++)
            {
                float segmentLength = PlanarDistance(current, _laneLine[segment + 1]);
                if (remaining <= segmentLength) return current + Flat(_laneLine[segment + 1] - current) * remaining;
                remaining -= segmentLength;
                current = _laneLine[segment + 1];
            }
            return _laneLine[_laneLine.Count - 1];
        }

        /// <summary>Speed the van may carry now: the limit, reduced by the total turning in the next 1.2 tiles.</summary>
        /// <remarks>
        /// turnDeg adds up the angle between each pair of segments within 'window' (1.2 tiles ahead).
        /// ratio is 0 on a straight and 1 for a 90 degree turn or more. The speed goes in a straight line from
        /// SpeedLimit (ratio 0) down to SpeedLimit x CornerSpeedFactor (ratio 1). The result is in tiles per second.
        /// </remarks>
        private double TargetSpeed(int index, Vector3 position)
        {
            float tileSize = Network.Layout.Tile;
            float window = 1.2f * tileSize;
            float travelled = 0f;
            float turnDeg = 0f;
            Vector3 previousDirection = Vector3.zero;
            for (int segment = index; segment < _laneLine.Count - 1 && travelled < window; segment++)
            {
                Vector3 direction = Flat(_laneLine[segment + 1] - _laneLine[segment]);
                if (previousDirection != Vector3.zero && direction != Vector3.zero)
                    turnDeg += Vector3.Angle(previousDirection, direction);
                previousDirection = direction;
                travelled += PlanarDistance(_laneLine[segment], _laneLine[segment + 1]);
            }
            float ratio = Mathf.Clamp01(turnDeg / 90f);
            return SpeedLimit * (1d - (1d - CornerSpeedFactor) * ratio);
        }

        /// <summary>True on a tile of a real junction (three or more arms) that has signal heads.</summary>
        private bool IsSignalJunction(Vector2Int tile)
        {
            return TrafficSignals.IsSignalTile(tile) && Network.IsJunctionTile(tile);
        }

        /// <summary>
        /// Speed limit from the traffic light at the next junction (Docs\03):
        ///   - green: no limit;
        ///   - red: brake to stop at the stop line, wait until green;
        ///   - amber: stop as for red if the van can stop before the line, otherwise carry on through
        ///     (the decision is kept for that junction, so a light turning red does not cause an emergency stop).
        /// Each stop and each departure is logged, and the waiting time is added up for the run report.
        /// Returns the highest speed allowed now, in tiles per second. double.MaxValue means no limit; 0 means stand still.
        /// Braking rule used here: v = sqrt(2 a d) is the fastest speed from which the van can still stop within
        /// distance d at deceleration a. The same rule turned round, d = v x v / (2 a), is the stopping distance.
        /// </summary>
        private double SignalSpeedCap()
        {
            // Inside a junction: carry on, whatever the light shows.
            if (_path.Count == 0 || IsSignalJunction(_currentTile))
            {
                _passOnAmber = null;
                _cameraStopAt = null;
                _cameraWrongAt = null;
                return double.MaxValue;
            }

            // The next signal junction within SignalLookAheadTiles. The van must see it early enough to stop:
            // at full speed it needs about 0.8 tiles, more than the half tile left when the junction is next.
            int junctionIndex = -1;
            for (int pathIndex = 0; pathIndex < _path.Count && pathIndex < SignalLookAheadTiles; pathIndex++)
            {
                if (IsSignalJunction(_path[pathIndex])) { junctionIndex = pathIndex; break; }
            }
            if (junctionIndex < 0) return double.MaxValue;
            var junction = _path[junctionIndex];
            if (_passOnAmber == junction) return double.MaxValue;

            // junctionIndex: how many route tiles ahead the junction is (0 = the very next tile).
            // eastWest: true if the van enters the junction along the x axis; it picks which pair of lights applies.
            // stopLine: how far before the junction centre the van stops, in world units.
            // distanceToLine: world units from the van to its stop line: to the next tile centre, plus the whole tiles up
            // to the junction, minus the stop line. Zero or less means the van is at (or past) the line.
            var approachTile = junctionIndex == 0 ? _currentTile : _path[junctionIndex - 1];   // the tile the van enters the junction from
            bool eastWest = junction.y == approachTile.y;
            var state = TrafficSignals.StateFor(eastWest);
            float tileSize = Network.Layout.Tile;
            float stopLine = StopLineTiles * tileSize;
            float distanceToLine = PlanarDistance(transform.position, Center(_path[0])) + junctionIndex * tileSize - stopLine;

            // Dashcam first: the colour the camera confirmed with MobileNet in the last CameraMemorySeconds.
            // The real light state is the backup: it is used when the camera has not seen the light or saw it wrong.
            if (_dashcam == null) _dashcam = GetComponent<DashCam>();
            // cameraState: the colour the dashcam saw. cameraSaw: it saw a light recently.
            // cameraRight: what it saw means the same as the real light (stop or go).
            LightState cameraState = state;
            // A sighting from before the light last changed colour is out of date, so it is not used.
            float memorySeconds = Mathf.Min(CameraMemorySeconds, TrafficSignals.SecondsInState(eastWest));
            bool cameraSaw = _dashcam != null && _dashcam.TryGetSeen(memorySeconds, out cameraState);
            bool cameraRight = cameraSaw && TrafficSignals.SameMeaning(cameraState, state);
            if (cameraSaw && !cameraRight && _cameraWrongAt != junction)
            {
                _cameraWrongAt = junction;
                CameraWrong++;
                Log($"Dashcam saw {cameraState} near junction {junction}, but its light is {state}: backup used");
            }
            if (cameraRight && state != LightState.Green && !_waitingAtSignal && _cameraStopAt != junction)
            {
                _cameraStopAt = junction;
                Log($"Dashcam: {StateName(state)} light at junction {junction}, {distanceToLine / tileSize:F1} tiles to the line " +
                    $"(MobileNet 'traffic light' {_dashcam.SeenConfidence:P0}): braking");
            }

            // Green that will end before the van reaches the line, while it can still stop: slow down now,
            // as a driver does when a light has been green for a while.
            // secondsToLine: time to reach the line at the current speed. stoppingTiles: distance needed to stop
            // at MaxBrake. If the green will run out first and the van can still stop, cap the speed with v = sqrt(2 a d).
            if (state == LightState.Green && !_waitingAtSignal && _speed > 0.05)
            {
                double secondsToLine = distanceToLine / tileSize / _speed;
                double stoppingTiles = _speed * _speed / (2d * MaxBrake);
                if (TrafficSignals.GreenSecondsLeft(eastWest) < secondsToLine && stoppingTiles <= distanceToLine / tileSize)
                    return Math.Sqrt(2d * MaxBrake * Math.Max(0d, distanceToLine / tileSize));
            }

            if (state == LightState.Green)
            {
                if (_waitingAtSignal)
                {
                    // Wait for the dashcam to see the green; the backup lets the van go after BackupGreenDelay.
                    // greenSoFar: seconds the light has been green (full green time minus the time left).
                    float greenSoFar = TrafficSignals.GreenSeconds - TrafficSignals.GreenSecondsLeft(eastWest);
                    if (!cameraRight && greenSoFar < BackupGreenDelay)
                    {
                        _lastProgressTime = Time.time;
                        return 0d;
                    }
                    if (cameraRight) CameraGreenStarts++; else BackupGreenStarts++;
                    float waited = Time.time - _signalWaitStart;
                    SignalWaitSeconds += waited;
                    Log($"Light green at junction {junction}: going (waited {waited:F1} s, " +
                        (cameraRight ? "dashcam saw the green)" : "dashcam missed the green: backup)"));
                    _waitingAtSignal = false;
                }
                return double.MaxValue;
            }

            if (state == LightState.Amber && !_waitingAtSignal)
            {
                double stoppingTiles = _speed * _speed / (2d * MaxBrake);
                if (stoppingTiles > distanceToLine / tileSize)
                {
                    _passOnAmber = junction;   // too close to stop safely: go through
                    Log($"Amber at junction {junction}: too close to stop, going through");
                    return double.MaxValue;
                }
            }

            // Red (or amber the van chose to stop for), but the van came round a corner too close to stop:
            // it cannot brake in time, so it crosses, and the log says so.
            if (!_waitingAtSignal && _speed * _speed / (2d * MaxBrake) > distanceToLine / tileSize + 0.25)
            {
                _passOnAmber = junction;
                Log($"{state} at junction {junction}: too close to stop after a turn, crossing " +
                    $"(speed {_speed:F2} tiles/s, {distanceToLine / tileSize:F2} tiles to the line, {junctionIndex} tiles ahead)");
                return double.MaxValue;
            }

            if (distanceToLine <= 0.05f * tileSize)
            {
                if (!_waitingAtSignal)
                {
                    _waitingAtSignal = true;
                    _signalWaitStart = Time.time;
                    SignalStops++;
                    bool byCamera = _cameraStopAt == junction;
                    if (byCamera) CameraStops++; else BackupStops++;
                    Log($"Stopped at {StateName(state)} light, junction {junction} " +
                        (byCamera ? "(seen by the dashcam)" : "(dashcam missed it: backup braked)"));
                }
                _lastProgressTime = Time.time;
                return 0d;
            }
            // Seen by the dashcam: gentle braking from where it saw the light. Not seen: the backup brakes as late
            // and as hard as the van can (MaxBrake), the way a driver brakes for a light seen at the last moment.
            // ComfortBrake is the gentle deceleration, MaxBrake the hardest. Both use v = sqrt(2 a d): the fastest
            // speed from which the van can still stop in the distance d left, so it brakes only once it needs to.
            if (_cameraStopAt == junction)
                return Math.Sqrt(2d * ComfortBrake * (distanceToLine / tileSize));
            return Math.Sqrt(2d * MaxBrake * (distanceToLine / tileSize));
        }

        /// <summary>
        /// Speed limit from the traffic around the van (Docs\15), with the same two rules as the traffic cars:
        ///   - Conflict tiles (crossings, merges, spurs): the van books a run of them all at once, only when it is free
        ///     and there is room after it; it stops before a run it could not book (at its stop line at a signal junction).
        ///   - Following: it can always stop behind the vehicle in front (RoadOccupancy.SafeSpeed with MaxBrake). This is
        ///     the backup. Dashcam first: if the camera saw a car and the table confirms one there, the van uses the
        ///     camera's distance with the gentler ComfortBrake, so it slows earlier and more smoothly.
        /// Returns double.MaxValue when no vehicle limits the van.
        /// </summary>
        private double TrafficSpeedCap()
        {
            if (_occupancy == null)
            {
                _occupancy = RoadOccupancy.For(Network);
                _occupancy.Register(this);
            }
            float tileSize = Network.Layout.Tile;
            double stoppingTiles = _speed * _speed / (2d * MaxBrake);
            int lookTiles = (int)Math.Ceiling(stoppingTiles) + 2;

            // A crossing booked earlier, but the light now says stop: give it back so cross traffic can use it.
            for (int k = 0; k < _path.Count && k < lookTiles; k++)
            {
                if (!_occupancy.IsConflict(_path[k])) continue;
                if (_occupancy.OwnerOf(_path[k]) == (IRoadUser)this && IsSignalJunction(_path[k]) && !VanMayEnterBox(k))
                    _occupancy.ReleaseRun(_path, this, k);
                break;
            }
            // The vehicle in front. Only the first vehicle in a line books the next crossing: no bookings past it.
            var leader = _occupancy.FindLeader(this, _path, lookTiles, out double gap, out int leaderIndex);
            if (leader != null && !_occupancy.IsConflict(_currentTile)) _occupancy.ReleaseFrom(_path, this, Math.Max(0, leaderIndex));   // never inside a crossing
            int bookTiles = leader != null ? Math.Max(0, leaderIndex) : lookTiles;

            // limit: index in _path of the first tile the van may not drive onto (_path.Count if none).
            int limit = _occupancy.BookAhead(_path, this, bookTiles, VanMayEnterBox, out _);

            // Keep only the bookings the van still needs (a replan can leave old ones on the previous route).
            if (_tileBehind.HasValue && PlanarDistance(transform.position, Center(_tileBehind.Value)) > 0.9f * tileSize) _tileBehind = null;
            var keep = new HashSet<Vector2Int> { _currentTile };
            if (_tileBehind.HasValue) keep.Add(_tileBehind.Value);
            for (int k = 0; k < _path.Count && k < 8; k++) keep.Add(_path[k]);
            _occupancy.KeepOnly(this, keep);

            // d0: van centre to the centre of the next route tile, in tiles.
            double d0 = PlanarDistance(transform.position, Center(_path[0])) / tileSize;
            double cap = double.MaxValue;
            if (limit < _path.Count)
            {
                // Stop before the run it could not book; at a signal junction, at the stop line.
                double room = IsSignalJunction(_path[limit])
                    ? d0 + limit - StopLineTiles
                    : d0 + limit - 0.5 - VanHalfLength - _occupancy.StandstillGap;
                cap = room <= 0.01 ? 0d : Math.Sqrt(2d * MaxBrake * room);
            }

            // Following, backup: the vehicle in front on the van's route.
            if (leader != null) cap = Math.Min(cap, _occupancy.SafeSpeed(this, leader, gap, MaxBrake));

            // Region proposal: tell the dashcam where the vehicle in front is, so MobileNet can check that spot.
            if (_dashcam == null) _dashcam = GetComponent<DashCam>();
            if (_dashcam != null && leader != null) _dashcam.ProposeCar(leader.Position, leader.Heading, leader.HalfLength);

            // Dashcam first. camDistance: camera to the car's centre, in tiles; the camera sits (VanHalfLength - MountBehindFront) ahead of the van's centre.
            if (_dashcam == null) _dashcam = GetComponent<DashCam>();
            bool cameraUsed = false;
            if (_dashcam != null && _dashcam.TryGetCarAhead(CameraCarMemorySeconds, out float camDistance, out float sightingTime))
            {
                double seenAt = (VanHalfLength - _dashcam.MountBehindFront) + camDistance;   // van centre to the seen car's centre
                double leaderAt = leader != null ? gap + VanHalfLength + leader.HalfLength : double.MaxValue;
                if (leader != null && Math.Abs(leaderAt - seenAt) <= 1.0)
                {
                    // The camera gives the distance; the leader's speed comes from the table (a real system would
                    // estimate it from successive pictures).
                    double cameraGap = seenAt - VanHalfLength - leader.HalfLength;
                    cap = Math.Min(cap, _occupancy.SafeSpeed(this, leader, cameraGap, ComfortBrake));
                    cameraUsed = true;
                }
                else if (sightingTime != _lastCameraCarTime)
                {
                    CameraCarFalseAlarms++;   // the camera said "car", but the table shows none at that distance
                    Log(leader != null
                        ? $"Dashcam: car seen {seenAt * TileMetres:F0} m ahead, but the vehicle in front is {leaderAt * TileMetres:F0} m ahead: not used"
                        : $"Dashcam: car seen {seenAt * TileMetres:F0} m ahead, but no vehicle is on the van's route there: not used");
                }
                _lastCameraCarTime = sightingTime;
            }

            // Count each car that comes close ahead once, and whether the dashcam saw it.
            if (leader is TrafficCar car && gap < 2.5)
            {
                if (car != _carAhead)
                {
                    _carAhead = car;
                    _carAheadSeen = false;
                    CarsAhead++;
                }
                if (cameraUsed && !_carAheadSeen)
                {
                    _carAheadSeen = true;
                    CarsSeenByCamera++;
                }
            }

            // Standing behind a car: not a stall (no recovery jump), and TrafficSpawner may move the car if it is stuck.
            if (_speed < 0.05 && cap < 0.05)
            {
                _lastProgressTime = Time.time;
                BlockingCar = leader as TrafficCar;
                CarBlockedSeconds = BlockingCar != null ? CarBlockedSeconds + Time.deltaTime : 0f;
            }
            else
            {
                BlockingCar = null;
                CarBlockedSeconds = 0f;
            }
            return cap;
        }

        /// <summary>
        /// May the van book the junction box that starts at _path[start]? Plain crossings: yes. Signal junctions: on
        /// green, or on amber when the light rule let it go through (_passOnAmber).
        /// </summary>
        private bool VanMayEnterBox(int start)
        {
            var junction = _path[start];
            if (!IsSignalJunction(junction)) return true;
            if (start == 0 && TrafficSignals.IsSignalTile(_currentTile)) return true;   // already inside: finish crossing
            var approach = start == 0 ? _currentTile : _path[start - 1];
            bool eastWest = junction.y == approach.y;
            return TrafficSignals.StateFor(eastWest) == LightState.Green || _passOnAmber == junction;
        }

        /// <summary>Light colour as words for the log, for example "red and amber".</summary>
        private static string StateName(LightState state)
        {
            return state == LightState.RedAmber ? "red and amber" : state.ToString().ToLower();
        }

        /// <summary>Turns the van's wheels by the distance it moved this frame, in tiles (WheelSpin on the Model child).</summary>
        private void RollWheels(float distanceTiles)
        {
            if (_wheelSpin == null)
            {
                var model = transform.Find("Model");
                if (model == null) return;
                _wheelSpin = model.gameObject.AddComponent<WheelSpin>();
                _wheelSpin.TileSize = Network.Layout.Tile;
            }
            _wheelSpin.Roll(distanceTiles);
        }

        private WheelSpin _wheelSpin;   // found or added on the first move

        /// <summary>
        /// Hard lane clamp: the van cannot drift further than LaneMargin from the lane centreline.
        /// If it is too far out, it is moved back along the line from the nearest lane point to the van,
        /// so it sits exactly maxOffset (LaneMargin in world units) from the centreline.
        /// </summary>
        private void ClampToLane()
        {
            var nearest = NearestOnLine(transform.position);
            float tileSize = Network.Layout.Tile;
            float maxOffset = LaneMargin * tileSize;
            Vector3 position = transform.position;
            float distance = PlanarDistance(position, nearest.point);
            if (distance <= maxOffset) return;
            Vector3 direction = Flat(position - nearest.point);
            Vector3 clampedPosition = nearest.point + direction * maxOffset;
            clampedPosition.y = GroundY;
            transform.position = clampedPosition;
        }

        /// <summary>True once the van has passed the centre of 'tile' (in the direction of travel).</summary>
        private bool PassedTile(Vector2Int tile)
        {
            Vector3 centre = Center(tile);
            // Close enough to the tile centre counts as reached. This stops the van circling a corner or a
            // dead-end turn when it never crosses the exact line through the centre.
            if (PlanarDistance(transform.position, centre) < 0.4f * Network.Layout.Tile) return true;
            // inDir: direction of travel into the tile. A positive dot product means the van is past the centre.
            Vector3 inDir = Flat(centre - Center(_currentTile));
            if (inDir == Vector3.zero) return true;
            return Vector3.Dot(transform.position - centre, inDir) >= 0f;
        }

        // ----- planning -----

        /// <summary>
        /// Plans the run in two steps (Docs\06, Docs\14):
        ///   1. The workshop ACO (AntColonyOptimizer) chooses the order of the stops: a closed tour from the start.
        ///      Stops on the same road tile share one ACO node (a zero-length leg would stop the ants).
        ///   2. The extension (LoadPlanner) walks that order with the van's load and adds warehouse visits where
        ///      the van must load or unload. It does not change the ACO's order.
        /// Returns node labels from the start node to the end node, or null if the ACO finds no route.
        /// </summary>
        /// <param name="nodes">Places to plan over: spot label, road tile, and kind (delivery, pickup, warehouse, here).</param>
        /// <param name="startIndex">Position in 'nodes' where the route starts (the depot, or the van's tile on a replan).</param>
        /// <param name="endIndex">Position in 'nodes' where the route must finish (the depot).</param>
        /// <param name="onBoardDeliveries">Delivery parcels already on the van.</param>
        /// <param name="onBoardReturns">Picked-up parcels already on the van, to go back to a warehouse.</param>
        /// <param name="planMilliseconds">Set to how long the ACO took.</param>
        /// <param name="planLength">Set to the road length of the final route, in metres.</param>
        private List<int> Solve(List<(int label, Vector2Int tile, PlanKind kind)> nodes, int startIndex, int endIndex,
                                int onBoardDeliveries, int onBoardReturns, out long planMilliseconds, out double planLength)
        {
            planMilliseconds = 0;
            planLength = 0;

            // Step 1: workshop ACO over the start and the stops, one node per road tile.
            // acoTiles: one entry per ACO node; [0] is the start tile. Shared nodes: stops on the same tile go in one group.
            var acoTiles = new List<Vector2Int> { nodes[startIndex].tile };
            var groups = new List<List<int>> { new List<int>() };   // node indices served at each ACO node
            for (int nodeIndex = 0; nodeIndex < nodes.Count; nodeIndex++)
            {
                if (nodes[nodeIndex].kind != PlanKind.Delivery && nodes[nodeIndex].kind != PlanKind.Pickup) continue;
                int groupIndex = acoTiles.IndexOf(nodes[nodeIndex].tile);
                if (groupIndex < 0)
                {
                    acoTiles.Add(nodes[nodeIndex].tile);
                    groups.Add(new List<int> { nodeIndex });
                }
                else groups[groupIndex].Add(nodeIndex);
            }

            // stopOrder: node indices of the stops in the order the van will serve them.
            var stopOrder = new List<int>(groups[0]);   // stops on the start tile come first
            if (acoTiles.Count == 2)
            {
                stopOrder.AddRange(groups[1]);           // one stop: nothing to optimise
            }
            else if (acoTiles.Count >= 3)
            {
                var aco = new AntColonyOptimizer(RunSeeds.Van ?? RandomSeed) { RoutesPerRound = RoutesPerRound, Rounds = Rounds };
                // Record every round for the ACO view (V key). Copies only; the ACO is not changed.
                var record = new AcoRecord { Tiles = new List<Vector2Int>(acoTiles) };
                record.StopPoints = nodes.Select(node => (node.tile, node.kind)).ToList();
                // The start tile is the depot. Add it as a stop if the planner's list does not already have it.
                if (!record.StopPoints.Any(point => point.kind == PlanKind.Here))
                    record.StopPoints.Insert(0, (nodes[startIndex].tile, PlanKind.Here));
                aco.OnTrailUpdated += (round, trail, best) =>
                    record.Rounds.Add(((double[,])trail.Clone(), new List<int>(best)));
                aco.OnRoundTours += (round, tours) => record.AntTours.Add(tours);
                var tour = aco.Solve(Network.CostMatrix(acoTiles), 0);   // tiles + expected light waits
                planMilliseconds = aco.ElapsedMilliseconds;
                if (tour == null || tour.Count == 0) return null;
                record.BestLength = aco.BestLength;
                // The planner's route: the ACO tour, leg by leg, along the same road search the van drives.
                record.PlannedTiles.Add(acoTiles[tour[0]]);
                for (int step = 0; step + 1 < tour.Count; step++)
                    foreach (var routeTile in Network.Path(acoTiles[tour[step]], acoTiles[tour[step + 1]]).Skip(1))
                        record.PlannedTiles.Add(routeTile);
                LastAco = record;
                // The ACO tour is closed (it starts and ends at node 0), so the first and last entries are skipped.
                for (int step = 1; step < tour.Count - 1; step++) stopOrder.AddRange(groups[tour[step]]);
                Log($"Workshop ACO: {acoTiles.Count} nodes, {Rounds} rounds x {RoutesPerRound} ants, " +
                    $"best tour cost {aco.BestLength:F1} (tiles + {Network.SignalWaitTiles:F0} per traffic light) in {planMilliseconds} ms: " +
                    FormatRoute(stopOrder.Select(nodeIndex => nodes[nodeIndex].label)));
            }

            // Step 2: extension. Add the warehouse visits the load needs, keeping the ACO order.
            var tilesOfNodes = nodes.Select(node => node.tile).ToList();
            var cost = Network.CostMatrix(tilesOfNodes);           // what the planners minimise
            var distance = Network.DistanceMatrix(tilesOfNodes);   // for the reported length only
            var kinds = nodes.Select(node => node.kind).ToArray();
            var stock = nodes.Select(node => node.kind == PlanKind.Warehouse ? StockOf(node.label) : 0).ToArray();
            var loader = new LoadPlanner { Capacity = Capacity, PickupParcels = PickupParcels };
            var plan = loader.Plan(cost, kinds, startIndex, endIndex, stopOrder, onBoardDeliveries, onBoardReturns, stock);
            foreach (int unserved in loader.Unserved) SetAside(nodes[unserved].label, "no warehouse has a parcel for it");

            var full = new List<int> { startIndex };
            full.AddRange(plan);
            planLength = AntColonyOptimizer.TourLength(distance, full) * TileMetres;
            return full.Select(nodeIndex => nodes[nodeIndex].label).ToList();
        }

        /// <summary>The road tile the van stops on to serve this spot.</summary>
        private Vector2Int EntryOf(int spot)
        {
            Network.TryEntryTile(spot, out var entryTile);
            return entryTile;
        }

        /// <summary>World position of a tile's centre, at the van's driving height.</summary>
        private Vector3 Center(Vector2Int tile)
        {
            return Network.WorldOf(tile) + Vector3.up * GroundY;
        }

        /// <summary>The vector with its height removed, made length 1 (a flat direction). Zero if it has no length.</summary>
        private static Vector3 Flat(Vector3 vector)
        {
            vector.y = 0;
            return vector.sqrMagnitude > 0f ? vector.normalized : Vector3.zero;
        }

        /// <summary>
        /// Projection of a point onto a segment: the closest point to 'point' on the line from segmentStart to
        /// segmentEnd, measured flat on the ground.
        /// </summary>
        /// <remarks>
        /// progress is how far along the segment the closest point is: 0 at the start, 1 at the end.
        /// It is dot(toPoint, segment) / length squared, clamped to 0..1 so the result stays on the segment.
        /// </remarks>
        private Vector3 ProjectOnSegment(Vector3 point, Vector3 segmentStart, Vector3 segmentEnd)
        {
            Vector3 segment = segmentEnd - segmentStart;
            segment.y = 0;
            float lengthSquared = segment.sqrMagnitude;
            if (lengthSquared < 1e-6f) return segmentStart;
            Vector3 toPoint = point - segmentStart;
            toPoint.y = 0;
            float progress = Mathf.Clamp01(Vector3.Dot(toPoint, segment) / lengthSquared);
            Vector3 projected = segmentStart + segment * progress;
            projected.y = GroundY;
            return projected;
        }

        /// <summary>Distance between two points on the ground, ignoring height.</summary>
        private static float PlanarDistance(Vector3 pointA, Vector3 pointB)
        {
            pointA.y = 0;
            pointB.y = 0;
            return Vector3.Distance(pointA, pointB);
        }

        /// <summary>Readable name of a spot for the log: "depot", "warehouse 1", "stop 07", or "current tile".</summary>
        private string LabelOf(int spot)
        {
            if (spot < 0) return "current tile";
            if (spot == StartSpot) return "depot";
            if (IsWarehouse(spot)) return $"warehouse {Warehouses.IndexOf(spot)}";
            return $"stop {spot:00}";
        }

        /// <summary>Writes the end-of-run report (deliveries, time, distance, lights, dashcam, ACO) to the console and the panel.</summary>
        private void ReportMetrics()
        {
            var report = new StringBuilder();
            report.AppendLine("=== DELIVERY RUN COMPLETE ===");
            report.AppendLine($"Deliveries completed : {DeliveriesCompleted}");
            report.AppendLine($"Parcels collected    : {ParcelsCollected}");
            report.AppendLine($"Total time           : {TotalTime:F2} s");
            report.AppendLine($"Total distance       : {TotalDistance:F1} m");
            report.AppendLine($"Average speed        : {(TotalTime > 0 ? TotalDistance / TotalTime : 0):F2} m/s");
            report.AppendLine($"Route replans        : {Replans}");
            report.AppendLine($"Traffic light stops  : {SignalStops}, waited {SignalWaitSeconds:F1} s");
            report.AppendLine($"Dashcam              : stops seen first {CameraStops}, backup stops {BackupStops}; " +
                          $"greens seen {CameraGreenStarts}, backup starts {BackupGreenStarts}; wrong colour {CameraWrong}");
            if (_dashcam != null)
                report.AppendLine($"Dashcam checks       : {_dashcam.Checks} pictures, {_dashcam.CandidatesTested} lamps given to MobileNet, " +
                              $"{_dashcam.LightsConfirmed} confirmed as traffic lights");
            var spawner = FindObjectOfType<TrafficSpawner>();
            if (spawner != null)
                report.AppendLine($"Traffic cars         : {spawner.Cars.Count} cars; moved when stuck {spawner.MovedWhenStuck}, " +
                                  $"moved for the van {spawner.MovedForVan}");
            report.AppendLine($"Cars ahead of the van: {CarsAhead}, seen first by the dashcam {CarsSeenByCamera}, " +
                              $"dashcam false alarms {CameraCarFalseAlarms}");
            report.AppendLine($"Last ACO planning    : {LastPlanMs} ms, road length {LastPlanLength:F1} m");
            report.AppendLine($"Parcels on board     : {Load} (at end)");
            Debug.Log(report.ToString());
            _log.Add(report.ToString());
        }

        /// <summary>A route as text, for example "depot -&gt; stop 03 -&gt; depot".</summary>
        private string FormatRoute(IEnumerable<int> route)
        {
            return string.Join(" -> ", route.Select(LabelOf));
        }

        /// <summary>Writes a message to the Unity console and the panel log. Keeps only the last 200 messages.</summary>
        private void Log(string message)
        {
            Debug.Log($"[Van] {message}");
            _log.Add(message);
            if (_log.Count > 200) _log.RemoveAt(0);
        }
    }
}
