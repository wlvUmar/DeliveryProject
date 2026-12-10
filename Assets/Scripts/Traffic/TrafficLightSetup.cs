#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DeliveryRouting;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Editor tool (menu "Delivery/Stage 6") that places traffic-light poles and heads at every real junction.
/// Works out which arms each junction has, picks a kerb corner for each head, and builds the pole objects.
/// </summary>
public static class TrafficLightSetup
{
    private const string ModelPath = "Assets/Art/Kenney/city-kit-roads/Models/FBX format/traffic-light.fbx";
    private const float ModelHeight = 0.52f;   // height of the traffic-light model at scale 1, used to scale it to PostHeightTiles
    // Pole height in tiles. 0.7 (about 5.6 m) was true to life but too small to read next to the houses (2026-12-06).
    private const float PostHeightTiles = 1.0f;
    // How far the pole moves from the corner tile's centre towards the junction, in tiles, on each axis.
    // 0 is the middle of the corner sidewalk; 0.4 puts the pole at the kerb, where drivers see it.
    private const float KerbOffsetTiles = 0.4f;

    // Colours of a lit lens. Bright and strongly coloured, so the dashcam can find them (DashCam.FindLampGroups).
    private static readonly Color GreenColour = new Color(0.15f, 1f, 0.35f);
    private static readonly Color AmberColour = new Color(1f, 0.65f, 0.05f);
    private static readonly Color RedColour = new Color(1f, 0.12f, 0.08f);

    // Size of a lens glow, in the traffic-light model's units (the lenses are about 0.03 apart).
    private const float LensSize = 0.024f;

    // Where each lens sits on the model, in the model's own units (local position).
    private static readonly Vector3 GreenLampPosition = new Vector3(0.064f, 0.395f, 0f);
    private static readonly Vector3 AmberLampPosition = new Vector3(0.051f, 0.436f, 0f);
    private static readonly Vector3 RedLampPosition = new Vector3(0.058f, 0.477f, 0f);

    // One head: the sidewalk tile it stands on, the direction it faces, and which approach it controls.
    public struct Head
    {
        public Vector2Int Corner;      // sidewalk tile the pole stands on
        public Vector2Int Facing;      // unit step from the junction outward along the arm (the way the head faces)
        public bool EastWestApproach;  // true if it controls traffic driving east or west
        public Vector2Int Junction;    // lower-left tile of the 2 x 2 crossing it belongs to
        public string Arm;             // which arm of the junction it serves: "N", "E", "S" or "W"
    }

    /// <summary>
    /// Menu item. Deletes any old traffic lights, plans the heads, builds one pole per corner and saves the scene.
    /// </summary>
    [MenuItem("Delivery/Stage 6 - Add Traffic Lights (scene)")]
    public static void Build()
    {
        var city = GameObject.Find("DeliveryCity");
        if (city == null)
        {
            Debug.LogError("[Traffic] DeliveryCity not found. Run the Stage 1-4 menu items first.");
            return;
        }
        var layout = city.GetComponent<CityLayout>();
        if (layout == null)
        {
            Debug.LogError("[Traffic] DeliveryCity has no CityLayout.");
            return;
        }
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (prefab == null)
        {
            Debug.LogError("[Traffic] Model not found: " + ModelPath);
            return;
        }

        var oldLights = GameObject.Find("TrafficLights");
        if (oldLights != null) Object.DestroyImmediate(oldLights);

        var root = new GameObject("TrafficLights");
        root.transform.SetParent(city.transform, false);

        var heads = PlanHeads(layout, out string report);
        // Heads on the same corner share one pole (the merged case); otherwise a corner has one head.
        var posts = heads.GroupBy(head => head.Corner).ToList();
        int index = 0;
        foreach (var group in posts)
            BuildPost(prefab, root.transform, layout, group.ToList(), layout.Tile, index++);

        EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        EditorSceneManager.SaveScene(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        Debug.Log(report + $"\n[Traffic] Built {posts.Count} poles carrying {heads.Count} heads ({heads.Count - posts.Count} merged onto shared poles).");
    }

    // Plans one head per approach arm, on the NEAR-SIDE kerb of that arm (the driver's left, keep-left, Docs\13 R4.2).
    // The head faces outward, towards the drivers coming in on that arm. If the near-side corner is off the map
    // or is road, the arm gets no head and the report says so. Returns the heads and a readable report.
    public static List<Head> PlanHeads(CityLayout layout, out string report)
    {
        var roads = new HashSet<Vector2Int>(layout.Roads);
        int size = layout.Size;
        var heads = new List<Head>();
        var reportText = new StringBuilder();
        int junctions = 0;   // number of crossings with three or more arms

        reportText.AppendLine("[Traffic] Junction report (arm present on N S E W side):");
        // origin: the lower-left tile of a possible 2 x 2 crossing. Only tiles on the street lattice qualify.
        foreach (var origin in layout.Roads)
        {
            if (origin.x % RoadGraph.StreetPitch != 0 || origin.y % RoadGraph.StreetPitch != 0) continue;
            if (!roads.Contains(origin) || !roads.Contains(origin + new Vector2Int(1, 0)) ||
                !roads.Contains(origin + new Vector2Int(0, 1)) || !roads.Contains(origin + new Vector2Int(1, 1))) continue;

            int originX = origin.x, originZ = origin.y;
            // Only real streets count as arms; a dead-end spur or a driveway does not (RoadGraph.SignalArms).
            var hasArm = RoadGraph.SignalArms(roads, origin);
            bool north = hasArm[0], east = hasArm[1], south = hasArm[2], west = hasArm[3];
            int armCount = (north ? 1 : 0) + (south ? 1 : 0) + (east ? 1 : 0) + (west ? 1 : 0);
            reportText.Append($"  junction ({originX},{originZ}) N{PlusMinus(north)} S{PlusMinus(south)} E{PlusMinus(east)} W{PlusMinus(west)} = {armCount}-way");
            if (armCount < 3)
            {
                reportText.AppendLine(": no signals (bend or straight, not a junction)");
                continue;
            }
            junctions++;

            // A dead-end spur on a signalled crossing still gets its own head (the crossing has 3 or more real arms).
            // A spur on a crossing with fewer real arms gets none, so dead ends elsewhere stay unlit.
            var spur = RoadGraph.SpurArms(roads, origin);
            bool northHead = north || spur[0], eastHead = east || spur[1], southHead = south || spur[2], westHead = west || spur[3];

            // Facing is outward along the arm: the head faces the drivers coming toward the junction.
            var notes = new List<string>();
            // Near side = driver's left. Drivers from the north head south, so their left is east, and so on.
            if (northHead) AddArm(heads, roads, size, origin, "N", false, new Vector2Int(0, 1),
                new Vector2Int(originX + 2, originZ + 2), new Vector2Int(originX - 1, originZ + 2), notes);
            if (southHead) AddArm(heads, roads, size, origin, "S", false, new Vector2Int(0, -1),
                new Vector2Int(originX - 1, originZ - 1), new Vector2Int(originX + 2, originZ - 1), notes);
            if (eastHead) AddArm(heads, roads, size, origin, "E", true, new Vector2Int(1, 0),
                new Vector2Int(originX + 2, originZ - 1), new Vector2Int(originX + 2, originZ + 2), notes);
            if (westHead) AddArm(heads, roads, size, origin, "W", true, new Vector2Int(-1, 0),
                new Vector2Int(originX - 1, originZ + 2), new Vector2Int(originX - 1, originZ - 1), notes);
            reportText.AppendLine(": " + string.Join("; ", notes));
        }

        int poles = heads.Select(head => head.Corner).Distinct().Count();
        reportText.AppendLine($"[Traffic] {junctions} junctions, {heads.Count} heads on {poles} poles.");
        report = reportText.ToString();
        return heads;
    }

    private static string PlusMinus(bool value) => value ? "+" : "-";

    /// <summary>
    /// Adds one head for one arm of a junction, on the first usable corner (not road, inside the map).
    /// Adds a line to 'notes' for the report either way.
    /// </summary>
    /// <param name="size">City width in tiles, used to reject corners outside the map.</param>
    /// <param name="arm">The arm's name for the report ("N", "E", "S" or "W").</param>
    /// <param name="eastWest">True if the arm carries east-west traffic.</param>
    /// <param name="facing">Unit step from the junction outward along the arm; the head faces this way.</param>
    /// <param name="preferred">The near-side kerb corner (the driver's left).</param>
    /// <param name="alternate">The far-side corner, used if the preferred one cannot hold a pole.</param>
    private static void AddArm(List<Head> heads, HashSet<Vector2Int> roads, int size, Vector2Int junction, string arm,
        bool eastWest, Vector2Int facing, Vector2Int preferred, Vector2Int alternate, List<string> notes)
    {
        Vector2Int? chosen = null;
        // The near-side corner first. If it is road, or outside the map (a junction on the city edge: the pole would
        // stand on the grass outside the city), the head goes on the far-side kerb corner of the same arm instead.
        foreach (var candidate in new[] { preferred, alternate })
        {
            if (roads.Contains(candidate)) continue;
            if (candidate.x < 0 || candidate.y < 0 || candidate.x >= size || candidate.y >= size) continue;
            chosen = candidate;
            break;
        }
        if (chosen == null)
        {
            notes.Add($"{arm} NO CORNER");
            return;
        }
        string note = chosen.Value == preferred ? "" : " (other corner)";
        notes.Add($"{arm} at {chosen.Value}{note} faces {facing.x},{facing.y}");
        heads.Add(new Head { Corner = chosen.Value, Facing = facing, EastWestApproach = eastWest, Junction = junction, Arm = arm });
    }

    /// <summary>
    /// Builds one pole on a corner and puts every head in 'heads' on it, each turned to its own arm and given a
    /// TrafficLightVisual with three lamps.
    /// </summary>
    /// <param name="tile">Tile size in Unity units.</param>
    /// <param name="index">Pole number, used only in the object name.</param>
    private static void BuildPost(GameObject prefab, Transform parent, CityLayout layout, List<Head> heads, float tile, int index)
    {
        var post = new GameObject($"Post {index:00} at {heads[0].Corner.x},{heads[0].Corner.y}");
        post.transform.SetParent(parent, false);
        // Move the pole from the middle of the corner sidewalk tile towards the junction, onto the kerb corner.
        Vector2 junctionCentre = new Vector2(heads[0].Junction.x + 0.5f, heads[0].Junction.y + 0.5f);
        Vector2 towards = junctionCentre - new Vector2(heads[0].Corner.x, heads[0].Corner.y);
        Vector3 kerb = new Vector3(Mathf.Sign(towards.x), 0f, Mathf.Sign(towards.y)) * (KerbOffsetTiles * tile);
        post.transform.position = layout.WorldOf(heads[0].Corner) + kerb;
        post.transform.localScale = Vector3.one * (PostHeightTiles * tile / ModelHeight);

        foreach (var head in heads)
        {
            // Yaw that turns the model's +X lamp side to the facing direction.
            float yaw = Mathf.Atan2(-head.Facing.y, head.Facing.x) * Mathf.Rad2Deg;
            var headObject = (GameObject)PrefabUtility.InstantiatePrefab(prefab, post.transform);
            headObject.name = $"Head {head.Arm} junction {head.Junction.x},{head.Junction.y}";
            headObject.transform.localPosition = Vector3.zero;
            headObject.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
            headObject.transform.localScale = Vector3.one;

            var visual = headObject.AddComponent<TrafficLightVisual>();
            visual.EastWestApproach = head.EastWestApproach;
            visual.Lamps = new[]
            {
                MakeLamp(headObject.transform, "Lamp green", LensMaterial("Lens green", GreenColour), GreenLampPosition),
                MakeLamp(headObject.transform, "Lamp amber", LensMaterial("Lens amber", AmberColour), AmberLampPosition),
                MakeLamp(headObject.transform, "Lamp red", LensMaterial("Lens red", RedColour), RedLampPosition)
            };
        }
    }

    /// <summary>
    /// One lamp: a small glowing disc on the front of the lens. It is a one-sided quad facing the road, so,
    /// like a real lens, it can only be seen from in front (a sphere glowed sideways too, and the dashcam
    /// then saw the red of the crossing street). TrafficLightVisual shows it when the lamp is lit.
    /// It uses an unlit material, so it looks bright without a real light (real lights are expensive to draw,
    /// and 102 of them made the city slow).
    /// </summary>
    private static Renderer MakeLamp(Transform parent, string name, Material material, Vector3 localPosition)
    {
        var lampObject = GameObject.CreatePrimitive(PrimitiveType.Quad);
        lampObject.name = name;
        Object.DestroyImmediate(lampObject.GetComponent<Collider>());
        lampObject.transform.SetParent(parent, false);
        // The lenses face the model's +x side. A quad faces -z, so turn it -90 degrees about y, and move it
        // a little forward so it sits on top of the lens instead of inside it.
        lampObject.transform.localPosition = localPosition + new Vector3(0.004f, 0f, 0f);
        lampObject.transform.localRotation = Quaternion.Euler(0f, -90f, 0f);
        lampObject.transform.localScale = Vector3.one * LensSize;
        var lens = lampObject.GetComponent<MeshRenderer>();
        lens.sharedMaterial = material;
        lens.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lens.receiveShadows = false;
        lens.enabled = false;   // off until TrafficLightVisual lights it
        return lens;
    }

    // One shared material per lens colour, so all 34 heads use the same three.
    private static readonly Dictionary<string, Material> LensMaterials = new Dictionary<string, Material>();

    /// <summary>Returns the shared unlit material for a lens colour, creating it the first time it is asked for.</summary>
    private static Material LensMaterial(string name, Color colour)
    {
        if (LensMaterials.TryGetValue(name, out var existing) && existing != null) return existing;
        var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
        var material = new Material(shader) { name = name, color = colour };
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", colour);
        LensMaterials[name] = material;
        return material;
    }
}
#endif
