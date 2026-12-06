using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Stage 1c: plain asphalt on every road tile: lanes, junctions, dead ends and corners (Docs\08).
/// The city uses one tile per lane, but every Kenney road piece is a whole two-lane road in one tile. The generator
/// therefore puts T-junction pieces (road-intersection) on the lanes of a straight street and crossroad pieces in
/// the 2 x 2 junctions. Where two of them meet, their corner kerb squares and stub lines show up in the middle of
/// the road. This replaces the surface of those tiles with a flat square of plain asphalt.
///   - The asphalt square uses the same colour texture (colormap) and the exact asphalt spot of Kenney's own
///     road-intersection model, so the colour and shading match the other road pieces.
///   - Only the mesh is swapped. Object names, positions and the road network stay the same, so the lights, stops
///     and routes are not affected.
/// Safe to run again. Stage 1 calls Apply as well, so a rebuilt city keeps the fix.
/// </summary>
public static class PlainAsphalt
{
    private const string MeshPath = "Assets/Art/Generated/plain-asphalt-tile.asset";

    // Kenney pieces replaced by plain asphalt:
    //   road-intersection, road-crossroad: their kerb corners and stub lines land in the middle of a two-tile street
    //     or junction.
    //   road-bend-square: the dead-end rows (kerb frame and leftover lines inside the street end).
    //   road-bend: the rounded corners; the curve only covers part of the tile, so grass showed in the outer corner.
    private static readonly HashSet<string> PiecesToReplace = new HashSet<string>
        { "road-intersection", "road-crossroad", "road-bend-square", "road-bend" };

    [MenuItem("Delivery/Stage 1c - Plain Asphalt Roads (scene)")]
    public static void Run()
    {
        var roads = GameObject.Find("Roads");
        if (roads == null)
        {
            Debug.LogError("[Asphalt] No 'Roads' object in the open scene. Open DeliveryDemo and run Stage 1 first.");
            return;
        }
        int replaced = Apply(roads.transform);
        EditorSceneManager.MarkSceneDirty(roads.scene);
        EditorSceneManager.SaveScene(roads.scene);
        Debug.Log($"[Asphalt] {replaced} road tiles now plain asphalt. Scene saved.");
    }

    /// <summary>Swaps the mesh of every T-junction and crossroad tile under 'roadRoot' for plain asphalt. Returns how many.</summary>
    public static int Apply(Transform roadRoot)
    {
        Mesh asphalt = null;
        int replaced = 0;
        foreach (var meshFilter in roadRoot.GetComponentsInChildren<MeshFilter>())
        {
            var original = meshFilter.sharedMesh;
            if (original == null || !PiecesToReplace.Contains(original.name)) continue;
            if (asphalt == null) asphalt = AsphaltMesh(original);
            if (asphalt == null) return 0;
            meshFilter.sharedMesh = asphalt;
            replaced++;
        }
        return replaced;
    }

    /// <summary>
    /// Builds (or loads) a flat square the size of a road tile. All four corners use the texture coordinate of the
    /// biggest upward-facing triangle of the Kenney piece: that triangle is the asphalt, so the square is plain asphalt.
    /// </summary>
    private static Mesh AsphaltMesh(Mesh kenneyPiece)
    {
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(MeshPath);
        if (existing != null) return existing;

        var vertices = kenneyPiece.vertices;
        var uvs = kenneyPiece.uv;
        var triangles = kenneyPiece.triangles;
        if (uvs == null || uvs.Length != vertices.Length)
        {
            Debug.LogError("[Asphalt] The Kenney road model has no texture coordinates; nothing changed.");
            return null;
        }
        // asphaltUv / asphaltHeight: texture spot and height of the largest flat, upward-facing triangle.
        float biggestArea = 0f;
        Vector2 asphaltUv = Vector2.zero;
        float asphaltHeight = 0f;
        for (int i = 0; i < triangles.Length; i += 3)
        {
            Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
            Vector3 cross = Vector3.Cross(b - a, c - a);
            if (cross.normalized.y < 0.99f) continue;   // not flat and facing up
            float area = cross.magnitude * 0.5f;
            if (area <= biggestArea) continue;
            biggestArea = area;
            asphaltUv = (uvs[triangles[i]] + uvs[triangles[i + 1]] + uvs[triangles[i + 2]]) / 3f;
            asphaltHeight = (a.y + b.y + c.y) / 3f;
        }

        // The square covers the piece's footprint (its bounds) at the asphalt height.
        var bounds = kenneyPiece.bounds;
        var mesh = new Mesh { name = "plain-asphalt-tile" };
        mesh.vertices = new[]
        {
            new Vector3(bounds.min.x, asphaltHeight, bounds.min.z),
            new Vector3(bounds.min.x, asphaltHeight, bounds.max.z),
            new Vector3(bounds.max.x, asphaltHeight, bounds.max.z),
            new Vector3(bounds.max.x, asphaltHeight, bounds.min.z),
        };
        mesh.uv = new[] { asphaltUv, asphaltUv, asphaltUv, asphaltUv };
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };   // clockwise seen from above, so the face points up
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();

        System.IO.Directory.CreateDirectory("Assets/Art/Generated");
        AssetDatabase.CreateAsset(mesh, MeshPath);
        AssetDatabase.SaveAssets();
        return mesh;
    }
}
