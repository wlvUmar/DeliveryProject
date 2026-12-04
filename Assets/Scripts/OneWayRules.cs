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
        public struct Stats
        {
            public int OneWayEdges;   // local street links with one direction
            public int TwoWayEdges;   // spur links kept two-way (bridges)
            public int Conflicts;     // one-way link whose direction the lane rules forbid (should be 0)
            public int Unreached;     // local tiles not attached to the core (should be 0)
        }

        private static readonly Vector2Int[] Dirs =
        {
            new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0)
        };

        private struct Edge
        {
            public Vector2Int TileA, TileB;
            public int LocalA, LocalB;   // index of local tile, or -1 for a core tile
        }

        // true: local streets are two-way (the settled rule). false: the depth-first one-way pass.
        public const bool LocalStreetsTwoWay = true;

        public static bool IsCore(Vector2Int t) => RoadGraph.IsStreetLine(t.x) || RoadGraph.IsStreetLine(t.y);

        /// <summary>Returns every legal directed step for the road tiles, with local streets one-way.</summary>
        public static HashSet<(Vector2Int, Vector2Int)> Build(HashSet<Vector2Int> roads, out Stats stats)
        {
            stats = default;
            var allowed = new HashSet<(Vector2Int, Vector2Int)>();

            // Stable order, so the same layout always gets the same directions.
            var tiles = new List<Vector2Int>(roads);
            tiles.Sort((p, q) => p.x != q.x ? p.x.CompareTo(q.x) : p.y.CompareTo(q.y));

            // Core: lane rules as before.
            foreach (var a in tiles)
            {
                if (!IsCore(a)) continue;
                foreach (var d in Dirs)
                {
                    var b = a + d;
                    if (roads.Contains(b) && IsCore(b) && RoadGraph.CanStep(roads, a, b)) allowed.Add((a, b));
                }
            }

            // Local nodes and edges.
            var localIndex = new Dictionary<Vector2Int, int>();
            var localTiles = new List<Vector2Int>();
            foreach (var t in tiles)
            {
                if (IsCore(t)) continue;
                localIndex[t] = localTiles.Count;
                localTiles.Add(t);
            }

            var edges = new List<Edge>();
            var adj = new List<int>[localTiles.Count];
            for (int i = 0; i < adj.Length; i++) adj[i] = new List<int>();
            var rootEdges = new List<int>();

            foreach (var t in localTiles)
            {
                foreach (var d in Dirs)
                {
                    var n = t + d;
                    if (!roads.Contains(n)) continue;
                    bool nCore = IsCore(n);
                    if (!nCore && string.CompareOrdinal(Key(t), Key(n)) > 0) continue; // count local-local once

                    if (!RoadGraph.CanStep(roads, t, n) && !RoadGraph.CanStep(roads, n, t)) continue;

                    int a = localIndex[t];
                    int b = nCore ? -1 : localIndex[n];
                    int id = edges.Count;
                    edges.Add(new Edge { TileA = t, TileB = n, LocalA = a, LocalB = b });
                    adj[a].Add(id);
                    if (b >= 0) adj[b].Add(id);
                    else rootEdges.Add(id);
                }
            }

            // Depth-first search. disc/low as in Tarjan; the core is the root with disc 0.
            var disc = new int[localTiles.Count];
            var low = new int[localTiles.Count];
            for (int i = 0; i < disc.Length; i++) disc[i] = -1;
            var examined = new bool[edges.Count];
            var bridge = new bool[edges.Count];
            var from = new Vector2Int[edges.Count];
            var to = new Vector2Int[edges.Count];
            int time = 1;

            void Orient(int e, Vector2Int f, Vector2Int t)
            {
                from[e] = f;
                to[e] = t;
            }

            void Visit(int u, int parentEdge)
            {
                disc[u] = low[u] = time++;
                foreach (int e in adj[u])
                {
                    if (examined[e]) continue;
                    examined[e] = true;
                    var E = edges[e];
                    // The far end: another local tile, or the core tile (other == -1).
                    int other = E.LocalA == u ? E.LocalB : E.LocalA;
                    Vector2Int farTile = E.LocalA == u ? E.TileB : E.TileA;
                    Orient(e, localTiles[u], farTile);
                    if (other == -1)
                    {
                        low[u] = Mathf.Min(low[u], 0);
                    }
                    else if (disc[other] == -1)
                    {
                        Visit(other, e);
                        low[u] = Mathf.Min(low[u], low[other]);
                        if (low[other] > disc[u]) bridge[e] = true;
                    }
                    else
                    {
                        low[u] = Mathf.Min(low[u], disc[other]);
                    }
                }
            }

            // Start from the core: each core-to-local link is examined from the core side.
            foreach (int e in rootEdges)
            {
                if (examined[e]) continue;
                examined[e] = true;
                var E = edges[e];
                int u = E.LocalA >= 0 ? E.LocalA : E.LocalB;
                Vector2Int coreTile = E.LocalA >= 0 ? E.TileB : E.TileA;
                Orient(e, coreTile, localTiles[u]);
                if (disc[u] == -1)
                {
                    Visit(u, e);
                    if (low[u] > 0) bridge[e] = true;
                }
            }

            // Anything left is not attached to the core. Orient it anyway, so it at least has a direction.
            for (int u = 0; u < localTiles.Count; u++)
            {
                if (disc[u] != -1) continue;
                stats.Unreached++;
                Visit(u, -1);
            }

            // Write the result.
            for (int e = 0; e < edges.Count; e++)
            {
                if (!examined[e]) continue;
                if (bridge[e] || LocalStreetsTwoWay)
                {
                    stats.TwoWayEdges++;
                    if (RoadGraph.CanStep(roads, from[e], to[e])) allowed.Add((from[e], to[e]));
                    if (RoadGraph.CanStep(roads, to[e], from[e])) allowed.Add((to[e], from[e]));
                }
                else
                {
                    stats.OneWayEdges++;
                    if (RoadGraph.CanStep(roads, from[e], to[e])) allowed.Add((from[e], to[e]));
                    else stats.Conflicts++;
                }
            }

            return allowed;
        }

        private static string Key(Vector2Int v) => $"{v.x:D5},{v.y:D5}";
    }
}
