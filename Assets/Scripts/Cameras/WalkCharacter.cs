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
    ///
    /// Terms used here:
    ///   Yaw: the left-right turn angle, around the up axis.
    ///   Pitch: the up-down tilt angle. Here a positive pitch looks down.
    ///   Cursor lock: Unity hides the mouse pointer and keeps it in the middle of the window,
    ///     so moving the mouse only turns the view and never clicks anything.
    ///   deltaTime: the seconds since the last frame. Multiplying a speed by it gives the same speed at any frame rate.
    /// </summary>
    public class WalkCharacter : MonoBehaviour
    {
        /// <summary>The city map (tile size, map size, house lots). Used to stop the walker entering houses. Set by DeliveryDemoController.</summary>
        public CityLayout Layout;

        [Tooltip("Height of the eyes above the road, in scene units.")]
        public float EyeHeight = 1.6f;
        public float WalkSpeed = 3f;           // scene units per second
        public float RunMultiplier = 2f;       // how much faster Shift makes you
        public float LookSensitivity = 2.5f;   // lower = slower mouse look (0.4 felt too slow, 1.2 still too slow)
        public float TurnSpeed = 90f;          // degrees per second for Q and E

        private Camera _viewCamera;    // the camera on this object; the walker only moves while it is enabled
        private float _yaw;     // left-right angle in degrees
        private float _pitch;   // up-down angle in degrees (positive looks down)
        private bool _freeMouse;    // true after Esc: the cursor is free to click the buttons
        private bool _cursorLocked; // the cursor state we last set

        /// <summary>
        /// Unity calls Awake once, when the object is created.
        /// It finds this object's camera and takes the starting turn angle from the object.
        /// </summary>
        private void Awake()
        {
            _viewCamera = GetComponent<Camera>();
            _yaw = transform.eulerAngles.y;
        }

        /// <summary>
        /// Unity calls Update once every frame. It locks or frees the cursor, turns the view,
        /// then moves the walker on the ground unless a house lot is in the way.
        /// </summary>
        private void Update()
        {
            bool isActive = _viewCamera != null && _viewCamera.enabled;

            // Esc switches between a locked cursor (mouse looks) and a free cursor (buttons work).
            if (isActive && GameKeys.Down(KeyCode.Escape)) _freeMouse = !_freeMouse;

            // Only change the cursor when the wanted state differs from the last one we set.
            // So it is set once on each change, not every frame, and is left alone while another camera is on.
            bool wantLock = isActive && !_freeMouse;
            if (wantLock != _cursorLocked)
            {
                _cursorLocked = wantLock;
                Cursor.lockState = wantLock ? CursorLockMode.Locked : CursorLockMode.None;
                Cursor.visible = !wantLock;
            }

            if (!isActive) return;

            float deltaTime = Time.deltaTime;

            // The mouse looks around when the cursor is locked, or while the right button is held.
            if (_cursorLocked || Input.GetMouseButton(1))
            {
                _yaw += Input.GetAxis("Mouse X") * LookSensitivity;
                _pitch = Mathf.Clamp(_pitch - Input.GetAxis("Mouse Y") * LookSensitivity, -80f, 80f);
            }
            if (GameKeys.Held(KeyCode.Q) || GameKeys.Held(KeyCode.LeftArrow)) _yaw -= TurnSpeed * deltaTime;
            if (GameKeys.Held(KeyCode.E) || GameKeys.Held(KeyCode.RightArrow)) _yaw += TurnSpeed * deltaTime;
            if (GameKeys.Held(KeyCode.UpArrow)) _pitch = Mathf.Clamp(_pitch - TurnSpeed * deltaTime, -80f, 80f);
            if (GameKeys.Held(KeyCode.DownArrow)) _pitch = Mathf.Clamp(_pitch + TurnSpeed * deltaTime, -80f, 80f);

            // Quaternion.Euler builds a rotation from angles in degrees: tilt (pitch), turn (yaw), roll (none).
            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);

            // Walking is flat on the ground, so use the turn angle only.
            Vector3 forward = Quaternion.Euler(0f, _yaw, 0f) * Vector3.forward;
            Vector3 right = Quaternion.Euler(0f, _yaw, 0f) * Vector3.right;

            Vector3 move = Vector3.zero;
            if (GameKeys.Held(KeyCode.W)) move += forward;
            if (GameKeys.Held(KeyCode.S)) move -= forward;
            if (GameKeys.Held(KeyCode.D)) move += right;
            if (GameKeys.Held(KeyCode.A)) move -= right;

            float speed = WalkSpeed * deltaTime;
            if (GameKeys.Held(KeyCode.LeftShift)) speed *= RunMultiplier;

            // normalized makes the length 1, so walking diagonally is not faster than walking straight.
            Vector3 step = move.sqrMagnitude > 0f ? move.normalized * speed : Vector3.zero;
            Vector3 position = transform.position;

            // Try each direction on its own, so the walker slides along a house wall instead of stopping dead.
            if (CanStandAt(position.x + step.x, position.z)) position.x += step.x;
            if (CanStandAt(position.x, position.z + step.z)) position.z += step.z;

            position.y = EyeHeight;
            transform.position = position;
        }

        /// <summary>True if the walker may stand at this ground point: inside the map and not on a house lot.</summary>
        /// <param name="x">World position across the map (east-west).</param>
        /// <param name="z">World position along the map (north-south).</param>
        private bool CanStandAt(float x, float z)
        {
            if (Layout == null) return true;

            // Each tile is centred on its grid point, so round to the nearest tile.
            int tileX = Mathf.RoundToInt(x / Layout.Tile);
            int tileZ = Mathf.RoundToInt(z / Layout.Tile);

            if (tileX < 0 || tileZ < 0 || tileX >= Layout.Size || tileZ >= Layout.Size) return false;

            // A house lot is 2 x 2 tiles. Its entry in Houses is the lot's corner, so check the four
            // lots that could cover this tile.
            for (int lotX = tileX - 1; lotX <= tileX; lotX++)
            {
                for (int lotZ = tileZ - 1; lotZ <= tileZ; lotZ++)
                {
                    if (Layout.Houses.Contains(new Vector2Int(lotX, lotZ))) return false;
                }
            }
            return true;
        }
    }
}
