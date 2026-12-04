using System;
using System.Collections.Generic;
using System.Linq;

namespace DeliveryRouting
{
    /// <summary>
    /// Ant Colony Optimisation for the travelling salesperson problem.
    /// Base: the module workshop example (ACOCON / ACOAnt / ACOConnection).
    ///   - Each ant starts at a random node and remembers the nodes it has visited.
    ///   - The next node is the one with the highest pheromone x visibility value.
    ///   - After each round, pheromone evaporates, then each ant adds Q / tourLength to every leg of its tour.
    /// Extension for the delivery app:
    ///   - Each closed tour is rotated so it starts and ends at the depot (the first node).
    ///   - The deposit constant Q is set in road-tile units, not the workshop's Unity units.
    /// </summary>
    public class AntColonyOptimizer
    {
        // Ants per round (workshop: TotalNumAnts).
        public int RoutesPerRound = 20;

        // Rounds to run (workshop: IterationThreshold).
        public int Rounds = 100;

        // Alpha: how much the pheromone trail matters (workshop: 1.0).
        public double TrailWeight = 1.0;

        // Beta: how much the distance matters (workshop: 1.0).
        public double DistanceWeight = 1.0;

        // Rho: share of the trail that evaporates each round (workshop: 0.5).
        public double TrailDecayRate = 0.5;

        // Q: each ant adds Q / tourLength to every leg of its tour. Set in road-tile units.
        public double TrailDepositAmount = 100.0;

        // Trail on every leg at the start (workshop: 1.0).
        public double InitialTrail = 1.0;

        public event Action<int, double> OnRound;

        public List<int> BestTour { get; private set; } = new List<int>();
        public double BestLength { get; private set; } = double.PositiveInfinity;
        public long ElapsedMilliseconds { get; private set; }

        private readonly Random _random;

        public AntColonyOptimizer(int? seed = null)
        {
            _random = seed.HasValue ? new Random(seed.Value) : new Random();
        }

        /// <summary>
        /// Returns the best closed tour found. The tour starts and ends at <paramref name="start"/>.
        /// </summary>
        public List<int> Solve(double[,] distance, int start = 0)
        {
            int nodeCount = distance.GetLength(0);
            if (nodeCount < 3) throw new ArgumentException("TSP needs at least 3 nodes.");
            if (distance.GetLength(1) != nodeCount) throw new ArgumentException("Distance matrix must be square.");

            var trail = new double[nodeCount, nodeCount];
            for (int from = 0; from < nodeCount; from++)
                for (int to = 0; to < nodeCount; to++)
                    trail[from, to] = InitialTrail;

            BestTour = new List<int>();
            BestLength = double.PositiveInfinity;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            for (int round = 0; round < Rounds; round++)
            {
                var roundTours = new List<(List<int> tour, double length)>();

                for (int routeIndex = 0; routeIndex < RoutesPerRound; routeIndex++)
                {
                    // Workshop: each ant starts at a random node.
                    int antStart = _random.Next(nodeCount);
                    var tour = BuildTour(distance, trail, antStart);
                    if (tour.Count == 0) continue;

                    // Extension: rotate the closed tour so it begins and ends at the depot.
                    tour = RotateToStart(tour, start);
                    double length = TourLength(distance, tour);
                    if (double.IsInfinity(length)) continue;
                    roundTours.Add((tour, length));

                    if (length < BestLength)
                    {
                        BestLength = length;
                        BestTour = new List<int>(tour);
                    }
                }

                // Workshop: evaporate the whole trail first.
                for (int from = 0; from < nodeCount; from++)
                    for (int to = 0; to < nodeCount; to++)
                        trail[from, to] *= (1.0 - TrailDecayRate);

                // Workshop: then every ant adds Q / L on each leg it travelled.
                foreach (var (tour, length) in roundTours)
                {
                    double deposit = TrailDepositAmount / length;
                    for (int k = 0; k < tour.Count - 1; k++)
                    {
                        int from = tour[k], to = tour[k + 1];
                        trail[from, to] += deposit;
                        trail[to, from] += deposit;
                    }
                }

                OnRound?.Invoke(round, BestLength);
            }

            stopwatch.Stop();
            ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
            return BestTour;
        }

        /// <summary>
        /// Builds one closed tour from <paramref name="antStart"/> by always choosing the best unvisited node.
        /// Returns an empty list if the ant gets stuck (no reachable unvisited node).
        /// </summary>
        private List<int> BuildTour(double[,] distance, double[,] trail, int antStart)
        {
            int nodeCount = distance.GetLength(0);
            var visited = new bool[nodeCount];
            var tour = new List<int>(nodeCount + 1) { antStart };
            visited[antStart] = true;
            int current = antStart;

            for (int step = 1; step < nodeCount; step++)
            {
                int next = ChooseNextNode(distance, trail, visited, current);
                if (next < 0) return new List<int>();
                tour.Add(next);
                visited[next] = true;
                current = next;
            }

            tour.Add(antStart);
            return tour;
        }

        /// <summary>
        /// Returns the same closed tour, starting and ending at <paramref name="start"/>.
        /// </summary>
        private static List<int> RotateToStart(List<int> closedTour, int start)
        {
            var cycle = closedTour.Take(closedTour.Count - 1).ToList();
            int index = cycle.IndexOf(start);
            if (index < 0) return new List<int>();

            var rotated = cycle.Skip(index).Concat(cycle.Take(index)).ToList();
            rotated.Add(start);
            return rotated;
        }

        /// <summary>
        /// Workshop rule: the next node is the unvisited node with the highest
        /// (trail ^ alpha) x (1 / distance ^ beta). Returns -1 if no node can be reached.
        /// </summary>
        private int ChooseNextNode(double[,] distance, double[,] trail, bool[] visited, int current)
        {
            int nodeCount = visited.Length;
            int best = -1;
            double bestWeight = double.NegativeInfinity;

            for (int candidate = 0; candidate < nodeCount; candidate++)
            {
                if (visited[candidate]) continue;
                double legLength = distance[current, candidate];
                if (double.IsInfinity(legLength) || legLength <= 0) continue;

                double weight = Math.Pow(trail[current, candidate], TrailWeight) *
                                Math.Pow(1.0 / legLength, DistanceWeight);
                if (weight > bestWeight)
                {
                    bestWeight = weight;
                    best = candidate;
                }
            }

            return best;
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
