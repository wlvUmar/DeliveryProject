#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DeliveryRouting;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class TrafficLightSetup
{
    private const string ModelPath = "Assets/Art/Kenney/city-kit-roads/Models/FBX format/traffic-light.fbx";
    private const float ModelHeight = 0.52f;
    private const float PostHeightTiles = 0.7f;

    private static readonly Color GreenColour = new Color(0.130f, 0.330f, 0.014f);
    private static readonly Color AmberColour = new Color(0.227f, 0.185f, 0.012f);
    private static readonly Color RedColour = new Color(0.226f, 0.012f, 0.012f);

    private static readonly Vector3 GreenLampPosition = new Vector3(0.064f, 0.395f, 0f);
    private static readonly Vector3 AmberLampPosition = new Vector3(0.051f, 0.436f, 0f);
    private static readonly Vector3 RedLampPosition = new Vector3(0.058f, 0.477f, 0f);

    // One head: the sidewalk tile it stands on, the direction it faces, and which approach it controls.
    public struct Head
    {
        public Vector2Int Corner;
        public Vector2Int Facing;      // unit step from the junction outward along the arm (the way the head faces)
        public bool EastWestApproach;
        public Vector2Int Junction;
        public string Arm;
    }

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

        var old = GameObject.Find("TrafficLights");
        if (old != null) Object.DestroyImmediate(old);

        var root = new GameObject("TrafficLights");
        root.transform.SetParent(city.transform, false);

        var heads = PlanHeads(layout, out string report);
        // Heads on the same corner share one pole (the merged case); otherwise a corner has one head.
        var posts = heads.GroupBy(h => h.Corner).ToList();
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
        var sb = new StringBuilder();
        int junctions = 0;

        sb.AppendLine("[Traffic] Junction report (arm present on N S E W side):");
        foreach (var origin in layout.Roads)
        {
            if (origin.x % RoadGraph.StreetPitch != 0 || origin.y % RoadGraph.StreetPitch != 0) continue;
            if (!roads.Contains(origin) || !roads.Contains(origin + new Vector2Int(1, 0)) ||
                !roads.Contains(origin + new Vector2Int(0, 1)) || !roads.Contains(origin + new Vector2Int(1, 1))) continue;

            int x0 = origin.x, z0 = origin.y;
            bool n = roads.Contains(new Vector2Int(x0, z0 + 2)) && roads.Contains(new Vector2Int(x0 + 1, z0 + 2));
            bool s = roads.Contains(new Vector2Int(x0, z0 - 1)) && roads.Contains(new Vector2Int(x0 + 1, z0 - 1));
            bool e = roads.Contains(new Vector2Int(x0 + 2, z0)) && roads.Contains(new Vector2Int(x0 + 2, z0 + 1));
            bool w = roads.Contains(new Vector2Int(x0 - 1, z0)) && roads.Contains(new Vector2Int(x0 - 1, z0 + 1));
            int arms = (n ? 1 : 0) + (s ? 1 : 0) + (e ? 1 : 0) + (w ? 1 : 0);
            sb.Append($"  junction ({x0},{z0}) N{B(n)} S{B(s)} E{B(e)} W{B(w)} = {arms}-way");
            if (arms < 3)
            {
                sb.AppendLine(": no signals (bend or straight, not a junction)");
                continue;
            }
            junctions++;

            // Facing is outward along the arm: the head faces the drivers coming toward the junction.
            var notes = new List<string>();
            // Near side = driver's left. Drivers from the north head south, so their left is east, and so on.
            if (n) AddArm(heads, roads, size, origin, "N", false, new Vector2Int(0, 1),
                new Vector2Int(x0 + 2, z0 + 2), new Vector2Int(x0 + 2, z0 + 2), notes);
            if (s) AddArm(heads, roads, size, origin, "S", false, new Vector2Int(0, -1),
                new Vector2Int(x0 - 1, z0 - 1), new Vector2Int(x0 - 1, z0 - 1), notes);
            if (e) AddArm(heads, roads, size, origin, "E", true, new Vector2Int(1, 0),
                new Vector2Int(x0 + 2, z0 - 1), new Vector2Int(x0 + 2, z0 - 1), notes);
            if (w) AddArm(heads, roads, size, origin, "W", true, new Vector2Int(-1, 0),
                new Vector2Int(x0 - 1, z0 + 2), new Vector2Int(x0 - 1, z0 + 2), notes);
            sb.AppendLine(": " + string.Join("; ", notes));
        }

        int poles = heads.Select(h => h.Corner).Distinct().Count();
        sb.AppendLine($"[Traffic] {junctions} junctions, {heads.Count} heads on {poles} poles.");
        report = sb.ToString();
        return heads;
    }

    private static string B(bool value) => value ? "+" : "-";

    private static void AddArm(List<Head> heads, HashSet<Vector2Int> roads, int size, Vector2Int junction, string arm,
        bool eastWest, Vector2Int facing, Vector2Int preferred, Vector2Int alternate, List<string> notes)
    {
        Vector2Int? chosen = null;
        // A corner just outside the 47-tile grid is fine: the ground plane extends past the grid, so the pole stands on grass.
        foreach (var candidate in new[] { preferred, alternate })
        {
            if (roads.Contains(candidate)) continue;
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

    private static void BuildPost(GameObject prefab, Transform parent, CityLayout layout, List<Head> heads, float tile, int index)
    {
        var post = new GameObject($"Post {index:00} at {heads[0].Corner.x},{heads[0].Corner.y}");
        post.transform.SetParent(parent, false);
        post.transform.position = layout.WorldOf(heads[0].Corner);
        post.transform.localScale = Vector3.one * (PostHeightTiles * tile / ModelHeight);

        foreach (var head in heads)
        {
            // Yaw that turns the model's +X lamp side to the facing direction.
            float yaw = Mathf.Atan2(-head.Facing.y, head.Facing.x) * Mathf.Rad2Deg;
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, post.transform);
            go.name = $"Head {head.Arm} junction {head.Junction.x},{head.Junction.y}";
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
            go.transform.localScale = Vector3.one;

            var visual = go.AddComponent<TrafficLightVisual>();
            visual.EastWestApproach = head.EastWestApproach;
            visual.Lamps = new[]
            {
                MakeLamp(go.transform, "Lamp green", GreenColour, 0.03f, GreenLampPosition),
                MakeLamp(go.transform, "Lamp amber", AmberColour, 0.02f, AmberLampPosition),
                MakeLamp(go.transform, "Lamp red", RedColour, 0.02f, RedLampPosition)
            };
        }
    }

    private static Light MakeLamp(Transform parent, string name, Color color, float range, Vector3 localPosition)
    {
        var lampObject = new GameObject(name);
        lampObject.transform.SetParent(parent, false);
        lampObject.transform.localPosition = localPosition;
        var lamp = lampObject.AddComponent<Light>();
        lamp.type = LightType.Point;
        lamp.color = color;
        lamp.range = range;
        lamp.intensity = 1f;
        lamp.shadows = LightShadows.None;
        return lamp;
    }
}
#endif
