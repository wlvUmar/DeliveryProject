using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Debug view of the workshop ACO (V key). Replays the last plan round by round:
    ///  - a straight line between every pair of ACO nodes; the more pheromone trail on that leg,
    ///    the thicker and brighter (blue = little trail, red = a lot);
    ///  - the best tour found so far, in green, on top;
    ///  - a numbered pin on each node (0 = where the van starts).
    /// Each leg is drawn along the roads, on the cheapest legal route the planner costed for it
    /// (RoadNetwork.CostSearch, the same search behind the ACO's cost matrix).
    /// Terms used below:
    ///  - Round: one ACO iteration. All ants build a tour, then the trail is updated once.
    ///  - Trail matrix: trail[a, b] is the pheromone on the leg between node a and node b after a round.
    ///  - LineRenderer: Unity component that draws a line through a list of 3D points.
    ///  - Lift: how high above the road a line is drawn, so lines do not hide inside the road surface.
    ///  - Colour ramp: a smooth blend from WeakTrail to StrongTrail, picked by the leg's share of the strongest trail.
    /// </summary>
    [RequireComponent(typeof(DeliveryAgent))]
    public class AcoView : MonoBehaviour
    {
        [Tooltip("Key that shows or hides the ACO view.")]
        public KeyCode ToggleKey = KeyCode.V;

        [Tooltip("The first rounds are replayed slowly, because the trail changes most at the start.")]
        public int SlowRounds = 15;

        [Tooltip("Rounds shown per second for the first SlowRounds.")]
        public float SlowRoundsPerSecond = 3f;

        [Tooltip("Rounds shown per second after that.")]
        public float RoundsPerSecond = 20f;

        [Tooltip("Height of the weakest trail line above the road. Stronger trail is drawn a little higher, so it stays on top.")]
        public float Lift = 0.3f;

        [Tooltip("Extra height for the strongest trail line.")]
        public float LiftRange = 0.25f;

        [Tooltip("Height of the node pins.")]
        public float PinHeight = 2f;

        [Tooltip("Line width for the leg with the most trail.")]
        public float MaxWidth = 0.3f;

        [Tooltip("Legs with less than this share of the strongest trail are not drawn, to keep the view readable.")]
        [Range(0f, 0.5f)] public float HideBelow = 0.03f;

        public Color WeakTrail = new Color(0.15f, 0.35f, 1f);      // colour of a leg with little trail
        public Color StrongTrail = new Color(1f, 0.3f, 0.1f);      // colour of the leg with the most trail
        public Color BestTourColour = new Color(0.1f, 1f, 0.3f);   // colour of the best tour line

        // True while the view is shown.
        public bool Visible { get; private set; }

        private DeliveryAgent _agent;                  // the van; gives the last ACO run and the road network
        private DeliveryAgent.AcoRecord _record;       // saved ACO run: node tiles and the trail of every round
        private float _replayStart;                    // time the replay began, in unscaled seconds
        private readonly List<LineRenderer> _legLines = new List<LineRenderer>();   // one line per pair of nodes
        private readonly List<GameObject> _pins = new List<GameObject>();           // one pin per node
        private LineRenderer _bestLine;                // the green best-tour line
        private List<Vector2Int>[,] _legPaths;   // road tiles of the leg from node fromNode to node toNode
        private Transform _root;        // parent object of everything the view creates, so Clear removes it all at once
        private Shader _shader;         // unlit shader for the lines and pins (not affected by scene lighting)
        private int _shownRound = -1;   // round on screen now; -1 means none yet

        /// <summary>Finds the van and an unlit shader.</summary>
        private void Awake()
        {
            _agent = GetComponent<DeliveryAgent>();
            _shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
        }

        // Listen for new plans while this component is enabled.
        private void OnEnable() { _agent.OnPlanned += OnPlanned; }
        private void OnDisable() { _agent.OnPlanned -= OnPlanned; }

        /// <summary>Called by the van after each new plan.</summary>
        private void OnPlanned()
        {
            // A new plan (start or replan): replay it if the view is open.
            if (Visible) StartReplay();
        }

        /// <summary>Toggles the view on V, and moves the replay on to the round that is due.</summary>
        private void Update()
        {
            if (Input.GetKeyDown(ToggleKey))
            {
                Visible = !Visible;
                if (Visible) StartReplay();
                else Clear();
            }
            if (!Visible || _record == null || _record.Rounds.Count == 0) return;

            int round = Mathf.Min(_record.Rounds.Count - 1, RoundAt(Time.unscaledTime - _replayStart));
            if (round != _shownRound) DrawRound(round);
        }

        /// <summary>Which round to show after 'seconds' of replay: slow at first, then faster.</summary>
        private int RoundAt(float seconds)
        {
            float slowTime = SlowRounds / SlowRoundsPerSecond;
            if (seconds < slowTime) return (int)(seconds * SlowRoundsPerSecond);
            return SlowRounds + (int)((seconds - slowTime) * RoundsPerSecond);
        }

        /// <summary>
        /// Builds the lines and pins for the van's last ACO run and starts the replay from round 1.
        /// </summary>
        private void StartReplay()
        {
            Clear();
            _record = _agent.LastAco;
            if (_record == null || _record.Rounds.Count == 0)
            {
                Debug.Log("[AcoView] No ACO run to show yet. Start a run first (Space).");
                return;
            }
            _root = new GameObject("ACO view").transform;
            int nodeCount = _record.Tiles.Count;

            // One line per pair of nodes. The trail is the same in both directions (the workshop adds it to both).
            for (int fromNode = 0; fromNode < nodeCount; fromNode++)
                for (int toNode = fromNode + 1; toNode < nodeCount; toNode++)
                    _legLines.Add(MakeLine($"Leg {fromNode}-{toNode}", 2));
            _legPaths = RoadPaths(_record.Tiles);

            _bestLine = MakeLine("Best tour", 2);
            SetColour(_bestLine, BestTourColour);
            _bestLine.startWidth = _bestLine.endWidth = MaxWidth * 0.45f;

            for (int node = 0; node < nodeCount; node++)
            {
                var pin = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                pin.name = $"ACO node {node}";
                Destroy(pin.GetComponent<Collider>());
                pin.transform.SetParent(_root, false);
                pin.transform.position = Ground(_record.Tiles[node]) + Vector3.up * (PinHeight / 2f);
                pin.transform.localScale = new Vector3(0.15f, PinHeight / 2f, 0.15f);
                var material = new Material(_shader);
                SetMaterialColour(material, node == 0 ? new Color(0.2f, 0.45f, 0.95f) : Color.white);
                pin.GetComponent<Renderer>().material = material;
                _pins.Add(pin);
            }

            _replayStart = Time.unscaledTime;
            _shownRound = -1;
            Debug.Log($"[AcoView] Replaying {_record.Rounds.Count} ACO rounds over {nodeCount} nodes.");
        }

        /// <summary>
        /// Updates every leg line for one round: width, colour and height follow the leg's share of the
        /// strongest trail. Then draws the best tour found up to that round.
        /// </summary>
        private void DrawRound(int round)
        {
            _shownRound = round;
            var (trail, bestTour) = _record.Rounds[round];
            int nodeCount = _record.Tiles.Count;

            double maxTrail = 0;   // strongest trail this round; every leg is compared with it
            for (int fromNode = 0; fromNode < nodeCount; fromNode++)
                for (int toNode = fromNode + 1; toNode < nodeCount; toNode++)
                    if (trail[fromNode, toNode] > maxTrail) maxTrail = trail[fromNode, toNode];
            if (maxTrail <= 0) maxTrail = 1;

            int lineIndex = 0;
            for (int fromNode = 0; fromNode < nodeCount; fromNode++)
                for (int toNode = fromNode + 1; toNode < nodeCount; toNode++)
                {
                    var legLine = _legLines[lineIndex++];
                    // share: this leg's trail as a fraction of the strongest (0..1).
                    float share = (float)(trail[fromNode, toNode] / maxTrail);
                    legLine.enabled = share >= HideBelow;
                    if (!legLine.enabled) continue;
                    SetRoadPositions(legLine, _legPaths[fromNode, toNode], Lift + LiftRange * share);
                    legLine.startWidth = legLine.endWidth = Mathf.Lerp(0.02f, MaxWidth, share);
                    SetColour(legLine, Color.Lerp(WeakTrail, StrongTrail, share));
                }

            _bestLine.enabled = bestTour != null && bestTour.Count > 1;
            if (_bestLine.enabled)
            {
                // The best tour, leg after leg, along the roads, drawn above all trail lines.
                var tiles = new List<Vector2Int>();
                for (int step = 0; step + 1 < bestTour.Count; step++)
                {
                    var leg = _legPaths[bestTour[step], bestTour[step + 1]];
                    if (leg == null) continue;
                    tiles.AddRange(tiles.Count == 0 ? leg : leg.GetRange(1, leg.Count - 1));
                }
                SetRoadPositions(_bestLine, tiles, Lift + LiftRange + 0.1f);
            }
        }

        /// <summary>Removes everything the view drew.</summary>
        private void Clear()
        {
            if (_root != null) Destroy(_root.gameObject);
            _root = null;
            _legLines.Clear();
            _pins.Clear();
            _bestLine = null;
            _shownRound = -1;
        }

        // World position of a road tile, at road level.
        private Vector3 Ground(Vector2Int tile) => _agent.Network.WorldOf(tile);

        // Top of a node pin, where its number is written.
        private Vector3 NodePosition(int node) => Ground(_record.Tiles[node]) + Vector3.up * PinHeight;

        /// <summary>Sets the line's points to the given road tiles, raised by 'height'. Hides the line if there are too few tiles.</summary>
        private void SetRoadPositions(LineRenderer line, List<Vector2Int> tiles, float height)
        {
            if (tiles == null || tiles.Count < 2) { line.enabled = false; return; }
            line.positionCount = tiles.Count;
            for (int point = 0; point < tiles.Count; point++) line.SetPosition(point, Ground(tiles[point]) + Vector3.up * height);
        }

        /// <summary>
        /// The road route between every pair of nodes: one cheapest-cost search from each node, read back
        /// through the parent links. Null where no legal route exists.
        /// </summary>
        private List<Vector2Int>[,] RoadPaths(List<Vector2Int> nodes)
        {
            int nodeCount = nodes.Count;
            var paths = new List<Vector2Int>[nodeCount, nodeCount];
            for (int fromNode = 0; fromNode < nodeCount; fromNode++)
            {
                // parent[tile]: the tile we came from on the cheapest route. Following it back gives the path.
                var parent = new Dictionary<Vector2Int, Vector2Int>();
                var cost = _agent.Network.CostSearch(nodes[fromNode], parent);
                for (int toNode = 0; toNode < nodeCount; toNode++)
                {
                    if (fromNode == toNode || !cost.ContainsKey(nodes[toNode])) continue;
                    var path = new List<Vector2Int>();
                    for (var tile = nodes[toNode]; ; tile = parent[tile])
                    {
                        path.Add(tile);
                        if (tile == nodes[fromNode]) break;
                    }
                    path.Reverse();
                    paths[fromNode, toNode] = path;
                }
            }
            return paths;
        }

        /// <summary>Creates a LineRenderer under the view's root object, with no shadows.</summary>
        private LineRenderer MakeLine(string objectName, int points)
        {
            var lineObject = new GameObject(objectName);
            lineObject.transform.SetParent(_root, false);
            var line = lineObject.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = points;
            line.numCapVertices = 2;
            line.numCornerVertices = 2;
            line.material = new Material(_shader);
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return line;
        }

        /// <summary>Sets a line's colour on the line and on its material.</summary>
        private static void SetColour(LineRenderer line, Color colour)
        {
            line.startColor = line.endColor = colour;
            SetMaterialColour(line.material, colour);
        }

        /// <summary>Sets a material's colour. URP shaders use _BaseColor, so that is set too.</summary>
        private static void SetMaterialColour(Material material, Color colour)
        {
            material.color = colour;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", colour);
        }

        /// <summary>Draws the round counter, the legend and the node numbers on screen.</summary>
        private void OnGUI()
        {
            if (!Visible) return;
            var style = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 15, wordWrap = true };
            string text;
            if (_record == null || _record.Rounds.Count == 0)
                text = "ACO view (V): no ACO run yet. Press Space to start a run.";
            else
                text = $"ACO view (V)   round {_shownRound + 1} / {_record.Rounds.Count}   nodes {_record.Tiles.Count}   " +
                       $"best tour cost {_record.BestLength:F1}\n" +
                       "Lines: pheromone trail on each leg, drawn along its road route (thicker and redder = more trail). Green: best tour so far. " +
                       "Node 0 (blue) is where the van starts.";
            GUI.Box(new Rect(Screen.width / 2f - 330, 8, 660, 62), text, style);

            var viewCamera = Camera.main != null ? Camera.main : FindActiveCamera();
            if (viewCamera == null || _record == null) return;
            var labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
            labelStyle.normal.textColor = Color.white;
            for (int node = 0; node < _record.Tiles.Count; node++)
            {
                Vector3 screenPoint = viewCamera.WorldToScreenPoint(NodePosition(node) + Vector3.up * 0.3f);
                if (screenPoint.z <= 0) continue;
                GUI.Label(new Rect(screenPoint.x - 6, Screen.height - screenPoint.y - 12, 40, 24), node.ToString(), labelStyle);
            }
        }

        /// <summary>First enabled camera, used when there is no main camera. Null if none.</summary>
        private static Camera FindActiveCamera()
        {
            foreach (var viewCamera in Camera.allCameras)
                if (viewCamera.enabled) return viewCamera;
            return null;
        }
    }
}
