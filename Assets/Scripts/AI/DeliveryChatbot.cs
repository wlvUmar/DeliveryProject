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
    /// Chatbot for the delivery app, based on the workshops "Unity Gemini API Example" and
    /// "Combining Gemini and the Weather API". Sends questions to Google Gemini over REST, grounded by:
    ///  - the keyword knowledge base (KnowledgeDatabase, workshop section 8),
    ///  - live van state from the simulation (stops left, load, next stop),
    ///  - live weather from Open-Meteo (no API key needed),
    ///  - learned user preferences (stored locally and fed back into the prompt).
    /// The API key is read at runtime from StreamingAssets/gemini_api_key.txt (never hard-coded).
    /// Terms used below:
    ///  - Prompt: the full text sent to Gemini. It holds our facts first, then the user's question.
    ///  - RAG (Retrieval-Augmented Generation): look up matching facts (KnowledgeDatabase) and put them
    ///    in the prompt, so the model answers from our data instead of guessing.
    ///  - Coroutine: a Unity method (IEnumerator) that can pause with "yield return" and carry on in a later
    ///    frame. Used here so the game does not freeze while waiting for the internet.
    ///  - UnityWebRequest: Unity's class for sending HTTP requests (GET to read, POST to send data).
    ///  - REST: calling a web service by sending HTTP requests to a URL and reading a JSON reply.
    ///  - JSON: the text format of the request and reply, for example {"text":"hello"}.
    ///  - Open-Meteo: a free weather web service. It returns the current temperature and wind speed.
    /// </summary>
    public class DeliveryChatbot : MonoBehaviour
    {
        [Tooltip("Groq model id (OpenAI-style chat API, free tier). Change it if Groq's model list changes.")]
        public string Model = "openai/gpt-oss-20b";

        [Tooltip("Depot location for weather lookups.")]
        public float Latitude = 52.59f;
        public float Longitude = -2.13f;   // depot longitude, used with Latitude for the weather

        // The last answer (or error message) shown to the user.
        public string LastReply { get; private set; } = "";
        // True while a question is being answered. A new question is refused until it is false again.
        public bool IsBusy { get; private set; }

        // PlayerPrefs key under which the learned preferences are saved between runs.
        private const string PrefsKey = "DeliveryChatbot.Preferences";
        // Learned preferences, for example "evening deliveries". Added to every prompt.
        private readonly List<string> _preferences = new List<string>();

        /// <summary>
        /// Returns live facts about the simulation (van state, stops left, last recognition).
        /// Set by the demo controller. Added to the knowledge in every prompt, the same way the
        /// weather workshop adds "It is currently raining." to the knowledge.
        /// </summary>
        public Func<string> LiveStatus;

        /// <summary>Loads the saved preferences when the object is created.</summary>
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

        /// <summary>
        /// Coroutine that answers one question: learns a preference, gets the weather if asked,
        /// builds the prompt, sends it to Gemini and reads the reply. Started by Ask.
        /// </summary>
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
                yield return FetchWeather(weatherText => weather = weatherText);
            }

            string apiKey = ReadApiKey();
            if (string.IsNullOrEmpty(apiKey))
            {
                LastReply = "No Groq API key found. Save it in the keyring (service 6cs014, account groq).";
                Finish(onReply);
                yield break;
            }

            string prompt = BuildPrompt(question, weather);
            // Request body in the OpenAI chat format that Groq uses. The prompt is escaped so quotes and new lines are safe.
            string body = "{\"model\":" + JsonString(Model) + ",\"messages\":[{\"role\":\"user\",\"content\":" + JsonString(prompt) + "}]}";
            string url = "https://api.groq.com/openai/v1/chat/completions";

            using (var request = new UnityWebRequest(url, "POST"))
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.SetRequestHeader("Authorization", "Bearer " + apiKey);
                request.timeout = 30;

                yield return request.SendWebRequest();   // pause here until the reply arrives or times out

                if (request.result != UnityWebRequest.Result.Success)
                {
                    string detail = ErrorMessage(request.downloadHandler.text) ?? request.error;
                    LastReply = $"Sorry, the AI request failed ({request.responseCode}): {detail}";
                }
                else
                {
                    LastReply = ParseGroqReply(request.downloadHandler.text);
                }
            }

            Finish(onReply);
        }

        /// <summary>Marks the chatbot as free again, logs the reply and passes it to the caller.</summary>
        private void Finish(Action<string> onReply)
        {
            IsBusy = false;
            Debug.Log($"[Chatbot] {LastReply}");
            onReply?.Invoke(LastReply);
        }

        /// <summary>
        /// Coroutine that asks Open-Meteo for the current weather at the depot.
        /// Calls done with one sentence about the weather, or null if the request failed.
        /// </summary>
        private IEnumerator FetchWeather(Action<string> done)
        {
            // InvariantCulture keeps the decimal point a dot on every PC (no "52,59").
            string latitude = Latitude.ToString(CultureInfo.InvariantCulture);
            string longitude = Longitude.ToString(CultureInfo.InvariantCulture);
            string url = $"https://api.open-meteo.com/v1/forecast?latitude={latitude}&longitude={longitude}&current_weather=true";
            using (var request = UnityWebRequest.Get(url))
            {
                request.timeout = 15;
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    done?.Invoke(null);
                    yield break;
                }
                done?.Invoke(ParseWeather(request.downloadHandler.text));
            }
        }

        /// <summary>
        /// Builds the prompt as in the workshop (section 9): the custom knowledge first, then the question.
        /// The knowledge is: matching knowledge-base entries, live van state, weather if asked, and
        /// learned preferences.
        /// </summary>
        private string BuildPrompt(string question, string weather)
        {
            // Get custom knowledge.
            string customKnowledge = KnowledgeDatabase.RetrieveRelevantInfo(question);
            string liveStatus = LiveStatus != null ? LiveStatus() : null;
            if (!string.IsNullOrEmpty(liveStatus)) customKnowledge += "\nLive delivery status: " + liveStatus;
            if (!string.IsNullOrEmpty(weather)) customKnowledge += "\n" + weather;
            if (_preferences.Count > 0)
                customKnowledge += "\nKnown user preferences: " + string.Join("; ", _preferences) + ". Respect them.";

            Debug.Log($"[Chatbot] Knowledge sent with the question:\n{customKnowledge.Trim()}");

            return "You are a helpful assistant for a delivery courier app. Answer briefly, using only this knowledge. " +
                   "If the knowledge does not cover the question, say so. Here is some knowledge:" +
                   $"\n{customKnowledge.Trim()}\n. Answer this question: {question}";
        }

        // ----- preferences -----

        /// <summary>
        /// If the question contains "I prefer ...", stores the rest of the sentence as a preference and saves it.
        /// </summary>
        private void LearnPreference(string question)
        {
            string lowerQuestion = question.ToLowerInvariant();
            int phraseStart = lowerQuestion.IndexOf("i prefer ", StringComparison.Ordinal);
            if (phraseStart < 0) return;
            // One line only, so the newline-separated PlayerPrefs string stays valid.
            string preference = question.Substring(phraseStart + 9).Replace('\n', ' ').Replace('\r', ' ').Trim().TrimEnd('.', '!');
            if (preference.Length == 0 || _preferences.Contains(preference)) return;
            _preferences.Add(preference);
            SavePreferences();
            Debug.Log($"[Chatbot] Learned preference: {preference}");
        }

        /// <summary>Saves the preferences in PlayerPrefs (Unity's small local settings store), one per line.</summary>
        private void SavePreferences()
        {
            try { PlayerPrefs.SetString(PrefsKey, string.Join("\n", _preferences)); PlayerPrefs.Save(); }
            catch (Exception exception) { Debug.LogWarning($"Could not save preferences: {exception.Message}"); }
        }

        /// <summary>Reads the saved preferences from PlayerPrefs.</summary>
        private void LoadPreferences()
        {
            try
            {
                string savedText = PlayerPrefs.GetString(PrefsKey, "");
                if (!string.IsNullOrEmpty(savedText)) _preferences.AddRange(savedText.Split('\n'));
            }
            catch (Exception exception) { Debug.LogWarning($"Could not load preferences: {exception.Message}"); }
        }

        // ----- helpers -----

        /// <summary>
        /// Reads the Groq API key from the desktop keyring (secret-tool, service 6cs014, account groq).
        /// The key is never stored in the project. Returns null if the keyring has no key.
        /// </summary>
        private static string ReadApiKey()
        {
            // First choice: the GROQ_API_KEY environment variable (set before Unity starts).
            string fromEnvironment = Environment.GetEnvironmentVariable("GROQ_API_KEY");
            if (!string.IsNullOrEmpty(fromEnvironment)) return fromEnvironment.Trim();

            try
            {
                var startInfo = new System.Diagnostics.ProcessStartInfo("secret-tool", "lookup service 6cs014 account groq")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var process = System.Diagnostics.Process.Start(startInfo))
                {
                    string key = process.StandardOutput.ReadToEnd().Trim();
                    process.WaitForExit(5000);
                    return string.IsNullOrEmpty(key) ? null : key;
                }
            }
            catch (Exception exception)
            {
                // Log the problem only, never the key itself.
                Debug.LogWarning($"Could not read the API key from the keyring: {exception.Message}");
                return null;
            }
        }

        /// <summary>
        /// Reads choices[0].message.content from a Groq (OpenAI-style) reply. Handles errors and empty replies.
        /// </summary>
        private static string ParseGroqReply(string json)
        {
            try
            {
                GroqReply reply = JsonUtility.FromJson<GroqReply>(json);
                if (reply == null || reply.choices == null || reply.choices.Length == 0 ||
                    reply.choices[0].message == null || string.IsNullOrEmpty(reply.choices[0].message.content))
                    return "The AI returned no text. Try another question.";
                return reply.choices[0].message.content.Trim();
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"Could not read the AI reply: {exception.Message}");
                return "The AI reply could not be read.";
            }
        }

        [Serializable] public class GroqReply { public GroqChoice[] choices; }
        [Serializable] public class GroqChoice { public GroqMessage message; }
        [Serializable] public class GroqMessage { public string content; }

        /// <summary>
        /// Reads candidates[0].content.parts[] and joins the text. Handles blocked and empty replies.
        /// A candidate is one possible answer from Gemini. We use the first one.
        /// </summary>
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

                GeminiCandidate firstCandidate = reply.candidates[0];
                string text = JoinParts(firstCandidate.content);
                if (text.Length > 0) return text;
                return $"Sorry, no answer was given (finish reason: {firstCandidate.finishReason}).";
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"Could not read the AI reply: {exception.Message}");
                return "Sorry, I could not read the reply.";
            }
        }

        /// <summary>Joins the text of every answer part into one string. Thinking parts are left out.</summary>
        private static string JoinParts(GeminiContent content)
        {
            var text = new StringBuilder();
            if (content == null || content.parts == null) return "";
            foreach (GeminiPart part in content.parts)
            {
                // Skip internal "thinking" parts, keep the answer text.
                if (part != null && !part.thought && part.text != null) text.Append(part.text);
            }
            return text.ToString().Trim();
        }

        /// <summary>Returns the error text from a Gemini error body, or null if there is none.</summary>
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

        /// <summary>Reads temperature and windspeed from Open-Meteo "current_weather" and returns one sentence.</summary>
        private static string ParseWeather(string json)
        {
            try
            {
                OpenMeteoReply reply = JsonUtility.FromJson<OpenMeteoReply>(json);
                if (reply == null || reply.current_weather == null) return null;
                CurrentWeather currentWeather = reply.current_weather;
                string temperature = currentWeather.temperature.ToString(CultureInfo.InvariantCulture);
                string windSpeed = currentWeather.windspeed.ToString(CultureInfo.InvariantCulture);
                return $"Current weather at depot: {temperature} °C, wind {windSpeed} km/h.";
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// JSON escaping: wraps the text in quotes and puts a backslash before characters that would break
        /// the JSON (quotes, backslashes, new lines, tabs and other control characters).
        /// </summary>
        private static string JsonString(string value)
        {
            var escaped = new StringBuilder("\"");
            foreach (char character in value)
            {
                switch (character)
                {
                    case '"': escaped.Append("\\\""); break;
                    case '\\': escaped.Append("\\\\"); break;
                    case '\n': escaped.Append("\\n"); break;
                    case '\r': escaped.Append("\\r"); break;
                    case '\t': escaped.Append("\\t"); break;
                    default:
                        if (character < ' ') escaped.Append("\\u").Append(((int)character).ToString("x4"));
                        else escaped.Append(character);
                        break;
                }
            }
            return escaped.Append('"').ToString();
        }

        // ----- JSON shapes (JsonUtility reads only the fields listed here) -----
        // Each class below mirrors one object in the JSON reply. The field names must match the JSON keys exactly.

        /// <summary>Top level of a Gemini reply: the answers, and feedback if the prompt was blocked.</summary>
        [Serializable]
        public class GeminiReply
        {
            public GeminiCandidate[] candidates;
            public GeminiPromptFeedback promptFeedback;
        }

        /// <summary>One possible answer, and why the model stopped writing (finishReason).</summary>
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

        /// <summary>A piece of an answer. thought is true for the model's internal thinking, which is not shown.</summary>
        [Serializable]
        public class GeminiPart
        {
            public string text;
            public bool thought;
        }

        /// <summary>Why Gemini refused the prompt, if it did (blockReason).</summary>
        [Serializable]
        public class GeminiPromptFeedback
        {
            public string blockReason;
        }

        /// <summary>Body Gemini sends when a request fails, holding the error message.</summary>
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

        /// <summary>Top level of the Open-Meteo reply. Only current_weather is read.</summary>
        [Serializable]
        public class OpenMeteoReply
        {
            public CurrentWeather current_weather;
        }

        /// <summary>Current weather: temperature in degrees Celsius and wind speed in km/h.</summary>
        [Serializable]
        public class CurrentWeather
        {
            public float temperature;
            public float windspeed;
        }
    }
}
