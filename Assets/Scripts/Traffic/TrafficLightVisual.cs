using UnityEngine;

/// <summary>
/// Shows the right lamps on one traffic-light head, every frame, from the shared signal clock (TrafficSignals).
/// Lamps are glowing lens spheres made by TrafficLightSetup, in the order green, amber, red.
/// </summary>
public class TrafficLightVisual : MonoBehaviour
{
    public Renderer[] Lamps = new Renderer[3];   // the three lamp renderers, in the order green, amber, red
    public bool EastWestApproach = true;          // true if this head faces east-west traffic, false for north-south

    /// <summary>Every frame, turns each lamp on or off to match the current light state.</summary>
    private void Update()
    {
        LightState state = TrafficSignals.StateFor(EastWestApproach);
        for (int lampIndex = 0; lampIndex < Lamps.Length; lampIndex++)
        {
            if (Lamps[lampIndex] == null) continue;
            // Lamps are green (0), amber (1), red (2). Red + amber lights both of the top two.
            bool lit = state == LightState.RedAmber ? (lampIndex == (int)LightState.Amber || lampIndex == (int)LightState.Red) : lampIndex == (int)state;
            if (Lamps[lampIndex].enabled != lit) Lamps[lampIndex].enabled = lit;
        }
    }
}
