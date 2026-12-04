using UnityEngine;

public enum LightState
{
    Green = 0,
    Amber = 1,
    Red = 2
}

public static class TrafficSignals
{
    public const float CycleSeconds = 20f;
    public const float GreenSeconds = 8f;
    public const float AmberSeconds = 2f;

    /// <summary>
    /// True on the 2 x 2 area where two street lattice lines cross (a possible junction). Only a real junction
    /// (three or more arms) gets heads; see DeliveryAgent and RoadNetwork.IsJunctionTile.
    /// </summary>
    public static bool IsSignalTile(Vector2Int t)
    {
        return DeliveryRouting.RoadGraph.IsStreetLine(t.x) && DeliveryRouting.RoadGraph.IsStreetLine(t.y);
    }

    public static LightState StateFor(bool eastWestApproach)
    {
        float phase = Mathf.Repeat(Time.time, CycleSeconds);
        if (!eastWestApproach) phase = Mathf.Repeat(phase + CycleSeconds / 2f, CycleSeconds);

        if (phase < GreenSeconds) return LightState.Green;
        if (phase < GreenSeconds + AmberSeconds) return LightState.Amber;
        return LightState.Red;
    }
}
