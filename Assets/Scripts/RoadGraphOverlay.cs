using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Shows or hides the road-graph overlay (the "RoadGraphDebug" child of DeliveryCity) while the scene runs.
    /// Press G to toggle (change toggleKey in the Inspector). Handy during a presentation: the overlay is only
    /// drawn, it does not change the route or the layout.
    /// </summary>
    public class RoadGraphOverlay : MonoBehaviour
    {
        public KeyCode toggleKey = KeyCode.G;
        public bool visible = false; // starts hidden

        private Transform _overlay;

        private void Start()
        {
            _overlay = transform.Find("RoadGraphDebug");
            visible = false; // hidden by default to keep the view clean; press G to show
            Apply();
        }

        private void Update()
        {
            if (Input.GetKeyDown(toggleKey))
            {
                visible = !visible;
                Apply();
            }
        }

        private void Apply()
        {
            if (_overlay != null) _overlay.gameObject.SetActive(visible);
        }
    }
}
