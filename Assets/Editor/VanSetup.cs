using DeliveryRouting;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Stage 4 setup. Run it from the menu: Delivery > Stage 4 - Add Van and Demo Controller (scene).
///
/// It adds to the city:
///   - a RoadNetwork (the roads the van may drive on),
///   - the van (a car model with a DeliveryAgent script),
///   - the DemoController (the buttons, panels and keys),
///   - three cameras: Overview, Free camera and Van camera.
///
/// It is safe to run again: it replaces the van and the cameras instead of adding copies.
/// </summary>
public static class VanSetup
{
    private const string ScenePath = "Assets/Scenes/DeliveryDemo.unity";
    private const string VanModelPath = "Assets/Art/Kenney/car-kit/Models/FBX format/van.fbx";
    private const string MobileNetPath = "Assets/Models/mobilenetv2-7.onnx";

    // The real van is about 4.5 m long. We made it 20% bigger: 4.5 x 1.2 = 5.4 m.
    // One tile is 8 m, so the van is 5.4 / 8 tiles long.
    private const float VanLengthMetres = 5.4f;
    private const float MetresPerTile = 8f;

    [MenuItem("Delivery/Stage 4 - Add Van and Demo Controller (scene)")]
    public static void AddVan()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        var city = GameObject.Find("DeliveryCity");
        if (city == null)
        {
            Debug.LogError("[VanSetup] No DeliveryCity in the scene. Run Stage 1 first.");
            return;
        }

        // The road network reads the city layout from the same object.
        var layout = city.GetComponent<CityLayout>();
        var network = city.GetComponent<RoadNetwork>();
        if (network == null) network = city.AddComponent<RoadNetwork>();
        network.Layout = layout;

        // Replace any van from an earlier run.
        var oldVan = city.transform.Find("Van");
        if (oldVan != null) Object.DestroyImmediate(oldVan.gameObject);

        var van = new GameObject("Van");
        van.transform.SetParent(city.transform, false);
        var agent = van.AddComponent<DeliveryAgent>();
        agent.Network = network;

        AddVanModel(van);

        // The demo controller runs the buttons, panels and keys.
        var controller = city.GetComponent<DeliveryDemoController>();
        if (controller == null) controller = city.AddComponent<DeliveryDemoController>();
        controller.MobileNetModel = AssetDatabase.LoadAssetAtPath<ModelAsset>(MobileNetPath);

        SetUpCameras(city);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log("[VanSetup] Stage 4 built and saved: road network, van, demo controller, three cameras.");
    }

    /// <summary>Adds the car model under the van and sizes it to the real length.</summary>
    private static void AddVanModel(GameObject van)
    {
        var vanAsset = AssetDatabase.LoadAssetAtPath<GameObject>(VanModelPath);
        if (vanAsset == null)
        {
            Debug.LogError($"[VanSetup] Van model not found at {VanModelPath}.");
            return;
        }

        var model = (GameObject)PrefabUtility.InstantiatePrefab(vanAsset);
        model.name = "Model";
        model.transform.SetParent(van.transform, false);
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;

        // Step 1: turn the model so its length runs along Z (the direction the van drives).
        Bounds bounds = BoundsOf(model);
        if (bounds.size.x > bounds.size.z) model.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);

        // Step 2: scale so the length matches VanLengthMetres.
        bounds = BoundsOf(model);
        float modelLength = Mathf.Max(bounds.size.x, bounds.size.z);
        float tilesPerModelUnit = (VanLengthMetres / MetresPerTile) / modelLength;
        model.transform.localScale = Vector3.one * tilesPerModelUnit;

        // Step 3: put the centre of the car on the van, with its wheels on the road.
        bounds = BoundsOf(model);
        Vector3 vanPos = van.transform.position;
        model.transform.position += new Vector3(vanPos.x - bounds.center.x,
                                                -bounds.min.y,
                                                vanPos.z - bounds.center.z);

        Debug.Log($"[VanSetup] Van is {VanLengthMetres} m long. If it drives backwards, rotate the Model child by 180 degrees on Y.");
    }

    /// <summary>
    /// Keeps three cameras and removes the rest:
    ///   Cam 1 Overview     the whole city from above (the one Stage 1 made)
    ///   Cam 2 Free camera  you fly it with WASD and the mouse
    ///   Cam 3 Van camera   sits behind the van and follows it (opens on this one)
    /// </summary>
    private static void SetUpCameras(GameObject city)
    {
        var switcher = city.GetComponent<CameraSwitcher>();
        var overview = GameObject.Find("Cam 1 Overview");
        if (switcher == null || overview == null)
        {
            Debug.LogWarning("[VanSetup] Cam 1 Overview or CameraSwitcher missing, cameras not set up.");
            return;
        }

        // Remove the fixed cameras from Stage 1 and any cameras from earlier runs.
        string[] unwanted =
        {
            "Cam 2 Top-down", "Cam 3 Street", "Cam 4 Corner",
            "Cam 5 Orbit", "Cam 6 Van follow", "Cam 2 Free camera", "Cam 3 Van camera"
        };
        foreach (string name in unwanted)
        {
            var old = GameObject.Find(name);
            if (old != null) Object.DestroyImmediate(old);
        }

        // Make the free and van cameras by copying the overview camera, so they keep the same look.
        var free = Object.Instantiate(overview, overview.transform.parent);
        free.name = "Cam 2 Free camera";
        free.tag = "Untagged";
        free.GetComponent<Camera>().enabled = false;
        free.AddComponent<CameraRig>();

        var van = Object.Instantiate(overview, overview.transform.parent);
        van.name = "Cam 3 Van camera";
        van.tag = "Untagged";
        van.GetComponent<Camera>().enabled = false;
        van.AddComponent<CameraRig>().StartFollowing = true;

        switcher.Cameras.Clear();
        switcher.Cameras.Add(overview.GetComponent<Camera>());
        switcher.Cameras.Add(free.GetComponent<Camera>());
        switcher.Cameras.Add(van.GetComponent<Camera>());
        switcher.StartIndex = 2;   // open on the van camera
    }

    /// <summary>The combined size of every renderer under a GameObject (world space).</summary>
    private static Bounds BoundsOf(GameObject go)
    {
        var renderers = go.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return new Bounds(go.transform.position, Vector3.one);

        var bounds = renderers[0].bounds;
        foreach (var r in renderers) bounds.Encapsulate(r.bounds);
        return bounds;
    }
}
