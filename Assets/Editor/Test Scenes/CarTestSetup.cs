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
    private const string ScenePath = "Assets/Scenes/CarTest.unity";   // the test scene this tool creates
    // The same van as the Stage 4 delivery city, at the same size (5.4 m long).
    private const string BodyPath = "Assets/Art/Kenney/car-kit/Models/FBX format/van.fbx";
    private const string WheelPath = "Assets/Art/Kenney/car-kit/Models/FBX format/wheel-default.fbx";   // separate wheel model

    private const float CarLengthMetres = 5.4f;   // body length in metres; the model is scaled to this
    // Not used by the code below: the wheel size now comes from the van model's own wheels.
    private const float WheelRadius = 0.33f;     // wheel diameter about 0.66 m
    private const float SpringRestHeight = 0.5f; // not used by the code below
    private const float CarMassKg = 1250f;       // mass of the car's Rigidbody (physics body) in kilograms
    private const float RideHeightMetres = 0.15f; // gap between the tyres and the body
    private const float WheelThickness = 0.6f;   // 1 = the model's own width, lower = thinner tyre (look only)
    private const float WheelSizeFactor = 1.0f;  // 1 = the van's own wheel size. 1.15 was tried and did not fit the arches
    private const float FrontGripStiffness = 2.0f;   // front tyres: strong grip to steer with
    // Grip values are WheelCollider friction "stiffness" multipliers. A WheelCollider uses a friction curve:
    // grip rises as the tyre starts to slip, peaks, then drops to a lower level when the tyre slides.
    // Stiffness scales the whole curve, so 2.0 means twice the grip of the default curve.
    // Rear tyres: the forward grip is kept so the van can pull away; the sideways grip is lower so the
    // rear slides when you turn. (WheelCollider treats forward and sideways grip separately.)
    private const float RearForwardGrip = 1.8f;
    private const float RearSideGrip = 2.2f;
    private const float InertiaMultiplier = 1.0f;    // how hard the body is to rotate (1 = as the box formula; higher = heavier feel)

    /// <summary>
    /// Menu item. Makes a new scene with the test road and the car, turns the default Main Camera into
    /// the chase camera, and saves it as CarTest.unity.
    /// </summary>
    [MenuItem("Delivery/Car Test - Build Scene")]
    public static void Build()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

        BuildGround();

        var car = BuildCar();

        // The default Main Camera becomes the chase camera.
        var chaseCamera = Camera.main;
        if (chaseCamera != null)
        {
            var controller = car.GetComponent<CarController>();
            controller.ChaseCam = chaseCamera;
            chaseCamera.transform.position = car.transform.position - car.transform.forward * 7f + Vector3.up * 3f;
            chaseCamera.transform.LookAt(car.transform.position + Vector3.up);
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

        var physicsBody = car.AddComponent<Rigidbody>();
        physicsBody.mass = CarMassKg;
        // Centre of mass: the point the weight acts through. Moving it 0.3 m down makes the car harder to tip over.
        physicsBody.centerOfMass = new Vector3(0f, -0.3f, 0f);
        // Interpolate smooths the drawn position between physics steps, so the car does not stutter on screen.
        physicsBody.interpolation = RigidbodyInterpolation.Interpolate;
        // More solver passes: the project default (6 / 1) lets the suspension bounce and jitter.
        physicsBody.solverIterations = 20;
        physicsBody.solverVelocityIterations = 8;
        // Set the inertia by hand. Unity works it out from the colliders, and this car has none on its body,
        // so the automatic value was tiny and the car spun up into the air.
        // Box inertia for a 2.0 m wide, 5.4 m long, 2.0 m high van at 1800 kg; yaw is raised by InertiaMultiplier.
        // Scale the box inertia with the mass (1800 kg is the reference the numbers were worked out for).
        // Inertia tensor: how hard the body is to turn around each axis (x = pitch, y = yaw, z = roll here).
        float massScale = CarMassKg / 1800f;
        physicsBody.inertiaTensor = new Vector3(4974f * massScale, 4974f * massScale * InertiaMultiplier, 1200f * massScale);

        var controller = car.AddComponent<CarController>();
        // Per rear wheel. At 2400 the wheels could never grip (they spun on the spot). 1000 is within the tyre's grip.
        controller.MotorTorque = 1000f;
        controller.BrakeTorque = 2500f;    // per wheel

        controller.MaxSteerDeg = 35f;       // largest front wheel angle, in degrees
        controller.SteerSpeedDeg = 200f;    // how fast the wheels turn towards that angle, in degrees per second
        controller.RearGripForce = 6500f;       // newtons: the most force a rear tyre can pass to the road
        controller.MinRearSideFactor = 0.5f;    // the rear sideways grip never drops below this fraction

        // Body: long side along Z (forward), scaled to 5.4 m, bottom above the wheels.
        var body = (GameObject)PrefabUtility.InstantiatePrefab(bodyAsset);
        body.name = "Body";
        body.transform.SetParent(car.transform, false);
        body.transform.localRotation = Quaternion.identity;
        Bounds bodyBounds = BoundsOf(body);
        if (bodyBounds.size.x > bodyBounds.size.z) body.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);

        bodyBounds = BoundsOf(body);
        float modelLength = Mathf.Max(bodyBounds.size.x, bodyBounds.size.z);
        body.transform.localScale = Vector3.one * (CarLengthMetres / modelLength);

        // The van model has its own wheel meshes. We take their places as the wheel positions,
        // stand the van on them, and then remove them, so our wheel models are the only ones.
        string[] vanWheelNames = { "wheel-front-left", "wheel-front-right", "wheel-back-left", "wheel-back-right" };
        var vanWheels = new GameObject[4];      // the van model's own wheel objects (removed later)
        var wheelCentres = new Vector3[4];      // centre of each of those wheels, in world space
        float lowestWheel = float.MaxValue;     // lowest point of any wheel, used to stand the van on the ground
        float vanWheelDiameter = 0f;   // the size of the van's own wheels, so ours match them
        for (int wheelIndex = 0; wheelIndex < 4; wheelIndex++)
        {
            vanWheels[wheelIndex] = FindChild(body.transform, vanWheelNames[wheelIndex]);
            if (vanWheels[wheelIndex] == null)
            {
                Debug.LogError($"[CarTest] Van wheel '{vanWheelNames[wheelIndex]}' not found in the model.");
                return null;
            }
            Bounds wheelBounds = BoundsOf(vanWheels[wheelIndex]);
            wheelCentres[wheelIndex] = wheelBounds.center;
            lowestWheel = Mathf.Min(lowestWheel, wheelBounds.min.y);
            vanWheelDiameter = Mathf.Max(vanWheelDiameter, Mathf.Max(wheelBounds.size.y, wheelBounds.size.z));
        }

        // Stand the van so its wheels touch the ground (y = 0) and it is centred on x and z.
        bodyBounds = BoundsOf(body);
        // Lift the body by the ride height, so there is a gap above the tyres (the body no longer sits on them).
        Vector3 shift = new Vector3(-bodyBounds.center.x, -lowestWheel + RideHeightMetres, -bodyBounds.center.z);
        body.transform.localPosition += shift;
        bodyBounds = BoundsOf(body);

        // No body collider for now: the wheels carry the car. (A box under the body caused the launches.)

        // Bigger wheels: the collider and the wheel model both use this size, so they stay matched.
        vanWheelDiameter *= WheelSizeFactor;

        // Wheel colliders at the van's own wheel spots.
        var colliderNames = new[] { "Wheel FL", "Wheel FR", "Wheel RL", "Wheel RR" };
        var colliderPos = new Vector3[4];   // local position of each WheelCollider on the car
        for (int wheelIndex = 0; wheelIndex < 4; wheelIndex++)
        {
            Vector3 centre = wheelCentres[wheelIndex] + shift;
            colliderPos[wheelIndex] = new Vector3(centre.x, vanWheelDiameter / 2f, centre.z);
        }
        for (int wheelIndex = 0; wheelIndex < 4; wheelIndex++) Object.DestroyImmediate(vanWheels[wheelIndex]);

        bool[] steered = { true, true, false, false };   // only the two front wheels steer

        // Unity's WheelCollider does the suspension and grip. One per wheel, at the van's wheel spot.
        var colliders = new WheelCollider[4];
        var visuals = new Transform[4];
        for (int wheelIndex = 0; wheelIndex < 4; wheelIndex++)
        {
            var wheelObject = new GameObject(colliderNames[wheelIndex]);
            wheelObject.transform.SetParent(car.transform, false);
            wheelObject.transform.localPosition = colliderPos[wheelIndex];

            var wheelCollider = wheelObject.AddComponent<WheelCollider>();
            wheelCollider.radius = vanWheelDiameter / 2f;
            wheelCollider.mass = 20f;                  // mass of the wheel itself, in kg
            wheelCollider.suspensionDistance = 0.3f;   // how far the wheel can move up and down, in metres
            // Suspension spring: spring is the stiffness (force per metre pressed in), damper slows the bounce,
            // targetPosition 0.5 means the wheel rests halfway along its travel.
            wheelCollider.suspensionSpring = new JointSpring { spring = 35000f, damper = 4500f, targetPosition = 0.5f };
            // Height where the tyre forces push on the body. 0 is at the wheel centre (lower = less body roll).
            wheelCollider.forceAppPointDistance = 0f;

            // Grip: front tyres grip; rear tyres let go sooner, so the rear slips under throttle and in turns.
            bool rear = wheelIndex >= 2;
            var forwardFriction = wheelCollider.forwardFriction; forwardFriction.stiffness = rear ? RearForwardGrip : FrontGripStiffness; wheelCollider.forwardFriction = forwardFriction;
            var sideFriction = wheelCollider.sidewaysFriction; sideFriction.stiffness = rear ? RearSideGrip : FrontGripStiffness; wheelCollider.sidewaysFriction = sideFriction;
            colliders[wheelIndex] = wheelCollider;

            bool rightSide = colliderPos[wheelIndex].x > 0f;   // right wheels are turned round, so the disc faces outward
            visuals[wheelIndex] = BuildWheelVisual(wheelAsset, wheelObject.transform.position, vanWheelDiameter, rightSide, car.transform.name + " " + colliderNames[wheelIndex]);
        }

        controller.Colliders = colliders;
        controller.Visuals = visuals;
        controller.Steered = steered;

        car.transform.position = new Vector3(0f, 0.5f, 0f);   // above the road; the suspension settles it
        return car;
    }

    /// <summary>
    /// Makes one wheel model centred on the collider, with its axle along the collider's X axis,
    /// so the wheel spins around the axle when the collider turns.
    /// </summary>
    private static Transform BuildWheelVisual(GameObject wheelAsset, Vector3 worldPosition, float diameter, bool rightSide, string name)
    {
        var container = new GameObject(name + " visual");
        container.transform.position = worldPosition;
        container.transform.rotation = Quaternion.identity;

        var model = (GameObject)PrefabUtility.InstantiatePrefab(wheelAsset);
        model.name = "Model";
        model.transform.SetParent(container.transform, false);
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;

        // The axle is the thinnest direction of the wheel model.
        Bounds wheelBounds = BoundsOf(model);
        Vector3 modelSize = wheelBounds.size;
        Quaternion axleFix = Quaternion.identity;   // turn that lines the axle up with X
        float across;   // the wheel's diameter in model units (its size across the axle)
        int axis;   // which model axis is the axle, before the turn below
        if (modelSize.x <= modelSize.y && modelSize.x <= modelSize.z)
        {
            axis = 0;
            across = Mathf.Max(modelSize.y, modelSize.z);
        }
        else if (modelSize.z <= modelSize.x && modelSize.z <= modelSize.y)
        {
            axis = 2;
            axleFix = Quaternion.Euler(0f, 90f, 0f);   // axle was along Z: turn it to X
            across = Mathf.Max(modelSize.x, modelSize.y);
        }
        else
        {
            axis = 1;
            axleFix = Quaternion.Euler(0f, 0f, 90f);   // axle was along Y: turn it to X
            across = Mathf.Max(modelSize.x, modelSize.z);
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
        wheelBounds = BoundsOf(model);
        model.transform.position += container.transform.position - wheelBounds.center;

        return container.transform;
    }

    /// <summary>Finds a child by name anywhere under the given transform.</summary>
    private static GameObject FindChild(Transform root, string name)
    {
        foreach (var child in root.GetComponentsInChildren<Transform>(true))
        {
            if (child.name == name) return child.gameObject;
        }
        return null;
    }

    /// <summary>Combined bounds (the box around everything drawn) of every renderer under the object, in world space.</summary>
    private static Bounds BoundsOf(GameObject target)
    {
        var renderers = target.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return new Bounds(target.transform.position, Vector3.zero);
        Bounds bounds = renderers[0].bounds;
        for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);
        return bounds;
    }
}
