using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// Environment for Apex Line: PBR materials (Poly Haven CC0 textures), rolling terrain with a macro-colour base map
/// plus tiled detail maps, conifer forest built from Poly Haven fir twig textures on cross cards, and a spatial
/// batcher that merges props into chunk meshes (one draw call per chunk, culled per chunk by distance).
public static class RacerWorld
{
    public const int TreeLayer = 8, RoadsideLayer = 9;   // cull-distance layers (Look.CullSmall)

    public static string Info = "";
    public static Texture2D Tex(string n) => Resources.Load<Texture2D>("Racer/" + n);

    static Texture2D Mip(Texture2D t) { if (t) { t.filterMode = FilterMode.Trilinear; t.anisoLevel = 4; } return t; }

    // ---------- track distance field (used for terrain relief and tree placement) ----------
    static float[] dist; static int gw, gh; static float gx0, gz0; const float Cell = 6f;

    public static void InitDistance(Vector3[] pts)
    {
        gx0 = -340f; gz0 = -260f; gw = 120; gh = 175;
        dist = new float[gw * gh];
        for (int j = 0; j < gh; j++)
            for (int i = 0; i < gw; i++)
            {
                float x = gx0 + i * Cell, z = gz0 + j * Cell, best = 1e9f;
                for (int k = 0; k < pts.Length; k += 3)
                {
                    float dx = pts[k].x - x, dz = pts[k].z - z, d = dx * dx + dz * dz;
                    if (d < best) best = d;
                }
                dist[j * gw + i] = Mathf.Sqrt(best);
            }
    }

    public static float DistToTrack(float x, float z)
    {
        float fx = (x - gx0) / Cell, fz = (z - gz0) / Cell;
        if (fx < 0 || fz < 0 || fx >= gw - 1 || fz >= gh - 1) return 400f;
        int i = (int)fx, j = (int)fz; float tx = fx - i, tz = fz - j;
        float a = Mathf.Lerp(dist[j * gw + i], dist[j * gw + i + 1], tx), b = Mathf.Lerp(dist[(j + 1) * gw + i], dist[(j + 1) * gw + i + 1], tx);
        return Mathf.Lerp(a, b, tz);   // conservative: the grid samples (the cell 6 m) are within ~3 m of the true distance
    }

    static float Fbm(float x, float z)
    {
        return Mathf.PerlinNoise(x * .0045f + 11f, z * .0045f + 5f) * .62f + Mathf.PerlinNoise(x * .013f + 3f, z * .013f + 9f) * .28f
             + Mathf.PerlinNoise(x * .04f + 1f, z * .04f + 2f) * .10f;
    }

    /// Ground height: dead flat around the circuit (so nothing can poke through the road), rolling hills further out.
    public static float Height(float x, float z)
    {
        float d = DistToTrack(x, z);
        float k = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(30f, 150f, d));
        return -.06f + (Fbm(x, z) - .35f) * 46f * k;
    }

    // ---------- materials ----------
    static Material cutout, detail;

    public static Material Cutout(Texture tex)
    {
        var m = new Material(cutout ? cutout : (cutout = Resources.Load<Material>("LitCutout"))) { enableInstancing = true };
        m.SetTexture("_BaseMap", tex); m.SetColor("_BaseColor", Color.white); m.SetFloat("_Smoothness", .12f);
        return m;
    }

    public static Material Terrain(Texture2D macro, Texture2D diff, Texture2D nor, float detailTile)
    {
        var m = new Material(detail ? detail : (detail = Resources.Load<Material>("LitDetail"))) { enableInstancing = true };
        m.SetTexture("_BaseMap", macro); m.SetColor("_BaseColor", Color.white);
        m.SetTexture("_DetailAlbedoMap", diff); m.SetTexture("_DetailNormalMap", nor);
        m.SetTextureScale("_DetailAlbedoMap", new Vector2(detailTile, detailTile));
        m.SetFloat("_DetailAlbedoMapScale", 1f); m.SetFloat("_DetailNormalMapScale", 1f);
        m.SetFloat("_Smoothness", .08f);
        return m;
    }

    /// Large-scale colour variation for the grass: a 256 px map stretched over the whole terrain. Mid-grey = neutral,
    /// because the detail albedo is multiplied by 2 over it.
    public static Texture2D MacroGrass()
    {
        const int n = 256;
        var t = new Texture2D(n, n, TextureFormat.RGB24, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var lush = new Color(.33f, .47f, .22f); var dry = new Color(.52f, .50f, .28f); var dark = new Color(.24f, .34f, .19f);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float a = Mathf.PerlinNoise(x * .035f + 20f, y * .035f + 7f), b = Mathf.PerlinNoise(x * .11f + 3f, y * .11f + 40f);
                var c = Color.Lerp(lush, dry, Mathf.SmoothStep(.3f, .75f, a));
                c = Color.Lerp(c, dark, Mathf.SmoothStep(.45f, .8f, b) * .75f);
                c *= .8f + b * .4f;
                t.SetPixel(x, y, c);
            }
        t.Apply(true);
        return t;
    }

    public static GameObject TerrainMesh(Material mat, Vector2 centre, float size, int cells)
    {
        int vn = cells + 1;
        var v = new Vector3[vn * vn]; var uv = new Vector2[vn * vn];
        float step = size / cells, x0 = centre.x - size / 2f, z0 = centre.y - size / 2f;
        for (int j = 0; j < vn; j++)
            for (int i = 0; i < vn; i++)
            {
                float x = x0 + i * step, z = z0 + j * step;
                v[j * vn + i] = new Vector3(x, Height(x, z), z);
                uv[j * vn + i] = new Vector2(i / (float)cells, j / (float)cells);
            }
        var tri = new int[cells * cells * 6]; int t = 0;
        for (int j = 0; j < cells; j++)
            for (int i = 0; i < cells; i++)
            {
                int a = j * vn + i, b = a + 1, c = a + vn, d = c + 1;
                tri[t++] = a; tri[t++] = c; tri[t++] = b; tri[t++] = b; tri[t++] = c; tri[t++] = d;
            }
        var m = new Mesh { name = "Terrain", indexFormat = IndexFormat.UInt32 };
        m.vertices = v; m.uv = uv; m.triangles = tri;
        m.RecalculateNormals(); m.RecalculateTangents(); m.RecalculateBounds();
        var go = new GameObject("Terrain");
        go.AddComponent<MeshFilter>().sharedMesh = m;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
        return go;
    }

    // ---------- spatial batcher ----------
    /// Collects (mesh, matrix) pairs per material and spatial cell, then builds one combined mesh per group.
    public class Batch
    {
        readonly float cell;
        readonly Dictionary<(Material, int, int), List<CombineInstance>> groups = new Dictionary<(Material, int, int), List<CombineInstance>>();
        readonly List<(Mesh, Matrix4x4, Material)> fallback = new List<(Mesh, Matrix4x4, Material)>();
        public Batch(float cell) { this.cell = cell; }

        public void Add(Mesh m, Matrix4x4 xf, Material mat)
        {
            if (!m.isReadable) { fallback.Add((m, xf, mat)); Info = " unreadable-prop"; return; }   // instanced one by one instead
            var p = xf.GetColumn(3);
            var key = (mat, Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.z / cell));
            if (!groups.TryGetValue(key, out var l)) groups[key] = l = new List<CombineInstance>();
            l.Add(new CombineInstance { mesh = m, transform = xf });
        }

        public void Flush(Transform parent, int layer, bool tangents, bool cast = false, bool receive = true)
        {
            int n = 0;
            foreach (var kv in groups)
            {
                var m = new Mesh { name = "Chunk", indexFormat = IndexFormat.UInt32 };
                m.CombineMeshes(kv.Value.ToArray(), true, true);
                if (tangents) m.RecalculateTangents();
                m.UploadMeshData(true);
                Spawn(m, Matrix4x4.identity, kv.Key.Item1, parent, layer, cast, receive, "Chunk" + n++);
            }
            foreach (var (m, xf, mat) in fallback) Spawn(m, xf, mat, parent, layer, cast, receive, "Prop");
            groups.Clear(); fallback.Clear();
        }

        static void Spawn(Mesh m, Matrix4x4 xf, Material mat, Transform parent, int layer, bool cast, bool receive, string name)
        {
            var go = new GameObject(name) { layer = layer };
            go.transform.SetParent(parent, false);
            go.transform.position = xf.GetColumn(3);
            go.transform.rotation = xf.rotation;
            go.transform.localScale = xf.lossyScale;
            go.AddComponent<MeshFilter>().sharedMesh = m;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = cast ? ShadowCastingMode.On : ShadowCastingMode.Off;
            r.receiveShadows = receive;
            go.isStatic = true;
        }
    }

    // ---------- procedural meshes ----------
    /// Box with world-scale UVs (`tile` metres per texture repeat), normals and tangents, centred on the origin.
    public static Mesh Box(Vector3 size, float tile = 2f)
    {
        var v = new List<Vector3>(); var n = new List<Vector3>(); var uv = new List<Vector2>(); var tg = new List<Vector4>(); var tri = new List<int>();
        Vector3 h = size * .5f;
        void Face(Vector3 nrm, Vector3 right, Vector3 up, float w, float hh)
        {
            int b = v.Count;
            var c = nrm * (Vector3.Dot(nrm, h) >= 0 ? 1 : 1);
            Vector3 ctr = Vector3.Scale(nrm, h);
            Vector3 r = right * w * .5f, u = up * hh * .5f;
            v.Add(ctr - r - u); v.Add(ctr + r - u); v.Add(ctr - r + u); v.Add(ctr + r + u);
            uv.Add(new Vector2(0, 0)); uv.Add(new Vector2(w / tile, 0)); uv.Add(new Vector2(0, hh / tile)); uv.Add(new Vector2(w / tile, hh / tile));
            for (int i = 0; i < 4; i++) { n.Add(nrm); tg.Add(new Vector4(right.x, right.y, right.z, 1)); }
            tri.AddRange(new[] { b, b + 2, b + 1, b + 1, b + 2, b + 3 });
        }
        Face(Vector3.forward, Vector3.right, Vector3.up, size.x, size.y);
        Face(Vector3.back, Vector3.left, Vector3.up, size.x, size.y);
        Face(Vector3.right, Vector3.back, Vector3.up, size.z, size.y);
        Face(Vector3.left, Vector3.forward, Vector3.up, size.z, size.y);
        Face(Vector3.up, Vector3.right, Vector3.forward, size.x, size.z);
        Face(Vector3.down, Vector3.right, Vector3.back, size.x, size.z);
        var m = new Mesh { name = "Box" };
        m.SetVertices(v); m.SetNormals(n); m.SetUVs(0, uv); m.SetTangents(tg); m.SetTriangles(tri, 0);
        return m;
    }

    /// Flat strip (a quad) in the XZ plane facing up, `w` wide (x) and `l` long (z), UVs 0..uvx / 0..uvy.
    public static Mesh Quad(float w, float l, float uvx = 1f, float uvy = 1f)
    {
        var m = new Mesh { name = "Quad" };
        m.vertices = new[] { new Vector3(-w / 2, 0, -l / 2), new Vector3(w / 2, 0, -l / 2), new Vector3(-w / 2, 0, l / 2), new Vector3(w / 2, 0, l / 2) };
        m.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
        m.uv = new[] { new Vector2(0, 0), new Vector2(uvx, 0), new Vector2(0, uvy), new Vector2(uvx, uvy) };
        m.tangents = new[] { new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1), new Vector4(1, 0, 0, 1) };
        m.triangles = new[] { 0, 2, 1, 1, 2, 3 };
        return m;
    }

    public static Mesh Cylinder(float radius, float height, int sides = 8)
    {
        var v = new List<Vector3>(); var n = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
        for (int i = 0; i <= sides; i++)
        {
            float a = i / (float)sides * Mathf.PI * 2f; var d = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            v.Add(d * radius); v.Add(d * radius + Vector3.up * height); n.Add(d); n.Add(d);
            uv.Add(new Vector2(i / (float)sides, 0)); uv.Add(new Vector2(i / (float)sides, 1));
            if (i < sides) { int b = i * 2; tri.AddRange(new[] { b, b + 1, b + 2, b + 1, b + 3, b + 2 }); }
        }
        var m = new Mesh { name = "Cyl" };
        m.SetVertices(v); m.SetNormals(n); m.SetUVs(0, uv); m.SetTriangles(tri, 0);
        return m;
    }

    /// Waving cloth, `len` along +x, `hgt` tall, double-sided by duplicate faces.
    public static Mesh Cloth(float len, float hgt, float wave = .12f)
    {
        const int seg = 8;
        var v = new List<Vector3>(); var uv = new List<Vector2>(); var n = new List<Vector3>(); var tri = new List<int>();
        for (int i = 0; i <= seg; i++)
        {
            float t = i / (float)seg, z = Mathf.Sin(t * Mathf.PI * 2.2f) * wave * t;
            v.Add(new Vector3(t * len, 0, z)); v.Add(new Vector3(t * len, hgt, z));
            uv.Add(new Vector2(t, 0)); uv.Add(new Vector2(t, 1));
            n.Add(Vector3.back); n.Add(Vector3.back);
            if (i < seg) { int b = i * 2; tri.AddRange(new[] { b, b + 1, b + 2, b + 1, b + 3, b + 2 }); }
        }
        var m = new Mesh { name = "Cloth" };
        m.SetVertices(v); m.SetNormals(n); m.SetUVs(0, uv); m.SetTriangles(tri, 0);
        return m;
    }

    // ---------- conifer built from Poly Haven fir twig cards ----------
    // Atlas regions (u0, v0, u1, v1) of the sprigs inside fir_atlas.png (V up). Bark strip and dark core patch are on the left.
    static readonly Vector4[] Sprigs =
    {
        new Vector4(.315f, .155f, .645f, .595f),   // big sprig
        new Vector4(.645f, .150f, .945f, .545f),   // big sprig, wider
        new Vector4(.665f, .630f, .935f, .950f),   // trident
        new Vector4(.195f, .690f, .420f, .950f),
    };
    static readonly Vector4 Bark = new Vector4(.01f, .52f, .11f, .99f), Core = new Vector4(.02f, .41f, .10f, .49f);

    public static Mesh Conifer(int seed, float h)
    {
        var rng = new System.Random(seed);
        float R() => (float)rng.NextDouble();
        var v = new List<Vector3>(); var n = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
        void Quad4(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector4 r, Vector3 nrm)   // a,b = base corners; c,d = tip corners
        {
            int i = v.Count;
            v.Add(a); v.Add(b); v.Add(c); v.Add(d);
            uv.Add(new Vector2(r.x, r.y)); uv.Add(new Vector2(r.z, r.y)); uv.Add(new Vector2(r.x, r.w)); uv.Add(new Vector2(r.z, r.w));
            for (int k = 0; k < 4; k++) n.Add(nrm);
            tri.AddRange(new[] { i, i + 2, i + 1, i + 1, i + 2, i + 3 });
        }
        // trunk
        float tr0 = h * .028f, tr1 = h * .006f; int sides = 6; float th = h * .96f;
        for (int s = 0; s < sides; s++)
        {
            float a0 = s / (float)sides * Mathf.PI * 2f, a1 = (s + 1) / (float)sides * Mathf.PI * 2f;
            Vector3 d0 = new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0)), d1 = new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1));
            Quad4(d0 * tr0, d1 * tr0, d0 * tr1 + Vector3.up * th, d1 * tr1 + Vector3.up * th, Bark, ((d0 + d1) * .5f).normalized);
        }
        // dark core cone: fills the gaps between the cards so the crown reads as a solid mass from a distance
        int cs = 8; float coreR = h * .115f, coreB = h * .14f, coreT = h * .99f;
        for (int s = 0; s < cs; s++)
        {
            float a0 = s / (float)cs * Mathf.PI * 2f, a1 = (s + 1) / (float)cs * Mathf.PI * 2f;
            Vector3 d0 = new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0)), d1 = new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1));
            var nm = (((d0 + d1) * .5f).normalized + Vector3.up * .5f).normalized;
            Quad4(d0 * coreR + Vector3.up * coreB, d1 * coreR + Vector3.up * coreB, Vector3.up * coreT, Vector3.up * coreT, Core, nm);
        }
        // foliage tiers: cards sweep out and droop, getting shorter toward the top
        int tiers = 11;
        for (int t = 0; t < tiers; t++)
        {
            float f = t / (float)(tiers - 1);
            float y = h * (.11f + .84f * f);
            float reach = h * (.30f * Mathf.Pow(1f - f, .8f) + .035f);
            int cards = 9 - (int)(f * 3);
            float off = R() * Mathf.PI * 2f;
            for (int c = 0; c < cards; c++)
            {
                float az = off + (c + (R() - .5f) * .5f) / cards * Mathf.PI * 2f;
                Vector3 d = new Vector3(Mathf.Cos(az), 0, Mathf.Sin(az)), side = new Vector3(-d.z, 0, d.x);
                float len = reach * (1.05f + R() * .25f) + h * .03f, wid = len * (.72f + R() * .2f);
                float droop = len * (.30f + R() * .18f), roll = (R() - .5f) * .7f;
                Vector3 b0 = d * (coreR * (1f - f) * .6f) + Vector3.up * (y + (R() - .5f) * h * .02f);
                Vector3 tip = b0 + d * len + Vector3.down * droop;
                Vector3 sw = side * wid * .5f, lift = Vector3.up * Mathf.Sin(roll) * wid * .5f;
                var nrm = (d * .75f + Vector3.up * .65f).normalized;
                var r = Sprigs[rng.Next(Sprigs.Length)];
                Quad4(b0 - sw * .25f, b0 + sw * .25f, tip - sw + lift, tip + sw - lift, new Vector4(r.x, r.w, r.z, r.y), nrm);   // tip = top of the sprig image
            }
        }
        var m = new Mesh { name = "Fir" + seed };
        m.SetVertices(v); m.SetNormals(n); m.SetUVs(0, uv); m.SetTriangles(tri, 0);
        m.RecalculateBounds();
        return m;
    }
}
