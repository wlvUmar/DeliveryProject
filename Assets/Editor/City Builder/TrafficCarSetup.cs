using System.Collections.Generic;
using DeliveryRouting;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Stage 7: adds the traffic cars (Docs\15). Creates the "TrafficCars" object under DeliveryCity with a
/// TrafficSpawner and the Kenney car models. The cars themselves are created when Play starts.
/// Safe to run again: the old object is replaced. Run Stage 9 afterwards.
/// </summary>
public static class TrafficCarSetup
{
    private const string ModelFolder = "Assets/Art/Kenney/car-kit/Models/FBX format/";
    private const string GenericFolder = "Assets/Art/GenericCars/Prefabs";

    // Everyday cars only (no fire engines or rubbish lorries in normal traffic).
    private static readonly string[] ModelNames = { "sedan", "sedan-sports", "hatchback-sports", "suv", "suv-luxury", "taxi", "van", "police" };

    [MenuItem("Delivery/Stage 7 - Add Traffic Cars (scene)")]
    public static void Build()
    {
        var layout = Object.FindObjectOfType<CityLayout>();
        if (layout == null)
        {
            Debug.LogError("[Traffic] No CityLayout in the open scene. Open DeliveryDemo first.");
            return;
        }
        var old = layout.transform.Find("TrafficCars");
        if (old != null) Object.DestroyImmediate(old.gameObject);

        // Prefer the realistic Generic Passenger Cars (Stage 7a builds their prefabs): MobileNet recognises them far
        // better from the dashcam than the Kenney cars (Docs\15). Fall back to Kenney if they are missing.
        var models = new List<GameObject>();
        foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { GenericFolder }))
            models.Add(AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid)));
        bool generic = models.Count > 0;
        if (!generic)
        {
            foreach (var name in ModelNames)
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelFolder + name + ".fbx");
                if (model != null) models.Add(model);
                else Debug.LogWarning($"[Traffic] Car model not found: {ModelFolder}{name}.fbx");
            }
        }

        var root = new GameObject("TrafficCars");
        root.transform.SetParent(layout.transform, false);
        var spawner = root.AddComponent<TrafficSpawner>();
        spawner.CarModels = models.ToArray();
        spawner.ModelsInMetres = generic;   // the generic cars keep their real size; Kenney cars are scaled

        EditorSceneManager.MarkSceneDirty(layout.gameObject.scene);
        EditorSceneManager.SaveScene(layout.gameObject.scene);
        Debug.Log($"[Traffic] Added TrafficCars: {models.Count} {(generic ? "generic" : "Kenney")} car models, {spawner.CarCount} cars when Play starts. Scene saved.");
    }
}
