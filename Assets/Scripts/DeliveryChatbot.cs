using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace DeliveryRouting
{
    /// <summary>
    /// Chatbot for the delivery app. Sends questions to Google Gemini over REST, grounded by:
    ///  - a local knowledge base (depot opening hours, delivery windows, FAQ),
    ///  - live weather from Open-Meteo (no API key needed),
    ///  - learned user preferences (stored locally and fed back into the prompt).
    /// The API key is read at runtime from StreamingAssets/gemini_api_key.txt (never hard-coded).
    /// </summary>
    public class DeliveryChatbot : MonoBehaviour
    {
        [Tooltip("Gemini model id. gemini-2.5-flash returned 404 (no longer available to new users). Check the current id in Google AI Studio if requests fail.")]
        public string Model = "gemini-3.8-flash";

        [Tooltip("Depot location for weather lookups.")]
        public float Latitude = 52.59f;
        public float Longitude = -2.13f;

        public string LastReply { get; private set; } = "";
        public bool IsBusy { get; private set; }

        private const string PrefsKey = "DeliveryChatbot.Preferences";
        private readonly List<string> _preferences = new List<string>();

        private static readonly string KnowledgeBase =
            "Depot hours: Mon-Fri 07:00-21:00, Sat 08:00-18:00, Sun closed.\n" +
            "Delivery windows: morning 08:00-12:00, afternoon 12:00-17:00, evening 17:00-20:00.\n" +
            "Average delivery stop time: 3 minutes. Typical route for 10 stops: about 15-20 minutes.\n" +
            "Parcels heavier than 20 kg need a second courier; the app flags them automatically.\n" +
            "If a road is closed the route is re-planned automatically with ant colony optimisation.\n" +
            "The courier can be contacted through the app's help panel.";

        private void Awake()
        {
            LoadPreferences();
        }

        /// <summary>Ask a question. The reply is stored in LastReply and passed to onReply.</summary>
        public void Ask(string question, Action<string> onReply = null)
        {
            if (IsBusy) { onReply?.Invoke("I'm still thinking about your last question."); return; }
            StartCoroutine(AskRoutine(question, onReply));
        }

        private IEnumerator AskRoutine(string question, Action<string> onReply)
        {
            IsBusy = true;

            // Learn a preference from phrases like "I prefer evening deliveries".
            LearnPreference(question);

            string weather = null;
            if (question.IndexOf("weather", StringComparison.OrdinalIgnoreCase) >= 0 ||
                question.IndexOf("rain", StringComparison.OrdinalIgnoreCase) >= 0 ||
                question.IndexOf("forecast", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                yield return FetchWeather(w => weather = w);
            }

            string apiKey = ReadApiKey();
            if (string.IsNullOrEmpty(apiKey))
            {
                LastReply = "No Gemini API key found. Add it to Assets/StreamingAssets/gemini_api_key.txt.";
                Finish(onReply);
                yield break;
            }

            string prompt = BuildPrompt(question, weather);
            string body = "{\"contents\":[{\"parts\":[{\"text\":" + JsonString(prompt) + "}]}]}";
            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{Model}:generateContent";

            using (var req = new UnityWebRequest(url, "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("x-goog-api-key", apiKey);
                req.timeout = 30;

                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    string detail = ErrorMessage(req.downloadHandler.text) ?? req.error;
                    LastReply = $"Sorry, the AI request failed ({req.responseCode}): {detail}";
                }
                else
                {
                    LastReply = ParseReply(req.downloadHandler.text);
                }
            }

            Finish(onReply);
        }

        private void Finish(Action<string> onReply)
        {
            IsBusy = false;
            Debug.Log($"[Chatbot] {LastReply}");
            onReply?.Invoke(LastReply);
        }

        private IEnumerator FetchWeather(Action<string> done)
        {
            // InvariantCulture keeps the decimal point a dot on every PC (no "52,59").
            string lat = Latitude.ToString(CultureInfo.InvariantCulture);
            string lon = Longitude.ToString(CultureInfo.InvariantCulture);
            string url = $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&current_weather=true";
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = 15;
                yield return req.SendWebRequest();
                if (req.result != UnityWebRequest.Result.Success)
                {
                    done?.Invoke(null);
                    yield break;
                }
                done?.Invoke(ParseWeather(req.downloadHandler.text));
            }
        }

        private string BuildPrompt(string question, string weather)
        {
            var sb = new StringBuilder();
            sb.AppendLine("You are the helpdesk chatbot for a delivery courier app. Answer briefly and only from the facts given.");
            sb.AppendLine("KNOWLEDGE BASE:");
            sb.AppendLine(KnowledgeBase);
            if (!string.IsNullOrEmpty(weather)) { sb.AppendLine("LIVE DATA:"); sb.AppendLine(weather); }
            if (_preferences.Count > 0)
            {
                sb.AppendLine("KNOWN USER PREFERENCES:");
                foreach (var p in _preferences) sb.AppendLine("- " + p);
            }
            sb.AppendLine("If the user prefers something, respect it. Suggest a sensible next step where useful.");
            sb.AppendLine("USER QUESTION: " + question);
            return sb.ToString();
        }

        // ----- preferences -----

        private void LearnPreference(string question)
        {
            string lower = question.ToLowerInvariant();
            int idx = lower.IndexOf("i prefer ", StringComparison.Ordinal);
            if (idx < 0) return;
            // One line only, so the newline-separated PlayerPrefs string stays valid.
            string pref = question.Substring(idx + 9).Replace('\n', ' ').Replace('\r', ' ').Trim().TrimEnd('.', '!');
            if (pref.Length == 0 || _preferences.Contains(pref)) return;
            _preferences.Add(pref);
            SavePreferences();
            Debug.Log($"[Chatbot] Learned preference: {pref}");
        }

        private void SavePreferences()
        {
            try { PlayerPrefs.SetString(PrefsKey, string.Join("\n", _preferences)); PlayerPrefs.Save(); }
            catch (Exception e) { Debug.LogWarning($"Could not save preferences: {e.Message}"); }
        }

        private void LoadPreferences()
        {
            try
            {
                string raw = PlayerPrefs.GetString(PrefsKey, "");
                if (!string.IsNullOrEmpty(raw)) _preferences.AddRange(raw.Split('\n'));
            }
            catch (Exception e) { Debug.LogWarning($"Could not load preferences: {e.Message}"); }
        }

        // ----- helpers -----

        private static string ReadApiKey()
        {
            string path = Path.Combine(Application.streamingAssetsPath, "gemini_api_key.txt");
            try
            {
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch (Exception e)
            {
                // Log the problem only, never the key itself.
                Debug.LogWarning($"Could not read the API key file: {e.Message}");
                return null;
            }
        }

        // Reads candidates[0].content.parts[] and joins the text. Handles blocked and empty replies.
        private static string ParseReply(string json)
        {
            try
            {
                GeminiReply reply = JsonUtility.FromJson<GeminiReply>(json);
                if (reply == null) return "Sorry, I could not read the reply.";

                if (reply.candidates == null || reply.candidates.Length == 0)
                {
                    string reason = reply.promptFeedback != null ? reply.promptFeedback.blockReason : "";
                    return string.IsNullOrEmpty(reason)
                        ? "Sorry, the AI sent an empty reply."
                        : $"Sorry, the question was blocked ({reason}). Try asking in a different way.";
                }

                GeminiCandidate first = reply.candidates[0];
                string text = JoinParts(first.content);
                if (text.Length > 0) return text;
                return $"Sorry, no answer was given (finish reason: {first.finishReason}).";
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Could not read the AI reply: {e.Message}");
                return "Sorry, I could not read the reply.";
            }
        }

        private static string JoinParts(GeminiContent content)
        {
            var sb = new StringBuilder();
            if (content == null || content.parts == null) return "";
            foreach (GeminiPart part in content.parts)
            {
                // Skip internal "thinking" parts, keep the answer text.
                if (part != null && !part.thought && part.text != null) sb.Append(part.text);
            }
            return sb.ToString().Trim();
        }

        // Returns the error text from a Gemini error body, or null if there is none.
        private static string ErrorMessage(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                GeminiErrorBody body = JsonUtility.FromJson<GeminiErrorBody>(json);
                return body != null && body.error != null ? body.error.message : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Reads temperature and windspeed from Open-Meteo "current_weather".
        private static string ParseWeather(string json)
        {
            try
            {
                OpenMeteoReply reply = JsonUtility.FromJson<OpenMeteoReply>(json);
                if (reply == null || reply.current_weather == null) return null;
                CurrentWeather now = reply.current_weather;
                string temp = now.temperature.ToString(CultureInfo.InvariantCulture);
                string wind = now.windspeed.ToString(CultureInfo.InvariantCulture);
                return $"Current weather at depot: {temp} °C, wind {wind} km/h.";
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string JsonString(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        // ----- JSON shapes (JsonUtility reads only the fields listed here) -----

        [Serializable]
        public class GeminiReply
        {
            public GeminiCandidate[] candidates;
            public GeminiPromptFeedback promptFeedback;
        }

        [Serializable]
        public class GeminiCandidate
        {
            public GeminiContent content;
            public string finishReason;
        }

        [Serializable]
        public class GeminiContent
        {
            public GeminiPart[] parts;
        }

        [Serializable]
        public class GeminiPart
        {
            public string text;
            public bool thought;
        }

        [Serializable]
        public class GeminiPromptFeedback
        {
            public string blockReason;
        }

        [Serializable]
        public class GeminiErrorBody
        {
            public GeminiError error;
        }

        [Serializable]
        public class GeminiError
        {
            public string message;
        }

        [Serializable]
        public class OpenMeteoReply
        {
            public CurrentWeather current_weather;
        }

        [Serializable]
        public class CurrentWeather
        {
            public float temperature;
            public float windspeed;
        }
    }
}
