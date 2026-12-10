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
    ///
    /// Terms used here:
    ///   Yaw: the left-right turn angle, around the up axis.
    ///   Pitch: the up-down tilt angle. Here a positive pitch looks down.
    ///   deltaTime: the seconds since the last frame. Multiplying a speed by it gives the same speed at any frame rate.
    ///   Lerp: blends two values. Lerp(a, b, 0.2) is 20% of the way from a to b. Used to smooth the follow camera.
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

        private Camera _viewCamera;      // the camera on this object; the script only acts while it is enabled
        private DeliveryAgent _van;      // the van to follow
        // Where the camera began, so R can put it back.
        private Vector3 _startPosition;
        private float _startYaw;
        private float _startPitch;
        private float _yaw;     // left-right angle in degrees
        private float _pitch;   // up-down angle in degrees (positive looks down)

        /// <summary>
        /// Unity calls Awake once, when the object is created and before any Start.
        /// It remembers the starting position and angles, and picks free or follow mode.
        /// </summary>
        private void Awake()
        {
            _viewCamera = GetComponent<Camera>();
            _startPosition = transform.position;
            _yaw = transform.eulerAngles.y;
            _pitch = ToSignedAngle(transform.eulerAngles.x);
            _startYaw = _yaw;
            _startPitch = _pitch;
            FollowMode = StartFollowing;
        }

        /// <summary>
        /// Unity calls Start once, before the first frame, after every Awake has run.
        /// It finds the van here, because other objects are fully set up by then.
        /// </summary>
        private void Start()
        {
            _van = FindObjectOfType<DeliveryAgent>();
        }

        /// <summary>
        /// Unity calls LateUpdate once every frame, after all Update calls, so the van has already moved this frame.
        /// It handles the F and R keys, then moves the camera in follow or free mode.
        /// </summary>
        private void LateUpdate()
        {
            if (_viewCamera == null || !_viewCamera.enabled) return;
            if (_van == null) _van = FindObjectOfType<DeliveryAgent>();

            if (GameKeys.Down(KeyCode.F) && _van != null) FollowMode = !FollowMode;
            if (GameKeys.Down(KeyCode.R)) ResetFreeCamera();

            float deltaTime = Time.deltaTime;
            float scrollAmount = Input.mouseScrollDelta.y;

            if (FollowMode && _van != null)
            {
                UpdateFollow(deltaTime, scrollAmount);
            }
            else
            {
                FollowMode = false;
                UpdateFree(deltaTime, scrollAmount);
            }
        }

        /// <summary>Moves and turns the free camera from the keys and the mouse. Called every frame in free mode.</summary>
        /// <param name="deltaTime">Seconds since the last frame.</param>
        /// <param name="scrollAmount">Mouse wheel movement this frame (positive = wheel forward).</param>
        private void UpdateFree(float deltaTime, float scrollAmount)
        {
            // Look around while the right mouse button is held.
            if (Input.GetMouseButton(1))
            {
                _yaw += Input.GetAxis("Mouse X") * LookSensitivity;
                _pitch -= Input.GetAxis("Mouse Y") * LookSensitivity;
                _pitch = Mathf.Clamp(_pitch, -89f, 89f);   // stop before the camera flips over
            }

            // Q and E turn the view.
            if (GameKeys.Held(KeyCode.Q)) _yaw -= TurnSpeed * deltaTime;
            if (GameKeys.Held(KeyCode.E)) _yaw += TurnSpeed * deltaTime;

            // Quaternion.Euler builds a rotation from angles in degrees: tilt (pitch), turn (yaw), roll (none).
            transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);

            // Move. "Forward" and "right" are the directions we face, flattened onto the ground.
            float speed = MoveSpeed * deltaTime;
            if (GameKeys.Held(KeyCode.LeftShift)) speed *= ShiftMultiplier;

            Vector3 forward = FlatDirection(transform.forward);
            Vector3 right = FlatDirection(transform.right);
            Vector3 move = Vector3.zero;
            if (GameKeys.Held(KeyCode.W)) move += forward;
            if (GameKeys.Held(KeyCode.S)) move -= forward;
            if (GameKeys.Held(KeyCode.D)) move += right;
            if (GameKeys.Held(KeyCode.A)) move -= right;
            // sqrMagnitude is the length squared (cheaper than length). normalized makes diagonal moves no faster.
            if (move.sqrMagnitude > 0f) transform.position += move.normalized * speed;

            // Z and X go up and down.
            if (GameKeys.Held(KeyCode.Z)) transform.position += Vector3.up * VerticalSpeed * deltaTime;
            if (GameKeys.Held(KeyCode.X)) transform.position -= Vector3.up * VerticalSpeed * deltaTime;

            // The mouse wheel moves the camera in the direction it looks.
            transform.position += transform.forward * (scrollAmount * ZoomStep);

            // Keep the camera above the road.
            Vector3 position = transform.position;
            position.y = Mathf.Max(position.y, MinHeight);
            transform.position = position;
        }

        /// <summary>Glides the camera to a spot behind and above the van and points it at the van. Called every frame in follow mode.</summary>
        /// <param name="deltaTime">Seconds since the last frame.</param>
        /// <param name="scrollAmount">Mouse wheel movement this frame (positive = wheel forward, which moves closer).</param>
        private void UpdateFollow(float deltaTime, float scrollAmount)
        {
            // Mouse wheel changes the distance behind the van (kept between 3 and 40).
            FollowDistance = Mathf.Clamp(FollowDistance - scrollAmount * 0.5f, 3f, 40f);

            // The point we look at: just above the van.
            Vector3 focus = _van.transform.position + Vector3.up * 0.5f;

            // The spot behind the van, flattened so the camera stays level.
            Vector3 behind = FlatDirection(-_van.transform.forward);
            if (behind == Vector3.zero) behind = Vector3.back;

            Vector3 wantedPosition = focus + behind * FollowDistance + Vector3.up * FollowHeight;

            // Move a fraction of the way to the wanted spot each frame, so the camera glides.
            // blend is that fraction (0 to 1). Using Exp keeps the glide the same speed at any frame rate.
            float blend = 1f - Mathf.Exp(-FollowSmoothing * deltaTime);
            transform.position = Vector3.Lerp(transform.position, wantedPosition, blend);
            transform.LookAt(focus);

            // Remember the angles, so switching back to the free camera continues from here.
            _yaw = transform.eulerAngles.y;
            _pitch = ToSignedAngle(transform.eulerAngles.x);
        }

        /// <summary>Puts the camera back at its starting position and angles. Called when R is pressed.</summary>
        private void ResetFreeCamera()
        {
            transform.position = _startPosition;
            _yaw = _startYaw;
            _pitch = _startPitch;
        }

        /// <summary>A direction with no up-down part, scaled to length 1 (or zero if it had none).</summary>
        private static Vector3 FlatDirection(Vector3 direction)
        {
            direction.y = 0f;
            return direction.sqrMagnitude > 0f ? direction.normalized : Vector3.zero;
        }

        /// <summary>Unity gives angles from 0 to 360. This turns 350 into -10, which is easier to clamp.</summary>
        private static float ToSignedAngle(float angle)
        {
            return angle > 180f ? angle - 360f : angle;
        }
    }
}
