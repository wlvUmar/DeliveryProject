using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Keeps a list of cameras and shows exactly one of them at a time.
    ///
    /// How to switch cameras:
    ///   - press the number keys 1 to 9, or
    ///   - click the camera buttons in the controls panel (Tab). The buttons call Select.
    ///
    /// In the demo scene: camera 1 is the overview, camera 2 the free camera and camera 3 follows the van.
    /// Camera 4 is the walking character (added at startup by DeliveryDemoController).
    /// </summary>
    public class CameraSwitcher : MonoBehaviour
    {
        /// <summary>All cameras, in key order: element 0 is key 1, element 2 is key 3.</summary>
        public List<Camera> Cameras = new List<Camera>();

        /// <summary>Which camera is shown when the scene starts (0 = key 1). Set to 2 to open on the van camera.</summary>
        public int StartIndex = 0;

        /// <summary>The number of the camera on screen (0 to Cameras.Count - 1).</summary>
        public int ActiveIndex { get; private set; }

        /// <summary>
        /// Unity calls Start once, just before the first frame this script runs.
        /// It shows the start camera and hides the rest.
        /// </summary>
        private void Start()
        {
            Select(StartIndex);
        }

        /// <summary>Unity calls Update once every frame. Here it checks the number keys.</summary>
        private void Update()
        {
            // KeyCode.Alpha1 ... KeyCode.Alpha9 are the number keys 1 to 9 in order.
            for (int cameraIndex = 0; cameraIndex < Cameras.Count && cameraIndex < 9; cameraIndex++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1 + cameraIndex)) Select(cameraIndex);
            }
        }

        /// <summary>Shows the camera at 'index' and hides all the others.</summary>
        /// <param name="index">Position in Cameras (0 = key 1). Out-of-range values are clamped to the list.</param>
        public void Select(int index)
        {
            if (Cameras.Count == 0) return;
            index = Mathf.Clamp(index, 0, Cameras.Count - 1);
            ActiveIndex = index;

            for (int cameraIndex = 0; cameraIndex < Cameras.Count; cameraIndex++)
            {
                if (Cameras[cameraIndex] == null) continue;
                // A camera only renders when it is enabled, so turning others off hides them.
                Cameras[cameraIndex].enabled = cameraIndex == index;
                // The "MainCamera" tag is what Unity uses to find the camera that is "the main one".
                Cameras[cameraIndex].gameObject.tag = cameraIndex == index ? "MainCamera" : "Untagged";
            }
        }
    }
}
