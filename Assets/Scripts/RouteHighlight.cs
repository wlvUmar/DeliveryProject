using System.Collections.Generic;
using DeliveryRouting;
using UnityEngine;

/// <summary>
/// Draws the route the ACO planned, as a line on the road tiles. Press T to show or hide it.
/// It redraws every time a new route is planned (start of a run or a replan).
/// </summary>
[RequireComponent(typeof(DeliveryAgent))]
public class RouteHighlight : MonoBehaviour
{
    [Tooltip("Height above the road so the line is not hidden by the road surface.")]
    public float Lift = 0.15f;
    [Tooltip("Line width in world units.")]
    public float Width = 0.12f;

    [Tooltip("Colour of the planned route line (light blue, not yellow).")]
    public Color RouteColour = new Color(0.35f, 0.75f, 1f);

    private DeliveryAgent _agent;
    private LineRenderer _line;
    private bool _visible = true;

    private void Awake()
    {
        _agent = GetComponent<DeliveryAgent>();

        _line = gameObject.AddComponent<LineRenderer>();
        _line.useWorldSpace = true;
        _line.startWidth = Width;
        _line.endWidth = Width;
        _line.numCornerVertices = 4;
        _line.startColor = RouteColour;
        _line.endColor = RouteColour;
        var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
        _line.material = new Material(shader);
        // URP's unlit shader uses _BaseColor, other shaders use the plain colour property.
        _line.material.color = RouteColour;
        if (_line.material.HasProperty("_BaseColor")) _line.material.SetColor("_BaseColor", RouteColour);
        _line.enabled = _visible;
    }

    private void OnEnable()
    {
        _agent.OnPlanned += Redraw;
    }

    private void OnDisable()
    {
        _agent.OnPlanned -= Redraw;
    }

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.T))
        {
            _visible = !_visible;
            _line.enabled = _visible;
        }
    }

    private void Redraw()
    {
        IReadOnlyList<Vector2Int> route = _agent.PlannedRoute;
        var network = _agent.Network;
        if (network == null || route == null || route.Count < 2)
        {
            _line.positionCount = 0;
            return;
        }

        _line.positionCount = route.Count;
        for (int i = 0; i < route.Count; i++)
        {
            _line.SetPosition(i, network.WorldOf(route[i]) + Vector3.up * Lift);
        }
    }
}
