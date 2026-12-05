using System.Collections.Generic;
using UnityEngine;

public enum TerrainKind { Flat, Slope, Steps, Rough }

/// <summary>Terrain settings. One number per terrain type.</summary>
[System.Serializable]
public class TerrainSettings
{
    public float slopeDeg = 20f;      // Slope: ramp angle (deg)
    public float stepHeight = 0.08f;  // Steps: height of each step (m)
    public float roughHeight = 0.10f; // Rough: tallest bump (m)

    public string Describe(TerrainKind k) =>
        k == TerrainKind.Flat ? "Flat" :
        k == TerrainKind.Slope ? $"Slope {slopeDeg:0}°" :
        k == TerrainKind.Steps ? $"Steps {stepHeight * 100f:0} cm" :
        $"Rough {roughHeight * 100f:0} cm";

    public float Value(TerrainKind k) =>
        k == TerrainKind.Slope ? slopeDeg : k == TerrainKind.Steps ? stepHeight : k == TerrainKind.Rough ? roughHeight : 0f;
}

/// <summary>
/// A straight test course. The ground is one smooth surface made from a side profile (x → height),
/// so there are no gaps between pieces. The robot drives toward +X. Start line x = 0, finish line x = length.
///   x &lt; 1 m          : flat run-up
///   1 m … length-1 m  : the terrain being tested
///   after that        : flat (or a plateau on top of the slope / stairs)
/// </summary>
public class Course
{
    public const float Width = 1.4f;
    public const float SectionStart = 1.0f;

    public TerrainKind kind;
    public float length;
    public readonly List<Vector2> profile = new List<Vector2>();
    public GameObject root;
    Mesh mesh;

    /// Frees the generated mesh (call before destroying the course).
    public void Dispose() { if (mesh != null) Object.Destroy(mesh); }

    public float FinishX => length;

    // ------------------------------------------------------------------ queries
    public float HeightAt(float x)
    {
        if (x <= profile[0].x) return profile[0].y;
        if (x >= profile[profile.Count - 1].x) return profile[profile.Count - 1].y;
        int lo = 0, hi = profile.Count - 1;
        while (hi - lo > 1) { int mid = (lo + hi) / 2; if (profile[mid].x <= x) lo = mid; else hi = mid; }
        Vector2 a = profile[lo], b = profile[hi];
        float t = b.x - a.x > 1e-6f ? (x - a.x) / (b.x - a.x) : 1f;
        return Mathf.Lerp(a.y, b.y, t);
    }

    /// Average ground angle (deg) under a robot of the given length centred at x.
    public float GroundAngleAt(float x, float span) =>
        Mathf.Atan2(HeightAt(x + span * 0.5f) - HeightAt(x - span * 0.5f), span) * Mathf.Rad2Deg;

    // ------------------------------------------------------------------ build
    public static Course Build(Transform parent, TerrainKind kind, TerrainSettings ts, float length, int seed, PhysicsMaterial pm)
    {
        var c = new Course { kind = kind, length = length };
        c.MakeProfile(ts, seed);

        c.root = new GameObject($"Course ({ts.Describe(kind)})");
        c.root.transform.SetParent(parent, false);

        var ground = new GameObject("Ground");
        ground.transform.SetParent(c.root.transform, false);
        var mesh = Extrude(c.profile, Width, -1.0f);
        c.mesh = mesh;
        ground.AddComponent<MeshFilter>().sharedMesh = mesh;
        ground.AddComponent<MeshRenderer>().sharedMaterial = Look.Mat(Look.TerrainColor(kind));
        var col = ground.AddComponent<MeshCollider>();
        col.sharedMesh = mesh;
        col.sharedMaterial = pm;

        // Markings (visual only)
        c.Strip("Start line", 0f, 0.12f, Width, Look.Mat(Color.white));
        c.Strip("Finish line", length, 0.12f, Width, Look.Mat(new Color(0.9f, 0.15f, 0.15f)));
        var tick = Look.Mat(new Color(0.95f, 0.95f, 0.95f));
        for (int m = 1; m < Mathf.FloorToInt(length); m++)
        {
            c.Strip($"{m} m", m, 0.04f, 0.12f, tick, Width * 0.5f - 0.06f);
            c.Strip($"{m} m", m, 0.04f, 0.12f, tick, -Width * 0.5f + 0.06f);
        }
        return c;
    }

    void MakeProfile(TerrainSettings ts, int seed)
    {
        float x0 = -4f, sEnd = length - 1f, x1 = length + 4f;
        profile.Clear();
        switch (kind)
        {
            case TerrainKind.Flat:
                profile.Add(new Vector2(x0, 0f));
                profile.Add(new Vector2(x1, 0f));
                break;

            case TerrainKind.Slope:
            {
                // Ramp with rounded top and bottom edges (softplus), so the belly does not snag on a sharp corner
                float tan = Mathf.Tan(ts.slopeDeg * Mathf.Deg2Rad);
                const float k = 0.15f;
                float Soft(float u) => u / k > 30f ? u : k * Mathf.Log(1f + Mathf.Exp(u / k));
                for (float x = x0; x <= x1 + 1e-4f; x += 0.05f)
                    profile.Add(new Vector2(x, tan * (Soft(x - SectionStart) - Soft(x - sEnd))));
                break;
            }

            case TerrainKind.Steps:
            {
                const float tread = 1.2f;
                float y = 0f;
                profile.Add(new Vector2(x0, 0f));
                for (float x = SectionStart; x < sEnd - 0.1f; x += tread)
                {
                    profile.Add(new Vector2(x, y));
                    y += ts.stepHeight;
                    profile.Add(new Vector2(x + 0.002f, y)); // vertical riser
                }
                profile.Add(new Vector2(x1, y));
                break;
            }

            case TerrainKind.Rough:
            {
                // Random smooth bumps. Same seed → same bumps.
                var rng = new System.Random(seed);
                float R() => (float)rng.NextDouble();
                int count = Mathf.RoundToInt((sEnd - SectionStart) * 1.5f);
                var bumps = new List<Vector3>(); // (centre, half-width, height)
                for (int i = 0; i < count; i++)
                {
                    float hw = Mathf.Lerp(0.10f, 0.35f, R());
                    float cx = Mathf.Lerp(SectionStart + hw, sEnd - hw, R());
                    float h = Mathf.Lerp(0.4f, 1f, R()) * ts.roughHeight;
                    bumps.Add(new Vector3(cx, hw, h));
                }
                for (float x = x0; x <= x1 + 1e-4f; x += 0.04f)
                {
                    float y = 0f;
                    foreach (var b in bumps)
                    {
                        float d = Mathf.Abs(x - b.x);
                        if (d < b.y) y = Mathf.Max(y, b.z * 0.5f * (1f + Mathf.Cos(Mathf.PI * d / b.y)));
                    }
                    profile.Add(new Vector2(x, y));
                }
                break;
            }
        }
    }

    void Strip(string name, float x, float lengthX, float widthZ, Material m, float zCentre = 0f)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        Object.DestroyImmediate(go.GetComponent<Collider>()); // must be gone before the first physics step
        go.transform.SetParent(root.transform, false);
        float y = Mathf.Max(HeightAt(x - lengthX * 0.5f), HeightAt(x + lengthX * 0.5f));
        go.transform.position = new Vector3(x, y + 0.004f, zCentre);
        go.transform.localScale = new Vector3(lengthX, 0.006f, widthZ);
        go.GetComponent<Renderer>().sharedMaterial = m;
    }

    /// Turns a side profile into a solid strip: top surface + two side walls.
    static Mesh Extrude(List<Vector2> pts, float width, float bottom)
    {
        var v = new List<Vector3>();
        var t = new List<int>();
        float z0 = -width * 0.5f, z1 = width * 0.5f;
        for (int i = 0; i < pts.Count - 1; i++)
        {
            Vector2 a = pts[i], b = pts[i + 1];
            int s = v.Count;
            // top
            v.Add(new Vector3(a.x, a.y, z0)); v.Add(new Vector3(b.x, b.y, z0));
            v.Add(new Vector3(b.x, b.y, z1)); v.Add(new Vector3(a.x, a.y, z1));
            t.AddRange(new[] { s, s + 3, s + 2, s, s + 2, s + 1 });
            // side facing +z
            s = v.Count;
            v.Add(new Vector3(a.x, a.y, z1)); v.Add(new Vector3(b.x, b.y, z1));
            v.Add(new Vector3(b.x, bottom, z1)); v.Add(new Vector3(a.x, bottom, z1));
            t.AddRange(new[] { s, s + 2, s + 1, s, s + 3, s + 2 });
            // side facing -z
            s = v.Count;
            v.Add(new Vector3(a.x, a.y, z0)); v.Add(new Vector3(b.x, b.y, z0));
            v.Add(new Vector3(b.x, bottom, z0)); v.Add(new Vector3(a.x, bottom, z0));
            t.AddRange(new[] { s, s + 1, s + 2, s, s + 2, s + 3 });
        }
        var mesh = new Mesh { name = "Course profile", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        mesh.SetVertices(v);
        mesh.SetTriangles(t, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }
}

/// <summary>Materials and colours (cached so we do not create thousands of materials).</summary>
public static class Look
{
    static readonly Dictionary<Color, Material> cache = new Dictionary<Color, Material>();

    public static readonly Color[] GearColors =
    {
        new Color(1.00f, 0.58f, 0.15f), new Color(0.25f, 0.55f, 1.00f), new Color(0.80f, 0.35f, 0.90f),
        new Color(0.95f, 0.30f, 0.35f), new Color(0.20f, 0.75f, 0.75f), new Color(0.85f, 0.80f, 0.20f),
        new Color(0.55f, 0.40f, 0.25f), new Color(0.60f, 0.60f, 0.65f),
    };
    public static readonly Color AdaptiveColor = new Color(0.30f, 0.85f, 0.40f);

    public static Color TerrainColor(TerrainKind k) =>
        k == TerrainKind.Flat ? new Color(0.55f, 0.58f, 0.62f) :
        k == TerrainKind.Slope ? new Color(0.66f, 0.56f, 0.42f) :
        k == TerrainKind.Steps ? new Color(0.62f, 0.62f, 0.55f) :
        new Color(0.45f, 0.40f, 0.33f);

    public static Color TerrainLineColor(TerrainKind k) =>
        k == TerrainKind.Flat ? new Color(0.85f, 0.88f, 0.95f) :
        k == TerrainKind.Slope ? new Color(1.00f, 0.70f, 0.30f) :
        k == TerrainKind.Steps ? new Color(0.45f, 0.85f, 1.00f) :
        new Color(0.95f, 0.45f, 0.45f);

    public static Material Mat(Color c, float smoothness = 0.25f)
    {
        if (cache.TryGetValue(c, out var m) && m != null) return m;
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        m = new Material(shader);
        m.SetColor("_BaseColor", c);
        m.color = c;
        m.SetFloat("_Smoothness", smoothness);
        cache[c] = m;
        return m;
    }
}
