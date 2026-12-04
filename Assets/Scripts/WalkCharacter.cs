using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// A person you walk around the city on foot, seen from eye height.
    /// It only responds while its own camera is switched on (key 4).
    ///
    /// Controls:
    ///   W / S            walk forward / back
    ///   A / D            walk left / right
    ///   Shift            run
    ///   Mouse            look around (the cursor locks; press Esc to free it for the buttons, Esc again to lock)
    ///   Right mouse      hold and drag to look around
    ///   Left / Right     turn left / right (also Q / E)
    ///   Up / Down        look up / down
    ///
    /// The walker cannot step into house lots. The city has no colliders,
    /// so lamps and traffic posts do not stop it.
    /// </summary>
    public class WalkCharacter : MonoBehaviour
    {
        public CityLayout Layout;

        [Tooltip("Height of the eyes above the road, in scene units.")]
        public float EyeHeight = 1.6f;
        public float WalkSpeed = 3f;           // scene units per second
        public float RunMultiplier = 2f;       // how much faster Shift makes you
        public float LookSensitivity = 0.4f;   // lower = slower mouse look
        public float TurnSpeed = 90f;          // degrees per second for Q and E

        private Camera _cam;
        private float _yaw;     // left-right angle in degrees
        private float _pitch;   // up-down angle in degrees (positive looks down)
        private bool _freeMouse;    // true after Esc: the cursor is free to click the buttons
        private bool _cursorLocked; // the cursor state we last set

        private void Awake()
        {
            _cam = GetComponent<Camera>();
            _yaw = transform.eulerAngles.y;
        }

        private void Update()
        {
            bool active = _cam != null && _cam.enabled;

            // Esc switches between a locked cursor (mouse looks) and a free cursor (buttons work).
            if (active && Input.GetKeyDown(KeyCode.Escape)) _freeMouse = !_freeMouse;

            bool wantLock = active && !_freeMouse;
            if (wantLock != _cursorLocked)
            {
                _cursorLocked = wantLock;
                Cursor.lockState = wantLock ? CursorLockMode.Locked : CursorLockMode.None;
                Cursor.visible = !wantLock;
            }

            if (!active) return;

            float dt = Time.deltaTime;

            // The mouse looks around when the cursor is locked, or while the right button is held.
            if (_cursorLocked || Input.GetMouseButton(1))
            {
                _yaw += Input.GetAxis("Mouse X") * LookSensitivity;
                _pitch = Mathf.Clamp(_pitch - Input.GetAxis("Mouse Y") * LookSensitivity, -80f, 80f);
            }
            if (Input.GetKey(KeyCode.Q) || Input.GetKey(KeyCode.LeftArrow)) _yaw -= TurnSpeed * dt;
            if (Input.GetKey(KeyCode.E) || Input.GetKey(KeyCode.RightArrow)) _yaw += TurnSpeed * dt;
            if (Input.GetKey(KeyCode.UpArrow)) _pitch = Mathf.Clamp(_pitch - TurnSpeed * dt, -80f, 80f);
            if (Input.GetKey(KeyCode.DownArrow)) _pitch = Mathf.Clamp(_pitch + TurnSpeed * dt, -80f, 80f);

            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);

            // Walking is flat on the ground, so use the turn angle only.
            Vector3 forward = Quaternion.Euler(0f, _yaw, 0f) * Vector3.forward;
            Vector3 right = Quaternion.Euler(0f, _yaw, 0f) * Vector3.right;

            Vector3 move = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) move += forward;
            if (Input.GetKey(KeyCode.S)) move -= forward;
            if (Input.GetKey(KeyCode.D)) move += right;
            if (Input.GetKey(KeyCode.A)) move -= right;

            float speed = WalkSpeed * dt;
            if (Input.GetKey(KeyCode.LeftShift)) speed *= RunMultiplier;

            Vector3 step = move.sqrMagnitude > 0f ? move.normalized * speed : Vector3.zero;
            Vector3 pos = transform.position;

            // Try each direction on its own, so the walker slides along a house wall instead of stopping dead.
            if (CanStandAt(pos.x + step.x, pos.z)) pos.x += step.x;
            if (CanStandAt(pos.x, pos.z + step.z)) pos.z += step.z;

            pos.y = EyeHeight;
            transform.position = pos;
        }

        /// <summary>True if the walker may stand at this ground point: inside the map and not on a house lot.</summary>
        private bool CanStandAt(float x, float z)
        {
            if (Layout == null) return true;

            // Each tile is centred on its grid point, so round to the nearest tile.
            int tx = Mathf.RoundToInt(x / Layout.Tile);
            int tz = Mathf.RoundToInt(z / Layout.Tile);

            if (tx < 0 || tz < 0 || tx >= Layout.Size || tz >= Layout.Size) return false;

            // A house lot is 2 x 2 tiles. Its entry in Houses is the lot's corner, so check the four
            // lots that could cover this tile.
            for (int ox = tx - 1; ox <= tx; ox++)
            {
                for (int oz = tz - 1; oz <= tz; oz++)
                {
                    if (Layout.Houses.Contains(new Vector2Int(ox, oz))) return false;
                }
            }
            return true;
        }
    }
}
