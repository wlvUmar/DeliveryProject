using System;
using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Anything that drives on the roads: the van and the traffic cars. The traffic table uses these values to find
    /// the vehicle in front of another one.
    /// </summary>
    public interface IRoadUser
    {
        Vector3 Position { get; }       // centre of the vehicle, world units
        Vector3 Heading { get; }        // flat direction it faces
        Vector2Int Tile { get; }        // the road tile its centre is on
        double Speed { get; }           // tiles per second
        float HalfLength { get; }       // half its length, in tiles
        string Name { get; }            // for the log
        // Place in a queue that has a real cause: 0 = stopped at a red light or a delivery stop, 1 = right behind that
        // vehicle, and so on; -1 = not in such a queue. Counted from the cause, so a loop of vehicles each waiting
        // for the next (gridlock) has no cause: its count grows until MaxQueueDepth and then drops to -1 (stuck).
        int QueueDepth { get; }
    }

    /// <summary>
    /// The shared traffic table for the van and the traffic cars (Docs\15). Two rules keep vehicles apart without
    /// physics (the city has no colliders on purpose):
    ///   1. Car-following on normal road. A vehicle looks along its own route for the nearest vehicle in front
    ///      (the leader) and limits its speed so it can always stop behind it (SafeSpeed). The whole queue moves off
    ///      together on green, instead of one car at a time.
    ///   2. Booking at conflict tiles: places where two paths can meet (junction crossings, merges where two lanes
    ///      join, and two-way single-lane spurs). A run of conflict tiles is booked all at once, and only when there
    ///      is room after it, so two vehicles never meet inside it and nobody stops in a crossing.
    /// One table per RoadNetwork, kept as a component on the same object (see For).
    /// </summary>
    public class RoadOccupancy : MonoBehaviour
    {
        [Tooltip("Tiles past the exit of a crossing that must not hold a stopped vehicle before a car books the crossing (0 = off).")]
        public int ClearTilesPastExit = 0;
        [Tooltip("Gap kept to the vehicle in front when standing still, in tiles (0.12 tiles is about 1 m).")]
        public float StandstillGap = 0.12f;
        [Tooltip("Extra gap per unit of speed, in seconds (a time headway): faster means further apart.")]
        public float Headway = 0.5f;

        /// <summary>Longest queue counted as normal; a longer chain is treated as gridlock (see IRoadUser.QueueDepth).</summary>
        public const int MaxQueueDepth = 60;

        /// <summary>The queue depth of a vehicle stopped behind 'blocker': one more than the blocker's, or -1.</summary>
        public static int DepthBehind(IRoadUser blocker)
        {
            if (blocker == null || blocker.QueueDepth < 0 || blocker.QueueDepth >= MaxQueueDepth) return -1;
            return blocker.QueueDepth + 1;
        }

        private readonly Dictionary<Vector2Int, IRoadUser> _owners = new Dictionary<Vector2Int, IRoadUser>();   // booked conflict tiles
        private readonly List<IRoadUser> _users = new List<IRoadUser>();                                        // every vehicle
        private readonly Dictionary<Vector2Int, List<IRoadUser>> _onTile = new Dictionary<Vector2Int, List<IRoadUser>>();
        private int _onTileFrame = -1;                     // frame the per-tile lists were last built
        private readonly Dictionary<Vector2Int, bool> _conflict = new Dictionary<Vector2Int, bool>();   // cache for IsConflict
        private RoadNetwork _network;

        /// <summary>The traffic table of this network, created the first time it is asked for.</summary>
        public static RoadOccupancy For(RoadNetwork network)
        {
            var table = network.GetComponent<RoadOccupancy>();
            if (table == null) table = network.gameObject.AddComponent<RoadOccupancy>();
            // _network is not saved with the scene, so a table that already existed (for example one added outside
            // Play mode) has none yet: link it here, once.
            if (table._network == null)
            {
                table._network = network;
                network.OnNetworkChanged += table._conflict.Clear;   // a closure changes which tiles are conflicts
            }
            return table;
        }

        /// <summary>Every booked conflict tile and its owner (for the soak test).</summary>
        public IEnumerable<KeyValuePair<Vector2Int, IRoadUser>> Bookings => _owners;

        /// <summary>Number of booked conflict tiles (for the report).</summary>
        public int BookedCount => _owners.Count;

        /// <summary>Every vehicle on the road.</summary>
        public IReadOnlyList<IRoadUser> Users => _users;

        public void Register(IRoadUser user) { if (!_users.Contains(user)) _users.Add(user); }

        /// <summary>A vehicle was placed or moved by hand: rebuild the per-tile lists on the next question.</summary>
        public void Refresh() => _onTileFrame = -1;

        public void Unregister(IRoadUser user)
        {
            _users.Remove(user);
            ReleaseAll(user);
        }

        // ----- conflict tiles -----

        /// <summary>
        /// True where two paths can meet: a junction crossing (2 x 2 lattice area), a tile two lanes merge into
        /// (more than one tile can drive into it), or a two-way tile (a single-lane spur, both directions on one tile).
        /// Normal lane tiles are one-way with one way in, so vehicles on them can only follow each other.
        /// </summary>
        public bool IsConflict(Vector2Int tile)
        {
            if (_conflict.TryGetValue(tile, out bool cached)) return cached;
            bool conflict = TrafficSignals.IsSignalTile(tile);
            if (!conflict)
            {
                int waysIn = 0;
                foreach (var step in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                {
                    var neighbour = tile + step;
                    bool canEnter = _network.CanDrive(neighbour, tile);
                    if (canEnter) waysIn++;
                    if (canEnter && _network.CanDrive(tile, neighbour)) conflict = true;   // two-way
                }
                if (waysIn > 1) conflict = true;   // a merge
            }
            _conflict[tile] = conflict;
            return conflict;
        }

        // ----- bookings (conflict tiles only) -----

        /// <summary>Who has booked this conflict tile, or null.</summary>
        public IRoadUser OwnerOf(Vector2Int tile) => _owners.TryGetValue(tile, out var owner) ? owner : null;

        /// <summary>Why the last BookAhead call stopped before a conflict run (for the log), and who caused it.</summary>
        public string LastBlockReason { get; private set; } = "";
        public IRoadUser LastBlocker { get; private set; }

        public void Release(Vector2Int tile, IRoadUser who)
        {
            if (_owners.TryGetValue(tile, out var owner) && owner == who) _owners.Remove(tile);
        }

        /// <summary>Frees every tile 'who' has booked.</summary>
        public void ReleaseAll(IRoadUser who)
        {
            var mine = new List<Vector2Int>();
            foreach (var pair in _owners) if (pair.Value == who) mine.Add(pair.Key);
            foreach (var tile in mine) _owners.Remove(tile);
        }

        /// <summary>Frees every tile 'who' has booked except those in 'keep'.</summary>
        public void KeepOnly(IRoadUser who, ICollection<Vector2Int> keep)
        {
            var drop = new List<Vector2Int>();
            foreach (var pair in _owners) if (pair.Value == who && !keep.Contains(pair.Key)) drop.Add(pair.Key);
            foreach (var tile in drop) _owners.Remove(tile);
        }

        /// <summary>
        /// Goes along the route ahead and books each run of conflict tiles in reach (all of it or none of it).
        /// Returns the index in 'ahead' of the first tile the vehicle may NOT drive onto (ahead.Count if it may go on),
        /// and whether a light (mayEnter said no) or another vehicle stopped it.
        /// </summary>
        /// <param name="ahead">Route tiles after the one the vehicle is on, nearest first.</param>
        /// <param name="maxTiles">Only look this far ahead (stopping distance plus a margin).</param>
        /// <param name="mayEnter">Asked before a run is booked, with the index of its first tile; false at a red light.</param>
        /// <param name="ignoreExitRoom">True for a car that has waited too long (TrafficCar.BoxPatienceSeconds): it books the crossing even if the exit is full. Other vehicles still block it.</param>
        public int BookAhead(IList<Vector2Int> ahead, IRoadUser who, int maxTiles, Func<int, bool> mayEnter, out bool stoppedByLight, IRoadUser platoonLeader = null, bool ignoreExitRoom = false)
        {
            stoppedByLight = false;
            LastBlockReason = "";
            LastBlocker = null;
            int index = 0;
            while (index < ahead.Count && index < maxTiles)
            {
                if (!IsConflict(ahead[index])) { index++; continue; }
                // A run of conflict tiles: book it all, or stop before it.
                int runEnd = index;
                while (runEnd + 1 < ahead.Count && IsConflict(ahead[runEnd + 1])) runEnd++;
                // Booked only if EVERY tile of the run is mine. A run that is only partly mine (part was given
                // back) is checked and booked again tile by tile, or two vehicles can end up in one crossing.
                bool startedByMe = OwnerOf(ahead[index]) == who;
                bool allMine = true;
                for (int k = index; k <= runEnd; k++) if (OwnerOf(ahead[k]) != who) { allMine = false; break; }
                if (!allMine)
                {
                    // The light decides only before the vehicle has started booking this crossing.
                    if (!startedByMe && !mayEnter(index)) { stoppedByLight = true; LastBlockReason = "red light"; return index; }
                    for (int k = index; k <= runEnd; k++)
                    {
                        if (OwnerOf(ahead[k]) == who) continue;
                        var owner = OwnerOf(ahead[k]);
                        if (owner != null && owner == platoonLeader) continue;   // the car in front is already crossing: follow it through
                        // A moving car going the same way already holds the crossing: follow it through instead of
                        // stopping at the line (it is ahead on this route, so the following rule keeps the gap).
                        if (owner != null && owner != who && owner.Speed > 0.05 && Vector3.Dot(owner.Heading, who.Heading) > 0.9f) continue;
                        // A follower may follow its leader only through tiles the leader has booked. Booking a tile the
                        // leader has not reached yet made the two wait for each other (the gridlock in a crossing).
                        if (platoonLeader != null && owner == null) return Blocked(index, platoonLeader, $"waiting for {platoonLeader.Name} to book {ahead[k]}");
                        if (owner != null && owner != who) return Blocked(index, owner, $"{owner.Name} booked {ahead[k]}");
                        var inside = VehicleOn(ahead[k], who);   // someone still physically in it
                        if (inside != null && inside != platoonLeader) return Blocked(index, inside, $"{inside.Name} is in {ahead[k]}");
                    }
                    // Room after the run: the vehicle must fit behind whatever is on the exit tile.
                    if (runEnd + 1 < ahead.Count && !ignoreExitRoom)
                    {
                        // A vehicle longer than a tile also needs the tile after the exit, unless that is a crossing.
                        Vector2Int? afterExit = runEnd + 2 < ahead.Count && !IsConflict(ahead[runEnd + 2]) ? ahead[runEnd + 2] : (Vector2Int?)null;
                        var onExit = NoRoomAfter(ahead[runEnd], ahead[runEnd + 1], afterExit, who);
                        if (onExit != null) return Blocked(index, onExit, $"no room after the crossing ({onExit.Name} on {ahead[runEnd + 1]})");
                    }
                    // Two more tiles past the exit must not hold a stopped vehicle. A car that books a crossing and then
                    // stops inside it blocks the crossing for every other road user.
                    for (int k = runEnd + 2; !ignoreExitRoom && k < runEnd + 2 + ClearTilesPastExit && k < ahead.Count; k++)
                    {
                        foreach (var user in UsersOn(ahead[k]))
                            if (user != who && user.Speed < 0.3) return Blocked(index, user, $"{user.Name} stopped on {ahead[k]} past the crossing");
                    }
                    for (int k = index; k <= runEnd; k++) if (!_owners.ContainsKey(ahead[k])) _owners[ahead[k]] = who;   // a platoon follower shares the leader's booking
                }
                index = runEnd + 1;
            }
            // Stopped looking (maxTiles): the vehicle may drive on only up to the next conflict tile it has not booked.
            // Without this, a car following its leader closely (no booking reach) could trail it into a crossing.
            while (index < ahead.Count && (!IsConflict(ahead[index]) || OwnerOf(ahead[index]) == who)) index++;
            return index;
        }

        /// <summary>
        /// Gives back every booking of 'who' on ahead[from] and later. Used for tiles past the vehicle in front:
        /// only the first vehicle in a line may book the next crossing, or two vehicles can wait for each other.
        /// </summary>
        public void ReleaseFrom(IList<Vector2Int> ahead, IRoadUser who, int from)
        {
            int start = Math.Max(0, from);
            // Never split a crossing: if 'start' is in the middle of a run of conflict tiles, begin after that run.
            while (start > 0 && start < ahead.Count && IsConflict(ahead[start]) && IsConflict(ahead[start - 1])) start++;
            for (int k = start; k < ahead.Count && k < start + 12; k++) Release(ahead[k], who);
        }

        /// <summary>Gives back the conflict run starting at ahead[start] (the light changed and the vehicle can still stop).</summary>
        public void ReleaseRun(IList<Vector2Int> ahead, IRoadUser who, int start)
        {
            for (int k = start; k < ahead.Count && IsConflict(ahead[k]); k++) Release(ahead[k], who);
        }

        private int Blocked(int index, IRoadUser blocker, string reason)
        {
            LastBlocker = blocker;
            LastBlockReason = reason;
            return index;
        }

        /// <summary>A vehicle other than 'who' with its centre on this tile, or null.</summary>
        private IRoadUser VehicleOn(Vector2Int tile, IRoadUser who)
        {
            foreach (var user in UsersOn(tile)) if (user != who) return user;
            return null;
        }

        /// <summary>
        /// 'who' fits on the exit tile after a conflict run if every vehicle on it is at least one length of 'who'
        /// plus the standstill gap past the edge between the run and the exit. Returns the vehicle in the way, or null.
        /// </summary>
        private IRoadUser NoRoomAfter(Vector2Int lastRunTile, Vector2Int exit, Vector2Int? afterExit, IRoadUser who)
        {
            var layout = _network.Layout;
            Vector3 edge = (layout.WorldOf(lastRunTile) + layout.WorldOf(exit)) * 0.5f;
            // Room the vehicle needs past the edge: its length plus the standstill gap. When only the exit tile is
            // free to stand on (a crossing follows it), it can never need more than that one tile.
            float needed = 2f * who.HalfLength + StandstillGap;
            if (afterExit == null) needed = Mathf.Min(needed, 1f);
            foreach (var tile in afterExit == null ? new[] { exit } : new[] { exit, afterExit.Value })
            foreach (var user in UsersOn(tile))
            {
                if (user == who) continue;
                float rearPastEdge = Flat(user.Position - edge).magnitude / layout.Tile - user.HalfLength;
                if (rearPastEdge < needed) return user;
            }
            return null;
        }

        // ----- following -----

        /// <summary>Vehicles whose centre is on this tile (lists rebuilt once per frame).</summary>
        public List<IRoadUser> UsersOn(Vector2Int tile)
        {
            if (_onTileFrame != TrafficSignals.FrameNumber())
            {
                foreach (var list in _onTile.Values) list.Clear();
                foreach (var user in _users)
                {
                    if (user == null) continue;
                    if (!_onTile.TryGetValue(user.Tile, out var list)) _onTile[user.Tile] = list = new List<IRoadUser>();
                    list.Add(user);
                }
                _onTileFrame = TrafficSignals.FrameNumber();
            }
            return _onTile.TryGetValue(tile, out var found) ? found : Empty;
        }
        private static readonly List<IRoadUser> Empty = new List<IRoadUser>();

        /// <summary>
        /// The nearest vehicle in front of 'me' on my route: on my own tile (only if it is ahead of me), or on one of
        /// the next 'maxTiles' route tiles. Returns null if the road ahead is clear. 'gap' is bumper to bumper, in tiles.
        /// </summary>
        public IRoadUser FindLeader(IRoadUser me, IList<Vector2Int> ahead, int maxTiles, out double gap, out int leaderIndex)
        {
            gap = double.MaxValue;
            leaderIndex = int.MaxValue;   // index in 'ahead' of the leader's tile (-1: on my own tile)
            float tile = _network.Layout.Tile;
            for (int k = -1; k < ahead.Count && k < maxTiles; k++)
            {
                var onTile = UsersOn(k < 0 ? me.Tile : ahead[k]);
                IRoadUser nearest = null;
                double nearestDistance = double.MaxValue;
                foreach (var user in onTile)
                {
                    if (user == me) continue;
                    Vector3 offset = Flat(user.Position - me.Position);
                    // Behind me: skip, on any tile. A route that U-turns (dead end) passes back through tiles behind
                    // the vehicle, and counting the cars there made two cars each wait for the other.
                    if (Vector3.Dot(offset, me.Heading) <= 0f) continue;
                    // A vehicle coming the other way is never the one in front. On a shared two-way tile, two cars that
                    // each take the other for their leader wait for each other for ever (found in the soak test). The
                    // booking and the occupancy checks keep two vehicles off one tile.
                    if (Vector3.Dot(me.Heading, user.Heading) < -0.5f) continue;
                    // Two vehicles crossing at an angle can each be "ahead" of the other; then both would wait for
                    // ever. A fixed tie-break (registration order) lets exactly one of them go first.
                    if (Vector3.Dot(-offset, user.Heading) > 0f && _users.IndexOf(me) < _users.IndexOf(user)) continue;
                    double distance = offset.magnitude / tile;
                    if (distance < nearestDistance) { nearestDistance = distance; nearest = user; }
                }
                if (nearest != null)
                {
                    gap = nearestDistance - me.HalfLength - nearest.HalfLength;
                    leaderIndex = k;
                    return nearest;
                }
            }
            return null;
        }

        /// <summary>
        /// The highest speed from which 'me' can still stop behind the leader if the leader brakes:
        /// v = sqrt(vLeader^2 + 2 a d), where d is the gap minus the standstill gap and a time headway.
        /// vLeader counts only the part of the leader's speed along my direction (a car crossing in front counts as 0).
        /// </summary>
        public double SafeSpeed(IRoadUser me, IRoadUser leader, double gap, double brake)
        {
            double leaderAlong = leader.Speed * Math.Max(0f, Vector3.Dot(leader.Heading, me.Heading));
            double room = gap - StandstillGap - Headway * me.Speed;
            if (gap <= StandstillGap) return 0d;
            return Math.Sqrt(Math.Max(0d, leaderAlong * leaderAlong + 2d * brake * room));
        }

        private static Vector3 Flat(Vector3 vector) => new Vector3(vector.x, 0f, vector.z);
    }
}
