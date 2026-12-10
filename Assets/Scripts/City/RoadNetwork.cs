using System;
using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// The drivable network the van uses. Built from CityLayout, the avenue lane rules (RoadGraph) and the one-way
    /// rules for local streets (OneWayRules). Every road tile is a node; every legal directed step is an edge of
    /// length 1 tile. Closed roads are removed in both directions. Reachability uses breadth-first search (Search);
    /// routes use Dijkstra with the expected traffic-light wait added at signal junctions (CostSearch, Path).
    /// </summary>
    public class RoadNetwork : MonoBehaviour
    {
        public CityLayout Layout;   // the city tile data this network is built from (found on the same object if empty)

        [Tooltip("Expected wait at a traffic light, in tiles of driving, added when a route enters a signal junction. " +
                 "The light is not green for 20 s of each 40 s cycle (TrafficSignals), so a van arriving at a random " +
                 "moment waits about 20/32 x 12 s = 7.5 s on average (about 9 tiles at 1.2 tiles per second). " +
                 "The value 4 was tuned for the old 20 s cycle; about 9 would match the 40 s cycle (not changed yet: the van plan is not retuned). " +
                 "Used for the ACO cost and the van's path (Docs\\03). 0 ignores the lights.")]
        public float SignalWaitTiles = 4f;

        [Tooltip("Extra cost, in tiles, for each turn made inside or into a crossing. Stops a car zig-zagging through a " +
                 "crossing (several small turns) when one turn would do. Used by Path (cars and the van), not by the ACO plan.")]
        public float TurnPenaltyTiles = 1.5f;

        /// <summary>Raised when a road is closed or the closures are cleared.</summary>
        public event Action OnNetworkChanged;

        // The four grid steps, in the order north, east, south, west.
        private static readonly Vector2Int[] Directions =
        {
            new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0)
        };

        // _roads: every road tile. _allowed: every legal directed step (from tile, to tile) from OneWayRules.
        // _blocked: closed steps, stored in both directions for fast lookups. _blockedList: one entry per closed segment.
        private HashSet<Vector2Int> _roads = new HashSet<Vector2Int>();
        private readonly Dictionary<Vector2Int, bool> _junctionCache = new Dictionary<Vector2Int, bool>();   // crossing origin -> has lights
        private HashSet<(Vector2Int, Vector2Int)> _allowed = new HashSet<(Vector2Int, Vector2Int)>();
        private readonly HashSet<(Vector2Int, Vector2Int)> _blocked = new HashSet<(Vector2Int, Vector2Int)>();
        private readonly List<(Vector2Int, Vector2Int)> _blockedList = new List<(Vector2Int, Vector2Int)>();

        /// <summary>Closed road segments, one entry per segment.</summary>
        public IReadOnlyList<(Vector2Int, Vector2Int)> BlockedRoads => _blockedList;

        /// <summary>Counts from the one-way pass (one-way links, two-way links, conflicts, unattached tiles).</summary>
        public OneWayRules.Stats OneWayStats { get; private set; }

        /// <summary>Builds the set of legal steps when the scene starts, logs the one-way counts and checks connectivity.</summary>
        private void Awake()
        {
            if (Layout == null) Layout = GetComponent<CityLayout>();
            _roads = RoadGraph.RoadSet(Layout);
            _allowed = OneWayRules.Build(_roads, out var stats);
            OneWayStats = stats;
            Debug.Log($"[RoadNetwork] One-way local streets: {stats.OneWayEdges} one-way links, {stats.TwoWayEdges} two-way spur links, " +
                      $"{stats.Conflicts} conflicts, {stats.Unreached} unattached tiles.");
            Debug.Log(CheckConnectivity());
        }

        public Vector3 WorldOf(Vector2Int tile) => Layout.WorldOf(tile);

        /// <summary>
        /// True if the 2 x 2 lattice crossing that holds this tile has three or more arms (a real junction).
        /// The arm rule is the same as TrafficLightSetup.PlanHeads.
        /// </summary>
        public bool IsJunctionTile(Vector2Int tile)
        {
            // origin: the lower-left tile of the crossing, used as the cache key.
            int originX = tile.x - tile.x % RoadGraph.StreetPitch, originY = tile.y - tile.y % RoadGraph.StreetPitch;
            // Only the 2 x 2 crossing itself is a junction. The other tiles of the 9 x 9 block share its origin, so
            // without this check every tile of the block counted as junction and turns were drawn one tile at a time.
            if (tile.x - originX > 1 || tile.y - originY > 1) return false;
            var key = new Vector2Int(originX, originY);
            if (!_junctionCache.TryGetValue(key, out bool isJunction))
            {
                int arms = 0;
                foreach (bool arm in RoadGraph.SignalArms(_roads, key)) if (arm) arms++;
                isJunction = arms >= 3;
                _junctionCache[key] = isJunction;
            }
            return isJunction;
        }

        /// <summary>True if the van may step from fromTile to toTile right now (directed rules and no closure).</summary>
        public bool CanDrive(Vector2Int fromTile, Vector2Int toTile) =>
            !_blocked.Contains((fromTile, toTile)) && _allowed.Contains((fromTile, toTile));

        /// <summary>
        /// The road tile the van should use to reach a spot: the access tile closest to the spot.
        /// Returns false if the spot touches no road.
        /// </summary>
        public bool TryEntryTile(int spot, out Vector2Int tile)
        {
            tile = default;
            if (spot < 0 || spot >= Layout.Spots.Count) return false;
            var spotTile = Layout.Spots[spot];
            float best = float.MaxValue;
            bool found = false;
            foreach (var accessTile in RoadGraph.AccessTiles(_roads, spotTile))
            {
                float distance = (accessTile - spotTile).sqrMagnitude;
                if (distance < best) { best = distance; tile = accessTile; found = true; }
            }
            return found;
        }

        /// <summary>
        /// Breadth-first search over legal steps. Returns the distance in tiles to every reachable tile.
        /// Breadth-first search visits tiles in order of distance, so each tile is first reached by a shortest route.
        /// </summary>
        /// <param name="from">The start tile.</param>
        /// <param name="parent">Optional. Filled with the tile each tile was reached from, so a route can be traced back.</param>
        public Dictionary<Vector2Int, int> Search(Vector2Int from, Dictionary<Vector2Int, Vector2Int> parent = null)
        {
            // distance: steps from 'from' to each tile found so far. queue: tiles waiting to be expanded, nearest first.
            var distance = new Dictionary<Vector2Int, int> { [from] = 0 };
            var queue = new Queue<Vector2Int>();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                var tile = queue.Dequeue();
                foreach (var direction in Directions)
                {
                    var neighbour = tile + direction;
                    if (distance.ContainsKey(neighbour) || !CanDrive(tile, neighbour)) continue;
                    distance[neighbour] = distance[tile] + 1;
                    if (parent != null) parent[neighbour] = tile;
                    queue.Enqueue(neighbour);
                }
            }
            return distance;
        }

        /// <summary>
        /// True if the step fromTile -> toTile drives into a junction that has traffic lights (from a tile outside it).
        /// Same junction rule as the light poles (TrafficLightSetup) and the van (DeliveryAgent).
        /// </summary>
        public bool EntersSignal(Vector2Int fromTile, Vector2Int toTile)
        {
            bool toSignal = TrafficSignals.IsSignalTile(toTile) && IsJunctionTile(toTile);
            bool fromSignal = TrafficSignals.IsSignalTile(fromTile) && IsJunctionTile(fromTile);
            return toSignal && !fromSignal;
        }

        /// <summary>Cost of one step: one tile, plus the expected traffic-light wait when it enters a signal junction.</summary>
        private double StepCost(Vector2Int fromTile, Vector2Int toTile) => 1.0 + (EntersSignal(fromTile, toTile) ? SignalWaitTiles : 0.0);

        /// <summary>
        /// Cheapest cost (Dijkstra) from 'from' to every reachable tile, counting the traffic-light waits.
        /// If 'parent' is given, it is filled so the cheapest route can be read back.
        /// Dijkstra's algorithm always expands the cheapest unfinished tile next, so once a tile is finished its cost is final.
        /// </summary>
        public Dictionary<Vector2Int, double> CostSearch(Vector2Int from, Dictionary<Vector2Int, Vector2Int> parent = null)
        {
            // cost: cheapest cost found so far to each tile. done: tiles whose cost is final.
            // open: the priority queue of tiles waiting to be expanded, sorted by cost so open.Min is the cheapest.
            var cost = new Dictionary<Vector2Int, double> { [from] = 0 };
            var done = new HashSet<Vector2Int>();
            var open = new SortedSet<(double cost, int x, int y)> { (0, from.x, from.y) };
            while (open.Count > 0)
            {
                var top = open.Min;
                open.Remove(top);
                var tile = new Vector2Int(top.x, top.y);
                if (!done.Add(tile)) continue;
                foreach (var direction in Directions)
                {
                    var neighbour = tile + direction;
                    if (done.Contains(neighbour) || !CanDrive(tile, neighbour)) continue;
                    double newCost = top.cost + StepCost(tile, neighbour);
                    if (cost.TryGetValue(neighbour, out double oldCost) && oldCost <= newCost) continue;
                    if (cost.ContainsKey(neighbour)) open.Remove((oldCost, neighbour.x, neighbour.y));
                    cost[neighbour] = newCost;
                    if (parent != null) parent[neighbour] = tile;
                    open.Add((newCost, neighbour.x, neighbour.y));
                }
            }
            return cost;
        }

        /// <summary>
        /// Tiles from 'from' to 'to', both ends included, on the cheapest route (traffic-light waits counted).
        /// Empty if no legal route exists.
        /// </summary>
        public List<Vector2Int> Path(Vector2Int from, Vector2Int to)
        {
            // Search over (tile, direction travelled). Many routes through a crossing have the same length on a grid
            // (a left turn can be a staircase of small steps), so a turn inside a crossing costs TurnPenaltyTiles
            // extra. That makes the car take one turn instead of a zig-zag. A direction of 4 means "not moving yet".
            const int noDirection = 4;
            var cost = new Dictionary<(Vector2Int tile, int dir), double> { [(from, noDirection)] = 0 };
            var parent = new Dictionary<(Vector2Int tile, int dir), (Vector2Int tile, int dir)>();
            var done = new HashSet<(Vector2Int tile, int dir)>();
            var open = new SortedSet<(double cost, int x, int y, int dir)> { (0, from.x, from.y, noDirection) };
            (Vector2Int tile, int dir)? goal = null;
            while (open.Count > 0)
            {
                var top = open.Min;
                open.Remove(top);
                var state = (new Vector2Int(top.x, top.y), top.dir);
                if (!done.Add(state)) continue;
                if (state.Item1 == to) { goal = state; break; }   // the cheapest arrival at 'to' is found first
                for (int next = 0; next < Directions.Length; next++)
                {
                    var neighbour = state.Item1 + Directions[next];
                    if (!CanDrive(state.Item1, neighbour)) continue;
                    double step = StepCost(state.Item1, neighbour);
                    bool turns = state.dir != noDirection && state.dir != next;
                    if (turns && (IsJunctionTile(state.Item1) || IsJunctionTile(neighbour))) step += TurnPenaltyTiles;
                    var newState = (neighbour, next);
                    if (done.Contains(newState)) continue;
                    double newCost = top.cost + step;
                    if (cost.TryGetValue(newState, out double oldCost) && oldCost <= newCost) continue;
                    if (cost.ContainsKey(newState)) open.Remove((oldCost, neighbour.x, neighbour.y, next));
                    cost[newState] = newCost;
                    parent[newState] = state;
                    open.Add((newCost, neighbour.x, neighbour.y, next));
                }
            }
            var path = new List<Vector2Int>();
            if (goal == null) return path;
            // Walk back from the goal along the parent links until 'from' is reached, then reverse the list.
            var current = goal.Value;
            path.Add(current.tile);
            while (current.tile != from)
            {
                current = parent[current];
                path.Add(current.tile);
            }
            path.Reverse();
            return path;
        }

        /// <summary>Road distance matrix in tiles between the given tiles. Unreachable pairs are +infinity.</summary>
        public double[,] DistanceMatrix(IReadOnlyList<Vector2Int> nodes)
        {
            // matrix[row, column]: road distance from nodes[row] to nodes[column]. One search per row.
            int count = nodes.Count;
            var matrix = new double[count, count];
            for (int row = 0; row < count; row++)
            {
                var distance = Search(nodes[row]);
                for (int column = 0; column < count; column++)
                {
                    if (row == column) matrix[row, column] = 0;
                    else matrix[row, column] = distance.TryGetValue(nodes[column], out int steps) ? steps : double.PositiveInfinity;
                }
            }
            return matrix;
        }

        /// <summary>
        /// Travel cost matrix between the given tiles: road tiles plus the expected traffic-light waits
        /// (SignalWaitTiles per signal junction entered). This is what the ACO minimises. Unreachable pairs are +infinity.
        /// </summary>
        public double[,] CostMatrix(IReadOnlyList<Vector2Int> nodes)
        {
            // matrix[row, column]: travel cost from nodes[row] to nodes[column]. One Dijkstra search per row.
            int count = nodes.Count;
            var matrix = new double[count, count];
            for (int row = 0; row < count; row++)
            {
                var cost = CostSearch(nodes[row]);
                for (int column = 0; column < count; column++)
                {
                    if (row == column) matrix[row, column] = 0;
                    else matrix[row, column] = cost.TryGetValue(nodes[column], out double value) ? value : double.PositiveInfinity;
                }
            }
            return matrix;
        }

        /// <summary>
        /// Checks that every road tile can reach every other one along the directed rules (ignoring closures).
        /// Returns a one-line report.
        /// </summary>
        public string CheckConnectivity()
        {
            if (_roads.Count == 0) return "[RoadNetwork] No road tiles.";
            var start = System.Linq.Enumerable.First(_roads);
            int forward = Reach(start, false);
            int backward = Reach(start, true);
            bool connected = forward == _roads.Count && backward == _roads.Count;
            return $"[RoadNetwork] {_roads.Count} tiles, {_allowed.Count} directed links, fwd {forward}/{_roads.Count}, bwd {backward}/{_roads.Count} " +
                   (connected ? "OK" : "NOT CONNECTED");
        }

        /// <summary>
        /// Breadth-first count of tiles reachable from start over the directed links, ignoring closures.
        /// With reverse true it counts tiles that can reach start instead.
        /// </summary>
        private int Reach(Vector2Int start, bool reverse)
        {
            var seen = new HashSet<Vector2Int> { start };
            var queue = new Queue<Vector2Int>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var tile = queue.Dequeue();
                foreach (var direction in Directions)
                {
                    var neighbour = tile + direction;
                    bool legal = reverse ? _allowed.Contains((neighbour, tile)) : _allowed.Contains((tile, neighbour));
                    if (!legal || seen.Contains(neighbour)) continue;
                    seen.Add(neighbour);
                    queue.Enqueue(neighbour);
                }
            }
            return seen.Count;
        }

        /// <summary>Closes the road segment between two neighbouring road tiles, in both directions.</summary>
        public void BlockRoad(Vector2Int tileA, Vector2Int tileB)
        {
            if (!_allowed.Contains((tileA, tileB)) && !_allowed.Contains((tileB, tileA)))
            {
                Debug.Log($"[RoadNetwork] No road segment between {tileA} and {tileB}.");
                return;
            }
            if (_blocked.Contains((tileA, tileB)))
            {
                // Already closed. Adding it again would stack two markers on the same road.
                Debug.Log($"[RoadNetwork] Road between {tileA} and {tileB} is already closed.");
                return;
            }
            _blocked.Add((tileA, tileB));
            _blocked.Add((tileB, tileA));
            _blockedList.Add((tileA, tileB));
            Debug.Log($"[RoadNetwork] Road closed between {tileA} and {tileB}.");
            OnNetworkChanged?.Invoke();
        }

        /// <summary>
        /// True if closing the segment tileA-tileB would leave 'from' with no way out at all.
        /// Checks a closure without keeping it: the blocks are added, tested, then removed.
        /// </summary>
        public bool WouldTrap(Vector2Int tileA, Vector2Int tileB, Vector2Int from)
        {
            // Already closed: nothing would change, and removing it below would reopen the real closure.
            if (_blocked.Contains((tileA, tileB))) return false;
            _blocked.Add((tileA, tileB));
            _blocked.Add((tileB, tileA));
            int reach = Search(from).Count;
            _blocked.Remove((tileA, tileB));
            _blocked.Remove((tileB, tileA));
            return reach <= 1;
        }

        /// <summary>
        /// Checks a closure of segment tileA-tileB without keeping it. The van at 'from' must still reach every spot in
        /// 'spots' (the depot is spot 0 and is in the list while the run has to return), and every one of those
        /// spots must still be able to reach the depot. Returns the first spot that fails, or -1 if all pass.
        /// </summary>
        public int FirstStopCut(Vector2Int tileA, Vector2Int tileB, Vector2Int from, IReadOnlyList<int> spots)
        {
            // Already closed: nothing would change, and removing it below would reopen the real closure.
            if (_blocked.Contains((tileA, tileB))) return -1;
            _blocked.Add((tileA, tileB));
            _blocked.Add((tileB, tileA));
            int cut = FirstUnreachableSpot(from, spots);
            _blocked.Remove((tileA, tileB));
            _blocked.Remove((tileB, tileA));
            return cut;
        }

        /// <summary>
        /// Returns the first spot in 'spots' that the van cannot reach from 'from', or that cannot get back to the
        /// depot (spot 0). Returns -1 if every spot is fine. Uses one forward and one backward search.
        /// </summary>
        private int FirstUnreachableSpot(Vector2Int from, IReadOnlyList<int> spots)
        {
            if (!TryEntryTile(0, out var depot)) return -1;
            var fromVan = Search(from);
            var toDepot = SearchBackward(depot);
            foreach (int spot in spots)
            {
                // A spot that touches no road is never in the run, so it cannot be cut.
                if (!TryEntryTile(spot, out var entryTile)) continue;
                if (!fromVan.ContainsKey(entryTile) || !toDepot.Contains(entryTile)) return spot;
            }
            return -1;
        }

        /// <summary>Tiles that can reach 'goal' over legal steps (the same search as Search, run backwards).</summary>
        private HashSet<Vector2Int> SearchBackward(Vector2Int goal)
        {
            var seen = new HashSet<Vector2Int> { goal };
            var queue = new Queue<Vector2Int>();
            queue.Enqueue(goal);
            while (queue.Count > 0)
            {
                var tile = queue.Dequeue();
                foreach (var direction in Directions)
                {
                    var neighbour = tile + direction;   // neighbour is a tile that could drive into tile
                    if (seen.Contains(neighbour) || !CanDrive(neighbour, tile)) continue;
                    seen.Add(neighbour);
                    queue.Enqueue(neighbour);
                }
            }
            return seen;
        }

        /// <summary>Reopens every closed road.</summary>
        public void ClearBlocks()
        {
            Debug.Log($"[RoadNetwork] ClearBlocks (was {_blockedList.Count} closed)");
            _blocked.Clear();
            _blockedList.Clear();
            OnNetworkChanged?.Invoke();
        }
    }
}
