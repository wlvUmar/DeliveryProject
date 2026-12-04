using UnityEngine;

/// <summary>
/// Day and night for the city. At night the sun is dimmed and the street lamps get a light on their head.
/// Toggle it with the Day/Night button on the screen. Nothing else in the city changes.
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

    public bool IsNight { get; private set; }

    private Light _sun;
    private Light[] _lampLights;
    private static readonly Color DayAmbient = new Color(0.55f, 0.6f, 0.7f);
    private static readonly Color NightAmbient = new Color(0.05f, 0.06f, 0.1f);
    private static readonly Color LampColour = new Color(1f, 0.82f, 0.55f);

    private void Start()
    {
        _sun = FindSun();
        CreateLampLights();
        Apply();
    }

    public void Toggle()
    {
        IsNight = !IsNight;
        Apply();
    }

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

    private static Light FindSun()
    {
        foreach (var light in FindObjectsOfType<Light>())
        {
            if (light.type == LightType.Directional) return light;
        }
        return null;
    }

    // Puts one point light on the top of every street lamp. The lights start off (day).
    private void CreateLampLights()
    {
        var group = GameObject.Find("StreetLights");
        if (group == null)
        {
            _lampLights = new Light[0];
            return;
        }

        var lights = new System.Collections.Generic.List<Light>();
        foreach (Transform lamp in group.transform)
        {
            var renderers = lamp.GetComponentsInChildren<MeshRenderer>();
            if (renderers.Length == 0) continue;

            var bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);

            var lightObject = new GameObject("Lamp light");
            lightObject.transform.SetParent(lamp, true);
            lightObject.transform.position = new Vector3(bounds.center.x, bounds.max.y - 0.05f, bounds.center.z);

            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = LampColour;
            light.intensity = LampIntensity;
            light.range = LampRange;
            light.shadows = LightShadows.None;
            light.enabled = false;
            lights.Add(light);
        }
        _lampLights = lights.ToArray();
    }
}
