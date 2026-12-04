using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Moves a camera around the city, or makes it follow the van.
    /// It only responds while its own camera is switched on (CameraSwitcher turns cameras on and off).
    ///
    /// Free camera controls:
    ///   W / S            move forward / back (the direction you face, flat on the ground)
    ///   A / D            move left / right
    ///   Z / X            move up / down
    ///   Q / E            turn left / right
    ///   Right mouse      hold and drag to look up, down, left or right
    ///   Mouse wheel      move forward / back
    ///   Shift            move faster
    ///   R                go back to where the camera started
    ///   F                switch between the free camera and following the van
    ///
    /// Follow camera: sits behind the van and follows it. The mouse wheel changes how far back it sits.
    /// </summary>
    public class CameraRig : MonoBehaviour
    {
        [Tooltip("Start by following the van. Turn this on for the van camera.")]
        public bool StartFollowing;

        [Header("Free camera")]
        public float MoveSpeed = 25f;          // world units per second
        public float ShiftMultiplier = 3f;     // how much faster Shift makes you
        public float VerticalSpeed = 12f;      // world units per second for Z and X
        public float TurnSpeed = 90f;          // degrees per second for Q and E
        public float LookSensitivity = 0.4f;   // lower = slower mouse look
        public float ZoomStep = 4f;            // world units per mouse-wheel click
        public float MinHeight = 2f;           // the camera never goes below this height

        [Header("Follow")]
        public float FollowDistance = 9f;      // how far behind the van
        public float FollowHeight = 4f;        // how far above the road
        public float FollowSmoothing = 6f;     // higher = snappier

        /// <summary>True while the camera is following the van.</summary>
        public bool FollowMode { get; private set; }

        private Camera _cam;
        private DeliveryAgent _van;
        private Vector3 _startPosition;
        private float _startYaw;
        private float _startPitch;
        private float _yaw;     // left-right angle in degrees
        private float _pitch;   // up-down angle in degrees (positive looks down)

        private void Awake()
        {
            _cam = GetComponent<Camera>();
            _startPosition = transform.position;
            _yaw = transform.eulerAngles.y;
            _pitch = ToSignedAngle(transform.eulerAngles.x);
            _startYaw = _yaw;
            _startPitch = _pitch;
            FollowMode = StartFollowing;
        }

        private void Start()
        {
            _van = FindObjectOfType<DeliveryAgent>();
        }

        // LateUpdate runs after all Update calls, so the van has already moved this frame.
        private void LateUpdate()
        {
            if (_cam == null || !_cam.enabled) return;
            if (_van == null) _van = FindObjectOfType<DeliveryAgent>();

            if (Input.GetKeyDown(KeyCode.F) && _van != null) FollowMode = !FollowMode;
            if (Input.GetKeyDown(KeyCode.R)) ResetFreeCamera();

            float dt = Time.deltaTime;
            float wheel = Input.mouseScrollDelta.y;

            if (FollowMode && _van != null)
            {
                UpdateFollow(dt, wheel);
            }
            else
            {
                FollowMode = false;
                UpdateFree(dt, wheel);
            }
        }

        private void UpdateFree(float dt, float wheel)
        {
            // Look around while the right mouse button is held.
            if (Input.GetMouseButton(1))
            {
                _yaw += Input.GetAxis("Mouse X") * LookSensitivity;
                _pitch -= Input.GetAxis("Mouse Y") * LookSensitivity;
                _pitch = Mathf.Clamp(_pitch, -89f, 89f);   // stop before the camera flips over
            }

            // Q and E turn the view.
            if (Input.GetKey(KeyCode.Q)) _yaw -= TurnSpeed * dt;
            if (Input.GetKey(KeyCode.E)) _yaw += TurnSpeed * dt;

            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);

            // Move. "Forward" and "right" are the directions we face, flattened onto the ground.
            float speed = MoveSpeed * dt;
            if (Input.GetKey(KeyCode.LeftShift)) speed *= ShiftMultiplier;

            Vector3 forward = FlatDirection(transform.forward);
            Vector3 right = FlatDirection(transform.right);
            Vector3 move = Vector3.zero;
            if (Input.GetKey(KeyCode.W)) move += forward;
            if (Input.GetKey(KeyCode.S)) move -= forward;
            if (Input.GetKey(KeyCode.D)) move += right;
            if (Input.GetKey(KeyCode.A)) move -= right;
            if (move.sqrMagnitude > 0f) transform.position += move.normalized * speed;

            // Z and X go up and down.
            if (Input.GetKey(KeyCode.Z)) transform.position += Vector3.up * VerticalSpeed * dt;
            if (Input.GetKey(KeyCode.X)) transform.position -= Vector3.up * VerticalSpeed * dt;

            // The mouse wheel moves the camera in the direction it looks.
            transform.position += transform.forward * (wheel * ZoomStep);

            // Keep the camera above the road.
            Vector3 p = transform.position;
            p.y = Mathf.Max(p.y, MinHeight);
            transform.position = p;
        }

        private void UpdateFollow(float dt, float wheel)
        {
            // Mouse wheel changes the distance behind the van (kept between 3 and 40).
            FollowDistance = Mathf.Clamp(FollowDistance - wheel * 0.5f, 3f, 40f);

            // The point we look at: just above the van.
            Vector3 focus = _van.transform.position + Vector3.up * 0.5f;

            // The spot behind the van, flattened so the camera stays level.
            Vector3 behind = FlatDirection(-_van.transform.forward);
            if (behind == Vector3.zero) behind = Vector3.back;

            Vector3 wanted = focus + behind * FollowDistance + Vector3.up * FollowHeight;

            // Move a fraction of the way to the wanted spot each frame, so the camera glides.
            float blend = 1f - Mathf.Exp(-FollowSmoothing * dt);
            transform.position = Vector3.Lerp(transform.position, wanted, blend);
            transform.LookAt(focus);

            // Remember the angles, so switching back to the free camera continues from here.
            _yaw = transform.eulerAngles.y;
            _pitch = ToSignedAngle(transform.eulerAngles.x);
        }

        private void ResetFreeCamera()
        {
            transform.position = _startPosition;
            _yaw = _startYaw;
            _pitch = _startPitch;
        }

        /// <summary>A direction with no up-down part, scaled to length 1 (or zero if it had none).</summary>
        private static Vector3 FlatDirection(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 0f ? v.normalized : Vector3.zero;
        }

        /// <summary>Unity gives angles from 0 to 360. This turns 350 into -10, which is easier to clamp.</summary>
        private static float ToSignedAngle(float angle)
        {
            return angle > 180f ? angle - 360f : angle;
        }
    }
}
