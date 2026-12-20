using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// Apex Line's world: a harbour street circuit at night, just after rain. Everything here is generated in code.
///   Atmosphere()   night sky (generated equirect), trilight ambient, height haze (exp fog), moonlight colour
///   Ground()       wet concrete city floor and the harbour water east of the quay
///   City()         lit apartment and office blocks on a street grid (procedural window atlas, emissive)
///   Marina()       moored yachts with deck lights, masts and mast-top beacons
///   Floodlights()  gantry poles over the barriers: glowing lamp heads, light pools on the road, wet-road reflection
///                  streaks and light cones in the haze (all one additive shader, ApexLine/Glow)
///   Rain(), Spray(), Headlights()
/// Draw calls stay low: buildings, yachts, poles and every glow layer are merged into a handful of meshes.
public static class NightCircuit
{
    public const float QuayX = 64f;   // harbour edge: water east of it, city west of it

    static Material glowBase, emissiveBase;
    static Texture2D radial, streak, cone, sky, winAlbedo, winEmit;

    public static Material Glow(Texture tex, Color c)
    {
        if (!glowBase) glowBase = Resources.Load<Material>("Glow");
        var m = new Material(glowBase);
        m.SetTexture("_MainTex", tex);
        m.SetColor("_Color", c);
        return m;
    }

    // ---------- generated textures ----------
    static Texture2D NewTex(int w, int h, bool mips, TextureWrapMode wrap = TextureWrapMode.Clamp)
        => new Texture2D(w, h, TextureFormat.RGBA32, mips) { wrapMode = wrap, filterMode = FilterMode.Trilinear, anisoLevel = 4 };

    public static Texture2D Radial()
    {
        if (radial) return radial;
        const int n = 64; radial = NewTex(n, n, true);
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float d = Mathf.Clamp01(Vector2.Distance(new Vector2(x + .5f, y + .5f), new Vector2(n / 2f, n / 2f)) / (n / 2f));
                float a = Mathf.Pow(1f - d, 2.2f);
                radial.SetPixel(x, y, new Color(1, 1, 1, a));
            }
        radial.Apply(true);
        return radial;
    }

    /// Reflection streak: narrow across (u), long along (v), brightest near the lamp end (v = 0).
    static Texture2D Streak()
    {
        if (streak) return streak;
        const int w = 32, h = 128; streak = NewTex(w, h, true);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + .5f) / w - .5f, v = (y + .5f) / h;
                float across = Mathf.Exp(-u * u * 60f);
                float along = Mathf.SmoothStep(0f, .08f, v) * Mathf.Pow(1f - v, 1.6f);
                streak.SetPixel(x, y, new Color(1, 1, 1, across * along));
            }
        streak.Apply(true);
        return streak;
    }

    /// Light cone: bright at the lamp (v = 1), fading toward the road.
    static Texture2D Cone()
    {
        if (cone) return cone;
        const int w = 8, h = 64; cone = NewTex(w, h, true);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) cone.SetPixel(x, y, new Color(1, 1, 1, Mathf.Pow((y + .5f) / h, 1.8f)));
        cone.Apply(true);
        return cone;
    }

    /// Night sky as an equirect map for Skybox/Panoramic: near-black zenith, a low city-glow band at the horizon,
    /// broken rain cloud lit from below.
    static Texture2D Sky()
    {
        if (sky) return sky;
        const int w = 512, h = 256; sky = NewTex(w, h, true, TextureWrapMode.Repeat);
        var zenith = new Color(.045f, .054f, .075f); var band = new Color(.19f, .17f, .165f); var cloud = new Color(.11f, .105f, .115f);   // sodium light pollution under the cloud deck
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float v = (y + .5f) / h;                 // 0 bottom, .5 horizon, 1 top
                float alt = (v - .5f) * 2f;              // -1..1
                Color c;
                if (alt < 0f) c = Color.Lerp(band * .6f, new Color(.02f, .02f, .025f), Mathf.Clamp01(-alt * 6f));
                else
                {
                    float glow = Mathf.Exp(-alt * 5f);
                    c = Color.Lerp(zenith, band, glow);
                    float u = (float)x / w;
                    float n = Mathf.PerlinNoise(u * 14f, alt * 9f + 3f) * .65f + Mathf.PerlinNoise(u * 41f + 7f, alt * 23f) * .35f;
                    float cl = Mathf.SmoothStep(.45f, .75f, n) * Mathf.Clamp01(1f - alt * 1.4f);
                    c = Color.Lerp(c, cloud * (.6f + glow * 1.4f), cl * .85f);
                }
                sky.SetPixel(x, y, c);
            }
        sky.Apply(true);
        return sky;
    }

    /// Window atlas: 32 x 32 cells (one window bay per cell). Whole floors light up together sometimes, otherwise
    /// windows are random, in warm, neutral and cool tints, some with curtains half drawn.
    static void Windows()
    {
        if (winAlbedo) return;
        const int n = 512, cellPx = 16;
        winAlbedo = NewTex(n, n, true, TextureWrapMode.Repeat);
        winEmit = NewTex(n, n, true, TextureWrapMode.Repeat);
        var rng = new System.Random(42);
        var facade = new Color(.22f, .21f, .2f); var glass = new Color(.03f, .035f, .045f);
        var tints = new[] { new Color(1f, .74f, .45f), new Color(1f, .86f, .66f), new Color(.86f, .9f, 1f), new Color(.7f, .82f, 1f), new Color(1f, .62f, .38f) };
        var a = new Color[n * n]; var e = new Color[n * n];
        for (int cy = 0; cy < n / cellPx; cy++)
        {
            bool floorLit = rng.NextDouble() < .18;
            var floorTint = tints[rng.Next(tints.Length)];
            bool ribbon = rng.NextDouble() < .22;   // some floors are office-style ribbon glazing
            for (int cx = 0; cx < n / cellPx; cx++)
            {
                bool lit = floorLit ? rng.NextDouble() < .85 : rng.NextDouble() < .3;
                var tint = floorLit ? floorTint : tints[rng.Next(tints.Length)];
                float bright = .35f + (float)rng.NextDouble() * .65f;
                bool curtain = rng.NextDouble() < .3;
                for (int py = 0; py < cellPx; py++)
                    for (int px = 0; px < cellPx; px++)
                    {
                        int x = cx * cellPx + px, y = cy * cellPx + py, i = y * n + x;
                        bool win = ribbon ? py >= 3 && py <= 12 : px >= 4 && px <= 11 && py >= 4 && py <= 12;   // ~1.7 m panes with real wall between bays
                        bool mullion = win && (ribbon ? px == 0 : px == 8);   // frame bars split each bay into panes
                        a[i] = win && !mullion ? glass : facade * (.9f + .2f * Mathf.PerlinNoise(x * .05f, y * .05f));
                        float k = 0f;
                        if (win && lit && !mullion)
                        {
                            k = bright * (curtain && py > 8 ? .3f : 1f);
                            k *= .7f + .3f * ((py - 4) / 8f);                 // rooms are lit from the ceiling
                            k *= .85f + .15f * Mathf.Sin(px * .7f);
                        }
                        // walls catch a faint warm city glow from below; dark glass a faint cool sky sheen
                        float glowUp = .012f + .01f * Mathf.PerlinNoise(x * .02f, y * .02f);
                        e[i] = tint * k + (win ? new Color(.006f, .008f, .012f) : new Color(glowUp * 1.1f, glowUp, glowUp * .9f));
                    }
            }
        }
        winAlbedo.SetPixels(a); winAlbedo.Apply(true);
        winEmit.SetPixels(e); winEmit.Apply(true);
    }

    // ---------- atmosphere ----------
    public static void Atmosphere(Light moon)
    {
        Look.Sky(Sky(), 1f, 0f, new Color(1f, 1f, 1f));
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(.17f, .175f, .19f);
        RenderSettings.ambientEquatorColor = new Color(.14f, .135f, .135f);
        RenderSettings.ambientGroundColor = new Color(.045f, .045f, .05f);
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Exponential;
        RenderSettings.fogColor = new Color(.078f, .08f, .088f);   // mist lit from below by the circuit
        RenderSettings.fogDensity = .0058f;
        moon.color = new Color(.78f, .82f, .92f);
        moon.intensity = .25f;
        moon.transform.rotation = Quaternion.Euler(38f, 210f, 0f);
    }

    // ---------- meshes ----------
    static Mesh unitBox;
    /// Unit cube (readable, so it can be merged), centred on the origin.
    public static Mesh Box()
    {
        if (unitBox) return unitBox;
        var v = new List<Vector3>(); var nr = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
        void Face(Vector3 n, Vector3 r, Vector3 u)
        {
            int b = v.Count; var c = n * .5f;
            v.Add(c - r * .5f - u * .5f); v.Add(c + r * .5f - u * .5f); v.Add(c - r * .5f + u * .5f); v.Add(c + r * .5f + u * .5f);
            for (int k = 0; k < 4; k++) nr.Add(n);
            uv.Add(new Vector2(0, 0)); uv.Add(new Vector2(1, 0)); uv.Add(new Vector2(0, 1)); uv.Add(new Vector2(1, 1));
            tri.AddRange(new[] { b, b + 2, b + 1, b + 1, b + 2, b + 3 });
        }
        Face(Vector3.forward, Vector3.left, Vector3.up); Face(Vector3.back, Vector3.right, Vector3.up);
        Face(Vector3.right, Vector3.forward, Vector3.up); Face(Vector3.left, Vector3.back, Vector3.up);
        Face(Vector3.up, Vector3.right, Vector3.forward); Face(Vector3.down, Vector3.left, Vector3.forward);
        unitBox = new Mesh { name = "Box" };
        unitBox.SetVertices(v); unitBox.SetNormals(nr); unitBox.SetUVs(0, uv); unitBox.SetTriangles(tri, 0);
        unitBox.RecalculateTangents(); unitBox.RecalculateBounds();
        return unitBox;
    }

    /// Accumulates quads / boxes into meshes of up to ~60k vertices.
    class Builder
    {
        readonly List<Vector3> v = new List<Vector3>(), n = new List<Vector3>();
        readonly List<Vector2> uv = new List<Vector2>();
        readonly List<Color> col = new List<Color>();
        readonly List<int> tri = new List<int>();
        readonly List<Mesh> done = new List<Mesh>();
        readonly string name;
        public Builder(string name) { this.name = name; }

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, Vector3 nrm, Color k)
        {
            if (v.Count > 60000) Cut();
            int i = v.Count;
            v.Add(a); v.Add(b); v.Add(c); v.Add(d);
            uv.Add(ua); uv.Add(ub); uv.Add(uc); uv.Add(ud);
            for (int q = 0; q < 4; q++) { n.Add(nrm); col.Add(k); }
            tri.AddRange(new[] { i, i + 2, i + 1, i + 1, i + 2, i + 3 });
        }

        void Cut()
        {
            if (v.Count == 0) return;
            var m = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
            m.SetVertices(v); m.SetNormals(n); m.SetUVs(0, uv); m.SetColors(col); m.SetTriangles(tri, 0);
            m.RecalculateBounds();
            done.Add(m);
            v.Clear(); n.Clear(); uv.Clear(); col.Clear(); tri.Clear();
        }

        public void Spawn(Transform parent, Material mat, bool tangents = false)
        {
            Cut();
            foreach (var m in done)
            {
                if (tangents) m.RecalculateTangents();
                var go = new GameObject(name) { isStatic = true };
                go.transform.SetParent(parent, false);
                go.AddComponent<MeshFilter>().sharedMesh = m;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = mat;
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
            }
            done.Clear();
        }
    }

    // ---------- ground and water ----------
    public static void Ground(Texture2D concreteDiff, Texture2D concreteNor, Texture2D waterNor)
    {
        var root = new GameObject("Ground").transform;
        // Wet concrete city floor, west of the quay.
        float x0 = -3000f, x1 = QuayX, z0 = -3000f, z1 = 3500f;
        var floor = Look.Pbr(concreteDiff, concreteNor, new Vector2((x1 - x0) / 9f, (z1 - z0) / 9f), .62f, new Color(.42f, .42f, .45f), 0f, .7f);
        var b = new Builder("Floor");
        b.Quad(new Vector3(x0, -.05f, z0), new Vector3(x1, -.05f, z0), new Vector3(x0, -.05f, z1), new Vector3(x1, -.05f, z1),
            new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1), Vector3.up, Color.white);
        b.Spawn(root, floor, true);

        // Harbour water: near-black, mirror-smooth, rippled by a faintly scaled normal map.
        var water = Look.Pbr(null, waterNor, new Vector2(400f, 650f), .86f, new Color(.007f, .011f, .016f), 0f, .5f);
        var w = new Builder("Water");
        w.Quad(new Vector3(QuayX, -1.1f, z0), new Vector3(4000f, -1.1f, z0), new Vector3(QuayX, -1.1f, z1), new Vector3(4000f, -1.1f, z1),
            new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1), Vector3.up, Color.white);
        w.Spawn(root, water, true);

        // Quay wall with a lit edge.
        var quay = Look.Pbr(concreteDiff, concreteNor, new Vector2(1, 1), .4f, new Color(.5f, .5f, .52f), 0f, 1f);
        var edge = Look.Emissive(new Color(1f, .78f, .5f), 2.2f);
        var batch = new RacerWorld.Batch(200f);
        for (float z = z0; z < z1; z += 60f)
        {
            batch.Add(Box(), Matrix4x4.TRS(new Vector3(QuayX + .6f, -.55f, z + 30f), Quaternion.identity, new Vector3(1.2f, 1.1f, 60f)), quay);
            batch.Add(Box(), Matrix4x4.TRS(new Vector3(QuayX + 1.15f, -.08f, z + 30f), Quaternion.identity, new Vector3(.08f, .06f, 60f)), edge);
        }
        batch.Flush(root, 0, false, false, true);
    }

    // ---------- city ----------
    /// Blocks on a jittered street grid around the circuit, west of the quay. Height grows with distance from the
    /// track (low pit-side buildings, towers further out). Windows use world-scale UVs so every block reads at the
    /// same floor height.
    public static void City(System.Func<Vector3, bool> keepOut)
    {
        Windows();
        var root = new GameObject("City").transform;
        var mat = new Material(Resources.Load<Material>("LitEmissive")) { enableInstancing = true };
        mat.SetTexture("_BaseMap", winAlbedo); mat.SetColor("_BaseColor", Color.white);
        mat.SetTexture("_EmissionMap", winEmit); mat.SetColor("_EmissionColor", Color.white * 2.4f);
        mat.SetFloat("_Smoothness", .6f); mat.SetFloat("_Metallic", .1f);
        var roofMat = Look.Pbr(null, null, Vector2.one, .45f, new Color(.16f, .16f, .17f), 0f);
        var beacon = Look.Emissive(new Color(1f, .08f, .05f), 6f);

        var slab = Look.Pbr(null, null, Vector2.one, .45f, new Color(.2f, .2f, .215f), 0f);
        var soffit = Look.Emissive(new Color(1f, .72f, .42f), 2.6f);
        var walls = new Builder("Blocks"); var roofs = new Builder("Roofs");
        var props = new RacerWorld.Batch(250f);
        var rng = new System.Random(5);
        const float bayW = 3.4f, floorH = 3.2f, tile = 32f;   // window atlas is 32 bays wide / 32 floors tall
        int count = 0;
        for (float gx = -520f; gx < QuayX - 10f; gx += 27f)
            for (float gz = -420f; gz < 880f; gz += 27f)
            {
                float jx = (float)rng.NextDouble() * 6f - 3f, jz = (float)rng.NextDouble() * 6f - 3f;
                float sx = 11f + (float)rng.NextDouble() * 10f, sz = 11f + (float)rng.NextDouble() * 10f;
                var c = new Vector3(gx + jx, 0, gz + jz);
                if (c.x + sx / 2f > QuayX - 4f) continue;
                float d = RacerWorld.DistToTrack(c.x, c.z);
                float r = Mathf.Max(sx, sz) * .72f;
                if (d < 20f + r) continue;                          // keep the barriers and run-off clear
                if (keepOut(c)) continue;
                if (rng.NextDouble() < .12) continue;               // squares and gaps break up the grid
                float h;
                if (d < 55f) h = 9f + (float)rng.NextDouble() * 16f;
                else if (d < 150f) h = 18f + (float)rng.NextDouble() * 45f;
                else h = 28f + (float)rng.NextDouble() * 95f;
                h = Mathf.Round(h / floorH) * floorH;
                float ou = rng.Next(32), ov = rng.Next(32);
                BoxWalls(walls, c, sx, sz, h, bayW * tile, floorH * tile, ou / 32f, ov / 32f);
                if (d < 170f) Facade(props, c, sx, sz, h, floorH, rng, slab, soffit);
                roofs.Quad(c + new Vector3(-sx / 2, h, -sz / 2), c + new Vector3(sx / 2, h, -sz / 2), c + new Vector3(-sx / 2, h, sz / 2), c + new Vector3(sx / 2, h, sz / 2),
                    Vector2.zero, Vector2.right, Vector2.up, Vector2.one, Vector3.up, Color.white);
                if (d >= 170f)   // rooftop plant and parapet on distant blocks too, so the aerial view is not hollow boxes
                {
                    props.Add(Box(), Matrix4x4.TRS(c + Vector3.up * (h + .5f), Quaternion.identity, new Vector3(sx + .3f, 1f, sz + .3f)), slab);
                    props.Add(Box(), Matrix4x4.TRS(c + new Vector3(sx * .12f, h + 2f, -sz * .1f), Quaternion.identity, new Vector3(sx * .4f, 3f, sz * .35f)), slab);
                }
                if (h > 60f) props.Add(Box(), Matrix4x4.TRS(c + Vector3.up * (h + .4f), Quaternion.identity, Vector3.one * .7f), beacon);
                count++;
            }
        // sodium streetlights along the city grid's streets (between the blocks), so the aerial view has lit streets
        var street = new List<Vector3>();
        var sodium = Look.Emissive(new Color(1f, .62f, .3f), 14f);
        void Lamp(Vector3 p)
        {
            if (RacerWorld.DistToTrack(p.x, p.z) < 16f || p.x > QuayX - 6f || keepOut(p)) return;
            street.Add(p);
            props.Add(Box(), Matrix4x4.TRS(p + Vector3.down * 3.75f, Quaternion.identity, new Vector3(.18f, 7.5f, .18f)), roofMat);
            props.Add(Box(), Matrix4x4.TRS(p, Quaternion.identity, new Vector3(.5f, .14f, .25f)), sodium);
        }
        for (float sx2 = -520f + 13.5f; sx2 < QuayX - 10f; sx2 += 27f)      // north-south streets
            for (float z = -420f; z < 880f; z += 22f) Lamp(new Vector3(sx2, 7.5f, z));
        for (float sz2 = -420f + 13.5f; sz2 < 880f; sz2 += 27f)              // east-west streets
            for (float x = -520f; x < QuayX - 10f; x += 22f) Lamp(new Vector3(x, 7.5f, sz2));
        Halos(root, street, 1.6f, 5f, new Color(1f, .6f, .28f), .5f);
        // sodium pools on the wet pavement under each street lamp, so the lamps light something
        var spools = new Builder("StreetPools");
        foreach (var lp in street)
        {
            if (RacerWorld.DistToTrack(lp.x, lp.z) > 160f) continue;   // far pools are slivers in fog: pure overdraw
            Vector3 c0 = new Vector3(lp.x, -.03f, lp.z); const float r = 5f;
            spools.Quad(c0 + new Vector3(r, 0, -r), c0 + new Vector3(-r, 0, -r), c0 + new Vector3(r, 0, r), c0 + new Vector3(-r, 0, r),
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1), Vector3.up, Color.white);
        }
        spools.Spawn(root, Glow(Radial(), new Color(1f, .58f, .26f) * .4f));
        foreach (Transform ch in root) if (ch.name == "StreetPools") ch.gameObject.layer = 2;   // not in the wet-road mirror
        walls.Spawn(root, mat);
        roofs.Spawn(root, roofMat);
        props.Flush(root, 0, false);
        RacerWorld.Info += " blocks:" + count;
    }

    /// Architectural depth for blocks near the circuit: a balcony slab ringing each floor (some floors with a warm
    /// strip light under the slab edge, as in lived-in apartment blocks) and pilaster fins on the corners.
    static void Facade(RacerWorld.Batch b, Vector3 c, float sx, float sz, float h, float floorH, System.Random rng, Material slab, Material soffit)
    {
        var box = Box();
        bool balconies = rng.NextDouble() < .75;
        float dep = .7f + (float)rng.NextDouble() * .5f;
        for (float y = floorH; y < h - .5f; y += floorH)
        {
            if (balconies)
            {
                b.Add(box, Matrix4x4.TRS(c + new Vector3(0, y, 0), Quaternion.identity, new Vector3(sx + dep * 2f, .22f, sz + dep * 2f)), slab);
                if (rng.NextDouble() < .28)
                {
                    int face = rng.Next(4);
                    var off = face switch { 0 => new Vector3(0, 0, sz / 2f + dep - .05f), 1 => new Vector3(0, 0, -sz / 2f - dep + .05f), 2 => new Vector3(sx / 2f + dep - .05f, 0, 0), _ => new Vector3(-sx / 2f - dep + .05f, 0, 0) };
                    var size = face < 2 ? new Vector3(sx * (.4f + (float)rng.NextDouble() * .6f), .05f, .06f) : new Vector3(.06f, .05f, sz * (.4f + (float)rng.NextDouble() * .6f));
                    b.Add(box, Matrix4x4.TRS(c + off + new Vector3(0, y - .14f, 0), Quaternion.identity, size), soffit);
                }
            }
            else
                b.Add(box, Matrix4x4.TRS(c + new Vector3(0, y, 0), Quaternion.identity, new Vector3(sx + .3f, .35f, sz + .3f)), slab);
        }
        foreach (var (fx, fz) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
            b.Add(box, Matrix4x4.TRS(c + new Vector3(fx * (sx / 2f + .15f), h / 2f, fz * (sz / 2f + .15f)), Quaternion.identity, new Vector3(.6f, h, .6f)), slab);
        // rooftop plant: a box or two and a parapet
        b.Add(box, Matrix4x4.TRS(c + new Vector3(0, h + .5f, 0), Quaternion.identity, new Vector3(sx + .2f, 1f, sz + .2f) - new Vector3(.0f, 0, 0)), slab);
        if (rng.NextDouble() < .6) b.Add(box, Matrix4x4.TRS(c + new Vector3(sx * .15f, h + 1.8f, -sz * .1f), Quaternion.identity, new Vector3(sx * .35f, 2.6f, sz * .3f)), slab);
    }

    static void BoxWalls(Builder b, Vector3 c, float sx, float sz, float h, float uSpan, float vSpan, float ou, float ov)
    {
        var p = new[] { c + new Vector3(-sx / 2, 0, -sz / 2), c + new Vector3(sx / 2, 0, -sz / 2), c + new Vector3(sx / 2, 0, sz / 2), c + new Vector3(-sx / 2, 0, sz / 2) };
        float u = ou;
        for (int k = 0; k < 4; k++)
        {
            var a = p[k]; var e = p[(k + 1) % 4];
            float len = Vector3.Distance(a, e);
            var nrm = Vector3.Cross(Vector3.up, e - a).normalized;
            float u1 = u + len / uSpan, v1 = ov + h / vSpan;
            b.Quad(a, e, a + Vector3.up * h, e + Vector3.up * h,
                new Vector2(u, ov), new Vector2(u1, ov), new Vector2(u, v1), new Vector2(u1, v1), nrm, Color.white);
            u = u1;
        }
    }

    // ---------- marina ----------
    public static void Marina()
    {
        var root = new GameObject("Marina").transform;
        // white gelcoat; a little emission stands in for the harbour's light bouncing off white hulls at night
        var hull = new Material(Resources.Load<Material>("LitEmissive"));
        hull.SetColor("_BaseColor", new Color(.5f, .52f, .55f)); hull.SetFloat("_Smoothness", .85f);
        hull.SetColor("_EmissionColor", new Color(.025f, .027f, .032f)); hull.enableInstancing = true;
        var hullDark = Look.Pbr(null, null, Vector2.one, .8f, new Color(.04f, .05f, .07f), .2f);
        var cabin = Look.Pbr(null, null, Vector2.one, .95f, new Color(.02f, .025f, .035f), .6f);
        var deck = Look.Emissive(new Color(1f, .8f, .55f), 3.2f);
        var porthole = Look.Emissive(new Color(.75f, .85f, 1f), 2.4f);
        var mast = Look.Pbr(null, null, Vector2.one, .6f, new Color(.6f, .62f, .66f), .8f);
        var tipRed = Look.Emissive(new Color(1f, .06f, .04f), 9f);
        var tipWhite = Look.Emissive(new Color(1f, .97f, .9f), 7f);
        var pontoon = Look.Pbr(null, null, Vector2.one, .55f, new Color(.3f, .27f, .23f), 0f);      // wet timber decking
        var cabinLit = Look.Emissive(new Color(1f, .72f, .42f), 1.6f);
        var deckLine = Look.Emissive(new Color(1f, .8f, .55f), .7f);   // soft courtesy lights, not neon outlines                                     // someone aboard: warm saloon glow
        var roof = Look.Pbr(null, null, Vector2.one, .7f, new Color(.09f, .095f, .1f), .3f);             // dark hardtop
        var pools = new Builder("MarinaPools");
        void Pool(Vector3 c, float r)
        {
            pools.Quad(c + new Vector3(r, 0, -r), c + new Vector3(-r, 0, -r), c + new Vector3(r, 0, r), c + new Vector3(-r, 0, r),
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1), Vector3.up, Color.white);
        }

        var batch = new RacerWorld.Batch(160f);
        var hullMesh = Hull();
        var rng = new System.Random(11);
        var box = Box();
        // Pontoons run east from the quay; yachts moor on both sides of each.
        for (float pz = -260f; pz < 760f; pz += 46f)
        {
            float len = 90f + (float)rng.NextDouble() * 70f;
            batch.Add(box, Matrix4x4.TRS(new Vector3(QuayX + len / 2f, -.75f, pz), Quaternion.identity, new Vector3(len, .3f, 2.4f)), pontoon);
            for (float bx = QuayX + 4f; bx < QuayX + len; bx += 11f)
                foreach (int bs in new[] { -1, 1 })
                {
                    batch.Add(box, Matrix4x4.TRS(new Vector3(bx, -.35f, pz + bs * 1.05f), Quaternion.identity, new Vector3(.18f, .5f, .18f)), deck);
                    Pool(new Vector3(bx, -1.08f, pz + bs * 1.6f), 4.5f);   // warm pool on the water beside the bollard
                }
            for (float px = QuayX + 8f; px < QuayX + len - 6f; px += 7.5f + (float)rng.NextDouble() * 4f)
                foreach (int side in new[] { -1, 1 })
                {
                    if (rng.NextDouble() < .3) continue;
                    float L = 12f + (float)rng.NextDouble() * 8f, W = Mathf.Lerp(3.8f, 5.4f, (L - 12f) / 8f);
                    var o = new Vector3(px, -1.1f, pz + side * (1.2f + L / 2f + .6f));
                    var rot = Quaternion.Euler(0, (side > 0 ? 0f : 180f) + ((float)rng.NextDouble() - .5f) * 4f, 0);
                    Matrix4x4 M(Vector3 lp, Vector3 s) => Matrix4x4.TRS(o + rot * lp, rot, s);
                    bool dark = rng.NextDouble() < .35, lit = rng.NextDouble() < .4;
                    if (lit)
                    {
                        Pool(o + new Vector3(0, .02f, 0), W * 1.2f);
                        batch.Add(box, M(new Vector3(0, 1.32f, -L * .38f), new Vector3(W * .5f, .02f, L * .12f)), cabinLit);   // lit aft cockpit
                    }
                    // lofted hull: V bottom, flared topsides, pointed bow with sheer; deck at local y 1.3
                    batch.Add(hullMesh, M(new Vector3(0, -.6f, 0), new Vector3(W, 1.9f, L)), dark ? hullDark : hull);
                    float tiers = L > 16.5f ? 3 : 2;
                    for (int t = 0; t < tiers; t++)
                    {
                        float k = 1f - t * .24f, y0 = 1.3f + t * 1.05f;
                        batch.Add(box, M(new Vector3(0, y0 + .5f, -L * (.06f + t * .04f)), new Vector3(W * .66f * k, 1f, L * .46f * k)), hull);            // white superstructure
                        batch.Add(box, M(new Vector3(0, y0 + .55f, -L * (.06f + t * .04f) + .05f), new Vector3(W * .68f * k, .42f, L * .43f * k)), lit && t == 0 ? cabinLit : cabin);   // wrap-around glazing
                        batch.Add(box, M(new Vector3(0, y0 + 1.01f, -L * (.06f + t * .04f)), new Vector3(W * .6f * k, .04f, L * .42f * k)), roof);
                        batch.Add(box, M(new Vector3(0, y0 + .02f, -L * (.06f + t * .04f)), new Vector3(W * .64f * k, .03f, L * .44f * k)), deckLine);        // deck light line
                    }
                    batch.Add(box, M(new Vector3(W * .47f, .75f, -L * .05f), new Vector3(.02f, .12f, L * .45f)), porthole);
                    batch.Add(box, M(new Vector3(-W * .47f, .75f, -L * .05f), new Vector3(.02f, .12f, L * .45f)), porthole);
                    if (L > 14.5f && rng.NextDouble() < .7)
                    {
                        float mh = L * 1.25f;
                        batch.Add(box, M(new Vector3(0, 1.3f + mh / 2f, L * .12f), new Vector3(.16f, mh, .16f)), mast);
                        batch.Add(box, M(new Vector3(0, 1.3f + mh + .15f, L * .12f), Vector3.one * .3f), rng.NextDouble() < .5 ? tipRed : tipWhite);
                    }
                }
        }
        batch.Flush(root, 0, false, false, true);
        pools.Spawn(root, Glow(Radial(), new Color(1f, .68f, .38f) * .6f));
        foreach (Transform ch in root) if (ch.name == "MarinaPools") ch.gameObject.layer = 2;
    }

    /// Unit yacht hull: length 1 along z (bow at +z), beam 1, keel y 0 to deck y 1, with a rising sheer at the bow.
    static Mesh hull;
    static Mesh Hull()
    {
        if (hull) return hull;
        var v = new List<Vector3>(); var tri = new List<int>();
        const int S = 24;
        int ringN = 6;
        for (int i = 0; i <= S; i++)
        {
            float u = i / (float)S, z = u - .5f;
            float w = u < .55f ? Mathf.Lerp(.44f, .5f, Mathf.Sin(u / .55f * Mathf.PI * .5f)) : .5f * Mathf.Sqrt(Mathf.Max(0f, 1f - Mathf.Pow((u - .55f) / .45f, 2f)));
            w = Mathf.Max(w, .004f);
            float deckY = 1f + Mathf.Pow(Mathf.Max(0f, u - .6f) / .4f, 2f) * .12f;
            float keelY = u > .8f ? Mathf.Lerp(0f, .45f, (u - .8f) / .2f) : 0f;   // the forefoot sweeps up into the stem
            v.Add(new Vector3(w, deckY, z)); v.Add(new Vector3(w * .97f, .55f, z)); v.Add(new Vector3(w * .55f, Mathf.Max(keelY, .12f), z));
            v.Add(new Vector3(-w * .55f, Mathf.Max(keelY, .12f), z)); v.Add(new Vector3(-w * .97f, .55f, z)); v.Add(new Vector3(-w, deckY, z));
        }
        for (int i = 0; i < S; i++)
            for (int k = 0; k < ringN; k++)
            {
                int a = i * ringN + k, b = i * ringN + (k + 1) % ringN, c = a + ringN, d = b + ringN;
                tri.AddRange(new[] { a, b, c, b, d, c });
            }
        // transom
        for (int k = 1; k < ringN - 1; k++) tri.AddRange(new[] { 0, k + 1, k });
        var m = new Mesh { name = "Hull" };
        m.SetVertices(v); m.SetTriangles(tri, 0); m.RecalculateNormals();
        // make sure the deck faces up (winding is easy to get backwards); flip every triangle if not
        if (m.normals[0].x < 0f)
        {
            for (int i = 0; i < tri.Count; i += 3) { int t = tri[i]; tri[i] = tri[i + 1]; tri[i + 1] = t; }
            m.SetTriangles(tri, 0); m.RecalculateNormals();
        }
        m.RecalculateTangents(); m.RecalculateBounds();
        hull = m;
        return hull;
    }

    // ---------- floodlights ----------
    /// Street-circuit floodlights on both sides every ~28 m: tall masts with an arm reaching over the track and a big
    /// rectangular LED panel tilted at the racing line. The panels are very bright emissive (they bloom, and the wet
    /// road mirrors them through WetRoad). Each lamp also gets a soft halo in the rain (one billboard particle each), a
    /// light pool stretched along the track, and a faint cone in the haze. Real lights are not used: one road mesh only
    /// takes a few per-object lights, so the light on the road is painted with additive geometry instead.
    public static void Floodlights(Vector3[] pts, Vector3[] tan, Vector3[] nrm, float spacing, float half, float wallIn)
    {
        var root = new GameObject("Floodlights").transform;
        var steel = Look.Pbr(null, null, Vector2.one, .45f, new Color(.05f, .052f, .056f), .6f);
        // LED panel face: a 4 x 10 grid of lens cells with dark gaps, so the head reads as a fixture, not a white card
        var grid = NewTex(40, 16, true, TextureWrapMode.Clamp);
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 40; x++)
            {
                bool cell = (x % 4) != 0 && (y % 4) != 0 && x > 0 && x < 39 && y > 0 && y < 15;
                grid.SetPixel(x, y, cell ? Color.white : new Color(.06f, .06f, .06f));
            }
        grid.Apply(true);
        Material LampMat(Color c, float k)
        {
            var m = Look.Emissive(c, k);
            m.SetTexture("_EmissionMap", grid); m.SetTexture("_BaseMap", grid); m.EnableKeyword("_EMISSION");
            return m;
        }
        var lamp = LampMat(new Color(.93f, .96f, 1f), 9f);
        var lampWarm = LampMat(new Color(1f, .88f, .7f), 8f);   // every third head an older, warmer fixture
        var batch = new RacerWorld.Batch(120f);
        var pools = new Builder("LightPools"); var cones = new Builder("LightCones");
        var halos = new List<Vector3>();
        int n = pts.Length, step = Mathf.Max(1, Mathf.RoundToInt(28f / spacing)), k = 0;
        var box = Box();
        for (int i = 0; i < n; i += step, k++)
            foreach (int side in new[] { -1, 1 })
            {
                int ii = (i + (side > 0 ? step / 2 : 0)) % n;   // the two rows are staggered by half a bay
                var t = tan[ii]; var nr = nrm[ii] * side;
                var basePos = pts[ii] + nr * (wallIn + 1.6f);
                const float H = 13.5f;
                var head = pts[ii] + nr * (half - 1.2f) + Vector3.up * (H - .6f);
                var rot = Quaternion.LookRotation(t, Vector3.up);
                // mast, arm, panel housing, and the LED face tilted 32 degrees toward the track centre
                batch.Add(box, Matrix4x4.TRS(basePos + Vector3.up * H / 2f, rot, new Vector3(.34f, H, .34f)), steel);
                var armMid = (basePos + head) / 2f; armMid.y = H;
                float armLen = Vector3.Distance(new Vector3(basePos.x, 0, basePos.z), new Vector3(head.x, 0, head.z)) + .4f;
                batch.Add(box, Matrix4x4.TRS(armMid, Quaternion.LookRotation(nr, Vector3.up), new Vector3(.2f, .22f, armLen)), steel);
                var tilt = Quaternion.LookRotation(t, Vector3.up) * Quaternion.Euler(0, 0, side * 32f);
                batch.Add(box, Matrix4x4.TRS(head + tilt * new Vector3(0, .16f, 0), tilt, new Vector3(1.25f, .26f, 3.1f)), steel);
                batch.Add(box, Matrix4x4.TRS(head, tilt, new Vector3(1.05f, .06f, 2.85f)), (k + (side > 0 ? 1 : 0)) % 3 == 0 ? lampWarm : lamp);
                halos.Add(head - Vector3.up * .25f);

                float tint = .9f + .1f * Mathf.Sin(ii);
                var poolC = pts[ii] + nr * (half * .25f) + Vector3.up * .035f;
                var r = Vector3.Cross(Vector3.up, t).normalized;
                float across = half + 1.5f, along = 15f;
                pools.Quad(poolC - r * across - t * along, poolC + r * across - t * along, poolC - r * across + t * along, poolC + r * across + t * along,
                    new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1), Vector3.up, new Color(1, 1, 1, tint));
                // cone: 12 segments from the panel down to the pool
                const int seg = 12; float r0 = .7f, r1 = 6.5f;
                var top = head - Vector3.up * .1f; var bottom = poolC;
                var axis = (bottom - top).normalized;
                var ax1 = Vector3.Cross(axis, Vector3.right).normalized; var ax2 = Vector3.Cross(axis, ax1);
                for (int s2 = 0; s2 < seg; s2++)
                {
                    float a0 = s2 * Mathf.PI * 2f / seg, a1 = (s2 + 1) * Mathf.PI * 2f / seg;
                    Vector3 d0 = ax1 * Mathf.Cos(a0) + ax2 * Mathf.Sin(a0), d1 = ax1 * Mathf.Cos(a1) + ax2 * Mathf.Sin(a1);
                    cones.Quad(bottom + d0 * r1, bottom + d1 * r1, top + d0 * r0, top + d1 * r0,
                        new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1), -axis, Color.white);
                }
            }
        batch.Flush(root, 0, false, false, true);
        pools.Spawn(root, Glow(Radial(), new Color(.95f, .97f, 1f) * .05f));
        cones.Spawn(root, Glow(Cone(), new Color(.85f, .9f, 1f) * .035f));
        Halos(root, halos);
        LampHeads = halos;
    }

    public static List<Vector3> LampHeads = new List<Vector3>();

    /// Real light where it matters: three spot lights jump to the floodlights nearest the target each frame, so the
    /// car (and the road, walls and rivals around it) is lit by the lamps it is actually passing, and light sweeps
    /// over the bodywork lamp by lamp.
    public class LampRig : MonoBehaviour
    {
        public Transform target;
        readonly Light[] lights = new Light[3];
        void Start()
        {
            for (int i = 0; i < lights.Length; i++)
            {
                var l = new GameObject("LampSpot" + i).AddComponent<Light>();
                l.type = LightType.Spot; l.range = 40f; l.spotAngle = 70f; l.innerSpotAngle = 25f;
                l.intensity = 6f; l.color = new Color(.96f, .97f, 1f); l.shadows = LightShadows.None;
                lights[i] = l;
            }
        }
        void LateUpdate()
        {
            if (!target || LampHeads.Count == 0) return;
            var p = target.position;
            int a = -1, b = -1, c = -1; float da = 1e9f, db = 1e9f, dc = 1e9f;
            for (int i = 0; i < LampHeads.Count; i++)
            {
                float d = (LampHeads[i] - p).sqrMagnitude;
                if (d < da) { c = b; dc = db; b = a; db = da; a = i; da = d; }
                else if (d < db) { c = b; dc = db; b = i; db = d; }
                else if (d < dc) { c = i; dc = d; }
            }
            int[] pick = { a, b, c };
            for (int k = 0; k < 3; k++)
            {
                var l = lights[k];
                if (pick[k] < 0) { l.enabled = false; continue; }
                l.enabled = true;
                var h = LampHeads[pick[k]];
                l.transform.position = h;
                var aim = p + Vector3.up * .5f;   // light the car itself; the cone spills onto the road around it
                l.transform.rotation = Quaternion.LookRotation(aim - h);
            }
        }
    }

    /// One camera-facing glow per lamp: the bloom of a floodlight seen through rain. A paused particle system holds them
    /// all, so it is one draw and always faces the camera.
    static void Halos(Transform root, List<Vector3> at, float inner = 4.2f, float outer = 11f, Color? tint = null, float gain = .55f)
    {
        var v = new List<Vector3>(); var uv = new List<Vector2>(); var sz = new List<Vector2>(); var col = new List<Color>(); var tri = new List<int>();
        foreach (var p in at)
        {
            int b = v.Count;
            foreach (var c in new[] { new Vector2(-1, -1), new Vector2(1, -1), new Vector2(-1, 1), new Vector2(1, 1) })
            { v.Add(p); uv.Add(c); sz.Add(new Vector2(inner, 0)); col.Add(Color.white); }
            tri.AddRange(new[] { b, b + 2, b + 1, b + 1, b + 2, b + 3 });
            // a wider, fainter outer glow: the lamp seen through rain
            b = v.Count;
            foreach (var c in new[] { new Vector2(-1, -1), new Vector2(1, -1), new Vector2(-1, 1), new Vector2(1, 1) })
            { v.Add(p); uv.Add(c); sz.Add(new Vector2(outer, 0)); col.Add(new Color(1, 1, 1, .35f)); }
            tri.AddRange(new[] { b, b + 2, b + 1, b + 1, b + 2, b + 3 });
        }
        var m = new Mesh { name = "Halos", indexFormat = IndexFormat.UInt32 };
        m.SetVertices(v); m.SetUVs(0, uv); m.SetUVs(1, sz); m.SetColors(col); m.SetTriangles(tri, 0);
        m.RecalculateBounds();
        var bnd = m.bounds; bnd.Expand(24f); m.bounds = bnd;
        var go = new GameObject("Halos");
        go.transform.SetParent(root, false);
        go.AddComponent<MeshFilter>().sharedMesh = m;
        var r = go.AddComponent<MeshRenderer>();
        var mat = new Material(Resources.Load<Material>("GlowBillboard"));
        mat.SetTexture("_MainTex", Radial()); mat.SetColor("_Color", (tint ?? new Color(.85f, .9f, 1f)) * gain);
        r.sharedMaterial = mat; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
    }

    // ---------- weather and car effects ----------
    public static ParticleSystem Rain(Transform cam, bool mobile)
    {
        var go = new GameObject("Rain") { layer = 2 };   // IgnoreRaycast: kept out of the wet-road mirror
        go.transform.SetParent(cam, false);
        go.transform.localPosition = new Vector3(0, 9f, 17f);   // the volume sits in view: drops start 4 m out, none smear across the lens
        var ps = go.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = .9f; main.startSpeed = 0f; main.startSize = new ParticleSystem.MinMaxCurve(.016f, .048f);   // varied drop widths, not uniform lines
        main.startColor = new ParticleSystem.MinMaxGradient(new Color(.7f, .76f, .88f, .22f), new Color(.75f, .8f, .9f, .6f));
        // budget: half the drops of a camera-centred box, all inside the view cone, so the same density reads on screen
        main.maxParticles = mobile ? 1200 : 2600;
        var em = ps.emission; em.rateOverTime = mobile ? 1000 : 2600;
        var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(28f, .1f, 26f);
        var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.World;
        vel.x = new ParticleSystem.MinMaxCurve(-2.2f, -.6f); vel.y = new ParticleSystem.MinMaxCurve(-28f, -18f); vel.z = new ParticleSystem.MinMaxCurve(-.5f, .5f);
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Stretch;
        r.velocityScale = .028f; r.lengthScale = 1f;
        r.sharedMaterial = Glow(Radial(), new Color(.55f, .6f, .7f));
        r.shadowCastingMode = ShadowCastingMode.Off;
        ps.Play();
        return ps;
    }

    /// Wheel spray behind a car on the wet road; the game sets the emission rate from the car's speed every frame.
    public static ParticleSystem Spray(Transform car)
    {
        var go = new GameObject("Spray");
        go.transform.SetParent(car, false);
        go.transform.localPosition = new Vector3(0, .35f, -2.1f);
        go.transform.localRotation = Quaternion.Euler(-12f, 180f, 0f);
        var ps = go.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = new ParticleSystem.MinMaxCurve(.6f, 1.2f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(3f, 9f);
        main.startSize = new ParticleSystem.MinMaxCurve(.9f, 1.8f);
        main.startColor = new Color(.82f, .86f, .93f, .045f);
        main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
        main.gravityModifier = .12f;
        main.maxParticles = 1200;
        var em = ps.emission; em.rateOverTime = 0f;
        var sh = ps.shape; sh.shapeType = ParticleSystemShapeType.Box; sh.scale = new Vector3(1.9f, .3f, .4f);   // full rear-tyre width
        var vel = ps.velocityOverLifetime; vel.enabled = true; vel.space = ParticleSystemSimulationSpace.Local;
        vel.x = new ParticleSystem.MinMaxCurve(-1.5f, 1.5f); vel.y = new ParticleSystem.MinMaxCurve(.8f, 2.6f); vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);
        var drag = ps.limitVelocityOverLifetime; drag.enabled = true; drag.drag = 1.6f; drag.multiplyDragByParticleSize = false;
        var sol = ps.sizeOverLifetime; sol.enabled = true;
        sol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, .6f, 1f, 3.2f));
        var col = ps.colorOverLifetime; col.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, .15f), new GradientAlphaKey(0f, 1f) });
        col.color = new ParticleSystem.MinMaxGradient(g);
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Billboard;
        r.sharedMaterial = new Material(G.LineMat()) { mainTexture = Radial() };
        r.shadowCastingMode = ShadowCastingMode.Off;
        ps.Play();
        // rooster tails: a narrow streaky plume thrown up and back off each rear tyre, parented under the spray so the
        // game's per-frame rate drives both
        foreach (int s in new[] { -1, 1 })
        {
            var rg = new GameObject("Rooster");
            rg.transform.SetParent(car, false);
            rg.transform.localPosition = new Vector3(s * .98f, .22f, -2.12f);
            rg.transform.localRotation = Quaternion.Euler(-28f, 180f, 0f);
            rg.transform.SetParent(go.transform, true);
            var rp = rg.AddComponent<ParticleSystem>();
            var rm = rp.main;
            rm.simulationSpace = ParticleSystemSimulationSpace.World;
            rm.startLifetime = new ParticleSystem.MinMaxCurve(.25f, .55f);
            rm.startSpeed = new ParticleSystem.MinMaxCurve(5f, 11f);
            rm.startSize = new ParticleSystem.MinMaxCurve(.12f, .34f);
            rm.startColor = new Color(.85f, .89f, .96f, .16f);
            rm.gravityModifier = .9f;
            rm.maxParticles = 600;
            var rem = rp.emission; rem.rateOverTime = 0f;
            var rsh = rp.shape; rsh.shapeType = ParticleSystemShapeType.Cone; rsh.angle = 9f; rsh.radius = .14f;
            var rsol = rp.sizeOverLifetime; rsol.enabled = true;
            rsol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.EaseInOut(0f, .5f, 1f, 2.6f));
            var rcol = rp.colorOverLifetime; rcol.enabled = true; rcol.color = new ParticleSystem.MinMaxGradient(g);
            var rr = rg.GetComponent<ParticleSystemRenderer>();
            rr.renderMode = ParticleSystemRenderMode.Stretch; rr.velocityScale = .06f; rr.lengthScale = 1.6f;
            rr.sharedMaterial = r.sharedMaterial;
            rr.shadowCastingMode = ShadowCastingMode.Off;
            rp.Play();
        }
        return ps;
    }

    /// Soft dark blob under a car (alpha-blended, drawn after the wet reflection), so the tyres and floor sit on the
    /// road instead of floating over the mirror.
    public static void ContactShadow(Transform car)
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Object.Destroy(q.GetComponent<Collider>());
        q.name = "ContactShadow";
        q.transform.SetParent(car, false);
        q.transform.localPosition = new Vector3(0, .065f, -.05f);
        q.transform.localRotation = Quaternion.Euler(90f, 0, 0);
        q.transform.localScale = new Vector3(2.9f, 6.4f, 1f);
        var m = new Material(G.LineMat()) { mainTexture = Radial(), color = new Color(0, 0, 0, .95f), renderQueue = 3050 };
        var r = q.GetComponent<MeshRenderer>(); r.sharedMaterial = m; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
    }

    /// Red glow from the rain light onto the wet road behind a car.
    public static void RearGlow(Transform car)
    {
        var l = new GameObject("RearGlow").AddComponent<Light>();
        l.transform.SetParent(car, false);
        l.transform.localPosition = new Vector3(0, .3f, -3.4f);
        l.type = LightType.Point; l.range = 7f; l.intensity = 1.3f; l.color = new Color(1f, .08f, .05f); l.shadows = LightShadows.None;
    }

    public static Light Headlights(Transform car)
    {
        var l = new GameObject("Headlights").AddComponent<Light>();
        l.transform.SetParent(car, false);
        l.transform.localPosition = new Vector3(0, .75f, 2.0f);
        l.transform.localRotation = Quaternion.Euler(7f, 0, 0);
        l.type = LightType.Spot;
        l.range = 60f; l.spotAngle = 62f; l.innerSpotAngle = 30f;
        l.intensity = 9f;
        l.color = new Color(1f, .95f, .86f);
        l.shadows = LightShadows.None;
        return l;
    }
}
