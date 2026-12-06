using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Makes local streets one-directional, while avenues keep their lane rules (RoadGraph.CanStep).
    ///   - "Core" tiles are avenues and crossings. Their lane rules are unchanged.
    ///   - "Local" tiles are the one-tile streets inside the blocks.
    /// Every local street edge gets one direction. The method is a depth-first search that orients each edge in the
    /// direction it is first examined (the standard way to make a 2-edge-connected graph strongly connected). The
    /// core is treated as one node, because avenues are already strongly connected by their lanes.
    /// Dead-end spurs are bridges: they cannot be one-way without a turning area, so they stay two-way for now
    /// (see HANDOFF, open decision on dead ends).
    /// </summary>
    public static class OneWayRules
    {
        /// <summary>Counts reported after Build, used to check the one-way pass did what was expected.</summary>
        public struct Stats
        {
            public int OneWayEdges;   // local street links with one direction
            public int TwoWayEdges;   // spur links kept two-way (bridges)
            public int Conflicts;     // one-way link whose direction the lane rules forbid (should be 0)
            public int Unreached;     // local tiles not attached to the core (should be 0)
        }

        // The four grid steps, in the order north, east, south, west.
        private static readonly Vector2Int[] Directions =
        {
            new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0)
        };

        /// <summary>One street link between two neighbouring road tiles, where at least one tile is local.</summary>
        private struct Edge
        {
            public Vector2Int TileA, TileB;   // the two tiles this link joins
            public int LocalA, LocalB;   // index of local tile, or -1 for a core tile
        }

        // true: local streets are two-way (the settled rule). false: the depth-first one-way pass.
        public const bool LocalStreetsTwoWay = true;

        /// <summary>True if the tile is on an avenue line or a crossing (a "core" tile), false for a local street tile.</summary>
        public static bool IsCore(Vector2Int tile) => RoadGraph.IsStreetLine(tile.x) || RoadGraph.IsStreetLine(tile.y);

        /// <summary>
        /// Returns every legal directed step (from tile, to tile) for the road tiles, with local streets one-way
        /// unless LocalStreetsTwoWay is true. Called when the road graph is built.
        /// </summary>
        /// <param name="roads">All road tiles of the city.</param>
        /// <param name="stats">Filled with counts of one-way, two-way, conflicting and unreached links.</param>
        public static HashSet<(Vector2Int, Vector2Int)> Build(HashSet<Vector2Int> roads, out Stats stats)
        {
            stats = default;
            var allowed = new HashSet<(Vector2Int, Vector2Int)>();

            // Stable order, so the same layout always gets the same directions.
            var tiles = new List<Vector2Int>(roads);
            tiles.Sort((first, second) => first.x != second.x ? first.x.CompareTo(second.x) : first.y.CompareTo(second.y));

            // Core: lane rules as before.
            foreach (var tile in tiles)
            {
                if (!IsCore(tile)) continue;
                foreach (var direction in Directions)
                {
                    var neighbour = tile + direction;
                    if (roads.Contains(neighbour) && IsCore(neighbour) && RoadGraph.CanStep(roads, tile, neighbour)) allowed.Add((tile, neighbour));
                }
            }

            // Local nodes and edges.
            // localIndex: maps a local tile to its node number. localTiles: the reverse (node number to tile).
            var localIndex = new Dictionary<Vector2Int, int>();
            var localTiles = new List<Vector2Int>();
            foreach (var tile in tiles)
            {
                if (IsCore(tile)) continue;
                localIndex[tile] = localTiles.Count;
                localTiles.Add(tile);
            }

            // edges: every link touching a local tile. adjacency[node]: the edge numbers that touch that node.
            // rootEdges: links from a local tile to the core, where the search starts.
            var edges = new List<Edge>();
            var adjacency = new List<int>[localTiles.Count];
            for (int node = 0; node < adjacency.Length; node++) adjacency[node] = new List<int>();
            var rootEdges = new List<int>();

            foreach (var tile in localTiles)
            {
                foreach (var direction in Directions)
                {
                    var neighbour = tile + direction;
                    if (!roads.Contains(neighbour)) continue;
                    bool neighbourIsCore = IsCore(neighbour);
                    if (!neighbourIsCore && string.CompareOrdinal(Key(tile), Key(neighbour)) > 0) continue; // count local-local once

                    if (!RoadGraph.CanStep(roads, tile, neighbour) && !RoadGraph.CanStep(roads, neighbour, tile)) continue;

                    int indexA = localIndex[tile];
                    int indexB = neighbourIsCore ? -1 : localIndex[neighbour];
                    int edgeId = edges.Count;
                    edges.Add(new Edge { TileA = tile, TileB = neighbour, LocalA = indexA, LocalB = indexB });
                    adjacency[indexA].Add(edgeId);
                    if (indexB >= 0) adjacency[indexB].Add(edgeId);
                    else rootEdges.Add(edgeId);
                }
            }

            // Depth-first search. discoveryTime/lowLink as in Tarjan; the core is the root with discoveryTime 0.
            //   discoveryTime[node]: the order in which the search first reached the node (-1 = not reached yet).
            //   lowLink[node]: the earliest discovery time reachable from this node's part of the search tree using
            //     at most one back link. If a child's lowLink is later than its parent's discoveryTime, the link
            //     between them is a bridge (Tarjan's bridge-finding method).
            //   bridge: a link whose removal would cut the network in two (for example a dead-end spur).
            //   examined: links already given a direction. edgeFrom/edgeTo: the direction chosen for each link.
            var discoveryTime = new int[localTiles.Count];
            var lowLink = new int[localTiles.Count];
            for (int node = 0; node < discoveryTime.Length; node++) discoveryTime[node] = -1;
            var examined = new bool[edges.Count];
            var bridge = new bool[edges.Count];
            var edgeFrom = new Vector2Int[edges.Count];
            var edgeTo = new Vector2Int[edges.Count];
            int time = 1;

            // Records the direction of a link: traffic may go from fromTile to toTile.
            void Orient(int edgeIndex, Vector2Int fromTile, Vector2Int toTile)
            {
                edgeFrom[edgeIndex] = fromTile;
                edgeTo[edgeIndex] = toTile;
            }

            // Depth-first visit: give the node a discovery time, orient each unexamined link away from it,
            // recurse into new nodes, then update lowLink to find bridges. parentEdge is the link used to arrive.
            void Visit(int node, int parentEdge)
            {
                discoveryTime[node] = lowLink[node] = time++;
                foreach (int edgeIndex in adjacency[node])
                {
                    if (examined[edgeIndex]) continue;
                    examined[edgeIndex] = true;
                    var edge = edges[edgeIndex];
                    // The far end: another local tile, or the core tile (other == -1).
                    int other = edge.LocalA == node ? edge.LocalB : edge.LocalA;
                    Vector2Int farTile = edge.LocalA == node ? edge.TileB : edge.TileA;
                    Orient(edgeIndex, localTiles[node], farTile);
                    if (other == -1)
                    {
                        lowLink[node] = Mathf.Min(lowLink[node], 0);
                    }
                    else if (discoveryTime[other] == -1)
                    {
                        Visit(other, edgeIndex);
                        lowLink[node] = Mathf.Min(lowLink[node], lowLink[other]);
                        if (lowLink[other] > discoveryTime[node]) bridge[edgeIndex] = true;
                    }
                    else
                    {
                        lowLink[node] = Mathf.Min(lowLink[node], discoveryTime[other]);
                    }
                }
            }

            // Start from the core: each core-to-local link is examined from the core side.
            foreach (int edgeIndex in rootEdges)
            {
                if (examined[edgeIndex]) continue;
                examined[edgeIndex] = true;
                var edge = edges[edgeIndex];
                int node = edge.LocalA >= 0 ? edge.LocalA : edge.LocalB;
                Vector2Int coreTile = edge.LocalA >= 0 ? edge.TileB : edge.TileA;
                Orient(edgeIndex, coreTile, localTiles[node]);
                if (discoveryTime[node] == -1)
                {
                    Visit(node, edgeIndex);
                    if (lowLink[node] > 0) bridge[edgeIndex] = true;
                }
            }

            // Anything left is not attached to the core. Orient it anyway, so it at least has a direction.
            for (int node = 0; node < localTiles.Count; node++)
            {
                if (discoveryTime[node] != -1) continue;
                stats.Unreached++;
                Visit(node, -1);
            }

            // Write the result.
            for (int edgeIndex = 0; edgeIndex < edges.Count; edgeIndex++)
            {
                if (!examined[edgeIndex]) continue;
                if (bridge[edgeIndex] || LocalStreetsTwoWay)
                {
                    stats.TwoWayEdges++;
                    if (RoadGraph.CanStep(roads, edgeFrom[edgeIndex], edgeTo[edgeIndex])) allowed.Add((edgeFrom[edgeIndex], edgeTo[edgeIndex]));
                    if (RoadGraph.CanStep(roads, edgeTo[edgeIndex], edgeFrom[edgeIndex])) allowed.Add((edgeTo[edgeIndex], edgeFrom[edgeIndex]));
                }
                else
                {
                    stats.OneWayEdges++;
                    if (RoadGraph.CanStep(roads, edgeFrom[edgeIndex], edgeTo[edgeIndex])) allowed.Add((edgeFrom[edgeIndex], edgeTo[edgeIndex]));
                    else stats.Conflicts++;
                }
            }

            return allowed;
        }

        // A sortable text key for a tile, used so each local-to-local link is counted once.
        private static string Key(Vector2Int tile) => $"{tile.x:D5},{tile.y:D5}";
    }
}
