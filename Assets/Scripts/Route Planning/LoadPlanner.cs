using System;
using System.Collections.Generic;

namespace DeliveryRouting
{
    /// <summary>What a node in the plan does when the van reaches it (Docs\14).</summary>
    public enum PlanKind { Here, Warehouse, Delivery, Pickup }

    /// <summary>
    /// Extension to the workshop ACO (Docs\14). This is NOT part of the ACO.
    /// The workshop ACO (AntColonyOptimizer) chooses the order of the stops. This class then walks that order
    /// with the van's load and adds a warehouse visit only where the van needs one:
    ///   - before a delivery, if no parcel is on board: go to the nearest warehouse with stock and load;
    ///   - before a pickup, if the parcels would not fit: go to the nearest warehouse and unload the returns.
    /// The order of the stops chosen by the ACO is kept. The only exception: a pickup that still does not fit
    /// after unloading is moved to just after the next delivery (which frees one place).
    /// The warehouse arithmetic must match DeliveryAgent.VisitWarehouse.
    /// </summary>
    public class LoadPlanner
    {
        public int Capacity = 10;        // parcels the van can carry (deliveries and returns together)
        public int PickupParcels = 2;    // parcels collected at a pickup stop

        /// <summary>Stops the planner could not serve (no warehouse has stock). Filled by Plan.</summary>
        public List<int> Unserved { get; } = new List<int>();

        /// <summary>
        /// Returns the full visit order as node indices: the stops in the ACO order with warehouse visits added,
        /// ending with 'end' (the depot). The start node is not included.
        /// distance: road distance between every pair of nodes. kind: what each node is.
        /// stock: parcels in each warehouse node now (ignored for other nodes). deliveriesOnBoard, returnsOnBoard: parcels on board now.
        /// </summary>
        /// <param name="start">Node the van is at now.</param>
        /// <param name="end">Node the plan finishes at (the depot).</param>
        /// <param name="stopOrder">Delivery and pickup stops in the order the ACO chose.</param>
        /// <param name="deliveriesOnBoard">Parcels on the van now that are waiting to be delivered.</param>
        /// <param name="returnsOnBoard">Parcels on the van now that were collected at pickups and must go back to a warehouse.</param>
        public List<int> Plan(double[,] distance, PlanKind[] kind, int start, int end, List<int> stopOrder,
                              int deliveriesOnBoard, int returnsOnBoard, int[] stock)
        {
            Unserved.Clear();
            var stockNow = (int[])stock.Clone();          // copy, so the planning does not change the caller's stock
            var remaining = new List<int>(stopOrder);     // stops not yet served, in order
            var result = new List<int>();                 // the plan being built
            int deliveries = deliveriesOnBoard, returns = returnsOnBoard;   // simulated load as the van moves
            int current = start;                          // node the van would be at in the plan
            int moves = 0;                                // loop counter for the safety limit

            while (remaining.Count > 0)
            {
                if (++moves > 10 * (stopOrder.Count + 2)) break;   // safety: never loop forever
                int stop = remaining[0];

                if (kind[stop] == PlanKind.Delivery && deliveries == 0)
                {
                    int warehouse = NearestWarehouse(distance, kind, current, stockNow, needStock: true);
                    if (warehouse < 0)
                    {
                        Unserved.Add(stop);        // no warehouse has a parcel for this stop
                        remaining.RemoveAt(0);
                        continue;
                    }
                    Visit(warehouse, kind, remaining, stockNow, ref deliveries, ref returns);
                    result.Add(warehouse);
                    current = warehouse;
                    continue;                      // check the same stop again with the new load
                }

                if (kind[stop] == PlanKind.Pickup && deliveries + returns + PickupParcels > Capacity)
                {
                    if (returns > 0)
                    {
                        int warehouse = NearestWarehouse(distance, kind, current, stockNow, needStock: false);
                        if (warehouse >= 0)
                        {
                            Visit(warehouse, kind, remaining, stockNow, ref deliveries, ref returns);
                            result.Add(warehouse);
                            current = warehouse;
                            if (deliveries + returns + PickupParcels <= Capacity) continue;
                        }
                    }
                    // Still no room: do this pickup after the next delivery in the order.
                    int nextDelivery = remaining.FindIndex(1, node => kind[node] == PlanKind.Delivery);
                    if (nextDelivery < 0)
                    {
                        Unserved.Add(stop);
                        remaining.RemoveAt(0);
                        continue;
                    }
                    remaining.RemoveAt(0);
                    remaining.Insert(nextDelivery, stop);
                    continue;
                }

                // Serve the stop.
                if (kind[stop] == PlanKind.Delivery) deliveries--;
                else if (kind[stop] == PlanKind.Pickup) returns += PickupParcels;
                result.Add(stop);
                remaining.RemoveAt(0);
                current = stop;
            }

            result.Add(end);
            return result;
        }

        /// <summary>
        /// Unload the returns, then load deliveries: up to capacity, up to the stock, and no more than the
        /// remaining delivery stops need. Same rule as DeliveryAgent.VisitWarehouse.
        /// </summary>
        private void Visit(int warehouse, PlanKind[] kind, List<int> remaining, int[] stock, ref int deliveries, ref int returns)
        {
            stock[warehouse] += returns;
            returns = 0;
            int pending = 0;   // delivery stops still left in the plan
            foreach (int node in remaining)
                if (kind[node] == PlanKind.Delivery) pending++;
            // Parcels to load: the smallest of free space, warehouse stock and parcels still needed.
            int take = Math.Max(0, Math.Min(Capacity - deliveries, Math.Min(stock[warehouse], pending - deliveries)));
            deliveries += take;
            stock[warehouse] -= take;
        }

        /// <summary>
        /// Closest warehouse by road distance from node 'from'. -1 if none is reachable.
        /// If needStock is true, warehouses with no parcels are skipped (used when loading deliveries).
        /// </summary>
        private static int NearestWarehouse(double[,] distance, PlanKind[] kind, int from, int[] stock, bool needStock)
        {
            int bestWarehouse = -1;
            double bestDistance = double.PositiveInfinity;
            for (int node = 0; node < kind.Length; node++)
            {
                if (kind[node] != PlanKind.Warehouse) continue;
                if (needStock && stock[node] <= 0) continue;
                double roadDistance = node == from ? 0 : distance[from, node];
                if (roadDistance < bestDistance)
                {
                    bestDistance = roadDistance;
                    bestWarehouse = node;
                }
            }
            return bestWarehouse;
        }
    }
}
