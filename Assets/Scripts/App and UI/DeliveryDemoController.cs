using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Unity.InferenceEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// The demo's main script. It connects the parts together and owns the HUD (DeliveryDemoController.Ui.cs).
    ///
    /// It finds the road network, the van and the spot markers when the scene starts, then:
    ///   - starts a delivery run (automatically, and again with SPACE),
    ///   - closes the road ahead of the van with B.
    ///
    /// Always on: the storage card (van load, warehouse stock, run numbers) and the "/ for help" button.
    ///
    /// Keys:
    ///   /       show or hide the full help
    ///   TAB     show or hide the controls (camera buttons, Restart run, Day/Night)
    ///   H       show or hide the van log
    ///   J       show or hide the assistant
    ///   SPACE   reopen all roads and start a new run
    ///   B       close the road ahead of the van
    ///   C       reopen all closed roads
    ///   1 to 4  switch camera (1 overview, 2 free, 3 van, 4 walk)
    ///   G       show or hide the road-graph overlay
    ///   T       show or hide the route line
    ///
    /// "partial class": C# lets one class be split over several files. Both files say "partial class
    /// DeliveryDemoController" and the compiler joins them into one class. This file holds the setup and keys;
    /// DeliveryDemoController.Ui.cs holds the on-screen HUD. Fields in one file can be used in the other.
    /// </summary>
    public partial class DeliveryDemoController : MonoBehaviour
    {
        /// <summary>The MobileNet image model file (an ONNX model imported by Unity). Passed to ParcelRecognizer.</summary>
        public ModelAsset MobileNetModel;

        [Tooltip("Start a delivery run automatically when the scene plays.")]
        public bool AutoStart = true;

        private RoadNetwork _network;          // the road graph: which tiles connect, and which roads are closed
        private DeliveryAgent _agent;          // the delivery van
        private CameraSwitcher _cameras;       // switches between the numbered cameras
        private DeliveryChatbot _chatbot;      // sends questions to Gemini
        private ParcelRecognizer _recognizer;  // runs MobileNet on a parcel photo

        // Spot index -> the marker object for that spot (the depot is index 0).
        private readonly Dictionary<int, GameObject> _markers = new Dictionary<int, GameObject>();
        // The red cubes that show closed roads.
        private readonly List<GameObject> _closureMarkers = new List<GameObject>();
        private const bool ShowClosureMarkers = false;   // red cubes on closed roads (off for now)
        // The yellow ball above the van. It is hidden in the van camera.
        private GameObject _vanMarker;

        // How much bigger the stop markers and the van marker are than their originals.
        private const float StopMarkerScale = 3f;
        private const float VanMarkerSize = 0.8f;
        private const string VanCameraName = "Cam 3 Van camera";
        private const string WalkCameraName = "Cam 4 Walk";

        // Assistant panel state: the question in the box, Gemini's reply, the last recognition result,
        // and the sample parcel photo (null if the file is missing).
        private string _question = "What time is the evening delivery window? I prefer evening deliveries.";
        private string _reply = "";
        private Texture2D _sampleParcel;

        // Toggled panels. All start hidden; the storage card is always on.
        private bool _showControls;
        private bool _showVanPanel;
        private bool _showAssistant;
        private bool _showHelp;
        private DayNightCycle _dayNight;   // the day and night lighting, toggled by a button

        /// <summary>
        /// Unity calls Awake once, when the object is created and before any Start.
        /// It finds the road network and the van, adds the helper scripts (route line, ACO view, dashcam,
        /// day and night, chatbot, recogniser), makes the markers and the walk camera, and gives the van its stops.
        /// If the network or the van is missing, it logs an error and turns this script off.
        /// </summary>
        private void Awake()
        {
            _network = FindObjectOfType<RoadNetwork>();
            _agent = FindObjectOfType<DeliveryAgent>();
            if (_agent != null && _agent.GetComponent<RouteHighlight>() == null) _agent.gameObject.AddComponent<RouteHighlight>();
            if (_agent != null && _agent.GetComponent<AcoView>() == null) _agent.gameObject.AddComponent<AcoView>();
            if (_agent != null && _agent.GetComponent<SpotsView>() == null) _agent.gameObject.AddComponent<SpotsView>();
            if (_agent != null && _agent.GetComponent<DashCam>() == null) _agent.gameObject.AddComponent<DashCam>();
            _dayNight = gameObject.AddComponent<DayNightCycle>();
            _cameras = FindObjectOfType<CameraSwitcher>();
            if (_network == null || _agent == null || _network.Layout == null)
            {
                Debug.LogError("[Demo] RoadNetwork or DeliveryAgent missing. Run Delivery/Stage 4 in the editor.");
                enabled = false;
                return;
            }

            _agent.Network = _network;
            CreateVanMarker();
            MapMarkers();

            // Every spot except the depot and the other warehouses is a delivery or pickup stop (Docs\14).
            var warehouseSpots = new HashSet<int>(_network.Layout.WarehouseSpotIndices);
            _agent.Stops = _markers.Keys.Where(spot => spot != 0 && !warehouseSpots.Contains(spot)).OrderBy(spot => spot).ToList();
            _agent.Warehouses = _network.Layout.WarehouseSpotIndices.ToList();

            // When the van reaches a stop, hide that stop's marker.
            // "spot => { ... }" is a lambda: a small unnamed method written in place. "+=" subscribes it to the
            // OnStopReached event, so the van calls it each time it reaches a stop.
            _agent.OnStopReached += spot =>
            {
                if (_markers.TryGetValue(spot, out var marker)) marker.SetActive(false);
            };

            // When a road closes or reopens, redraw the red closure markers.
            _network.OnNetworkChanged += UpdateClosureMarkers;

            CreateWalkCamera();

            _chatbot = gameObject.AddComponent<DeliveryChatbot>();
            _recognizer = gameObject.AddComponent<ParcelRecognizer>();
            _recognizer.ModelAsset = MobileNetModel;
            // Hands the method itself (not its result) to the chatbot, so it can ask for fresh facts each time.
            _chatbot.LiveStatus = LiveStatusForChatbot;

            _sampleParcel = LoadSampleParcel();
        }

        /// <summary>
        /// Unity calls Start once, before the first frame, after every Awake has run.
        /// It builds the HUD and, if AutoStart is on, starts the first delivery run.
        /// </summary>
        private void Start()
        {
            _showControls = false;  // the Tab panel starts closed; keys 1 to 4 still switch cameras
            BuildUi();
            if (enabled && AutoStart) StartRun();
        }

        /// <summary>
        /// Unity calls Update once every frame. It checks the keys (SPACE, /, Tab, H, J, C, B)
        /// and hides the van marker while the van camera is on. Keys are ignored while typing in the question box.
        /// </summary>
        private void Update()
        {
            if (!enabled) return;
            if (TypingInField()) return;

            if (GameKeys.Down(KeyCode.Space)) StartRun();
            if (GameKeys.Down(KeyCode.N)) RandomiseRun();
            if (GameKeys.Down(KeyCode.Slash)) _showHelp = !_showHelp;
            if (GameKeys.Down(KeyCode.Tab)) _showControls = !_showControls;
            if (GameKeys.Down(KeyCode.H)) _showVanPanel = !_showVanPanel;
            if (GameKeys.Down(KeyCode.J))
            {
                _showAssistant = !_showAssistant;
                // Closing the panel also drops keyboard focus from its chat box, so the keys work again.
                if (!_showAssistant && UnityEngine.EventSystems.EventSystem.current != null)
                    UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(null);
            }

            // The van marker helps in the overview and free camera only, so hide it in the van camera.
            if (_vanMarker != null) _vanMarker.SetActive(!IsVanCameraActive());

            if (GameKeys.Down(KeyCode.C))
            {
                _network.ClearBlocks();
                Debug.Log("[Demo] All closed roads reopened.");
            }

            if (GameKeys.Down(KeyCode.B))
            {
                // UpcomingEdge gives the next road segment as two tiles (fromTile to toTile); "out" lets a method return extra values.
                if (!_agent.UpcomingEdge(out var fromTile, out var toTile))
                {
                    Debug.Log("[Demo] No road ahead of the van to close.");
                }
                else if (_network.WouldTrap(fromTile, toTile, fromTile))
                {
                    // Closing this road would leave the van with no way out (lanes forbid U-turns).
                    Debug.Log("[Demo] Not closed: it would trap the van. Press B again later.");
                }
                else
                {
                    CloseRoadAhead(fromTile, toTile);
                }
            }
        }

        /// <summary>
        /// Closes the road segment fromTile..toTile, unless it would cut the van off from a stop it still has to visit
        /// (or from the depot). A refused closure leaves the road open and is shown on the van panel.
        /// </summary>
        /// <param name="fromTile">Grid tile where the road segment starts (the tile the van is heading from).</param>
        /// <param name="toTile">Grid tile where the road segment ends.</param>
        private void CloseRoadAhead(Vector2Int fromTile, Vector2Int toTile)
        {
            // cutSpot is the first spot that would become unreachable, or -1 if none would.
            int cutSpot = _network.FirstStopCut(fromTile, toTile, fromTile, _agent.PendingSpots);
            if (cutSpot >= 0)
            {
                string blockedPlace = cutSpot == 0 ? "depot" : $"stop {cutSpot:00}";
                _agent.Report($"Closure refused: no route to {blockedPlace}");
                return;
            }
            _network.BlockRoad(fromTile, toTile);
        }

        /// <summary>Reopens every road, shows every stop again and starts the van on a new route.</summary>
        /// <summary>
        /// New random seeds for the traffic and the van, then reload this scene so every object starts again with them.
        /// The city layout does not change: it is built from its own seed (rebuild from the Delivery menu to change it).
        /// </summary>
        private void RandomiseRun()
        {
            RunSeeds.Traffic = UnityEngine.Random.Range(1, 1000000);
            RunSeeds.Van = UnityEngine.Random.Range(1, 1000000);
            UnityEngine.SceneManagement.SceneManager.LoadScene(gameObject.scene.name);
        }

        private void StartRun()
        {
            _network.ClearBlocks();
            foreach (var markerEntry in _markers)
            {
                markerEntry.Value.SetActive(true);
            }
            _agent.BeginDeliveries();
        }

        /// <summary>Adds the walking character as camera 4. It starts at the depot.</summary>
        private void CreateWalkCamera()
        {
            if (_cameras == null || _network.Layout == null) return;
            if (FindObjectOfType<WalkCharacter>() != null) return;

            var walkerObject = new GameObject(WalkCameraName);
            // Copy the settings (field of view, clear colour and so on) from camera 1 so it looks the same.
            var walkCamera = walkerObject.AddComponent<Camera>();
            walkCamera.enabled = false;   // CameraSwitcher turns it on when key 4 is pressed
            if (_cameras.Cameras.Count > 0 && _cameras.Cameras[0] != null) walkCamera.CopyFrom(_cameras.Cameras[0]);
            walkCamera.enabled = false;

            var walker = walkerObject.AddComponent<WalkCharacter>();
            walker.Layout = _network.Layout;

            var layout = _network.Layout;
            Vector3 start = layout.Spots.Count > 0 ? layout.WorldOf(layout.Spots[0]) : Vector3.zero;
            walkerObject.transform.position = new Vector3(start.x, walker.EyeHeight, start.z);

            _cameras.Cameras.Add(walkCamera);
        }

        /// <summary>
        /// Adds a bright yellow ball above the van, so it is easy to find in the overview camera.
        /// It is made in code when the scene starts, so it needs no scene edit.
        /// </summary>
        private void CreateVanMarker()
        {
            var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = "Van marker";
            // Parent it to the van so it moves with the van. false means "use local position", not keep the world one.
            marker.transform.SetParent(_agent.transform, false);
            marker.transform.localPosition = new Vector3(0f, 1.3f, 0f);   // above the roof, in the van's own space
            marker.transform.localScale = Vector3.one * VanMarkerSize;
            Destroy(marker.GetComponent<Collider>());   // the city has no colliders on purpose
            _vanMarker = marker;

            // URP needs its own shader to show a colour; the default material would not.
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            var material = new Material(shader);
            material.SetColor("_BaseColor", new Color(1f, 0.85f, 0.1f));
            material.color = new Color(1f, 0.85f, 0.1f);
            marker.GetComponent<Renderer>().sharedMaterial = material;
        }

        /// <summary>
        /// Finds the spot markers under the Spots group. Each marker sits at the position of a spot in
        /// CityLayout.Spots, so we match them by position (no names needed).
        /// </summary>
        private void MapMarkers()
        {
            _markers.Clear();
            var spotRoot = _network.transform.Find("Spots");
            if (spotRoot == null) return;

            var layout = _network.Layout;
            float tileSize = layout.Tile;   // Unity units per grid tile
            for (int spotIndex = 0; spotIndex < layout.Spots.Count; spotIndex++)
            {
                Vector2Int spotTile = layout.Spots[spotIndex];
                // Where the marker for this spot should be, relative to the Spots group.
                Vector3 expected = new Vector3(spotTile.x * tileSize, 0.5f, spotTile.y * tileSize);

                foreach (Transform child in spotRoot)
                {
                    if (Vector3.Distance(child.localPosition, expected) < 0.01f)
                    {
                        _markers[spotIndex] = child.gameObject;
                        EnlargeMarker(child);
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Makes a stop marker bigger and lifts it so its bottom still sits on the road.
        /// The marker is a cylinder whose centre is at its position, so raising the position by half the new
        /// height keeps the bottom on the road.
        /// </summary>
        /// <param name="marker">The stop marker's transform (its position, rotation and scale).</param>
        private static void EnlargeMarker(Transform marker)
        {
            marker.localScale *= StopMarkerScale;
            float halfHeight = marker.localScale.y;   // the cylinder is 2 units tall before scaling, so half is 1 x scale
            marker.localPosition = new Vector3(marker.localPosition.x, halfHeight, marker.localPosition.z);
        }

        /// <summary>True when the van camera (Cam 3) is the one on screen.</summary>
        private bool IsVanCameraActive()
        {
            if (_cameras == null || _cameras.Cameras.Count == 0) return false;
            var activeCamera = _cameras.Cameras[_cameras.ActiveIndex];
            return activeCamera != null && activeCamera.name == VanCameraName;
        }

        /// <summary>Destroys the old red closure cubes and makes one new cube per closed road.</summary>
        private void UpdateClosureMarkers()
        {
            foreach (var oldMarker in _closureMarkers)
            {
                if (oldMarker != null) Destroy(oldMarker);
            }
            _closureMarkers.Clear();

            // The closures still work without the cubes. Set this to true to see the red markers again.
            if (!ShowClosureMarkers) return;

            foreach (var (fromTile, toTile) in _network.BlockedRoads)
            {
                // BlockedRoads is a list of (fromTile, toTile) pairs; the foreach splits each pair into two names.
                // Put the cube halfway between the two road tiles.
                Vector3 middle = (_network.WorldOf(fromTile) + _network.WorldOf(toTile)) / 2f;

                var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                marker.name = $"Road closed {fromTile}-{toTile}";
                marker.transform.position = middle + Vector3.up * 0.6f;
                marker.transform.localScale = new Vector3(0.7f, 1.2f, 0.7f);
                marker.GetComponent<Renderer>().material.color = new Color(1f, 0.1f, 0.1f);
                Destroy(marker.GetComponent<Collider>());

                _closureMarkers.Add(marker);
            }
        }

        /// <summary>
        /// Live facts about the run for the chatbot prompt: van state, load, stops left, next stop,
        /// totals so far, and the last parcel recognition (recognition result passed to the chatbot).
        /// </summary>
        /// <returns>One line of facts joined with "; ", or an empty string if there is no van.</returns>
        private string LiveStatusForChatbot()
        {
            if (_agent == null) return "";
            var parts = new List<string>
            {
                $"van is {_agent.CurrentPhase.ToString().ToLowerInvariant()}",
                $"{_agent.Load} of {_agent.Capacity} parcels on board ({_agent.OnBoardDeliveries} to deliver, {_agent.OnBoardReturns} collected)",
                $"{_agent.DeliveriesCompleted} delivered and {_agent.ParcelsCollected} collected so far",
            };
            var pending = _agent.PendingSpots;
            if (pending.Count > 0)
            {
                string nextPlace = pending[0] == _agent.StartSpot ? "the depot" : (_agent.IsWarehouse(pending[0]) ? $"warehouse (spot {pending[0]})" : $"stop {pending[0]:00}");
                parts.Add($"{pending.Count} visits left, next is {nextPlace}");
            }
            if (_agent.UnreachableStops.Count > 0) parts.Add($"{_agent.UnreachableStops.Count} stops cannot be reached because of closed roads");
            parts.Add($"{_agent.TotalDistance:0} m driven in {_agent.TotalTime:0} s, speed {_agent.SpeedKmh:0} km/h");
            parts.Add($"stopped at red lights {_agent.SignalStops} times ({_agent.SignalWaitSeconds:0} s waiting), {_agent.Replans} re-plans");
            if (_network != null && _network.BlockedRoads.Count > 0) parts.Add($"{_network.BlockedRoads.Count} roads closed");
            if (_recognizer != null && !string.IsNullOrEmpty(_recognizer.LastSummary))
                parts.Add($"last scanned parcel: {_recognizer.LastCategory} (MobileNet top 3: {_recognizer.LastSummary})");
            return string.Join("; ", parts) + ".";
        }

        /// <summary>The name of the camera that is switched on (only cameras named "Cam ..."), or "none".</summary>
        private static string ActiveCameraName()
        {
            foreach (var sceneCamera in FindObjectsOfType<Camera>())
            {
                if (sceneCamera.enabled && sceneCamera.name.StartsWith("Cam")) return sceneCamera.name;
            }
            return "none";
        }

        /// <summary>
        /// Loads the sample parcel photo, if it has been added to StreamingAssets. Returns null if the file is missing.
        /// StreamingAssets is a folder Unity copies into the build unchanged, so the file can be read from disk at run time.
        /// </summary>
        private Texture2D LoadSampleParcel()
        {
            string path = Path.Combine(Application.streamingAssetsPath, "parcel_sample.jpg");
            if (!File.Exists(path)) return null;

            // A Texture2D is an image in memory. The 2 x 2 size is a placeholder; LoadImage resizes it to the photo.
            var texture = new Texture2D(2, 2);
            texture.LoadImage(File.ReadAllBytes(path));
            return texture;
        }
    }
}
