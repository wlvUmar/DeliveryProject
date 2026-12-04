using System;
using System.IO;
using System.Linq;
using UnityEngine;
using Unity.InferenceEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// On-device image recognition with a lightweight MobileNetV2 (ONNX) model running locally
    /// through Unity's Inference Engine. No network call is needed. The ImageNet label that
    /// wins is mapped to a parcel category the delivery app understands.
    /// </summary>
    public class ParcelRecognizer : MonoBehaviour
    {
        [Tooltip("mobilenetv2-7.onnx imported as a Model Asset.")]
        public ModelAsset ModelAsset;

        [Tooltip("Input size expected by MobileNetV2.")]
        public int InputSize = 224;

        public string LastLabel { get; private set; } = "";
        public string LastCategory { get; private set; } = "";
        public float LastConfidence { get; private set; }

        // ImageNet mean and std for each colour channel (R, G, B), as MobileNetV2 expects.
        private static readonly float[] ChannelMean = { 0.485f, 0.456f, 0.406f };
        private static readonly float[] ChannelStd = { 0.229f, 0.224f, 0.225f };

        private Model _model;
        private Worker _worker;
        private Tensor<float> _input;
        private string[] _labels;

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
            _model = ModelLoader.Load(ModelAsset);
            _worker = new Worker(_model, BackendType.CPU);
            _input = new Tensor<float>(new TensorShape(1, 3, InputSize, InputSize));
            return true;
        }

        private void OnDestroy()
        {
            _input?.Dispose();
            _worker?.Dispose();
        }

        /// <summary>Classify a texture and return the top ImageNet label with confidence (0..1).</summary>
        public (string label, float confidence) Classify(Texture2D image)
        {
            if (image == null)
            {
                Debug.LogWarning("[Recognizer] No image to classify. Is parcel_sample.jpg in StreamingAssets?");
                return ("no image", 0f);
            }
            if (!EnsureLoaded()) return ("unavailable", 0f);

            // Resizes to 224x224 (NCHW, RGB, values 0..1), then applies the ImageNet normalisation.
            TextureConverter.ToTensor(image, _input);
            float[] pixels = _input.DownloadToArray();
            NormalisePixels(pixels);
            _input.Upload(pixels);

            _worker.Schedule(_input);

            // The worker owns this output tensor, so it must not be disposed here.
            var output = _worker.PeekOutput() as Tensor<float>;
            if (output == null) return ("no output", 0f);
            float[] scores = output.DownloadToArray();
            if (scores.Length == 0) return ("no output", 0f);

            // Softmax to turn logits into confidences.
            float max = scores.Max();
            double sum = 0;
            var probs = new double[scores.Length];
            for (int i = 0; i < scores.Length; i++)
            {
                probs[i] = Math.Exp(scores[i] - max);
                sum += probs[i];
            }

            int best = 0;
            for (int i = 1; i < probs.Length; i++)
                if (probs[i] > probs[best]) best = i;

            LastLabel = best < _labels.Length ? _labels[best] : $"class {best}";
            LastConfidence = (float)(probs[best] / sum);
            LastCategory = MapToParcelCategory(LastLabel);

            Debug.Log($"[Recognizer] {LastLabel} ({LastConfidence:P0}) -> {LastCategory}");
            return (LastLabel, LastConfidence);
        }

        /// <summary>
        /// Subtracts the ImageNet mean and divides by the std for each channel.
        /// The array is NCHW: all red values, then all green, then all blue.
        /// </summary>
        private static void NormalisePixels(float[] pixels)
        {
            int planeSize = pixels.Length / 3;
            for (int channel = 0; channel < 3; channel++)
            {
                for (int i = 0; i < planeSize; i++)
                {
                    int index = channel * planeSize + i;
                    pixels[index] = (pixels[index] - ChannelMean[channel]) / ChannelStd[channel];
                }
            }
        }

        /// <summary>Maps ImageNet classes to delivery parcel categories. Unknown labels become "General parcel".</summary>
        public static string MapToParcelCategory(string label)
        {
            if (string.IsNullOrEmpty(label)) return "General parcel";
            string l = label.ToLowerInvariant();
            if (ContainsAny(l, "carton", "crate", "mailbag"))
                return "Parcel - box / crate";
            if (ContainsAny(l, "envelope", "packet", "book jacket"))
                return "Letter / flat post";
            if (ContainsAny(l, "bottle", "vase", "cup", "mug"))
                return "Fragile - handle with care";
            if (ContainsAny(l, "laptop", "notebook", "monitor", "screen", "television", "desktop computer"))
                return "Electronics - fragile";
            return "General parcel";
        }

        private static bool ContainsAny(string text, params string[] words)
        {
            foreach (string word in words)
            {
                if (text.Contains(word)) return true;
            }
            return false;
        }

        private static string[] LoadLabels()
        {
            string path = Path.Combine(Application.streamingAssetsPath, "imagenet_classes.txt");
            return File.Exists(path)
                ? File.ReadAllLines(path).Select(s => s.Trim()).ToArray()
                : null;
        }
    }
}
