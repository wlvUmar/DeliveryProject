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
    private const string ScenePath = "Assets/Scenes/DeliveryDemo.unity";   // the delivery city scene
    // The van is the minivan of the Generic Passenger Cars pack (Stage 7a builds the prefab), painted white, so it
    // looks like the traffic cars. Before 2026-12-06 it was the Kenney van, which stood out next to them.
    private const string VanModelPath = "Assets/Art/GenericCars/Prefabs/Minivan.prefab";
    private const string VanPaintPath = "Assets/Art/GenericCars/Materials/Body_Van.mat";   // white copy of the minivan paint
    // The MobileNet image recognition model (ONNX file) that the demo controller uses to recognise parcels.
    private const string MobileNetPath = "Assets/Models/mobilenetv2-7.onnx";

    // The minivan is 5.2 m long; like the traffic cars it is drawn 1.82 times real size (TrafficSpawner.CarSizeScale)
    // so it fits the Kenney houses: 5.2 x 1.82 = 9.5 m. One tile is 8 m, so the van is 9.5 / 8 tiles long.
    private const float VanLengthMetres = 9.5f;   // van length in metres
    private const float MetresPerTile = 8f;       // real-world size of one tile (see Docs/01)

    /// <summary>
    /// Stage 4 menu item. Opens the city scene, adds or reuses the RoadNetwork and DemoController,
    /// replaces the van with a fresh one, sets up the three cameras and saves the scene.
    /// </summary>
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
        // Scale factor: the wanted length in tiles divided by the model's own length.
        float tilesPerModelUnit = (VanLengthMetres / MetresPerTile) / modelLength;
        model.transform.localScale = Vector3.one * tilesPerModelUnit;

        // Step 3: put the centre of the car on the van, with its wheels on the road.
        bounds = BoundsOf(model);
        Vector3 vanPosition = van.transform.position;
        model.transform.position += new Vector3(vanPosition.x - bounds.center.x,
                                                -bounds.min.y,
                                                vanPosition.z - bounds.center.z);

        PaintWhite(model);
        Debug.Log($"[VanSetup] Van is {VanLengthMetres} m long. If it drives backwards, rotate the Model child by 180 degrees on Y.");
    }

    /// <summary>Gives the van's body a white copy of its paint material (the traffic cars keep theirs).</summary>
    private static void PaintWhite(GameObject model)
    {
        var white = AssetDatabase.LoadAssetAtPath<Material>(VanPaintPath);
        foreach (var part in model.GetComponentsInChildren<Renderer>())
        {
            var slots = part.sharedMaterials;
            for (int slot = 0; slot < slots.Length; slot++)
            {
                if (slots[slot] == null || !slots[slot].name.StartsWith("Body_")) continue;
                if (white == null)
                {
                    white = new Material(slots[slot]) { name = "Body_Van" };
                    white.SetColor("_BaseColor", Color.white);
                    AssetDatabase.CreateAsset(white, VanPaintPath);
                }
                slots[slot] = white;
            }
            part.sharedMaterials = slots;
        }
    }

    /// <summary>
    /// Stage 4b: swaps only the van's model for the current one (VanModelPath), and keeps everything else on the van
    /// (its tuned settings). The van's length changes, so its half length and stop line follow: the stop line is set
    /// so the van's front stops at the same place as before (StopFrontTiles before the junction centre).
    /// </summary>
    [MenuItem("Delivery/Stage 4b - Replace Van Model (scene)")]
    public static void ReplaceVanModel()
    {
        var van = GameObject.Find("DeliveryCity/Van");
        if (van == null)
        {
            Debug.LogError("[VanSetup] No DeliveryCity/Van in the open scene. Run Stage 4 first.");
            return;
        }
        var oldModel = van.transform.Find("Model");
        if (oldModel != null) Object.DestroyImmediate(oldModel.gameObject);
        AddVanModel(van);

        var agent = van.GetComponent<DeliveryAgent>();
        agent.VanHalfLength = VanLengthMetres / MetresPerTile * 0.5f;
        agent.StopLineTiles = StopFrontTiles + agent.VanHalfLength;
        EditorSceneManager.MarkSceneDirty(van.scene);
        EditorSceneManager.SaveScene(van.scene);
        Debug.Log($"[VanSetup] Van model replaced: half length {agent.VanHalfLength:F3} tiles, stop line {agent.StopLineTiles:F3} tiles. Scene saved.");
    }

    // Where the van's front stops before a signal junction, in tiles from the junction centre (1.7 - 0.34 with the old
    // 5.4 m van; keeps the dashcam the same 5.6 m from the light).
    private const float StopFrontTiles = 1.36f;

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
        foreach (string cameraName in unwanted)
        {
            var oldCamera = GameObject.Find(cameraName);
            if (oldCamera != null) Object.DestroyImmediate(oldCamera);
        }

        // CameraRig is the script that moves a camera: free flight, or following the van when StartFollowing is true.
        // Make the free and van cameras by copying the overview camera, so they keep the same look.
        var freeCamera = Object.Instantiate(overview, overview.transform.parent);
        freeCamera.name = "Cam 2 Free camera";
        freeCamera.tag = "Untagged";
        freeCamera.GetComponent<Camera>().enabled = false;
        freeCamera.AddComponent<CameraRig>();

        var vanCamera = Object.Instantiate(overview, overview.transform.parent);
        vanCamera.name = "Cam 3 Van camera";
        vanCamera.tag = "Untagged";
        vanCamera.GetComponent<Camera>().enabled = false;
        vanCamera.AddComponent<CameraRig>().StartFollowing = true;

        switcher.Cameras.Clear();
        switcher.Cameras.Add(overview.GetComponent<Camera>());
        switcher.Cameras.Add(freeCamera.GetComponent<Camera>());
        switcher.Cameras.Add(vanCamera.GetComponent<Camera>());
        switcher.StartIndex = 2;   // open on the van camera
    }

    /// <summary>
    /// The combined size of every renderer under a GameObject (world space). A renderer's bounds is the box
    /// around what it draws; Encapsulate grows the box to include each one. Returns a 1-unit box if there are none.
    /// </summary>
    private static Bounds BoundsOf(GameObject target)
    {
        var renderers = target.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return new Bounds(target.transform.position, Vector3.one);

        var bounds = renderers[0].bounds;
        foreach (var childRenderer in renderers) bounds.Encapsulate(childRenderer.bounds);
        return bounds;
    }
}
