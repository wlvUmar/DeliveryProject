using System;
using System.Collections.Generic;

namespace DeliveryRouting
{
    /// <summary>What a node in the plan does when the van reaches it (Docs\14).</summary>
    public enum PlanKind { Here, Warehouse, Delivery, Pickup }

    /// <summary>
    /// Ant Colony Optimisation for the van's route with a load limit (Docs\14, S4).
    ///   Base (module workshop, AntColonyOptimizer): each ant moves to the node with the highest
    ///   pheromone x visibility value, where visibility = 1 / distance; pheromone evaporates, then each
    ///   ant adds Q / length on the legs of its tour.
    ///   Extension 1: an ant may only move to a node that keeps the load legal:
    ///     - a delivery needs a parcel on board;
    ///     - a pickup needs room for its parcels;
    ///     - a warehouse is useful if it has parcels to unload, or room and stock to load;
    ///     - once every stop is done and the van is empty, the only move is to the end node.
    ///   Extension 2: with a small chance (ExploreChance) the ant picks at random, weighted by the same
    ///   values. Without it, the highest-value rule gives every ant the same route.
    /// Nodes are indexed 0..n-1. Node 'start' is where the ant begins, node 'end' is where it must finish.
    /// </summary>
    public class CapacitatedAco
    {
        public int RoutesPerRound = 25;
        public int Rounds = 120;
        public double TrailWeight = 1.0;        // alpha
        public double DistanceWeight = 1.0;     // beta
        public double TrailDecayRate = 0.5;     // rho
        public double TrailDepositAmount = 100.0; // Q, in road-tile units
        public double InitialTrail = 1.0;
        public double ExploreChance = 0.1;
        public int Capacity = 10;               // parcels the van can carry (deliveries and returns together)
        public int PickupParcels = 2;           // parcels picked up at a pickup stop

        public List<int> BestTour { get; private set; } = new List<int>();
        public double BestLength { get; private set; } = double.PositiveInfinity;
        public long ElapsedMilliseconds { get; private set; }

        private readonly Random _random;

        public CapacitatedAco(int seed)
        {
            _random = new Random(seed);
        }

        /// <summary>
        /// Returns the best feasible route as node indices, starting at 'start' and ending at 'end'.
        /// d0 and r0 are the parcels on board at the start (deliveries, returns). stock0 is the stock of each
        /// warehouse node (ignored for other nodes). The caller has already done any loading at the start.
        /// Returns null if no ant finds a feasible route.
        /// </summary>
        public List<int> Solve(double[,] distance, PlanKind[] kind, int start, int end, int d0, int r0, int[] stock0)
        {
            int n = kind.Length;
            if (n < 2) throw new ArgumentException("Need at least a start and one more node.");
            var trail = new double[n, n];
            for (int a = 0; a < n; a++)
                for (int b = 0; b < n; b++)
                    trail[a, b] = InitialTrail;

            BestTour = new List<int>();
            BestLength = double.PositiveInfinity;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            for (int round = 0; round < Rounds; round++)
            {
                var roundTours = new List<(List<int> tour, double length)>();
                for (int ant = 0; ant < RoutesPerRound; ant++)
                {
                    var tour = BuildTour(distance, trail, kind, start, end, d0, r0, stock0);
                    if (tour == null) continue;
                    double length = TourLength(distance, tour);
                    if (double.IsInfinity(length)) continue;
                    roundTours.Add((tour, length));
                    if (length < BestLength)
                    {
                        BestLength = length;
                        BestTour = new List<int>(tour);
                    }
                }

                // Workshop order: evaporate first, then every ant deposits Q / length on each leg it travelled.
                for (int a = 0; a < n; a++)
                    for (int b = 0; b < n; b++)
                        trail[a, b] *= (1.0 - TrailDecayRate);
                foreach (var (tour, length) in roundTours)
                {
                    double deposit = TrailDepositAmount / length;
                    for (int k = 0; k < tour.Count - 1; k++)
                    {
                        trail[tour[k], tour[k + 1]] += deposit;
                        trail[tour[k + 1], tour[k]] += deposit;
                    }
                }
            }

            stopwatch.Stop();
            ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
            return BestTour.Count == 0 ? null : BestTour;
        }

        /// <summary>One ant's route. Returns null if the ant gets stuck with stops left.</summary>
        private List<int> BuildTour(double[,] distance, double[,] trail, PlanKind[] kind, int start, int end,
                                    int d0, int r0, int[] stock0)
        {
            int n = kind.Length;
            var visited = new bool[n];
            var stock = (int[])stock0.Clone();
            int deliveries = d0, returns = r0;
            int stopsLeft = 0;
            for (int i = 0; i < n; i++)
                if (kind[i] == PlanKind.Delivery || kind[i] == PlanKind.Pickup) stopsLeft++;

            var path = new List<int> { start };
            int current = start;
            bool moved = false;
            int moves = 0;

            while (true)
            {
                if (stopsLeft == 0 && returns == 0 && current == end && moved) break;   // finished
                if (++moves > 4 * n + 8) return null;                                    // safety: no endless loops

                int chosen = -1;
                double best = double.NegativeInfinity;
                var options = new List<int>();
                var weights = new List<double>();
                double total = 0;
                for (int j = 0; j < n; j++)
                {
                    if (j == current) continue;
                    if (!Feasible(j, kind, visited, stock, deliveries, returns, stopsLeft, end)) continue;
                    double legLength = distance[current, j];
                    if (double.IsInfinity(legLength) || legLength <= 0) continue;

                    double w = Math.Pow(trail[current, j], TrailWeight) * Math.Pow(1.0 / legLength, DistanceWeight);
                    options.Add(j);
                    weights.Add(w);
                    total += w;
                    if (w > best)
                    {
                        best = w;
                        chosen = j;
                    }
                }
                if (options.Count == 0) return null;

                // Extension 2: sometimes pick at random, weighted, so the ants do not all take the same route.
                if (_random.NextDouble() < ExploreChance)
                {
                    double pick = _random.NextDouble() * total;
                    double running = 0;
                    chosen = options[options.Count - 1];
                    for (int k = 0; k < options.Count; k++)
                    {
                        running += weights[k];
                        if (pick <= running) { chosen = options[k]; break; }
                    }
                }

                Apply(chosen, kind, visited, stock, ref deliveries, ref returns, ref stopsLeft, end);
                path.Add(chosen);
                current = chosen;
                moved = true;
            }
            return path;
        }

        /// <summary>True if the van may move to node j now, keeping the load legal.</summary>
        private bool Feasible(int j, PlanKind[] kind, bool[] visited, int[] stock, int deliveries, int returns, int stopsLeft, int end)
        {
            if (stopsLeft == 0 && returns == 0 && j == end) return true;   // the way home
            switch (kind[j])
            {
                case PlanKind.Delivery:
                    return !visited[j] && deliveries >= 1;
                case PlanKind.Pickup:
                    return !visited[j] && deliveries + returns + PickupParcels <= Capacity;
                case PlanKind.Warehouse:
                    if (stopsLeft == 0) return j == end;                                    // only the way home
                    return returns > 0 || LoadAmount(j, kind, visited, stock, deliveries) > 0;
                default:
                    return false;
            }
        }

        /// <summary>
        /// How many deliveries the van takes at a warehouse: up to capacity, up to the stock, and no more than the
        /// remaining delivery stops need. Taking more would leave parcels nothing can use (the pickups would not fit).
        /// </summary>
        public static int LoadAmount(int j, PlanKind[] kind, bool[] visited, int[] stock, int deliveries, int capacity)
        {
            int pending = 0;
            for (int i = 0; i < kind.Length; i++)
                if (kind[i] == PlanKind.Delivery && !visited[i]) pending++;
            int take = Math.Min(capacity - deliveries, Math.Min(stock[j], pending - deliveries));
            return Math.Max(0, take);
        }

        private int LoadAmount(int j, PlanKind[] kind, bool[] visited, int[] stock, int deliveries)
        {
            return LoadAmount(j, kind, visited, stock, deliveries, Capacity);
        }

        /// <summary>Applies what the van does at node j. Must match DeliveryAgent.Arrive exactly.</summary>
        private void Apply(int j, PlanKind[] kind, bool[] visited, int[] stock, ref int deliveries, ref int returns,
                           ref int stopsLeft, int end)
        {
            switch (kind[j])
            {
                case PlanKind.Delivery:
                    deliveries -= 1;
                    visited[j] = true;
                    stopsLeft--;
                    break;
                case PlanKind.Pickup:
                    returns += PickupParcels;
                    visited[j] = true;
                    stopsLeft--;
                    break;
                case PlanKind.Warehouse:
                    stock[j] += returns;
                    returns = 0;
                    if (stopsLeft == 0 && j == end)
                    {
                        // Final visit: leftover parcels go back into stock.
                        stock[j] += deliveries;
                        deliveries = 0;
                    }
                    else
                    {
                        int take = LoadAmount(j, kind, visited, stock, deliveries, Capacity);
                        deliveries += take;
                        stock[j] -= take;
                    }
                    break;
            }
        }

        public static double TourLength(double[,] distance, IList<int> tour)
        {
            double total = 0;
            for (int k = 0; k < tour.Count - 1; k++)
            {
                double legLength = distance[tour[k], tour[k + 1]];
                if (double.IsInfinity(legLength)) return double.PositiveInfinity;
                total += legLength;
            }
            return total;
        }
    }
}
