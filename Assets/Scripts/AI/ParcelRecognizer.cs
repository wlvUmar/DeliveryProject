using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using Unity.InferenceEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// On-device image recognition with MobileNetV2 (ONNX) through Unity's Inference Engine.
    /// Follows the workshop "Unity MobileNet Example": the model is wrapped in a graph that
    /// normalises the RGB input, the photo is centre-cropped and resized to 224 x 224, and the
    /// top 3 predictions are printed to the Console.
    /// Additions for the delivery app (not in the workshop):
    ///  - a Softmax at the end of the graph, because mobilenetv2-7.onnx outputs raw scores,
    ///    not probabilities, so the confidences become real percentages;
    ///  - the top label is mapped to a parcel category the delivery app understands.
    /// Terms used below:
    ///  - ImageNet: a large photo data set with 1000 object classes. MobileNetV2 was trained on it,
    ///    so it can only answer with one of those 1000 labels (listed in imagenet_classes.txt).
    ///  - Tensor: a block of numbers with a shape. Here the image is 1 x 3 x 224 x 224
    ///    (1 image, 3 colour channels, 224 x 224 pixels).
    ///  - Worker: the Inference Engine object that runs the model on a tensor and gives back the output.
    ///  - Softmax: turns a list of raw scores into probabilities between 0 and 1 that add up to 1.
    ///  - Top-3: the three classes with the highest probability, best first.
    /// </summary>
    public class ParcelRecognizer : MonoBehaviour
    {
        [Tooltip("mobilenetv2-7.onnx imported as a Model Asset.")]
        public ModelAsset ModelAsset;

        [Tooltip("Input size expected by MobileNetV2.")]
        public int InputSize = 224;

        [Tooltip("How many predictions to print (the workshop prints 3).")]
        public int TopCount = 5;

        // ImageNet label of the best prediction for the last image, for example "carton".
        public string LastLabel { get; private set; } = "";
        // Parcel category made from LastLabel by MapToParcelCategory.
        public string LastCategory { get; private set; } = "";
        // Probability (0..1) of LastLabel.
        public float LastConfidence { get; private set; }

        /// <summary>One line with the top predictions, for the UI and the chatbot.</summary>
        public string LastSummary { get; private set; } = "";

        // The top results for the last image, highest first: label and score (0..1).
        public IReadOnlyList<(string label, float score)> LastTop { get; private set; } = new List<(string, float)>();

        // The 224 x 224 crop the network actually saw for the last image (for the assistant panel).
        public Texture2D LastInput { get; private set; }

        private Worker _worker;          // runs the compiled model; null until EnsureLoaded
        private Tensor<float> _input;    // the image as numbers, reused for every call
        private string[] _labels;        // the 1000 ImageNet class names, in model output order
        private float[] _lastScores;     // probability of every class for the last image

        // Used to normalise the input RGB values (ImageNet mean and std), as in the workshop.
        // Normalising means: value = (pixel - mean) / std for each colour channel.
        // MobileNetV2 was trained on images prepared this way, so new images must match.
        private Tensor<float> _rgbScale;   // 1 / std for red, green, blue
        private Tensor<float> _rgbShift;   // mean for red, green, blue

        /// <summary>Loads the model once, on first use, so ModelAsset can be assigned after AddComponent.</summary>
        private bool EnsureLoaded()
        {
            if (_worker != null) return true;
            if (ModelAsset == null)
            {
                Debug.LogError("[Recognizer] No MobileNet model assigned.");
                return false;
            }
            _labels = LoadLabels();
            if (_labels == null)
            {
                Debug.LogError("[Recognizer] Missing Assets/StreamingAssets/imagenet_classes.txt.");
                return false;
            }

            _input = new Tensor<float>(new TensorShape(1, 3, InputSize, InputSize));
            _rgbScale = new Tensor<float>(new TensorShape(1, 3, 1, 1), new[] { 1 / 0.229f, 1 / 0.224f, 1 / 0.225f });
            _rgbShift = new Tensor<float>(new TensorShape(1, 3, 1, 1), new[] { 0.485f, 0.456f, 0.406f });

            // Workshop step: wrap the model in a graph that normalises the RGB input.
            var model = ModelLoader.Load(ModelAsset);
            var graph = new FunctionalGraph();
            var image = graph.AddInput(model, 0);
            var normalizedInput = (image - Functional.Constant(_rgbShift)) * Functional.Constant(_rgbScale);
            var scores = Functional.Forward(model, normalizedInput)[0];
            // Addition: Softmax turns the raw scores into probabilities (0..1).
            var probability = Functional.Softmax(scores);
            graph.AddOutput(probability, "probability");
            var fullModel = graph.Compile();

            // CPU instead of the workshop's GPUCompute: works on every PC, and one image is fast enough.
            _worker = new Worker(fullModel, BackendType.CPU);
            return true;
        }

        /// <summary>Frees the tensors and the worker. They use native memory that Unity does not clean up by itself.</summary>
        private void OnDestroy()
        {
            _input?.Dispose();
            _rgbScale?.Dispose();
            _rgbShift?.Dispose();
            _worker?.Dispose();
        }

        /// <summary>
        /// Classify a texture and return the top ImageNet label with confidence (0..1).
        /// log = false skips the Console lines (the dashcam calls this several times a second).
        /// </summary>
        public (string label, float confidence) Classify(Texture2D texture, bool log = true)
        {
            if (texture == null)
            {
                Debug.LogWarning("[Recognizer] No image to classify. Is parcel_sample.jpg in StreamingAssets?");
                return ("no image", 0f);
            }
            if (!EnsureLoaded()) return ("unavailable", 0f);

            // Workshop step: centre crop to a square, then resize to 224 x 224.
            // Centre crop: cut the largest square from the middle, so the image is not stretched.
            int size = Mathf.Min(texture.width, texture.height);
            int x = (texture.width - size) / 2;
            int y = (texture.height - size) / 2;
            var cropped = new Texture2D(size, size);
            cropped.SetPixels(texture.GetPixels(x, y, size, size));
            cropped.Apply();

            // Resize on the GPU: Blit draws the square into a 224 x 224 render texture, then ReadPixels copies it back.
            var renderTexture = RenderTexture.GetTemporary(InputSize, InputSize, 0);
            var previous = RenderTexture.active;
            Graphics.Blit(cropped, renderTexture);
            RenderTexture.active = renderTexture;
            var resized = new Texture2D(InputSize, InputSize, TextureFormat.RGB24, false);
            resized.ReadPixels(new Rect(0, 0, InputSize, InputSize), 0, 0);
            resized.Apply();
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(renderTexture);

            // Preprocess the image for input, then run the network.
            if (LastInput != null) Destroy(LastInput);
            LastInput = resized;
            TextureConverter.ToTensor(resized, _input);
            _worker.Schedule(_input);

            Destroy(cropped);
            Destroy(resized);

            using var output = (_worker.PeekOutput("probability") as Tensor<float>).ReadbackAndClone();
            float[] scores = output.DownloadToArray();   // one probability per ImageNet class
            if (scores.Length == 0) return ("no output", 0f);
            _lastScores = scores;

            // Workshop step: find the top scores, highest first.
            var topIndices = new List<int>();
            var topScores = new List<float>();
            for (int rank = 0; rank < TopCount; rank++)
            {
                float maxScore = float.MinValue;
                int maxIndex = -1;
                for (int classIndex = 0; classIndex < scores.Length; classIndex++)
                {
                    if (!topIndices.Contains(classIndex) && scores[classIndex] > maxScore)
                    {
                        maxScore = scores[classIndex];
                        maxIndex = classIndex;
                    }
                }
                if (maxIndex >= 0)
                {
                    topIndices.Add(maxIndex);
                    topScores.Add(maxScore);
                }
            }

            var summary = new List<string>();
            for (int rank = 0; rank < topIndices.Count; rank++)
            {
                int index = topIndices[rank];
                string label = LabelFor(index);
                int confidence = Mathf.FloorToInt(topScores[rank] * 100f + 0.5f);
                if (log) Debug.Log($"[Recognizer] Prediction {rank + 1}: {label} ({index}) - {confidence}%");
                summary.Add($"{label} {confidence}%");
            }

            var top = new List<(string label, float score)>();
            for (int rank = 0; rank < topIndices.Count; rank++) top.Add((LabelFor(topIndices[rank]), topScores[rank]));
            LastTop = top;

            LastLabel = LabelFor(topIndices[0]);
            LastConfidence = topScores[0];
            LastCategory = MapToParcelCategory(LastLabel);
            LastSummary = string.Join(", ", summary);
            if (log) Debug.Log($"[Recognizer] Parcel category: {LastCategory}");
            return (LastLabel, LastConfidence);
        }

        /// <summary>Confidence (0..1) the last image got for one ImageNet label, for example "traffic light".</summary>
        public float ConfidenceOf(string label)
        {
            if (_lastScores == null || _labels == null) return 0f;
            int index = System.Array.IndexOf(_labels, label);
            return index >= 0 && index < _lastScores.Length ? _lastScores[index] : 0f;
        }

        /// <summary>Name of the ImageNet class at this index, or "class N" if the label file is too short.</summary>
        private string LabelFor(int index) => index < _labels.Length ? _labels[index] : $"class {index}";

        /// <summary>Maps ImageNet classes to delivery parcel categories. Unknown labels become "General parcel".</summary>
        public static string MapToParcelCategory(string label)
        {
            if (string.IsNullOrEmpty(label)) return "General parcel";
            string lowerLabel = label.ToLowerInvariant();
            if (ContainsAny(lowerLabel, "carton", "crate", "mailbag"))
                return "Parcel - box / crate";
            if (ContainsAny(lowerLabel, "envelope", "packet", "book jacket"))
                return "Letter / flat post";
            if (ContainsAny(lowerLabel, "bottle", "vase", "cup", "mug"))
                return "Fragile - handle with care";
            if (ContainsAny(lowerLabel, "laptop", "notebook", "monitor", "screen", "television", "desktop computer"))
                return "Electronics - fragile";
            return "General parcel";
        }

        /// <summary>True if the text contains any of the given words.</summary>
        private static bool ContainsAny(string text, params string[] words)
        {
            foreach (string word in words)
            {
                if (text.Contains(word)) return true;
            }
            return false;
        }

        /// <summary>Reads the 1000 ImageNet class names from StreamingAssets. Returns null if the file is missing.</summary>
        private static string[] LoadLabels()
        {
            string path = Path.Combine(Application.streamingAssetsPath, "imagenet_classes.txt");
            return File.Exists(path)
                ? File.ReadAllLines(path).Select(line => line.Trim()).ToArray()
                : null;
        }
    }
}
