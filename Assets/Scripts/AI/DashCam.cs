using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// A camera on the front of the van that looks for traffic lights (Docs\03, "Dashcam").
    /// Every CheckInterval seconds:
    ///  1. The camera picture is scanned for lit lamps: small groups of very bright, strongly coloured pixels.
    ///     The colour of the group (red, amber or green) is the light's state.
    ///  2. A square around each group is cut out and given to MobileNet (the workshop ParcelRecognizer).
    ///     The group counts only if MobileNet says "traffic light" with at least MinLightConfidence.
    ///     This rules out other bright colours, such as a yellow sky or a red roof.
    /// MobileNet cannot tell the colour (ImageNet has one "traffic light" class), so step 1 gives the colour
    /// and step 2 confirms it is a traffic light.
    /// The van brakes on what the camera saw (DeliveryAgent.SignalSpeedCap); the signal system is the backup.
    /// Press K to show or hide the camera picture.
    /// Terms used below:
    ///  - Brightness: the largest of a pixel's red, green and blue values (0..1).
    ///  - Saturation: how strongly coloured a pixel is. 0 is grey or white, 1 is a pure colour.
    ///  - Hue: the colour as an angle on a colour wheel, 0..360 degrees. Red is near 0 or 360,
    ///    amber about 20 to 60, green about 80 to 170.
    ///  - Flood fill: start at one lamp pixel and keep adding touching pixels of the same colour.
    ///    The result is one group (one blob of light in the picture).
    ///  - Side look: while the van waits at a light, the camera turns left and up to keep the light in view.
    /// </summary>
    [RequireComponent(typeof(DeliveryAgent))]
    public class DashCam : MonoBehaviour
    {
        [Header("Camera")]
        public int Width = 960;          // camera picture width in pixels
        public int Height = 540;         // camera picture height in pixels
        // Vertical view angle of the camera, in degrees. Wide enough that the light at the stop line (about
        // 0.7 tiles ahead and 0.6 tiles to the left, 35 degrees up) is still in the picture, at its top edge.
        // The picture is larger (960 x 540) so lights far away stay as many pixels as with the old 40 degrees.
        public float FieldOfView = 60f;
        [Tooltip("Camera height above the road, in world units.")]
        public float MountHeight = 0.5f;   // just above the roof of the 9.5 m van (0.46 tiles high)
        [Tooltip("How far behind the van's front the camera sits, in tiles (the front is DeliveryAgent.VanHalfLength " +
                 "ahead of its centre, so the camera stays on the front whatever the van's length).")]
        public float MountBehindFront = 0.04f;
        [Tooltip("Upward tilt in degrees. The camera is fixed: it never turns. With the 60 degree view, a light " +
                 "seen from the stop line sits at the top edge of the picture.")]
        public float PitchUp = 14f;

        [Header("Detection")]
        [Tooltip("Seconds between two checks of the picture.")]
        public float CheckInterval = 0.25f;
        [Tooltip("A lit lamp pixel is at least this bright (0..1, brightest colour channel).")]
        public float MinBrightness = 0.9f;
        [Tooltip("A lit lamp pixel is at least this strongly coloured (0..1, saturation).")]
        public float MinSaturation = 0.6f;
        [Tooltip("Smallest group of lamp pixels that is checked.")]
        public int MinGroupPixels = 2;
        [Tooltip("At most this many groups are given to MobileNet per check (each takes about 30 ms).")]
        public int MaxCandidates = 2;
        [Tooltip("Size of the square cut out around a lamp, as a multiple of the lamp's width.")]
        public float CropScale = 9f;
        public int MinCropPixels = 40;   // smallest side of the cut-out square, in pixels
        public int MaxCropPixels = 220;  // largest side of the cut-out square, in pixels
        [Tooltip("MobileNet must give 'traffic light' at least this confidence for the lamp to count.")]
        public float MinLightConfidence = 0.15f;

        [Header("Car detection (region proposal + MobileNet, Docs\\15)")]
        [Tooltip("Only check a proposed vehicle up to this far ahead of the camera, in tiles (further away it is too small).")]
        public float MaxCarCheckTiles = 3.5f;
        [Tooltip("The cut-out square is this many times the size the car has in the picture (some road around it).")]
        public float CarCropScale = 1.6f;
        [Tooltip("Width and height of a car, in tiles, for the box around it (the generic cars at 1.82 times real size: about 3.8 m wide, 2.9 m high).")]
        public float CarWidthTiles = 0.48f;
        public float CarHeightTiles = 0.36f;
        [Tooltip("MobileNet's vehicle classes together must reach this probability for a car to count.")]
        public float MinCarConfidence = 0.3f;

        [Header("Display")]
        public KeyCode ToggleKey = KeyCode.K;   // key that shows or hides the camera picture
        public bool ShowPicture = false;        // draw the camera picture on screen (off in play; press K to show)
        [Tooltip("Seconds between picture updates while it is shown.")]
        public float PictureInterval = 0.1f;

        /// <summary>The last confirmed light.</summary>
        public LightState SeenState { get; private set; }
        public float SeenConfidence { get; private set; }               // MobileNet 'traffic light' probability (0..1)
        public float SeenTime { get; private set; } = -100f;            // Time.time when it was seen
        public RectInt SeenBox { get; private set; }   // in picture pixels, y up (Unity texture convention)

        /// <summary>The last car seen ahead: its distance from the camera in tiles, confidence, time and picture window.</summary>
        public float SeenCarDistance { get; private set; }
        public float SeenCarConfidence { get; private set; }            // sum of MobileNet's vehicle classes (0..1)
        public float SeenCarTime { get; private set; } = -100f;
        public RectInt SeenCarBox { get; private set; }                 // where the car is in the picture (tight box, pixels, y up)
        public int CarWindowsTested { get; private set; }               // windows given to MobileNet (run report)
        public int CarsConfirmed { get; private set; }                  // windows where a car was found

        // Totals for the run report.
        public int Checks { get; private set; }            // pictures analysed
        public int CandidatesTested { get; private set; }  // lamp groups given to MobileNet
        public int LightsConfirmed { get; private set; }   // checks where a light was confirmed

        private Camera _camera;               // the dashcam camera, rendered by hand
        private RenderTexture _picture;       // what the camera renders into (on the GPU)
        private Texture2D _frame;             // copy of the picture in normal memory, so pixels can be read
        private ParcelRecognizer _recognizer; // MobileNet, used to confirm a traffic light
        private float _nextCheck;             // Time.time of the next detection check
        private float _nextPicture;           // Time.time of the next on-screen picture update

        /// <summary>
        /// One flood-fill group of lamp pixels: how many pixels, the box around them (MinX..MaxX, MinY..MaxY)
        /// and the light colour they show.
        /// </summary>
        private struct Group { public int Count, MinX, MaxX, MinY, MaxY; public LightState Colour; }

        /// <summary>Finds MobileNet and creates the hidden camera and the picture textures.</summary>
        private void Start()
        {
            _recognizer = FindObjectOfType<ParcelRecognizer>();
            _picture = new RenderTexture(Width, Height, 24);
            _frame = new Texture2D(Width, Height, TextureFormat.RGB24, false);

            var cameraObject = new GameObject("Dashcam");
            _camera = cameraObject.AddComponent<Camera>();
            _camera.enabled = false;              // rendered by hand, only when needed
            _camera.targetTexture = _picture;
            _camera.fieldOfView = FieldOfView;
            _camera.nearClipPlane = 0.05f;
            _camera.farClipPlane = 60f;
        }

        /// <summary>Removes the camera and frees the render texture.</summary>
        private void OnDestroy()
        {
            if (_camera != null) Destroy(_camera.gameObject);
            if (_picture != null) _picture.Release();
        }

        /// <summary>True if the camera confirmed a light in the last maxAge seconds.</summary>
        public bool TryGetSeen(float maxAge, out LightState state)
        {
            state = SeenState;
            return Time.time - SeenTime <= maxAge;
        }

        /// <summary>
        /// True if the camera saw a car in one of its windows in the last maxAge seconds. Gives the nearest such
        /// window's distance (camera to car centre, in tiles) and the time of that sighting.
        /// </summary>
        public bool TryGetCarAhead(float maxAge, out float distanceTiles, out float sightingTime)
        {
            distanceTiles = SeenCarDistance;
            sightingTime = SeenCarTime;
            return Time.time - SeenCarTime <= maxAge;
        }

        /// <summary>
        /// Region proposal (sensor fusion): the van's traffic table works like a radar and says where the vehicle in
        /// front is. The camera then crops that part of the picture and MobileNet confirms whether it is a vehicle.
        /// Called by DeliveryAgent each frame while a vehicle is ahead; checked with the next camera picture.
        /// </summary>
        public void ProposeCar(Vector3 position, Vector3 heading, float halfLengthTiles)
        {
            _proposedHalfLength = halfLengthTiles;
            _proposedCar = position;
            _proposedHeading = heading;
            _proposedTime = Time.time;
        }

        /// <summary>Toggles the on-screen picture when K is pressed.</summary>
        private void Update()
        {
            if (GameKeys.Down(ToggleKey)) ShowPicture = !ShowPicture;
        }

        /// <summary>
        /// Each frame: turns the camera towards the side look target, places it on the van, and renders
        /// when a check or a picture update is due. On a check it copies the picture and calls Analyse.
        /// </summary>
        private void LateUpdate()
        {
            if (_camera == null) return;
            bool checkDue = Time.time >= _nextCheck;
            bool pictureDue = ShowPicture && Time.time >= _nextPicture;
            if (!checkDue && !pictureDue) return;

            // Follow the van: on its front, looking forward and slightly up.
            Vector3 forward = transform.forward;
            forward.y = 0;
            forward.Normalize();
            float mountForward = GetComponent<DeliveryAgent>().VanHalfLength - MountBehindFront;
            _camera.transform.position = transform.position + forward * mountForward + Vector3.up * MountHeight;
            _camera.transform.rotation = Quaternion.LookRotation(forward) * Quaternion.Euler(-PitchUp, 0f, 0f);
            RenderWithoutOverlays();
            _nextPicture = Time.time + PictureInterval;

            if (!checkDue) return;
            _nextCheck = Time.time + CheckInterval;
            // Copy the GPU picture into _frame so its pixels can be read on the CPU.
            var previous = RenderTexture.active;
            RenderTexture.active = _picture;
            _frame.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            _frame.Apply();
            RenderTexture.active = previous;
            Analyse(_frame);
            CheckCarWindow(_frame);
        }

        private Vector3 _proposedCar;           // where the vehicle in front is (from ProposeCar), world units
        private Vector3 _proposedHeading;       // the direction it faces
        private float _proposedTime = -100f;    // when it was proposed
        private float _proposedHalfLength = 0.28f;   // half its length, in tiles
        private float _tileSize;      // world units per tile (from the road layout)

        // ImageNet classes that are road vehicles. Their probabilities are added up.
        private static readonly string[] VehicleLabels =
        {
            "ambulance", "beach wagon", "cab", "car wheel", "convertible", "fire engine", "garbage truck", "grille",
            "jeep", "limousine", "minibus", "minivan", "Model T", "moving van", "passenger car", "pickup", "police van",
            "racer", "recreational vehicle", "school bus", "sports car", "tow truck", "trailer truck", "car mirror",
            // Other wheeled vehicles in ImageNet's own class tree. Tested on real dashcam crops (Docs\15): a low-poly
            // car seen from the side often scores as one of these, which doubled the cars found.
            "forklift", "golf cart", "go-kart", "tractor", "snowplow", "trolleybus", "streetcar", "half track",
            "amphibian", "moped", "motor scooter", "harvester", "thresher"
        };

        /// <summary>
        /// Renders the camera picture without the debug overlays (route highlight, ACO view, stop view, van marker).
        /// A real camera would not see them, and the blue route line over a car made MobileNet miss it
        /// (it guessed "container ship" or "stretcher"). Their renderers are switched off for this one render only.
        /// </summary>
        private void RenderWithoutOverlays()
        {
            _hidden.Clear();
            // The route line is a LineRenderer on the van itself; hide only that component, not the van.
            foreach (var overlay in FindObjectsOfType<RouteHighlight>())
            {
                var line = overlay.GetComponent<LineRenderer>();
                if (line != null && line.enabled) { line.enabled = false; _hidden.Add(line); }
            }
            // The other overlays build their own objects with these names.
            var namedOverlays = new[] { "Van marker", "ACO view", "Spots view" };
            foreach (var name in namedOverlays)
            {
                var found = GameObject.Find(name);
                if (found != null) Hide(found);
            }
            _camera.Render();
            foreach (var renderer in _hidden) renderer.enabled = true;
        }

        /// <summary>Switches off every enabled renderer under 'root' and remembers it, so it can be switched on again.</summary>
        private void Hide(GameObject root)
        {
            foreach (var renderer in root.GetComponentsInChildren<Renderer>())
                if (renderer.enabled) { renderer.enabled = false; _hidden.Add(renderer); }
        }
        private readonly List<Renderer> _hidden = new List<Renderer>();   // overlays switched off during one render

        /// <summary>
        /// Checks the proposed vehicle (ProposeCar) in this picture: projects a car-sized box at its position, cuts
        /// that part of the picture and asks MobileNet. A vehicle is confirmed when the ImageNet vehicle classes
        /// together reach MinCarConfidence; then SeenCarDistance, SeenCarTime and SeenCarBox are updated.
        /// </summary>
        private void CheckCarWindow(Texture2D frame)
        {
            if (_recognizer == null || Time.time - _proposedTime > 0.3f) return;
            if (_tileSize <= 0f)
            {
                var layout = FindObjectOfType<CityLayout>();
                _tileSize = layout != null ? layout.Tile : 1f;
            }
            Vector3 camera = _camera.transform.position;
            float distanceTiles = new Vector2(_proposedCar.x - camera.x, _proposedCar.z - camera.z).magnitude / _tileSize;
            if (distanceTiles > MaxCarCheckTiles) return;
            if (!CarWindow(_proposedCar, _proposedHeading, out RectInt box, out RectInt carBox)) return;

            var crop = new Texture2D(box.width, box.height, TextureFormat.RGB24, false);
            crop.SetPixels(frame.GetPixels(box.x, box.y, box.width, box.height));
            crop.Apply();
            _recognizer.Classify(crop, log: false);
            Destroy(crop);
            CarWindowsTested++;
            // vehicle: MobileNet's total confidence over all the ImageNet vehicle classes (cab, minivan, ...).
            float vehicle = 0f;
            foreach (var label in VehicleLabels) vehicle += _recognizer.ConfidenceOf(label);
            if (vehicle < MinCarConfidence) return;
            CarsConfirmed++;
            SeenCarDistance = distanceTiles;
            SeenCarConfidence = vehicle;
            SeenCarTime = Time.time;
            SeenCarBox = carBox;
        }

        /// <summary>
        /// The picture window (in pixels, y up) of a car standing at 'centre' and facing 'heading': the 8 corners
        /// of a car-sized box are projected into the picture, and a square CarCropScale times that size is cut
        /// around them. Returns false if the car is behind the camera or mostly outside the picture.
        /// </summary>
        private bool CarWindow(Vector3 centre, Vector3 heading, out RectInt box, out RectInt carBox)
        {
            box = default;
            carBox = default;
            Vector3 forward = new Vector3(heading.x, 0f, heading.z);
            if (forward.sqrMagnitude < 1e-6f) return false;
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            centre.y = 0f;
            // Car size in tiles: its own length (from ProposeCar), CarWidthTiles wide, CarHeightTiles high.
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            float halfWidth = CarWidthTiles * 0.5f;
            foreach (float along in new[] { -_proposedHalfLength, _proposedHalfLength })
            foreach (float across in new[] { -halfWidth, halfWidth })
            foreach (float up in new[] { 0f, CarHeightTiles })
            {
                Vector3 corner = centre + (forward * along + right * across + Vector3.up * up) * _tileSize;
                Vector3 screen = _camera.WorldToScreenPoint(corner);
                if (screen.z <= 0f) return false;
                minX = Mathf.Min(minX, screen.x); maxX = Mathf.Max(maxX, screen.x);
                minY = Mathf.Min(minY, screen.y); maxY = Mathf.Max(maxY, screen.y);
            }
            // Mostly outside the picture (for example below its bottom edge, very close): no useful crop.
            float visibleWidth = Mathf.Min(maxX, Width) - Mathf.Max(minX, 0f);
            float visibleHeight = Mathf.Min(maxY, Height) - Mathf.Max(minY, 0f);
            if (visibleWidth < 0.6f * (maxX - minX) || visibleHeight < 0.6f * (maxY - minY)) return false;
            int size = Mathf.Clamp((int)(Mathf.Max(maxX - minX, maxY - minY) * CarCropScale), 48, Height);
            int x = Mathf.Clamp((int)((minX + maxX) * 0.5f) - size / 2, 0, Width - size);
            int y = Mathf.Clamp((int)((minY + maxY) * 0.5f) - size / 2, 0, Height - size);
            box = new RectInt(x, y, size, size);
            // carBox: the car's own outline in the picture (drawn on the K picture when MobileNet confirms a car).
            // Clamped to the picture (the bottom of a near car can be below it).
            int boxLeft = Mathf.Max(0, (int)minX), boxBottom = Mathf.Max(0, (int)minY);
            int boxRight = Mathf.Min(Width - 1, (int)maxX), boxTop = Mathf.Min(Height - 1, (int)maxY);
            carBox = new RectInt(boxLeft, boxBottom, Mathf.Max(1, boxRight - boxLeft), Mathf.Max(1, boxTop - boxBottom));
            return true;
        }

        /// <summary>
        /// Looks for a lit traffic light in one picture. Public so it can be tested on saved pictures.
        /// Returns true and updates SeenState, SeenConfidence, SeenTime and SeenBox if a light is confirmed.
        /// </summary>
        public bool Analyse(Texture2D frame)
        {
            Checks++;
            if (_recognizer == null) _recognizer = FindObjectOfType<ParcelRecognizer>();
            if (_recognizer == null) return false;

            // Step 1: groups of lit-lamp pixels, biggest first.
            var groups = FindLampGroups(frame);
            groups.Sort((groupA, groupB) => groupB.Count.CompareTo(groupA.Count));

            // Step 2: MobileNet confirms each group is a traffic light; the most confident one wins.
            float bestConfidence = 0f;
            Group bestGroup = default;
            RectInt bestBox = default;
            for (int candidate = 0; candidate < groups.Count && candidate < MaxCandidates; candidate++)
            {
                var group = groups[candidate];
                RectInt box = CropAround(group, frame.width, frame.height);
                var crop = new Texture2D(box.width, box.height, TextureFormat.RGB24, false);
                crop.SetPixels(frame.GetPixels(box.x, box.y, box.width, box.height));
                crop.Apply();
                _recognizer.Classify(crop, log: false);
                float probability = _recognizer.ConfidenceOf("traffic light");
                Destroy(crop);
                CandidatesTested++;
                if (probability > bestConfidence) { bestConfidence = probability; bestGroup = group; bestBox = box; }
            }

            if (bestConfidence < MinLightConfidence) return false;
            SeenState = bestGroup.Colour;
            SeenConfidence = bestConfidence;
            SeenTime = Time.time;
            SeenBox = bestBox;
            LightsConfirmed++;
            return true;
        }

        /// <summary>Connected groups of pixels that are bright and strongly red, amber or green.</summary>
        private List<Group> FindLampGroups(Texture2D frame)
        {
            int width = frame.width, height = frame.height;
            Color32[] pixels = frame.GetPixels32();
            var colour = new sbyte[pixels.Length];   // -1 = not a lamp pixel, else (int)LightState
            byte brightnessLimit = (byte)(MinBrightness * 255f);   // MinBrightness on the 0..255 pixel scale
            for (int pixel = 0; pixel < pixels.Length; pixel++)
            {
                colour[pixel] = -1;
                Color32 pixelColour = pixels[pixel];
                byte brightest = (byte)Mathf.Max(pixelColour.r, Mathf.Max(pixelColour.g, pixelColour.b));
                if (brightest < brightnessLimit) continue;
                byte darkest = (byte)Mathf.Min(pixelColour.r, Mathf.Min(pixelColour.g, pixelColour.b));
                // Saturation = (brightest - darkest) / brightest.
                if ((brightest - darkest) / (float)brightest < MinSaturation) continue;
                Color.RGBToHSV(pixelColour, out float hue, out _, out _);
                float hueDegrees = hue * 360f;
                if (hueDegrees < 20f || hueDegrees > 340f) colour[pixel] = (sbyte)LightState.Red;
                else if (hueDegrees < 60f) colour[pixel] = (sbyte)LightState.Amber;
                else if (hueDegrees > 80f && hueDegrees < 170f) colour[pixel] = (sbyte)LightState.Green;
            }

            // Flood fill: each group is one lamp (or something else bright, which MobileNet then rules out).
            var groups = new List<Group>();
            var stack = new Stack<int>();   // pixels found but not yet checked for neighbours
            for (int start = 0; start < colour.Length; start++)
            {
                if (colour[start] < 0) continue;
                var group = new Group { MinX = width, MinY = height, MaxX = -1, MaxY = -1, Colour = (LightState)colour[start] };
                sbyte kind = colour[start];
                colour[start] = -1;
                stack.Push(start);
                while (stack.Count > 0)
                {
                    int pixel = stack.Pop();
                    int x = pixel % width, y = pixel / width;
                    group.Count++;
                    group.MinX = Mathf.Min(group.MinX, x); group.MaxX = Mathf.Max(group.MaxX, x);
                    group.MinY = Mathf.Min(group.MinY, y); group.MaxY = Mathf.Max(group.MaxY, y);
                    if (x > 0 && colour[pixel - 1] == kind) { colour[pixel - 1] = -1; stack.Push(pixel - 1); }
                    if (x < width - 1 && colour[pixel + 1] == kind) { colour[pixel + 1] = -1; stack.Push(pixel + 1); }
                    if (y > 0 && colour[pixel - width] == kind) { colour[pixel - width] = -1; stack.Push(pixel - width); }
                    if (y < height - 1 && colour[pixel + width] == kind) { colour[pixel + width] = -1; stack.Push(pixel + width); }
                }
                if (group.Count >= MinGroupPixels) groups.Add(group);
            }
            return groups;
        }

        /// <summary>
        /// Square around a lamp, big enough to hold the whole light head. The red lamp is at the top of the head
        /// and the green one at the bottom, so the square is moved towards the middle of the head.
        /// </summary>
        private RectInt CropAround(Group group, int width, int height)
        {
            // lampWidth: the larger side of the lamp's box. side: the square's side, CropScale times that.
            int lampWidth = Mathf.Max(group.MaxX - group.MinX + 1, group.MaxY - group.MinY + 1);
            int side = Mathf.Clamp(Mathf.RoundToInt(lampWidth * CropScale), MinCropPixels, MaxCropPixels);
            side = Mathf.Min(side, Mathf.Min(width, height));
            float centreX = (group.MinX + group.MaxX) / 2f;
            float centreY = (group.MinY + group.MaxY) / 2f;   // texture y grows upwards
            if (group.Colour == LightState.Red) centreY -= side * 0.2f;
            else if (group.Colour == LightState.Green) centreY += side * 0.2f;
            int x = Mathf.Clamp(Mathf.RoundToInt(centreX - side / 2f), 0, width - side);
            int y = Mathf.Clamp(Mathf.RoundToInt(centreY - side / 2f), 0, height - side);
            return new RectInt(x, y, side, side);
        }

        /// <summary>Draws the camera picture in the bottom-left corner, with a box around the light it confirmed.</summary>
        private void OnGUI()
        {
            if (!ShowPicture || _picture == null) return;
            const float scale = 0.4f;   // on-screen size of the dashcam picture (384 x 216 px)
            float pictureWidth = Width * scale, pictureHeight = Height * scale;
            var area = new Rect(12, Screen.height - pictureHeight - 12, pictureWidth, pictureHeight);
            GUI.DrawTexture(area, _picture, ScaleMode.StretchToFill, false);

            bool recent = Time.time - SeenTime < 0.6f;
            string text = recent
                ? $"Dashcam (K): {SeenState.ToString().ToUpper()} light, MobileNet 'traffic light' {SeenConfidence:P0}"
                : "Dashcam (K): no traffic light confirmed";
            var style = new GUIStyle(GUI.skin.box) { fontSize = 13, alignment = TextAnchor.MiddleLeft };
            GUI.Box(new Rect(area.x, area.y - 24, pictureWidth, 22), text, style);

            if (Time.time - SeenCarTime < 0.6f)
            {
                var car = SeenCarBox;
                var carRect = new Rect(area.x + car.x * scale, area.y + (Height - car.y - car.height) * scale, car.width * scale, car.height * scale);
                DrawFrame(carRect, Color.magenta, 2f);
                GUI.Box(new Rect(area.x, area.y - 46, pictureWidth, 22),
                    $"Car ahead about {SeenCarDistance * 8f:F0} m, MobileNet vehicle classes {SeenCarConfidence:P0}", style);
            }

            if (!recent) return;
            Color frameColour = SeenState == LightState.Green ? Color.green : SeenState == LightState.Amber ? new Color(1f, 0.75f, 0f) : Color.red;
            var box = SeenBox;
            var boxRect = new Rect(area.x + box.x * scale, area.y + (Height - box.y - box.height) * scale, box.width * scale, box.height * scale);
            DrawFrame(boxRect, frameColour, 2f);
        }

        /// <summary>Draws a hollow rectangle outline with four thin bars.</summary>
        private static void DrawFrame(Rect rect, Color colour, float thickness)
        {
            var oldColour = GUI.color;
            GUI.color = colour;
            GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width, thickness), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rect.x, rect.yMax - thickness, rect.width, thickness), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rect.x, rect.y, thickness, rect.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rect.xMax - thickness, rect.y, thickness, rect.height), Texture2D.whiteTexture);
            GUI.color = oldColour;
        }
    }
}
