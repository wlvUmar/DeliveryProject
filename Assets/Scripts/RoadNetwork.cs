using System;
using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// The drivable network the van uses. Built from CityLayout, the avenue lane rules (RoadGraph) and the one-way
    /// rules for local streets (OneWayRules). Every road tile is a node; every legal directed step is an edge of
    /// length 1 tile. Closed roads are removed in both directions. Shortest paths use breadth-first search.
    /// </summary>
    public class RoadNetwork : MonoBehaviour
    {
        public CityLayout Layout;

        /// <summary>Raised when a road is closed or the closures are cleared.</summary>
        public event Action OnNetworkChanged;

        private static readonly Vector2Int[] Dirs =
        {
            new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0)
        };

        private HashSet<Vector2Int> _roads = new HashSet<Vector2Int>();
        private HashSet<(Vector2Int, Vector2Int)> _allowed = new HashSet<(Vector2Int, Vector2Int)>();
        private readonly HashSet<(Vector2Int, Vector2Int)> _blocked = new HashSet<(Vector2Int, Vector2Int)>();
        private readonly List<(Vector2Int, Vector2Int)> _blockedList = new List<(Vector2Int, Vector2Int)>();

        /// <summary>Closed road segments, one entry per segment.</summary>
        public IReadOnlyList<(Vector2Int, Vector2Int)> BlockedRoads => _blockedList;

        public OneWayRules.Stats OneWayStats { get; private set; }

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
        /// True if the 2 x 2 lattice crossing that holds tile t has three or more arms (a real junction).
        /// The arm rule is the same as TrafficLightSetup.PlanHeads.
        /// </summary>
        public bool IsJunctionTile(Vector2Int t)
        {
            int ox = t.x - t.x % RoadGraph.StreetPitch, oy = t.y - t.y % RoadGraph.StreetPitch;
            bool n = _roads.Contains(new Vector2Int(ox, oy + 2)) && _roads.Contains(new Vector2Int(ox + 1, oy + 2));
            bool s = _roads.Contains(new Vector2Int(ox, oy - 1)) && _roads.Contains(new Vector2Int(ox + 1, oy - 1));
            bool e = _roads.Contains(new Vector2Int(ox + 2, oy)) && _roads.Contains(new Vector2Int(ox + 2, oy + 1));
            bool w = _roads.Contains(new Vector2Int(ox - 1, oy)) && _roads.Contains(new Vector2Int(ox - 1, oy + 1));
            int arms = (n ? 1 : 0) + (s ? 1 : 0) + (e ? 1 : 0) + (w ? 1 : 0);
            return arms >= 3;
        }

        /// <summary>True if the van may step from a to b right now (directed rules and no closure).</summary>
        public bool CanDrive(Vector2Int a, Vector2Int b) =>
            !_blocked.Contains((a, b)) && _allowed.Contains((a, b));

        /// <summary>
        /// The road tile the van should use to reach a spot: the access tile closest to the spot.
        /// Returns false if the spot touches no road.
        /// </summary>
        public bool TryEntryTile(int spot, out Vector2Int tile)
        {
            tile = default;
            if (spot < 0 || spot >= Layout.Spots.Count) return false;
            var s = Layout.Spots[spot];
            float best = float.MaxValue;
            bool found = false;
            foreach (var r in RoadGraph.AccessTiles(_roads, s))
            {
                float d = (r - s).sqrMagnitude;
                if (d < best) { best = d; tile = r; found = true; }
            }
            return found;
        }

        /// <summary>Breadth-first search over legal steps. Returns the distance in tiles to every reachable tile.</summary>
        public Dictionary<Vector2Int, int> Search(Vector2Int from, Dictionary<Vector2Int, Vector2Int> parent = null)
        {
            var dist = new Dictionary<Vector2Int, int> { [from] = 0 };
            var queue = new Queue<Vector2Int>();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                foreach (var d in Dirs)
                {
                    var q = p + d;
                    if (dist.ContainsKey(q) || !CanDrive(p, q)) continue;
                    dist[q] = dist[p] + 1;
                    if (parent != null) parent[q] = p;
                    queue.Enqueue(q);
                }
            }
            return dist;
        }

        /// <summary>Tiles from 'from' to 'to', both ends included. Empty if no legal route exists.</summary>
        public List<Vector2Int> Path(Vector2Int from, Vector2Int to)
        {
            var parent = new Dictionary<Vector2Int, Vector2Int>();
            var dist = Search(from, parent);
            var path = new List<Vector2Int>();
            if (!dist.ContainsKey(to)) return path;
            for (var t = to; ; t = parent[t])
            {
                path.Add(t);
                if (t == from) break;
            }
            path.Reverse();
            return path;
        }

        /// <summary>Road distance matrix in tiles between the given tiles. Unreachable pairs are +infinity.</summary>
        public double[,] DistanceMatrix(IReadOnlyList<Vector2Int> nodes)
        {
            int n = nodes.Count;
            var m = new double[n, n];
            for (int i = 0; i < n; i++)
            {
                var dist = Search(nodes[i]);
                for (int j = 0; j < n; j++)
                {
                    if (i == j) m[i, j] = 0;
                    else m[i, j] = dist.TryGetValue(nodes[j], out int d) ? d : double.PositiveInfinity;
                }
            }
            return m;
        }

        /// <summary>
        /// Checks that every road tile can reach every other one along the directed rules (ignoring closures).
        /// Returns a one-line report.
        /// </summary>
        public string CheckConnectivity()
        {
            if (_roads.Count == 0) return "[RoadNetwork] No road tiles.";
            var start = System.Linq.Enumerable.First(_roads);
            int fwd = Reach(start, false);
            int bwd = Reach(start, true);
            bool ok = fwd == _roads.Count && bwd == _roads.Count;
            return $"[RoadNetwork] {_roads.Count} tiles, {_allowed.Count} directed links, fwd {fwd}/{_roads.Count}, bwd {bwd}/{_roads.Count} " +
                   (ok ? "OK" : "NOT CONNECTED");
        }

        private int Reach(Vector2Int start, bool reverse)
        {
            var seen = new HashSet<Vector2Int> { start };
            var queue = new Queue<Vector2Int>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                foreach (var d in Dirs)
                {
                    var q = p + d;
                    bool legal = reverse ? _allowed.Contains((q, p)) : _allowed.Contains((p, q));
                    if (!legal || seen.Contains(q)) continue;
                    seen.Add(q);
                    queue.Enqueue(q);
                }
            }
            return seen.Count;
        }

        /// <summary>Closes the road segment between two neighbouring road tiles, in both directions.</summary>
        public void BlockRoad(Vector2Int a, Vector2Int b)
        {
            if (!_allowed.Contains((a, b)) && !_allowed.Contains((b, a)))
            {
                Debug.Log($"[RoadNetwork] No road segment between {a} and {b}.");
                return;
            }
            if (_blocked.Contains((a, b)))
            {
                // Already closed. Adding it again would stack two markers on the same road.
                Debug.Log($"[RoadNetwork] Road between {a} and {b} is already closed.");
                return;
            }
            _blocked.Add((a, b));
            _blocked.Add((b, a));
            _blockedList.Add((a, b));
            Debug.Log($"[RoadNetwork] Road closed between {a} and {b}.");
            OnNetworkChanged?.Invoke();
        }

        /// <summary>
        /// True if closing the segment a-b would leave 'from' with no way out at all.
        /// Checks a closure without keeping it: the blocks are added, tested, then removed.
        /// </summary>
        public bool WouldTrap(Vector2Int a, Vector2Int b, Vector2Int from)
        {
            // Already closed: nothing would change, and removing it below would reopen the real closure.
            if (_blocked.Contains((a, b))) return false;
            _blocked.Add((a, b));
            _blocked.Add((b, a));
            int reach = Search(from).Count;
            _blocked.Remove((a, b));
            _blocked.Remove((b, a));
            return reach <= 1;
        }

        /// <summary>
        /// Checks a closure of segment a-b without keeping it. The van at 'from' must still reach every spot in
        /// 'spots' (the depot is spot 0 and is in the list while the run has to return), and every one of those
        /// spots must still be able to reach the depot. Returns the first spot that fails, or -1 if all pass.
        /// </summary>
        public int FirstStopCut(Vector2Int a, Vector2Int b, Vector2Int from, IReadOnlyList<int> spots)
        {
            // Already closed: nothing would change, and removing it below would reopen the real closure.
            if (_blocked.Contains((a, b))) return -1;
            _blocked.Add((a, b));
            _blocked.Add((b, a));
            int cut = FirstUnreachableSpot(from, spots);
            _blocked.Remove((a, b));
            _blocked.Remove((b, a));
            return cut;
        }

        private int FirstUnreachableSpot(Vector2Int from, IReadOnlyList<int> spots)
        {
            if (!TryEntryTile(0, out var depot)) return -1;
            var fromVan = Search(from);
            var toDepot = SearchBackward(depot);
            foreach (int s in spots)
            {
                // A spot that touches no road is never in the run, so it cannot be cut.
                if (!TryEntryTile(s, out var t)) continue;
                if (!fromVan.ContainsKey(t) || !toDepot.Contains(t)) return s;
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
                var p = queue.Dequeue();
                foreach (var d in Dirs)
                {
                    var q = p + d;   // q is a tile that could drive into p
                    if (seen.Contains(q) || !CanDrive(q, p)) continue;
                    seen.Add(q);
                    queue.Enqueue(q);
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
