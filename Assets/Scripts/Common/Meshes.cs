using UnityEngine;

/// Procedural meshes that Unity has no primitive for.
public static class Meshes
{
    static Mesh cone;

    /// Unit cone: base radius 0.5 at y=0, apex at y=1.
    public static Mesh Cone()
    {
        if (cone) return cone;
        const int n = 16;
        var v = new Vector3[n * 2 + 2];
        var tri = new int[n * 6];
        for (int i = 0; i < n; i++)
        {
            float a = i * Mathf.PI * 2 / n;
            v[i] = new Vector3(Mathf.Cos(a) * .5f, 0, Mathf.Sin(a) * .5f);
        }
        v[n] = new Vector3(0, 1, 0);
        v[n + 1] = Vector3.zero;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            tri[i * 6 + 0] = i; tri[i * 6 + 1] = n; tri[i * 6 + 2] = j;           // side
            tri[i * 6 + 3] = i; tri[i * 6 + 4] = j; tri[i * 6 + 5] = n + 1;       // base
        }
        System.Array.Resize(ref v, n + 2);
        cone = new Mesh { name = "Cone", vertices = v, triangles = tri };
        cone.RecalculateNormals();
        cone.RecalculateBounds();
        return cone;
    }

    public static GameObject ConeObj(Vector3 pos, float radius, float height, Color c, Transform parent = null)
    {
        var go = new GameObject("Cone");
        if (parent) go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = new Vector3(radius * 2, height, radius * 2);
        go.AddComponent<MeshFilter>().sharedMesh = Cone();
        go.AddComponent<MeshRenderer>().sharedMaterial = G.Mat(c);
        return go;
    }

    /// A low-poly pine tree (trunk + three cones). No colliders.
    public static GameObject Pine(Vector3 pos, float scale, Transform parent)
    {
        var t = new GameObject("Pine").transform;
        t.SetParent(parent, false);
        t.localPosition = pos; t.localScale = Vector3.one * scale;
        G.Prim(PrimitiveType.Cylinder, new Vector3(0, .75f, 0), new Vector3(.45f, .75f, .45f), G.Hex("6b4a2b"), t, false);
        for (int k = 0; k < 3; k++)
            ConeObj(new Vector3(0, 1.2f + k * 1.1f, 0), 1.6f - k * .4f, 2f, G.Hex("2f6b4a"), t);
        return t.gameObject;
    }

    /// Scene lighting shared by the 3D games.
    public static Light Sun(Vector3 euler, float intensity = 1.1f)
    {
        var l = new GameObject("Sun").AddComponent<Light>();
        l.type = LightType.Directional;
        l.intensity = intensity;
        l.shadows = Application.isMobilePlatform ? LightShadows.Hard : LightShadows.Soft;
        if (Application.isMobilePlatform) QualitySettings.shadowDistance = 35;
        l.transform.rotation = Quaternion.Euler(euler);
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(.75f, .8f, .9f);
        RenderSettings.ambientEquatorColor = new Color(.55f, .58f, .62f);
        RenderSettings.ambientGroundColor = new Color(.35f, .33f, .3f);
        return l;
    }
}
