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
        public int Seed;
        public int Size = 10;
        public float Tile = 1f;

        public List<Vector2Int> Roads = new List<Vector2Int>();
        public List<Vector2Int> Houses = new List<Vector2Int>();
        public List<Vector2Int> Spots = new List<Vector2Int>();

        // Warehouses (Docs\14). Each one sits beside a dead-end turning head. Parallel lists, one entry per warehouse:
        //   WarehouseLots: the lower-left tile of its 2 x 2 footprint.
        //   WarehouseEntries: the turning-head road tile the van drives onto to load and unload.
        //   WarehouseFacing: the direction (0 N, 1 E, 2 S, 3 W) from the road to the building.
        public List<Vector2Int> WarehouseLots = new List<Vector2Int>();
        public List<Vector2Int> WarehouseEntries = new List<Vector2Int>();
        public List<int> WarehouseFacing = new List<int>();

        /// <summary>The tile in front of a warehouse, outside its footprint. This is its spot.</summary>
        public Vector2Int WarehouseSpotTile(int i)
        {
            Vector2Int[] dirs = { new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0) };
            return WarehouseEntries[i] + dirs[WarehouseFacing[i]];
        }

        // Dead ends of the street network (turning heads). DeadEndTiles is the tile with the round head;
        // DeadEndBack is the direction (0 N, 1 E, 2 S, 3 W) from that tile back to the street.
        public List<Vector2Int> DeadEndTiles = new List<Vector2Int>();
        public List<int> DeadEndBack = new List<int>();

        /// <summary>Spot indices (into Spots) of the warehouses, in the same order as the warehouse lists.</summary>
        public List<int> WarehouseSpotIndices = new List<int>();

        public Vector3 WorldOf(Vector2Int tile) => new Vector3(tile.x * Tile, 0, tile.y * Tile);
    }
}
