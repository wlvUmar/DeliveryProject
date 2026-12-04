using System.Collections.Generic;
using System.IO;
using DeliveryRouting;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// City generator.
///   Delivery > Stage 1 - Build Roads (seed 2026)        roads only, reproducible layout
///   Delivery > Stage 1 - Build Roads (next random seed) new roads, for testing the algorithm
///   Delivery > Stage 2 - Add Houses (scene seed)        sidewalks and houses on the open scene's roads
///
/// Scale: 1 tile = one road tile. Rough real-world mapping: 1 tile is about 8 m. A local street is 2 tiles wide
/// (one lane each way) and an avenue is 2 tiles wide too (also one lane each way, but a wider road in the model).
///
/// Stage 1 layout (tile indices 0..46), as changed on 2026-11-21 (Docs\13 R2.2):
///   - Streets: 2 tiles wide, one lane each way, on lattice lines where x (or z) % 9 is 0 or 1 (RoadGraph.StreetPitch).
///     Each lattice edge is a full street, a street that stops early (a dead end), or missing (seeded).
///     Layouts are retried until every road can be reached both ways.
///     Each local street runs from one avenue to the next, with a seeded chance to be left out, or to stop
///     early as a dead end. Every local street starts on an avenue, so the network stays connected.
///   - Each road tile gets the Kenney piece that matches its open sides, rotated so the openings line up.
///
/// Stage 2 layout:
///   - Sidewalks: every non-road tile next to a road (including diagonal neighbours) gets a flat sidewalk tile.
///   - Lots: 2 x 2 tiles at least 2 tiles away from any road, so the house front has a sidewalk and a yard.
///     Each lot gets one house (seeded chance and model), facing the nearest road.
///
/// Piece defaults (checked in Delivery > Calibrate Road Kit, north = +Z, east = +X):
///   straight opens E+W, bend opens N+E, T-junction opens E+W+N, crossroad opens all, end opens W.
/// </summary>
public static class CityGenerator
{
    public const int Size = 47;          // tile indices 0..46
    private const float HouseChance = 0.9f;
    private const float LotFootprint = 1.8f; // building footprint in tiles (a 2 x 2 lot with a little margin)
    private const float DowntownRadius = 9f; // tiles from the town centre
    private const float MidRadius = 18f;
    private const float TreeChance = 0.85f;  // chance that an unbuilt, non-road, non-sidewalk tile gets a tree
    private const float TreeFootprint = 0.9f; // tree width in tiles, varied +-20% per tree
    private const string ScenePath = "Assets/Scenes/DeliveryDemo.unity";
    private const string SeedPref = "Delivery.LastSeed";

    // Directions as tile offsets: 0 = N (+Z), 1 = E (+X), 2 = S (-Z), 3 = W (-X).
    private static readonly Vector2Int[] Dirs =
    {
        new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0)
    };

    // Piece kinds with the set of directions they open to by default.
    private static readonly (string model, int[] openings)[] Pieces =
    {
        ("road-straight", new[] { 1, 3 }),
        ("road-bend", new[] { 0, 1 }),
        ("road-intersection", new[] { 0, 1, 3 }),
        ("road-end", new[] { 3 }),
    };

    private static Dictionary<string, string> _models;

    [MenuItem("Delivery/Stage 1 - Build Roads (seed 2026)")]
    public static void BuildFixedSeed() => Build(2026);

    [MenuItem("Delivery/Stage 1 - Build Roads (next random seed)")]
    public static void BuildNextSeed()
    {
        int next = EditorPrefs.GetInt(SeedPref, 2026) + 1;
        Build(next);
    }

    private static void Build(int seed)
    {
        EditorPrefs.SetInt(SeedPref, seed);
        IndexModels();
        foreach (var req in new[] { "road-straight", "road-bend", "road-intersection", "road-crossroad", "road-end" })
        {
            if (!_models.ContainsKey(req))
            {
                Debug.LogError($"[CityGenerator] Missing model '{req}' under Assets/Art.");
                return;
            }
        }

        bool[,] roads = GenerateRoads(Size, seed);
        if (!IsConnected(roads, Size))
            Debug.LogWarning("[CityGenerator] Road network is NOT connected; check the generator.");

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        float tile = MeasureWidth("road-straight");
        float size = Size * tile;
        Vector3 centre = new Vector3((Size - 1) * tile / 2f, 0, (Size - 1) * tile / 2f);

        var city = new GameObject("DeliveryCity");
        var layout = city.AddComponent<CityLayout>();
        layout.Seed = seed;
        layout.Size = Size;
        layout.Tile = tile;
        layout.DeadEndTiles.Clear();
        layout.DeadEndBack.Clear();
        foreach (var c in _deadEndCaps)
        {
            layout.DeadEndTiles.Add(c.tile);
            layout.DeadEndBack.Add(c.back);
        }

        var roadRoot = new GameObject("Roads").transform;
        roadRoot.SetParent(city.transform);

        // Dead-end tiles get the round turning head (road-end-round), open towards the street. Without it the
        // two-tile end would use the curved bend piece, which looks like a normal corner.
        var caps = new Dictionary<Vector2Int, int>();
        foreach (var (capTile, capBack) in _deadEndCaps) caps[capTile] = capBack;
        var flats = new Dictionary<Vector2Int, int>();
        foreach (var (flatTile, flatBack) in _deadEndFlat) flats[flatTile] = flatBack;
        bool haveRoundEnd = _models.ContainsKey("road-end-round");

        int count = 0;
        for (int x = 0; x < Size; x++)
        {
            for (int z = 0; z < Size; z++)
            {
                if (!roads[x, z]) continue;
                if (haveRoundEnd && caps.TryGetValue(new Vector2Int(x, z), out int back))
                {
                    var capGo = Place("road-end-round", new Vector3(x * tile, 0, z * tile), YawOpening(3, back), roadRoot);
                    capGo.name = $"Road_{x}_{z}";
                    layout.Roads.Add(new Vector2Int(x, z));
                    count++;
                    continue;
                }
                if (flats.TryGetValue(new Vector2Int(x, z), out int flatBack))
                {
                    var flatGo = Place("road-end", new Vector3(x * tile, 0, z * tile), YawOpening(3, flatBack), roadRoot);
                    flatGo.name = $"Road_{x}_{z}";
                    layout.Roads.Add(new Vector2Int(x, z));
                    count++;
                    continue;
                }
                var mask = OpeningsOf(roads, x, z);
                var piece = PickPiece(mask);
                if (piece == null) continue;
                var go = Place(piece.Value.model, new Vector3(x * tile, 0, z * tile), piece.Value.yaw, roadRoot);
                go.name = $"Road_{x}_{z}";
                layout.Roads.Add(new Vector2Int(x, z));
                count++;
            }
        }

        // Ground
        var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.name = "Ground";
        ground.transform.SetParent(city.transform);
        ground.transform.localScale = new Vector3(size * 1.5f / 10f, 1, size * 1.5f / 10f);
        ground.transform.position = new Vector3((Size - 1) * tile / 2f, -0.02f, (Size - 1) * tile / 2f);
        ground.GetComponent<Renderer>().sharedMaterial = MakeMaterial("Ground", new Color(0.35f, 0.5f, 0.3f));
        Object.DestroyImmediate(ground.GetComponent<Collider>());

        // Remove the default camera and build four fixed angles.
        foreach (var existing in Object.FindObjectsOfType<Camera>())
            Object.DestroyImmediate(existing.gameObject);

        var cams = new List<Camera>
        {
            MakeCamera("Cam 1 Overview", centre + new Vector3(0, size * 0.9f, -size * 0.75f), centre, 50f, false, 0),
            MakeCamera("Cam 2 Top-down", centre + new Vector3(0, size * 1.2f, 0), centre, 50f, true, size * 0.55f),
            MakeCamera("Cam 3 Street", new Vector3(6 * tile, 2.2f, 3 * tile), new Vector3(6 * tile, 1f, 10 * tile), 60f, false, 0),
            MakeCamera("Cam 4 Corner", new Vector3(-tile * 2.5f, size * 0.45f, -tile * 2.5f), centre, 45f, false, 0),
        };
        cams[0].enabled = true;               // the overview is active when the scene opens
        cams[0].gameObject.tag = "MainCamera";
        var switcher = city.AddComponent<CameraSwitcher>();
        switcher.Cameras = cams;

        Debug.Log(RoadGraph.Verify(new HashSet<Vector2Int>(layout.Roads)));
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log($"[CityGenerator] Stage 1 roads built: seed {seed}, {count} road tiles, saved {ScenePath}.");
    }

    // ----- stage 1: roads -----

    // ----- stage 1: roads (lattice of street pairs, see Docs\02) -----

    /// <summary>
    /// Lattice nodes sit at multiples of RoadGraph.StreetPitch. Each lattice edge (between two neighbouring nodes)
    /// becomes a full street, a street that stops early (a dead end), or nothing.
    /// </summary>
    private const float FullStreetChance = 0.7f;      // share of lattice edges that are full streets
    private const float DeadEndStreetChance = 0.15f;  // share that are streets stopping early (the rest are missing)
    private const int MinDeadEndLength = 3;           // tiles a dead-end street runs from its node, shortest
    private const int MaxDeadEndLength = 7;           // longest

    // Dead-end tiles of the streets made by GenerateRoads. _deadEndCaps: the round turning head (one per dead end).
    // _deadEndFlat: the partner tile, which gets the flat road-end piece. Back is the direction (0 N, 1 E, 2 S, 3 W)
    // from the tile back to the street.
    private static readonly List<(Vector2Int tile, int back)> _deadEndCaps = new List<(Vector2Int tile, int back)>();
    private static readonly List<(Vector2Int tile, int back)> _deadEndFlat = new List<(Vector2Int tile, int back)>();

    /// <summary>
    /// Generates the road mask: streets on the lattice of pairs, with some lattice edges missing and some streets
    /// stopped early. Tries seeded layouts until one is strongly connected (every road reachable both ways).
    /// </summary>
    public static bool[,] GenerateRoads(int size, int seed)
    {
        var rng = new System.Random(seed);
        HashSet<Vector2Int> chosen = null;
        var chosenCaps = new List<(Vector2Int tile, int back)>();
        var chosenFlat = new List<(Vector2Int tile, int back)>();
        HashSet<Vector2Int> last = null;
        var lastCaps = new List<(Vector2Int tile, int back)>();
        var lastFlat = new List<(Vector2Int tile, int back)>();

        for (int attempt = 0; attempt < 200 && chosen == null; attempt++)
        {
            var caps = new List<(Vector2Int tile, int back)>();
            var flat = new List<(Vector2Int tile, int back)>();
            var set = LargestPiece(BuildLattice(size, rng, caps, flat));
            last = set;
            lastCaps = caps;
            lastFlat = flat;
            if (!RoadGraph.IsStronglyConnected(set)) continue;
            chosen = set;
            chosenCaps = caps;
            chosenFlat = flat;
        }

        if (chosen == null)
        {
            Debug.LogWarning("[CityGenerator] No strongly connected road layout in 200 tries; using the last one.");
            chosen = last;
            chosenCaps = lastCaps;
            chosenFlat = lastFlat;
        }

        _deadEndCaps.Clear();
        foreach (var c in chosenCaps) if (chosen.Contains(c.tile)) _deadEndCaps.Add(c);
        _deadEndFlat.Clear();
        foreach (var f in chosenFlat) if (chosen.Contains(f.tile)) _deadEndFlat.Add(f);

        var roads = new bool[size, size];
        foreach (var p in chosen) roads[p.x, p.y] = true;
        return roads;
    }

    /// <summary>One random layout on the lattice: every lattice edge is kept, stopped early, or left out.</summary>
    private static HashSet<Vector2Int> BuildLattice(int size, System.Random rng,
                                                    List<(Vector2Int tile, int back)> caps,
                                                    List<(Vector2Int tile, int back)> flat)
    {
        int step = RoadGraph.StreetPitch;
        int n = (size - 2) / step + 1;   // nodes per side: coordinates 0, step, 2 step, ... with room for the 2-tile pair
        var set = new HashSet<Vector2Int>();
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                if (i + 1 < n) AddLatticeEdge(set, rng, caps, flat, size, i * step, j * step, true);
                if (j + 1 < n) AddLatticeEdge(set, rng, caps, flat, size, i * step, j * step, false);
            }
        return set;
    }

    /// <summary>
    /// Adds the street on one lattice edge that leaves the node at (x, y): east if horizontal, north otherwise.
    /// A full street runs node to node. A dead end runs 3 to 7 tiles from one of its nodes and stops there.
    /// </summary>
    private static void AddLatticeEdge(HashSet<Vector2Int> set, System.Random rng,
                                       List<(Vector2Int tile, int back)> caps,
                                       List<(Vector2Int tile, int back)> flat,
                                       int size, int x, int y, bool horizontal)
    {
        int step = RoadGraph.StreetPitch;
        double r = rng.NextDouble();
        if (r > FullStreetChance + DeadEndStreetChance) return;   // missing edge
        bool dead = r >= FullStreetChance;

        // Along the edge, the street covers [from, to] (tiles, including the node region at both ends).
        int startAlong = horizontal ? x : y;
        int endAlong = startAlong + step + 1;                    // the far node's region is at +step, +step+1
        int from = startAlong, to = endAlong;
        int back = 0;
        if (dead)
        {
            int reach = rng.Next(MinDeadEndLength, MaxDeadEndLength + 1);
            if (rng.NextDouble() < 0.5)
            {
                // Stops reach tiles after the start node. The street behind it points back to the start (west or south).
                to = startAlong + reach;
                back = horizontal ? 3 : 2;
            }
            else
            {
                // Stops reach tiles before the far node. The street behind it points back to the far node (east or north).
                from = endAlong - reach;
                back = horizontal ? 1 : 0;
            }
        }

        // Dead ends with the flat and round tiles: the dead end's far row (or column) is the one with the round head.
        for (int along = from; along <= to; along++)
        {
            for (int w = 0; w < 2; w++)
            {
                int across = (horizontal ? y : x) + w;
                var tile = horizontal ? new Vector2Int(along, across) : new Vector2Int(across, along);
                if (tile.x < 0 || tile.y < 0 || tile.x >= size || tile.y >= size) continue;
                set.Add(tile);
            }
        }

        // Node regions at both ends (2 x 2), so a street meets its node even when the street itself is short.
        for (int w = 0; w < 2; w++)
            for (int v = 0; v < 2; v++)
            {
                AddIfInside(set, x + w, y + v, size);
                AddIfInside(set, horizontal ? x + step + w : x + w, horizontal ? y + v : y + step + v, size);
            }

        if (dead)
        {
            int end = (back == 3 || back == 2) ? to : from;   // the far end of the street, where the head is
            for (int w = 0; w < 2; w++)
            {
                var tile = horizontal ? new Vector2Int(end, (y + w)) : new Vector2Int((x + w), end);
                if (tile.x >= size || tile.y >= size) continue;
                if (w == 0) caps.Add((tile, back));
                else flat.Add((tile, back));
            }
        }
    }

    private static void AddIfInside(HashSet<Vector2Int> set, int x, int y, int size)
    {
        if (x >= 0 && y >= 0 && x < size && y < size) set.Add(new Vector2Int(x, y));
    }

    /// <summary>The largest group of road tiles that touch each other (4-way). Other pieces are dropped.</summary>
    private static HashSet<Vector2Int> LargestPiece(HashSet<Vector2Int> set)
    {
        var best = new HashSet<Vector2Int>();
        var seen = new HashSet<Vector2Int>();
        foreach (var start in set)
        {
            if (seen.Contains(start)) continue;
            var piece = new HashSet<Vector2Int> { start };
            var stack = new Stack<Vector2Int>();
            stack.Push(start);
            seen.Add(start);
            while (stack.Count > 0)
            {
                var p = stack.Pop();
                foreach (var d in Dirs)
                {
                    var q = p + d;
                    if (!set.Contains(q) || seen.Contains(q)) continue;
                    seen.Add(q);
                    piece.Add(q);
                    stack.Push(q);
                }
            }
            if (piece.Count > best.Count) best = piece;
        }
        return best;
    }

    private static bool IsConnected(bool[,] roads, int size)
    {
        int total = 0, startX = -1, startZ = -1;
        for (int x = 0; x < size; x++)
            for (int z = 0; z < size; z++)
                if (roads[x, z]) { total++; if (startX < 0) { startX = x; startZ = z; } }
        if (total == 0) return false;

        var seen = new bool[size, size];
        var queue = new Queue<Vector2Int>();
        queue.Enqueue(new Vector2Int(startX, startZ));
        seen[startX, startZ] = true;
        int reached = 0;
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            reached++;
            foreach (var d in Dirs)
            {
                int nx = p.x + d.x, nz = p.y + d.y;
                if (nx < 0 || nz < 0 || nx >= size || nz >= size) continue;
                if (!roads[nx, nz] || seen[nx, nz]) continue;
                seen[nx, nz] = true;
                queue.Enqueue(new Vector2Int(nx, nz));
            }
        }
        return reached == total;
    }

    /// <summary>Which of the four sides of a road tile connect to a neighbouring road tile.</summary>
    private static bool[] OpeningsOf(bool[,] roads, int x, int z)
    {
        var open = new bool[4];
        for (int i = 0; i < 4; i++)
        {
            int nx = x + Dirs[i].x, nz = z + Dirs[i].y;
            open[i] = nx >= 0 && nz >= 0 && nx < Size && nz < Size && roads[nx, nz];
        }
        return open;
    }

    /// <summary>Finds the piece and yaw whose openings match the connection mask exactly.</summary>
    private static (string model, float yaw)? PickPiece(bool[] mask)
    {
        int count = 0;
        foreach (var m in mask) if (m) count++;
        if (count == 4) return ("road-crossroad", 0f);
        if (count == 0) return null;

        foreach (var (model, openings) in Pieces)
        {
            if (openings.Length != count) continue;
            for (int yaw = 0; yaw < 360; yaw += 90)
            {
                bool match = true;
                var rotated = new bool[4];
                foreach (int o in openings) rotated[Rotate(o, yaw)] = true;
                for (int i = 0; i < 4; i++)
                    if (rotated[i] != mask[i]) { match = false; break; }
                if (match) return (model, yaw);
            }
        }
        return null;
    }

    /// <summary>The yaw that turns a piece whose opening is 'defaultDir' so the opening faces 'target'.</summary>
    private static float YawOpening(int defaultDir, int target)
    {
        for (int yaw = 0; yaw < 360; yaw += 90)
            if (Rotate(defaultDir, yaw) == target) return yaw;
        return 0f;
    }

    /// <summary>Direction index after rotating by yaw degrees around the Y axis (multiples of 90).</summary>
    private static int Rotate(int dir, int yaw)
    {
        Vector3 v = Quaternion.Euler(0, yaw, 0) * new Vector3(Dirs[dir].x, 0, Dirs[dir].y);
        var t = new Vector2Int(Mathf.RoundToInt(v.x), Mathf.RoundToInt(v.z));
        for (int i = 0; i < 4; i++) if (Dirs[i] == t) return i;
        return dir;
    }

    // ----- stage 2: sidewalks and houses -----

    [MenuItem("Delivery/Stage 2 - Add Houses (scene seed)")]
    public static void AddHouses()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        var city = GameObject.Find("DeliveryCity");
        if (city == null)
        {
            Debug.LogError("[CityGenerator] No DeliveryCity in the scene. Run Stage 1 first.");
            return;
        }
        var layout = city.GetComponent<CityLayout>();
        IndexModels();

        if (!_models.ContainsKey("tile-low"))
        {
            Debug.LogError("[CityGenerator] Missing sidewalk model 'tile-low' under Assets/Art.");
            return;
        }
        // Model pools by building type. Suburban houses: Kenney suburban kit. Commercial and skyscrapers: Kenney commercial kit.
        var houseModels = PoolOf(name => name.StartsWith("building-type-"));
        var commercialModels = PoolOf(name => name.StartsWith("building-") && name.Length == 10 && char.IsLetter(name[9]));
        var skyscraperModels = PoolOf(name => name.StartsWith("building-skyscraper-"));
        if (houseModels.Count == 0 || commercialModels.Count == 0 || skyscraperModels.Count == 0)
        {
            Debug.LogError($"[CityGenerator] Missing model pools: houses {houseModels.Count}, commercial {commercialModels.Count}, skyscrapers {skyscraperModels.Count}.");
            return;
        }

        // Rebuilding replaces the previous sidewalks and houses.
        foreach (var old in new[] { "Sidewalks", "Houses", "Trees" })
        {
            var t = city.transform.Find(old);
            if (t != null) Object.DestroyImmediate(t.gameObject);
        }
        var sidewalkRoot = new GameObject("Sidewalks").transform;
        sidewalkRoot.SetParent(city.transform);
        var houseRoot = new GameObject("Houses").transform;
        houseRoot.SetParent(city.transform);
        layout.Houses.Clear();

        float tile = layout.Tile;
        var roadSet = new HashSet<Vector2Int>(layout.Roads);

        // Sidewalks: every free tile that touches a road, including diagonally.
        int walks = 0;
        for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++)
            {
                var p = new Vector2Int(x, z);
                if (roadSet.Contains(p) || !NearRoad(roadSet, x, z)) continue;
                var go = Place("tile-low", new Vector3(x * tile, 0, z * tile), 0f, sidewalkRoot);
                go.name = $"Walk_{x}_{z}";
                walks++;
            }

        // Houses: 2 x 2 lots, all four tiles at least 2 tiles from any road (sidewalk and yard in front).
        var rng = new System.Random(layout.Seed + 1000); // separate random stream from the roads
        var used = new bool[Size, Size];
        // Warehouses (Stage 1b) keep their 2 x 2 lots: no house or tree goes there.
        foreach (var lot in layout.WarehouseLots)
            for (int dx = 0; dx < 2; dx++)
                for (int dz = 0; dz < 2; dz++)
                    if (lot.x + dx < Size && lot.y + dz < Size) used[lot.x + dx, lot.y + dz] = true;
        int houses = 0;
        for (int x = 0; x < Size - 1; x++)
            for (int z = 0; z < Size - 1; z++)
            {
                bool free = true;
                for (int dx = 0; dx < 2 && free; dx++)
                    for (int dz = 0; dz < 2 && free; dz++)
                    {
                        int qx = x + dx, qz = z + dz;
                        if (used[qx, qz] || roadSet.Contains(new Vector2Int(qx, qz)) || NearRoad(roadSet, qx, qz))
                            free = false;
                    }
                if (!free) continue;
                if (rng.NextDouble() > HouseChance) continue;

                int facing = FacingRoad(roadSet, x, z);
                if (facing < 0) continue;

                for (int dx = 0; dx < 2; dx++)
                    for (int dz = 0; dz < 2; dz++)
                        used[x + dx, z + dz] = true;

                float dx0 = x + 0.5f - Size / 2f, dz0 = z + 0.5f - Size / 2f;
                float dist = Mathf.Sqrt(dx0 * dx0 + dz0 * dz0);
                string model = PickBuilding(rng, dist, houseModels, commercialModels, skyscraperModels);
                var centre = new Vector3((x + 0.5f) * tile, 0, (z + 0.5f) * tile); // centre of the 2 x 2 lot
                var go = PlaceFitted(model, centre, YawFacing(facing), houseRoot, tile, LotFootprint);
                go.name = $"House_{x}_{z}";
                layout.Houses.Add(new Vector2Int(x, z));
                houses++;
            }

        // Trees: unbuilt tiles that are not road, sidewalk or house. They fill the empty lots next to the streets.
        var treeRoot = new GameObject("Trees").transform;
        treeRoot.SetParent(city.transform);
        string[] treeModels = { "tree-small", "tree-large" };
        int trees = 0;
        for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++)
            {
                var p = new Vector2Int(x, z);
                if (roadSet.Contains(p) || used[x, z] || NearRoad(roadSet, x, z)) continue;
                if (rng.NextDouble() > TreeChance) continue;

                string tm = treeModels[rng.Next(treeModels.Length)];
                float fp = TreeFootprint * (0.8f + 0.4f * (float)rng.NextDouble());
                float yaw = 90f * rng.Next(4);
                var go = PlaceFitted(tm, new Vector3(x * tile, 0, z * tile), yaw, treeRoot, tile, fp);
                go.name = $"Tree_{x}_{z}";
                trees++;
            }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log($"[CityGenerator] Stage 2 built: seed {layout.Seed}, {walks} sidewalk tiles, {houses} buildings, {trees} trees, saved {ScenePath}.");
    }

    /// <summary>True if any of the eight tiles around (x, z) is a road.</summary>
    private static bool NearRoad(HashSet<Vector2Int> roadSet, int x, int z)
    {
        for (int dx = -1; dx <= 1; dx++)
            for (int dz = -1; dz <= 1; dz++)
                if (roadSet.Contains(new Vector2Int(x + dx, z + dz))) return true;
        return false;
    }

    /// <summary>
    /// Direction (0..3) of the nearest road from the 2 x 2 lot at (x, z), or -1 if none is found.
    /// The scan starts at the tile just outside each side of the lot.
    /// </summary>
    private static int FacingRoad(HashSet<Vector2Int> roadSet, int x, int z)
    {
        Vector2Int[] starts =
        {
            new Vector2Int(x, z + 2),      // N
            new Vector2Int(x + 2, z),      // E
            new Vector2Int(x, z - 1),      // S
            new Vector2Int(x - 1, z),      // W
        };
        int best = -1, bestDist = int.MaxValue;
        for (int d = 0; d < 4; d++)
        {
            for (int step = 0; step < Size; step++)
            {
                var q = starts[d] + Dirs[d] * step;
                if (roadSet.Contains(q))
                {
                    if (step < bestDist) { bestDist = step; best = d; }
                    break;
                }
            }
        }
        return best;
    }

    private static List<string> PoolOf(System.Func<string, bool> match)
    {
        var pool = new List<string>();
        foreach (var name in _models.Keys)
            if (match(name)) pool.Add(name);
        pool.Sort(string.CompareOrdinal);
        return pool;
    }

    /// <summary>
    /// Picks a building type by distance from the town centre: downtown is mostly skyscrapers and commercial,
    /// the middle ring mixes commercial and houses, the outskirts are houses only.
    /// </summary>
    private static string PickBuilding(System.Random rng, float dist, List<string> houses, List<string> commercial, List<string> skyscrapers)
    {
        double r = rng.NextDouble();
        if (dist <= DowntownRadius)
            return r < 0.6 ? Pick(rng, skyscrapers) : Pick(rng, commercial);
        if (dist <= MidRadius)
            return r < 0.35 ? Pick(rng, commercial) : Pick(rng, houses);
        return Pick(rng, houses);
    }

    private static string Pick(System.Random rng, List<string> pool) => pool[rng.Next(pool.Count)];

    /// <summary>
    /// Places a model so its footprint fits the lot (LotFootprint tiles across the longer side) and its centre
    /// is on the lot centre, with the base on the ground. Models come with different pivots and sizes.
    /// </summary>
    private static GameObject PlaceFitted(string modelName, Vector3 lotCentre, float yaw, Transform parent, float tile, float footprintTiles)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_models[modelName]);
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);

        // Measure the model at the origin with unit scale.
        var probe = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        probe.transform.position = Vector3.zero;
        probe.transform.rotation = Quaternion.identity;
        probe.transform.localScale = Vector3.one;
        var rs = probe.GetComponentsInChildren<Renderer>();
        var b = rs.Length > 0 ? rs[0].bounds : new Bounds(Vector3.zero, Vector3.one);
        foreach (var r in rs) b.Encapsulate(r.bounds);
        Object.DestroyImmediate(probe);

        float longest = Mathf.Max(b.size.x, b.size.z);
        float scale = (longest > 0.01f ? footprintTiles * tile / longest : 1f);
        Vector3 pivotToBase = new Vector3(b.center.x, b.min.y, b.center.z) * scale;

        go.transform.localScale = Vector3.one * scale;
        go.transform.localRotation = Quaternion.Euler(0, yaw, 0);
        go.transform.localPosition = lotCentre - Quaternion.Euler(0, yaw, 0) * pivotToBase;
        return go;
    }

    /// <summary>Yaw (multiple of 90) that turns a model's default front (north, +Z) to face a direction index.</summary>
    private static float YawFacing(int dir)
    {
        for (int yaw = 0; yaw < 360; yaw += 90)
            if (Rotate(0, yaw) == dir) return yaw;
        return 0f;
    }

    // ----- stage 1b: warehouses (Docs\14, Docs\13 R5.2) -----

    private const int WarehouseCount = 4;          // the depot is one of them
    private const int WarehouseSeparation = 12;    // tiles (Manhattan) between two warehouse entries
    private const float WarehouseFootprint = 1.9f; // tiles across the longer side of the model
    private const string WarehouseModel = "low-detail-building-wide-a";

    /// <summary>
    /// Stage 1b. Puts a warehouse beside each of up to WarehouseCount dead-end turning heads. The building's front
    /// faces the turning head, so the van drives onto the head to load and unload. Footprints are 2 x 2 tiles and
    /// must be free road-side tiles. Seeded choice. Run after Stage 1 and before Stage 2, so the houses avoid them.
    /// </summary>
    [MenuItem("Delivery/Stage 1b - Add Warehouses (scene)")]
    public static void AddWarehouses()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        var city = GameObject.Find("DeliveryCity");
        if (city == null)
        {
            Debug.LogError("[CityGenerator] No DeliveryCity in the scene. Run Stage 1 first.");
            return;
        }
        var layout = city.GetComponent<CityLayout>();
        IndexModels();
        if (!_models.ContainsKey(WarehouseModel))
        {
            Debug.LogError($"[CityGenerator] Missing warehouse model '{WarehouseModel}' under Assets/Art.");
            return;
        }

        var old = city.transform.Find("Warehouses");
        if (old != null) Object.DestroyImmediate(old.gameObject);
        var root = new GameObject("Warehouses").transform;
        root.SetParent(city.transform);
        layout.WarehouseLots.Clear();
        layout.WarehouseEntries.Clear();
        layout.WarehouseFacing.Clear();
        layout.WarehouseSpotIndices.Clear();

        float tile = layout.Tile;
        var roads = new HashSet<Vector2Int>(layout.Roads);
        var zones = FindTurningHeads(layout);
        var rng = new System.Random(layout.Seed + 3000);
        for (int i = zones.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (zones[i], zones[j]) = (zones[j], zones[i]);
        }

        var taken = new HashSet<Vector2Int>();   // footprint tiles of the warehouses placed so far
        foreach (var (zone, outward) in zones)
        {
            if (layout.WarehouseEntries.Count >= WarehouseCount) break;
            bool tooClose = false;
            foreach (var e in layout.WarehouseEntries)
                if (Mathf.Abs(e.x - zone.x) + Mathf.Abs(e.y - zone.y) < WarehouseSeparation) tooClose = true;
            if (tooClose) continue;

            foreach (int shift in new[] { 0, -1 })
            {
                var tiles = WarehouseTiles(zone, outward, shift);
                bool free = true;
                foreach (var p in tiles)
                {
                    if (p.x < 0 || p.y < 0 || p.x >= Size || p.y >= Size || roads.Contains(p) || taken.Contains(p))
                    {
                        free = false;
                        break;
                    }
                }
                if (!free) continue;

                int minX = int.MaxValue, minZ = int.MaxValue;
                float sumX = 0, sumZ = 0;
                foreach (var p in tiles)
                {
                    minX = Mathf.Min(minX, p.x);
                    minZ = Mathf.Min(minZ, p.y);
                    sumX += p.x;
                    sumZ += p.y;
                    taken.Add(p);
                }
                layout.WarehouseLots.Add(new Vector2Int(minX, minZ));
                layout.WarehouseEntries.Add(zone);
                layout.WarehouseFacing.Add(outward);

                // The model's front (north) faces the turning head, which is opposite to the facing.
                var centre = new Vector3(sumX / 4f * tile, 0, sumZ / 4f * tile);
                var go = PlaceFitted(WarehouseModel, centre, YawFacing((outward + 2) % 4), root, tile, WarehouseFootprint);
                go.name = $"Warehouse {layout.WarehouseEntries.Count - 1} at {zone.x},{zone.y}";
                break;
            }
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log($"[CityGenerator] Stage 1b built: {layout.WarehouseEntries.Count} warehouses (of {WarehouseCount} wanted), " +
                  $"{zones.Count} turning heads found, saved {ScenePath}.");
    }

    /// <summary>
    /// The dead-end turning heads, from the layout (recorded when the roads were made). Returns the tile and the
    /// direction (0 N, 1 E, 2 S, 3 W) that points away from the street, where the building goes (opposite to 'back').
    /// </summary>
    private static List<(Vector2Int zone, int outward)> FindTurningHeads(CityLayout layout)
    {
        var list = new List<(Vector2Int zone, int outward)>();
        for (int i = 0; i < layout.DeadEndTiles.Count; i++)
            list.Add((layout.DeadEndTiles[i], (layout.DeadEndBack[i] + 2) % 4));
        return list;
    }

    /// <summary>The four tiles of a warehouse footprint: two rows deep, starting one tile beyond the turning head.</summary>
    private static Vector2Int[] WarehouseTiles(Vector2Int zone, int outward, int shift)
    {
        Vector2Int o = Dirs[outward];
        Vector2Int side = Dirs[(outward + 1) % 4];
        return new[]
        {
            zone + o + side * shift,
            zone + o + side * (shift + 1),
            zone + o * 2 + side * shift,
            zone + o * 2 + side * (shift + 1),
        };
    }

    // ----- stage 3: depot and delivery spots -----

    private const int SpotCount = 10;        // delivery stops; the depot is one more spot
    private const int CloseRoadGap = 10;     // spots closer than this by road are "close"
    private const float CloseChance = 0.1f;  // a close pair is still accepted with this chance (soft rule)

    /// <summary>
    /// Stage 3. Places a depot (index 0 in CityLayout.Spots, the pickup point) and SpotCount delivery stops.
    /// Spots sit on free sidewalk tiles next to a road, never inside a house lot. A pair closer than CloseRoadGap
    /// by road is accepted only with CloseChance (soft rule). Chosen with a seeded shuffle. Markers are placeholders.
    /// </summary>
    [MenuItem("Delivery/Stage 3 - Place Depot and Delivery Spots (scene seed)")]
    public static void PlaceSpots()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        var city = GameObject.Find("DeliveryCity");
        if (city == null)
        {
            Debug.LogError("[CityGenerator] No DeliveryCity in the scene. Run Stage 1 first.");
            return;
        }
        var layout = city.GetComponent<CityLayout>();
        float tile = layout.Tile;

        var old = city.transform.Find("Spots");
        if (old != null) Object.DestroyImmediate(old.gameObject);
        var spotRoot = new GameObject("Spots").transform;
        spotRoot.SetParent(city.transform);
        layout.Spots.Clear();
        layout.WarehouseSpotIndices.Clear();

        var roadSet = new HashSet<Vector2Int>(layout.Roads);
        var houseTiles = new HashSet<Vector2Int>();
        foreach (var h in layout.Houses)
            for (int dx = 0; dx < 2; dx++)
                for (int dz = 0; dz < 2; dz++)
                    houseTiles.Add(h + new Vector2Int(dx, dz));
        // Warehouse lots are not free either (Stage 1b).
        foreach (var lot in layout.WarehouseLots)
            for (int dx = 0; dx < 2; dx++)
                for (int dz = 0; dz < 2; dz++)
                    houseTiles.Add(lot + new Vector2Int(dx, dz));

        // Candidates: free tiles touching a road (sidewalk), outside house lots.
        var candidates = new List<Vector2Int>();
        for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++)
            {
                var p = new Vector2Int(x, z);
                if (roadSet.Contains(p) || houseTiles.Contains(p) || !NearRoad(roadSet, x, z)) continue;
                candidates.Add(p);
            }

        // Seeded shuffle, then greedy pick. Closeness is measured by road distance (RoadGraph).
        var rng = new System.Random(layout.Seed + 2000);
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }

        var chosen = new List<Vector2Int>();
        var fields = new List<Dictionary<Vector2Int, int>>();
        // The depot is warehouse 0 (Docs\14): its spot is the tile in front of the building.
        if (layout.WarehouseEntries.Count > 0)
        {
            var depotSpot = layout.WarehouseSpotTile(0);
            chosen.Add(depotSpot);
            fields.Add(RoadGraph.DistanceField(roadSet, depotSpot));
        }
        foreach (var c in candidates)
        {
            if (chosen.Count >= SpotCount + 1) break;
            bool close = false;
            foreach (var f in fields)
                if (RoadGraph.RoadDistance(f, roadSet, c) < CloseRoadGap) { close = true; break; }
            if (close && rng.NextDouble() > CloseChance) continue;
            chosen.Add(c);
            fields.Add(RoadGraph.DistanceField(roadSet, c));
        }
        if (chosen.Count < SpotCount + 1)
            Debug.LogWarning($"[CityGenerator] Only {chosen.Count} of {SpotCount + 1} spots placed.");

        var depotMat = MakeMaterial("Depot", new Color(0.2f, 0.45f, 0.95f));
        var stopMat = MakeMaterial("Stop", new Color(0.95f, 0.5f, 0.1f));
        for (int i = 0; i < chosen.Count; i++)
        {
            var p = chosen[i];
            bool depot = i == 0;
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            marker.name = depot ? "Depot" : $"Stop_{i:00}";
            marker.transform.SetParent(spotRoot);
            marker.transform.localPosition = new Vector3(p.x * tile, 0.5f, p.y * tile);
            marker.transform.localScale = new Vector3(0.35f, 0.5f, 0.35f);
            marker.GetComponent<Renderer>().sharedMaterial = depot ? depotMat : stopMat;
            Object.DestroyImmediate(marker.GetComponent<Collider>());
            layout.Spots.Add(p);
        }

        // Warehouses are spots too (Docs\14). Warehouse 0 is the depot above; the others come after the stops.
        var warehouseMat = MakeMaterial("Warehouse", new Color(0.6f, 0.3f, 0.7f));
        for (int w = 0; w < layout.WarehouseEntries.Count; w++)
        {
            if (w == 0)
            {
                layout.WarehouseSpotIndices.Add(0);
                continue;
            }
            var p = layout.WarehouseSpotTile(w);
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            marker.name = $"Warehouse_{w}";
            marker.transform.SetParent(spotRoot);
            marker.transform.localPosition = new Vector3(p.x * tile, 0.5f, p.y * tile);
            marker.transform.localScale = new Vector3(0.35f, 0.5f, 0.35f);
            marker.GetComponent<Renderer>().sharedMaterial = warehouseMat;
            Object.DestroyImmediate(marker.GetComponent<Collider>());
            layout.WarehouseSpotIndices.Add(layout.Spots.Count);
            layout.Spots.Add(p);
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log($"[CityGenerator] Stage 3 built: seed {layout.Seed}, depot + {chosen.Count - 1} stops, saved {ScenePath}.");
    }

    /// <summary>
    /// Debug. Counts how many spots fit on the open scene's sidewalk candidates for several minimum gaps,
    /// using the same rules as Stage 3 (greedy, seeded shuffle). Logs candidate count and spot counts only.
    /// </summary>
    [MenuItem("Delivery/Debug - Spot Capacity (open scene)")]
    public static void SpotCapacity()
    {
        var city = GameObject.Find("DeliveryCity");
        if (city == null) { Debug.LogError("[CityGenerator] No DeliveryCity in the scene."); return; }
        var layout = city.GetComponent<CityLayout>();
        var roadSet = new HashSet<Vector2Int>(layout.Roads);
        var houseTiles = new HashSet<Vector2Int>();
        foreach (var h in layout.Houses)
            for (int dx = 0; dx < 2; dx++)
                for (int dz = 0; dz < 2; dz++)
                    houseTiles.Add(h + new Vector2Int(dx, dz));

        var candidates = new List<Vector2Int>();
        for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++)
            {
                var p = new Vector2Int(x, z);
                if (roadSet.Contains(p) || houseTiles.Contains(p) || !NearRoad(roadSet, x, z)) continue;
                candidates.Add(p);
            }

        Debug.Log($"[SpotCapacity] seed {layout.Seed}, candidate tiles {candidates.Count}");
        foreach (int gap in new[] { 6, 8, 10, 12, 15 })
        {
            var rng = new System.Random(layout.Seed + 2000);
            var list = new List<Vector2Int>(candidates);
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
            var chosen = new List<Vector2Int>();
            var fields = new List<Dictionary<Vector2Int, int>>();
            foreach (var c in list)
            {
                bool ok = true;
                foreach (var f in fields)
                    if (RoadGraph.RoadDistance(f, roadSet, c) < gap) { ok = false; break; }
                if (!ok) continue;
                chosen.Add(c);
                fields.Add(RoadGraph.DistanceField(roadSet, c));
            }
            Debug.Log($"[SpotCapacity] min gap {gap}: {chosen.Count} spots");
        }
    }

    /// <summary>
    /// Debug. Draws the directed lane links of the road network as thin yellow lines with small arrowheads.
    /// Stored as the child object "RoadGraphDebug" of DeliveryCity; run it again to refresh, delete the object to hide it.
    /// The object is saved hidden; press G in Play mode (RoadGraphOverlay) to show it.
    /// </summary>
    [MenuItem("Delivery/Debug - Show Road Graph (open scene)")]
    public static void ShowRoadGraph()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        var city = GameObject.Find("DeliveryCity");
        if (city == null) { Debug.LogError("[CityGenerator] No DeliveryCity in the scene. Run Stage 1 first."); return; }
        var layout = city.GetComponent<CityLayout>();
        var roads = RoadGraph.RoadSet(layout);
        float tile = layout.Tile;
        const float y = 0.3f;           // just above the street surface, so the lines are not hidden
        const float linkWidth = 0.04f;  // thin line (about 0.5% of a tile)
        const float arrowLength = 0.12f;
        const float arrowHalfWidth = 0.07f;
        const float laneOffset = 0.2f;  // lanes are drawn on the left of travel (left-hand traffic)

        var linkV = new List<Vector3>(); var linkT = new List<int>();

        Vector3 C(int x, int z) => new Vector3(x * tile, y, z * tile);

        // Directed lane links, drawn on the left of travel, each with an arrowhead.
        var allowed = OneWayRules.Build(roads, out _); // same directed rules the van uses
        foreach (var r in layout.Roads)
        {
            foreach (var d in new[] { new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0) })
            {
                var n = r + d;
                if (!allowed.Contains((r, n))) continue;
                Vector3 left = new Vector3(-d.y, 0, d.x) * laneOffset;
                Vector3 a = C(r.x, r.y) + left, b = C(n.x, n.y) + left;
                AddRibbon(linkV, linkT, a, b, linkWidth);
                AddArrowhead(linkV, linkT, (a + b) * 0.5f, new Vector3(d.x, 0, d.y), arrowLength, arrowHalfWidth);
            }
        }

        RemoveOldRoadGraphOverlay(city.transform); // an old build (white nodes, magenta links) must not stay in the scene
        var root = new GameObject("RoadGraphDebug");
        root.transform.SetParent(city.transform, false);
        root.SetActive(false); // saved hidden; RoadGraphOverlay turns it on with G
        if (city.GetComponent<RoadGraphOverlay>() == null) city.AddComponent<RoadGraphOverlay>(); // press G in Play mode

        var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, name = "RoadGraph" };
        mesh.SetVertices(linkV);
        mesh.SetTriangles(linkT, 0);
        mesh.RecalculateBounds();

        root.AddComponent<MeshFilter>().sharedMesh = mesh;
        var rend = root.AddComponent<MeshRenderer>();
        rend.sharedMaterials = new[] { MakeUnlit("RoadLinks", new Color(1f, 0.85f, 0.1f)) };
        rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        rend.receiveShadows = false;

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log($"[CityGenerator] Road graph shown: {RoadGraph.CountLinks(roads)} directed lane links.");
    }

    /// <summary>
    /// Deletes every child named "RoadGraphDebug" under the city, and its mesh, so a rebuild replaces the old overlay.
    /// </summary>
    private static void RemoveOldRoadGraphOverlay(Transform city)
    {
        for (int i = city.childCount - 1; i >= 0; i--)
        {
            var child = city.GetChild(i);
            if (child.name != "RoadGraphDebug") continue;
            var filter = child.GetComponent<MeshFilter>();
            // Only remove the mesh if it is not a project asset (the overlay mesh is made in code).
            if (filter != null && filter.sharedMesh != null && AssetDatabase.GetAssetPath(filter.sharedMesh) == "")
                Object.DestroyImmediate(filter.sharedMesh);
            Object.DestroyImmediate(child.gameObject);
        }
    }

    /// <summary>A small triangle pointing along dir, centred on mid (the arrowhead of one lane link).</summary>
    private static void AddArrowhead(List<Vector3> v, List<int> t, Vector3 mid, Vector3 dir, float length, float halfWidth)
    {
        Vector3 side = Vector3.Cross(Vector3.up, dir);
        AddTriangle(v, t, mid + dir * length, mid - dir * (length * 0.6f) + side * halfWidth, mid - dir * (length * 0.6f) - side * halfWidth);
    }

    /// <summary>
    /// Debug. Counts the real decision points of the road network (junctions and dead ends, versus plain
    /// corners and straights), and times the ACO route on the placed spots with road distances.
    /// </summary>
    [MenuItem("Delivery/Debug - Benchmark Road Graph and ACO (open scene)")]
    public static void BenchmarkRoute()
    {
        var city = GameObject.Find("DeliveryCity");
        if (city == null) { Debug.LogError("[CityGenerator] No DeliveryCity in the scene."); return; }
        var layout = city.GetComponent<CityLayout>();
        var roads = RoadGraph.RoadSet(layout);

        int dead = 0, corner = 0, straight = 0, junction = 0;
        foreach (var r in layout.Roads)
        {
            int deg = 0;
            foreach (var d in new[] { new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0) })
                if (roads.Contains(r + d)) deg++;
            if (deg == 1) dead++;
            else if (deg >= 3) junction++;
            else if (deg == 2)
            {
                bool horizontal = roads.Contains(r + new Vector2Int(1, 0)) && roads.Contains(r + new Vector2Int(-1, 0));
                bool vertical = roads.Contains(r + new Vector2Int(0, 1)) && roads.Contains(r + new Vector2Int(0, -1));
                if (horizontal || vertical) straight++; else corner++;
            }
        }
        Debug.Log($"[Benchmark] road tiles {layout.Roads.Count}: junctions {junction}, dead ends {dead}, corners {corner}, straights {straight}. Decision nodes = {junction + dead}.");

        // Distance matrix between the placed spots (depot first), by road distance.
        int n = layout.Spots.Count;
        var fields = new List<Dictionary<Vector2Int, int>>();
        foreach (var s in layout.Spots) fields.Add(RoadGraph.DistanceField(roads, s));
        var dm = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                if (i == j) { dm[i, j] = 0; continue; }
                int d = RoadGraph.RoadDistance(fields[i], roads, layout.Spots[j]);
                dm[i, j] = d == int.MaxValue ? 1e9 : d;
            }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var aco = new DeliveryRouting.AntColonyOptimizer(2026) { RoutesPerRound = 50, Rounds = 200 };
        var tour = aco.Solve(dm, 0);
        sw.Stop();
        Debug.Log($"[Benchmark] ACO on {n} spots (50 ants, 200 iterations): {sw.ElapsedMilliseconds} ms, best road length {aco.BestLength} tiles, tour {string.Join(" > ", tour)}.");
    }

    /// <summary>A flat strip of the given width from a to b, lying at the same height.</summary>
    private static void AddRibbon(List<Vector3> v, List<int> t, Vector3 a, Vector3 b, float width)
    {
        Vector3 dir = (b - a).normalized;
        Vector3 side = Vector3.Cross(Vector3.up, dir) * (width * 0.5f);
        AddQuad(v, t, a - side, a + side, b + side, b - side);
    }

    private static void AddTriangle(List<Vector3> v, List<int> t, Vector3 p0, Vector3 p1, Vector3 p2)
    {
        int i = v.Count;
        v.Add(p0); v.Add(p1); v.Add(p2);
        t.AddRange(new[] { i, i + 1, i + 2 });
    }

    private static void AddQuad(List<Vector3> v, List<int> t, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
    {
        int i = v.Count;
        v.Add(p0); v.Add(p1); v.Add(p2); v.Add(p3);
        t.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
    }

    /// <summary>Flat colour material that ignores lights and draws both sides.</summary>
    private static Material MakeUnlit(string name, Color color)
    {
        var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
        var mat = new Material(shader) { name = name };
        mat.color = color;
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
        if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0);
        return mat;
    }

    // ----- helpers -----

    private static Camera MakeCamera(string name, Vector3 pos, Vector3 lookAt, float fov, bool ortho, float orthoSize)
    {
        var go = new GameObject(name);
        go.transform.position = pos;
        go.transform.LookAt(lookAt);
        var cam = go.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.55f, 0.72f, 0.86f);
        cam.orthographic = ortho;
        if (ortho)
        {
            cam.orthographicSize = orthoSize;
            go.transform.rotation = Quaternion.Euler(90, 0, 0);
        }
        else cam.fieldOfView = fov;
        cam.enabled = false;
        return cam;
    }

    private static GameObject Place(string modelName, Vector3 pos, float yaw, Transform parent)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_models[modelName]);
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        go.transform.localPosition = pos;
        go.transform.localRotation = Quaternion.Euler(0, yaw, 0);
        return go;
    }

    private static float MeasureWidth(string modelName)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_models[modelName]);
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        var renderers = go.GetComponentsInChildren<Renderer>();
        float width = 1f;
        if (renderers.Length > 0)
        {
            var b = renderers[0].bounds;
            foreach (var r in renderers) b.Encapsulate(r.bounds);
            if (b.size.x > 0.01f) width = b.size.x;
        }
        Object.DestroyImmediate(go);
        return width;
    }

    private static Material MakeMaterial(string name, Color color)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        var mat = new Material(shader) { name = name };
        mat.color = color;
        return mat;
    }

    private static void IndexModels()
    {
        _models = new Dictionary<string, string>();
        string artRoot = Path.Combine(Application.dataPath, "Art");
        if (!Directory.Exists(artRoot)) return;
        foreach (var file in Directory.GetFiles(artRoot, "*.fbx", SearchOption.AllDirectories))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (_models.ContainsKey(name)) continue;
            _models[name] = "Assets" + file.Substring(Application.dataPath.Length).Replace('\\', '/');
        }
    }
}
