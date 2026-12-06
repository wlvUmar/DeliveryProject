using System;
using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// One traffic car (Docs\15). It drives to a random goal on the road network, then picks another.
    /// No physics. Its speed is the lowest of:
    ///   - the speed limit;
    ///   - following: it can always stop behind the vehicle in front (RoadOccupancy.SafeSpeed);
    ///   - conflict tiles (crossings, merges, spurs): it may only drive into one it has booked, and books it only
    ///     when it is free, there is room after it and, at a signal junction, the light allows it.
    /// Movement: one curve per tile (a quadratic Bezier curve from the middle of the edge it came in by,
    /// through the tile centre, to the middle of the edge it leaves by). Created by TrafficSpawner.
    /// </summary>
    public class TrafficCar : MonoBehaviour, IRoadUser
    {
        public RoadNetwork Network;          // the road network the car drives on
        public float SpeedLimit = 1.3f;      // tiles per second (the van's limit is 1.6)
        public float Accel = 0.6f;           // speeding up, tiles per second squared
        public float Brake = 0.9f;           // braking used for planning, tiles per second squared (as the van's MaxBrake)
        public float CarHalfLength = 0.28f;  // half the car's length, in tiles (cars are 0.55 tiles long)
        // Stops this far before the junction tile centre at a red light. Closer than the van (1.7, kept back so its
        // dashcam can see the light): 1.0 puts the car just before the crossing.
        public float StopLineTiles = 1.0f;

        /// <summary>Seconds the car has been standing still, not counting red lights (TrafficSpawner moves it after a long wait).</summary>
        public float StuckSeconds { get; private set; }
        /// <summary>True while the car stands at a red light.</summary>
        public bool WaitingAtLight { get; private set; }
        /// <summary>Why the car is stopped, for the log when TrafficSpawner moves it.</summary>
        public string WaitReason { get; private set; } = "";

        // IRoadUser: what the traffic table needs to know about this car.
        public Vector3 Position => transform.position;
        public Vector3 Heading { get { var forward = transform.forward; forward.y = 0f; return forward.normalized; } }
        public Vector2Int Tile => _route.Count > 0 ? _route[_index] : Vector2Int.zero;
        public double Speed => _speed;
        public float HalfLength => CarHalfLength;
        public string Name => name;
        public int QueueDepth { get; private set; } = -1;
        /// <summary>The vehicle this car is stopped for (the one in front, or the one in or holding the crossing), or null.</summary>
        public IRoadUser WaitingFor { get; private set; }

        private RoadOccupancy _occupancy;       // the shared traffic table
        private List<Vector2Int> _route = new List<Vector2Int>();   // tiles from the one before the car to its goal
        private int _index;                     // the route tile the car is on now
        private float _along;                   // distance travelled along the current tile's curve, in tiles
        private double _speed;                  // tiles per second
        private System.Random _random;          // picks goals; seeded per car so runs repeat

        // ----- set up -----

        /// <summary>Places the car on a road tile, facing along 'heading', and gives it a first goal.</summary>
        public void Place(Vector2Int tile, Vector2Int heading, int seed)
        {
            _occupancy = RoadOccupancy.For(Network);
            _occupancy.ReleaseAll(this);
            _occupancy.Register(this);
            _random = new System.Random(seed);
            // Network is set after the component is added, so subscribe to road closures here (once).
            Network.OnNetworkChanged -= Replan;
            Network.OnNetworkChanged += Replan;
            _route.Clear();
            _route.Add(tile - heading);   // a virtual tile behind, so the first curve has an entry edge
            _route.Add(tile);
            _index = 1;
            _along = 0.5f;                // start at the tile centre
            _speed = 0;
            StuckSeconds = 0;
            ExtendRoute();
            Pose();
            _occupancy.Refresh();
        }

        private void OnDisable()
        {
            if (Network != null) Network.OnNetworkChanged -= Replan;
            if (_occupancy != null) _occupancy.Unregister(this);
        }

        // ----- each frame -----

        private void Update()
        {
            if (_route.Count < 2 || _occupancy == null) return;
            float deltaTime = Time.deltaTime;
            if (_index >= _route.Count - 6) ExtendRoute();

            // ahead: route tiles after the one the car is on, nearest first.
            var ahead = _route.GetRange(_index + 1, _route.Count - _index - 1);
            double stoppingTiles = _speed * _speed / (2d * Brake);
            int lookTiles = (int)Math.Ceiling(stoppingTiles) + 2;

            // A crossing booked earlier, but the light changed and the car can still stop: give it back.
            for (int k = 0; k < ahead.Count && k < lookTiles; k++)
            {
                if (!_occupancy.IsConflict(ahead[k])) continue;
                if (_occupancy.OwnerOf(ahead[k]) == this && IsSignalJunction(ahead[k]) && !LightAllows(ahead, k, stoppingTiles))
                    _occupancy.ReleaseRun(ahead, this, k);
                break;
            }

            // The vehicle in front. Only the first vehicle in a line books the next crossing: no bookings past the leader.
            var leader = _occupancy.FindLeader(this, ahead, lookTiles, out double gap, out int leaderIndex);
            if (leader != null && !_occupancy.IsConflict(_route[_index])) _occupancy.ReleaseFrom(ahead, this, Math.Max(0, leaderIndex));   // never inside a crossing
            int bookTiles = leader != null ? Math.Max(0, leaderIndex) : lookTiles;

            // limit: index in 'ahead' of the first tile the car may not drive onto.
            int limit = _occupancy.BookAhead(ahead, this, bookTiles,
                start => !IsSignalJunction(ahead[start]) || LightAllows(ahead, start, stoppingTiles), out bool atLight);
            string blockReason = _occupancy.LastBlockReason;
            var crossingBlocker = _occupancy.LastBlocker;

            // Speed cap 1: stop before the first tile it may not enter (at the stop line if it is a signal junction).
            double cap = SpeedLimit;
            double room = double.MaxValue;
            if (limit < ahead.Count)
            {
                // edge: from the car's centre to the near edge of ahead[limit], along the route.
                double edge = CurveLength(_index) - _along;
                for (int k = 0; k < limit; k++) edge += CurveLength(_index + 1 + k);
                room = edge - CarHalfLength - _occupancy.StandstillGap;
                if (IsSignalJunction(ahead[limit])) room = Math.Min(room, edge + 0.5 - StopLineTiles);
                cap = Math.Min(cap, room <= 0.01 ? 0d : Math.Sqrt(2d * Brake * room));
            }
            // Speed cap 2: follow the vehicle in front.
            if (leader != null) cap = Math.Min(cap, _occupancy.SafeSpeed(this, leader, gap, Brake));

            _speed = _speed < cap ? Math.Min(cap, _speed + Accel * deltaTime) : Math.Max(cap, _speed - 2d * Brake * deltaTime);

            bool stopped = _speed < 0.02;
            WaitingAtLight = stopped && atLight;
            // Queued: first at a red light, or standing behind a vehicle that is itself queued. A queue waiting
            // for a light is normal traffic, so it does not count as stuck.
            QueueDepth = !stopped ? -1 : atLight ? 0 : RoadOccupancy.DepthBehind(leader ?? crossingBlocker);
            WaitingFor = stopped && !atLight ? leader ?? crossingBlocker : null;
            StuckSeconds = stopped && QueueDepth < 0 ? StuckSeconds + deltaTime : 0f;
            if (stopped)
                WaitReason = atLight ? "red light" : leader != null ? $"behind {leader.Name}" :
                             limit < ahead.Count ? $"waiting at {ahead[limit]}: {blockReason}" : "";

            // Move along the curves; never onto a tile past the limit.
            double step = _speed * deltaTime;
            while (step > 0)
            {
                double left = CurveLength(_index) - _along;
                if (step < left) { _along += (float)step; break; }
                if (limit == 0) { _along = CurveLength(_index); break; }
                step -= left;
                _index++;
                limit--;
                _along = 0f;
            }
            ReleaseBehind();
            Pose();
        }

        /// <summary>Frees booked conflict tiles the car has fully left (not the one it is on, nor any still ahead).</summary>
        private void ReleaseBehind()
        {
            var keep = new HashSet<Vector2Int> { _route[_index] };
            for (int k = _index + 1; k < _route.Count && k <= _index + 8; k++) keep.Add(_route[k]);
            // The tile behind stays booked until the car's rear has left it.
            if (_index >= 1 && _along < CarHalfLength + 0.05f) keep.Add(_route[_index - 1]);
            _occupancy.KeepOnly(this, keep);
        }

        private bool IsSignalJunction(Vector2Int tile) => TrafficSignals.IsSignalTile(tile) && Network.IsJunctionTile(tile);

        /// <summary>
        /// May the car enter the signal junction starting at ahead[boxStart]? Already inside or green: yes. Amber or red:
        /// only if it is too close to stop before the stop line (the same rule as the van, Docs\03).
        /// </summary>
        private bool LightAllows(List<Vector2Int> ahead, int boxStart, double stoppingTiles)
        {
            if (boxStart == 0 && TrafficSignals.IsSignalTile(_route[_index])) return true;   // already inside: finish crossing
            var approach = boxStart == 0 ? _route[_index] : ahead[boxStart - 1];
            bool eastWest = ahead[boxStart].y == approach.y;   // entering along the x axis
            if (TrafficSignals.StateFor(eastWest) == LightState.Green) return true;
            // distanceToLine: from the car's centre to its stop line before this junction.
            double distanceToLine = CurveLength(_index) - _along + boxStart + 0.5 - StopLineTiles;
            return stoppingTiles > distanceToLine + 0.05;
        }

        // ----- route -----

        /// <summary>Adds a route to a new random goal at the end of the current route.</summary>
        private void ExtendRoute()
        {
            var roads = Network.Layout.Roads;
            var from = _route[_route.Count - 1];
            for (int attempt = 0; attempt < 6; attempt++)
            {
                var goal = roads[_random.Next(roads.Count)];
                // Goals are never inside a junction box, so a car does not turn round in a crossing.
                if (goal == from || TrafficSignals.IsSignalTile(goal)) continue;
                // Path only uses legal steps (lanes, one-way streets, closures), so it never drives against a lane.
                var path = Network.Path(from, goal);
                if (path.Count < 2) continue;
                for (int k = 1; k < path.Count; k++) _route.Add(path[k]);
                break;
            }
            // Keep the list short: drop tiles far behind the car.
            int drop = _index - 2;
            if (drop > 0) { _route.RemoveRange(0, drop); _index -= drop; }
        }

        /// <summary>A road was closed or opened: keep the next tile and plan the rest again.</summary>
        private void Replan()
        {
            if (_route.Count < 2) return;
            int keep = Math.Min(_index + 2, _route.Count);
            _route.RemoveRange(keep, _route.Count - keep);
            // If the kept piece itself is now closed, the car is moved by TrafficSpawner after StuckSeconds.
            ExtendRoute();
        }

        // ----- geometry -----

        private Vector3 CentreOf(Vector2Int tile) => Network.Layout.WorldOf(tile);

        /// <summary>
        /// The curve through route tile k: entry edge middle, tile centre, exit edge middle.
        /// Inside a junction box (2 x 2 tiles) a turn would then be two quarter turns in a row, a zig-zag. So there the
        /// car follows one smooth arc from where it enters the box to where it leaves it, and each box tile gets its
        /// share of that arc (JunctionPiece).
        /// </summary>
        private void CurveOf(int k, out Vector3 entry, out Vector3 centre, out Vector3 exit)
        {
            if (JunctionPiece(k, out entry, out centre, out exit)) return;
            centre = CentreOf(_route[k]);
            Vector3 before = k > 0 ? CentreOf(_route[k - 1]) : centre - (CentreOf(_route[k + 1]) - centre);
            Vector3 after = k + 1 < _route.Count ? CentreOf(_route[k + 1]) : centre + (centre - before);
            entry = (before + centre) * 0.5f;
            exit = (centre + after) * 0.5f;
        }

        /// <summary>
        /// If route tile k is inside a junction box, gives its piece of the arc through the whole box and returns true.
        ///   boxEntry, boxExit: middles of the edges where the car enters and leaves the box.
        ///   corner: the control point of the arc, where the straight entry line and the straight exit line cross
        ///   (the middle of the box when the car goes straight on).
        /// The arc is a quadratic Bezier curve. It is cut into one piece per box tile; each piece of a quadratic
        /// Bezier curve is again one (control point = start of the piece + half its span x the slope there).
        /// Returns false (normal tile curve) outside a box, for a U-turn inside a box, or at the ends of the route.
        /// </summary>
        private bool JunctionPiece(int k, out Vector3 entry, out Vector3 control, out Vector3 exit)
        {
            entry = control = exit = Vector3.zero;
            if (!Network.IsJunctionTile(_route[k])) return false;
            int first = k, last = k;   // the run of junction tiles that contains k
            while (first > 0 && Network.IsJunctionTile(_route[first - 1])) first--;
            while (last + 1 < _route.Count && Network.IsJunctionTile(_route[last + 1])) last++;
            if (first == 0 || last + 1 >= _route.Count || first == last) return false;

            Vector3 boxEntry = (CentreOf(_route[first - 1]) + CentreOf(_route[first])) * 0.5f;
            Vector3 boxExit = (CentreOf(_route[last]) + CentreOf(_route[last + 1])) * 0.5f;
            Vector3 inDirection = CentreOf(_route[first]) - CentreOf(_route[first - 1]);
            Vector3 outDirection = CentreOf(_route[last + 1]) - CentreOf(_route[last]);
            float turn = Vector3.Dot(inDirection.normalized, outDirection.normalized);
            if (turn < -0.5f) return false;   // U-turn: keep the tile curves
            Vector3 corner;
            if (turn > 0.99f) corner = (boxEntry + boxExit) * 0.5f;   // straight on
            else
            {
                // Where boxEntry + s * inDirection meets boxExit - u * outDirection (on the ground plane).
                float cross = inDirection.x * outDirection.z - inDirection.z * outDirection.x;
                Vector3 between = boxExit - boxEntry;
                float s = (between.x * outDirection.z - between.z * outDirection.x) / cross;
                corner = boxEntry + inDirection * s;
            }
            int pieces = last - first + 1;
            float start = (k - first) / (float)pieces, end = (k - first + 1) / (float)pieces;
            entry = Bezier(boxEntry, corner, boxExit, start);
            exit = Bezier(boxEntry, corner, boxExit, end);
            // Slope of the arc at 'start': 2 * ((1 - t)(corner - boxEntry) + t (boxExit - corner)).
            Vector3 slope = 2f * ((1f - start) * (corner - boxEntry) + start * (boxExit - corner));
            control = entry + slope * ((end - start) * 0.5f);
            return true;
        }

        /// <summary>Length of the curve through route tile k, in tiles (1 on a straight, about 0.8 on a quarter turn).</summary>
        private float CurveLength(int k)
        {
            if (k >= _route.Count) return 1f;
            CurveOf(k, out var entry, out var centre, out var exit);
            float length = 0f;
            Vector3 previous = entry;
            for (int i = 1; i <= 8; i++)
            {
                var point = Bezier(entry, centre, exit, i / 8f);
                length += Vector3.Distance(previous, point);
                previous = point;
            }
            return Mathf.Max(0.05f, length / Network.Layout.Tile);
        }

        /// <summary>Point on a quadratic Bezier curve: t = 0 at a, t = 1 at c, pulled towards b in between.</summary>
        private static Vector3 Bezier(Vector3 a, Vector3 b, Vector3 c, float t)
        {
            float u = 1f - t;
            return u * u * a + 2f * u * t * b + t * t * c;
        }

        /// <summary>Puts the car at its place on the current curve, facing along it.</summary>
        private void Pose()
        {
            CurveOf(_index, out var entry, out var centre, out var exit);
            float t = Mathf.Clamp01(_along / CurveLength(_index));
            var position = Bezier(entry, centre, exit, t);
            var ahead = Bezier(entry, centre, exit, Mathf.Min(1f, t + 0.05f));
            var direction = ahead - position;
            if (direction.sqrMagnitude < 1e-8f) direction = exit - entry;   // at the very end of the curve
            transform.position = position;
            if (direction.sqrMagnitude > 1e-8f) transform.rotation = Quaternion.LookRotation(new Vector3(direction.x, 0f, direction.z));
        }
    }
}
