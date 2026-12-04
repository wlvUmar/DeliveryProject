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
    /// </summary>
    public partial class DeliveryDemoController : MonoBehaviour
    {
        public ModelAsset MobileNetModel;

        [Tooltip("Start a delivery run automatically when the scene plays.")]
        public bool AutoStart = true;

        private RoadNetwork _network;
        private DeliveryAgent _agent;
        private CameraSwitcher _cameras;
        private DeliveryChatbot _chatbot;
        private ParcelRecognizer _recognizer;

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

        private string _question = "What time is the evening delivery window? I prefer evening deliveries.";
        private string _reply = "";
        private string _recogniseResult = "";
        private Texture2D _sampleParcel;

        // Toggled panels. All start hidden; the storage card is always on.
        private bool _controls;
        private bool _vanPanel;
        private bool _assistantPanel;
        private bool _help;
        private DayNightCycle _dayNight;

        private void Awake()
        {
            _network = FindObjectOfType<RoadNetwork>();
            _agent = FindObjectOfType<DeliveryAgent>();
            if (_agent != null && _agent.GetComponent<RouteHighlight>() == null) _agent.gameObject.AddComponent<RouteHighlight>();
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
            _agent.Stops = _markers.Keys.Where(k => k != 0 && !warehouseSpots.Contains(k)).OrderBy(k => k).ToList();
            _agent.Warehouses = _network.Layout.WarehouseSpotIndices.ToList();

            // When the van reaches a stop, hide that stop's marker.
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

            _sampleParcel = LoadSampleParcel();
        }

        private void Start()
        {
            BuildUi();
            if (enabled && AutoStart) StartRun();
        }

        // Update runs once per frame. It checks the keys.
        private void Update()
        {
            if (!enabled) return;
            if (TypingInField()) return;

            if (Input.GetKeyDown(KeyCode.Space)) StartRun();
            if (Input.GetKeyDown(KeyCode.Slash)) _help = !_help;
            if (Input.GetKeyDown(KeyCode.Tab)) _controls = !_controls;
            if (Input.GetKeyDown(KeyCode.H)) _vanPanel = !_vanPanel;
            if (Input.GetKeyDown(KeyCode.J)) _assistantPanel = !_assistantPanel;

            // The van marker helps in the overview and free camera only, so hide it in the van camera.
            if (_vanMarker != null) _vanMarker.SetActive(!IsVanCameraActive());

            if (Input.GetKeyDown(KeyCode.C))
            {
                _network.ClearBlocks();
                Debug.Log("[Demo] All closed roads reopened.");
            }

            if (Input.GetKeyDown(KeyCode.B))
            {
                if (!_agent.UpcomingEdge(out var from, out var to))
                {
                    Debug.Log("[Demo] No road ahead of the van to close.");
                }
                else if (_network.WouldTrap(from, to, from))
                {
                    // Closing this road would leave the van with no way out (lanes forbid U-turns).
                    Debug.Log("[Demo] Not closed: it would trap the van. Press B again later.");
                }
                else
                {
                    CloseRoadAhead(from, to);
                }
            }
        }

        /// <summary>
        /// Closes the road segment from..to, unless it would cut the van off from a stop it still has to visit
        /// (or from the depot). A refused closure leaves the road open and is shown on the van panel.
        /// </summary>
        private void CloseRoadAhead(Vector2Int from, Vector2Int to)
        {
            int cut = _network.FirstStopCut(from, to, from, _agent.PendingSpots);
            if (cut >= 0)
            {
                string who = cut == 0 ? "depot" : $"stop {cut:00}";
                _agent.Report($"Closure refused: no route to {who}");
                return;
            }
            _network.BlockRoad(from, to);
        }

        /// <summary>Reopens every road, shows every stop again and starts the van on a new route.</summary>
        private void StartRun()
        {
            _network.ClearBlocks();
            foreach (var pair in _markers)
            {
                pair.Value.SetActive(true);
            }
            _agent.BeginDeliveries();
        }

        /// <summary>Adds the walking character as camera 4. It starts at the depot.</summary>
        private void CreateWalkCamera()
        {
            if (_cameras == null || _network.Layout == null) return;
            if (FindObjectOfType<WalkCharacter>() != null) return;

            var go = new GameObject(WalkCameraName);
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;   // CameraSwitcher turns it on when key 4 is pressed
            if (_cameras.Cameras.Count > 0 && _cameras.Cameras[0] != null) cam.CopyFrom(_cameras.Cameras[0]);
            cam.enabled = false;

            var walker = go.AddComponent<WalkCharacter>();
            walker.Layout = _network.Layout;

            var layout = _network.Layout;
            Vector3 start = layout.Spots.Count > 0 ? layout.WorldOf(layout.Spots[0]) : Vector3.zero;
            go.transform.position = new Vector3(start.x, walker.EyeHeight, start.z);

            _cameras.Cameras.Add(cam);
        }

        /// <summary>
        /// Adds a bright yellow ball above the van, so it is easy to find in the overview camera.
        /// It is made in code when the scene starts, so it needs no scene edit.
        /// </summary>
        private void CreateVanMarker()
        {
            var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = "Van marker";
            marker.transform.SetParent(_agent.transform, false);
            marker.transform.localPosition = new Vector3(0f, 1.3f, 0f);   // above the roof, in the van's own space
            marker.transform.localScale = Vector3.one * VanMarkerSize;
            Destroy(marker.GetComponent<Collider>());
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
            float tile = layout.Tile;
            for (int i = 0; i < layout.Spots.Count; i++)
            {
                Vector2Int p = layout.Spots[i];
                Vector3 expected = new Vector3(p.x * tile, 0.5f, p.y * tile);

                foreach (Transform child in spotRoot)
                {
                    if (Vector3.Distance(child.localPosition, expected) < 0.01f)
                    {
                        _markers[i] = child.gameObject;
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
            var active = _cameras.Cameras[_cameras.ActiveIndex];
            return active != null && active.name == VanCameraName;
        }

        /// <summary>Destroys the old red closure cubes and makes one new cube per closed road.</summary>
        private void UpdateClosureMarkers()
        {
            foreach (var old in _closureMarkers)
            {
                if (old != null) Destroy(old);
            }
            _closureMarkers.Clear();

            // The closures still work without the cubes. Set this to true to see the red markers again.
            if (!ShowClosureMarkers) return;

            foreach (var (a, b) in _network.BlockedRoads)
            {
                // Put the cube halfway between the two road tiles.
                Vector3 middle = (_network.WorldOf(a) + _network.WorldOf(b)) / 2f;

                var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                marker.name = $"Road closed {a}-{b}";
                marker.transform.position = middle + Vector3.up * 0.6f;
                marker.transform.localScale = new Vector3(0.7f, 1.2f, 0.7f);
                marker.GetComponent<Renderer>().material.color = new Color(1f, 0.1f, 0.1f);
                Destroy(marker.GetComponent<Collider>());

                _closureMarkers.Add(marker);
            }
        }

        /// <summary>The name of the camera that is switched on.</summary>
        private static string ActiveCameraName()
        {
            foreach (var cam in FindObjectsOfType<Camera>())
            {
                if (cam.enabled && cam.name.StartsWith("Cam")) return cam.name;
            }
            return "none";
        }

        /// <summary>Loads the sample parcel photo, if it has been added to StreamingAssets.</summary>
        private Texture2D LoadSampleParcel()
        {
            string path = Path.Combine(Application.streamingAssetsPath, "parcel_sample.jpg");
            if (!File.Exists(path)) return null;

            var texture = new Texture2D(2, 2);
            texture.LoadImage(File.ReadAllBytes(path));
            return texture;
        }
    }
}
