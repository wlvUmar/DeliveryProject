using DeliveryRouting;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Last build stage: makes the city cheaper to draw (Docs\08). Run it after all other stages, and again
/// after any stage that rebuilds a group, because a rebuilt group loses these settings.
///  1. Parts of the city that never move are marked static, so Unity combines them into fewer, bigger
///     meshes when Play starts (static batching). 700 road pieces become a few draw calls.
///  2. Flat things (roads, sidewalks, ground, stop markers) stop casting shadows: their shadow is
///     invisible anyway, and every shadow caster is drawn a second time for the shadow map.
/// The van, the cameras and the moving parts are not touched.
/// </summary>
public static class SceneOptimizer
{
    // Groups under DeliveryCity that never move.
    private static readonly string[] StaticGroups =
        { "Roads", "Ground", "Sidewalks", "Houses", "Trees", "Warehouses", "StreetLights", "TrafficLights" };

    // Groups that lie flat on the ground, so their shadows cannot be seen.
    private static readonly string[] FlatGroups = { "Roads", "Ground", "Sidewalks", "Spots" };

    // The static flags set on every object in StaticGroups:
    //   BatchingStatic: Unity may merge the object's mesh with others that share a material (static batching).
    //   OccluderStatic: the object can hide things behind it from the camera (occlusion culling).
    //   OccludeeStatic: the object itself can be skipped when something hides it.
    private const StaticEditorFlags StaticFlags =
        StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic;

    /// <summary>
    /// Stage 9 menu item. Sets the static flags on every object in StaticGroups and turns off shadow casting
    /// on every renderer in FlatGroups, then saves the open scene.
    /// </summary>
    [MenuItem("Delivery/Stage 9 - Optimise Scene (static batching, shadows)")]
    public static void Optimise()
    {
        var layout = Object.FindObjectOfType<CityLayout>();
        if (layout == null)
        {
            Debug.LogError("[SceneOptimizer] No CityLayout in the open scene. Open DeliveryDemo first.");
            return;
        }
        Transform city = layout.transform;

        int staticCount = 0;   // objects marked static, for the log
        foreach (string group in StaticGroups)
        {
            Transform groupRoot = city.Find(group);
            if (groupRoot == null) continue;
            // GetComponentsInChildren with true also finds inactive children, and includes the group itself.
            foreach (Transform part in groupRoot.GetComponentsInChildren<Transform>(true))
            {
                GameObjectUtility.SetStaticEditorFlags(part.gameObject, StaticFlags);
                staticCount++;
            }
        }

        // Shadow casting: whether a renderer is drawn into the shadow map, so it throws a shadow on other things.
        int shadowsOff = 0;   // renderers changed, for the log
        foreach (string group in FlatGroups)
        {
            Transform groupRoot = city.Find(group);
            if (groupRoot == null) continue;
            foreach (var meshRenderer in groupRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (meshRenderer.shadowCastingMode == ShadowCastingMode.Off) continue;
                meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                shadowsOff++;
            }
        }

        EditorSceneManager.MarkSceneDirty(city.gameObject.scene);
        EditorSceneManager.SaveScene(city.gameObject.scene);
        Debug.Log($"[SceneOptimizer] Marked {staticCount} objects static; turned off shadows on {shadowsOff} flat renderers. Scene saved.");
    }
}
