using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// The invisible road network, as a directed lane graph. Traffic is left-hand (Docs\13).
    ///   - Nodes are road tiles (CityLayout.Roads).
    ///   - Every street is 2 tiles wide and each side is one lane. Streets sit on the lattice pairs
    ///     (index % StreetPitch is 0 or 1). A vertical street: the lower column (x % 9 == 0) runs north, the upper
    ///     column (x % 9 == 1) runs south. A horizontal street: the upper row (z % 9 == 1) runs east, the lower row
    ///     (z % 9 == 0) runs west.
    ///   - A tile where two streets cross has no lane direction and allows any move (a junction).
    ///   - The last tile of a dead-end lane has no lane direction (a turning head): the van can U-turn there.
    ///   - A step a -> b (one tile, orthogonal) is legal unless it drives against a lane, changes lanes along one street,
    ///     or U-turns inside a lane. Turning off a lane into a crossing street is allowed (the van enters it in its direction).
    /// Before StreetPitch the city had avenues every 15 tiles; the lane rule is the same, only the lattice is smaller.
    /// No turn costs yet; those come later with the route weights.
    /// </summary>
    public static class RoadGraph
    {
        /// <summary>Streets lie on lattice lines where (index % StreetPitch) is 0 or 1. Matches the generator.</summary>
        public const int StreetPitch = 9;

        private static readonly Vector2Int[] Dirs4 =
        {
            new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0)
        };

        /// <summary>True if a street pair (two lanes) can run through this index.</summary>
        public static bool IsStreetLine(int t) => t % StreetPitch <= 1;

        /// <summary>The road tiles as a set, for fast lookups.</summary>
        public static HashSet<Vector2Int> RoadSet(CityLayout layout) => new HashSet<Vector2Int>(layout.Roads);

        /// <summary>
        /// Direction traffic moves on this tile, or zero if it has no lane direction (a crossing, or a turning head).
        /// Left-hand traffic: lower column north, upper column south; upper row east, lower row west.
        /// </summary>
        public static Vector2Int LaneDirection(HashSet<Vector2Int> roads, Vector2Int t)
        {
            bool onColumnPair = IsStreetLine(t.x), onRowPair = IsStreetLine(t.y);
            if (!onColumnPair && !onRowPair) return Vector2Int.zero;

            bool vertical = onColumnPair && VerticalStreetThrough(roads, t);
            bool horizontal = onRowPair && HorizontalStreetThrough(roads, t);
            if (vertical && horizontal) return Vector2Int.zero;                     // crossing: free movement

            // A lane tile with no road in front or behind it is a turning head (the end of a dead-end street).
            // The van can turn round there.
            if (vertical)
            {
                var dir = (t.x % StreetPitch == 0) ? Dirs4[0] : Dirs4[2];           // lower column north, upper south
                bool hasAhead = roads.Contains(t + dir), hasBehind = roads.Contains(t - dir);
                return hasAhead && hasBehind ? dir : Vector2Int.zero;
            }
            if (horizontal)
            {
                var dir = (t.y % StreetPitch == 1) ? Dirs4[1] : Dirs4[3];           // upper row east, lower west
                bool hasAhead = roads.Contains(t + dir), hasBehind = roads.Contains(t - dir);
                return hasAhead && hasBehind ? dir : Vector2Int.zero;
            }
            return Vector2Int.zero;
        }

        /// <summary>
        /// True if a vertical street runs through this tile. A tile in a row pair is checked on the outer side,
        /// so a horizontal street that shares the tile is not taken for a vertical one.
        /// </summary>
        private static bool VerticalStreetThrough(HashSet<Vector2Int> roads, Vector2Int t)
        {
            if (IsStreetLine(t.y))
            {
                var outer = (t.y % StreetPitch == 0) ? new Vector2Int(t.x, t.y - 1) : new Vector2Int(t.x, t.y + 1);
                return roads.Contains(outer);
            }
            return roads.Contains(t + Dirs4[0]) || roads.Contains(t + Dirs4[2]);
        }

        /// <summary>True if a horizontal street runs through this tile (outer side check, as above).</summary>
        private static bool HorizontalStreetThrough(HashSet<Vector2Int> roads, Vector2Int t)
        {
            if (IsStreetLine(t.x))
            {
                var outer = (t.x % StreetPitch == 0) ? new Vector2Int(t.x - 1, t.y) : new Vector2Int(t.x + 1, t.y);
                return roads.Contains(outer);
            }
            return roads.Contains(t + Dirs4[1]) || roads.Contains(t + Dirs4[3]);
        }

        /// <summary>True if a step a -> b between two road tiles is legal under the lane rules.</summary>
        public static bool CanStep(HashSet<Vector2Int> roads, Vector2Int a, Vector2Int b)
        {
            if (!roads.Contains(a) || !roads.Contains(b)) return false;
            var s = b - a;
            if (Mathf.Abs(s.x) + Mathf.Abs(s.y) != 1) return false;

            var da = LaneDirection(roads, a);
            var db = LaneDirection(roads, b);
            bool laneA = da != Vector2Int.zero, laneB = db != Vector2Int.zero;

            if (laneA && laneB)
            {
                // Straight along both lanes.
                if (da == s && db == s) return true;
                // Two lanes on the same street, in the same axis: a lane change or a head-on move. Never.
                if (IsSameAxis(da, db)) return false;
                // Two different streets meeting at a junction: the step must not go against either lane.
                return s != -da && s != -db;
            }

            // Leaving a lane: never U-turn against it. Turning off to the side is fine.
            if (laneA && s == -da) return false;
            // Entering a lane: never enter against its direction.
            if (laneB && s == -db) return false;
            return true;
        }

        private static bool IsSameAxis(Vector2Int p, Vector2Int q) => (p.x == 0) == (q.x == 0);

        /// <summary>Road tiles that touch a tile (8 neighbours). Empty means the tile is not next to the network.</summary>
        public static List<Vector2Int> AccessTiles(HashSet<Vector2Int> roads, Vector2Int tile)
        {
            var list = new List<Vector2Int>();
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (dx == 0 && dz == 0) continue;
                    var q = new Vector2Int(tile.x + dx, tile.y + dz);
                    if (roads.Contains(q)) list.Add(q);
                }
            return list;
        }

        /// <summary>
        /// Breadth-first search over legal lane steps, starting from a spot's access tiles.
        /// Result[r] = number of legal road steps from the spot to road tile r.
        /// </summary>
        public static Dictionary<Vector2Int, int> DistanceField(HashSet<Vector2Int> roads, Vector2Int spot)
        {
            var dist = new Dictionary<Vector2Int, int>();
            var queue = new Queue<Vector2Int>();
            foreach (var r in AccessTiles(roads, spot))
            {
                dist[r] = 0;
                queue.Enqueue(r);
            }
            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                foreach (var d in Dirs4)
                {
                    var q = p + d;
                    if (dist.ContainsKey(q) || !CanStep(roads, p, q)) continue;
                    dist[q] = dist[p] + 1;
                    queue.Enqueue(q);
                }
            }
            return dist;
        }

        /// <summary>
        /// Road distance in tiles from the spot that produced 'field' to another spot: legal steps to its nearest
        /// access tile, plus one step onto 'other'. Returns int.MaxValue if the spot cannot be reached.
        /// </summary>
        public static int RoadDistance(Dictionary<Vector2Int, int> field, HashSet<Vector2Int> roads, Vector2Int other)
        {
            int best = int.MaxValue;
            foreach (var r in AccessTiles(roads, other))
                if (field.TryGetValue(r, out int d) && d + 1 < best) best = d + 1;
            return best;
        }

        /// <summary>Number of legal directed steps in the network (each one-way lane step counts once).</summary>
        public static int CountLinks(HashSet<Vector2Int> roads)
        {
            int n = 0;
            foreach (var a in roads)
                foreach (var d in Dirs4)
                    if (CanStep(roads, a, a + d)) n++;
            return n;
        }

        /// <summary>
        /// Checks the network. Every road tile must be reachable from every other one (strongly connected),
        /// so a van can always get back to where it came from. Returns a one-line report.
        /// </summary>
        public static string Verify(HashSet<Vector2Int> roads)
        {
            if (roads.Count == 0) return "[RoadGraph] No road tiles.";
            var start = System.Linq.Enumerable.First(roads);

            int forward = Reach(roads, start, false);
            int backward = Reach(roads, start, true);
            int links = CountLinks(roads);
            bool ok = forward == roads.Count && backward == roads.Count;
            return $"[RoadGraph] {roads.Count} tiles, {links} links, fwd {forward}/{roads.Count}, bwd {backward}/{roads.Count} " +
                   (ok ? "OK" : "NOT CONNECTED");
        }

        /// <summary>True if every road tile can reach every other one by legal steps (used by the generator).</summary>
        public static bool IsStronglyConnected(HashSet<Vector2Int> roads)
        {
            if (roads.Count == 0) return false;
            var start = System.Linq.Enumerable.First(roads);
            return Reach(roads, start, false) == roads.Count && Reach(roads, start, true) == roads.Count;
        }

        /// <summary>Count of tiles reachable from start following legal steps (or backwards when reverse is true).</summary>
        private static int Reach(HashSet<Vector2Int> roads, Vector2Int start, bool reverse)
        {
            var seen = new HashSet<Vector2Int> { start };
            var queue = new Queue<Vector2Int>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                foreach (var d in Dirs4)
                {
                    var q = p + d;
                    bool legal = reverse ? CanStep(roads, q, p) : CanStep(roads, p, q);
                    if (!legal || seen.Contains(q)) continue;
                    seen.Add(q);
                    queue.Enqueue(q);
                }
            }
            return seen.Count;
        }
    }
}
