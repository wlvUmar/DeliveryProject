using System.Collections.Generic;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// The city's tile data. Stored on the DeliveryCity object so every later stage (houses,
    /// delivery spots, the road graph) reads the same layout instead of guessing from object names.
    /// Coordinates are tile indices (x, z); world position = (x, 0, z) * Tile.
    /// </summary>
    public class CityLayout : MonoBehaviour
    {
        public int Seed;          // random seed used to generate this city; the same seed gives the same layout
        public int Size = 10;     // width and depth of the city grid, in tiles
        public float Tile = 1f;   // size of one tile in Unity units

        public List<Vector2Int> Roads = new List<Vector2Int>();   // every road tile
        public List<Vector2Int> Houses = new List<Vector2Int>();  // every house tile
        public List<Vector2Int> Spots = new List<Vector2Int>();   // delivery stops (sidewalk tiles where the van stops)

        // Every sidewalk tile the generator considered for a stop (Stage 3), for the P debug view.
        //   SpotCandidates: tiles that pass the stop rules (Docs\14), so a stop could be placed there.
        //   SpotRejected: tiles that break a rule (too close to traffic lights, at a crossing, no road beside it).
        public List<Vector2Int> SpotCandidates = new List<Vector2Int>();
        public List<Vector2Int> SpotRejected = new List<Vector2Int>();

        // Warehouses (Docs\14). Each one sits beside a dead-end turning head. Parallel lists, one entry per warehouse:
        //   WarehouseLots: the lower-left tile of its 2 x 2 footprint.
        //   WarehouseEntries: the turning-head road tile the van drives onto to load and unload.
        //   WarehouseFacing: the direction (0 N, 1 E, 2 S, 3 W) from the road to the building.
        public List<Vector2Int> WarehouseLots = new List<Vector2Int>();
        public List<Vector2Int> WarehouseEntries = new List<Vector2Int>();
        public List<int> WarehouseFacing = new List<int>();

        /// <summary>The tile in front of a warehouse, outside its footprint. This is its spot.</summary>
        public Vector2Int WarehouseSpotTile(int warehouseIndex)
        {
            Vector2Int[] directions = { new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0) };
            return WarehouseEntries[warehouseIndex] + directions[WarehouseFacing[warehouseIndex]];
        }

        // Dead ends of the street network (turning heads). DeadEndTiles is the tile with the round head;
        // DeadEndBack is the direction (0 N, 1 E, 2 S, 3 W) from that tile back to the street.
        public List<Vector2Int> DeadEndTiles = new List<Vector2Int>();
        public List<int> DeadEndBack = new List<int>();

        /// <summary>Spot indices (into Spots) of the warehouses, in the same order as the warehouse lists.</summary>
        public List<int> WarehouseSpotIndices = new List<int>();

        /// <summary>Converts a tile index (x, z) to its world position in the scene.</summary>
        public Vector3 WorldOf(Vector2Int tile) => new Vector3(tile.x * Tile, 0, tile.y * Tile);
    }
}
