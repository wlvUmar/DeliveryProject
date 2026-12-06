#if UNITY_EDITOR
using System.Collections.Generic;
using DeliveryRouting;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Editor tool (menu "Delivery/Lighting") that places street lamps on sidewalk tiles beside straight roads,
/// every few tiles, with the lamp arm turned over the road.
/// </summary>
public static class StreetLightSetup
{
    private const string ModelPath = "Assets/Art/Kenney/city-kit-roads/Models/FBX format/light-square.fbx";
    private const float PoleHeightTiles = 0.9f;   // lamp height in tiles
    private const int SpacingTiles = 4;           // one lamp every this many tiles along a road
    private const float CurbOffsetTiles = 0.3f;   // how far the lamp moves from the sidewalk centre towards the road, in tiles

    /// <summary>
    /// Menu item. Deletes any old street lights, then places a lamp on each suitable sidewalk tile and saves the scene.
    /// </summary>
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

        var oldLights = GameObject.Find("StreetLights");
        if (oldLights != null) Object.DestroyImmediate(oldLights);

        var root = new GameObject("StreetLights");
        root.transform.SetParent(city.transform, false);

        float tile = layout.Tile;
        var roads = new HashSet<Vector2Int>(layout.Roads);
        var keepClear = BuildKeepClear(layout, roads);   // tiles where no lamp may stand

        // Calibrate the model once: its height gives the scale, its top-heavy part gives the arm direction.
        var calibration = Calibrate(prefab, tile);

        int lampCount = 0;
        for (int x = 0; x < layout.Size; x++)
            for (int z = 0; z < layout.Size; z++)
            {
                var sidewalkTile = new Vector2Int(x, z);
                if (roads.Contains(sidewalkTile) || keepClear.Contains(sidewalkTile)) continue;

                // Work out which side of this sidewalk tile a straight road runs along.
                // The road must continue for three tiles along that side, so corners are skipped.
                Vector2Int roadSide;
                if (IsStraightRoadSide(roads, sidewalkTile, new Vector2Int(-1, 0))) roadSide = new Vector2Int(-1, 0);
                else if (IsStraightRoadSide(roads, sidewalkTile, new Vector2Int(1, 0))) roadSide = new Vector2Int(1, 0);
                else if (IsStraightRoadSide(roads, sidewalkTile, new Vector2Int(0, -1))) roadSide = new Vector2Int(0, -1);
                else if (IsStraightRoadSide(roads, sidewalkTile, new Vector2Int(0, 1))) roadSide = new Vector2Int(0, 1);
                else continue;

                // Spacing: along an east-west road use the x coordinate, along a north-south road use z.
                // along: the tile's position along the road, so a lamp is placed only every SpacingTiles tiles.
                bool alongZ = roadSide.x != 0;
                int along = alongZ ? sidewalkTile.y : sidewalkTile.x;
                if (along % SpacingTiles != 0) continue;

                Vector3 roadDirection = new Vector3(roadSide.x, 0f, roadSide.y);
                Vector3 position = layout.WorldOf(sidewalkTile) + roadDirection * (CurbOffsetTiles * tile);
                float yaw = calibration.YawFor(roadDirection); // turns the lamp arm to face the road

                var lamp = (GameObject)PrefabUtility.InstantiatePrefab(prefab, root.transform);
                lamp.name = $"Street light {lampCount:000}";
                lamp.transform.position = position;
                lamp.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                lamp.transform.localScale = Vector3.one * calibration.Scale;
                lampCount++;
            }

        EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        EditorSceneManager.SaveScene(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
        Debug.Log($"[StreetLights] Added {lampCount} street lights. Arm yaw offset {calibration.ArmYaw:0.0} deg.");
    }

    // Tiles that must stay free of lamps: depot and delivery spots, and a 2-tile ring around each traffic post.
    private static HashSet<Vector2Int> BuildKeepClear(CityLayout layout, HashSet<Vector2Int> roads)
    {
        var keepClear = new HashSet<Vector2Int>();
        foreach (var spot in layout.Spots) keepClear.Add(spot);

        foreach (var head in TrafficLightSetup.PlanHeads(layout, out _))
            for (int offsetX = -2; offsetX <= 2; offsetX++)
                for (int offsetZ = -2; offsetZ <= 2; offsetZ++)
                    keepClear.Add(head.Corner + new Vector2Int(offsetX, offsetZ));
        return keepClear;
    }

    // True when the tile sits beside a straight road: the road is next to it in `side`, and that road
    // continues one tile to each side along the same line.
    private static bool IsStraightRoadSide(HashSet<Vector2Int> roads, Vector2Int tile, Vector2Int side)
    {
        Vector2Int road = tile + side;
        if (!roads.Contains(road)) return false;
        Vector2Int along = side.x != 0 ? new Vector2Int(0, 1) : new Vector2Int(1, 0);
        return roads.Contains(road + along) && roads.Contains(road - along);
    }

    /// <summary>
    /// What was measured from the lamp model: the scale that gives the wanted height, and the way its arm points.
    /// YawFor returns the rotation about the vertical axis that turns the arm towards a given road direction.
    /// </summary>
    private struct Calibration
    {
        public float Scale;  // uniform scale that makes the model PoleHeightTiles tall
        public float ArmYaw; // yaw (deg) that the arm points along when the model is unrotated
        public float YawFor(Vector3 roadDirection) => Mathf.Atan2(roadDirection.x, roadDirection.z) * Mathf.Rad2Deg - ArmYaw;
    }

    /// <summary>
    /// Measures the lamp model once. Makes a temporary copy, reads all its mesh points, uses the height for the scale,
    /// and compares the average of the top points (the lamp head) with the bottom points (the pole) to find which way the arm points.
    /// </summary>
    private static Calibration Calibrate(GameObject prefab, float tile)
    {
        var modelCopy = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        modelCopy.transform.position = Vector3.zero;
        modelCopy.transform.rotation = Quaternion.identity;
        modelCopy.transform.localScale = Vector3.one;

        var points = new List<Vector3>();
        foreach (var meshFilter in modelCopy.GetComponentsInChildren<MeshFilter>())
        {
            if (meshFilter.sharedMesh == null) continue;
            foreach (var vertex in meshFilter.sharedMesh.vertices)
                points.Add(modelCopy.transform.InverseTransformPoint(meshFilter.transform.TransformPoint(vertex)));
        }
        Object.DestroyImmediate(modelCopy);

        if (points.Count == 0) return new Calibration { Scale = PoleHeightTiles * tile, ArmYaw = 0f };

        // minY/maxY: the lowest and highest point of the model. height: the model's height at scale 1.
        float minY = float.MaxValue, maxY = float.MinValue;
        foreach (var point in points) { minY = Mathf.Min(minY, point.y); maxY = Mathf.Max(maxY, point.y); }
        float height = Mathf.Max(maxY - minY, 0.0001f);

        // Pole centre: the lowest 20% of the model. Head: the top 15%.
        Vector3 pole = Vector3.zero, head = Vector3.zero;
        int poleCount = 0, headCount = 0;
        foreach (var point in points)
        {
            float relativeHeight = (point.y - minY) / height;
            if (relativeHeight < 0.2f) { pole += new Vector3(point.x, 0, point.z); poleCount++; }
            if (relativeHeight > 0.85f) { head += new Vector3(point.x, 0, point.z); headCount++; }
        }
        if (poleCount > 0) pole /= poleCount;
        if (headCount > 0) head /= headCount;
        Vector3 arm = head - pole;   // horizontal direction from the pole to the lamp head

        float armYaw = arm.sqrMagnitude > 0.000001f ? Mathf.Atan2(arm.x, arm.z) * Mathf.Rad2Deg : 0f;
        return new Calibration { Scale = PoleHeightTiles * tile / height, ArmYaw = armYaw };
    }
}
#endif
