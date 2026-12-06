using UnityEngine;

/// <summary>
/// A race van driven by Unity's WheelCollider wheels.
///   The wheel colliders do the suspension, grip and slip. This script only sets the torque, brake and steering.
///   W / S       gas and brake (S reverses when stopped)
///   A / D       steer
///   Space       handbrake
///   Shift       boost (higher top speed)
///   1 / 2 / 3   speed mode: City 50, Road 100, Race 220 km/h
///   R           put the car back on the road if it flips
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class CarController : MonoBehaviour
{
    [Header("Wheels (set by CarTestSetup)")]
    public WheelCollider[] Colliders;     // front left, front right, rear left, rear right
    public Transform[] Visuals;           // the wheel models, same order
    public bool[] Steered;                // true for the front wheels
    public Camera ChaseCam;               // the camera that follows behind the car

    [Header("Engine and brakes")]
    public float MotorTorque = 1500f;     // N·m per driven (rear) wheel
    public float BrakeTorque = 3000f;     // N·m per wheel
    public float EngineDrag = 150f;       // N·m per wheel when no keys are pressed
    public float ReverseKmh = 20f;        // reverse speed limit
    public float Boost = 1.3f;            // top speed multiplier with Shift

    [Header("Steering")]
    public float MaxSteerDeg = 32f;       // steering angle at low speed
    public float SteerSpeedDeg = 120f;    // how fast the wheel turns, degrees per second

    [Header("Rear tyre grip (drift model)")]
    // Friction circle: a tyre has a fixed amount of grip. Grip used for driving or braking is taken away
    // from the grip that stops the tyre sliding sideways. That is what lets the rear step out (a drift).
    public float RearGripForce = 6500f;      // N: the most force a rear tyre can pass to the road
    public float MinRearSideFactor = 0.5f;   // the rear sideways grip never drops below this fraction

    /// <summary>
    /// Slip angle in degrees: the angle between where the car points and where it is actually moving.
    /// 0 means no sliding; a large value means the car is going sideways (drifting).
    /// </summary>
    public float SlipAngleDeg { get; private set; }

    private readonly float[] _rearSideBase = new float[4];   // each rear wheel's normal sideways stiffness, saved at start
    private Rigidbody _body;                                  // the car's physics body
    public float[] SpeedLimits = { 50f, 100f, 220f };         // top speed of each mode, km/h
    public string[] ModeNames = { "City", "Road", "Race" };   // names of the modes, same order
    public int Mode = 1;                                      // index of the current mode (1 = Road)

    /// <summary>Forward speed in km/h (always positive).</summary>
    public float SpeedKmh { get; private set; }

    private float _steerAngle;           // current front wheel angle in degrees; moves slowly toward the wanted angle
    private float _orbitYaw;             // extra camera angle round the car, set with the right mouse button
    private float _logTimer;             // seconds until the next debug log line
    private Vector3 _spawnPosition;      // where the car started, used by ResetCar
    private Quaternion _spawnRotation;   // which way the car faced at the start
    private GUIStyle _bigStyle;          // text style for the speed readout
    private GUIStyle _smallStyle;        // text style for the help lines

    /// <summary>Saves the start position and the normal sideways grip of the rear wheels.</summary>
    private void Awake()
    {
        _body = GetComponent<Rigidbody>();
        _spawnPosition = transform.position;
        _spawnRotation = transform.rotation;
        for (int i = 2; i < Colliders.Length; i++) _rearSideBase[i] = Colliders[i].sidewaysFriction.stiffness;
    }

    /// <summary>
    /// Runs at the fixed physics rate. Reads the keys, then sets each wheel's torque (turning force),
    /// brake and steering angle. It also lowers rear sideways grip when the rear tyres are busy driving or braking.
    /// </summary>
    private void FixedUpdate()
    {
        float forwardSpeed = Vector3.Dot(_body.linearVelocity, transform.forward);   // m/s, positive = forward
        float currentKmh = Mathf.Abs(forwardSpeed) * 3.6f;
        SpeedKmh = currentKmh;

        bool gasHeld = Input.GetKey(KeyCode.W);
        bool reverseHeld = Input.GetKey(KeyCode.S);
        bool handbrakeHeld = Input.GetKey(KeyCode.Space);
        bool boostHeld = Input.GetKey(KeyCode.LeftShift);

        float speedLimit = SpeedLimits[Mode] * (boostHeld ? Boost : 1f);   // km/h
        float driveTorque = 0f;    // N·m sent to each rear wheel; negative drives backwards
        float brakeAmount = 0f;    // N·m of brake on every wheel

        if (gasHeld)
        {
            if (forwardSpeed >= -1f)
            {
                // Torque holds most of its push until close to the limit, then fades (cubed, so it stays punchy).
                float fade = Mathf.Clamp01(1f - Mathf.Pow(currentKmh / speedLimit, 3f));
                driveTorque = MotorTorque * fade * (boostHeld ? Boost : 1f);
            }
            else
            {
                brakeAmount = BrakeTorque * 0.5f;   // still rolling backwards: brake first
            }
        }
        else if (reverseHeld)
        {
            if (forwardSpeed > 1f)
            {
                brakeAmount = BrakeTorque;          // rolling forward: brake first
            }
            else if (currentKmh < ReverseKmh)
            {
                driveTorque = -MotorTorque * 0.4f;  // reverse, slowly
            }
        }
        else
        {
            brakeAmount = EngineDrag;               // coasting slows the car a little
        }

        // Steering: turn toward the key, come back to centre when released.
        // steerInput: -1 = left, 0 = straight, +1 = right. maxSteer: the largest wheel angle allowed at this speed.
        float steerInput = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
        float maxSteer = MaxSteerDeg * Mathf.Lerp(1f, 0.35f, Mathf.Clamp01(currentKmh / 200f));   // less steering at speed
        _steerAngle = Mathf.MoveTowards(_steerAngle, steerInput * maxSteer, SteerSpeedDeg * Time.fixedDeltaTime);

        for (int i = 0; i < Colliders.Length; i++)
        {
            bool isRear = i >= 2;
            var wheel = Colliders[i];
            wheel.steerAngle = Steered[i] ? _steerAngle : 0f;
            wheel.motorTorque = isRear ? driveTorque : 0f;                       // rear-wheel drive
            wheel.brakeTorque = brakeAmount + (handbrakeHeld && isRear ? BrakeTorque * 2f : 0f);
        }

        // Friction circle for the rear wheels (index 2 and up).
        //   forceNeeded: force the tyre must pass to the road to drive or brake (torque / wheel radius).
        //   spareGrip:   fraction of grip left for sideways hold, 1 - (used / total) squared.
        //   sideFactor:  how much of the normal sideways stiffness to keep (never below MinRearSideFactor).
        for (int i = 2; i < Colliders.Length; i++)
        {
            var wheel = Colliders[i];
            float forceNeeded = (Mathf.Abs(wheel.motorTorque) + wheel.brakeTorque) / wheel.radius;   // N
            float spareGrip = 1f - Mathf.Pow(Mathf.Clamp01(forceNeeded / RearGripForce), 2f);
            float sideFactor = Mathf.Max(MinRearSideFactor, Mathf.Sqrt(Mathf.Max(0f, spareGrip)));
            var sideFriction = wheel.sidewaysFriction;
            sideFriction.stiffness = _rearSideBase[i] * sideFactor;
            wheel.sidewaysFriction = sideFriction;
        }

        // Lateral speed: how fast the car moves sideways (m/s, along its right axis).
        // The slip angle is atan(sideways speed / forward speed). It is 0 when nearly stopped.
        Vector3 velocity = _body.linearVelocity;
        float lateralSpeed = Vector3.Dot(velocity, transform.right);
        SlipAngleDeg = Mathf.Abs(forwardSpeed) < 1f ? 0f : Mathf.Atan2(lateralSpeed, Mathf.Abs(forwardSpeed)) * Mathf.Rad2Deg;

        // Debug: once every half second, log what the car is doing. Remove when the car is tuned.
        _logTimer -= Time.fixedDeltaTime;
        if (_logTimer <= 0f)
        {
            _logTimer = 0.5f;
            int grounded = 0;
            foreach (var wheel in Colliders) if (wheel.isGrounded) grounded++;
            Debug.Log($"[CarDbg] t={Time.time:F1} y={transform.position.y:F2} vy={_body.linearVelocity.y:F1} " +
                      $"v={_body.linearVelocity.magnitude:F1}m/s steer={_steerAngle:F1} motor={driveTorque:F0} grounded={grounded}");
        }

        if (Input.GetKeyDown(KeyCode.Alpha1)) Mode = 0;
        if (Input.GetKeyDown(KeyCode.Alpha2)) Mode = 1;
        if (Input.GetKeyDown(KeyCode.Alpha3)) Mode = 2;
        if (Input.GetKeyDown(KeyCode.R)) ResetCar();

        // Safety net: if the car ever leaves the world, put it back on the road.
        if (transform.position.y < -5f || transform.position.magnitude > 500f) ResetCar();
    }

    /// <summary>Moves each wheel model to match its WheelCollider every frame.</summary>
    private void Update()
    {
        // The wheel models follow the colliders: position, steering and spin.
        for (int i = 0; i < Colliders.Length; i++)
        {
            Colliders[i].GetWorldPose(out Vector3 wheelPosition, out Quaternion wheelRotation);
            Visuals[i].SetPositionAndRotation(wheelPosition, wheelRotation);
        }
    }

    /// <summary>Moves the chase camera after the car has moved this frame, so the camera does not lag a frame.</summary>
    private void LateUpdate()
    {
        if (ChaseCam == null) return;

        // Hold the right mouse button to swing the camera round the car. Let go and it swings back.
        if (Input.GetMouseButton(1)) _orbitYaw += Input.GetAxis("Mouse X") * 3f;
        else _orbitYaw = Mathf.Lerp(_orbitYaw, 0f, 1f - Mathf.Exp(-2f * Time.deltaTime));

        // Sit behind and above the car (turned by the orbit angle), and look at the car.
        Vector3 behind = Quaternion.AngleAxis(_orbitYaw, transform.up) * -transform.forward;
        Vector3 wantedPosition = transform.position + behind * 7f + Vector3.up * 3f;
        float smoothing = 1f - Mathf.Exp(-6f * Time.deltaTime);
        ChaseCam.transform.position = Vector3.Lerp(ChaseCam.transform.position, wantedPosition, smoothing);
        ChaseCam.transform.LookAt(transform.position + Vector3.up * 1f);
    }

    /// <summary>Puts the car back where it started, stopped and with straight wheels.</summary>
    private void ResetCar()
    {
        transform.SetPositionAndRotation(_spawnPosition, _spawnRotation);
        _body.linearVelocity = Vector3.zero;
        _body.angularVelocity = Vector3.zero;
        _steerAngle = 0f;
    }

    /// <summary>Draws the speed, mode, controls and slip angle in the top-left corner.</summary>
    private void OnGUI()
    {
        if (_bigStyle == null)
        {
            _bigStyle = new GUIStyle(GUI.skin.label) { fontSize = 48, fontStyle = FontStyle.Bold };
            _smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 16 };
        }

        string modeText = ModeNames[Mode] + " " + SpeedLimits[Mode].ToString("0") + " km/h";
        GUI.Label(new Rect(20, 20, 400, 60), $"{SpeedKmh:0} km/h", _bigStyle);
        GUI.Label(new Rect(20, 80, 400, 30), $"Mode: {modeText}   (1 / 2 / 3)", _smallStyle);
        GUI.Label(new Rect(20, 105, 600, 30), "W gas   S brake / reverse   A D steer   Space handbrake", _smallStyle);
        GUI.Label(new Rect(20, 128, 600, 30), "Shift boost   R reset car   Right-drag: look around", _smallStyle);
        GUI.Label(new Rect(20, 151, 600, 30), $"Slip angle {SlipAngleDeg:0} deg", _smallStyle);
    }
}
