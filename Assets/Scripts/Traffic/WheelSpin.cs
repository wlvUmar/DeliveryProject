using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Turns the wheels of a car model as the car drives. A wheel turns by the distance the car travels divided by
    /// the wheel's radius, so the wheels look like they roll on the road. The car itself does not change.
    /// Added by TrafficSpawner to every traffic car. Only the wheels are turned: the body and glass stay still.
    /// </summary>
    public class WheelSpin : MonoBehaviour
    {
        [Tooltip("The wheel's sideways axis in the wheel's own space. The generic car wheels sit side-on to the car, so they turn about X.")]
        public Vector3 AxleAxis = Vector3.right;

        [Tooltip("Size of one road tile in world units. Set by the spawner, so the wheel radius can be turned into tiles.")]
        public float TileSize = 1f;

        private Transform[] _wheels;
        private float[] _radiiTiles;

        /// <summary>Turns every wheel by the distance travelled, given in tiles (the same unit as the car's speed).</summary>
        public void Roll(float distanceTiles)
        {
            if (_wheels == null) FindWheels();
            for (int i = 0; i < _wheels.Length; i++)
            {
                if (_radiiTiles[i] <= 0f) continue;
                float degrees = distanceTiles / _radiiTiles[i] * Mathf.Rad2Deg;
                _wheels[i].Rotate(AxleAxis, degrees, Space.Self);
            }
        }

        /// <summary>Finds the child objects named Wheel_... and measures each radius from its mesh.</summary>
        private void FindWheels()
        {
            var found = new System.Collections.Generic.List<Transform>();
            var radii = new System.Collections.Generic.List<float>();
            foreach (var renderer in GetComponentsInChildren<Renderer>())
            {
                if (!renderer.gameObject.name.StartsWith("Wheel")) continue;
                if (found.Contains(renderer.transform)) continue;
                // A wheel is a disc: its radius is the larger half-size of its box, in the plane of the wheel.
                var extents = renderer.bounds.extents;
                float radiusWorld = Mathf.Max(extents.y, extents.z);
                found.Add(renderer.transform);
                radii.Add(TileSize > 0f ? radiusWorld / TileSize : 0f);
            }
            _wheels = found.ToArray();
            _radiiTiles = radii.ToArray();
        }
    }
}
