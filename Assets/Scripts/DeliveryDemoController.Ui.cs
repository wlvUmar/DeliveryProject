using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace DeliveryRouting
{
// The on-screen HUD, built with Unity's standard UI system (uGUI).
//
// Layout (1600 x 900 reference, scales with the window):
//   Always on:  storage card, top left (van load, warehouse stock, run numbers).
//               "/ for help" button, top right. Clicking it or pressing / opens the full help.
//   Toggled:    Tab  controls (camera buttons, Restart run, Day/Night)
//               H    van log (the van's last events, stops it could not reach)
//               J    assistant (Gemini question box and parcel recognition)
//               /    full help (every key and button)
// The panels read the same state as before and call the same methods.
public partial class DeliveryDemoController
{
    private Canvas _canvas;
    private Font _font;
    private readonly List<Text> _cameraButtonLabels = new List<Text>();

    // Storage card (always on)
    private GameObject _storageObject;
    private readonly List<Image> _loadCells = new List<Image>();
    private Text _storageLoadText;
    private Text _storageWarehouseText;
    private Text _storageRunText;

    // Toggled panels
    private GameObject _controlsObject;
    private GameObject _vanPanelObject;
    private Text _vanText;
    private GameObject _assistantPanelObject;
    private Text _replyText;
    private Text _recogniseText;
    private InputField _questionField;
    private GameObject _helpObject;

    private static readonly Color PanelColour = new Color(0.04f, 0.05f, 0.08f, 0.82f);
    private static readonly Color ButtonColour = new Color(0.14f, 0.17f, 0.22f, 0.95f);
    private static readonly Color DeliveryColour = new Color(0.25f, 0.6f, 1f);     // parcels for stops
    private static readonly Color ReturnColour = new Color(1f, 0.6f, 0.2f);       // parcels to put back in a warehouse
    private static readonly Color EmptyColour = new Color(0.22f, 0.24f, 0.28f);   // free space

    /// <summary>Builds the whole UI once, when the scene starts.</summary>
    private void BuildUi()
    {
        _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        if (FindObjectOfType<EventSystem>() == null)
        {
            var eventSystem = new GameObject("EventSystem");
            eventSystem.AddComponent<EventSystem>();
            eventSystem.AddComponent<InputSystemUIInputModule>();
        }

        var canvasObject = new GameObject("Delivery UI", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        _canvas = canvasObject.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = 100;
        var scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1600, 900);
        scaler.matchWidthOrHeight = 0.5f;
        Transform root = canvasObject.transform;

        // "/ for help" button, top right. Always on.
        MakeButton(root, "/ for help", new Vector2(1, 1), new Vector2(-12, -12), new Vector2(170, 34),
            () => _help = !_help);

        BuildStorageCard(root);
        BuildControls(root);
        BuildVanPanel(root);
        BuildAssistantPanel(root);
        BuildHelp(root);
    }

    /// <summary>
    /// The storage card, top left. Shows the van's load as one cell per parcel slot (blue = deliveries still to
    /// make, orange = returns to put back), the stock of each warehouse, and the run numbers.
    /// </summary>
    private void BuildStorageCard(Transform root)
    {
        _storageObject = MakePanel(root, "Storage card", new Vector2(0, 1), new Vector2(12, -12), new Vector2(380, 262));
        Transform card = _storageObject.transform;

        MakeText(card, "Storage title", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -10), new Vector2(356, 26), 20)
            .text = "Van storage";

        int capacity = _agent != null ? _agent.Capacity : 10;
        for (int i = 0; i < capacity; i++)
        {
            var cell = MakePanel(card, "Load cell " + i, new Vector2(0, 1), new Vector2(12 + i * 34, -44), new Vector2(30, 22));
            cell.GetComponent<RectTransform>().pivot = new Vector2(0, 1);
            _loadCells.Add(cell.GetComponent<Image>());
        }

        _storageLoadText = MakeText(card, "Storage load", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -72), new Vector2(356, 22), 17);
        _storageWarehouseText = MakeText(card, "Storage warehouses", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -98), new Vector2(356, 110), 16);
        _storageRunText = MakeText(card, "Storage run", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -212), new Vector2(356, 44), 16);
    }

    /// <summary>The control row, shown with Tab: one button per camera, then Restart run and Day/Night.</summary>
    private void BuildControls(Transform root)
    {
        _controlsObject = MakePanel(root, "Controls panel", new Vector2(0.5f, 1), new Vector2(0, -12), new Vector2(800, 110));
        Transform panel = _controlsObject.transform;

        int slot = 0;
        if (_cameras != null)
        {
            for (int i = 0; i < _cameras.Cameras.Count; i++)
            {
                int index = i;
                var label = MakeButton(panel, "Camera " + i, new Vector2(0, 1), new Vector2(12 + slot * 128, -12), new Vector2(122, 40),
                    () => { if (_cameras != null) _cameras.Select(index); });
                _cameraButtonLabels.Add(label);
                slot++;
            }
        }
        MakeButton(panel, "Restart run", new Vector2(0, 1), new Vector2(12 + slot * 128, -12), new Vector2(122, 40),
            () => StartRun());
        slot++;
        MakeButton(panel, "Day night", new Vector2(0, 1), new Vector2(12 + slot * 128, -12), new Vector2(122, 40),
            () => { if (_dayNight != null) _dayNight.Toggle(); });

        MakeText(panel, "Controls note", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -62), new Vector2(776, 36), 16)
            .text = "Tab closes this panel. Keys 1-4 also switch the camera.";
    }

    /// <summary>The van log, shown with H. Its last events, plus any stops the van could not reach.</summary>
    private void BuildVanPanel(Transform root)
    {
        _vanPanelObject = MakePanel(root, "Van panel", new Vector2(0, 1), new Vector2(12, -290), new Vector2(620, 440));
        _vanText = MakeText(_vanPanelObject.transform, "Van text", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -10), new Vector2(596, 420), 16);
    }

    /// <summary>The assistant, shown with J. Gemini question box and parcel recognition.</summary>
    private void BuildAssistantPanel(Transform root)
    {
        _assistantPanelObject = MakePanel(root, "Assistant panel", new Vector2(1, 1), new Vector2(-12, -60), new Vector2(560, 380));
        var assistantRoot = _assistantPanelObject.transform;
        var fieldObject = MakePanel(assistantRoot, "Question box", new Vector2(0, 1), new Vector2(12, -12), new Vector2(536, 36));
        _questionField = fieldObject.AddComponent<InputField>();
        var fieldText = MakeText(fieldObject.transform, "Question text", new Vector2(0, 0), new Vector2(0, 0), new Vector2(8, 0), new Vector2(520, 36), 18);
        fieldText.alignment = TextAnchor.MiddleLeft;
        _questionField.textComponent = fieldText;
        _questionField.text = _question;
        _questionField.onValueChanged.AddListener(value => _question = value);
        MakeButton(assistantRoot, "Ask Gemini", new Vector2(0, 1), new Vector2(12, -58), new Vector2(262, 36),
            () => _chatbot.Ask(_question, reply => _reply = reply));
        MakeButton(assistantRoot, "Recognise sample parcel", new Vector2(0, 1), new Vector2(286, -58), new Vector2(262, 36),
            RecogniseSample);
        _replyText = MakeText(assistantRoot, "Reply", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -110), new Vector2(536, 120), 17);
        _recogniseText = MakeText(assistantRoot, "Recognition", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -240), new Vector2(536, 120), 17);
    }

    /// <summary>The full help, shown with / (or the button top right). Every key and button is listed here.</summary>
    private void BuildHelp(Transform root)
    {
        // Opaque panel, so the HUD behind it does not show through the text.
        _helpObject = MakePanel(root, "Help overlay", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1000, 600));
        _helpObject.GetComponent<Image>().color = new Color(0.03f, 0.04f, 0.06f, 0.98f);
        Transform panel = _helpObject.transform;

        MakeText(panel, "Help title", new Vector2(0, 1), new Vector2(0, 1), new Vector2(20, -16), new Vector2(960, 34), 22)
            .text = "HELP   press / or click \"/ for help\" to close";

        // Two columns of the same line count: keys on the left, what they do on the right.
        var keys = new System.Text.StringBuilder();
        var descriptions = new System.Text.StringBuilder();
        foreach (var (key, description) in HelpRows)
        {
            keys.Append(key).Append('\n');
            descriptions.Append(description).Append('\n');
        }
        MakeText(panel, "Help keys", new Vector2(0, 1), new Vector2(0, 1), new Vector2(20, -64), new Vector2(170, 520), 16)
            .text = keys.ToString();
        MakeText(panel, "Help descriptions", new Vector2(0, 1), new Vector2(0, 1), new Vector2(200, -64), new Vector2(780, 520), 16)
            .text = descriptions.ToString();
    }

    /// <summary>
    /// Every key and button, one row each: the key (or section name) and what it does. A long description
    /// continues on the next row with an empty key, so the two columns stay in step.
    /// </summary>
    private static readonly (string key, string description)[] HelpRows =
    {
        ("PANELS", ""),
        ("Storage card", "always on: van load (blue = for stops, orange = returns), warehouse stock, run numbers"),
        ("Tab", "controls: camera buttons, Restart run, Day/Night"),
        ("H", "van log: the van's last events and stops it could not reach"),
        ("J", "assistant: Gemini question box and sample parcel recognition"),
        ("/", "this help (also the button top right)"),
        ("", ""),
        ("RUN", ""),
        ("SPACE", "restart the run with a new random start"),
        ("B", "close the road ahead of the van (refused if it would trap the van or cut off a stop)"),
        ("C", "reopen all closed roads"),
        ("T", "show or hide the route line"),
        ("G", "show or hide the road graph"),
        ("", ""),
        ("CAMERAS", "keys 1-4, or the buttons in the Tab panel"),
        ("1", "Overview: the whole city from above"),
        ("2", "Free camera: W/A/S/D move, Z/X up and down, Q/E turn"),
        ("", "right-drag to look, mouse wheel forward and back, Shift faster, R reset, F follow the van"),
        ("3", "Van camera: sits behind the van and follows it"),
        ("4", "Walk: W/A/S/D walk, Shift run, mouse look, Q/E or Left/Right turn, Up/Down look"),
        ("", "Esc frees the mouse so you can click the buttons"),
    };

    /// <summary>Updates the HUD every frame and shows or hides the toggled panels.</summary>
    private void UpdateUi()
    {
        if (_canvas == null) return;

        _controlsObject.SetActive(_controls);
        _vanPanelObject.SetActive(_vanPanel);
        _assistantPanelObject.SetActive(_assistantPanel);
        _helpObject.SetActive(_help);

        if (_agent != null) UpdateStorageCard();

        for (int i = 0; i < _cameraButtonLabels.Count; i++)
        {
            string name = _cameras.Cameras[i] != null ? _cameras.Cameras[i].name : "Camera " + i;
            _cameraButtonLabels[i].text = i == _cameras.ActiveIndex ? "[" + name + "]" : name;
        }

        if (_vanPanel && _agent != null)
        {
            var lines = _agent.LogLines.Skip(Mathf.Max(0, _agent.LogLines.Count - 16));
            _vanText.text = "Delivery van\n" + string.Join("\n", lines) + "\n" + NotDeliveredText();
        }

        if (_assistantPanel)
        {
            _replyText.text = "Reply: " + (_chatbot.IsBusy ? "..." : _reply);
            _recogniseText.text = "Recognition: " + _recogniseResult;
        }
    }

    /// <summary>Fills the storage card from the van's current numbers.</summary>
    private void UpdateStorageCard()
    {
        int deliveries = _agent.OnBoardDeliveries;
        int returns = _agent.OnBoardReturns;
        for (int i = 0; i < _loadCells.Count; i++)
        {
            Color colour = EmptyColour;
            if (i < deliveries) colour = DeliveryColour;
            else if (i < deliveries + returns) colour = ReturnColour;
            _loadCells[i].color = colour;
        }
        _storageLoadText.text = $"Load {_agent.Load} / {_agent.Capacity}    deliveries {deliveries}    returns {returns}";

        var warehouseLines = new List<string>();
        foreach (int w in _agent.Warehouses)
        {
            warehouseLines.Add($"{PlaceName(w)}: stock {_agent.StockOf(w)}");
        }
        _storageWarehouseText.text = string.Join("\n", warehouseLines);

        string next = _agent.PendingSpots.Count > 0 ? PlaceName(_agent.PendingSpots[0]) : "none";
        _storageRunText.text =
            $"State {_agent.CurrentState}    delivered {_agent.DeliveriesCompleted}    collected {_agent.ParcelsCollected}\n" +
            $"Stops left {_agent.StopsRemaining}    next {next}    speed {_agent.SpeedKmh:F0} km/h";
    }

    /// <summary>Lists the stops the van could not reach, or an empty line when there are none.</summary>
    private string NotDeliveredText()
    {
        var stops = _agent.UnreachableStops;
        if (stops.Count == 0) return "";
        return "Not delivered (no route): " + string.Join(", ", stops.Select(s => s == 0 ? "depot" : $"stop {s:00}"));
    }

    /// <summary>A short name for a spot: the depot, a warehouse number, or a stop number.</summary>
    private string PlaceName(int spot)
    {
        if (_agent != null && spot == _agent.StartSpot) return "Depot";
        if (_agent != null && _agent.Warehouses.Contains(spot)) return $"Warehouse {_agent.Warehouses.IndexOf(spot)}";
        return $"stop {spot:00}";
    }

    private void LateUpdate()
    {
        UpdateUi();
    }

    /// <summary>True while the user types in the question box, so the single-key shortcuts do not fire.</summary>
    private bool TypingInField()
    {
        var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
        return selected != null && selected.GetComponent<InputField>() != null;
    }

    private void RecogniseSample()
    {
        if (_sampleParcel == null)
        {
            _recogniseResult = "Add Assets/StreamingAssets/parcel_sample.jpg";
            return;
        }
        var (label, confidence) = _recognizer.Classify(_sampleParcel);
        _recogniseResult = $"{label} ({confidence:P0}) -> {_recognizer.LastCategory}";
    }

    private GameObject MakePanel(Transform parent, string name, Vector2 anchor, Vector2 pos, Vector2 size)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var rect = go.GetComponent<RectTransform>();
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = anchor;
        rect.anchoredPosition = pos;
        rect.sizeDelta = size;
        go.GetComponent<Image>().color = PanelColour;
        return go;
    }

    private Text MakeText(Transform parent, string name, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size, int fontSize)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        var rect = go.GetComponent<RectTransform>();
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = pivot;
        rect.anchoredPosition = pos;
        rect.sizeDelta = size;
        var text = go.GetComponent<Text>();
        text.font = _font;
        text.fontSize = fontSize;
        text.color = Color.white;
        text.alignment = TextAnchor.UpperLeft;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.supportRichText = true;
        return text;
    }

    private Text MakeButton(Transform parent, string label, Vector2 anchor, Vector2 pos, Vector2 size, UnityEngine.Events.UnityAction onClick)
    {
        var go = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        var rect = go.GetComponent<RectTransform>();
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = anchor;
        rect.anchoredPosition = pos;
        rect.sizeDelta = size;
        go.GetComponent<Image>().color = ButtonColour;
        go.GetComponent<Button>().onClick.AddListener(onClick);

        var text = MakeText(go.transform, "Label", new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 0), size, 18);
        var textRect = text.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;
        text.alignment = TextAnchor.MiddleCenter;
        text.text = label;
        return text;
    }
}
}
