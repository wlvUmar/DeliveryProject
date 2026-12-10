using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace DeliveryRouting
{
    /// <summary>
    /// Stage 1d: paints road markings on the asphalt tiles, using the road layout (CityLayout.Roads).
    ///   - White edge lines along the outer edge of every street (not inside crossings).
    ///   - A dashed white centre line between the two lanes of every street.
    ///   - A thicker white stop line across the inbound lane, at each signal junction (3 or more arms).
    /// All markings are one mesh with one material. Run the menu item again to rebuild them.
    /// Sizes are fractions of one tile, so the markings scale with CityLayout.Tile.
    /// </summary>
    public static class RoadMarkings
    {
        private const string MarkingsObjectName = "Road markings";
        private const string FolderPath = "Assets/Art/Road";
        private const string MaterialPath = "Assets/Art/Road/RoadMarking.mat";
        private const string MeshPath = "Assets/Art/Road/RoadMarkings.asset";

        // Sizes as fractions of one tile.
        private const float EdgeWidth = 0.07f;        // thickness of an edge line
        private const float EdgeInset = 0.08f;        // centre of an edge line, pulled in from the asphalt edge
        private const float DashLength = 0.5f;        // one dash of the centre line, per tile
        private const float DashWidth = 0.07f;        // thickness of the centre line
        private const float StopThickness = 0.16f;    // thickness of a stop line, along the road (thicker than edge lines)
        private const float StopInset = 0.1f;         // a stop line starts this far into the arm from the crossing edge
        private const float LaneFill = 0.92f;         // stop line covers most of the lane width
        private const float LiftAboveRoad = 0.004f;  // lifts the markings so they do not flicker with the asphalt

        // Directions in the same order as RoadGraph.SignalArms: north, east, south, west.
        private static readonly Vector2Int[] Directions =
        {
            new Vector2Int(0, 1), new Vector2Int(1, 0), new Vector2Int(0, -1), new Vector2Int(-1, 0)
        };

        /// <summary>A flat rectangle on the road, in tile units: the centre and the size.</summary>
        private readonly struct Quad
        {
            public readonly float CentreX, CentreZ, SizeX, SizeZ;

            public Quad(float centreX, float centreZ, float sizeX, float sizeZ)
            {
                CentreX = centreX;
                CentreZ = centreZ;
                SizeX = sizeX;
                SizeZ = sizeZ;
            }
        }

        [MenuItem("Delivery/Stage 1d - Add Road Markings")]
        public static void Build()
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("[RoadMarkings] Stop Play mode first.");
                return;
            }
            var layout = Object.FindFirstObjectByType<CityLayout>();
            if (layout == null)
            {
                Debug.LogError("[RoadMarkings] No CityLayout in the scene. Run Stage 1 first.");
                return;
            }

            var roads = new HashSet<Vector2Int>(layout.Roads);
            var quads = new List<Quad>();
            int edgeCount = 0, dashCount = 0, stopCount = 0;

            // Edge lines and centre dashes, from each road tile.
            foreach (var tile in layout.Roads)
            {
                if (IsCrossingTile(roads, tile)) continue;   // inside a junction: no lines

                bool onVerticalLattice = RoadGraph.IsStreetLine(tile.x);
                bool onHorizontalLattice = RoadGraph.IsStreetLine(tile.y);
                if (onVerticalLattice && onHorizontalLattice)
                {
                    // A bend (the corner of a street that turns): outline every side that has no road next to it.
                    if (!roads.Contains(tile + new Vector2Int(-1, 0))) { quads.Add(new Quad(tile.x - 0.5f + EdgeInset, tile.y, EdgeWidth, 1f)); edgeCount++; }
                    if (!roads.Contains(tile + new Vector2Int(1, 0))) { quads.Add(new Quad(tile.x + 0.5f - EdgeInset, tile.y, EdgeWidth, 1f)); edgeCount++; }
                    if (!roads.Contains(tile + new Vector2Int(0, -1))) { quads.Add(new Quad(tile.x, tile.y - 0.5f + EdgeInset, 1f, EdgeWidth)); edgeCount++; }
                    if (!roads.Contains(tile + new Vector2Int(0, 1))) { quads.Add(new Quad(tile.x, tile.y + 0.5f - EdgeInset, 1f, EdgeWidth)); edgeCount++; }
                    continue;
                }

                if (onVerticalLattice)
                {
                    // A north-south street: edge lines on its outer sides (left and right), dashes between the two lanes.
                    if (!roads.Contains(tile + new Vector2Int(-1, 0)))
                    {
                        quads.Add(new Quad(tile.x - 0.5f + EdgeInset, tile.y, EdgeWidth, 1f)); edgeCount++;
                    }
                    if (!roads.Contains(tile + new Vector2Int(1, 0)))
                    {
                        quads.Add(new Quad(tile.x + 0.5f - EdgeInset, tile.y, EdgeWidth, 1f)); edgeCount++;
                    }
                    // The lower column of the pair (x % StreetPitch == 0) puts the dash in the middle, between the lanes.
                    if (tile.x % RoadGraph.StreetPitch == 0 && roads.Contains(tile + new Vector2Int(1, 0)))
                    {
                        quads.Add(new Quad(tile.x + 0.5f, tile.y, DashWidth, DashLength)); dashCount++;
                    }
                }
                else if (onHorizontalLattice)
                {
                    // An east-west street: edge lines on its outer sides (top and bottom), dashes between the two lanes.
                    if (!roads.Contains(tile + new Vector2Int(0, -1)))
                    {
                        quads.Add(new Quad(tile.x, tile.y - 0.5f + EdgeInset, 1f, EdgeWidth)); edgeCount++;
                    }
                    if (!roads.Contains(tile + new Vector2Int(0, 1)))
                    {
                        quads.Add(new Quad(tile.x, tile.y + 0.5f - EdgeInset, 1f, EdgeWidth)); edgeCount++;
                    }
                    if (tile.y % RoadGraph.StreetPitch == 0 && roads.Contains(tile + new Vector2Int(0, 1)))
                    {
                        quads.Add(new Quad(tile.x, tile.y + 0.5f, DashLength, DashWidth)); dashCount++;
                    }
                }
            }

            // Stop lines: one per inbound lane at each signal junction (the same 2 x 2 crossings the traffic lights use).
            foreach (var origin in layout.Roads)
            {
                if (origin.x % RoadGraph.StreetPitch != 0 || origin.y % RoadGraph.StreetPitch != 0) continue;
                if (!roads.Contains(origin + new Vector2Int(1, 0)) || !roads.Contains(origin + new Vector2Int(0, 1)) ||
                    !roads.Contains(origin + new Vector2Int(1, 1))) continue;
                var arms = RoadGraph.SignalArms(roads, origin);
                int armCount = (arms[0] ? 1 : 0) + (arms[1] ? 1 : 0) + (arms[2] ? 1 : 0) + (arms[3] ? 1 : 0);
                if (armCount < 3) continue;   // a bend or a straight road has no signals

                // First lane row of each arm, next to the crossing (same positions as RoadGraph.SignalArms).
                var armStart = new[]
                {
                    new Vector2Int(origin.x, origin.y + 2), new Vector2Int(origin.x + 2, origin.y),
                    new Vector2Int(origin.x, origin.y - 1), new Vector2Int(origin.x - 1, origin.y)
                };
                for (int arm = 0; arm < 4; arm++)
                {
                    if (!arms[arm]) continue;
                    var step = Directions[arm];
                    var across = step.x != 0 ? new Vector2Int(0, 1) : new Vector2Int(1, 0);
                    for (int lane = 0; lane < 2; lane++)
                    {
                        var laneTile = armStart[arm] + across * lane;
                        // Only the inbound lane (traffic moving towards the crossing) gets a stop line.
                        if (RoadGraph.LaneDirection(roads, laneTile) != -step) continue;
                        // Centre sits StopInset into the arm from the crossing edge (half a tile from the tile centre).
                        var centre = new Vector2(laneTile.x, laneTile.y) - new Vector2(step.x, step.y) * (0.5f - StopInset);
                        var size = step.x != 0
                            ? new Vector2(StopThickness, LaneFill)
                            : new Vector2(LaneFill, StopThickness);
                        quads.Add(new Quad(centre.x, centre.y, size.x, size.y)); stopCount++;
                    }
                }
            }

            float tileSize = layout.Tile;
            float height = RoadTopHeight() + LiftAboveRoad;
            var mesh = BuildMesh(quads, tileSize, height);
            var material = LoadOrCreateMaterial();

            // Replace the old markings object, if any.
            var existing = GameObject.Find(MarkingsObjectName);
            if (existing != null) Object.DestroyImmediate(existing);
            var markings = new GameObject(MarkingsObjectName);
            markings.AddComponent<MeshFilter>().sharedMesh = mesh;
            markings.AddComponent<MeshRenderer>().sharedMaterial = material;
            var city = GameObject.Find("City");
            if (city != null) markings.transform.SetParent(city.transform, false);

            EditorUtility.SetDirty(markings);
            SaveActiveScene();
            Debug.Log($"[RoadMarkings] Painted {edgeCount} edge lines, {dashCount} centre dashes, {stopCount} stop lines.");
        }

        /// <summary>
        /// True if the tile is part of a junction with three or more signal arms (a crossing or a T). Bends have two
        /// arms, so they are not junctions and keep their edge lines.
        /// </summary>
        private static bool IsCrossingTile(HashSet<Vector2Int> roads, Vector2Int tile)
        {
            // The lower-left tile of each 2 x 2 block that could contain this tile.
            var origins = new[] { tile, tile + new Vector2Int(-1, 0), tile + new Vector2Int(0, -1), tile + new Vector2Int(-1, -1) };
            foreach (var origin in origins)
            {
                if (origin.x % RoadGraph.StreetPitch != 0 || origin.y % RoadGraph.StreetPitch != 0) continue;
                if (!roads.Contains(origin) || !roads.Contains(origin + new Vector2Int(1, 0)) ||
                    !roads.Contains(origin + new Vector2Int(0, 1)) || !roads.Contains(origin + new Vector2Int(1, 1))) continue;
                var arms = RoadGraph.SignalArms(roads, origin);
                int armCount = (arms[0] ? 1 : 0) + (arms[1] ? 1 : 0) + (arms[2] ? 1 : 0) + (arms[3] ? 1 : 0);
                if (armCount >= 3) return true;
            }
            return false;
        }

        /// <summary>Turns the quads into one flat mesh, saved as an asset so the scene keeps it.</summary>
        private static Mesh BuildMesh(List<Quad> quads, float tileSize, float height)
        {
            var vertices = new List<Vector3>(quads.Count * 4);
            var normals = new List<Vector3>(quads.Count * 4);
            var triangles = new List<int>(quads.Count * 6);
            foreach (var quad in quads)
            {
                float halfX = quad.SizeX * tileSize * 0.5f;
                float halfZ = quad.SizeZ * tileSize * 0.5f;
                float centreX = quad.CentreX * tileSize;
                float centreZ = quad.CentreZ * tileSize;
                int first = vertices.Count;
                vertices.Add(new Vector3(centreX - halfX, height, centreZ - halfZ));
                vertices.Add(new Vector3(centreX + halfX, height, centreZ - halfZ));
                vertices.Add(new Vector3(centreX + halfX, height, centreZ + halfZ));
                vertices.Add(new Vector3(centreX - halfX, height, centreZ + halfZ));
                for (int i = 0; i < 4; i++) normals.Add(Vector3.up);
                triangles.Add(first); triangles.Add(first + 2); triangles.Add(first + 1);
                triangles.Add(first); triangles.Add(first + 3); triangles.Add(first + 2);
            }

            if (!AssetDatabase.IsValidFolder(FolderPath))
                AssetDatabase.CreateFolder("Assets/Art", "Road");
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(MeshPath);
            if (mesh == null)
            {
                mesh = new Mesh { name = "RoadMarkings" };
                AssetDatabase.CreateAsset(mesh, MeshPath);
            }
            mesh.Clear();
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            EditorUtility.SetDirty(mesh);
            AssetDatabase.SaveAssets();
            return mesh;
        }

        /// <summary>One white material for all markings. Two-sided, so the winding order does not matter.</summary>
        private static Material LoadOrCreateMaterial()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (material == null)
            {
                material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "RoadMarking" };
                AssetDatabase.CreateAsset(material, MaterialPath);
            }
            material.SetColor("_BaseColor", new Color(0.95f, 0.95f, 0.93f, 1f));
            material.SetFloat("_Smoothness", 0.3f);
            material.SetFloat("_Cull", 0f);   // draw both sides
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssets();
            return material;
        }

        /// <summary>Top of the asphalt: the highest point of the Roads objects.</summary>
        private static float RoadTopHeight()
        {
            var roads = GameObject.Find("Roads");
            if (roads == null) return 0f;
            float top = float.MinValue;
            foreach (var part in roads.GetComponentsInChildren<Renderer>())
                top = Mathf.Max(top, part.bounds.max.y);
            return top == float.MinValue ? 0f : top;
        }

        private static void SaveActiveScene()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
        }
    }
}
