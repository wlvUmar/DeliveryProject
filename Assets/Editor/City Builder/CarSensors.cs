#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Stage 7b (menu "Delivery/Stage 7b - Add Car Colliders (scene)").
/// Gives every traffic car and the van a box collider and a kinematic Rigidbody.
///   - Kinematic means physics never moves the body. TrafficCar and DeliveryAgent still move the car by code, so
///     how the cars drive does not change.
///   - The box collider lets physics queries (Physics.OverlapBox, Physics.Raycast) find other cars. That is the
///     base for the proximity sensor.
///   - Kinematic bodies do not push each other, so cars still do not crash into each other physically.
///   - The roads, houses and ground keep no colliders (CLAUDE.md).
/// Safe to run again: it updates the existing collider and Rigidbody instead of adding more.
/// Stop Play mode before running this (menu items fail in Play mode).
/// </summary>
public static class CarSensors
{
    // Extra size added to every side of the box, in tiles, so a car that is almost touching still counts as close.
    private const float BoxMarginTiles = 0.02f;

    // Folder with the car prefabs that TrafficSpawner uses (Stage 7a builds them). Change this when the car pack changes.
    private const string CarPrefabFolder = "Assets/Art/GenericCars/Prefabs";

    [MenuItem("Delivery/Stage 7b - Add Car Colliders (scene)")]
    public static void Build()
    {
        if (Application.isPlaying)
        {
            Debug.LogError("[CarSensors] Stop Play mode first. Nothing was changed.");
            return;
        }

        // 1. The car prefabs. TrafficSpawner creates the traffic cars from these when Play starts, so the sensor
        //    goes on the prefab and every spawned car gets it. The cars do not exist in the edit-mode scene.
        int prefabsDone = 0;
        foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { CarPrefabFolder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var contents = PrefabUtility.LoadPrefabContents(path);
            bool added = AddSensor(contents);
            PrefabUtility.SaveAsPrefabAsset(contents, path);
            PrefabUtility.UnloadPrefabContents(contents);
            if (added) prefabsDone++;
        }

        // 2. The van in the scene (a scene instance of the minivan, so it is changed directly).
        var van = GameObject.Find("Van");
        bool vanDone = van != null && AddSensor(van);

        if (prefabsDone == 0 && !vanDone)
        {
            Debug.LogError($"[CarSensors] No car prefabs in {CarPrefabFolder} and no Van in the scene. Nothing changed.");
            return;
        }

        if (van != null)
        {
            EditorSceneManager.MarkSceneDirty(van.scene);
            EditorSceneManager.SaveScene(van.scene);
        }
        Debug.Log($"[CarSensors] Sensors on {prefabsDone} car prefabs in {CarPrefabFolder} and {(vanDone ? "the van" : "no van")}. Scene saved.");
    }

    /// <summary>Adds or updates one box collider and one kinematic Rigidbody on 'root'. Returns false if it has no meshes.</summary>
    private static bool AddSensor(GameObject root)
    {
        var renderers = root.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return false;

        // Box in the car's own space, so it turns with the car. Each renderer's world box corners are converted
        // into that space and combined into one box.
        bool first = true;
        var localBounds = new Bounds(Vector3.zero, Vector3.zero);
        foreach (var renderer in renderers)
        {
            var worldBounds = renderer.bounds;
            for (int corner = 0; corner < 8; corner++)
            {
                var worldCorner = new Vector3(
                    (corner & 1) == 0 ? worldBounds.min.x : worldBounds.max.x,
                    (corner & 2) == 0 ? worldBounds.min.y : worldBounds.max.y,
                    (corner & 4) == 0 ? worldBounds.min.z : worldBounds.max.z);
                var localCorner = root.transform.InverseTransformPoint(worldCorner);
                if (first)
                {
                    localBounds = new Bounds(localCorner, Vector3.zero);
                    first = false;
                }
                else
                {
                    localBounds.Encapsulate(localCorner);
                }
            }
        }

        var box = root.GetComponent<BoxCollider>();
        if (box == null) box = root.AddComponent<BoxCollider>();
        var margin = new Vector3(BoxMarginTiles, BoxMarginTiles, BoxMarginTiles);
        box.center = localBounds.center;
        box.size = localBounds.size + margin;

        var body = root.GetComponent<Rigidbody>();
        if (body == null) body = root.AddComponent<Rigidbody>();
        body.isKinematic = true;     // moved by code only
        body.useGravity = false;
        return true;
    }
}
#endif
