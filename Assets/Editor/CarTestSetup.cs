using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Builds a separate test scene for car physics: a flat road, a race car with four
/// wheel colliders, and a chase camera. Run it from: Delivery > Car Test - Build Scene.
/// It makes Assets/Scenes/CarTest.unity. The delivery city is not touched.
/// </summary>
public static class CarTestSetup
{
    private const string ScenePath = "Assets/Scenes/CarTest.unity";
    // The same van as the Stage 4 delivery city, at the same size (5.4 m long).
    private const string BodyPath = "Assets/Art/Kenney/car-kit/Models/FBX format/van.fbx";
    private const string WheelPath = "Assets/Art/Kenney/car-kit/Models/FBX format/wheel-default.fbx";

    private const float CarLengthMetres = 5.4f;
    private const float WheelRadius = 0.33f;     // wheel diameter about 0.66 m
    private const float SpringRestHeight = 0.5f;
    private const float CarMassKg = 1250f;
    private const float RideHeightMetres = 0.15f; // gap between the tyres and the body
    private const float WheelThickness = 0.6f;   // 1 = the model's own width, lower = thinner tyre (look only)
    private const float WheelSizeFactor = 1.0f;  // 1 = the van's own wheel size. 1.15 was tried and did not fit the arches
    private const float FrontGripStiffness = 2.0f;   // front tyres: strong grip to steer with
    // Rear tyres: the forward grip is kept so the van can pull away; the sideways grip is lower so the
    // rear slides when you turn. (WheelCollider treats forward and sideways grip separately.)
    private const float RearForwardGrip = 1.8f;
    private const float RearSideGrip = 2.2f;
    private const float InertiaMultiplier = 1.0f;    // how hard the body is to rotate (1 = as the box formula; higher = heavier feel)

    [MenuItem("Delivery/Car Test - Build Scene")]
    public static void Build()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

        BuildGround();

        var car = BuildCar();

        // The default Main Camera becomes the chase camera.
        var cam = Camera.main;
        if (cam != null)
        {
            var ctrl = car.GetComponent<CarController>();
            ctrl.ChaseCam = cam;
            cam.transform.position = car.transform.position - car.transform.forward * 7f + Vector3.up * 3f;
            cam.transform.LookAt(car.transform.position + Vector3.up);
        }

        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log("[CarTest] Scene built and saved. Press Play, then W to drive.");
    }

    /// <summary>A grey ground, a dark road down the middle, and some posts on the side to show speed.</summary>
    private static void BuildGround()
    {
        var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.name = "Ground";
        ground.transform.localScale = new Vector3(40f, 1f, 40f);      // 400 m square
        ground.GetComponent<Renderer>().material.color = new Color(0.32f, 0.36f, 0.32f);

        var road = GameObject.CreatePrimitive(PrimitiveType.Cube);
        road.name = "Road";
        road.transform.localScale = new Vector3(9f, 0.1f, 400f);
        road.transform.position = new Vector3(0f, 0.05f, 0f);
        road.GetComponent<Renderer>().material.color = new Color(0.18f, 0.18f, 0.2f);

        // Posts every 20 m on both sides, so the speed is easy to see.
        var posts = new GameObject("Posts");
        for (int z = -180; z <= 180; z += 20)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                var post = GameObject.CreatePrimitive(PrimitiveType.Cube);
                post.name = "Post";
                post.transform.SetParent(posts.transform, false);
                post.transform.localScale = new Vector3(1f, 4f, 1f);
                post.transform.position = new Vector3(side * 8f, 2f, z);
                post.GetComponent<Renderer>().material.color = new Color(0.9f, 0.6f, 0.2f);
            }
        }
    }

    /// <summary>Builds the car: body, four wheel anchors and four wheel models.</summary>
    private static GameObject BuildCar()
    {
        var bodyAsset = AssetDatabase.LoadAssetAtPath<GameObject>(BodyPath);
        var wheelAsset = AssetDatabase.LoadAssetAtPath<GameObject>(WheelPath);
        if (bodyAsset == null || wheelAsset == null)
        {
            Debug.LogError("[CarTest] Car or wheel model not found in the car kit.");
            return null;
        }

        // Built at the origin, so the bounds below are easy to read. Moved up at the end.
        var car = new GameObject("RaceCar");
        car.transform.position = Vector3.zero;

        var rb = car.AddComponent<Rigidbody>();
        rb.mass = CarMassKg;
        rb.centerOfMass = new Vector3(0f, -0.3f, 0f);
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        // More solver passes: the project default (6 / 1) lets the suspension bounce and jitter.
        rb.solverIterations = 20;
        rb.solverVelocityIterations = 8;
        // Set the inertia by hand. Unity works it out from the colliders, and this car has none on its body,
        // so the automatic value was tiny and the car spun up into the air.
        // Box inertia for a 2.0 m wide, 5.4 m long, 2.0 m high van at 1800 kg; yaw is raised by InertiaMultiplier.
        // Scale the box inertia with the mass (1800 kg is the reference the numbers were worked out for).
        float massScale = CarMassKg / 1800f;
        rb.inertiaTensor = new Vector3(4974f * massScale, 4974f * massScale * InertiaMultiplier, 1200f * massScale);

        var ctrl = car.AddComponent<CarController>();
        // Per rear wheel. At 2400 the wheels could never grip (they spun on the spot). 900 is within the tyre's grip.
        ctrl.MotorTorque = 1000f;
        ctrl.BrakeTorque = 2500f;    // per wheel

        ctrl.MaxSteerDeg = 35f;
        ctrl.SteerSpeedDeg = 200f;
        ctrl.RearGripForce = 6500f;
        ctrl.MinRearSideFactor = 0.5f;

        // Body: long side along Z (forward), scaled to 5.4 m, bottom above the wheels.
        var body = (GameObject)PrefabUtility.InstantiatePrefab(bodyAsset);
        body.name = "Body";
        body.transform.SetParent(car.transform, false);
        body.transform.localRotation = Quaternion.identity;
        Bounds b = BoundsOf(body);
        if (b.size.x > b.size.z) body.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);

        b = BoundsOf(body);
        float modelLength = Mathf.Max(b.size.x, b.size.z);
        body.transform.localScale = Vector3.one * (CarLengthMetres / modelLength);

        // The van model has its own wheel meshes. We take their places as the wheel positions,
        // stand the van on them, and then remove them, so our wheel models are the only ones.
        string[] vanWheelNames = { "wheel-front-left", "wheel-front-right", "wheel-back-left", "wheel-back-right" };
        var vanWheels = new GameObject[4];
        var wheelCentres = new Vector3[4];
        float lowestWheel = float.MaxValue;
        float vanWheelDiameter = 0f;   // the size of the van's own wheels, so ours match them
        for (int i = 0; i < 4; i++)
        {
            vanWheels[i] = FindChild(body.transform, vanWheelNames[i]);
            if (vanWheels[i] == null)
            {
                Debug.LogError($"[CarTest] Van wheel '{vanWheelNames[i]}' not found in the model.");
                return null;
            }
            Bounds wb = BoundsOf(vanWheels[i]);
            wheelCentres[i] = wb.center;
            lowestWheel = Mathf.Min(lowestWheel, wb.min.y);
            vanWheelDiameter = Mathf.Max(vanWheelDiameter, Mathf.Max(wb.size.y, wb.size.z));
        }

        // Stand the van so its wheels touch the ground (y = 0) and it is centred on x and z.
        b = BoundsOf(body);
        // Lift the body by the ride height, so there is a gap above the tyres (the body no longer sits on them).
        Vector3 shift = new Vector3(-b.center.x, -lowestWheel + RideHeightMetres, -b.center.z);
        body.transform.localPosition += shift;
        b = BoundsOf(body);

        // No body collider for now: the wheels carry the car. (A box under the body caused the launches.)

        // Bigger wheels: the collider and the wheel model both use this size, so they stay matched.
        vanWheelDiameter *= WheelSizeFactor;

        // Wheel colliders at the van's own wheel spots.
        var colliderNames = new[] { "Wheel FL", "Wheel FR", "Wheel RL", "Wheel RR" };
        var colliderPos = new Vector3[4];
        for (int i = 0; i < 4; i++)
        {
            Vector3 c = wheelCentres[i] + shift;
            colliderPos[i] = new Vector3(c.x, vanWheelDiameter / 2f, c.z);
        }
        for (int i = 0; i < 4; i++) Object.DestroyImmediate(vanWheels[i]);

        bool[] steered = { true, true, false, false };

        // Unity's WheelCollider does the suspension and grip. One per wheel, at the van's wheel spot.
        var colliders = new WheelCollider[4];
        var visuals = new Transform[4];
        for (int i = 0; i < 4; i++)
        {
            var go = new GameObject(colliderNames[i]);
            go.transform.SetParent(car.transform, false);
            go.transform.localPosition = colliderPos[i];

            var wc = go.AddComponent<WheelCollider>();
            wc.radius = vanWheelDiameter / 2f;
            wc.mass = 20f;
            wc.suspensionDistance = 0.3f;
            wc.suspensionSpring = new JointSpring { spring = 35000f, damper = 4500f, targetPosition = 0.5f };
            wc.forceAppPointDistance = 0f;

            // Grip: front tyres grip; rear tyres let go sooner, so the rear slips under throttle and in turns.
            bool rear = i >= 2;
            var fwd = wc.forwardFriction; fwd.stiffness = rear ? RearForwardGrip : FrontGripStiffness; wc.forwardFriction = fwd;
            var side = wc.sidewaysFriction; side.stiffness = rear ? RearSideGrip : FrontGripStiffness; wc.sidewaysFriction = side;
            colliders[i] = wc;

            bool rightSide = colliderPos[i].x > 0f;   // right wheels are turned round, so the disc faces outward
            visuals[i] = BuildWheelVisual(wheelAsset, go.transform.position, vanWheelDiameter, rightSide, car.transform.name + " " + colliderNames[i]);
        }

        ctrl.Colliders = colliders;
        ctrl.Visuals = visuals;
        ctrl.Steered = steered;

        car.transform.position = new Vector3(0f, 0.5f, 0f);   // above the road; the suspension settles it
        return car;
    }

    /// <summary>
    /// Makes one wheel model centred on the collider, with its axle along the collider's X axis,
    /// so the wheel spins around the axle when the collider turns.
    /// </summary>
    private static Transform BuildWheelVisual(GameObject wheelAsset, Vector3 worldPos, float diameter, bool rightSide, string name)
    {
        var container = new GameObject(name + " visual");
        container.transform.position = worldPos;
        container.transform.rotation = Quaternion.identity;

        var model = (GameObject)PrefabUtility.InstantiatePrefab(wheelAsset);
        model.name = "Model";
        model.transform.SetParent(container.transform, false);
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;

        // The axle is the thinnest direction of the wheel model.
        Bounds wb = BoundsOf(model);
        Vector3 s = wb.size;
        Quaternion axleFix = Quaternion.identity;
        float across;
        int axis;   // which model axis is the axle, before the turn below
        if (s.x <= s.y && s.x <= s.z)
        {
            axis = 0;
            across = Mathf.Max(s.y, s.z);
        }
        else if (s.z <= s.x && s.z <= s.y)
        {
            axis = 2;
            axleFix = Quaternion.Euler(0f, 90f, 0f);   // axle was along Z: turn it to X
            across = Mathf.Max(s.x, s.y);
        }
        else
        {
            axis = 1;
            axleFix = Quaternion.Euler(0f, 0f, 90f);   // axle was along Y: turn it to X
            across = Mathf.Max(s.x, s.z);
        }

        // Right-side wheels turn 180 degrees round, so the disc side faces outward.
        if (rightSide) axleFix = Quaternion.Euler(0f, 180f, 0f) * axleFix;
        model.transform.localRotation = axleFix;
        float scale = diameter / across;

        // Thinner tyre: shrink only the axle direction. This is the look only; the physics uses the collider.
        Vector3 scaleXYZ = Vector3.one * scale;
        scaleXYZ[axis] *= WheelThickness;
        model.transform.localScale = scaleXYZ;

        // Centre the wheel model on the container, so it turns about the collider's centre.
        wb = BoundsOf(model);
        model.transform.position += container.transform.position - wb.center;

        return container.transform;
    }

    /// <summary>Finds a child by name anywhere under the given transform.</summary>
    private static GameObject FindChild(Transform root, string name)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name == name) return t.gameObject;
        }
        return null;
    }

    /// <summary>Combined bounds of every renderer under the object.</summary>
    private static Bounds BoundsOf(GameObject go)
    {
        var renderers = go.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return new Bounds(go.transform.position, Vector3.zero);
        Bounds b = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
        return b;
    }
}
