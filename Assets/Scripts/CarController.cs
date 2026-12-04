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
    public Camera ChaseCam;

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
    public float RearGripForce = 6500f;
    public float MinRearSideFactor = 0.5f;

    public float SlipAngleDeg { get; private set; }

    private readonly float[] _rearSideBase = new float[4];
    private Rigidbody _rb;
    public float[] SpeedLimits = { 50f, 100f, 220f };
    public string[] ModeNames = { "City", "Road", "Race" };
    public int Mode = 1;

    /// <summary>Forward speed in km/h (always positive).</summary>
    public float SpeedKmh { get; private set; }

    private float _steer;
    private float _orbitYaw;
    private float _logTimer;
    private Vector3 _spawnPos;
    private Quaternion _spawnRot;
    private GUIStyle _bigStyle;
    private GUIStyle _smallStyle;

    private void Awake()
    {
        _rb = GetComponent<Rigidbody>();
        _spawnPos = transform.position;
        _spawnRot = transform.rotation;
        for (int i = 2; i < Colliders.Length; i++) _rearSideBase[i] = Colliders[i].sidewaysFriction.stiffness;
    }

    private void FixedUpdate()
    {
        float fwd = Vector3.Dot(_rb.linearVelocity, transform.forward);   // m/s, positive = forward
        float kmh = Mathf.Abs(fwd) * 3.6f;
        SpeedKmh = kmh;

        bool gas = Input.GetKey(KeyCode.W);
        bool back = Input.GetKey(KeyCode.S);
        bool hand = Input.GetKey(KeyCode.Space);
        bool boost = Input.GetKey(KeyCode.LeftShift);

        float limit = SpeedLimits[Mode] * (boost ? Boost : 1f);
        float motor = 0f;
        float brake = 0f;

        if (gas)
        {
            if (fwd >= -1f)
            {
                // Torque holds most of its push until close to the limit, then fades (cubed, so it stays punchy).
                float fade = Mathf.Clamp01(1f - Mathf.Pow(kmh / limit, 3f));
                motor = MotorTorque * fade * (boost ? Boost : 1f);
            }
            else
            {
                brake = BrakeTorque * 0.5f;   // still rolling backwards: brake first
            }
        }
        else if (back)
        {
            if (fwd > 1f)
            {
                brake = BrakeTorque;          // rolling forward: brake first
            }
            else if (kmh < ReverseKmh)
            {
                motor = -MotorTorque * 0.4f;  // reverse, slowly
            }
        }
        else
        {
            brake = EngineDrag;               // coasting slows the car a little
        }

        // Steering: turn toward the key, come back to centre when released.
        float steerInput = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
        float maxSteer = MaxSteerDeg * Mathf.Lerp(1f, 0.35f, Mathf.Clamp01(kmh / 200f));   // less steering at speed
        _steer = Mathf.MoveTowards(_steer, steerInput * maxSteer, SteerSpeedDeg * Time.fixedDeltaTime);

        for (int i = 0; i < Colliders.Length; i++)
        {
            bool rear = i >= 2;
            var w = Colliders[i];
            w.steerAngle = Steered[i] ? _steer : 0f;
            w.motorTorque = rear ? motor : 0f;                       // rear-wheel drive
            w.brakeTorque = brake + (hand && rear ? BrakeTorque * 2f : 0f);
        }

        for (int i = 2; i < Colliders.Length; i++)
        {
            var w = Colliders[i];
            float forceNeeded = (Mathf.Abs(w.motorTorque) + w.brakeTorque) / w.radius;   // N
            float spare = 1f - Mathf.Pow(Mathf.Clamp01(forceNeeded / RearGripForce), 2f);
            float sideFactor = Mathf.Max(MinRearSideFactor, Mathf.Sqrt(Mathf.Max(0f, spare)));
            var side = w.sidewaysFriction;
            side.stiffness = _rearSideBase[i] * sideFactor;
            w.sidewaysFriction = side;
        }

        Vector3 v = _rb.linearVelocity;
        float lateral = Vector3.Dot(v, transform.right);
        SlipAngleDeg = Mathf.Abs(fwd) < 1f ? 0f : Mathf.Atan2(lateral, Mathf.Abs(fwd)) * Mathf.Rad2Deg;

        // Debug: once every half second, log what the car is doing. Remove when the car is tuned.
        _logTimer -= Time.fixedDeltaTime;
        if (_logTimer <= 0f)
        {
            _logTimer = 0.5f;
            int grounded = 0;
            foreach (var w in Colliders) if (w.isGrounded) grounded++;
            Debug.Log($"[CarDbg] t={Time.time:F1} y={transform.position.y:F2} vy={_rb.linearVelocity.y:F1} " +
                      $"v={_rb.linearVelocity.magnitude:F1}m/s steer={_steer:F1} motor={motor:F0} grounded={grounded}");
        }

        if (Input.GetKeyDown(KeyCode.Alpha1)) Mode = 0;
        if (Input.GetKeyDown(KeyCode.Alpha2)) Mode = 1;
        if (Input.GetKeyDown(KeyCode.Alpha3)) Mode = 2;
        if (Input.GetKeyDown(KeyCode.R)) ResetCar();

        // Safety net: if the car ever leaves the world, put it back on the road.
        if (transform.position.y < -5f || transform.position.magnitude > 500f) ResetCar();
    }

    private void Update()
    {
        // The wheel models follow the colliders: position, steering and spin.
        for (int i = 0; i < Colliders.Length; i++)
        {
            Colliders[i].GetWorldPose(out Vector3 pos, out Quaternion rot);
            Visuals[i].SetPositionAndRotation(pos, rot);
        }
    }

    private void LateUpdate()
    {
        if (ChaseCam == null) return;

        // Hold the right mouse button to swing the camera round the car. Let go and it swings back.
        if (Input.GetMouseButton(1)) _orbitYaw += Input.GetAxis("Mouse X") * 3f;
        else _orbitYaw = Mathf.Lerp(_orbitYaw, 0f, 1f - Mathf.Exp(-2f * Time.deltaTime));

        // Sit behind and above the car (turned by the orbit angle), and look at the car.
        Vector3 back = Quaternion.AngleAxis(_orbitYaw, transform.up) * -transform.forward;
        Vector3 wanted = transform.position + back * 7f + Vector3.up * 3f;
        float t = 1f - Mathf.Exp(-6f * Time.deltaTime);
        ChaseCam.transform.position = Vector3.Lerp(ChaseCam.transform.position, wanted, t);
        ChaseCam.transform.LookAt(transform.position + Vector3.up * 1f);
    }

    private void ResetCar()
    {
        transform.SetPositionAndRotation(_spawnPos, _spawnRot);
        _rb.linearVelocity = Vector3.zero;
        _rb.angularVelocity = Vector3.zero;
        _steer = 0f;
    }

    private void OnGUI()
    {
        if (_bigStyle == null)
        {
            _bigStyle = new GUIStyle(GUI.skin.label) { fontSize = 48, fontStyle = FontStyle.Bold };
            _smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 16 };
        }

        string mode = ModeNames[Mode] + " " + SpeedLimits[Mode].ToString("0") + " km/h";
        GUI.Label(new Rect(20, 20, 400, 60), $"{SpeedKmh:0} km/h", _bigStyle);
        GUI.Label(new Rect(20, 80, 400, 30), $"Mode: {mode}   (1 / 2 / 3)", _smallStyle);
        GUI.Label(new Rect(20, 105, 600, 30), "W gas   S brake / reverse   A D steer   Space handbrake", _smallStyle);
        GUI.Label(new Rect(20, 128, 600, 30), "Shift boost   R reset car   Right-drag: look around", _smallStyle);
        GUI.Label(new Rect(20, 151, 600, 30), $"Slip angle {SlipAngleDeg:0} deg", _smallStyle);
    }
}
