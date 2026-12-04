using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Keeps a list of cameras and shows exactly one of them at a time.
    ///
    /// How to switch cameras:
    ///   - press the number keys 1 to 9, or
    ///   - click the camera buttons at the top of the screen (the buttons call Select).
    ///
    /// Cameras 1 to 4 are fixed views. Camera 5 is the free camera and camera 6 follows the van.
    /// Camera 4 is the walking character (added at startup by DeliveryDemoController).
    /// </summary>
    public class CameraSwitcher : MonoBehaviour
    {
        /// <summary>All cameras, in key order: element 0 is key 1, element 5 is key 6.</summary>
        public List<Camera> Cameras = new List<Camera>();

        /// <summary>Which camera is shown when the scene starts (0 = key 1). Set to 5 to open on the van camera.</summary>
        public int StartIndex = 0;

        /// <summary>The number of the camera on screen (0 to Cameras.Count - 1).</summary>
        public int ActiveIndex { get; private set; }

        private void Start()
        {
            Select(StartIndex);
        }

        private void Update()
        {
            // KeyCode.Alpha1 ... KeyCode.Alpha9 are the number keys 1 to 9 in order.
            for (int i = 0; i < Cameras.Count && i < 9; i++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) Select(i);
            }
        }

        /// <summary>Shows the camera at 'index' and hides all the others.</summary>
        public void Select(int index)
        {
            if (Cameras.Count == 0) return;
            index = Mathf.Clamp(index, 0, Cameras.Count - 1);
            ActiveIndex = index;

            for (int i = 0; i < Cameras.Count; i++)
            {
                if (Cameras[i] == null) continue;
                // A camera only renders when it is enabled, so turning others off hides them.
                Cameras[i].enabled = i == index;
                // The "MainCamera" tag is what Unity uses to find the camera that is "the main one".
                Cameras[i].gameObject.tag = i == index ? "MainCamera" : "Untagged";
            }
        }
    }
}
