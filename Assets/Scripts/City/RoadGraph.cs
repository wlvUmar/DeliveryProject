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

        // The four grid steps, in the order north, east, south, west (index 0 to 3).
        private static readonly Vector2Int[] Directions =
        {
            new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0)
        };

        /// <summary>True if a street pair (two lanes) can run through this index.</summary>
        public static bool IsStreetLine(int index) => index % StreetPitch <= 1;

        /// <summary>
        /// The arms (N, E, S, W) of the 2 x 2 crossing whose lower-left tile is 'origin' that count for traffic lights.
        /// An arm counts only if it is a real street: two road tiles wide all the way, leading on to another crossing.
        /// A short spur that stops (a dead end, or the driveway of a warehouse or the depot) does not count, so a
        /// straight road with a driveway off it is not a junction. Used by the light poles (TrafficLightSetup), the
        /// van (RoadNetwork.IsJunctionTile) and the route costs, so all three agree.
        /// </summary>
        /// <param name="roads">All road tiles.</param>
        /// <param name="origin">The lower-left tile of the 2 x 2 crossing.</param>
        /// <returns>Four flags in the order N, E, S, W: true where a real street leaves the crossing.</returns>
        public static bool[] SignalArms(HashSet<Vector2Int> roads, Vector2Int origin)
        {
            int originX = origin.x, originZ = origin.y;
            // First tile of each arm (the lane tile with the lower index) and the step outward.
            Vector2Int[] start = { new Vector2Int(originX, originZ + 2), new Vector2Int(originX + 2, originZ), new Vector2Int(originX, originZ - 1), new Vector2Int(originX - 1, originZ) };
            var arms = new bool[4];   // arms: the streets leaving the crossing, one per direction
            for (int armIndex = 0; armIndex < 4; armIndex++)
            {
                var step = Directions[armIndex];
                var across = step.x != 0 ? new Vector2Int(0, 1) : new Vector2Int(1, 0);   // the arm's second lane
                var tile = start[armIndex];
                for (int stepIndex = 0; stepIndex < 3 * StreetPitch; stepIndex++)
                {
                    if (!roads.Contains(tile) || !roads.Contains(tile + across)) break;   // the arm stops: a spur
                    int along = step.x != 0 ? tile.x : tile.y;
                    if (stepIndex > 0 && IsStreetLine(along)) { arms[armIndex] = true; break; }   // reached the next crossing
                    tile += step;
                }
            }
            return arms;
        }

        /// <summary>
        /// True for each arm that starts with road at this crossing (the first lane tile is road). That includes
        /// real streets and dead-end spurs, so an arm that is true here but false in SignalArms is a dead-end spur.
        /// </summary>
        public static bool[] SpurArms(HashSet<Vector2Int> roads, Vector2Int origin)
        {
            int originX = origin.x, originZ = origin.y;
            Vector2Int[] start = { new Vector2Int(originX, originZ + 2), new Vector2Int(originX + 2, originZ), new Vector2Int(originX, originZ - 1), new Vector2Int(originX - 1, originZ) };
            var spurs = new bool[4];
            for (int armIndex = 0; armIndex < 4; armIndex++)
            {
                var step = Directions[armIndex];
                var across = step.x != 0 ? new Vector2Int(0, 1) : new Vector2Int(1, 0);
                spurs[armIndex] = roads.Contains(start[armIndex]) && roads.Contains(start[armIndex] + across);
            }
            return spurs;
        }

        /// <summary>The road tiles as a set, for fast lookups.</summary>
        public static HashSet<Vector2Int> RoadSet(CityLayout layout) => new HashSet<Vector2Int>(layout.Roads);

        /// <summary>
        /// Direction traffic moves on this tile, or zero if it has no lane direction (a crossing, or a turning head).
        /// Left-hand traffic: lower column north, upper column south; upper row east, lower row west.
        /// </summary>
        public static Vector2Int LaneDirection(HashSet<Vector2Int> roads, Vector2Int tile)
        {
            // onColumnPair: the tile is in a column used by vertical streets. onRowPair: the same for horizontal streets.
            bool onColumnPair = IsStreetLine(tile.x), onRowPair = IsStreetLine(tile.y);
            if (!onColumnPair && !onRowPair) return Vector2Int.zero;

            bool vertical = onColumnPair && VerticalStreetThrough(roads, tile);
            bool horizontal = onRowPair && HorizontalStreetThrough(roads, tile);
            if (vertical && horizontal) return Vector2Int.zero;                     // crossing: free movement

            // A lane tile with no road in front or behind it is a turning head (the end of a dead-end street).
            // The van can turn round there.
            if (vertical)
            {
                var direction = (tile.x % StreetPitch == 0) ? Directions[0] : Directions[2];           // lower column north, upper south
                bool hasAhead = roads.Contains(tile + direction), hasBehind = roads.Contains(tile - direction);
                return hasAhead && hasBehind ? direction : Vector2Int.zero;
            }
            if (horizontal)
            {
                var direction = (tile.y % StreetPitch == 1) ? Directions[1] : Directions[3];           // upper row east, lower west
                bool hasAhead = roads.Contains(tile + direction), hasBehind = roads.Contains(tile - direction);
                return hasAhead && hasBehind ? direction : Vector2Int.zero;
            }
            return Vector2Int.zero;
        }

        /// <summary>
        /// True if a vertical street runs through this tile. A tile in a row pair is checked on the outer side,
        /// so a horizontal street that shares the tile is not taken for a vertical one.
        /// </summary>
        private static bool VerticalStreetThrough(HashSet<Vector2Int> roads, Vector2Int tile)
        {
            if (IsStreetLine(tile.y))
            {
                var outer = (tile.y % StreetPitch == 0) ? new Vector2Int(tile.x, tile.y - 1) : new Vector2Int(tile.x, tile.y + 1);
                return roads.Contains(outer);
            }
            return roads.Contains(tile + Directions[0]) || roads.Contains(tile + Directions[2]);
        }

        /// <summary>True if a horizontal street runs through this tile (outer side check, as above).</summary>
        private static bool HorizontalStreetThrough(HashSet<Vector2Int> roads, Vector2Int tile)
        {
            if (IsStreetLine(tile.x))
            {
                var outer = (tile.x % StreetPitch == 0) ? new Vector2Int(tile.x - 1, tile.y) : new Vector2Int(tile.x + 1, tile.y);
                return roads.Contains(outer);
            }
            return roads.Contains(tile + Directions[1]) || roads.Contains(tile + Directions[3]);
        }

        /// <summary>True if a step a -> b between two road tiles is legal under the lane rules.</summary>
        public static bool CanStep(HashSet<Vector2Int> roads, Vector2Int fromTile, Vector2Int toTile)
        {
            if (!roads.Contains(fromTile) || !roads.Contains(toTile)) return false;
            var step = toTile - fromTile;
            if (Mathf.Abs(step.x) + Mathf.Abs(step.y) != 1) return false;

            var fromLane = LaneDirection(roads, fromTile);
            var toLane = LaneDirection(roads, toTile);
            bool hasFromLane = fromLane != Vector2Int.zero, hasToLane = toLane != Vector2Int.zero;

            if (hasFromLane && hasToLane)
            {
                // Straight along both lanes.
                if (fromLane == step && toLane == step) return true;
                // Two lanes on the same street, in the same axis: a lane change or a head-on move. Never.
                if (IsSameAxis(fromLane, toLane)) return false;
                // Two different streets meeting at a junction: the step must not go against either lane.
                return step != -fromLane && step != -toLane;
            }

            // Leaving a lane: never U-turn against it. Turning off to the side is fine.
            if (hasFromLane && step == -fromLane) return false;
            // Entering a lane: never enter against its direction.
            if (hasToLane && step == -toLane) return false;
            return true;
        }

        /// <summary>True if both directions are along the same axis (both north-south or both east-west).</summary>
        private static bool IsSameAxis(Vector2Int first, Vector2Int second) => (first.x == 0) == (second.x == 0);

        /// <summary>Road tiles that touch a tile (8 neighbours). Empty means the tile is not next to the network.</summary>
        public static List<Vector2Int> AccessTiles(HashSet<Vector2Int> roads, Vector2Int tile)
        {
            var list = new List<Vector2Int>();
            for (int offsetX = -1; offsetX <= 1; offsetX++)
                for (int offsetZ = -1; offsetZ <= 1; offsetZ++)
                {
                    if (offsetX == 0 && offsetZ == 0) continue;
                    var neighbour = new Vector2Int(tile.x + offsetX, tile.y + offsetZ);
                    if (roads.Contains(neighbour)) list.Add(neighbour);
                }
            return list;
        }

        /// <summary>
        /// Breadth-first search over legal lane steps, starting from a spot's access tiles.
        /// Result[r] = number of legal road steps from the spot to road tile r.
        /// </summary>
        /// Breadth-first search (BFS) visits tiles in rings of growing distance, so the first time a tile is reached
        /// is by a shortest path. A "distance field" is this table of shortest distances from one start to every tile.
        public static Dictionary<Vector2Int, int> DistanceField(HashSet<Vector2Int> roads, Vector2Int spot)
        {
            // distance: steps from the spot to each tile found so far. queue: tiles waiting to be expanded, nearest first.
            var distance = new Dictionary<Vector2Int, int>();
            var queue = new Queue<Vector2Int>();
            foreach (var accessTile in AccessTiles(roads, spot))
            {
                distance[accessTile] = 0;
                queue.Enqueue(accessTile);
            }
            while (queue.Count > 0)
            {
                var tile = queue.Dequeue();
                foreach (var direction in Directions)
                {
                    var neighbour = tile + direction;
                    if (distance.ContainsKey(neighbour) || !CanStep(roads, tile, neighbour)) continue;
                    distance[neighbour] = distance[tile] + 1;
                    queue.Enqueue(neighbour);
                }
            }
            return distance;
        }

        /// <summary>
        /// Road distance in tiles from the spot that produced 'field' to another spot: legal steps to its nearest
        /// access tile, plus one step onto 'other'. Returns int.MaxValue if the spot cannot be reached.
        /// </summary>
        /// <param name="field">A distance field from DistanceField, for the starting spot.</param>
        /// <param name="other">The destination spot tile.</param>
        public static int RoadDistance(Dictionary<Vector2Int, int> field, HashSet<Vector2Int> roads, Vector2Int other)
        {
            int best = int.MaxValue;
            foreach (var accessTile in AccessTiles(roads, other))
                if (field.TryGetValue(accessTile, out int steps) && steps + 1 < best) best = steps + 1;
            return best;
        }

        /// <summary>Number of legal directed steps in the network (each one-way lane step counts once).</summary>
        public static int CountLinks(HashSet<Vector2Int> roads)
        {
            int count = 0;
            foreach (var tile in roads)
                foreach (var direction in Directions)
                    if (CanStep(roads, tile, tile + direction)) count++;
            return count;
        }

        /// <summary>
        /// Checks the network. Every road tile must be reachable from every other one (strongly connected),
        /// so a van can always get back to where it came from. Returns a one-line report.
        /// </summary>
        public static string Verify(HashSet<Vector2Int> roads)
        {
            if (roads.Count == 0) return "[RoadGraph] No road tiles.";
            var start = System.Linq.Enumerable.First(roads);

            // forward: tiles reachable from start. backward: tiles that can reach start. If both equal the tile count,
            // every tile can reach every other one through start.
            int forward = Reach(roads, start, false);
            int backward = Reach(roads, start, true);
            int links = CountLinks(roads);
            bool connected = forward == roads.Count && backward == roads.Count;
            return $"[RoadGraph] {roads.Count} tiles, {links} links, fwd {forward}/{roads.Count}, bwd {backward}/{roads.Count} " +
                   (connected ? "OK" : "NOT CONNECTED");
        }

        /// <summary>
        /// True if every road tile can reach every other one by legal steps (used by the generator).
        /// A directed graph is "strongly connected" when this holds. Checked with one forward and one backward search.
        /// </summary>
        public static bool IsStronglyConnected(HashSet<Vector2Int> roads)
        {
            if (roads.Count == 0) return false;
            var start = System.Linq.Enumerable.First(roads);
            return Reach(roads, start, false) == roads.Count && Reach(roads, start, true) == roads.Count;
        }

        /// <summary>
        /// Count of tiles reachable from start following legal steps (or backwards when reverse is true).
        /// Uses a breadth-first search. seen: tiles already reached, so none is counted twice.
        /// </summary>
        private static int Reach(HashSet<Vector2Int> roads, Vector2Int start, bool reverse)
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
                    bool legal = reverse ? CanStep(roads, neighbour, tile) : CanStep(roads, tile, neighbour);
                    if (!legal || seen.Contains(neighbour)) continue;
                    seen.Add(neighbour);
                    queue.Enqueue(neighbour);
                }
            }
            return seen.Count;
        }
    }
}
