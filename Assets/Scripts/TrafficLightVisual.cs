using UnityEngine;

public class TrafficLightVisual : MonoBehaviour
{
    public Light[] Lamps = new Light[3];
    public bool EastWestApproach = true;

    private void Update()
    {
        LightState state = TrafficSignals.StateFor(EastWestApproach);
        for (int i = 0; i < Lamps.Length; i++)
        {
            if (Lamps[i] == null) continue;
            bool on = i == (int)state;
            if (Lamps[i].enabled != on) Lamps[i].enabled = on;
        }
    }
}
