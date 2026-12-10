using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// The on-screen HUD, drawn with Unity's immediate-mode GUI (OnGUI). It does not use the UI canvas, so it shows
    /// even when the canvas does not draw. It has the buttons (help, new random run, start run), the van panel
    /// (deliveries, parcels, stops left, distance, time, seeds) and the help text. The keys are the same as before:
    /// / help, H van panel, J assistant, Tab camera buttons, Space start, N new random run.
    /// </summary>
    public partial class DeliveryDemoController
    {
        private GUIStyle _hudTitle;
        private GUIStyle _hudText;
        private GUIStyle _hudBox;

        // Unity stops the whole GUI pass when OnGUI throws, so the HUD vanishes
        // silently. This wrapper catches the error and logs it once per message.
        private string _lastHudError;
        private bool _hudDrawLogged;

        private void OnGUI()
        {
            try
            {
                DrawHud();
            }
            catch (System.Exception error)
            {
                if (error.Message != _lastHudError)
                {
                    _lastHudError = error.Message;
                    Debug.LogError($"[HUD] OnGUI failed: {error}");
                }
            }
        }

        private void DrawHud()
        {
            if (!enabled) return;
            if (!_hudDrawLogged)
            {
                // One line so we can tell whether OnGUI runs at all in this Play session.
                _hudDrawLogged = true;
                Debug.Log($"[HUD] OnGUI is drawing. Screen {Screen.width}x{Screen.height}.");
            }
            EnsureHudStyles();

            // Layout (one right-hand column, so nothing overlaps the uGUI controls on the top-left and top-right):
            //   top-right: the uGUI "/ for help" and "New random run" buttons (they sit above this column).
            //   right column: the speed readout (CarController), then the van panel (H) and help (/).
            // The van panel and help open under the column, on the right or the middle.
            float buttonWidth = 230f, buttonHeight = 34f, margin = 12f;
            float left = Screen.width - buttonWidth - margin;
            float columnTop = 58f;
            // The "Start run" button was removed: it overlapped the assistant panel. Space and the Tab panel's Restart run still start a run.

            // The van panel (H) is the uGUI card now (DeliveryDemoController.Ui), so it is not drawn here.

            // Help (/), in the middle of the screen, below the top bar.
            if (_showHelp) DrawHelp();
        }

        private void DrawVanPanel(float x, float y)
        {
            float width = 380f, height = 300f;
            GUI.Box(new Rect(x, y, width, height), GUIContent.none, _hudBox);
            float line = 22f;
            float row = y + 10f;
            GUI.Label(new Rect(x + 12, row, width - 24, 26), "Delivery van", _hudTitle); row += 30f;
            GUI.Label(new Rect(x + 12, row, width - 24, line), $"State: {_agent.CurrentState}   phase: {_agent.CurrentPhase}", _hudText); row += line;
            GUI.Label(new Rect(x + 12, row, width - 24, line), $"Deliveries completed: {_agent.DeliveriesCompleted}", _hudText); row += line;
            GUI.Label(new Rect(x + 12, row, width - 24, line), $"Parcels collected: {_agent.ParcelsCollected}   on board: {_agent.Load}/{_agent.Capacity}", _hudText); row += line;
            GUI.Label(new Rect(x + 12, row, width - 24, line), $"Stops left: {_agent.StopsRemaining}", _hudText); row += line;
            GUI.Label(new Rect(x + 12, row, width - 24, line), $"Distance: {_agent.TotalDistance:F0} m   time: {_agent.TotalTime:F1} s", _hudText); row += line;
            GUI.Label(new Rect(x + 12, row, width - 24, line), $"Replans: {_agent.Replans}   light stops: {_agent.SignalStops}", _hudText); row += line;
            GUI.Label(new Rect(x + 12, row, width - 24, line), $"Seeds: traffic {RunSeeds.Traffic?.ToString() ?? "default"}   van {RunSeeds.Van?.ToString() ?? "default"}", _hudText); row += line;
            GUI.Label(new Rect(x + 12, row, width - 24, line), "Press N for a new random run (new seeds, reloads the scene).", _hudText);
        }

        private void DrawHelp()
        {
            float width = 520f, height = 300f;
            float x = Mathf.Max(12f, (Screen.width - width) * 0.5f - 60f), y = 58f + 130f;
            GUI.Box(new Rect(x, y, width, height), GUIContent.none, _hudBox);
            float row = y + 12f;
            GUI.Label(new Rect(x + 14, row, width - 28, 26), "Keys", _hudTitle); row += 32f;
            string[] lines =
            {
                "/   show or hide this help",
                "Space   start a delivery run",
                "N   new random run: new seeds for traffic and the van, then reload",
                "H   show or hide the van panel (deliveries, distance, time, seeds)",
                "J   show or hide the assistant (Gemini chat, parcel recognition)",
                "Tab   show or hide the camera buttons",
                "1 to 4   cameras (overview, free, van, walker)",
                "B   close the road ahead of the van;  C   reopen all closed roads",
                "Mouse / Esc   walker camera look and cursor"
            };
            foreach (var line in lines)
            {
                GUI.Label(new Rect(x + 14, row, width - 28, 22), line, _hudText);
                row += 24f;
            }
        }

        private void EnsureHudStyles()
        {
            if (_hudText != null) return;
            _hudText = new GUIStyle(GUI.skin.label) { fontSize = 14, normal = { textColor = Color.white } };
            _hudTitle = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };
            _hudBox = new GUIStyle(GUI.skin.box);
        }
    }
}
