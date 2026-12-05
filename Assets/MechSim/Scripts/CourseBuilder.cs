using System.Collections.Generic;
using UnityEngine;

public enum TerrainType { Flat, Slope, Rough }

public struct LaneInfo
{
    public float rampStart, rampEnd, finishY;
}

/// <summary>Builds one test lane per mech. Same seed = identical terrain (controlled).</summary>
public static class CourseBuilder
{
    public const float LaneWidth = 3.6f;
    static readonly Dictionary<Color, Material> cache = new Dictionary<Color, Material>();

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

    public static LaneInfo BuildLane(Transform parent, TerrainType t, float z, float length,
        float slopeDeg, float roughness, int seed, PhysicsMaterial pm)
    {
        var lane = new GameObject($"Lane {t} (z={z:0.0})").transform;
        lane.SetParent(parent, false);
        float w = LaneWidth - 0.3f;
        float xEnd = length + 4f;
        var info = new LaneInfo { rampStart = float.MaxValue, rampEnd = float.MinValue, finishY = 0f };

        Color groundC = t == TerrainType.Flat ? new Color(0.55f, 0.58f, 0.62f)
                      : t == TerrainType.Slope ? new Color(0.66f, 0.56f, 0.42f)
                      : new Color(0.42f, 0.38f, 0.32f);
        var ground = Mat(groundC);

        if (t == TerrainType.Slope)
        {
            float th = slopeDeg * Mathf.Deg2Rad;
            float rs = 2f, re = length - 2f;
            float h = (re - rs) * Mathf.Tan(th);
            BoxMM(lane, "Ground", -3f, rs + 0.5f, -0.5f, 0f, z, w, ground, pm);

            var dir = new Vector2(Mathf.Cos(th), Mathf.Sin(th));
            var nrm = new Vector2(-Mathf.Sin(th), Mathf.Cos(th));
            Vector2 p0 = new Vector2(rs, 0f) - dir * 0.4f, p1 = new Vector2(re, h);
            Vector2 c = (p0 + p1) * 0.5f - nrm * 0.15f;
            var ramp = Box(lane, "Ramp", new Vector3(c.x, c.y, z), new Vector3((p1 - p0).magnitude, 0.3f, w), ground, pm);
            ramp.transform.rotation = Quaternion.Euler(0f, 0f, slopeDeg);
            BoxMM(lane, "Plateau", re, xEnd, -0.5f, h, z, w, ground, pm);

            info.rampStart = rs; info.rampEnd = re; info.finishY = h;
        }
        else
        {
            BoxMM(lane, "Ground", -3f, xEnd, -0.5f, 0f, z, w, ground, pm);
            if (t == TerrainType.Rough) BuildRough(lane, z, w, length, roughness, seed, pm);
        }

        var line = Mat(new Color(0.95f, 0.95f, 0.95f));
        Marker(lane, "Start line", 0f, 0f, z, w, line);
        Marker(lane, "Finish line", length, info.finishY, z, w, Mat(new Color(0.9f, 0.15f, 0.15f)));
        return info;
    }

    static void BuildRough(Transform lane, float z, float w, float length, float roughness, int seed, PhysicsMaterial pm)
    {
        var rng = new System.Random(seed);
        float R() => (float)rng.NextDouble();
        var rockMat = Mat(new Color(0.5f, 0.47f, 0.44f));
        var logMat = Mat(new Color(0.4f, 0.27f, 0.15f));

        int count = Mathf.RoundToInt((length - 3f) * 2.2f);
        for (int i = 0; i < count; i++)
        {
            float sx = Mathf.Lerp(0.15f, 0.5f, R());
            float sy = Mathf.Lerp(0.04f, roughness, R());
            float sz = Mathf.Lerp(0.25f, 1.0f, R());
            float x = Mathf.Lerp(2f, length - 1f, R());
            float zz = z + (R() - 0.5f) * (w - 0.6f);
            var rock = Box(lane, "Rock", new Vector3(x, sy * 0.5f - 0.02f, zz), new Vector3(sx, sy, sz), rockMat, pm);
            rock.transform.rotation = Quaternion.Euler((R() - 0.5f) * 16f, R() * 180f, (R() - 0.5f) * 16f);
        }

        for (float lx = 4f; lx < length - 1f; lx += 3.5f + R() * 1.5f)
        {
            float rad = Mathf.Lerp(0.04f, Mathf.Max(0.05f, roughness * 0.55f), R());
            var log = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            log.name = "Log";
            log.transform.SetParent(lane, false);
            log.transform.position = new Vector3(lx, rad * 0.85f, z);
            log.transform.rotation = Quaternion.Euler(0f, R() * 20f - 10f, 0f) * Quaternion.Euler(90f, 0f, 0f);
            log.transform.localScale = new Vector3(rad * 2f, (w - 0.4f) * 0.5f, rad * 2f);
            log.GetComponent<Renderer>().sharedMaterial = logMat;
            log.GetComponent<Collider>().sharedMaterial = pm;
        }
    }

    static GameObject BoxMM(Transform p, string n, float x0, float x1, float y0, float y1, float z, float w, Material m, PhysicsMaterial pm)
        => Box(p, n, new Vector3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, z), new Vector3(x1 - x0, y1 - y0, w), m, pm);

    static GameObject Box(Transform p, string n, Vector3 pos, Vector3 size, Material m, PhysicsMaterial pm)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = n;
        go.transform.SetParent(p, false);
        go.transform.position = pos;
        go.transform.localScale = size;
        go.GetComponent<Renderer>().sharedMaterial = m;
        go.GetComponent<Collider>().sharedMaterial = pm;
        return go;
    }

    static void Marker(Transform p, string n, float x, float y, float z, float w, Material m)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = n;
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.transform.SetParent(p, false);
        go.transform.position = new Vector3(x, y + 0.006f, z);
        go.transform.localScale = new Vector3(0.15f, 0.01f, w);
        go.GetComponent<Renderer>().sharedMaterial = m;
    }
}
