using UnityEngine;

/// <summary>
/// Day and night for the city. At night the sun is dimmed and the street lamps get a light on their head.
/// Toggle it with the Day/Night button on the screen. Nothing else in the city changes.
///
/// Terms used here:
///   Directional light: a light with no position, only a direction, that lights the whole scene evenly. Used as the sun.
///   Point light: a light at one position that shines in every direction and fades out by its range. Used for each lamp.
///   Ambient light: a weak, even light that reaches every surface, even ones in shadow. It sets how dark the shadows look.
///   Intensity: how bright a light is (0 = off, 1 = normal).
/// </summary>
public class DayNightCycle : MonoBehaviour
{
    [Tooltip("Sun brightness during the day.")]
    public float DayIntensity = 1f;
    [Tooltip("Sun brightness at night (kept above zero so the city stays visible).")]
    public float NightIntensity = 0.12f;
    [Tooltip("Light strength of each street lamp at night.")]
    public float LampIntensity = 2f;
    [Tooltip("How far each street lamp light reaches, in world units.")]
    public float LampRange = 1.6f;

    /// <summary>True while it is night. Other scripts can read it; only Toggle changes it.</summary>
    public bool IsNight { get; private set; }

    private Light _sun;            // the scene's directional light, found at start
    private Light[] _lampLights;   // one point light per street lamp, made at start
    // Ambient light colours: a soft blue-grey by day, almost black by night.
    private static readonly Color DayAmbient = new Color(0.55f, 0.6f, 0.7f);
    private static readonly Color NightAmbient = new Color(0.05f, 0.06f, 0.1f);
    private static readonly Color LampColour = new Color(1f, 0.82f, 0.55f);   // warm yellow

    /// <summary>
    /// Unity calls Start once, just before the first frame this script runs.
    /// It finds the sun, adds the lamp lights and sets the lighting for day.
    /// </summary>
    private void Start()
    {
        _sun = FindSun();
        CreateLampLights();
        Apply();
    }

    /// <summary>Switches between day and night. Called by the Day/Night button.</summary>
    public void Toggle()
    {
        IsNight = !IsNight;
        Apply();
    }

    /// <summary>
    /// Sets the sun brightness, the ambient light and the lamps to match IsNight.
    /// RenderSettings holds the lighting settings for the whole scene.
    /// </summary>
    private void Apply()
    {
        if (_sun != null) _sun.intensity = IsNight ? NightIntensity : DayIntensity;
        RenderSettings.ambientLight = IsNight ? NightAmbient : DayAmbient;

        if (_lampLights == null) return;
        foreach (var lamp in _lampLights)
        {
            if (lamp != null) lamp.enabled = IsNight;
        }
    }

    /// <summary>Returns the first directional light in the scene (the sun), or null if there is none.</summary>
    private static Light FindSun()
    {
        foreach (var sceneLight in FindObjectsOfType<Light>())
        {
            if (sceneLight.type == LightType.Directional) return sceneLight;
        }
        return null;
    }

    /// <summary>
    /// Puts one point light on the top of every street lamp under the "StreetLights" group. The lights start off (day).
    /// The top of a lamp is found from its bounds: the box that just fits around all its visible parts.
    /// </summary>
    private void CreateLampLights()
    {
        var lampGroup = GameObject.Find("StreetLights");
        if (lampGroup == null)
        {
            _lampLights = new Light[0];
            return;
        }

        var lights = new System.Collections.Generic.List<Light>();
        foreach (Transform lamp in lampGroup.transform)
        {
            // MeshRenderer: the component that draws a 3D model. A lamp can be made of several.
            var renderers = lamp.GetComponentsInChildren<MeshRenderer>();
            if (renderers.Length == 0) continue;

            // Grow one box (Encapsulate) until it covers every part of the lamp.
            var bounds = renderers[0].bounds;
            for (int rendererIndex = 1; rendererIndex < renderers.Length; rendererIndex++) bounds.Encapsulate(renderers[rendererIndex].bounds);

            // Place the light just under the top of that box, in the middle.
            var lightObject = new GameObject("Lamp light");
            lightObject.transform.SetParent(lamp, true);   // true keeps its world position when parented
            lightObject.transform.position = new Vector3(bounds.center.x, bounds.max.y - 0.05f, bounds.center.z);

            var lampLight = lightObject.AddComponent<Light>();
            lampLight.type = LightType.Point;
            lampLight.color = LampColour;
            lampLight.intensity = LampIntensity;
            lampLight.range = LampRange;
            lampLight.shadows = LightShadows.None;   // no shadows: many lamps with shadows would be slow
            lampLight.enabled = false;
            lights.Add(lampLight);
        }
        _lampLights = lights.ToArray();
    }
}
