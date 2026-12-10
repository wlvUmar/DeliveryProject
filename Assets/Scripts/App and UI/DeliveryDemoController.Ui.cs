using System.IO;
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
//
// This is the second half of a "partial class": the compiler joins it with DeliveryDemoController.cs,
// so the fields and methods of both files belong to one class.
//
// uGUI terms used below:
//   Canvas: the root object that every UI element sits under. Unity draws everything on it.
//   RectTransform: the position and size of a UI element, measured on its parent rectangle.
//     anchor (anchorMin/anchorMax): the point on the parent the element is attached to.
//       (0,0) is bottom left, (1,1) top right, (0.5,0.5) the centre.
//     pivot: the point on the element itself that sits at the anchor, on the same 0 to 1 scale.
//     anchoredPosition: the offset in pixels from the anchor to the pivot. Negative y moves down.
//     sizeDelta: the width and height in pixels (when both anchors are the same point).
//   Image: a coloured rectangle (used here as panel and button backgrounds). Text: a block of text.
public partial class DeliveryDemoController
{
    private Canvas _canvas;   // the root of the HUD; null until BuildUi has run
    private Font _font;       // Unity's built-in font, used for all text
    private readonly List<Text> _cameraButtonLabels = new List<Text>();   // one label per camera button, so the active one can be marked

    // Storage card (always on)
    private GameObject _storageObject;
    private readonly List<Image> _loadCells = new List<Image>();   // one small square per parcel slot in the van
    private Text _storageLoadText;
    private Text _storageWarehouseText;
    private Text _storageRunText;

    // Toggled panels
    private GameObject _controlsObject;
    private GameObject _vanPanelObject;
    private Text _vanText;
    private GameObject _assistantPanelObject;
    private RawImage _previewImage;
    private Text _categoryText;
    private Text[] _resultLabels;
    private RectTransform[] _resultBars;
    private Text _replyText;
    private Text _recogniseText;
    private InputField _questionField;
    private GameObject _helpObject;

    // Colours as (red, green, blue, alpha), each 0 to 1. Alpha is opacity: 0.82 lets a little of the city show through.
    private static readonly Color PanelColour = new Color(0.04f, 0.05f, 0.08f, 0.82f);
    private static readonly Color ButtonColour = new Color(0.14f, 0.17f, 0.22f, 0.95f);
    private static readonly Color DeliveryColour = new Color(0.25f, 0.6f, 1f);     // parcels for stops
    private static readonly Color ReturnColour = new Color(1f, 0.6f, 0.2f);       // parcels to put back in a warehouse
    private static readonly Color EmptyColour = new Color(0.22f, 0.24f, 0.28f);   // free space

    /// <summary>Builds the whole UI once, when the scene starts. Called from Start.</summary>
    private void BuildUi()
    {
        _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        // The EventSystem sends mouse clicks and key presses to the UI. Buttons do nothing without one.
        // InputSystemUIInputModule makes it read input through the new Input System package.
        if (FindObjectOfType<EventSystem>() == null)
        {
            var eventSystem = new GameObject("EventSystem");
            eventSystem.AddComponent<EventSystem>();
            eventSystem.AddComponent<InputSystemUIInputModule>();
        }

        // GraphicRaycaster finds which UI element is under the mouse, so clicks reach the right button.
        var canvasObject = new GameObject("Delivery UI", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        _canvas = canvasObject.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;   // drawn flat on top of the screen, not placed in the 3D world
        _canvas.sortingOrder = 100;                           // higher numbers draw over other canvases
        // CanvasScaler resizes the whole UI with the window. All sizes below are designed for a 1600 x 900 screen;
        // matchWidthOrHeight 0.5 means the scale follows width and height equally.
        var scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1600, 900);
        scaler.matchWidthOrHeight = 0.5f;
        Transform root = canvasObject.transform;

        // "/ for help" button, top right. Always on.
        // "() => ..." is a lambda: a small unnamed method that the button runs when it is clicked.
        MakeButton(root, "/ for help", new Vector2(1, 1), new Vector2(-12, -12), new Vector2(170, 34),
            () => _showHelp = !_showHelp);

        // "New random run" button, under the help button. Same as pressing N: new seeds for traffic and the van, then reload.
        MakeButton(root, "New random run (N)", new Vector2(1, 1), new Vector2(-12, -56), new Vector2(170, 34),
            () => RandomiseRun());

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
    /// <param name="root">The canvas transform that the card is placed under.</param>
    private void BuildStorageCard(Transform root)
    {
        _storageObject = MakePanel(root, "Storage card", new Vector2(0, 1), new Vector2(12, -12), new Vector2(380, 262));
        Transform card = _storageObject.transform;

        MakeText(card, "Storage title", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -10), new Vector2(356, 26), 20)
            .text = "Van storage";

        int capacity = _agent != null ? _agent.Capacity : 10;
        for (int slotIndex = 0; slotIndex < capacity; slotIndex++)
        {
            // Cells sit in a row, 34 pixels apart (30 wide plus a 4 pixel gap).
            var cell = MakePanel(card, "Load cell " + slotIndex, new Vector2(0, 1), new Vector2(12 + slotIndex * 34, -44), new Vector2(30, 22));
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

        int buttonSlot = 0;   // how many buttons are already in the row; each button sits 128 pixels further right
        if (_cameras != null)
        {
            for (int cameraIndex = 0; cameraIndex < _cameras.Cameras.Count; cameraIndex++)
            {
                // Copy the loop number into a new variable. The lambda below "captures" (keeps) this variable,
                // so each button remembers its own camera. Without the copy every button would share one value.
                int cameraToSelect = cameraIndex;
                var label = MakeButton(panel, "Camera " + cameraIndex, new Vector2(0, 1), new Vector2(12 + buttonSlot * 128, -12), new Vector2(122, 40),
                    () => { if (_cameras != null) _cameras.Select(cameraToSelect); });
                _cameraButtonLabels.Add(label);
                buttonSlot++;
            }
        }
        MakeButton(panel, "Restart run", new Vector2(0, 1), new Vector2(12 + buttonSlot * 128, -12), new Vector2(122, 40),
            () => StartRun());
        buttonSlot++;
        MakeButton(panel, "Day night", new Vector2(0, 1), new Vector2(12 + buttonSlot * 128, -12), new Vector2(122, 40),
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
        _assistantPanelObject = MakePanel(root, "Assistant panel", new Vector2(1, 1), new Vector2(-12, -60), new Vector2(560, 520));
        var assistantRoot = _assistantPanelObject.transform;
        var fieldObject = MakePanel(assistantRoot, "Question box", new Vector2(0, 1), new Vector2(12, -12), new Vector2(536, 36));
        _questionField = fieldObject.AddComponent<InputField>();
        var fieldText = MakeText(fieldObject.transform, "Question text", new Vector2(0, 0), new Vector2(0, 0), new Vector2(8, 0), new Vector2(520, 36), 18);
        fieldText.alignment = TextAnchor.MiddleLeft;
        _questionField.textComponent = fieldText;
        _questionField.text = _question;
        // Every time the text changes, copy it into _question.
        _questionField.onValueChanged.AddListener(value => _question = value);
        MakeButton(assistantRoot, "Ask chatbot",new Vector2(0, 1), new Vector2(12, -58), new Vector2(536, 36),
            // Ask sends the question and later calls "reply => _reply = reply" with Gemini's answer (a callback).
            () => _chatbot.Ask(_question, reply => _reply = reply));
        _replyText = MakeText(assistantRoot, "Reply", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -110), new Vector2(536, 120), 17);
        BuildRecognitionSection(assistantRoot);
    }

    /// <summary>Parcel recognition: load an image by path, or use the sample photo, then see the top five results.</summary>
    private void BuildRecognitionSection(Transform assistantRoot)
    {
        _recogniseText = MakeText(assistantRoot, "Recognition title", new Vector2(0, 1), new Vector2(0, 1), new Vector2(12, -240), new Vector2(536, 26), 18);
        _recogniseText.text = "Parcel recognition (MobileNetV2)";

        MakeButton(assistantRoot, "Next sample photo", new Vector2(0, 1), new Vector2(12, -272), new Vector2(536, 32), ShowNextSample);
        MakeButton(assistantRoot, "Use sample photo", new Vector2(0, 1), new Vector2(12, -312), new Vector2(262, 32),
            () => RunRecognition(_sampleParcel, "sample photo"));
        _categoryText = MakeText(assistantRoot, "Category", new Vector2(0, 1), new Vector2(0, 1), new Vector2(286, -312), new Vector2(262, 32), 16);

        // The picture being tested. Hidden until an image is loaded.
        var previewBack = MakePanel(assistantRoot, "Image background", new Vector2(0, 1), new Vector2(12, -356), new Vector2(200, 150));
        var previewObject = new GameObject("Image preview", typeof(RectTransform), typeof(RawImage));
        previewObject.transform.SetParent(previewBack.transform, false);
        var previewRect = (RectTransform)previewObject.transform;
        previewRect.anchorMin = Vector2.zero;
        previewRect.anchorMax = Vector2.one;
        previewRect.offsetMin = previewRect.offsetMax = Vector2.zero;
        _previewImage = previewObject.GetComponent<RawImage>();
        _previewImage.enabled = false;

        // Five result rows: name and percentage, then a bar whose length is the score.
        const float barWidth = 136f;
        _resultLabels = new Text[ResultRows];
        _resultBars = new RectTransform[ResultRows];
        for (int row = 0; row < ResultRows; row++)
        {
            float y = -356 - row * 30;
            _resultLabels[row] = MakeText(assistantRoot, $"Result {row + 1}", new Vector2(0, 1), new Vector2(0, 1), new Vector2(224, y), new Vector2(184, 26), 15);
            var track = MakePanel(assistantRoot, $"Bar track {row + 1}", new Vector2(0, 1), new Vector2(412, y - 6), new Vector2(barWidth, 14));
            var fill = MakePanel(track.transform, $"Bar fill {row + 1}", new Vector2(0, 0.5f), new Vector2(0, 0), new Vector2(0, 14));
            var fillRect = (RectTransform)fill.transform;
            fillRect.anchorMin = new Vector2(0, 0);
            fillRect.anchorMax = new Vector2(0, 1);
            fillRect.pivot = new Vector2(0, 0.5f);
            fillRect.anchoredPosition = Vector2.zero;
            fill.GetComponent<Image>().color = new Color(0.85f, 0.85f, 0.85f, 1f);
            _resultBars[row] = fillRect;
        }
    }

    private const int ResultRows = 5;
    private const float ResultBarWidth = 136f;

    private int _nextSampleIndex;   // which sample photo the next button press shows

    /// <summary>
    /// Shows the next photo in StreamingAssets/samples (sorted by name, wrapping round) and recognises it.
    /// No file dialog: a native dialog froze the game while it was open.
    /// </summary>
    private void ShowNextSample()
    {
        string folder = Path.Combine(Application.streamingAssetsPath, "samples");
        if (!Directory.Exists(folder)) { _categoryText.text = "No samples folder"; return; }
        string[] files = Directory.GetFiles(folder, "*.jpg");
        if (files.Length == 0) { _categoryText.text = "No sample photos"; return; }
        System.Array.Sort(files, System.StringComparer.Ordinal);
        string path = files[_nextSampleIndex % files.Length];
        _nextSampleIndex++;
        var image = new Texture2D(2, 2);
        if (!ImageConversion.LoadImage(image, File.ReadAllBytes(path))) { _categoryText.text = "Not an image file"; return; }
        RunRecognition(image, Path.GetFileName(path));
    }

    /// <summary>Classifies one image and shows it with the top five results.</summary>
    private void RunRecognition(Texture2D image, string sourceName)
    {
        if (image == null) { _categoryText.text = "No image"; return; }
        _recognizer.Classify(image, false);
        _previewImage.texture = image;
        _previewImage.enabled = true;

        var top = _recognizer.LastTop;
        for (int row = 0; row < ResultRows; row++)
        {
            if (row < top.Count)
            {
                _resultLabels[row].text = $"{top[row].label}  {top[row].score * 100f:F1}%";
                _resultBars[row].sizeDelta = new Vector2(top[row].score * ResultBarWidth, 0);
            }
            else
            {
                _resultLabels[row].text = "";
                _resultBars[row].sizeDelta = Vector2.zero;
            }
        }
        _categoryText.text = _recognizer.LastConfidence < 0.5f
            ? $"{_recognizer.LastCategory} (low confidence)"
            : _recognizer.LastCategory;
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
        // StringBuilder joins many pieces of text without making a new string each time.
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
    // "(string key, string description)[]" is an array of tuples: each element is a pair of two named strings.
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
        ("V", "ACO view: replays the last plan round by round (pheromone trail + best tour)"),
        ("P", "all stops (by job) and every tile where a stop may or may not be placed"),
        ("K", "dashcam picture: the van's camera, with the traffic light MobileNet confirmed"),
        ("", ""),
        ("CAMERAS", "keys 1-4, or the buttons in the Tab panel"),
        ("1", "Overview: the whole city from above"),
        ("2", "Free camera: W/A/S/D move, Z/X up and down, Q/E turn"),
        ("", "right-drag to look, mouse wheel forward and back, Shift faster, R reset, F follow the van"),
        ("3", "Van camera: sits behind the van and follows it"),
        ("4", "Walk: W/A/S/D walk, Shift run, mouse look, Q/E or Left/Right turn, Up/Down look"),
        ("", "Esc frees the mouse so you can click the buttons"),
    };

    /// <summary>Updates the HUD every frame and shows or hides the toggled panels. Called from LateUpdate.</summary>
    private void UpdateUi()
    {
        if (_canvas == null) return;

        _controlsObject.SetActive(_showControls);
        _vanPanelObject.SetActive(_showVanPanel);
        _assistantPanelObject.SetActive(_showAssistant);
        _helpObject.SetActive(false);   // the help text is drawn by the HUD (DeliveryDemoController.Hud.cs); this copy was a second panel
        // The storage card is the van's sidebar. It shows with the van panel (H), not all the time.
        if (_storageObject != null) _storageObject.SetActive(_showVanPanel);

        if (_agent != null) UpdateStorageCard();

        for (int cameraIndex = 0; cameraIndex < _cameraButtonLabels.Count; cameraIndex++)
        {
            string cameraName = _cameras.Cameras[cameraIndex] != null ? _cameras.Cameras[cameraIndex].name : "Camera " + cameraIndex;
            _cameraButtonLabels[cameraIndex].text = cameraIndex == _cameras.ActiveIndex ? "[" + cameraName + "]" : cameraName;
        }

        if (_showVanPanel && _agent != null)
        {
            // Skip the older lines so only the last 16 are shown.
            var lines = _agent.LogLines.Skip(Mathf.Max(0, _agent.LogLines.Count - 16));
            _vanText.text = "Delivery van\n" + string.Join("\n", lines) + "\n" + NotDeliveredText();
        }

        if (_showAssistant)
        {
            _replyText.text = "Reply: " + (_chatbot.IsBusy ? "..." : _reply);
        }
    }

    /// <summary>Fills the storage card from the van's current numbers.</summary>
    private void UpdateStorageCard()
    {
        // Colour the cells in order: first the deliveries (blue), then the returns (orange), the rest empty (grey).
        int deliveries = _agent.OnBoardDeliveries;
        int returns = _agent.OnBoardReturns;
        for (int cellIndex = 0; cellIndex < _loadCells.Count; cellIndex++)
        {
            Color colour = EmptyColour;
            if (cellIndex < deliveries) colour = DeliveryColour;
            else if (cellIndex < deliveries + returns) colour = ReturnColour;
            _loadCells[cellIndex].color = colour;
        }
        _storageLoadText.text = $"Load {_agent.Load} / {_agent.Capacity}    deliveries {deliveries}    returns {returns}";

        var warehouseLines = new List<string>();
        foreach (int warehouse in _agent.Warehouses)
        {
            warehouseLines.Add($"{PlaceName(warehouse)}: stock {_agent.StockOf(warehouse)}");
        }
        _storageWarehouseText.text = string.Join("\n", warehouseLines);

        string nextPlace = _agent.PendingSpots.Count > 0 ? PlaceName(_agent.PendingSpots[0]) : "none";
        _storageRunText.text =
            $"State {_agent.CurrentState}    delivered {_agent.DeliveriesCompleted}    collected {_agent.ParcelsCollected}\n" +
            $"Stops left {_agent.StopsRemaining}    next {nextPlace}    speed {_agent.SpeedKmh:F0} km/h";
    }

    /// <summary>Lists the stops the van could not reach, or an empty line when there are none.</summary>
    private string NotDeliveredText()
    {
        var stops = _agent.UnreachableStops;
        if (stops.Count == 0) return "";
        return "Not delivered (no route): " + string.Join(", ", stops.Select(stop => stop == 0 ? "depot" : $"stop {stop:00}"));
    }

    /// <summary>A short name for a spot: the depot, a warehouse number, or a stop number.</summary>
    private string PlaceName(int spot)
    {
        if (_agent != null && spot == _agent.StartSpot) return "Depot";
        if (_agent != null && _agent.Warehouses.Contains(spot)) return $"Warehouse {_agent.Warehouses.IndexOf(spot)}";
        return $"stop {spot:00}";
    }

    /// <summary>
    /// Unity calls LateUpdate once every frame, after every Update. The HUD is refreshed here so it shows
    /// the numbers after the van and the keys have been handled this frame.
    /// </summary>
    private void LateUpdate()
    {
        UpdateUi();
    }

    /// <summary>True while the user types in the question box, so the single-key shortcuts do not fire.</summary>
    private bool TypingInField()
    {
        // currentSelectedGameObject is the UI element that has keyboard focus (the one being typed in), or null.
        // A hidden assistant panel cannot take typing, so a field left focused must not block the keys.
        if (!_showAssistant) return false;
        var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
        return selected != null && selected.GetComponent<InputField>() != null;
    }

    /// <summary>Makes a dark rectangle (an Image) under 'parent'. Returns the new object.</summary>
    /// <param name="parent">The UI element to place it in.</param>
    /// <param name="objectName">The name shown in the Hierarchy.</param>
    /// <param name="anchor">The point on the parent it is attached to (0 to 1). Also used as its pivot.</param>
    /// <param name="position">Offset in pixels from that point.</param>
    /// <param name="size">Width and height in pixels.</param>
    private GameObject MakePanel(Transform parent, string objectName, Vector2 anchor, Vector2 position, Vector2 size)
    {
        var panelObject = new GameObject(objectName, typeof(RectTransform), typeof(Image));
        panelObject.transform.SetParent(parent, false);   // false: keep the local layout values, not the world position
        var rect = panelObject.GetComponent<RectTransform>();
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        panelObject.GetComponent<Image>().color = PanelColour;
        return panelObject;
    }

    /// <summary>Makes a white text block under 'parent'. Text wraps to the width and is cut off at the bottom. Returns the Text.</summary>
    /// <param name="parent">The UI element to place it in.</param>
    /// <param name="objectName">The name shown in the Hierarchy.</param>
    /// <param name="anchor">The point on the parent it is attached to (0 to 1).</param>
    /// <param name="pivot">The point on the text block that sits at the anchor (0 to 1).</param>
    /// <param name="position">Offset in pixels from the anchor.</param>
    /// <param name="size">Width and height in pixels.</param>
    /// <param name="fontSize">Text size in pixels.</param>
    private Text MakeText(Transform parent, string objectName, Vector2 anchor, Vector2 pivot, Vector2 position, Vector2 size, int fontSize)
    {
        var textObject = new GameObject(objectName, typeof(RectTransform), typeof(Text));
        textObject.transform.SetParent(parent, false);
        var rect = textObject.GetComponent<RectTransform>();
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = pivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        var text = textObject.GetComponent<Text>();
        text.font = _font;
        text.fontSize = fontSize;
        text.color = Color.white;
        text.alignment = TextAnchor.UpperLeft;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.supportRichText = true;   // allows tags such as <b> for bold inside the text
        return text;
    }

    /// <summary>Makes a clickable button with a centred label under 'parent'. Returns the label, so its text can be changed later.</summary>
    /// <param name="parent">The UI element to place it in.</param>
    /// <param name="label">The button text, also used as the object name.</param>
    /// <param name="anchor">The point on the parent it is attached to (0 to 1). Also used as its pivot.</param>
    /// <param name="position">Offset in pixels from that point.</param>
    /// <param name="size">Width and height in pixels.</param>
    /// <param name="onClick">The method to run when the button is clicked. UnityAction is a method with no inputs and no result.</param>
    private Text MakeButton(Transform parent, string label, Vector2 anchor, Vector2 position, Vector2 size, UnityEngine.Events.UnityAction onClick)
    {
        var buttonObject = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button));
        buttonObject.transform.SetParent(parent, false);
        var rect = buttonObject.GetComponent<RectTransform>();
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        buttonObject.GetComponent<Image>().color = ButtonColour;
        buttonObject.GetComponent<Button>().onClick.AddListener(onClick);

        var labelText = MakeText(buttonObject.transform, "Label", new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 0), size, 18);
        // Stretch the label over the whole button: anchors at both corners (0,0 and 1,1) and zero offsets
        // (offsetMin and offsetMax are the gaps from those corners).
        var textRect = labelText.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;
        labelText.alignment = TextAnchor.MiddleCenter;
        labelText.text = label;
        return labelText;
    }
}
}
