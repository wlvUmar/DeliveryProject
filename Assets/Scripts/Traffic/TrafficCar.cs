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
        public bool ObstacleSensorOn = false;   // hard braking for cars in the sensor cone (off: it caused queues)
        public float SpeedLimit = 1.3f;      // tiles per second (the van's limit is 1.6)
        public float Accel = 0.6f;           // speeding up, tiles per second squared
        [Tooltip("Speeding up from a standstill when the car in front is already moving (a queue starting at a green light), tiles per second squared.")]
        public float LaunchAccel = 1.0f;     // set equal to Accel = off. Raised to 1.2 in a test that made cars crash, so it is off until checked.
        public float Brake = 0.9f;           // braking used for planning, tiles per second squared (as the van's MaxBrake)
        public float CarHalfLength = 0.28f;  // half the car's length, in tiles (cars are 0.55 tiles long)

        [Tooltip("Width of the obstacle sensor in front of the car, in degrees (100 = 50 degrees either side of the heading).")]
        public float SensorConeDegrees = 100f;
        [Tooltip("How far the obstacle sensor reaches from the front of the car, in tiles (1 tile = 8 m).")]
        public float SensorRangeTiles = 1f;
        [Tooltip("Braking when an obstacle is in the sensor, in tiles per second squared (about 12 m/s squared).")]
        public float HardBrake = 1.5f;

        // Reused by every sensor check, so the physics query makes no garbage.
        private static readonly Collider[] SensorHits = new Collider[64];

        /// <summary>True while the car is hard braking for an obstacle in its sensor cone.</summary>
        public bool HardBraking { get; private set; }
        // Stops this far before the junction tile centre at a red light. Closer than the van (1.7, kept back so its
        // dashcam can see the light): 1.0 puts the car just before the crossing.
        public float StopLineTiles = 1.0f;

        [Tooltip("How many route tiles ahead a car looks for a leader and books crossings. The same at any speed.")]
        public int LookAheadTiles = 8;
        [Tooltip("Seconds a car may wait (not at a red light) before it books a crossing even when the exit is full. Stops the ring of queues that otherwise never clears.")]
        public float BoxPatienceSeconds = 4f;

        /// <summary>Seconds the car has been standing still, not counting red lights (TrafficSpawner moves it after a long wait).</summary>
        public float StuckSeconds { get; private set; }
        /// <summary>True while the car stands at a red light.</summary>
        public bool WaitingAtLight { get; private set; }
        /// <summary>Diagnostic: the route tiles from the one behind to five ahead, and the index of the current one.</summary>
        public string RouteText
        {
            get
            {
                var text = new System.Text.StringBuilder();
                for (int k = Math.Max(0, _index - 1); k < _route.Count && k <= _index + 5; k++)
                    text.Append(k == _index ? $"[{_route[k]}]" : _route[k].ToString());
                return text.ToString();
            }
        }

        // Diagnostics (read by the soak test): the speed caps of the last step, and the gap to the leader (NaN if none).
        public double LastBookingCap { get; private set; }
        public double LastFollowCap { get; private set; }
        public double LastLeaderGap { get; private set; }

        /// <summary>Why the car is stopped, for the log when TrafficSpawner moves it.</summary>
        public string WaitReason { get; private set; } = "";

        // IRoadUser: what the traffic table needs to know about this car.
        public Vector3 Position => transform.position;
        public Vector3 Heading { get { var forward = transform.forward; forward.y = 0f; return forward.normalized; } }
        public Vector2Int Tile => _route.Count > 0 ? _route[_index] : Vector2Int.zero;
        public double Speed => _speed;

        /// <summary>True once the car has crashed. A wrecked car no longer follows the traffic rules.</summary>
        public bool Wrecked { get; private set; }

        /// <summary>Seconds since the car crashed.</summary>
        public float WreckedSeconds { get; private set; }

        /// <summary>
        /// The car crashed: it stops where it is and stays on its lane (no physics, so it cannot tilt or slide off the
        /// road). It keeps its bookings and stays in the traffic table, so cars behind it stop behind it. TrafficSpawner
        /// calls Recover after WreckSeconds, and the car drives on from the same place.
        /// </summary>
        public void Wreck()
        {
            if (Wrecked) return;
            Wrecked = true;
            WreckedSeconds = 0f;
            _speed = 0;
            QueueDepth = -1;
            WaitingFor = null;
        }

        /// <summary>The wreck is cleared: the car drives on from its lane, under the normal traffic rules.</summary>
        public void Recover()
        {
            if (!Wrecked) return;
            Wrecked = false;
            WreckedSeconds = 0f;
        }

        /// <summary>
        /// True if another vehicle (a traffic car, a wreck or the van) is inside the sensor cone in front of this car.
        /// The cone starts at the front bumper and opens SensorConeDegrees wide, out to SensorRangeTiles. The distance
        /// is measured to the nearest point on the other vehicle's collider. The vehicle being followed is skipped,
        /// because the following rule (cap 2) already handles it.
        /// </summary>
        private bool ObstacleInSensor(IRoadUser leader)
        {
            float tile = Network.Layout.Tile;
            Vector3 heading = Heading;
            Vector3 front = Position + heading * (CarHalfLength * tile);
            float range = SensorRangeTiles * tile;
            float halfCone = SensorConeDegrees * 0.5f;
            int count = Physics.OverlapSphereNonAlloc(front, range, SensorHits);
            for (int i = 0; i < count; i++)
            {
                var hit = SensorHits[i];
                if (hit == null) continue;
                // Only vehicles count: the road, the crash floor and the buildings are not obstacles.
                object vehicle = (object)hit.GetComponentInParent<TrafficCar>() ?? hit.GetComponentInParent<DeliveryAgent>();
                if (vehicle == null || vehicle == (object)this || ReferenceEquals(vehicle, leader)) continue;

                // A car coming the other way is not in our path. Braking for it made two oncoming cars stop
                // and wait for each other for ever (a jam), so only cars going our way count.
                var otherTransform = ((Component)vehicle).transform;
                Vector3 otherHeading = otherTransform.forward;
                otherHeading.y = 0f;
                if (Vector3.Dot(heading, otherHeading.normalized) < -0.3f) continue;

                Vector3 nearest = hit.ClosestPoint(front);
                Vector3 offset = nearest - front;
                offset.y = 0f;
                float distance = offset.magnitude;
                if (distance > range) continue;
                if (distance < 0.0001f) return true;   // already touching the front
                if (Vector3.Angle(heading, offset) <= halfCone) return true;
            }
            return false;
        }

        /// <summary>Counts the seconds since the crash (called by TrafficSpawner).</summary>
        public void AddWreckedTime(float seconds)
        {
            WreckedSeconds += seconds;
        }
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
        private WheelSpin _wheelSpin;           // this car's wheels, found on the first move
        private System.Random _random;          // picks goals; seeded per car so runs repeat
        private bool _missingWarned;            // set after the one-time warning about a car that cannot pick a goal
        private float _patienceSeconds;         // seconds stopped for a reason other than a red light
        private float _stoppedSeconds;          // how long this car has been stopped (diagnostic log)
        private bool _stopLogged;               // the stop has already been logged
        private static int _stopLogCount;       // lines logged for stops, across all cars (capped)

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

        // No Update here: TrafficSpawner steps every car in a fixed order. If each car moved in its own Update, the
        // order between cars and the crash and stuck checks would change from run to run (a race).

        /// <summary>One simulation step of this car. Update calls it in Play mode; the soak test calls it directly.</summary>
        public void Step(float deltaTime)
        {
            if (Wrecked) return;   // a crashed car stands still until TrafficSpawner recovers it
            if (_route.Count < 2 || _occupancy == null) return;
            if (_index >= _route.Count - 6) ExtendRoute();

            // ahead: route tiles after the one the car is on, nearest first.
            var ahead = _route.GetRange(_index + 1, _route.Count - _index - 1);
            double stoppingTiles = _speed * _speed / (2d * Brake);
            // A fixed look-ahead, not one that grows with speed: a stopped car must see the same leaders and crossings
            // as a moving one, or it hesitates when it starts to move.
            int lookTiles = LookAheadTiles;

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
            // A platoon: the leader (same lane, same heading) is already inside the next crossing. Follow it through
            // instead of waiting for it to clear, so a green light releases a group of cars, not one car at a time.
            // leaderIndex is -1 when the leader shares this car's tile, so it must be checked before ahead[leaderIndex].
            bool joinLeader = leader != null && leaderIndex >= 0 && leaderIndex < ahead.Count && Vector3.Dot(leader.Heading, Heading) > 0.9f
                && _occupancy.IsConflict(ahead[leaderIndex]) && _occupancy.OwnerOf(ahead[leaderIndex]) == leader;
            if (leader != null && !joinLeader && !_occupancy.IsConflict(_route[_index])) _occupancy.ReleaseFrom(ahead, this, Math.Max(0, leaderIndex));   // never inside a crossing
            int bookTiles = leader != null && !joinLeader ? Math.Max(0, leaderIndex) : lookTiles;

            // limit: index in 'ahead' of the first tile the car may not drive onto.
            int limit = _occupancy.BookAhead(ahead, this, bookTiles,
                start => !IsSignalJunction(ahead[start]) || LightAllows(ahead, start, stoppingTiles), out bool atLight,
                joinLeader ? leader : null, _patienceSeconds >= BoxPatienceSeconds);
            string blockReason = _occupancy.LastBlockReason;
            var crossingBlocker = _occupancy.LastBlocker;

            // Speed cap 1: stop before the first tile it may not enter (at the stop line if it is a signal junction).
            double cap = SpeedLimit;
            double room = double.MaxValue;
            LastLeaderGap = leader != null ? gap : double.NaN;
            if (limit < ahead.Count)
            {
                // edge: from the car's centre to the near edge of ahead[limit], along the route.
                double edge = CurveLength(_index) - _along;
                for (int k = 0; k < limit; k++) edge += CurveLength(_index + 1 + k);
                room = edge - CarHalfLength - _occupancy.StandstillGap;
                if (IsSignalJunction(ahead[limit])) room = Math.Min(room, edge + 0.5 - StopLineTiles);
                cap = Math.Min(cap, room <= 0.01 ? 0d : Math.Sqrt(2d * Brake * room));
            }
            LastBookingCap = cap;
            // Speed cap 2: follow the vehicle in front.
            if (leader != null) cap = Math.Min(cap, _occupancy.SafeSpeed(this, leader, gap, Brake));
            LastFollowCap = cap;
            // Speed cap 3: an obstacle in the sensor cone (any vehicle except the one being followed, which cap 2 covers).
            // The obstacle sensor is off by default: it made cars brake one by one on green lines. Set ObstacleSensorOn to use it.
            HardBraking = ObstacleSensorOn && ObstacleInSensor(leader);
            if (HardBraking) cap = 0d;

            double decel = HardBraking ? HardBrake : 2d * Brake;
            // A car standing still while the car in front moves off uses LaunchAccel, so a queue starts without a long lag.
            // The speed cap from the car in front still applies, so it never closes faster than the leader allows.
            bool launching = _speed < 0.2 && leader != null && leader.Speed > 0.2;
            double accelNow = launching ? LaunchAccel : Accel;
            _speed = _speed < cap ? Math.Min(cap, _speed + accelNow * deltaTime) : Math.Max(cap, _speed - decel * deltaTime);

            bool stopped = _speed < 0.02;
            _patienceSeconds = stopped && !atLight ? _patienceSeconds + deltaTime : 0f;
            // Waiting for the right-hand rule on green counts as at-light, so it has its own timer. Without it a ring of
            // cars can wait for each other on green for ever.
            // Stopped behind a vehicle, and not inside a crossing it has booked: give back the crossings booked ahead. A car that
            // holds a crossing while it waits in a queue on the far side blocks everyone on the other road (a deadlock
            // seen in the soak test). It books again when the way is clear.
            // (A car that holds the tile it stands on is already inside its booked run, so it keeps the run.)
            if (stopped && leader != null && _occupancy.OwnerOf(_route[_index]) != this)
            {
                _occupancy.ReleaseFrom(ahead, this, 0);
            }
            WaitingAtLight = stopped && atLight;
            // Queued: first at a red light, or standing behind a vehicle that is itself queued. A queue waiting
            // for a light is normal traffic, so it does not count as stuck.
            QueueDepth = !stopped ? -1 : atLight ? 0 : RoadOccupancy.DepthBehind(leader ?? crossingBlocker);
            WaitingFor = stopped && !atLight ? leader ?? crossingBlocker : null;
            StuckSeconds = stopped && QueueDepth < 0 ? StuckSeconds + deltaTime : 0f;
            if (stopped)
                WaitReason = atLight ? "red light" : leader != null ? $"behind {leader.Name}" :
                             limit < ahead.Count ? $"waiting at {ahead[limit]}: {blockReason}" : "";

            // Diagnostic: log why a car has been stopped for 3 s (once per stop, at most 150 lines per run).
            if (stopped) _stoppedSeconds += deltaTime; else { _stoppedSeconds = 0f; _stopLogged = false; }
            if (stopped && !_stopLogged && _stoppedSeconds >= 3f && _stopLogCount < 150)
            {
                _stopLogged = true;
                _stopLogCount++;
                Debug.Log($"[Car] {name} stopped 3 s at {_route[_index]} (light {(atLight ? "red" : "not red")}), waiting for: {WaitReason}");
            }

            // Move along the curves; never onto a tile past the limit.
            double step = _speed * deltaTime;
            // Turn the wheels by the distance this frame (in tiles), before 'step' is used up below.
            if (_wheelSpin == null) _wheelSpin = GetComponentInChildren<WheelSpin>();
            if (_wheelSpin != null) _wheelSpin.Roll((float)step);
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
            // Not green, and standing still: a stopped car does not start into a crossing on red or amber.
            if (_speed < 0.05) return false;
            // distanceToLine: from the car's centre to its stop line before this junction.
            double distanceToLine = CurveLength(_index) - _along + boxStart + 0.5 - StopLineTiles;
            return stoppingTiles > distanceToLine + 0.05;
        }

        // ----- route -----

        /// <summary>
        /// Adds 'steps' tiles to the route by a random walk over legal steps. Inside a crossing the car keeps its heading
        /// when it can. On a road tile it may turn (about one time in four). It never turns round unless it is at a dead end.
        /// </summary>
        private void ExtendRandomStreets(int steps)
        {
            var current = _route[_route.Count - 1];
            var heading = current - _route[_route.Count - 2];
            var directions = new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };
            for (int step = 0; step < steps; step++)
            {
                var forward = current + heading;
                bool canGoOn = heading != Vector2Int.zero && Network.CanDrive(current, forward);
                Vector2Int next;
                if (canGoOn && (Network.IsJunctionTile(current) || _random.Next(4) != 0))
                {
                    next = forward;   // straight on: always in a crossing, usually on a road tile
                }
                else
                {
                    var options = new List<Vector2Int>();
                    foreach (var direction in directions)
                        if (direction != -heading && Network.CanDrive(current, current + direction)) options.Add(current + direction);
                    if (options.Count == 0)
                    {
                        // Dead end: the only way out is back the way it came.
                        if (!Network.CanDrive(current, current - heading)) break;
                        options.Add(current - heading);
                    }
                    next = options[_random.Next(options.Count)];
                }
                heading = next - current;
                current = next;
                _route.Add(current);
            }
        }

        /// <summary>Adds a route to a new random goal at the end of the current route.</summary>
        private void ExtendRoute()
        {
            // Without a random picker, a network, a layout or any road tile the car cannot choose a goal. Stop here
            // instead of throwing every frame (which freezes the car). The warning is logged once per car, and names
            // the missing piece so the cause can be found.
            bool hasLayout = Network != null && Network.Layout != null && Network.Layout.Roads != null;
            // A car with no random picker gets one seeded from its own ID, so it keeps finding goals.
            if (_random == null) _random = new System.Random(GetInstanceID());
            if (!hasLayout || Network.Layout.Roads.Count == 0)
            {
                if (!_missingWarned)
                {
                    _missingWarned = true;
                    Debug.LogWarning($"[Car] {name} cannot pick a goal: random {_random != null}, network {Network != null}, " +
                                     $"layout {Network != null && Network.Layout != null}, roads {hasLayout && Network.Layout.Roads.Count > 0}");
                }
                return;
            }
            // Traffic cars never turn inside a crossing. They wander the streets: at a crossing they keep straight on,
            // and they may turn on the road between crossings. Only the delivery van follows a planned route with turns.
            ExtendRandomStreets(40);
            // Keep the list short: drop tiles far behind the car.
            int drop = _index - 2;
            if (drop > 0) { _route.RemoveRange(0, drop); _index -= drop; }
        }

        private static readonly Vector2Int[] FourSteps = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

        /// <summary>True when the tile has fewer than two legal ways out (a dead end, or a one-way end).</summary>
        private bool IsDeadEnd(Vector2Int tile)
        {
            int exits = 0;
            foreach (var step in FourSteps)
                if (Network.CanDrive(tile, tile + step)) exits++;
            return exits < 2;
        }

        /// <summary>True when the path goes back to the tile it just came from at any point (a U-turn).</summary>
        private static bool HasUTurn(System.Collections.Generic.List<Vector2Int> path)
        {
            for (int k = 1; k < path.Count - 1; k++)
                if (path[k + 1] == path[k - 1]) return true;
            return false;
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
            // A junction box is 2 x 2 tiles, and a turn through it uses three of them (entry lane, corner, exit lane).
            // The arc enters and leaves on the lane centre lines, so it stays in the lane. Only a run longer than the
            // box would swing off the road, and those keep their own curves.
            if (last - first + 1 > 4) return false;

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
