using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Debug view of the workshop ACO (V key). Replays the last plan round by round:
    ///  - a straight line between every pair of ACO nodes; the more pheromone trail on that leg,
    ///    the thicker and brighter (blue = little trail, red = a lot);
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
        public float Lift = 0.04f;

        [Tooltip("Extra height for the strongest trail line.")]
        public float LiftRange = 0.03f;

        [Tooltip("Height of the node pins.")]
        public float PinHeight = 0.4f;

        [Tooltip("Line width for the leg with the most trail.")]
        public float MaxWidth = 0.07f;

        [Tooltip("Legs with less than this share of the strongest trail are not drawn, to keep the view readable.")]
        [Range(0f, 0.5f)] public float HideBelow = 0.05f;

        public Color WeakTrail = new Color(0.15f, 0.35f, 1f);      // colour of a leg with little trail
        public Color StrongTrail = new Color(1f, 0.3f, 0.1f);      // colour of the leg with the most trail
        public Color BestTourColour = new Color(0.1f, 1f, 0.3f);   // colour of the best tour line

        [Tooltip("Width of each ant track line, in tiles. Wide and additive, so overlapping tracks blend into a glow.")]
        public float LegWidth = 0.12f;

        [Tooltip("Height of the ant track lines above the road. The same for every line, so they overlap instead of stacking.")]
        public float LegLift = 0.08f;   // high enough that the road geometry never covers the trail from any camera angle

        [Tooltip("The one colour of the track lines. Overlapping lines stack their opacity, so they look denser.")]
        public Color LegColour = new Color(1f, 0.08f, 0.05f);

        [Tooltip("Opacity of one track line at full trail. Overlapping lines add their opacity together.")]
        [Range(0f, 1f)] public float LegOpacity = 0.02f;


        [Tooltip("Each ant's trace in the round shown: colour (alpha = opacity), width and height above the road.")]
        public Color AntColour = new Color(1f, 0.08f, 0.05f, 0.04f);   // alpha = opacity of ONE ant; overlaps add up
        public float AntWidth = 0.06f;
        [Range(0f, 1f)] public float AntFadeToEnd = 0.3f;   // opacity at the end of a trace, relative to the start
        public float AntHeight = 0.1f;

        [Tooltip("Height of the tile heat map above the road.")]
        public float TileHeatHeight = 0.02f;

        [Tooltip("How fast the moving glow travels along the route, in loops per second.")]
        public float PulseSpeed = 0.5f;

        [Tooltip("How much brighter the glow is than the line behind it.")]
        public float GlowBoost = 2.0f;

        // Per leg (same order as _legLines): where it sits on the best tour, for the distance shading and direction.
        private readonly List<bool> _legOnTour = new List<bool>();
        private readonly List<float> _legTourStart = new List<float>();   // 0 = start of route, 1 = end of route
        private readonly List<float> _legTourEnd = new List<float>();
        private readonly List<int> _legTourDirection = new List<int>();   // +1 = route goes from the leg's first node to its second
        private readonly List<int> _legFromNode = new List<int>();
        private readonly List<int> _legToNode = new List<int>();
        private Shader _glowShader;                                       // additive shader: overlapping legs add up

        // Tile heat map: one coloured square per road tile on any leg. Ants that cross the same tile add up there.
        private Shader _tileHeatShader;
        private readonly Dictionary<Vector2Int, int> _tileIndex = new Dictionary<Vector2Int, int>();
        private readonly List<float> _legShare = new List<float>();       // this round's trail share per leg

        // True while the view is shown.
        public bool Visible { get; private set; }

        private DeliveryAgent _agent;                  // the van; gives the last ACO run and the road network
        private readonly List<LineRenderer> _antLines = new List<LineRenderer>();   // one line per ant in the round shown
        private int _selectedAnt;                                                      // which ant is shown alone
        private bool _showAllAnts = true;                                              // true: every ant in the round at once
        private List<int> _shownTour = new List<int>();                                // the visit order of the shown ant
        private DeliveryAgent.AcoRecord _record;       // saved ACO run: node tiles and the trail of every round
        private float _replayStart;                    // time the replay began, in unscaled seconds
        private readonly List<LineRenderer> _legLines = new List<LineRenderer>();   // one line per pair of nodes
        private readonly List<GameObject> _pins = new List<GameObject>();           // one pin per node
        private List<Vector2Int>[,] _legPaths;   // road tiles of the leg from node fromNode to node toNode
        private Transform _root;        // parent object of everything the view creates, so Clear removes it all at once
        private Shader _shader;         // unlit shader for the lines and pins (not affected by scene lighting)
        private int _shownRound = -1;   // round on screen now; -1 means none yet

        /// <summary>Finds the van and an unlit shader.</summary>
        private void Awake()
        {
            _agent = GetComponent<DeliveryAgent>();
            _shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            _glowShader = Shader.Find("DeliveryRouting/AdditiveVertexColour") ?? _shader;
            _tileHeatShader = Shader.Find("DeliveryRouting/VertexColourAlpha") ?? _shader;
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
            if (GameKeys.Down(ToggleKey))
            {
                Visible = !Visible;
                if (Visible) StartReplay();
                else Clear();
            }
            if (!Visible || _record == null || _record.Rounds.Count == 0) return;
            if (GameKeys.Down(KeyCode.Period)) { _selectedAnt++; DrawAnts(_shownRound); }
            if (GameKeys.Down(KeyCode.Comma)) { _selectedAnt--; DrawAnts(_shownRound); }
            if (GameKeys.Down(KeyCode.M)) { _showAllAnts = !_showAllAnts; DrawAnts(_shownRound); }

            int round = Mathf.Min(_record.Rounds.Count - 1, RoundAt(Time.unscaledTime - _replayStart));
            if (round != _shownRound) DrawRound(round);
            else RefreshGlow();
        }

        /// <summary>
        /// Colours every leg along its length: heat colour from the trail, dimmer the later it is on the route,
        /// and a bright glow that travels in the route's direction.
        /// </summary>
        private void RefreshGlow()
        {
            // One colour for every leg. Opacity is the leg's share of the strongest trail, so overlaps stack.
            // The direction glow is the same colour, a bit more opaque, moving along the route.
            float pulse = Mathf.Repeat(Time.unscaledTime * PulseSpeed, 1f);
            const float glowWidth = 0.08f;
            for (int leg = 0; leg < _legLines.Count; leg++)
            {
                var legLine = _legLines[leg];
                if (!legLine.enabled) continue;
                float opacity = Mathf.Min(1f, _legShare[leg] * LegOpacity);
                float glowOpacity = Mathf.Min(1f, opacity * GlowBoost);

                var colourKeys = new[] { new GradientColorKey(LegColour, 0f), new GradientColorKey(LegColour, 1f) };
                var alphaKeys = new List<GradientAlphaKey> { new GradientAlphaKey(opacity, 0f) };
                if (_legOnTour[leg])
                {
                    float glowCentre = _legTourDirection[leg] > 0 ? pulse : 1f - pulse;
                    float before = Mathf.Clamp01(glowCentre - glowWidth);
                    float after = Mathf.Clamp01(glowCentre + glowWidth);
                    if (before > 0f && before < glowCentre) alphaKeys.Add(new GradientAlphaKey(opacity, before));
                    if (glowCentre > 0f && glowCentre < 1f) alphaKeys.Add(new GradientAlphaKey(glowOpacity, glowCentre));
                    if (after > glowCentre && after < 1f) alphaKeys.Add(new GradientAlphaKey(opacity, after));
                }
                alphaKeys.Add(new GradientAlphaKey(opacity, 1f));
                alphaKeys.Sort((first, second) => first.time.CompareTo(second.time));

                var gradient = new Gradient();
                gradient.SetKeys(colourKeys, alphaKeys.ToArray());
                legLine.colorGradient = gradient;
            }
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
            _legOnTour.Clear(); _legTourStart.Clear(); _legTourEnd.Clear(); _legTourDirection.Clear();
            _legFromNode.Clear(); _legToNode.Clear(); _legShare.Clear();
            for (int fromNode = 0; fromNode < nodeCount; fromNode++)
                for (int toNode = fromNode + 1; toNode < nodeCount; toNode++)
                {
                    var legLine = MakeLine($"Leg {fromNode}-{toNode}", 2);
                    legLine.material = new Material(_tileHeatShader);   // alpha blend: overlapping opacity stacks
                    _legLines.Add(legLine);
                    _legShare.Add(0f);
                    _legOnTour.Add(false); _legTourStart.Add(0f); _legTourEnd.Add(0f); _legTourDirection.Add(1);
                    _legFromNode.Add(fromNode); _legToNode.Add(toNode);
                }
            _legPaths = RoadPaths(_record.Tiles);

            // No pillars in this view: the stop beacons from the P view show the stops.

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

            // Where each leg sits on the best tour: the tour goes step by step, so step i is at i / (steps).
            var tourPlace = new Dictionary<(int, int), (float start, float end, int direction)>();
            var nodePosition = new float[nodeCount];   // where each stop sits along the route: 0 = start, 1 = end
            for (int node = 0; node < nodeCount; node++) nodePosition[node] = 0f;
            if (bestTour != null && bestTour.Count > 1)
            {
                int steps = bestTour.Count - 1;
                var placed = new bool[nodeCount];
                for (int step = 0; step < steps; step++)
                {
                    int a = bestTour[step], b = bestTour[step + 1];
                    var key = (System.Math.Min(a, b), System.Math.Max(a, b));
                    tourPlace[key] = (step / (float)steps, (step + 1) / (float)steps, a < b ? 1 : -1);
                    if (!placed[a]) { nodePosition[a] = step / (float)steps; placed[a] = true; }
                }
            }

            int lineIndex = 0;
            for (int fromNode = 0; fromNode < nodeCount; fromNode++)
                for (int toNode = fromNode + 1; toNode < nodeCount; toNode++)
                {
                    var legLine = _legLines[lineIndex];
                    // share: this leg's trail as a fraction of the strongest (0..1).
                    float share = (float)(trail[fromNode, toNode] / maxTrail);
                    legLine.enabled = share >= HideBelow;
                    _legShare[lineIndex] = share;
                    if (tourPlace.ContainsKey((fromNode, toNode)))
                    {
                        // The glow flows from the stop nearer the depot toward the stop farther along the route,
                        // so it always points toward the objective, never back toward the depot.
                        float fromPosition = nodePosition[fromNode];
                        float toPosition = nodePosition[toNode];
                        _legOnTour[lineIndex] = true;
                        _legTourStart[lineIndex] = Mathf.Min(fromPosition, toPosition);
                        _legTourEnd[lineIndex] = Mathf.Max(fromPosition, toPosition);
                        _legTourDirection[lineIndex] = toPosition >= fromPosition ? 1 : -1;
                    }
                    else
                    {
                        // Off the route: the leg is shaded between the route positions of its two stops.
                        _legOnTour[lineIndex] = false;
                        _legTourStart[lineIndex] = nodePosition[fromNode];
                        _legTourEnd[lineIndex] = nodePosition[toNode];
                        _legTourDirection[lineIndex] = 1;
                    }
                    lineIndex++;
                    if (!legLine.enabled) continue;
                    SetRoadPositions(legLine, _legPaths[fromNode, toNode], LegLift);
                    // Same width and height for every line, so overlapping lines blend; the colour shows the trail.
                    legLine.startWidth = legLine.endWidth = LegWidth;
                }
            RefreshGlow();
            DrawAnts(round);
        }

        /// <summary>
        /// Draws every ant's route in one round, along the same road paths the van uses. These are the traces
        /// the ants left, so the trail colours and the ants can be compared.
        /// </summary>
        private void DrawAnts(int round)
        {
            if (round < 0) return;
            var tours = _record.AntTours != null && round < _record.AntTours.Count ? _record.AntTours[round] : null;
            int used = 0;
            _shownTour = new List<int>();
            if (tours != null && tours.Count > 0 && !_showAllAnts)
            {
                // One ant at a time: its own colour, and its visit order is labelled on the stops.
                int count = tours.Count;
                int index = ((_selectedAnt % count) + count) % count;
                var tour = tours[index];
                _shownTour = tour;
                if (_antLines.Count == 0) _antLines.Add(MakeAntLine());
                var line = _antLines[0];
                var points = new List<Vector2Int>();
                for (int step = 0; step + 1 < tour.Count; step++)
                {
                    var leg = _legPaths[tour[step], tour[step + 1]];
                    if (leg == null) continue;
                    points.AddRange(points.Count == 0 ? leg : leg.Skip(1));
                }
                // Same colour and opacity as every other ant.
                ApplyAntGradient(line);
                line.startWidth = line.endWidth = AntWidth;
                line.enabled = points.Count >= 2;
                if (line.enabled) SetRoadPositions(line, points, AntHeight);
                used = 1;
            }
            else if (tours != null)
            {
                foreach (var tour in tours)
                {
                    if (used >= _antLines.Count) _antLines.Add(MakeAntLine());
                    var line = _antLines[used++];
                    var points = new List<Vector2Int>();
                    for (int step = 0; step + 1 < tour.Count; step++)
                    {
                        var leg = _legPaths[tour[step], tour[step + 1]];
                        if (leg == null) continue;
                        points.AddRange(points.Count == 0 ? leg : leg.Skip(1));
                    }
                    line.enabled = points.Count >= 2;
                    if (line.enabled) SetRoadPositions(line, points, AntHeight);
                }
            }
            for (int index = used; index < _antLines.Count; index++) _antLines[index].enabled = false;
        }

        private LineRenderer MakeAntLine()
        {
            var line = MakeLine("Ant", 2);
            line.material = new Material(_tileHeatShader);
            line.startWidth = line.endWidth = AntWidth;
            ApplyAntGradient(line);
            return line;
        }

        /// <summary>Removes everything the view drew.</summary>
        private void Clear()
        {
            if (_root != null) Destroy(_root.gameObject);
            _root = null;
            _legLines.Clear();
            _pins.Clear();
            _antLines.Clear();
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
            // Same search the van uses (RoadNetwork.Path, with the turn penalty), so the drawn track is the van's route.
            int nodeCount = nodes.Count;
            var paths = new List<Vector2Int>[nodeCount, nodeCount];
            for (int fromNode = 0; fromNode < nodeCount; fromNode++)
                for (int toNode = 0; toNode < nodeCount; toNode++)
                {
                    if (fromNode == toNode) continue;
                    var path = _agent.Network.Path(nodes[fromNode], nodes[toNode]);
                    if (path.Count >= 2) paths[fromNode, toNode] = path;
                }
            return paths;
        }

        /// <summary>Gives an ant trace one colour that fades along the route, so the start reads stronger than the end.</summary>
        private void ApplyAntGradient(LineRenderer line)
        {
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(AntColour, 0f), new GradientColorKey(AntColour, 1f) },
                new[] { new GradientAlphaKey(AntColour.a, 0f), new GradientAlphaKey(AntColour.a * AntFadeToEnd, 1f) });
            line.colorGradient = gradient;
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
                text = "ACO view (V): no run yet. Press Space.";
            else
                text = $"ACO view (V)   round {_shownRound + 1} / {_record.Rounds.Count}   ants {_record.AntTours[_shownRound].Count}";
            GUI.Box(new Rect(Screen.width / 2f - 330, 8, 660, 30), text, style);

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
