namespace DeliveryRouting
{
    /// <summary>
    /// Seeds for the next run. When a value is set (not null), the traffic spawner or the van uses it instead of its
    /// own seed field in the Inspector. The randomise button (N) sets new values and reloads the scene. The values
    /// stay in memory while Unity is open, so they survive the reload; they reset when Unity restarts.
    /// </summary>
    public static class RunSeeds
    {
        /// <summary>Seed for the traffic cars (positions, goals). Null: use TrafficSpawner.Seed.</summary>
        public static int? Traffic;

        /// <summary>Seed for the van (stop kinds, ant colony planner). Null: use DeliveryAgent.RandomSeed.</summary>
        public static int? Van;
    }
}
