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
///   Also in this file: Stage 1b (warehouses), Stage 3 (depot and delivery spots) and three Debug menu items.
///   Run them in the order in Docs\08-build-pipeline.md.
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
    /// <summary>Width and height of the square city grid, in tiles (tile indices 0..46).</summary>
    public const int Size = 47;          // tile indices 0..46
    private const float HouseChance = 0.9f;  // chance that a free 2 x 2 lot gets a building (Stage 2)
    private const float LotFootprint = 1.8f; // building footprint in tiles (a 2 x 2 lot with a little margin)
    private const float DowntownRadius = 9f; // tiles from the town centre
    private const float MidRadius = 18f;     // tiles from the town centre to the edge of the middle ring
    private const float TreeChance = 0.85f;  // chance that an unbuilt, non-road, non-sidewalk tile gets a tree
    private const float TreeFootprint = 0.9f; // tree width in tiles, varied +-20% per tree
    private const string ScenePath = "Assets/Scenes/DeliveryDemo.unity"; // the scene every stage opens and saves
    private const string SeedPref = "Delivery.LastSeed"; // EditorPrefs key that remembers the last seed used

    // Directions as tile offsets: 0 = N (+Z), 1 = E (+X), 2 = S (-Z), 3 = W (-X).
    // Everywhere in this file a "direction index" (0..3) means a position in this array.
    private static readonly Vector2Int[] Directions =
    {
        new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0)
    };

    // Piece kinds with the set of directions they open to by default.
    // An "opening" is a side of the tile where the road continues into the next tile.
    // The crossroad is not listed: it opens on all four sides, so PickPiece handles it on its own.
    private static readonly (string model, int[] openings)[] Pieces =
    {
        ("road-straight", new[] { 1, 3 }),
        ("road-bend", new[] { 0, 1 }),
        ("road-intersection", new[] { 0, 1, 3 }),
        ("road-end", new[] { 3 }),
    };

    // Model name (file name without ".fbx") to its asset path under Assets/Art. Filled by IndexModels.
    private static Dictionary<string, string> _modelPaths;

    // [MenuItem("...")] is a Unity attribute: it adds the method to the editor's top menu bar,
    // so clicking that menu entry runs the method. The method must be static.

    /// <summary>Stage 1 menu item. Builds the roads with the fixed seed 2026, so the layout is the same every time.</summary>
    [MenuItem("Delivery/Stage 1 - Build Roads (seed 2026)")]
    public static void BuildFixedSeed() => Build(2026);

    /// <summary>Stage 1 menu item. Builds the roads with the last used seed plus one, to try a new layout.</summary>
    [MenuItem("Delivery/Stage 1 - Build Roads (next random seed)")]
    public static void BuildNextSeed()
    {
        int next = EditorPrefs.GetInt(SeedPref, 2026) + 1;
        Build(next);
    }

    /// <summary>
    /// Stage 1 work. Makes a new empty scene, generates the road grid from the seed, places one Kenney road
    /// piece per road tile, adds the ground and four cameras, and saves the scene to ScenePath.
    /// The seed is stored in CityLayout so later stages use the same random numbers.
    /// </summary>
    /// <param name="seed">Start value for the random number generator. The same seed always gives the same roads.</param>
    private static void Build(int seed)
    {
        EditorPrefs.SetInt(SeedPref, seed);
        IndexModels();
        foreach (var modelName in new[] { "road-straight", "road-bend", "road-intersection", "road-crossroad", "road-end" })
        {
            if (!_modelPaths.ContainsKey(modelName))
            {
                Debug.LogError($"[CityGenerator] Missing model '{modelName}' under Assets/Art.");
                return;
            }
        }

        bool[,] roads = GenerateRoads(Size, seed);
        if (!IsConnected(roads, Size))
            Debug.LogWarning("[CityGenerator] Road network is NOT connected; check the generator.");

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        float tile = MeasureWidth("road-straight");   // size of one tile in Unity units, taken from the road model
        float cityWidth = Size * tile;                // width of the whole city in Unity units
        Vector3 centre = new Vector3((Size - 1) * tile / 2f, 0, (Size - 1) * tile / 2f);

        var city = new GameObject("DeliveryCity");
        var layout = city.AddComponent<CityLayout>();
        layout.Seed = seed;
        layout.Size = Size;
        layout.Tile = tile;
        layout.DeadEndTiles.Clear();
        layout.DeadEndBack.Clear();
        foreach (var cap in _deadEndCaps)
        {
            layout.DeadEndTiles.Add(cap.tile);
            layout.DeadEndBack.Add(cap.back);
        }

        var roadRoot = new GameObject("Roads").transform;
        roadRoot.SetParent(city.transform);

        // Dead-end tiles: the street's last row is two square corner pieces (road-bend-square), each open towards
        // the street and towards its partner tile, so the street stops with one straight kerb. Changed 2026-12-06:
        // the round road-end-round piece next to a flat road-end made a bulb shape, and road-end or road-straight
        // pieces leave a kerb strip between the two tiles. Without this the end row would get the curved bend piece.
        var deadEndRow = new HashSet<Vector2Int>();
        foreach (var (capTile, _) in _deadEndCaps) deadEndRow.Add(capTile);
        foreach (var (flatTile, _) in _deadEndFlat) deadEndRow.Add(flatTile);
        bool haveSquareBend = _modelPaths.ContainsKey("road-bend-square");

        int count = 0;
        for (int x = 0; x < Size; x++)
        {
            for (int z = 0; z < Size; z++)
            {
                if (!roads[x, z]) continue;
                if (haveSquareBend && (deadEndRow.Contains(new Vector2Int(x, z)) || IsStreetEndBend(roads, x, z)))
                {
                    var endPiece = PickPiece(OpeningsOf(roads, x, z));
                    if (endPiece != null && endPiece.Value.model == "road-bend")
                    {
                        var endObject = Place("road-bend-square", new Vector3(x * tile, 0, z * tile), endPiece.Value.yaw, roadRoot);
                        endObject.name = $"Road_{x}_{z}";
                        layout.Roads.Add(new Vector2Int(x, z));
                        count++;
                        continue;
                    }
                }
                var mask = OpeningsOf(roads, x, z);   // which sides of this tile have a road next to them
                var piece = PickPiece(mask);          // the model and rotation whose openings match that mask
                if (piece == null) continue;
                var roadObject = Place(piece.Value.model, new Vector3(x * tile, 0, z * tile), piece.Value.yaw, roadRoot);
                roadObject.name = $"Road_{x}_{z}";
                layout.Roads.Add(new Vector2Int(x, z));
                count++;
            }
        }

        // Road tiles: plain asphalt instead of Kenney pieces made for one-tile roads (Stage 1c, PlainAsphalt.cs).
        PlainAsphalt.Apply(roadRoot);

        // Ground
        var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.name = "Ground";
        ground.transform.SetParent(city.transform);
        ground.transform.localScale = new Vector3(cityWidth * 1.5f / 10f, 1, cityWidth * 1.5f / 10f);
        ground.transform.position = new Vector3((Size - 1) * tile / 2f, -0.02f, (Size - 1) * tile / 2f);
        ground.GetComponent<Renderer>().sharedMaterial = MakeMaterial("Ground", new Color(0.35f, 0.5f, 0.3f));
        Object.DestroyImmediate(ground.GetComponent<Collider>());

        // Remove the default camera and build four fixed angles.
        foreach (var existing in Object.FindObjectsOfType<Camera>())
            Object.DestroyImmediate(existing.gameObject);

        var cameras = new List<Camera>
        {
            MakeCamera("Cam 1 Overview", centre + new Vector3(0, cityWidth * 0.9f, -cityWidth * 0.75f), centre, 50f, false, 0),
            MakeCamera("Cam 2 Top-down", centre + new Vector3(0, cityWidth * 1.2f, 0), centre, 50f, true, cityWidth * 0.55f),
            MakeCamera("Cam 3 Street", new Vector3(6 * tile, 2.2f, 3 * tile), new Vector3(6 * tile, 1f, 10 * tile), 60f, false, 0),
            MakeCamera("Cam 4 Corner", new Vector3(-tile * 2.5f, cityWidth * 0.45f, -tile * 2.5f), centre, 45f, false, 0),
        };
        cameras[0].enabled = true;               // the overview is active when the scene opens
        cameras[0].gameObject.tag = "MainCamera";
        var switcher = city.AddComponent<CameraSwitcher>();
        switcher.Cameras = cameras;

        Debug.Log(RoadGraph.Verify(new HashSet<Vector2Int>(layout.Roads)));
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log($"[CityGenerator] Stage 1 roads built: seed {seed}, {count} road tiles, saved {ScenePath}.");
    }

    // ----- stage 1: roads -----

    // ----- stage 1: roads (lattice of street pairs, see Docs\02) -----

    // The lattice: a regular grid of points ("nodes") laid over the map. Nodes sit every StreetPitch tiles
    // (StreetPitch is the gap between two parallel streets). Each node is a 2 x 2 block of road tiles where
    // streets meet. A "lattice edge" is the stretch between two neighbouring nodes, where a street can go.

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
    /// Used by Stage 1. Also fills _deadEndCaps and _deadEndFlat with the dead-end tiles of the chosen layout.
    /// </summary>
    /// <param name="size">Width and height of the grid in tiles.</param>
    /// <param name="seed">Seed for the random numbers, so the same seed gives the same layout.</param>
    /// <returns>A size x size grid where true means "this tile is road".</returns>
    public static bool[,] GenerateRoads(int size, int seed)
    {
        // A seeded System.Random gives the same sequence of "random" numbers every time for the same seed.
        var random = new System.Random(seed);
        HashSet<Vector2Int> chosen = null;   // the accepted layout (road tiles), null until one passes the check
        var chosenCaps = new List<(Vector2Int tile, int back)>();
        var chosenFlat = new List<(Vector2Int tile, int back)>();
        // The latest attempt, kept as a fallback in case no attempt passes the check.
        HashSet<Vector2Int> lastTiles = null;
        var lastCaps = new List<(Vector2Int tile, int back)>();
        var lastFlat = new List<(Vector2Int tile, int back)>();

        for (int attempt = 0; attempt < 200 && chosen == null; attempt++)
        {
            var caps = new List<(Vector2Int tile, int back)>();
            var flat = new List<(Vector2Int tile, int back)>();
            var roadTiles = LargestPiece(BuildLattice(size, random, caps, flat));
            lastTiles = roadTiles;
            lastCaps = caps;
            lastFlat = flat;
            if (!RoadGraph.IsStronglyConnected(roadTiles)) continue;
            chosen = roadTiles;
            chosenCaps = caps;
            chosenFlat = flat;
        }

        if (chosen == null)
        {
            Debug.LogWarning("[CityGenerator] No strongly connected road layout in 200 tries; using the last one.");
            chosen = lastTiles;
            chosenCaps = lastCaps;
            chosenFlat = lastFlat;
        }

        _deadEndCaps.Clear();
        foreach (var cap in chosenCaps) if (chosen.Contains(cap.tile)) _deadEndCaps.Add(cap);
        _deadEndFlat.Clear();
        foreach (var flatEnd in chosenFlat) if (chosen.Contains(flatEnd.tile)) _deadEndFlat.Add(flatEnd);

        var roads = new bool[size, size];
        foreach (var tile in chosen) roads[tile.x, tile.y] = true;
        return roads;
    }

    /// <summary>One random layout on the lattice: every lattice edge is kept, stopped early, or left out.</summary>
    /// <param name="caps">Filled with the turning-head tile of each dead end and its 'back' direction.</param>
    /// <param name="flat">Filled with the partner tile of each turning head.</param>
    /// <returns>The set of road tiles (grid coordinates) of this attempt.</returns>
    private static HashSet<Vector2Int> BuildLattice(int size, System.Random random,
                                                    List<(Vector2Int tile, int back)> caps,
                                                    List<(Vector2Int tile, int back)> flat)
    {
        int step = RoadGraph.StreetPitch;   // tiles between two neighbouring lattice nodes
        int nodesPerSide = (size - 2) / step + 1;   // nodes per side: coordinates 0, step, 2 step, ... with room for the 2-tile pair
        var roadTiles = new HashSet<Vector2Int>();
        for (int nodeX = 0; nodeX < nodesPerSide; nodeX++)
            for (int nodeZ = 0; nodeZ < nodesPerSide; nodeZ++)
            {
                if (nodeX + 1 < nodesPerSide) AddLatticeEdge(roadTiles, random, caps, flat, size, nodeX * step, nodeZ * step, true);
                if (nodeZ + 1 < nodesPerSide) AddLatticeEdge(roadTiles, random, caps, flat, size, nodeX * step, nodeZ * step, false);
            }
        return roadTiles;
    }

    /// <summary>
    /// Adds the street on one lattice edge that leaves the node at (x, y): east if horizontal, north otherwise.
    /// A full street runs node to node. A dead end runs 3 to 7 tiles from one of its nodes and stops there.
    /// </summary>
    /// <param name="roadTiles">The road tiles so far. The new street's tiles are added to it.</param>
    /// <param name="caps">Gets the turning-head tile of the dead end, if this edge becomes one.</param>
    /// <param name="flat">Gets the partner tile next to the turning head, if this edge becomes a dead end.</param>
    /// <param name="x">Grid x of the start node (its lower-left tile).</param>
    /// <param name="y">Grid z of the start node (Vector2Int calls it y).</param>
    /// <param name="horizontal">True for an edge going east (+X), false for one going north (+Z).</param>
    private static void AddLatticeEdge(HashSet<Vector2Int> roadTiles, System.Random random,
                                       List<(Vector2Int tile, int back)> caps,
                                       List<(Vector2Int tile, int back)> flat,
                                       int size, int x, int y, bool horizontal)
    {
        int step = RoadGraph.StreetPitch;
        double roll = random.NextDouble();   // one random number from 0 to 1 decides full, dead end or missing
        if (roll > FullStreetChance + DeadEndStreetChance) return;   // missing edge
        bool isDeadEnd = roll >= FullStreetChance;

        // Along the edge, the street covers [from, to] (tiles, including the node region at both ends).
        // "Along" means the coordinate in the street's direction (x for a horizontal edge, z otherwise).
        // "Across" means the other coordinate, which picks one of the street's two lanes.
        int startAlong = horizontal ? x : y;
        int endAlong = startAlong + step + 1;                    // the far node's region is at +step, +step+1
        int from = startAlong, to = endAlong;
        int back = 0;   // dead ends only: direction index from the end tile back towards the rest of the street
        if (isDeadEnd)
        {
            int reach = random.Next(MinDeadEndLength, MaxDeadEndLength + 1);   // dead-end length in tiles
            if (random.NextDouble() < 0.5)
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
            for (int lane = 0; lane < 2; lane++)
            {
                int across = (horizontal ? y : x) + lane;
                var tile = horizontal ? new Vector2Int(along, across) : new Vector2Int(across, along);
                if (tile.x < 0 || tile.y < 0 || tile.x >= size || tile.y >= size) continue;
                roadTiles.Add(tile);
            }
        }

        // Node regions at both ends (2 x 2), so a street meets its node even when the street itself is short.
        for (int offsetX = 0; offsetX < 2; offsetX++)
            for (int offsetY = 0; offsetY < 2; offsetY++)
            {
                AddIfInside(roadTiles, x + offsetX, y + offsetY, size);
                AddIfInside(roadTiles, horizontal ? x + step + offsetX : x + offsetX, horizontal ? y + offsetY : y + step + offsetY, size);
            }

        if (isDeadEnd)
        {
            int headAlong = (back == 3 || back == 2) ? to : from;   // the far end of the street, where the head is
            for (int lane = 0; lane < 2; lane++)
            {
                var tile = horizontal ? new Vector2Int(headAlong, (y + lane)) : new Vector2Int((x + lane), headAlong);
                if (tile.x >= size || tile.y >= size) continue;
                if (lane == 0) caps.Add((tile, back));
                else flat.Add((tile, back));
            }
        }
    }

    /// <summary>Adds the tile (x, y) to the road set only if it lies inside the size x size grid.</summary>
    private static void AddIfInside(HashSet<Vector2Int> roadTiles, int x, int y, int size)
    {
        if (x >= 0 && y >= 0 && x < size && y < size) roadTiles.Add(new Vector2Int(x, y));
    }

    /// <summary>
    /// The largest group of road tiles that touch each other (4-way). Other pieces are dropped.
    /// Works by flood fill: start at a tile, keep visiting its road neighbours until no new tile is found.
    /// Every tile reached that way is one connected group. Repeat from each tile not yet seen.
    /// </summary>
    private static HashSet<Vector2Int> LargestPiece(HashSet<Vector2Int> roadTiles)
    {
        var largest = new HashSet<Vector2Int>();   // biggest group found so far
        var seen = new HashSet<Vector2Int>();      // tiles already put in some group
        // The stack holds tiles found but whose neighbours have not been checked yet.
        foreach (var start in roadTiles)
        {
            if (seen.Contains(start)) continue;
            var group = new HashSet<Vector2Int> { start };
            var stack = new Stack<Vector2Int>();
            stack.Push(start);
            seen.Add(start);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                foreach (var direction in Directions)
                {
                    var neighbour = current + direction;
                    if (!roadTiles.Contains(neighbour) || seen.Contains(neighbour)) continue;
                    seen.Add(neighbour);
                    group.Add(neighbour);
                    stack.Push(neighbour);
                }
            }
            if (group.Count > largest.Count) largest = group;
        }
        return largest;
    }

    /// <summary>
    /// True if every road tile can be reached from every other one (ignoring one-way rules).
    /// Uses a breadth-first search from the first road tile and compares how many tiles it reached with the total.
    /// Stage 1 uses it only to log a warning.
    /// </summary>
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
            var current = queue.Dequeue();
            reached++;
            foreach (var direction in Directions)
            {
                int nextX = current.x + direction.x, nextZ = current.y + direction.y;
                if (nextX < 0 || nextZ < 0 || nextX >= size || nextZ >= size) continue;
                if (!roads[nextX, nextZ] || seen[nextX, nextZ]) continue;
                seen[nextX, nextZ] = true;
                queue.Enqueue(new Vector2Int(nextX, nextZ));
            }
        }
        return reached == total;
    }

    /// <summary>
    /// Which of the four sides of a road tile connect to a neighbouring road tile.
    /// Returns the "openings mask": four true/false values, one per side, in direction order N, E, S, W.
    /// For example { true, false, true, false } means the road continues north and south (a straight).
    /// </summary>
    private static bool[] OpeningsOf(bool[,] roads, int x, int z)
    {
        var openings = new bool[4];
        for (int direction = 0; direction < 4; direction++)
        {
            int nextX = x + Directions[direction].x, nextZ = z + Directions[direction].y;
            openings[direction] = nextX >= 0 && nextZ >= 0 && nextX < Size && nextZ < Size && roads[nextX, nextZ];
        }
        return openings;
    }

    /// <summary>
    /// True if (x, z) is one of the two tiles at the end of a two-tile street: a corner tile (two openings at right
    /// angles) whose neighbour across the street is also a corner tile, open back to it and to the same side.
    /// A real corner of a two-tile street has only one such tile, so this finds street ends, including streets
    /// cut short by the map edge. These tiles get the square corner piece, not the curved one (a U-shaped bulb).
    /// </summary>
    private static bool IsStreetEndBend(bool[,] roads, int x, int z)
    {
        var openings = OpeningsOf(roads, x, z);
        if (!IsCornerMask(openings)) return false;
        for (int direction = 0; direction < 4; direction++)
        {
            if (!openings[direction]) continue;
            int nextX = x + Directions[direction].x, nextZ = z + Directions[direction].y;
            var neighbourOpenings = OpeningsOf(roads, nextX, nextZ);
            if (!IsCornerMask(neighbourOpenings)) continue;
            int back = (direction + 2) % 4;   // the opposite direction (adding 2 turns it by 180 degrees)
            bool sameSides = neighbourOpenings[back];
            for (int side = 0; side < 4; side++)
                if (side != direction && side != back && openings[side] != neighbourOpenings[side]) sameSides = false;
            if (sameSides) return true;
        }
        return false;
    }

    /// <summary>
    /// True if the openings mask has exactly two openings at right angles (a corner).
    /// Two opposite openings (N and S, or E and W) are a straight, not a corner.
    /// </summary>
    private static bool IsCornerMask(bool[] openings)
    {
        int count = 0;
        foreach (var isOpen in openings) if (isOpen) count++;
        return count == 2 && !(openings[0] && openings[2]) && !(openings[1] && openings[3]);
    }

    /// <summary>
    /// Finds the piece and yaw whose openings match the connection mask exactly.
    /// It tries each piece with the same number of openings, turned 0, 90, 180 and 270 degrees.
    /// Returns null if nothing matches (or the tile has no road neighbours).
    /// </summary>
    /// <param name="mask">The openings mask from OpeningsOf (one true/false per side, N, E, S, W).</param>
    /// <returns>The model name and its yaw (turn around the vertical axis, in degrees), or null.</returns>
    private static (string model, float yaw)? PickPiece(bool[] mask)
    {
        int count = 0;   // number of open sides
        foreach (var isOpen in mask) if (isOpen) count++;
        if (count == 4) return ("road-crossroad", 0f);
        if (count == 0) return null;

        foreach (var (model, openings) in Pieces)
        {
            if (openings.Length != count) continue;
            for (int yaw = 0; yaw < 360; yaw += 90)
            {
                bool match = true;
                var rotated = new bool[4];   // the piece's openings after turning it by this yaw
                foreach (int opening in openings) rotated[Rotate(opening, yaw)] = true;
                for (int direction = 0; direction < 4; direction++)
                    if (rotated[direction] != mask[direction]) { match = false; break; }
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

    /// <summary>
    /// Direction index after rotating by yaw degrees around the Y axis (multiples of 90).
    /// "Yaw" is a turn around the vertical axis, like turning your head left or right.
    /// For example, Rotate(0, 90) is 1: north turned by 90 degrees clockwise (seen from above) is east.
    /// </summary>
    private static int Rotate(int startDirection, int yaw)
    {
        Vector3 rotatedVector = Quaternion.Euler(0, yaw, 0) * new Vector3(Directions[startDirection].x, 0, Directions[startDirection].y);
        var rotatedStep = new Vector2Int(Mathf.RoundToInt(rotatedVector.x), Mathf.RoundToInt(rotatedVector.z));
        for (int direction = 0; direction < 4; direction++) if (Directions[direction] == rotatedStep) return direction;
        return startDirection;
    }

    // ----- stage 2: sidewalks and houses -----

    /// <summary>
    /// Stage 2 menu item. Opens the saved city and adds sidewalks next to every road, a building on each free
    /// 2 x 2 lot (skyscrapers in the centre, houses at the edge), and trees on the tiles left over.
    /// Uses the scene's seed, so running it again gives the same result. Replaces any earlier sidewalks, houses and trees.
    /// </summary>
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

        if (!_modelPaths.ContainsKey("tile-low"))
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
        foreach (var groupName in new[] { "Sidewalks", "Houses", "Trees" })
        {
            var group = city.transform.Find(groupName);
            if (group != null) Object.DestroyImmediate(group.gameObject);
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
                var gridTile = new Vector2Int(x, z);
                if (roadSet.Contains(gridTile) || !NearRoad(roadSet, x, z)) continue;
                var sidewalkObject = Place("tile-low", new Vector3(x * tile, 0, z * tile), 0f, sidewalkRoot);
                sidewalkObject.name = $"Walk_{x}_{z}";
                walks++;
            }

        // Houses: 2 x 2 lots, all four tiles at least 2 tiles from any road (sidewalk and yard in front).
        var random = new System.Random(layout.Seed + 1000); // separate random stream from the roads
        var used = new bool[Size, Size];   // true for tiles already taken by a building or warehouse
        // Warehouses (Stage 1b) keep their 2 x 2 lots: no house or tree goes there.
        foreach (var lot in layout.WarehouseLots)
            for (int offsetX = 0; offsetX < 2; offsetX++)
                for (int offsetZ = 0; offsetZ < 2; offsetZ++)
                    if (lot.x + offsetX < Size && lot.y + offsetZ < Size) used[lot.x + offsetX, lot.y + offsetZ] = true;
        int houses = 0;
        for (int x = 0; x < Size - 1; x++)
            for (int z = 0; z < Size - 1; z++)
            {
                bool free = true;
                for (int offsetX = 0; offsetX < 2 && free; offsetX++)
                    for (int offsetZ = 0; offsetZ < 2 && free; offsetZ++)
                    {
                        int tileX = x + offsetX, tileZ = z + offsetZ;
                        if (used[tileX, tileZ] || roadSet.Contains(new Vector2Int(tileX, tileZ)) || NearRoad(roadSet, tileX, tileZ))
                            free = false;
                    }
                if (!free) continue;
                if (random.NextDouble() > HouseChance) continue;

                int facing = FacingRoad(roadSet, x, z);   // direction index of the nearest road; the front faces it
                if (facing < 0) continue;

                for (int offsetX = 0; offsetX < 2; offsetX++)
                    for (int offsetZ = 0; offsetZ < 2; offsetZ++)
                        used[x + offsetX, z + offsetZ] = true;

                // Straight-line distance in tiles from the town centre to this lot. It decides the building type.
                float fromCentreX = x + 0.5f - Size / 2f, fromCentreZ = z + 0.5f - Size / 2f;
                float distance = Mathf.Sqrt(fromCentreX * fromCentreX + fromCentreZ * fromCentreZ);
                string model = PickBuilding(random, distance, houseModels, commercialModels, skyscraperModels);
                var centre = new Vector3((x + 0.5f) * tile, 0, (z + 0.5f) * tile); // centre of the 2 x 2 lot
                var houseObject = PlaceFitted(model, centre, YawFacing(facing), houseRoot, tile, LotFootprint);
                houseObject.name = $"House_{x}_{z}";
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
                var gridTile = new Vector2Int(x, z);
                if (roadSet.Contains(gridTile) || used[x, z] || NearRoad(roadSet, x, z)) continue;
                if (random.NextDouble() > TreeChance) continue;

                string treeModel = treeModels[random.Next(treeModels.Length)];
                // Footprint: how many tiles wide the tree is on the ground (here 80% to 120% of TreeFootprint).
                float footprint = TreeFootprint * (0.8f + 0.4f * (float)random.NextDouble());
                float yaw = 90f * random.Next(4);   // random turn of 0, 90, 180 or 270 degrees
                var treeObject = PlaceFitted(treeModel, new Vector3(x * tile, 0, z * tile), yaw, treeRoot, tile, footprint);
                treeObject.name = $"Tree_{x}_{z}";
                trees++;
            }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log($"[CityGenerator] Stage 2 built: seed {layout.Seed}, {walks} sidewalk tiles, {houses} buildings, {trees} trees, saved {ScenePath}.");
    }

    /// <summary>The road tile the van stops on for a spot: the closest access tile (same rule as RoadNetwork.TryEntryTile).</summary>
    /// <param name="spot">The sidewalk tile of the stop.</param>
    /// <param name="entry">Set to the chosen road tile, or to (0, 0) if there is none.</param>
    /// <returns>True if the spot has at least one road tile it can be reached from.</returns>
    private static bool EntryTile(HashSet<Vector2Int> roadSet, Vector2Int spot, out Vector2Int entry)
    {
        entry = default;
        float best = float.MaxValue;
        bool found = false;
        foreach (var roadTile in RoadGraph.AccessTiles(roadSet, spot))
        {
            float distance = (roadTile - spot).sqrMagnitude;
            if (distance < best) { best = distance; entry = roadTile; found = true; }
        }
        return found;
    }

    /// <summary>Tiles (largest of the x and z gaps) from tile to the nearest 2 x 2 junction box. Large if there are none.</summary>
    /// <param name="boxes">Lower-left tile of each 2 x 2 junction box (a junction node with traffic lights).</param>
    /// <returns>0 if the tile is inside a box, otherwise the gap in tiles to the closest box.</returns>
    private static int TilesToBoxes(Vector2Int tile, List<Vector2Int> boxes)
    {
        // gapX and gapZ are 0 when the tile lines up with the box on that axis, otherwise how far outside it is.
        int best = int.MaxValue;
        foreach (var box in boxes)
        {
            int gapX = Mathf.Max(box.x - tile.x, 0, tile.x - (box.x + 1));
            int gapZ = Mathf.Max(box.y - tile.y, 0, tile.y - (box.y + 1));
            best = Mathf.Min(best, Mathf.Max(gapX, gapZ));
        }
        return best;
    }

    /// <summary>True if any of the eight tiles around (x, z) is a road (diagonal neighbours count too).</summary>
    private static bool NearRoad(HashSet<Vector2Int> roadSet, int x, int z)
    {
        for (int offsetX = -1; offsetX <= 1; offsetX++)
            for (int offsetZ = -1; offsetZ <= 1; offsetZ++)
                if (roadSet.Contains(new Vector2Int(x + offsetX, z + offsetZ))) return true;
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
        int best = -1, bestDist = int.MaxValue;   // best direction so far and its distance in tiles
        for (int direction = 0; direction < 4; direction++)
        {
            for (int step = 0; step < Size; step++)
            {
                var tile = starts[direction] + Directions[direction] * step;
                if (roadSet.Contains(tile))
                {
                    if (step < bestDist) { bestDist = step; best = direction; }
                    break;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// A "pool" of model names: every indexed model whose name passes the match test, sorted by name.
    /// Sorting keeps the order the same on every machine, so a seed always picks the same models.
    /// </summary>
    /// <param name="match">A test on the model name, for example name =&gt; name.StartsWith("building-type-").</param>
    private static List<string> PoolOf(System.Func<string, bool> match)
    {
        var pool = new List<string>();
        foreach (var name in _modelPaths.Keys)
            if (match(name)) pool.Add(name);
        pool.Sort(string.CompareOrdinal);
        return pool;
    }

    /// <summary>
    /// Picks a building type by distance from the town centre: downtown is mostly skyscrapers and commercial,
    /// the middle ring mixes commercial and houses, the outskirts are houses only.
    /// </summary>
    private static string PickBuilding(System.Random random, float distance, List<string> houses, List<string> commercial, List<string> skyscrapers)
    {
        double roll = random.NextDouble();
        if (distance <= DowntownRadius)
            return roll < 0.6 ? Pick(random, skyscrapers) : Pick(random, commercial);
        if (distance <= MidRadius)
            return roll < 0.35 ? Pick(random, commercial) : Pick(random, houses);
        return Pick(random, houses);
    }

    /// <summary>One model name from the pool, chosen at random.</summary>
    private static string Pick(System.Random random, List<string> pool) => pool[random.Next(pool.Count)];

    /// <summary>
    /// Places a model so its footprint fits the lot (LotFootprint tiles across the longer side) and its centre
    /// is on the lot centre, with the base on the ground. Models come with different pivots and sizes.
    /// </summary>
    /// <param name="lotCentre">World position (relative to parent) where the model's centre should end up.</param>
    /// <param name="yaw">Turn around the vertical axis, in degrees.</param>
    /// <param name="tile">Size of one tile in Unity units.</param>
    /// <param name="footprintTiles">How many tiles the longer side of the model should cover.</param>
    /// <returns>The placed object.</returns>
    private static GameObject PlaceFitted(string modelName, Vector3 lotCentre, float yaw, Transform parent, float tile, float footprintTiles)
    {
        // A model's pivot is the point it is placed and rotated around. It is not always at its centre,
        // so the model is measured first and the offset from pivot to centre is corrected below.
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_modelPaths[modelName]);
        var placed = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);

        // Measure the model at the origin with unit scale.
        var probe = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        probe.transform.position = Vector3.zero;
        probe.transform.rotation = Quaternion.identity;
        probe.transform.localScale = Vector3.one;
        var renderers = probe.GetComponentsInChildren<Renderer>();
        var bounds = renderers.Length > 0 ? renderers[0].bounds : new Bounds(Vector3.zero, Vector3.one);
        foreach (var childRenderer in renderers) bounds.Encapsulate(childRenderer.bounds);
        Object.DestroyImmediate(probe);

        float longest = Mathf.Max(bounds.size.x, bounds.size.z);   // longer ground side of the unscaled model
        float scale = (longest > 0.01f ? footprintTiles * tile / longest : 1f);
        // From the pivot to the middle of the model's bottom face, after scaling.
        Vector3 pivotToBase = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z) * scale;

        placed.transform.localScale = Vector3.one * scale;
        placed.transform.localRotation = Quaternion.Euler(0, yaw, 0);
        placed.transform.localPosition = lotCentre - Quaternion.Euler(0, yaw, 0) * pivotToBase;
        return placed;
    }

    /// <summary>Yaw (multiple of 90) that turns a model's default front (north, +Z) to face a direction index.</summary>
    private static float YawFacing(int direction)
    {
        for (int yaw = 0; yaw < 360; yaw += 90)
            if (Rotate(0, yaw) == direction) return yaw;
        return 0f;
    }

    // ----- stage 1b: warehouses (Docs\14, Docs\13 R5.2) -----

    private const int WarehouseCount = 4;          // the depot is one of them
    // Manhattan distance: x gap plus z gap, the distance walking along the grid with no diagonals.
    private const int WarehouseSeparation = 12;    // tiles (Manhattan) between two warehouse entries
    private const float WarehouseFootprint = 1.9f; // tiles across the longer side of the model
    private const string WarehouseModel = "low-detail-building-wide-a"; // Kenney model name used for every warehouse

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
        if (!_modelPaths.ContainsKey(WarehouseModel))
        {
            Debug.LogError($"[CityGenerator] Missing warehouse model '{WarehouseModel}' under Assets/Art.");
            return;
        }

        var oldGroup = city.transform.Find("Warehouses");
        if (oldGroup != null) Object.DestroyImmediate(oldGroup.gameObject);
        var warehouseRoot = new GameObject("Warehouses").transform;
        warehouseRoot.SetParent(city.transform);
        layout.WarehouseLots.Clear();
        layout.WarehouseEntries.Clear();
        layout.WarehouseFacing.Clear();
        layout.WarehouseSpotIndices.Clear();

        float tile = layout.Tile;
        var roads = new HashSet<Vector2Int>(layout.Roads);
        var zones = FindTurningHeads(layout);   // each dead-end turning head and the direction pointing away from the street
        var random = new System.Random(layout.Seed + 3000);
        // Fisher-Yates shuffle: walk the list from the end, swapping each item with a random earlier one (or itself).
        // Every order is equally likely, and the seeded random makes the order the same for the same seed.
        for (int i = zones.Count - 1; i > 0; i--)
        {
            int swapIndex = random.Next(i + 1);
            (zones[i], zones[swapIndex]) = (zones[swapIndex], zones[i]);
        }

        var taken = new HashSet<Vector2Int>();   // footprint tiles of the warehouses placed so far
        foreach (var (zone, outward) in zones)
        {
            if (layout.WarehouseEntries.Count >= WarehouseCount) break;
            bool tooClose = false;
            foreach (var entry in layout.WarehouseEntries)
                if (Mathf.Abs(entry.x - zone.x) + Mathf.Abs(entry.y - zone.y) < WarehouseSeparation) tooClose = true;
            if (tooClose) continue;

            // Try the footprint in line with the head first, then moved one tile sideways.
            foreach (int shift in new[] { 0, -1 })
            {
                var footprint = WarehouseTiles(zone, outward, shift);   // the 4 ground tiles the building would cover
                bool free = true;
                foreach (var footprintTile in footprint)
                {
                    if (footprintTile.x < 0 || footprintTile.y < 0 || footprintTile.x >= Size || footprintTile.y >= Size || roads.Contains(footprintTile) || taken.Contains(footprintTile))
                    {
                        free = false;
                        break;
                    }
                }
                if (!free) continue;

                int minX = int.MaxValue, minZ = int.MaxValue;
                float sumX = 0, sumZ = 0;
                foreach (var footprintTile in footprint)
                {
                    minX = Mathf.Min(minX, footprintTile.x);
                    minZ = Mathf.Min(minZ, footprintTile.y);
                    sumX += footprintTile.x;
                    sumZ += footprintTile.y;
                    taken.Add(footprintTile);
                }
                layout.WarehouseLots.Add(new Vector2Int(minX, minZ));
                layout.WarehouseEntries.Add(zone);
                layout.WarehouseFacing.Add(outward);

                // The model's front (north) faces the turning head, which is opposite to the facing.
                var centre = new Vector3(sumX / 4f * tile, 0, sumZ / 4f * tile);
                var warehouseObject = PlaceFitted(WarehouseModel, centre, YawFacing((outward + 2) % 4), warehouseRoot, tile, WarehouseFootprint);
                warehouseObject.name = $"Warehouse {layout.WarehouseEntries.Count - 1} at {zone.x},{zone.y}";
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
        var heads = new List<(Vector2Int zone, int outward)>();
        for (int i = 0; i < layout.DeadEndTiles.Count; i++)
            heads.Add((layout.DeadEndTiles[i], (layout.DeadEndBack[i] + 2) % 4));
        return heads;
    }

    /// <summary>The four tiles of a warehouse footprint: two rows deep, starting one tile beyond the turning head.</summary>
    /// <param name="zone">The turning-head road tile.</param>
    /// <param name="outward">Direction index pointing away from the street, towards the building.</param>
    /// <param name="shift">Sideways shift in tiles (0 or -1), so the 2-tile-wide building can sit either way.</param>
    private static Vector2Int[] WarehouseTiles(Vector2Int zone, int outward, int shift)
    {
        // outwardStep moves one tile away from the street; sideStep moves one tile at right angles to it.
        Vector2Int outwardStep = Directions[outward];
        Vector2Int sideStep = Directions[(outward + 1) % 4];
        return new[]
        {
            zone + outwardStep + sideStep * shift,
            zone + outwardStep + sideStep * (shift + 1),
            zone + outwardStep * 2 + sideStep * shift,
            zone + outwardStep * 2 + sideStep * (shift + 1),
        };
    }

    // ----- stage 3: depot and delivery spots -----

    private const int SpotCount = 10;        // delivery stops; the depot is one more spot
    private const int CloseRoadGap = 10;     // spots closer than this by road are "close"
    private const float CloseChance = 0.1f;  // a close pair is still accepted with this chance (soft rule)
    private const int SignalClearTiles = 3;  // a stop and its road tile stay this many tiles from a junction with lights

    /// <summary>
    /// Stage 3. Places a depot (index 0 in CityLayout.Spots, the pickup point) and SpotCount delivery stops.
    /// Spots sit on free sidewalk tiles next to a road, never inside a house lot, and follow the hard stop rules
    /// below (away from traffic lights, not at crossings, one stop per road tile). A pair closer than CloseRoadGap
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

        var oldGroup = city.transform.Find("Spots");
        if (oldGroup != null) Object.DestroyImmediate(oldGroup.gameObject);
        var spotRoot = new GameObject("Spots").transform;
        spotRoot.SetParent(city.transform);
        layout.Spots.Clear();
        layout.WarehouseSpotIndices.Clear();
        layout.SpotCandidates.Clear();
        layout.SpotRejected.Clear();

        var roadSet = new HashSet<Vector2Int>(layout.Roads);
        var houseTiles = new HashSet<Vector2Int>();   // every tile covered by a house or warehouse lot
        foreach (var house in layout.Houses)
            for (int offsetX = 0; offsetX < 2; offsetX++)
                for (int offsetZ = 0; offsetZ < 2; offsetZ++)
                    houseTiles.Add(house + new Vector2Int(offsetX, offsetZ));
        // Warehouse lots are not free either (Stage 1b).
        foreach (var lot in layout.WarehouseLots)
            for (int offsetX = 0; offsetX < 2; offsetX++)
                for (int offsetZ = 0; offsetZ < 2; offsetZ++)
                    houseTiles.Add(lot + new Vector2Int(offsetX, offsetZ));

        // Candidates: free tiles touching a road (sidewalk), outside house lots.
        var candidates = new List<Vector2Int>();
        for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++)
            {
                var gridTile = new Vector2Int(x, z);
                if (roadSet.Contains(gridTile) || houseTiles.Contains(gridTile) || !NearRoad(roadSet, x, z)) continue;
                candidates.Add(gridTile);
            }

        // Seeded shuffle, then greedy pick. Closeness is measured by road distance (RoadGraph).
        // The shuffle is a Fisher-Yates shuffle (see AddWarehouses). "Greedy" means each candidate is taken
        // as soon as it passes the rules, in shuffled order, with no going back.
        var random = new System.Random(layout.Seed + 2000);
        for (int i = candidates.Count - 1; i > 0; i--)
        {
            int swapIndex = random.Next(i + 1);
            (candidates[i], candidates[swapIndex]) = (candidates[swapIndex], candidates[i]);
        }

        var chosen = new List<Vector2Int>();   // accepted spots; index 0 is the depot
        // A distance field is a map from every road tile to its distance by road (in tiles) from one spot.
        // One is made per chosen spot, so checking how far a new candidate is from it is a quick lookup.
        var distanceFields = new List<Dictionary<Vector2Int, int>>();
        // The depot is warehouse 0 (Docs\14): its spot is the tile in front of the building.
        if (layout.WarehouseEntries.Count > 0)
        {
            var depotSpot = layout.WarehouseSpotTile(0);
            chosen.Add(depotSpot);
            distanceFields.Add(RoadGraph.DistanceField(roadSet, depotSpot));
        }
        // Hard rules for a stop (Docs\14, 2026-12-06), checked before the spacing rule:
        //   R1. The stop and the road tile the van stops on are at least SignalClearTiles from any junction with
        //       traffic lights, so the van never stops to deliver at a light or blocks its stop line.
        //   R2. The van's road tile is not inside any crossing (a junction or a corner of two streets).
        //   R3. No two stops share a road tile.
        var signalBoxes = new List<Vector2Int>();   // lower-left tile of each 2 x 2 junction that has lights
        for (int originX = 0; originX < Size; originX += RoadGraph.StreetPitch)
            for (int originZ = 0; originZ < Size; originZ += RoadGraph.StreetPitch)
            {
                int arms = 0;   // number of streets leaving this junction; 3 or more means it has lights
                foreach (bool arm in RoadGraph.SignalArms(roadSet, new Vector2Int(originX, originZ))) if (arm) arms++;
                if (arms >= 3) signalBoxes.Add(new Vector2Int(originX, originZ));
            }
        var usedEntries = new HashSet<Vector2Int>();   // road tiles already used by a stop (rule R3)
        if (chosen.Count > 0 && EntryTile(roadSet, chosen[0], out var depotEntry)) usedEntries.Add(depotEntry);
        int rejectedSignal = 0, rejectedCrossing = 0, rejectedShared = 0;   // counts for the log, one per rule

        // Record which sidewalk tiles pass the hard rules, for the P debug view (same checks as below).
        // SpotCandidates are the legal tiles and SpotRejected the ones that break R1 or R2.
        // IsStreetLine(x) and IsStreetLine(z) both true means the tile lies where two streets cross.
        foreach (var candidate in candidates)
        {
            bool legal = EntryTile(roadSet, candidate, out var roadTile)
                         && TilesToBoxes(candidate, signalBoxes) >= SignalClearTiles && TilesToBoxes(roadTile, signalBoxes) >= SignalClearTiles
                         && !(RoadGraph.IsStreetLine(roadTile.x) && RoadGraph.IsStreetLine(roadTile.y));
            (legal ? layout.SpotCandidates : layout.SpotRejected).Add(candidate);
        }

        foreach (var candidate in candidates)
        {
            if (chosen.Count >= SpotCount + 1) break;
            if (!EntryTile(roadSet, candidate, out var entry)) continue;
            if (TilesToBoxes(candidate, signalBoxes) < SignalClearTiles || TilesToBoxes(entry, signalBoxes) < SignalClearTiles)
            {
                rejectedSignal++;
                continue;
            }
            if (RoadGraph.IsStreetLine(entry.x) && RoadGraph.IsStreetLine(entry.y))
            {
                rejectedCrossing++;
                continue;
            }
            if (usedEntries.Contains(entry))
            {
                rejectedShared++;
                continue;
            }
            // Soft spacing rule: a spot close by road to one already chosen is usually skipped.
            bool close = false;
            foreach (var distanceField in distanceFields)
                if (RoadGraph.RoadDistance(distanceField, roadSet, candidate) < CloseRoadGap) { close = true; break; }
            if (close && random.NextDouble() > CloseChance) continue;
            chosen.Add(candidate);
            usedEntries.Add(entry);
            distanceFields.Add(RoadGraph.DistanceField(roadSet, candidate));
        }
        Debug.Log($"[CityGenerator] Stop rules: rejected {rejectedSignal} near traffic lights, {rejectedCrossing} at crossings, " +
                  $"{rejectedShared} sharing a road tile.");
        if (chosen.Count < SpotCount + 1)
            Debug.LogWarning($"[CityGenerator] Only {chosen.Count} of {SpotCount + 1} spots placed.");

        var depotMaterial = MakeMaterial("Depot", new Color(0.2f, 0.45f, 0.95f));
        var stopMaterial = MakeMaterial("Stop", new Color(0.95f, 0.5f, 0.1f));
        for (int spotIndex = 0; spotIndex < chosen.Count; spotIndex++)
        {
            var spot = chosen[spotIndex];
            bool isDepot = spotIndex == 0;
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            marker.name = isDepot ? "Depot" : $"Stop_{spotIndex:00}";
            marker.transform.SetParent(spotRoot);
            marker.transform.localPosition = new Vector3(spot.x * tile, 0.5f, spot.y * tile);
            marker.transform.localScale = new Vector3(0.35f, 0.5f, 0.35f);
            marker.GetComponent<Renderer>().sharedMaterial = isDepot ? depotMaterial : stopMaterial;
            Object.DestroyImmediate(marker.GetComponent<Collider>());
            layout.Spots.Add(spot);
        }

        // Warehouses are spots too (Docs\14). Warehouse 0 is the depot above; the others come after the stops.
        var warehouseMaterial = MakeMaterial("Warehouse", new Color(0.6f, 0.3f, 0.7f));
        for (int warehouseIndex = 0; warehouseIndex < layout.WarehouseEntries.Count; warehouseIndex++)
        {
            if (warehouseIndex == 0)
            {
                layout.WarehouseSpotIndices.Add(0);
                continue;
            }
            var spot = layout.WarehouseSpotTile(warehouseIndex);
            var marker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            marker.name = $"Warehouse_{warehouseIndex}";
            marker.transform.SetParent(spotRoot);
            marker.transform.localPosition = new Vector3(spot.x * tile, 0.5f, spot.y * tile);
            marker.transform.localScale = new Vector3(0.35f, 0.5f, 0.35f);
            marker.GetComponent<Renderer>().sharedMaterial = warehouseMaterial;
            Object.DestroyImmediate(marker.GetComponent<Collider>());
            layout.WarehouseSpotIndices.Add(layout.Spots.Count);
            layout.Spots.Add(spot);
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
        foreach (var house in layout.Houses)
            for (int offsetX = 0; offsetX < 2; offsetX++)
                for (int offsetZ = 0; offsetZ < 2; offsetZ++)
                    houseTiles.Add(house + new Vector2Int(offsetX, offsetZ));

        var candidates = new List<Vector2Int>();
        for (int x = 0; x < Size; x++)
            for (int z = 0; z < Size; z++)
            {
                var gridTile = new Vector2Int(x, z);
                if (roadSet.Contains(gridTile) || houseTiles.Contains(gridTile) || !NearRoad(roadSet, x, z)) continue;
                candidates.Add(gridTile);
            }

        Debug.Log($"[SpotCapacity] seed {layout.Seed}, candidate tiles {candidates.Count}");
        // For each minimum road gap, run the same seeded shuffle and greedy pick and count how many spots fit.
        foreach (int gap in new[] { 6, 8, 10, 12, 15 })
        {
            var random = new System.Random(layout.Seed + 2000);
            var shuffled = new List<Vector2Int>(candidates);
            for (int i = shuffled.Count - 1; i > 0; i--)
            {
                int swapIndex = random.Next(i + 1);
                (shuffled[i], shuffled[swapIndex]) = (shuffled[swapIndex], shuffled[i]);
            }
            var chosen = new List<Vector2Int>();
            var distanceFields = new List<Dictionary<Vector2Int, int>>();
            foreach (var candidate in shuffled)
            {
                bool farEnough = true;
                foreach (var distanceField in distanceFields)
                    if (RoadGraph.RoadDistance(distanceField, roadSet, candidate) < gap) { farEnough = false; break; }
                if (!farEnough) continue;
                chosen.Add(candidate);
                distanceFields.Add(RoadGraph.DistanceField(roadSet, candidate));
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
        const float lineHeight = 0.3f;           // just above the street surface, so the lines are not hidden
        const float linkWidth = 0.04f;  // thin line (about 0.5% of a tile)
        const float arrowLength = 0.12f;      // arrowhead length along the link, in Unity units
        const float arrowHalfWidth = 0.07f;   // half the width of the arrowhead's back edge
        const float laneOffset = 0.2f;  // lanes are drawn on the left of travel (left-hand traffic)

        // The overlay is one mesh built by hand. A mesh is a list of vertices (corner points) and a list of
        // triangles. Each triangle is three numbers that point into the vertex list.
        var linkVertices = new List<Vector3>(); var linkTriangles = new List<int>();

        // Local helper: the world position of a tile's centre, raised to lineHeight.
        Vector3 TileCentre(int x, int z) => new Vector3(x * tile, lineHeight, z * tile);

        // Directed lane links, drawn on the left of travel, each with an arrowhead.
        var allowed = OneWayRules.Build(roads, out _); // same directed rules the van uses
        foreach (var road in layout.Roads)
        {
            foreach (var direction in new[] { new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0) })
            {
                var next = road + direction;
                if (!allowed.Contains((road, next))) continue;
                // (-dz, 0, dx) is the travel direction turned 90 degrees to the left.
                Vector3 left = new Vector3(-direction.y, 0, direction.x) * laneOffset;
                Vector3 start = TileCentre(road.x, road.y) + left, end = TileCentre(next.x, next.y) + left;
                AddRibbon(linkVertices, linkTriangles, start, end, linkWidth);
                AddArrowhead(linkVertices, linkTriangles, (start + end) * 0.5f, new Vector3(direction.x, 0, direction.y), arrowLength, arrowHalfWidth);
            }
        }

        RemoveOldRoadGraphOverlay(city.transform); // an old build (white nodes, magenta links) must not stay in the scene
        var overlay = new GameObject("RoadGraphDebug");
        overlay.transform.SetParent(city.transform, false);
        overlay.SetActive(false); // saved hidden; RoadGraphOverlay turns it on with G
        if (city.GetComponent<RoadGraphOverlay>() == null) city.AddComponent<RoadGraphOverlay>(); // press G in Play mode

        // UInt32 indices allow more than 65,535 vertices in one mesh (the default limit).
        var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, name = "RoadGraph" };
        mesh.SetVertices(linkVertices);
        mesh.SetTriangles(linkTriangles, 0);
        mesh.RecalculateBounds();

        overlay.AddComponent<MeshFilter>().sharedMesh = mesh;
        var overlayRenderer = overlay.AddComponent<MeshRenderer>();
        overlayRenderer.sharedMaterials = new[] { MakeUnlit("RoadLinks", new Color(1f, 0.85f, 0.1f)) };
        overlayRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        overlayRenderer.receiveShadows = false;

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

    /// <summary>A small triangle pointing along direction, centred on mid (the arrowhead of one lane link).</summary>
    /// <param name="vertices">The mesh's vertex list. Three corner points are added to it.</param>
    /// <param name="triangles">The mesh's triangle list. One triangle (three vertex indices) is added to it.</param>
    /// <param name="direction">Unit vector the arrow points along.</param>
    /// <param name="length">Distance from mid to the tip.</param>
    /// <param name="halfWidth">Half the width of the arrow's back edge.</param>
    private static void AddArrowhead(List<Vector3> vertices, List<int> triangles, Vector3 mid, Vector3 direction, float length, float halfWidth)
    {
        // side is at right angles to the direction, lying flat on the ground (cross product with "up").
        Vector3 side = Vector3.Cross(Vector3.up, direction);
        AddTriangle(vertices, triangles, mid + direction * length, mid - direction * (length * 0.6f) + side * halfWidth, mid - direction * (length * 0.6f) - side * halfWidth);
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

        // Tile kinds by number of road neighbours: 1 = dead end, 2 = straight or corner, 3 or 4 = junction.
        int dead = 0, corner = 0, straight = 0, junction = 0;
        foreach (var road in layout.Roads)
        {
            int roadNeighbours = 0;
            foreach (var direction in new[] { new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0) })
                if (roads.Contains(road + direction)) roadNeighbours++;
            if (roadNeighbours == 1) dead++;
            else if (roadNeighbours >= 3) junction++;
            else if (roadNeighbours == 2)
            {
                bool horizontal = roads.Contains(road + new Vector2Int(1, 0)) && roads.Contains(road + new Vector2Int(-1, 0));
                bool vertical = roads.Contains(road + new Vector2Int(0, 1)) && roads.Contains(road + new Vector2Int(0, -1));
                if (horizontal || vertical) straight++; else corner++;
            }
        }
        Debug.Log($"[Benchmark] road tiles {layout.Roads.Count}: junctions {junction}, dead ends {dead}, corners {corner}, straights {straight}. Decision nodes = {junction + dead}.");

        // Distance matrix between the placed spots (depot first), by road distance.
        int spotCount = layout.Spots.Count;
        var distanceFields = new List<Dictionary<Vector2Int, int>>();
        foreach (var spot in layout.Spots) distanceFields.Add(RoadGraph.DistanceField(roads, spot));
        // distances[a, b] is the road distance in tiles from spot a to spot b. 1e9 marks "no route".
        var distances = new double[spotCount, spotCount];
        for (int fromSpot = 0; fromSpot < spotCount; fromSpot++)
            for (int toSpot = 0; toSpot < spotCount; toSpot++)
            {
                if (fromSpot == toSpot) { distances[fromSpot, toSpot] = 0; continue; }
                int roadDistance = RoadGraph.RoadDistance(distanceFields[fromSpot], roads, layout.Spots[toSpot]);
                distances[fromSpot, toSpot] = roadDistance == int.MaxValue ? 1e9 : roadDistance;
            }

        // Time one ACO run. Seed 2026 makes it repeatable; RoutesPerRound is the number of ants per round.
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var optimizer = new DeliveryRouting.AntColonyOptimizer(2026) { RoutesPerRound = 50, Rounds = 200 };
        var tour = optimizer.Solve(distances, 0);
        stopwatch.Stop();
        Debug.Log($"[Benchmark] ACO on {spotCount} spots (50 ants, 200 iterations): {stopwatch.ElapsedMilliseconds} ms, best road length {optimizer.BestLength} tiles, tour {string.Join(" > ", tour)}.");
    }

    /// <summary>
    /// A flat strip of the given width from start to end, lying at the same height.
    /// A "ribbon" here is one rectangle (four vertices, two triangles) used to draw a thick line.
    /// </summary>
    private static void AddRibbon(List<Vector3> vertices, List<int> triangles, Vector3 start, Vector3 end, float width)
    {
        Vector3 direction = (end - start).normalized;   // unit vector from start to end
        Vector3 side = Vector3.Cross(Vector3.up, direction) * (width * 0.5f);   // half-width step at right angles, on the ground
        AddQuad(vertices, triangles, start - side, start + side, end + side, end - side);
    }

    /// <summary>
    /// Adds one triangle (corners p0, p1, p2) to the mesh lists. The triangle list stores the positions
    /// of the three new vertices in the vertex list.
    /// </summary>
    private static void AddTriangle(List<Vector3> vertices, List<int> triangles, Vector3 p0, Vector3 p1, Vector3 p2)
    {
        int first = vertices.Count;   // index the first new vertex will have
        vertices.Add(p0); vertices.Add(p1); vertices.Add(p2);
        triangles.AddRange(new[] { first, first + 1, first + 2 });
    }

    /// <summary>
    /// Adds a four-cornered shape (p0 to p3, in order around the edge) to the mesh lists, as two triangles
    /// that share the p0 to p2 diagonal.
    /// </summary>
    private static void AddQuad(List<Vector3> vertices, List<int> triangles, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
    {
        int first = vertices.Count;
        vertices.Add(p0); vertices.Add(p1); vertices.Add(p2); vertices.Add(p3);
        triangles.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
    }

    /// <summary>Flat colour material that ignores lights and draws both sides.</summary>
    private static Material MakeUnlit(string name, Color color)
    {
        var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
        var material = new Material(shader) { name = name };
        material.color = color;
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        if (material.HasProperty("_Cull")) material.SetFloat("_Cull", 0);   // 0 = no culling, so both sides are drawn
        return material;
    }

    // ----- helpers -----

    /// <summary>
    /// Makes a disabled camera at position, looking at lookAt. Used by Stage 1 for the four fixed views.
    /// </summary>
    /// <param name="fieldOfView">Vertical view angle in degrees (perspective cameras only).</param>
    /// <param name="orthographic">True for a flat map view with no perspective, looking straight down.</param>
    /// <param name="orthographicSize">Half the height of the area an orthographic camera shows, in Unity units.</param>
    private static Camera MakeCamera(string name, Vector3 position, Vector3 lookAt, float fieldOfView, bool orthographic, float orthographicSize)
    {
        var cameraObject = new GameObject(name);
        cameraObject.transform.position = position;
        cameraObject.transform.LookAt(lookAt);
        var newCamera = cameraObject.AddComponent<Camera>();
        newCamera.clearFlags = CameraClearFlags.SolidColor;
        newCamera.backgroundColor = new Color(0.55f, 0.72f, 0.86f);
        newCamera.orthographic = orthographic;
        if (orthographic)
        {
            newCamera.orthographicSize = orthographicSize;
            cameraObject.transform.rotation = Quaternion.Euler(90, 0, 0);
        }
        else newCamera.fieldOfView = fieldOfView;
        newCamera.enabled = false;
        return newCamera;
    }

    /// <summary>
    /// Places a model as-is (no scaling) at position under parent, turned by yaw degrees.
    /// It stays linked to its prefab, so changes to the model file show up in the scene.
    /// </summary>
    private static GameObject Place(string modelName, Vector3 position, float yaw, Transform parent)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_modelPaths[modelName]);
        var placed = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        placed.transform.localPosition = position;
        placed.transform.localRotation = Quaternion.Euler(0, yaw, 0);
        return placed;
    }

    /// <summary>
    /// Width (x size) of a model in Unity units, measured from a temporary copy that is then deleted.
    /// Stage 1 uses the straight road piece's width as the tile size. Returns 1 if it cannot be measured.
    /// </summary>
    private static float MeasureWidth(string modelName)
    {
        // A Renderer's bounds is the box around what it draws. Encapsulate grows one box to include another.
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(_modelPaths[modelName]);
        var probe = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        var renderers = probe.GetComponentsInChildren<Renderer>();
        float width = 1f;
        if (renderers.Length > 0)
        {
            var bounds = renderers[0].bounds;
            foreach (var childRenderer in renderers) bounds.Encapsulate(childRenderer.bounds);
            if (bounds.size.x > 0.01f) width = bounds.size.x;
        }
        Object.DestroyImmediate(probe);
        return width;
    }

    /// <summary>A plain lit material of one colour (URP Lit, or Standard if URP is missing). Used for the ground and markers.</summary>
    private static Material MakeMaterial(string name, Color color)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        var material = new Material(shader) { name = name };
        material.color = color;
        return material;
    }

    /// <summary>
    /// Fills _modelPaths by finding every .fbx file under Assets/Art. The key is the file name without
    /// its extension. If two files share a name, the first one found is kept. Every stage calls this first.
    /// </summary>
    private static void IndexModels()
    {
        _modelPaths = new Dictionary<string, string>();
        string artRoot = Path.Combine(Application.dataPath, "Art");
        if (!Directory.Exists(artRoot)) return;
        foreach (var file in Directory.GetFiles(artRoot, "*.fbx", SearchOption.AllDirectories))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (_modelPaths.ContainsKey(name)) continue;
            _modelPaths[name] = "Assets" + file.Substring(Application.dataPath.Length).Replace('\\', '/');
        }
    }
}
