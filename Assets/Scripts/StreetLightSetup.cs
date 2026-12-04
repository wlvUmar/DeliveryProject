#if UNITY_EDITOR
using System.Collections.Generic;
using DeliveryRouting;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class StreetLightSetup
{
    private const string ModelPath = "Assets/Art/Kenney/city-kit-roads/Models/FBX format/light-square.fbx";
    private const float PoleHeightTiles = 0.9f;
    private const int SpacingTiles = 4;
    private const float CurbOffsetTiles = 0.3f;

    [MenuItem("Delivery/Lighting - Add Street Lights (scene)")]
    public static void Build()
    {
        var city = GameObject.Find("DeliveryCity");
        if (city == null)
        {
            Debug.LogError("[StreetLights] DeliveryCity not found. Run the Stage 1-4 menu items first.");
            return;
        }
        var layout = city.GetComponent<CityLayout>();
        if (layout == null)
        {
            Debug.LogError("[StreetLights] DeliveryCity has no CityLayout.");
            return;
        }
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (prefab == null)
        {
            Debug.LogError("[StreetLights] Model not found: " + ModelPath);
            return;
        }

        var old = GameObject.Find("StreetLights");
        if (old != null) Object.DestroyImmediate(old);

        var root = new GameObject("StreetLights");
        root.transform.SetParent(city.transform, false);

        float tile = layout.Tile;
        var roads = new HashSet<Vector2Int>(layout.Roads);
        var keepClear = BuildKeepClear(layout, roads);

        // Calibrate the model once: its height gives the scale, its top-heavy part gives the arm direction.
        var calibration = Calibrate(prefab, tile);

        int lamps = 0;
        for (int x = 0; x < layout.Size; x++)
            for (int z = 0; z < layout.Size; z++)
            {
                var t = new Vector2Int(x, z);
                if (roads.Contains(t) || keepClear.Contains(t)) continue;

                // Work out which side of this sidewalk tile a straight road runs along.
                // The road must continue for three tiles along that side, so corners are skipped.
                Vector2Int roadSide;
                if (IsStraightRoadSide(roads, t, new Vector2Int(-1, 0))) roadSide = new Vector2Int(-1, 0);
                else if (IsStraightRoadSide(roads, t, new Vector2Int(1, 0))) roadSide = new Vector2Int(1, 0);
                else if (IsStraightRoadSide(roads, t, new Vector2Int(0, -1))) roadSide = new Vector2Int(0, -1);
                else if (IsStraightRoadSide(roads, t, new Vector2Int(0, 1))) roadSide = new Vector2Int(0, 1);
                else continue;

                // Spacing: along an east-west road use the x coordinate, along a north-south road use z.
                bool alongZ = roadSide.x != 0;
                int along = alongZ ? t.y : t.x;
                if (along % SpacingTiles != 0) continue;

                Vector3 roadDir = new Vector3(roadSide.x, 0f, roadSide.y);
                Vector3 position = layout.WorldOf(t) + roadDir * (CurbOffsetTiles * tile);
                float yaw = calibration.YawFor(roadDir); // turns the lamp arm to face the road

                var lamp = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);
                lamp.name = $"Street light {lamps:000}";
                lamp.transform.position = position;
                lamp.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                lamp.transform.localScale = Vector3.one * calibration.Scale;
                lamps++;
            }

        EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        EditorSceneManager.SaveScene(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        Debug.Log($"[StreetLights] Added {lamps} street lights. Arm yaw offset {calibration.ArmYaw:0.0} deg.");
    }

    // Tiles that must stay free of lamps: depot and delivery spots, and a 2-tile ring around each traffic post.
    private static HashSet<Vector2Int> BuildKeepClear(CityLayout layout, HashSet<Vector2Int> roads)
    {
        var keep = new HashSet<Vector2Int>();
        foreach (var spot in layout.Spots) keep.Add(spot);

        foreach (var head in TrafficLightSetup.PlanHeads(layout, out _))
            for (int dx = -2; dx <= 2; dx++)
                for (int dz = -2; dz <= 2; dz++)
                    keep.Add(head.Corner + new Vector2Int(dx, dz));
        return keep;
    }

    // True when the tile sits beside a straight road: the road is next to it in `side`, and that road
    // continues one tile to each side along the same line.
    private static bool IsStraightRoadSide(HashSet<Vector2Int> roads, Vector2Int t, Vector2Int side)
    {
        Vector2Int road = t + side;
        if (!roads.Contains(road)) return false;
        Vector2Int along = side.x != 0 ? new Vector2Int(0, 1) : new Vector2Int(1, 0);
        return roads.Contains(road + along) && roads.Contains(road - along);
    }

    private struct Calibration
    {
        public float Scale;
        public float ArmYaw; // yaw (deg) that the arm points along when the model is unrotated
        public float YawFor(Vector3 roadDir) => Mathf.Atan2(roadDir.x, roadDir.z) * Mathf.Rad2Deg - ArmYaw;
    }

    private static Calibration Calibrate(GameObject prefab, float tile)
    {
        var temp = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        temp.transform.position = Vector3.zero;
        temp.transform.rotation = Quaternion.identity;
        temp.transform.localScale = Vector3.one;

        var points = new List<Vector3>();
        foreach (var mf in temp.GetComponentsInChildren<MeshFilter>())
        {
            if (mf.sharedMesh == null) continue;
            foreach (var v in mf.sharedMesh.vertices)
                points.Add(temp.transform.InverseTransformPoint(mf.transform.TransformPoint(v)));
        }
        Object.DestroyImmediate(temp);

        if (points.Count == 0) return new Calibration { Scale = PoleHeightTiles * tile, ArmYaw = 0f };

        float minY = float.MaxValue, maxY = float.MinValue;
        foreach (var p in points) { minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y); }
        float height = Mathf.Max(maxY - minY, 0.0001f);

        // Pole centre: the lowest 20% of the model. Head: the top 15%.
        Vector3 pole = Vector3.zero, head = Vector3.zero;
        int poleCount = 0, headCount = 0;
        foreach (var p in points)
        {
            float h = (p.y - minY) / height;
            if (h < 0.2f) { pole += new Vector3(p.x, 0, p.z); poleCount++; }
            if (h > 0.85f) { head += new Vector3(p.x, 0, p.z); headCount++; }
        }
        if (poleCount > 0) pole /= poleCount;
        if (headCount > 0) head /= headCount;
        Vector3 arm = head - pole;

        float armYaw = arm.sqrMagnitude > 0.000001f ? Mathf.Atan2(arm.x, arm.z) * Mathf.Rad2Deg : 0f;
        return new Calibration { Scale = PoleHeightTiles * tile / height, ArmYaw = armYaw };
    }
}
#endif
