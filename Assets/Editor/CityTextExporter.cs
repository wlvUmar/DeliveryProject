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
public static class CityTextExporter
{
    private const string CityName = "DeliveryCity";
    private const int CellSize = 15;   // the avenue spacing: one cell is 15 x 15 tiles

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

        int n = layout.Size;
        float tile = layout.Tile;
        var grid = new char[n, n];
        for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++)
                grid[x, z] = ' ';

        // Sidewalks, houses, roads first. Later layers overwrite earlier ones.
        var sidewalks = Children(city, "Sidewalks");
        foreach (var t in sidewalks) Put(grid, t, '.');

        foreach (var origin in layout.Houses)
            for (int dx = 0; dx < 2; dx++)
                for (int dz = 0; dz < 2; dz++)
                    Put(grid, new Vector2Int(origin.x + dx, origin.y + dz), 'H');

        foreach (var r in layout.Roads)
        {
            char c = IsAvenue(r) ? (TrafficSignals.IsSignalTile(r) ? 'S' : 'A') : 'R';
            Put(grid, r, c);
        }

        var trees = Children(city, "Trees");
        foreach (var t in trees) Put(grid, t, 'T');

        var lamps = Children(city, "StreetLights");
        foreach (var t in lamps) Put(grid, t, 'l');

        var posts = Children(city, "TrafficLights");
        foreach (var t in posts) Put(grid, t, 'P');

        for (int i = 1; i < layout.Spots.Count; i++)
            Put(grid, layout.Spots[i], StopSymbol(i));
        if (layout.Spots.Count > 0) Put(grid, layout.Spots[0], 'D');

        var text = new StringBuilder();
        WriteHeader(text, layout, city, tile);
        WriteLegend(text);
        WriteMap(text, grid, n);
        WriteCells(text, layout, sidewalks, trees, lamps, posts);
        WriteSpots(text, layout);
        WriteList(text, "Traffic posts", posts);
        WriteList(text, "Street lamps", lamps);

        string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Docs", "data"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "city-map.txt");
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));

        Debug.Log($"[CityText] Wrote {path}. Roads {layout.Roads.Count}, houses {layout.Houses.Count}, " +
                  $"sidewalks {sidewalks.Count}, trees {trees.Count}, posts {posts.Count}, lamps {lamps.Count}, " +
                  $"spots {layout.Spots.Count}.");
    }

    // Writes which steps the van may take from every road tile, using the same rules as RoadNetwork.
    // Output: Docs/data/lane-links.txt. Each tile lists its allowed exits (N, E, S, W).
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
        var allowed = OneWayRules.Build(roads, out var stats);

        // N, E, S, W in order. North is +z, east is +x.
        var dirs = new[] { new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0) };
        var names = new[] { "N", "E", "S", "W" };
        var arrows = new[] { '^', '>', 'v', '<' };

        var tiles = new List<Vector2Int>(roads);
        tiles.Sort((p, q) => p.x != q.x ? p.x.CompareTo(q.x) : p.y.CompareTo(q.y));

        int n = layout.Size;
        var grid = new char[n, n];
        for (int x = 0; x < n; x++)
            for (int z = 0; z < n; z++)
                grid[x, z] = ' ';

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

        foreach (var t in tiles)
        {
            int outs = 0, outIndex = -1;
            for (int d = 0; d < 4; d++)
            {
                if (allowed.Contains((t, t + dirs[d]))) { outs++; outIndex = d; }
            }
            links += outs;
            if (outs == 0) noExit++;
            // A dead end is a local street tile with one exit. Avenue lane tiles always have one exit, so skip them.
            if (outs == 1 && !IsAvenue(t)) deadEnds++;
            if (outs >= 2) junctions++;

            char c = outs == 0 ? '!' : outs == 1 ? arrows[outIndex] : '+';
            if (TrafficSignals.IsSignalTile(t) && outs >= 2) c = 'S';
            grid[t.x, t.y] = c;
        }

        // Map: north at the top, same layout as the city map.
        text.AppendLine("MAP (north at top)");
        var header = new StringBuilder("      ");
        for (int x = 0; x < n; x++) header.Append(x % 10);
        text.AppendLine(header.ToString() + "   <- x");
        for (int z = n - 1; z >= 0; z--)
        {
            var row = new StringBuilder();
            row.Append(z.ToString().PadLeft(4)).Append("  ");
            for (int x = 0; x < n; x++) row.Append(grid[x, z]);
            text.AppendLine(row.ToString());
        }
        text.AppendLine();

        text.AppendLine($"Totals: directed links {links}, local dead-end tiles {deadEnds}, junction tiles {junctions}, tiles with no exit {noExit}.");
        text.AppendLine();

        text.AppendLine("TILE EXITS  x,z : exits (N E S W)");
        foreach (var t in tiles)
        {
            var list = new StringBuilder();
            for (int d = 0; d < 4; d++)
            {
                if (allowed.Contains((t, t + dirs[d]))) list.Append(names[d]);
            }
            text.AppendLine($"  {t.x},{t.y} : {(list.Length == 0 ? "none" : list.ToString())}");
        }
        text.AppendLine();

        text.AppendLine("SIGNAL CROSSINGS (avenue crossing tiles; the 2 x 2 block is one crossing)");
        var crossings = new List<Vector2Int>();
        foreach (var t in tiles)
        {
            if (!TrafficSignals.IsSignalTile(t)) continue;
            if (t.x % RoadGraph.StreetPitch == 0 && t.y % RoadGraph.StreetPitch == 0) crossings.Add(t);
        }
        foreach (var c in crossings)
        {
            text.AppendLine($"  crossing at ({c.x},{c.y}) to ({c.x + 1},{c.y + 1})");
        }
        text.AppendLine($"  total crossings: {crossings.Count}");
        text.AppendLine();

        string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Docs", "data"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "lane-links.txt");
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));

        Debug.Log($"[CityText] Wrote {path}. Road tiles {tiles.Count}, directed links {links}, " +
                  $"dead-end tiles {deadEnds}, tiles with no exit {noExit}, signal crossings {crossings.Count}.");
    }

    private static bool IsAvenue(Vector2Int t)
    {
        return RoadGraph.IsStreetLine(t.x) || RoadGraph.IsStreetLine(t.y);
    }

    private static char StopSymbol(int stopIndex)
    {
        // Stops 1 to 9 use digits. Stop 10 uses a letter, so each stop still has one character.
        if (stopIndex <= 9) return (char)('0' + stopIndex);
        return (char)('a' + stopIndex - 10);
    }

    private static void Put(char[,] grid, Vector2Int t, char symbol)
    {
        if (t.x < 0 || t.y < 0 || t.x >= grid.GetLength(0) || t.y >= grid.GetLength(1)) return;
        grid[t.x, t.y] = symbol;
    }

    private static List<Vector2Int> Children(GameObject city, string groupName)
    {
        var result = new List<Vector2Int>();
        var group = city.transform.Find(groupName);
        if (group == null) return result;

        float tile = city.GetComponent<CityLayout>().Tile;
        foreach (Transform child in group)
        {
            Vector3 local = city.transform.InverseTransformPoint(child.position);
            result.Add(new Vector2Int(Mathf.RoundToInt(local.x / tile), Mathf.RoundToInt(local.z / tile)));
        }
        return result;
    }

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

    private static void WriteMap(StringBuilder text, char[,] grid, int n)
    {
        text.AppendLine("MAP");
        var header = new StringBuilder("      ");
        for (int x = 0; x < n; x++) header.Append(x / 10 == 0 ? " " : (x / 10).ToString());
        text.AppendLine(header.ToString());
        header.Clear();
        header.Append("      ");
        for (int x = 0; x < n; x++) header.Append(x % 10);
        text.AppendLine(header.ToString() + "   <- x");

        for (int z = n - 1; z >= 0; z--)
        {
            var row = new StringBuilder();
            row.Append(z.ToString().PadLeft(4)).Append("  ");
            for (int x = 0; x < n; x++) row.Append(grid[x, z]);
            text.AppendLine(row.ToString());
        }
        text.AppendLine("  ^ z (north is up)");
        text.AppendLine();
    }

    private static void WriteCells(StringBuilder text, CityLayout layout,
        List<Vector2Int> sidewalks, List<Vector2Int> trees, List<Vector2Int> lamps, List<Vector2Int> posts)
    {
        int n = layout.Size;
        int cells = (n + CellSize - 1) / CellSize;
        text.AppendLine($"CELLS (the city in {CellSize} x {CellSize} tile blocks; each block shows counts)");
        text.AppendLine("cell (cx,cz)  x range   z range   local roads  avenue tiles  signals  house lots  trees  lamps  posts");
        for (int cz = cells - 1; cz >= 0; cz--)
        {
            for (int cx = 0; cx < cells; cx++)
            {
                int x0 = cx * CellSize, x1 = Mathf.Min(n, x0 + CellSize) - 1;
                int z0 = cz * CellSize, z1 = Mathf.Min(n, z0 + CellSize) - 1;
                bool Inside(Vector2Int t) => t.x >= x0 && t.x <= x1 && t.y >= z0 && t.y <= z1;

                int localRoads = 0, avenueTiles = 0, signals = 0;
                foreach (var r in layout.Roads)
                {
                    if (!Inside(r)) continue;
                    if (IsAvenue(r)) { avenueTiles++; if (TrafficSignals.IsSignalTile(r)) signals++; }
                    else localRoads++;
                }
                int houses = 0;
                foreach (var h in layout.Houses) if (Inside(h)) houses++;
                int treeCount = 0; foreach (var t in trees) if (Inside(t)) treeCount++;
                int lampCount = 0; foreach (var t in lamps) if (Inside(t)) lampCount++;
                int postCount = 0; foreach (var t in posts) if (Inside(t)) postCount++;

                text.AppendLine($"({cx},{cz})         {x0,2}-{x1,-2}   {z0,2}-{z1,-2}   {localRoads,11}  {avenueTiles,12}  {signals,7}  {houses,10}  {treeCount,5}  {lampCount,5}  {postCount,5}");
            }
        }
        text.AppendLine($"Totals: local roads and avenues from the layout; sidewalks {sidewalks.Count}, trees {trees.Count}, lamps {lamps.Count}, posts {posts.Count}, house lots {layout.Houses.Count}.");
        text.AppendLine();
    }

    private static void WriteSpots(StringBuilder text, CityLayout layout)
    {
        text.AppendLine("DELIVERY SPOTS");
        for (int i = 0; i < layout.Spots.Count; i++)
        {
            string label = i == 0 ? "depot" : $"stop {i:00}";
            text.AppendLine($"  {label}: ({layout.Spots[i].x}, {layout.Spots[i].y})");
        }
        text.AppendLine();
    }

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
