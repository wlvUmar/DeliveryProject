using System.Collections.Generic;
using System.IO;
using System.Text;
using DeliveryRouting;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Writes the city as a text map and a short index, so a language model can read the whole layout at once.
// Output: Docs/data/city-map.txt (next to the other docs in the project).
// The export reads the scene that is open in the editor. The header says whether that scene has unsaved changes.
/// <summary>
/// Editor tool that writes the open city as plain text files in Docs/data: a character map of every tile
/// (city-map.txt) and the allowed driving directions on every road tile (lane-links.txt).
/// Run it from the Delivery menu after the city is built. It only reads the scene; it changes nothing.
/// </summary>
public static class CityTextExporter
{
    private const string CityName = "DeliveryCity";   // name of the city's root object in the scene
    // Block size for the CELLS summary: the map is split into 15 x 15 tile blocks and each block gets counts.
    // It matched the old avenue spacing; the current street spacing is RoadGraph.StreetPitch (9).
    private const int CellSize = 15;

    /// <summary>
    /// Menu item. Builds a grid of characters, one per tile (road, house, tree, stop and so on), and writes it
    /// with a legend, per-block counts and lists to Docs/data/city-map.txt.
    /// </summary>
    [MenuItem("Delivery/Export - City as text map (open scene)")]
    public static void Export()
    {
        var city = GameObject.Find(CityName);
        if (city == null)
        {
            Debug.LogError("[CityText] No DeliveryCity in the open scene.");
            return;
        }

        var layout = city.GetComponent<CityLayout>();
        if (layout == null)
        {
            Debug.LogError("[CityText] DeliveryCity has no CityLayout.");
            return;
        }

        int mapSize = layout.Size;   // tiles per side
        float tile = layout.Tile;    // size of one tile in Unity units
        var grid = new char[mapSize, mapSize];   // grid[x, z] is the character printed for that tile
        for (int x = 0; x < mapSize; x++)
            for (int z = 0; z < mapSize; z++)
                grid[x, z] = ' ';

        // Sidewalks, houses, roads first. Later layers overwrite earlier ones.
        var sidewalks = ChildTiles(city, "Sidewalks");
        foreach (var sidewalk in sidewalks) Put(grid, sidewalk, '.');

        foreach (var origin in layout.Houses)
            for (int offsetX = 0; offsetX < 2; offsetX++)
                for (int offsetZ = 0; offsetZ < 2; offsetZ++)
                    Put(grid, new Vector2Int(origin.x + offsetX, origin.y + offsetZ), 'H');

        foreach (var road in layout.Roads)
        {
            char symbol = IsAvenue(road) ? (TrafficSignals.IsSignalTile(road) ? 'S' : 'A') : 'R';
            Put(grid, road, symbol);
        }

        var trees = ChildTiles(city, "Trees");
        foreach (var tree in trees) Put(grid, tree, 'T');

        var lamps = ChildTiles(city, "StreetLights");
        foreach (var lamp in lamps) Put(grid, lamp, 'l');

        var posts = ChildTiles(city, "TrafficLights");
        foreach (var post in posts) Put(grid, post, 'P');

        for (int stopIndex = 1; stopIndex < layout.Spots.Count; stopIndex++)
            Put(grid, layout.Spots[stopIndex], StopSymbol(stopIndex));
        if (layout.Spots.Count > 0) Put(grid, layout.Spots[0], 'D');

        var text = new StringBuilder();
        WriteHeader(text, layout, city, tile);
        WriteLegend(text);
        WriteMap(text, grid, mapSize);
        WriteCells(text, layout, sidewalks, trees, lamps, posts);
        WriteSpots(text, layout);
        WriteList(text, "Traffic posts", posts);
        WriteList(text, "Street lamps", lamps);

        string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Docs", "data"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "city-map.txt");
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));

        Debug.Log($"[CityText] Wrote {path}. Roads {layout.Roads.Count}, houses {layout.Houses.Count}, " +
                  $"sidewalks {sidewalks.Count}, trees {trees.Count}, posts {posts.Count}, lamps {lamps.Count}, " +
                  $"spots {layout.Spots.Count}.");
    }

    // Writes which steps the van may take from every road tile, using the same rules as RoadNetwork.
    // Output: Docs/data/lane-links.txt. Each tile lists its allowed exits (N, E, S, W).
    /// <summary>
    /// Menu item. For every road tile, lists the neighbouring tiles the van may drive to (its "exits"),
    /// draws them as arrows on a map, and writes the result to Docs/data/lane-links.txt.
    /// </summary>
    [MenuItem("Delivery/Export - Lane directions as text (open scene)")]
    public static void ExportLanes()
    {
        var city = GameObject.Find(CityName);
        if (city == null)
        {
            Debug.LogError("[CityText] No DeliveryCity in the open scene.");
            return;
        }
        var layout = city.GetComponent<CityLayout>();
        if (layout == null)
        {
            Debug.LogError("[CityText] DeliveryCity has no CityLayout.");
            return;
        }

        var roads = RoadGraph.RoadSet(layout);
        // allowed: every permitted one-tile move as a (from, to) pair. stats: counts the rule builder reports.
        var allowed = OneWayRules.Build(roads, out var stats);

        // N, E, S, W in order. North is +z, east is +x.
        var directions = new[] { new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0) };
        var directionNames = new[] { "N", "E", "S", "W" };
        var arrows = new[] { '^', '>', 'v', '<' };

        // Road tiles sorted by x, then by z, so the file lists them in a fixed order.
        var tiles = new List<Vector2Int>(roads);
        tiles.Sort((first, second) => first.x != second.x ? first.x.CompareTo(second.x) : first.y.CompareTo(second.y));

        int mapSize = layout.Size;
        var grid = new char[mapSize, mapSize];
        for (int x = 0; x < mapSize; x++)
            for (int z = 0; z < mapSize; z++)
                grid[x, z] = ' ';

        // Counters for the totals line. A "link" is one allowed move from a tile to a neighbour.
        int links = 0, deadEnds = 0, noExit = 0, junctions = 0;
        var text = new StringBuilder();
        text.AppendLine("LANE DIRECTIONS (the rules the van obeys, from RoadNetwork / OneWayRules)");
        text.AppendLine($"Scene: {EditorSceneManager.GetActiveScene().name}  |  unsaved changes: {(EditorSceneManager.GetActiveScene().isDirty ? "YES" : "no")}");
        text.AppendLine($"Seed {layout.Seed}. Road tiles {tiles.Count}. Directed links allowed: counted below.");
        text.AppendLine($"Generator stats: one-way links {stats.OneWayEdges}, two-way spur links {stats.TwoWayEdges}, conflicts {stats.Conflicts}, unattached tiles {stats.Unreached}.");
        text.AppendLine();
        text.AppendLine("MAP  (one character per road tile)");
        text.AppendLine("  ^ > v <  one allowed exit, the arrow shows it");
        text.AppendLine("  +        two or more allowed exits (junction or lane crossing)");
        text.AppendLine("  !        no allowed exit (the van cannot leave this tile: a bug if it appears)");
        text.AppendLine("  S        signal crossing tile (see the signal list below)");
        text.AppendLine();

        foreach (var tile in tiles)
        {
            int outs = 0, outIndex = -1;   // number of allowed exits, and the direction of the last one found
            for (int direction = 0; direction < 4; direction++)
            {
                if (allowed.Contains((tile, tile + directions[direction]))) { outs++; outIndex = direction; }
            }
            links += outs;
            if (outs == 0) noExit++;
            // A dead end is a local street tile with one exit. Avenue lane tiles always have one exit, so skip them.
            if (outs == 1 && !IsAvenue(tile)) deadEnds++;
            if (outs >= 2) junctions++;

            char symbol = outs == 0 ? '!' : outs == 1 ? arrows[outIndex] : '+';
            if (TrafficSignals.IsSignalTile(tile) && outs >= 2) symbol = 'S';
            grid[tile.x, tile.y] = symbol;
        }

        // Map: north at the top, same layout as the city map.
        text.AppendLine("MAP (north at top)");
        var header = new StringBuilder("      ");
        for (int x = 0; x < mapSize; x++) header.Append(x % 10);
        text.AppendLine(header.ToString() + "   <- x");
        for (int z = mapSize - 1; z >= 0; z--)
        {
            var row = new StringBuilder();
            row.Append(z.ToString().PadLeft(4)).Append("  ");
            for (int x = 0; x < mapSize; x++) row.Append(grid[x, z]);
            text.AppendLine(row.ToString());
        }
        text.AppendLine();

        text.AppendLine($"Totals: directed links {links}, local dead-end tiles {deadEnds}, junction tiles {junctions}, tiles with no exit {noExit}.");
        text.AppendLine();

        text.AppendLine("TILE EXITS  x,z : exits (N E S W)");
        foreach (var tile in tiles)
        {
            var exits = new StringBuilder();
            for (int direction = 0; direction < 4; direction++)
            {
                if (allowed.Contains((tile, tile + directions[direction]))) exits.Append(directionNames[direction]);
            }
            text.AppendLine($"  {tile.x},{tile.y} : {(exits.Length == 0 ? "none" : exits.ToString())}");
        }
        text.AppendLine();

        text.AppendLine("SIGNAL CROSSINGS (avenue crossing tiles; the 2 x 2 block is one crossing)");
        var crossings = new List<Vector2Int>();
        foreach (var tile in tiles)
        {
            if (!TrafficSignals.IsSignalTile(tile)) continue;
            if (tile.x % RoadGraph.StreetPitch == 0 && tile.y % RoadGraph.StreetPitch == 0) crossings.Add(tile);
        }
        foreach (var crossing in crossings)
        {
            text.AppendLine($"  crossing at ({crossing.x},{crossing.y}) to ({crossing.x + 1},{crossing.y + 1})");
        }
        text.AppendLine($"  total crossings: {crossings.Count}");
        text.AppendLine();

        string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Docs", "data"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "lane-links.txt");
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));

        Debug.Log($"[CityText] Wrote {path}. Road tiles {tiles.Count}, directed links {links}, " +
                  $"dead-end tiles {deadEnds}, tiles with no exit {noExit}, signal crossings {crossings.Count}.");
    }

    /// <summary>True if the tile lies on a lattice street line (x or z % StreetPitch is 0 or 1).</summary>
    private static bool IsAvenue(Vector2Int tile)
    {
        return RoadGraph.IsStreetLine(tile.x) || RoadGraph.IsStreetLine(tile.y);
    }

    /// <summary>The single map character for a delivery stop: '1' to '9', then 'a' for 10, 'b' for 11 and so on.</summary>
    private static char StopSymbol(int stopIndex)
    {
        // Stops 1 to 9 use digits. Stop 10 uses a letter, so each stop still has one character.
        if (stopIndex <= 9) return (char)('0' + stopIndex);
        return (char)('a' + stopIndex - 10);
    }

    /// <summary>Writes symbol into the grid at tile. Tiles outside the grid are ignored.</summary>
    private static void Put(char[,] grid, Vector2Int tile, char symbol)
    {
        if (tile.x < 0 || tile.y < 0 || tile.x >= grid.GetLength(0) || tile.y >= grid.GetLength(1)) return;
        grid[tile.x, tile.y] = symbol;
    }

    /// <summary>
    /// The tile of every child object under the city's group named groupName (for example "Trees").
    /// Each child's position is turned into a tile by dividing by the tile size and rounding.
    /// Returns an empty list if the group does not exist.
    /// </summary>
    private static List<Vector2Int> ChildTiles(GameObject city, string groupName)
    {
        var result = new List<Vector2Int>();
        var group = city.transform.Find(groupName);
        if (group == null) return result;

        float tile = city.GetComponent<CityLayout>().Tile;
        foreach (Transform child in group)
        {
            // InverseTransformPoint turns a world position into a position relative to the city object.
            Vector3 local = city.transform.InverseTransformPoint(child.position);
            result.Add(new Vector2Int(Mathf.RoundToInt(local.x / tile), Mathf.RoundToInt(local.z / tile)));
        }
        return result;
    }

    /// <summary>Writes the title lines: scene name, unsaved-changes flag, seed, size and how to read coordinates.</summary>
    private static void WriteHeader(StringBuilder text, CityLayout layout, GameObject city, float tile)
    {
        var scene = EditorSceneManager.GetActiveScene();
        text.AppendLine("CITY MAP (text export of the DeliveryCity layout)");
        text.AppendLine($"Scene: {scene.name}  |  unsaved changes: {(scene.isDirty ? "YES (this map shows the open scene, not the saved file)" : "no")}");
        text.AppendLine($"Seed: {layout.Seed}  |  Size: {layout.Size} x {layout.Size} tiles  |  Tile width: {tile} units");
        text.AppendLine("Coordinates are (x, z) tile indices from 0 to Size-1. x runs east, z runs north.");
        text.AppendLine("The map is printed with north at the top. Each row is one z value. Each column is one x value.");
        text.AppendLine();
    }

    /// <summary>Writes the key that explains each map character.</summary>
    private static void WriteLegend(StringBuilder text)
    {
        text.AppendLine("LEGEND (one character per tile; if several things share a tile, the one listed first wins)");
        text.AppendLine("  D      depot (delivery spot 0)");
        text.AppendLine("  1-9    delivery stop 1 to 9");
        text.AppendLine("  a      delivery stop 10 (a = 10, b = 11, ...)");
        text.AppendLine("  S      signal crossing (avenue crossing with traffic lights)");
        text.AppendLine("  A      avenue (two-lane road)");
        text.AppendLine("  R      local street (one tile wide)");
        text.AppendLine("  P      traffic post");
        text.AppendLine("  l      street lamp");
        text.AppendLine("  T      tree");
        text.AppendLine("  H      house lot (2 x 2 tiles; all four tiles are marked H)");
        text.AppendLine("  .      sidewalk");
        text.AppendLine("  (space) empty ground");
        text.AppendLine();
    }

    /// <summary>
    /// Writes the character grid with north at the top. Two header rows give the tens and units digit of x,
    /// and each row starts with its z value.
    /// </summary>
    private static void WriteMap(StringBuilder text, char[,] grid, int mapSize)
    {
        text.AppendLine("MAP");
        var header = new StringBuilder("      ");
        for (int x = 0; x < mapSize; x++) header.Append(x / 10 == 0 ? " " : (x / 10).ToString());
        text.AppendLine(header.ToString());
        header.Clear();
        header.Append("      ");
        for (int x = 0; x < mapSize; x++) header.Append(x % 10);
        text.AppendLine(header.ToString() + "   <- x");

        for (int z = mapSize - 1; z >= 0; z--)
        {
            var row = new StringBuilder();
            row.Append(z.ToString().PadLeft(4)).Append("  ");
            for (int x = 0; x < mapSize; x++) row.Append(grid[x, z]);
            text.AppendLine(row.ToString());
        }
        text.AppendLine("  ^ z (north is up)");
        text.AppendLine();
    }

    /// <summary>
    /// Writes one line per CellSize x CellSize block of the map, with counts of roads, signals, houses,
    /// trees, lamps and posts inside it. Gives a quick overview without reading the whole map.
    /// </summary>
    private static void WriteCells(StringBuilder text, CityLayout layout,
        List<Vector2Int> sidewalks, List<Vector2Int> trees, List<Vector2Int> lamps, List<Vector2Int> posts)
    {
        int mapSize = layout.Size;
        int cells = (mapSize + CellSize - 1) / CellSize;   // blocks per side, rounded up so the edge is covered
        text.AppendLine($"CELLS (the city in {CellSize} x {CellSize} tile blocks; each block shows counts)");
        text.AppendLine("cell (cx,cz)  x range   z range   local roads  avenue tiles  signals  house lots  trees  lamps  posts");
        for (int cellZ = cells - 1; cellZ >= 0; cellZ--)
        {
            for (int cellX = 0; cellX < cells; cellX++)
            {
                int minX = cellX * CellSize, maxX = Mathf.Min(mapSize, minX + CellSize) - 1;
                int minZ = cellZ * CellSize, maxZ = Mathf.Min(mapSize, minZ + CellSize) - 1;
                // Local helper: true if the tile is inside the current block.
                bool Inside(Vector2Int tile) => tile.x >= minX && tile.x <= maxX && tile.y >= minZ && tile.y <= maxZ;

                int localRoads = 0, avenueTiles = 0, signals = 0;
                foreach (var road in layout.Roads)
                {
                    if (!Inside(road)) continue;
                    if (IsAvenue(road)) { avenueTiles++; if (TrafficSignals.IsSignalTile(road)) signals++; }
                    else localRoads++;
                }
                int houses = 0;
                foreach (var house in layout.Houses) if (Inside(house)) houses++;
                int treeCount = 0; foreach (var tree in trees) if (Inside(tree)) treeCount++;
                int lampCount = 0; foreach (var lamp in lamps) if (Inside(lamp)) lampCount++;
                int postCount = 0; foreach (var post in posts) if (Inside(post)) postCount++;

                text.AppendLine($"({cellX},{cellZ})         {minX,2}-{maxX,-2}   {minZ,2}-{maxZ,-2}   {localRoads,11}  {avenueTiles,12}  {signals,7}  {houses,10}  {treeCount,5}  {lampCount,5}  {postCount,5}");
            }
        }
        text.AppendLine($"Totals: local roads and avenues from the layout; sidewalks {sidewalks.Count}, trees {trees.Count}, lamps {lamps.Count}, posts {posts.Count}, house lots {layout.Houses.Count}.");
        text.AppendLine();
    }

    /// <summary>Writes the tile of the depot (spot 0) and of every delivery stop.</summary>
    private static void WriteSpots(StringBuilder text, CityLayout layout)
    {
        text.AppendLine("DELIVERY SPOTS");
        for (int spotIndex = 0; spotIndex < layout.Spots.Count; spotIndex++)
        {
            string label = spotIndex == 0 ? "depot" : $"stop {spotIndex:00}";
            text.AppendLine($"  {label}: ({layout.Spots[spotIndex].x}, {layout.Spots[spotIndex].y})");
        }
        text.AppendLine();
    }

    /// <summary>Writes a titled list of tiles, ten per line.</summary>
    private static void WriteList(StringBuilder text, string title, List<Vector2Int> items)
    {
        text.AppendLine($"{title.ToUpper()} ({items.Count}) as (x,z), ten per line");
        var line = new StringBuilder("  ");
        for (int i = 0; i < items.Count; i++)
        {
            line.Append($"({items[i].x},{items[i].y}) ");
            if ((i + 1) % 10 == 0) { text.AppendLine(line.ToString().TrimEnd()); line.Clear().Append("  "); }
        }
        if (line.Length > 2) text.AppendLine(line.ToString().TrimEnd());
        text.AppendLine();
    }
}
