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
    /// Terms used below:
    ///   - Node: one place on the map (the depot or a stop). Nodes are numbered 0, 1, 2 ...
    ///   - Leg: the trip between two nodes. Its cost is the road distance between them.
    ///   - Tour: a list of nodes that visits every node once and returns to where it started.
    ///   - Pheromone trail: a number stored for every leg. A higher number means good tours used that leg.
    ///   - Evaporation: each round every trail value is multiplied by (1 - rho), so old trail fades away.
    ///   - Deposit: each ant adds Q / tourLength to every leg it used. Shorter tours add more trail.
    ///   - Choice weight: (trail ^ alpha) x ((1 / cost) ^ beta). In textbook ACO this is a probability
    ///     for a random choice. The workshop version always takes the node with the highest weight.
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

        /// <summary>Raised at the end of each round with the round number and the best tour length so far.</summary>
        public event Action<int, double> OnRound;

        /// <summary>
        /// Raised at the end of each round with the round number, the trail on every leg and the best tour so far.
        /// For the ACO view (V key) only: listeners must copy what they need and not change the arrays.
        /// It does not change how the ants choose or how the trail is updated.
        /// </summary>
        public event Action<int, double[,], List<int>> OnTrailUpdated;
        // Every ant's tour in a round (node order, not yet rotated), for the ant debug view.
        public event Action<int, List<List<int>>> OnRoundTours;

        // Shortest tour found so far, as node indices. Starts and ends at the depot.
        public List<int> BestTour { get; private set; } = new List<int>();
        // Length of BestTour (sum of its leg distances). Infinity until a tour is found.
        public double BestLength { get; private set; } = double.PositiveInfinity;
        // How long the last Solve call took, in milliseconds.
        public long ElapsedMilliseconds { get; private set; }

        // Random number generator used to pick each ant's start node.
        private readonly Random _random;

        /// <summary>
        /// Creates the optimiser. Pass a seed to get the same random start nodes, and so the same result, every run.
        /// </summary>
        public AntColonyOptimizer(int? seed = null)
        {
            _random = seed.HasValue ? new Random(seed.Value) : new Random();
        }

        /// <summary>
        /// Returns the best closed tour found. The tour starts and ends at <paramref name="start"/>.
        /// Runs Rounds rounds. In each round RoutesPerRound ants build a tour, then the trail is updated.
        /// </summary>
        /// <param name="distance">Cost matrix: distance[a, b] is the road distance from node a to node b. Infinity means no road.</param>
        /// <param name="start">The depot node. Every returned tour begins and ends here.</param>
        public List<int> Solve(double[,] distance, int start = 0)
        {
            int nodeCount = distance.GetLength(0);
            if (nodeCount < 3) throw new ArgumentException("TSP needs at least 3 nodes.");
            if (distance.GetLength(1) != nodeCount) throw new ArgumentException("Distance matrix must be square.");

            // Pheromone trail matrix: trail[a, b] is the trail on the leg from a to b.
            var trail = new double[nodeCount, nodeCount];
            for (int from = 0; from < nodeCount; from++)
                for (int to = 0; to < nodeCount; to++)
                    trail[from, to] = InitialTrail;

            BestTour = new List<int>();
            BestLength = double.PositiveInfinity;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            for (int round = 0; round < Rounds; round++)
            {
                // Every valid tour built in this round, with its length. Used for the deposit step.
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
                    // Deposit: Q / tourLength. A shorter tour leaves more trail on its legs.
                    double deposit = TrailDepositAmount / length;
                    for (int leg = 0; leg < tour.Count - 1; leg++)
                    {
                        int from = tour[leg], to = tour[leg + 1];
                        trail[from, to] += deposit;
                        trail[to, from] += deposit;
                    }
                }

                OnRoundTours?.Invoke(round, roundTours.Select(entry => entry.tour).ToList());
                OnRound?.Invoke(round, BestLength);
                OnTrailUpdated?.Invoke(round, trail, BestTour);
            }

            stopwatch.Stop();
            ElapsedMilliseconds = stopwatch.ElapsedMilliseconds;
            return BestTour;
        }

        /// <summary>
        /// Builds one closed tour from <paramref name="antStart"/> by always choosing the best unvisited node.
        /// Returns an empty list if the ant gets stuck (no reachable unvisited node).
        /// The returned list repeats the start node at the end, so it is a closed tour.
        /// </summary>
        private List<int> BuildTour(double[,] distance, double[,] trail, int antStart)
        {
            int nodeCount = distance.GetLength(0);
            // visited[n] is true once the ant has been to node n (the ant's memory).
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
        /// The order of the nodes around the loop does not change, so the length stays the same.
        /// Returns an empty list if <paramref name="start"/> is not in the tour.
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
        /// Standard ACO rule: the next node is picked at random, with a chance proportional to
        /// (trail ^ alpha) x (1 / distance ^ beta). Returns -1 if no node can be reached.
        /// 1 / distance is called the visibility: nearer nodes score higher, so they are picked more often.
        /// (Picking the single best node every time made every ant build the same tour, which stopped at 350.)
        /// </summary>
        private int ChooseNextNode(double[,] distance, double[,] trail, bool[] visited, int current)
        {
            int nodeCount = visited.Length;
            var candidates = new List<int>();
            var weights = new List<double>();
            double total = 0;
            for (int candidate = 0; candidate < nodeCount; candidate++)
            {
                if (visited[candidate]) continue;
                double legLength = distance[current, candidate];
                if (double.IsInfinity(legLength) || legLength <= 0) continue;
                // Choice weight: trail on this leg (raised to alpha) times visibility (raised to beta).
                double weight = Math.Pow(trail[current, candidate], TrailWeight) *
                                Math.Pow(1.0 / legLength, DistanceWeight);
                candidates.Add(candidate);
                weights.Add(weight);
                total += weight;
            }
            if (candidates.Count == 0) return -1;
            // Roulette wheel: a node is picked with probability proportional to its weight, so the ants
            // explore other routes instead of all following the single strongest trail.
            double pick = _random.NextDouble() * total;
            double running = 0;
            for (int index = 0; index < candidates.Count; index++)
            {
                running += weights[index];
                if (running >= pick) return candidates[index];
            }
            return candidates[candidates.Count - 1];
        }

        /// <summary>
        /// Adds up the distance of every leg in the tour. Returns infinity if any leg has no road.
        /// </summary>
        public static double TourLength(double[,] distance, IList<int> tour)
        {
            double total = 0;
            for (int leg = 0; leg < tour.Count - 1; leg++)
            {
                double legLength = distance[tour[leg], tour[leg + 1]];
                if (double.IsInfinity(legLength)) return double.PositiveInfinity;
                total += legLength;
            }
            return total;
        }
    }
}
