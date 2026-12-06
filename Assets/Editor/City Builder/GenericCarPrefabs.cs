using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Stage 7a: builds one prefab per car from the "Generic Passenger Cars" pack (Docs\15).
/// The pack is a single showroom file: 10 car bodies standing in a circle at different angles, their wheels as
/// separate objects, and a round display floor. For each body this
///   1. takes the 4 wheels nearest to it,
///   2. moves the car so the middle of its wheels is at the origin, on the ground,
///   3. turns it so it faces +z (like the Kenney cars, which TrafficSpawner expects),
///   4. gives it its own materials. The pack paints each car one colour in its texture (some of them black or dark
///      olive). Textures/Paint/<Car>Paint.png is a light grey copy of that texture (made once with a small Python
///      script, see Docs\15), so TrafficSpawner can give every car its own colour by tinting it (_BaseColor),
///   5. saves it as Assets/Art/GenericCars/Prefabs/<Car>.prefab.
/// Which end of a car is the front cannot be read from the wheels, so FrontIsMinusAxis lists the cars that would
/// face backwards; it was set by looking at a rendered picture of each prefab.
/// </summary>
public static class GenericCarPrefabs
{
    private const string Folder = "Assets/Art/GenericCars";
    private const string ModelPath = Folder + "/GenericCars.fbx";

    // Body object name in the pack -> car name used for the textures and the prefab.
    private static readonly Dictionary<string, string> Bodies = new Dictionary<string, string>
    {
        { "Compact Body", "Compact" }, { "Coupe Body", "Coupe" }, { "Hatchback Body", "Hatchback" },
        { "minivan body", "Minivan" }, { "Offroad Body", "Offroad" }, { "Pickup Body", "Pickup" },
        { "Sedan Body", "Sedan" }, { "Sport body", "Sport" }, { "SUV Body", "SUV" }, { "Wagon Body", "Wagon" },
    };

    // Paint texture of each car (the pack ships one colour per car).
    private static readonly Dictionary<string, string> Paint = new Dictionary<string, string>
    {
        { "Compact", "CompactBlue" }, { "Coupe", "CoupeBlue" }, { "Hatchback", "HatchbackYellow" },
        { "Minivan", "MinivanRed" }, { "Offroad", "OffroadGreen" }, { "Pickup", "PickupGreen" },
        { "Sedan", "SedanYellow" }, { "Sport", "SportRed" }, { "SUV", "SUVBlack" }, { "Wagon", "WagonBlue" },
    };

    // Cars whose front points along the negative long axis found from the wheels (set after looking at them).
    // Checked on Screenshots/generic-cars-front.png (2026-12-06).
    private static readonly HashSet<string> FrontIsMinusAxis = new HashSet<string>
        { "Coupe", "Minivan", "Offroad", "Pickup", "Sedan", "SUV", "Wagon" };

    [MenuItem("Delivery/Stage 7a - Build Generic Car Prefabs")]
    public static void Build()
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
        if (model == null)
        {
            Debug.LogError($"[Cars] {ModelPath} not found.");
            return;
        }
        System.IO.Directory.CreateDirectory(Folder + "/Prefabs");
        System.IO.Directory.CreateDirectory(Folder + "/Materials");

        // Find every body and wheel in the showroom, with its centre on the ground plane.
        var showroom = (GameObject)Object.Instantiate(model);
        var bodies = new List<Transform>();
        var wheels = new List<Transform>();
        foreach (Transform part in showroom.transform)
        {
            if (Bodies.ContainsKey(part.name)) bodies.Add(part);
            else if (part.name.StartsWith("Wheel")) wheels.Add(part);
        }
        // Each wheel belongs to the nearest body.
        var wheelsOf = bodies.ToDictionary(body => body, body => new List<Transform>());
        foreach (var wheel in wheels)
        {
            var centre = CentreOf(wheel);
            var nearest = bodies.OrderBy(body => FlatDistance(CentreOf(body), centre)).First();
            wheelsOf[nearest].Add(wheel);
        }

        var glass = MakeMaterial("Glass", null, new Color(0.12f, 0.15f, 0.2f), 0f, 0.3f);
        Matte(glass);
        var lights = MakeMaterial("Lights", Folder + "/Textures/lights.jpg", Color.white, 0f, 0.6f);
        int built = 0;
        foreach (var body in bodies)
        {
            string carName = Bodies[body.name];
            var carWheels = wheelsOf[body];
            if (carWheels.Count != 4) Debug.LogWarning($"[Cars] {carName}: {carWheels.Count} wheels found (expected 4).");

            // centre: middle of the wheels on the ground. axis: the car's long direction (wheelbase), from the wheels.
            Vector3 centre = Vector3.zero;
            foreach (var wheel in carWheels) centre += CentreOf(wheel);
            centre /= Mathf.Max(1, carWheels.Count);
            centre.y = 0f;
            Vector3 axis = LongAxis(carWheels.Select(CentreOf).ToList(), CentreOf(body) - centre);
            if (FrontIsMinusAxis.Contains(carName)) axis = -axis;

            // Build the car: a root at 'centre' facing 'axis', with copies of the body and wheels under it.
            var car = new GameObject(carName);
            car.transform.SetPositionAndRotation(centre, Quaternion.LookRotation(axis, Vector3.up));
            // Paint: the light grey copy of the pack's paint texture (keeps the panel lines, grille and handles) tinted
            // per car at runtime (TrafficSpawner.PaintColours). A soft gloss (specular highlight on, smoothness 0.4)
            // so it reads as car paint, but no reflections of the sky (those made it look like chrome).
            var bodyMaterial = MakeMaterial("Body_" + carName, $"{Folder}/Textures/Paint/{carName}Paint.png", Color.white, 0f, 0.4f);
            NoReflections(bodyMaterial);
            CopyUnder(body, car.transform, bodyMaterial, glass, lights, bodyMaterial);
            foreach (var wheel in carWheels)
            {
                string letter = wheel.name.Length > 6 ? wheel.name.Substring(6, 1) : "A";   // Wheel_A001 -> A
                var wheelMaterial = MakeMaterial("Wheel_" + letter, WheelTexture(letter), new Color(0.2f, 0.2f, 0.2f), 0f, 0.1f);
                Matte(wheelMaterial);
                CopyUnder(wheel, car.transform, bodyMaterial, glass, lights, wheelMaterial);
            }
            // Put the root at the origin facing +z, then save.
            car.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            PrefabUtility.SaveAsPrefabAsset(car, $"{Folder}/Prefabs/{carName}.prefab");
            Object.DestroyImmediate(car);
            built++;
        }
        Object.DestroyImmediate(showroom);
        AssetDatabase.SaveAssets();
        Debug.Log($"[Cars] Built {built} car prefabs in {Folder}/Prefabs.");
    }

    /// <summary>Copies 'part' under 'parent', keeping its place, and picks a material for each of its material slots by name.</summary>
    private static void CopyUnder(Transform part, Transform parent, Material body, Material glass, Material lights, Material other)
    {
        var copy = Object.Instantiate(part.gameObject, part.position, part.rotation);
        copy.name = part.name;
        copy.transform.localScale = part.lossyScale;
        copy.transform.SetParent(parent, true);
        foreach (var renderer in copy.GetComponentsInChildren<Renderer>())
        {
            var slots = renderer.sharedMaterials;
            for (int i = 0; i < slots.Length; i++)
            {
                string slot = slots[i] != null ? slots[i].name : "";
                slots[i] = slot == "Glass" ? glass : slot == "Optics" ? lights : slot == "Body" ? body : other;
            }
            renderer.sharedMaterials = slots;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
        }
    }

    /// <summary>
    /// The car's long direction on the ground, from its wheel centres: the direction in which the wheels are spread
    /// out most (principal axis of the 4 points). 'hint' (body centre minus wheel centre) only picks a sign, so the
    /// result is stable; FrontIsMinusAxis flips cars that end up backwards.
    /// </summary>
    private static Vector3 LongAxis(List<Vector3> points, Vector3 hint)
    {
        Vector3 mean = Vector3.zero;
        foreach (var p in points) mean += p;
        mean /= Mathf.Max(1, points.Count);
        // 2 x 2 covariance of the x and z coordinates.
        float xx = 0f, xz = 0f, zz = 0f;
        foreach (var p in points)
        {
            float dx = p.x - mean.x, dz = p.z - mean.z;
            xx += dx * dx; xz += dx * dz; zz += dz * dz;
        }
        // Angle of the main axis of that covariance: 0.5 * atan2(2xz, xx - zz).
        float angle = 0.5f * Mathf.Atan2(2f * xz, xx - zz);
        var axis = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
        if (Vector3.Dot(axis, hint) < 0f) axis = -axis;
        return axis.normalized;
    }

    private static string WheelTexture(string letter)
    {
        foreach (var name in new[] { $"Wheel_{letter}_Diffuse", $"wheel_{letter}_Diffuse" })
        {
            string path = $"{Folder}/Textures/{name}.png";
            if (AssetDatabase.LoadAssetAtPath<Texture2D>(path) != null) return path;
        }
        return null;
    }

    /// <summary>A URP Lit material saved under Materials (reused if it exists).</summary>
    private static Material MakeMaterial(string name, string texturePath, Color colour, float metallic, float smoothness)
    {
        string path = $"{Folder}/Materials/{name}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(material, path);
        }
        material.SetColor("_BaseColor", colour);
        material.SetTexture("_BaseMap", texturePath != null ? AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath) : null);
        material.SetFloat("_Metallic", metallic);
        material.SetFloat("_Smoothness", smoothness);
        EditorUtility.SetDirty(material);
        return material;
    }

    /// <summary>
    /// Turns off the shiny parts of a URP Lit material: specular highlights (the bright spot from the sun) and
    /// environment reflections (the sky mirrored in the paint), so it looks like the flat Kenney models.
    /// </summary>
    private static void Matte(Material material)
    {
        material.SetFloat("_SpecularHighlights", 0f);
        material.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
        material.SetFloat("_EnvironmentReflections", 0f);
        material.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
        EditorUtility.SetDirty(material);
    }

    /// <summary>Keeps the highlight from the sun but turns off the mirrored sky (environment reflections).</summary>
    private static void NoReflections(Material material)
    {
        material.SetFloat("_SpecularHighlights", 1f);
        material.DisableKeyword("_SPECULARHIGHLIGHTS_OFF");
        material.SetFloat("_EnvironmentReflections", 0f);
        material.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
        EditorUtility.SetDirty(material);
    }

    private static Vector3 CentreOf(Transform part)
    {
        var renderer = part.GetComponent<Renderer>();
        return renderer != null ? renderer.bounds.center : part.position;
    }

    private static float FlatDistance(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
}
