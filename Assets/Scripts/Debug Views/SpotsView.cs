using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Debug view of all pickup and delivery points (P key).
    ///  - Every stop of this run gets a tall coloured beacon and a label with its number and job:
    ///    blue = depot, purple = warehouse, orange = delivery, green = pickup, grey = already served.
    ///  - A thin line joins each stop to the road tile the van parks on to serve it.
    ///  - Small green squares: every other sidewalk tile where the generator could place a stop
    ///    (it passes the rules in Docs\14). Small red squares: tiles that break a rule
    ///    (too close to traffic lights or at a crossing).
    /// </summary>
    [RequireComponent(typeof(DeliveryAgent))]
    public class SpotsView : MonoBehaviour
    {
        [Tooltip("Key that shows or hides all pickup and delivery points.")]
        public KeyCode ToggleKey = KeyCode.P;

        [Tooltip("Height of the beacons above the ground. Taller than the stop markers (3) so the colour shows above them.")]
        public float BeaconHeight = 5f;

        [Tooltip("Show the possible stop tiles (green) and the tiles the rules exclude (red).")]
        public bool ShowCandidates = true;

        // Beacon colours for each kind of stop, and the colours of the small candidate squares.
        public Color DepotColour = new Color(0.2f, 0.45f, 0.95f);
        public Color WarehouseColour = new Color(0.65f, 0.3f, 0.8f);
        public Color DeliveryColour = new Color(1f, 0.55f, 0.1f);
        public Color PickupColour = new Color(0.2f, 0.9f, 0.3f);
        public Color ServedColour = new Color(0.5f, 0.5f, 0.5f);
        public Color CandidateColour = new Color(0.3f, 1f, 0.4f);
        public Color RejectedColour = new Color(1f, 0.2f, 0.2f);

        // True while the view is shown.
        public bool Visible { get; private set; }

        private DeliveryAgent _agent;   // the van; gives the stops, their kinds and the road network
        private Transform _root;        // parent object of everything the view creates, so Clear removes it all at once
        private Shader _shader;         // unlit shader, so colours are not changed by scene lighting
        private readonly Dictionary<int, Renderer> _beacons = new Dictionary<int, Renderer>();   // stop number to its beacon
        private readonly HashSet<int> _served = new HashSet<int>();                               // stops already served this run

        /// <summary>Finds the van and an unlit shader.</summary>
        private void Awake()
        {
            _agent = GetComponent<DeliveryAgent>();
            _shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
        }

        /// <summary>Listens for served stops and new plans while this component is enabled.</summary>
        private void OnEnable()
        {
            _agent.OnStopReached += MarkServed;
            _agent.OnPlanned += Refresh;
        }

        private void OnDisable()
        {
            _agent.OnStopReached -= MarkServed;
            _agent.OnPlanned -= Refresh;
        }

        /// <summary>Shows or hides the view when P is pressed.</summary>
        private void Update()
        {
            if (!GameKeys.Down(ToggleKey)) return;
            Visible = !Visible;
            if (Visible) Build();
            else Clear();
        }

        /// <summary>Called when the van serves a stop: remembers it and turns its beacon grey.</summary>
        private void MarkServed(int spot)
        {
            _served.Add(spot);
            if (_beacons.TryGetValue(spot, out var beaconRenderer)) SetColour(beaconRenderer.material, ServedColour);
        }

        // Kinds are chosen when a run starts, so rebuild after each plan while the view is open.
        private void Refresh()
        {
            if (_agent.Replans == 0) _served.Clear();   // a new run, not a replan
            if (Visible) Build();
        }

        /// <summary>
        /// Creates the candidate squares, one beacon per stop and a line from each stop to its parking tile.
        /// </summary>
        private void Build()
        {
            Clear();
            var layout = _agent.Network != null ? _agent.Network.Layout : null;
            if (layout == null) return;
            _root = new GameObject("Spots view").transform;
            float tileSize = layout.Tile;   // size of one grid tile in world units; everything is scaled by it

            if (ShowCandidates)
            {
                var candidateMaterial = MakeMaterial(CandidateColour);
                var rejectedMaterial = MakeMaterial(RejectedColour);
                foreach (var spotTile in layout.SpotCandidates) MakeSquare(layout.WorldOf(spotTile), tileSize * 0.35f, candidateMaterial);
                foreach (var spotTile in layout.SpotRejected) MakeSquare(layout.WorldOf(spotTile), tileSize * 0.35f, rejectedMaterial);
            }

            for (int spot = 0; spot < layout.Spots.Count; spot++)
            {
                Vector3 spotPosition = layout.WorldOf(layout.Spots[spot]);
                var beacon = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                beacon.name = $"Spot {spot}";
                Destroy(beacon.GetComponent<Collider>());
                beacon.transform.SetParent(_root, false);
                beacon.transform.position = spotPosition + Vector3.up * (BeaconHeight / 2f);
                beacon.transform.localScale = new Vector3(0.15f, BeaconHeight / 2f, 0.15f) * tileSize;   // thin pillar, so it does not hide the cars
                var beaconRenderer = beacon.GetComponent<Renderer>();
                beaconRenderer.material = MakeMaterial(ColourOf(spot));
                beaconRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _beacons[spot] = beaconRenderer;

                // Line from the stop to the road tile the van parks on.
                if (_agent.Network.TryEntryTile(spot, out var entryTile))
                {
                    var lineObject = new GameObject($"Spot {spot} entry");
                    lineObject.transform.SetParent(_root, false);
                    var line = lineObject.AddComponent<LineRenderer>();
                    line.positionCount = 2;
                    line.SetPosition(0, spotPosition + Vector3.up * 0.2f);
                    line.SetPosition(1, layout.WorldOf(entryTile) + Vector3.up * 0.2f);
                    line.startWidth = line.endWidth = 0.06f * tileSize;
                    line.material = beaconRenderer.material;
                }
            }
        }

        /// <summary>Beacon colour for a stop: grey if served, otherwise by its kind.</summary>
        private Color ColourOf(int spot)
        {
            if (_served.Contains(spot)) return ServedColour;
            if (spot == _agent.StartSpot || spot == 0) return DepotColour;
            switch (_agent.KindName(spot))
            {
                case "warehouse": return WarehouseColour;
                case "pickup": return PickupColour;
                case "delivery": return DeliveryColour;
                default: return _agent.IsWarehouse(spot) ? WarehouseColour : DeliveryColour;
            }
        }

        /// <summary>Text above a beacon, for example "S03 delivery" or "W2 warehouse (5)" (5 = parcels in stock).</summary>
        private string LabelOf(int spot)
        {
            if (spot == 0) return "Depot";
            if (_agent.IsWarehouse(spot)) return $"W{spot} warehouse ({_agent.StockOf(spot)})";
            string kind = _agent.KindName(spot);
            string state = _served.Contains(spot) ? " done" : "";
            return $"S{spot:00} {(kind.Length > 0 ? kind : "stop")}{state}";
        }

        /// <summary>Lays a flat coloured square on the ground at the given position.</summary>
        private void MakeSquare(Vector3 position, float size, Material material)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(quad.GetComponent<Collider>());
            quad.transform.SetParent(_root, false);
            quad.transform.position = position + Vector3.up * 0.08f;
            quad.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            quad.transform.localScale = new Vector3(size, size, 1f);
            var quadRenderer = quad.GetComponent<Renderer>();
            quadRenderer.sharedMaterial = material;
            quadRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        /// <summary>New unlit material in the given colour.</summary>
        private Material MakeMaterial(Color colour)
        {
            var material = new Material(_shader);
            SetColour(material, colour);
            return material;
        }

        /// <summary>Sets a material's colour. URP shaders use _BaseColor, so that is set too.</summary>
        private static void SetColour(Material material, Color colour)
        {
            material.color = colour;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", colour);
        }

        /// <summary>Removes everything the view drew.</summary>
        private void Clear()
        {
            if (_root != null) Destroy(_root.gameObject);
            _root = null;
            _beacons.Clear();
        }

        /// <summary>Draws the labels above the beacons and a legend.</summary>
        private void OnGUI()
        {
            if (!Visible) return;
            var layout = _agent.Network != null ? _agent.Network.Layout : null;
            if (layout == null) return;

            var boxStyle = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.UpperLeft, fontSize = 14, wordWrap = true };
            GUI.Box(new Rect(Screen.width - 430, Screen.height - 96, 420, 86),
                "Stops (P)   blue depot · purple warehouse · orange delivery · green pickup · grey done\n" +
                $"Small squares: green = {layout.SpotCandidates.Count} tiles where a stop may go, " +
                $"red = {layout.SpotRejected.Count} tiles the rules exclude (near lights or at a crossing).", boxStyle);

            Camera viewCamera = null;
            foreach (var candidate in Camera.allCameras) if (candidate.enabled) { viewCamera = candidate; break; }
            if (Camera.main != null && Camera.main.enabled) viewCamera = Camera.main;
            if (viewCamera == null) return;

            var labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold };
            labelStyle.normal.textColor = Color.white;
            for (int spot = 0; spot < layout.Spots.Count; spot++)
            {
                Vector3 screenPoint = viewCamera.WorldToScreenPoint(layout.WorldOf(layout.Spots[spot]) + Vector3.up * (BeaconHeight + 0.3f));
                if (screenPoint.z <= 0) continue;
                GUI.Label(new Rect(screenPoint.x - 40, Screen.height - screenPoint.y - 20, 200, 22), LabelOf(spot), labelStyle);
            }
        }
    }
}
