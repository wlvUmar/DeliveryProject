using System;
using UnityEngine;

/// <summary>What a traffic light shows. RedAmber is the UK "get ready" step between red and green.</summary>
public enum LightState
{
    Green = 0,
    Amber = 1,
    Red = 2,
    RedAmber = 3
}

/// <summary>
/// Timing of every traffic light in the city (Docs\03). All junctions share one clock.
/// UK sequence for one approach: green -> amber -> red -> red + amber -> green.
/// East-west and north-south approaches are half a cycle apart, so they are never green together,
/// and there is a short all-red moment between them.
///
/// One cycle, seen from one approach (seconds from the start of its green):
///   0 ... 8    green
///   8 ... 11   amber
///   11 ... 22.5 red        (the other direction is green from 12 to 20)
///   22.5 ... 24 red + amber
/// </summary>
public static class TrafficSignals
{
    /// <summary>Game clock in seconds. The soak test replaces it so the lights can run without Play mode.</summary>
    public static Func<float> Clock = () => Time.time;
    /// <summary>Frame counter used to cache per-tile lists. The soak test replaces it, because Time.frameCount does not move outside Play mode.</summary>
    public static Func<int> FrameNumber = () => Time.frameCount;

    public const float CycleSeconds = 40f;      // length of one full light cycle
    public const float GreenSeconds = 20f;      // how long each approach shows green
    public const float AmberSeconds = 3f;       // how long amber shows after green
    public const float RedAmberSeconds = 1.5f;  // how long red + amber shows before green
    // Red fills the rest of the cycle.
    public const float RedSeconds = CycleSeconds - GreenSeconds - AmberSeconds - RedAmberSeconds;

    /// <summary>
    /// True on the 2 x 2 area where two street lattice lines cross (a possible junction). Only a real junction
    /// (three or more arms) gets heads; see DeliveryAgent and RoadNetwork.IsJunctionTile.
    /// </summary>
    public static bool IsSignalTile(Vector2Int tile)
    {
        return DeliveryRouting.RoadGraph.IsStreetLine(tile.x) && DeliveryRouting.RoadGraph.IsStreetLine(tile.y);
    }

    /// <summary>
    /// Seconds since this approach's green started (0 to CycleSeconds).
    /// This is a modular cycle clock: Mathf.Repeat wraps the game time back to 0 every CycleSeconds, so the lights
    /// repeat forever. North-south is shifted by half a cycle so it is green while east-west is red.
    /// </summary>
    /// <param name="eastWestApproach">True for traffic driving east or west, false for north or south.</param>
    private static float CyclePosition(bool eastWestApproach)
    {
        float position = Mathf.Repeat(Clock(), CycleSeconds);
        if (!eastWestApproach) position = Mathf.Repeat(position + CycleSeconds / 2f, CycleSeconds);
        return position;
    }

    /// <summary>The light this approach shows right now. Used by the light heads and by the van.</summary>
    public static LightState StateFor(bool eastWestApproach)
    {
        float position = CyclePosition(eastWestApproach);
        if (position < GreenSeconds) return LightState.Green;
        if (position < GreenSeconds + AmberSeconds) return LightState.Amber;
        if (position < CycleSeconds - RedAmberSeconds) return LightState.Red;
        return LightState.RedAmber;
    }

    /// <summary>Seconds until the current green ends for this approach (0 if it is not green now).</summary>
    public static float GreenSecondsLeft(bool eastWestApproach)
    {
        float position = CyclePosition(eastWestApproach);
        return position < GreenSeconds ? GreenSeconds - position : 0f;
    }

    /// <summary>Seconds since this approach's light last changed.</summary>
    public static float SecondsInState(bool eastWestApproach)
    {
        float position = CyclePosition(eastWestApproach);
        if (position < GreenSeconds) return position;
        if (position < GreenSeconds + AmberSeconds) return position - GreenSeconds;
        if (position < CycleSeconds - RedAmberSeconds) return position - GreenSeconds - AmberSeconds;
        return position - (CycleSeconds - RedAmberSeconds);
    }

    /// <summary>
    /// True if the light the van saw ('seen') means the same as the light now ('actual'): both say "stop" or both
    /// say "go". Red + amber still means stop, so seeing red or amber just before it counts as the same.
    /// </summary>
    public static bool SameMeaning(LightState seen, LightState actual)
    {
        if (seen == actual) return true;
        return actual == LightState.RedAmber && (seen == LightState.Red || seen == LightState.Amber);
    }
}
