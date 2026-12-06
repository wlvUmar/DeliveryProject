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
        public KeyCode toggleKey = KeyCode.G;   // key that shows or hides the overlay
        public bool visible = false; // starts hidden

        private Transform _overlay;   // the "RoadGraphDebug" child object that holds the overlay drawing

        /// <summary>Finds the overlay object and hides it.</summary>
        private void Start()
        {
            _overlay = transform.Find("RoadGraphDebug");
            visible = false; // hidden by default to keep the view clean; press G to show
            Apply();
        }

        /// <summary>Toggles the overlay when the key is pressed.</summary>
        private void Update()
        {
            if (Input.GetKeyDown(toggleKey))
            {
                visible = !visible;
                Apply();
            }
        }

        /// <summary>Turns the overlay object on or off to match 'visible'.</summary>
        private void Apply()
        {
            if (_overlay != null) _overlay.gameObject.SetActive(visible);
        }
    }
}
