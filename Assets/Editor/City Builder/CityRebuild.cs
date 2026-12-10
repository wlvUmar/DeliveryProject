using UnityEditor;
using UnityEngine;

namespace DeliveryRouting.Editor
{
    /// <summary>
    /// One menu item that rebuilds the whole delivery city with a new seed. It runs the stage menu items in the order
    /// in Docs/08-build-pipeline.md. Each stage saves the scene itself. Stage 1 creates a new scene, so the old scene is
    /// replaced. Run it only in Edit mode (Stop Play first).
    /// </summary>
    public static class CityRebuild
    {
        // Stage menu items in order. Stage 1 already calls 1c (plain asphalt). Stage 7a (car prefabs) is one-off and
        // is not run here. Stage 5 has no menu item.
        private static readonly string[] StagePaths =
        {
            "Delivery/Stage 1 - Build Roads (next random seed)",
            "Delivery/Stage 1b - Add Warehouses (scene)",
            "Delivery/Stage 2 - Add Houses (scene seed)",
            "Delivery/Stage 3 - Place Depot and Delivery Spots (scene seed)",
            "Delivery/Stage 4 - Add Van and Demo Controller (scene)",
            "Delivery/Stage 4b - Replace Van Model (scene)",
            "Delivery/Stage 6 - Add Traffic Lights (scene)",
            "Delivery/Lighting - Add Street Lights (scene)",
            "Delivery/Stage 7 - Add Traffic Cars (scene)",
            "Delivery/Stage 1d - Add Road Markings",
            "Delivery/Stage 7b - Add Car Colliders (scene)",
            "Delivery/Stage 9 - Optimise Scene (static batching, shadows)",
        };

        private const string LastSeedPref = "Delivery.LastSeed";

        /// <summary>Rebuilds the city with the next seed (the last seed plus one) and runs every stage in order.</summary>
        [MenuItem("Delivery/Rebuild City (new seed, all stages)")]
        public static void RebuildCity()
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogError("[CityRebuild] Stop Play mode first. Menu items fail silently in Play mode.");
                return;
            }

            for (int i = 0; i < StagePaths.Length; i++)
            {
                string path = StagePaths[i];
                EditorUtility.DisplayProgressBar("Rebuilding city", path, (float)i / StagePaths.Length);
                bool ran;
                try
                {
                    ran = EditorApplication.ExecuteMenuItem(path);
                }
                finally
                {
                    EditorUtility.ClearProgressBar();
                }

                if (!ran)
                {
                    Debug.LogError($"[CityRebuild] Stopped: the menu item was not found or did not run: {path}. "
                        + "Check the Console for the stage's own errors, then run the rest by hand.");
                    return;
                }
            }

            Debug.Log($"[CityRebuild] Done. City seed {EditorPrefs.GetInt(LastSeedPref, 0)}. All {StagePaths.Length} stages ran in order.");
        }
    }
}
