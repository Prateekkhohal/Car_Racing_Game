using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// Apex Line's hero car, built entirely in code: an original open-wheel racer (no real team, no real livery).
/// Units are metres, +z forward, y = 0 on the road.
///   tub + nose      lofted superellipse sections (one smooth surface, paint over carbon)
///   sidepods        lofted on each side, dark inlets
///   engine cover    shark-fin loft from the airbox back to the rear wing
///   wings           extruded cambered profiles, three front elements and two rear, with endplates
///   floor           flat plate and a diffuser ramp
///   halo, driver    swept tube; helmet with a visor band
///   suspension      wishbones and push rods as thin tubes to each hub
///   wheels          lathe-turned wet tyres (blue sidewall ring), spoked rims, brake discs
///   lights          LED rain-light cluster and endplate LEDs (swapped between TailOn / TailOff by the game)
public static class RacerCar
{
    public const float WheelR = .36f;
    const float FrontZ = 1.75f, RearZ = -1.85f, FrontTrack = .80f, RearTrack = .78f;

    // ---------- mesh builder ----------
    class MB
    {
        public readonly List<Vector3> v = new List<Vector3>();
        public readonly List<Vector2> uv = new List<Vector2>();
        public readonly List<int> t = new List<int>();
        public readonly List<int> tLow = new List<int>();   // triangles below the livery line (see Loft splitSin)

        /// Rings of equal length joined into a surface. Closed rings wrap; ends optionally capped.
        /// `splitSin` < 1: quads whose angle around the ring has sin below it go to tLow, so the livery line runs
        /// exactly along the surface's own lengthwise edges (a clean line, not a zigzag).
        public void Loft(List<Vector3[]> rings, bool capStart, bool capEnd, float splitSin = 2f)
        {
            int n = rings[0].Length, b = v.Count;
            for (int r = 0; r < rings.Count; r++)
                for (int i = 0; i <= n; i++) { v.Add(rings[r][i % n]); uv.Add(new Vector2(i / (float)n, r / (float)(rings.Count - 1))); }
            int w = n + 1;
            for (int r = 0; r < rings.Count - 1; r++)
                for (int i = 0; i < n; i++)
                {
                    int a = b + r * w + i, c = a + w;
                    bool low = splitSin < 1f && Mathf.Sin((i + .5f) * Mathf.PI * 2f / n) < splitSin;
                    (low ? tLow : t).AddRange(new[] { a, c, a + 1, a + 1, c, c + 1 });
                }
            if (capStart) Cap(rings[0], false);
            if (capEnd) Cap(rings[rings.Count - 1], true);
        }

        void Cap(Vector3[] ring, bool flip)
        {
            var c = Vector3.zero; foreach (var p in ring) c += p; c /= ring.Length;
            int b = v.Count; v.Add(c); uv.Add(new Vector2(.5f, .5f));
            foreach (var p in ring) { v.Add(p); uv.Add(Vector2.zero); }
            for (int i = 0; i < ring.Length; i++)
            {
                int a = b + 1 + i, d = b + 1 + (i + 1) % ring.Length;
                if (flip) t.AddRange(new[] { b, a, d }); else t.AddRange(new[] { b, d, a });
            }
        }

        public void Tube(IList<Vector3> path, float radius, int sides = 8)
        {
            var rings = new List<Vector3[]>();
            for (int k = 0; k < path.Count; k++)
            {
                var dir = (path[Mathf.Min(k + 1, path.Count - 1)] - path[Mathf.Max(k - 1, 0)]).normalized;
                var side = Vector3.Cross(dir, Mathf.Abs(dir.y) > .9f ? Vector3.right : Vector3.up).normalized;
                var up = Vector3.Cross(side, dir);
                var ring = new Vector3[sides];
                for (int i = 0; i < sides; i++)
                {
                    float a = i * Mathf.PI * 2f / sides;
                    ring[i] = path[k] + (side * Mathf.Cos(a) + up * Mathf.Sin(a)) * radius;
                }
                rings.Add(ring);
            }
            Loft(rings, true, true);
        }

        public void Box(Vector3 c, Vector3 size, Quaternion rot)
        {
            var h = size * .5f;
            void Face(Vector3 n, Vector3 r, Vector3 u, float hn, float hr, float hu)
            {
                int b = v.Count;
                var o = c + rot * (n * hn);
                Vector3 R = rot * (r * hr), U = rot * (u * hu);
                v.Add(o - R - U); v.Add(o + R - U); v.Add(o - R + U); v.Add(o + R + U);
                uv.Add(Vector2.zero); uv.Add(Vector2.right); uv.Add(Vector2.up); uv.Add(Vector2.one);
                t.AddRange(new[] { b, b + 2, b + 1, b + 1, b + 2, b + 3 });
            }
            Face(Vector3.forward, Vector3.left, Vector3.up, h.z, h.x, h.y);
            Face(Vector3.back, Vector3.right, Vector3.up, h.z, h.x, h.y);
            Face(Vector3.right, Vector3.forward, Vector3.up, h.x, h.z, h.y);
            Face(Vector3.left, Vector3.back, Vector3.up, h.x, h.z, h.y);
            Face(Vector3.up, Vector3.right, Vector3.forward, h.y, h.x, h.z);
            Face(Vector3.down, Vector3.left, Vector3.forward, h.y, h.x, h.z);
        }

        /// Cambered wing element across x: chord along z, leading edge at `lead`, pitched by `pitch` degrees.
        public void Wing(float span, float chord, float thick, Vector3 lead, float pitch, int segs = 14)
        {
            var prof = new List<Vector2>();   // (z back from leading edge, y), closed loop: upper surface then lower
            for (int i = 0; i <= segs; i++)
            {
                float s = i / (float)segs, z = -s * chord;
                float camber = Mathf.Sin(s * Mathf.PI) * chord * .07f;
                float th = thick * (1.2f * Mathf.Sqrt(s) - s) * 1.4f;
                prof.Add(new Vector2(z, camber + th * .5f));
            }
            for (int i = segs - 1; i >= 1; i--)
            {
                float s = i / (float)segs, z = -s * chord;
                float camber = Mathf.Sin(s * Mathf.PI) * chord * .07f;
                float th = thick * (1.2f * Mathf.Sqrt(s) - s) * 1.4f;
                prof.Add(new Vector2(z, camber - th * .5f));
            }
            var q = Quaternion.Euler(pitch, 0, 0);
            var rings = new List<Vector3[]>();
            foreach (float x in new[] { -span / 2f, span / 2f })
            {
                var ring = new Vector3[prof.Count];
                for (int i = 0; i < prof.Count; i++) ring[i] = lead + new Vector3(x, 0, 0) + q * new Vector3(0, prof[i].y, prof[i].x);
                rings.Add(ring);
            }
            Loft(rings, true, true);
        }

        /// Wing element lofted through many span stations: outboard of `bendAt` (fraction of the half span) it
        /// rises by `rise`, sweeps back by `sweep` and pitches up by `dPitch`, like a modern front wing curling up
        /// into its endplate, or (negative rise) a spoon rear wing whose tips droop into rounded endplates.
        public void WingCurved(float span, float chord, float thick, Vector3 lead, float pitch,
                               float rise, float sweep, float dPitch, float bendAt = .45f, int stations = 24, int segs = 12)
        {
            var prof = new List<Vector2>();
            for (int i = 0; i <= segs; i++)
            {
                float s = i / (float)segs;
                prof.Add(new Vector2(-s * chord, Mathf.Sin(s * Mathf.PI) * chord * .07f + thick * (1.2f * Mathf.Sqrt(s) - s) * .7f));
            }
            for (int i = segs - 1; i >= 1; i--)
            {
                float s = i / (float)segs;
                prof.Add(new Vector2(-s * chord, Mathf.Sin(s * Mathf.PI) * chord * .07f - thick * (1.2f * Mathf.Sqrt(s) - s) * .7f));
            }
            var rings = new List<Vector3[]>();
            for (int k = 0; k <= stations; k++)
            {
                float x = Mathf.Lerp(-span / 2f, span / 2f, k / (float)stations);
                float u = Mathf.Abs(x) / (span / 2f);
                float b = Mathf.Clamp01((u - bendAt) / (1f - bendAt)); b = b * b * (3f - 2f * b);
                var q = Quaternion.Euler(pitch - dPitch * b, 0, 0);
                var o = lead + new Vector3(x, rise * b * b, -sweep * b);
                var ring = new Vector3[prof.Count];
                for (int i = 0; i < prof.Count; i++) ring[i] = o + q * new Vector3(0, prof[i].y, prof[i].x);
                rings.Add(ring);
            }
            Loft(rings, true, true);
        }

        /// Flat plate in the y-z plane at x, outline given as (z, y) points (convex or star-shaped about its centre).
        public void Plate(float x, IList<Vector2> outline, float thick)
        {
            var a = new Vector3[outline.Count]; var bb = new Vector3[outline.Count];
            for (int i = 0; i < outline.Count; i++)
            {
                a[i] = new Vector3(x - thick / 2f, outline[i].y, outline[i].x);
                bb[i] = new Vector3(x + thick / 2f, outline[i].y, outline[i].x);
            }
            Loft(new List<Vector3[]> { a, bb }, true, true);
            System.Array.Reverse(a); System.Array.Reverse(bb);   // and the other winding: visible from both sides
            Loft(new List<Vector3[]> { a, bb }, true, true);
        }

        /// Surface of revolution about the local x axis: profile points are (x along the axle, radius).
        public void Lathe(IList<Vector2> prof, int segs, Vector3 centre)
        {
            var rings = new List<Vector3[]>();
            foreach (var p in prof)
            {
                var ring = new Vector3[segs];
                for (int i = 0; i < segs; i++)
                {
                    float a = i * Mathf.PI * 2f / segs;
                    ring[i] = centre + new Vector3(p.x, Mathf.Cos(a) * p.y, -Mathf.Sin(a) * p.y);   // winding faces outward for increasing x
                }
                rings.Add(ring);
            }
            Loft(rings, false, false);
        }

        /// Two meshes from one surface: triangles whose centre is below `y` go to `lower` (exposed carbon), the rest
        /// stay painted. Gives the two-tone livery line along the bodywork.
        public Mesh ToMeshSplit(string name, out Mesh lower)
        {
            Mesh Make(List<int> tri, string nm)
            {
                var m = new Mesh { name = nm, indexFormat = IndexFormat.UInt32 };
                m.SetVertices(v); m.SetUVs(0, uv); m.SetTriangles(tri, 0);
                m.RecalculateNormals(); m.RecalculateTangents(); m.RecalculateBounds();
                return m;
            }
            lower = Make(tLow, name + "Lower");
            return Make(t, name);
        }

        public Mesh ToMesh(string name)
        {
            var m = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
            m.SetVertices(v); m.SetUVs(0, uv); m.SetTriangles(t, 0);
            m.RecalculateNormals(); m.RecalculateTangents(); m.RecalculateBounds();
            return m;
        }
    }

    static Vector3[] Super(float z, float w, float h, float yc, float xOff = 0f, int n = 40, float e = 3.2f)
    {
        var r = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            float a = i * Mathf.PI * 2f / n, c = Mathf.Cos(a), s = Mathf.Sin(a);
            float x = Mathf.Sign(c) * Mathf.Pow(Mathf.Abs(c), 2f / e) * w * .5f;
            float y = Mathf.Sign(s) * Mathf.Pow(Mathf.Abs(s), 2f / e) * h * .5f;
            r[i] = new Vector3(xOff + x, yc + y, z);
        }
        return r;
    }

    /// Like LoftTable, with a fifth column: the section's lateral centre (so a sidepod can pinch in toward the gearbox).
    static List<Vector3[]> LoftTableX(float[,] tab, int steps, float side, int n = 40, float e = 3.2f)
    {
        int k = tab.GetLength(0);
        float Get(int i, int c) => tab[Mathf.Clamp(i, 0, k - 1), c];
        float Cr(float p0, float p1, float p2, float p3, float u) => .5f * (2 * p1 + (-p0 + p2) * u + (2 * p0 - 5 * p1 + 4 * p2 - p3) * u * u + (-p0 + 3 * p1 - 3 * p2 + p3) * u * u * u);
        var rings = new List<Vector3[]>();
        for (int s = 0; s <= steps; s++)
        {
            float f = s / (float)steps * (k - 1); int i = Mathf.Min((int)f, k - 2); float u = f - i;
            var vals = new float[5];
            for (int c = 0; c < 5; c++) vals[c] = Cr(Get(i - 1, c), Get(i, c), Get(i + 1, c), Get(i + 2, c), u);
            rings.Add(Super(vals[0], Mathf.Max(.02f, vals[1]), Mathf.Max(.02f, vals[2]), vals[3], side * vals[4], n, e));
        }
        return rings;
    }

    /// Catmull-Rom over a section table (z, w, h, yc), resampled to `steps` rings.
    static List<Vector3[]> LoftTable(float[,] tab, int steps, float xOff = 0f, int n = 40, float e = 3.2f)
    {
        int k = tab.GetLength(0);
        float Get(int i, int c) => tab[Mathf.Clamp(i, 0, k - 1), c];
        float Cr(float p0, float p1, float p2, float p3, float u) => .5f * (2 * p1 + (-p0 + p2) * u + (2 * p0 - 5 * p1 + 4 * p2 - p3) * u * u + (-p0 + 3 * p1 - 3 * p2 + p3) * u * u * u);
        var rings = new List<Vector3[]>();
        for (int s = 0; s <= steps; s++)
        {
            float f = s / (float)steps * (k - 1); int i = Mathf.Min((int)f, k - 2); float u = f - i;
            var vals = new float[4];
            for (int c = 0; c < 4; c++) vals[c] = Cr(Get(i - 1, c), Get(i, c), Get(i + 1, c), Get(i + 2, c), u);
            rings.Add(Super(vals[0], Mathf.Max(.02f, vals[1]), Mathf.Max(.02f, vals[2]), vals[3], xOff, n, e));
        }
        return rings;
    }

    // ---------- materials ----------
    static Material carbon, black, rim, disc, helmet, visor, inlet, tyreBand;
    static Texture2D carbonNor;

    /// Twill carbon weave as a normal map (2x2 twill, 32 px repeat).
    static Texture2D CarbonNormal()
    {
        if (carbonNor) return carbonNor;
        const int n = 64;
        carbonNor = new Texture2D(n, n, TextureFormat.RGBA32, true, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int cx = x / 8, cy = y / 8;
                bool warp = ((cx + cy) / 2) % 2 == 0;
                float fx = (x % 8) / 8f - .5f, fy = (y % 8) / 8f - .5f;
                var nn = warp ? new Vector3(fx * .8f, 0, 1) : new Vector3(0, fy * .8f, 1);
                nn.Normalize();
                carbonNor.SetPixel(x, y, new Color(nn.x * .5f + .5f, nn.y * .5f + .5f, nn.z * .5f + .5f, 1));
            }
        carbonNor.Apply(true);
        return carbonNor;
    }

    static void EnsureMats()
    {
        if (carbon) return;
        carbon = Look.Pbr(null, CarbonNormal(), new Vector2(18, 18), .62f, new Color(.025f, .026f, .03f), 0f, .5f);
        black = Look.Pbr(null, null, Vector2.one, .38f, new Color(.05f, .05f, .052f), 0f);       // tyre rubber, wet sheen
        rim = Look.Pbr(null, null, Vector2.one, .8f, new Color(.42f, .43f, .45f), 1f);
        disc = Look.Pbr(null, null, Vector2.one, .5f, new Color(.18f, .17f, .17f), .8f);
        helmet = Look.Pbr(null, null, Vector2.one, .9f, new Color(1f, .78f, .08f), .1f);
        visor = Look.Pbr(null, null, Vector2.one, .97f, new Color(.02f, .02f, .03f), .9f);
        inlet = Look.Pbr(null, null, Vector2.one, .2f, new Color(.008f, .008f, .01f), 0f);
        tyreBand = Look.Emissive(new Color(1f, .82f, .1f), .5f);   // wet-tyre sidewall ring, just catches the light
    }

    static Material Paint(Color c)
    {
        // deeper albedo with a tighter, glossier highlight: under the white lamp rig a bright red base washed out to
        // pink-white on the engine cover; candy-dark paint keeps its colour and lets the reflections do the shine
        var m = Look.Pbr(null, null, Vector2.one, .86f, new Color(c.r * .62f, c.g * .62f, c.b * .62f), 0f);
        return m;
    }

    static GameObject Part(Transform parent, string name, Mesh mesh, Material mat, bool cast = true)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = cast ? ShadowCastingMode.On : ShadowCastingMode.Off;
        return go;
    }

    static Mesh wheelFront, wheelRear, rimFront, rimRear, bandFront, bandRear, discMesh;

    static void Wheels()
    {
        if (wheelFront) return;
        Mesh Tyre(float width)
        {
            var mb = new MB();
            float hw = width / 2f, r = WheelR, ri = .2f;
            var prof = new List<Vector2>();
            // inner bead → sidewall → shoulder → tread (with grooves) → shoulder → sidewall → outer bead
            prof.Add(new Vector2(-hw, ri)); prof.Add(new Vector2(-hw - .012f, r * .72f)); prof.Add(new Vector2(-hw, r * .9f));
            prof.Add(new Vector2(-hw + .03f, r - .01f));
            int g = 6;
            for (int i = 0; i <= g; i++)
            {
                float x = Mathf.Lerp(-hw + .04f, hw - .04f, i / (float)g);
                prof.Add(new Vector2(x - .006f, r)); prof.Add(new Vector2(x, r - (i % 2 == 1 ? .008f : 0f)));
            }
            prof.Add(new Vector2(hw - .03f, r - .01f));
            prof.Add(new Vector2(hw, r * .9f)); prof.Add(new Vector2(hw + .012f, r * .72f)); prof.Add(new Vector2(hw, ri));
            mb.Lathe(prof, 72, Vector3.zero);
            return mb.ToMesh("Tyre");
        }
        Mesh Band(float width)
        {
            var mb = new MB(); float hw = width / 2f + .0135f;
            mb.Lathe(new[] { new Vector2(hw, WheelR * .78f), new Vector2(hw + .001f, WheelR * .81f) }, 72, Vector3.zero);
            mb.Lathe(new[] { new Vector2(-hw - .001f, WheelR * .81f), new Vector2(-hw, WheelR * .78f) }, 72, Vector3.zero);
            return mb.ToMesh("Band");
        }
        Mesh Rim(float width)
        {
            var mb = new MB(); float hw = width / 2f;
            mb.Lathe(new[] { new Vector2(hw - .02f, .2f), new Vector2(hw - .06f, .19f), new Vector2(0, .185f), new Vector2(-hw + .04f, .19f), new Vector2(-hw + .02f, .2f) }, 48, Vector3.zero);
            // modern wheel cover: a slightly dished disc over the outer face, a bright rim lip and a centre-lock nut
            var cover = new[] { new Vector2(hw - .02f, .186f), new Vector2(hw - .035f, .12f), new Vector2(hw - .045f, .03f), new Vector2(hw - .045f, 0f) };
            var nut = new[] { new Vector2(hw - .045f, .05f), new Vector2(hw - .02f, .045f), new Vector2(hw - .02f, 0f) };
            mb.Lathe(cover, 48, Vector3.zero); mb.Lathe(nut, 16, Vector3.zero);
            System.Array.Reverse(cover); System.Array.Reverse(nut);   // both windings: visible whichever way the face points
            mb.Lathe(cover, 48, Vector3.zero); mb.Lathe(nut, 16, Vector3.zero);
            for (int k = 0; k < 5; k++)   // five spokes standing proud of the cover
            {
                var q = Quaternion.Euler(k * 72f, 0, 0);
                mb.Box(new Vector3(hw - .036f, 0, 0) + q * new Vector3(0, 0, .11f), new Vector3(.014f, .032f, .15f), q);
            }
            return mb.ToMesh("Rim");
        }
        wheelFront = Tyre(.30f); wheelRear = Tyre(.40f);
        bandFront = Band(.30f); bandRear = Band(.40f);
        rimFront = Rim(.30f); rimRear = Rim(.40f);
        var d = new MB();
        d.Lathe(new[] { new Vector2(-.02f, .08f), new Vector2(-.02f, .16f), new Vector2(.02f, .16f), new Vector2(.02f, .08f) }, 32, Vector3.zero);
        discMesh = d.ToMesh("Disc");
    }

    /// Builds the car under `root`. Wheels are added as (pivot, spin, front) for the game's steering and spin.
    public static void Build(Transform root, Color paintCol, List<(Transform pivot, Transform wheel, bool front)> wheels,
                             List<Renderer> tails, Material tailMat)
    {
        EnsureMats(); Wheels();
        var paint = Paint(paintCol);
        var body = new GameObject("Body").transform; body.SetParent(root, false);

        // --- tub and nose (paint above, carbon floor added separately) ---
        var tub = new MB();
        tub.Loft(LoftTable(new float[,] {
            // z      w      h     yc
            { 2.80f, .14f, .06f, .21f },
            { 2.50f, .22f, .13f, .27f },
            { 2.20f, .28f, .18f, .32f },
            { 1.90f, .34f, .26f, .38f },
            { 1.30f, .48f, .38f, .45f },
            { 0.70f, .66f, .48f, .50f },
            { 0.15f, .80f, .52f, .52f },
            { -0.40f, .82f, .52f, .50f },
            { -1.10f, .62f, .50f, .50f },
            { -1.70f, .40f, .42f, .50f },
            { -2.15f, .22f, .30f, .50f },
            { -2.30f, .12f, .18f, .48f } }, 90, 0f, 44, 3.4f), true, true, -.15f);
        Part(body, "Tub", tub.ToMeshSplit("Tub", out var tubLow), paint);
        Part(body, "TubCarbon", tubLow, carbon);

        // --- engine cover / airbox fin ---
        var fin = new MB();
        fin.Loft(LoftTable(new float[,] {
            { 0.35f, .10f, .05f, .74f },
            { 0.05f, .34f, .36f, .86f },
            { -0.30f, .30f, .40f, .86f },
            { -0.90f, .20f, .34f, .82f },
            { -1.60f, .08f, .30f, .80f },
            { -2.20f, .03f, .30f, .82f } }, 50, 0f, 28, 2.6f), true, true);
        Part(body, "Cover", fin.ToMesh("Cover"), paint);
        var intake = new MB();
        intake.Box(new Vector3(0, .98f, .06f), new Vector3(.2f, .12f, .02f), Quaternion.identity);
        Part(body, "Intake", intake.ToMesh("Intake"), inlet, false);

        // --- sidepods ---
        var pods = new MB(); var podInlets = new MB();
        foreach (int s in new[] { -1, 1 })
        {
            // inlet, shoulder, then the coke-bottle: the pod sweeps in and down to meet the gearbox
            pods.Loft(LoftTableX(new float[,] {
                { 0.10f, .30f, .30f, .45f, .56f },
                { -0.20f, .40f, .36f, .45f, .58f },
                { -0.80f, .36f, .32f, .42f, .54f },
                { -1.30f, .22f, .24f, .36f, .36f },
                { -1.80f, .10f, .14f, .30f, .2f } }, 44, s, 28, 5f), true, true, -.1f);
            podInlets.Box(new Vector3(s * .56f, .45f, .115f), new Vector3(.3f, .24f, .02f), Quaternion.identity);
        }
        Part(body, "Sidepods", pods.ToMeshSplit("Sidepods", out var podLow), paint);
        Part(body, "SidepodCarbon", podLow, carbon);
        Part(body, "PodInlets", podInlets.ToMesh("PodInlets"), inlet, false);

        // --- carbon: floor, diffuser, front and rear wings, endplates, halo, mirrors, cockpit rim ---
        var cf = new MB();
        // floor: thin, shaped plan (narrow nose, widest mid-car, pinched ahead of the rear tyres), built in strips
        for (int k = 0; k < 22; k++)
        {
            float z0 = 1.15f - k * .15f, zc = z0 - .075f;
            float w = zc > .55f ? Mathf.Lerp(1.42f, .7f, (zc - .55f) / .6f)
                    : zc > -1.25f ? 1.42f
                    : Mathf.Lerp(1.42f, 1.02f, Mathf.SmoothStep(0f, 1f, (-1.25f - zc) / .9f));
            cf.Box(new Vector3(0, .09f, zc), new Vector3(w, .028f, .16f), Quaternion.identity);
        }
        cf.Box(new Vector3(0, .05f, -.55f), new Vector3(.32f, .02f, 3.0f), Quaternion.identity);                      // plank
        cf.Box(new Vector3(0, .2f, -.5f), new Vector3(1.2f, .2f, 2.2f), Quaternion.identity);                         // undercut body: closes the gap between floor and sidepods
        cf.Box(new Vector3(0, .19f, -2.35f), new Vector3(1.0f, .02f, .5f), Quaternion.Euler(14f, 0, 0));             // diffuser
        for (int k = -2; k <= 2; k++) cf.Box(new Vector3(k * .22f, .15f, -2.35f), new Vector3(.015f, .1f, .5f), Quaternion.Euler(14f, 0, 0));
        // front wing: carbon main plane plus three painted flaps, all curling up and back into rounded endplates
        cf.WingCurved(1.96f, .34f, .03f, new Vector3(0, .10f, 2.92f), 3f, .05f, .04f, -8f, .4f);
        foreach (int s in new[] { -1, 1 })
        {
            cf.Plate(s * .985f, new[] { new Vector2(2.94f, .05f), new Vector2(2.36f, .05f), new Vector2(2.3f, .2f),
                new Vector2(2.34f, .44f), new Vector2(2.52f, .5f), new Vector2(2.78f, .36f), new Vector2(2.95f, .14f) }, .016f);
            cf.Plate(s * .3f, new[] { new Vector2(2.9f, .1f), new Vector2(2.4f, .1f), new Vector2(2.42f, .3f), new Vector2(2.85f, .2f) }, .01f);   // inner fences
            cf.Tube(new[] { new Vector3(s * .34f, .74f, .62f), new Vector3(s * .42f, .80f, .58f), new Vector3(s * .5f, .80f, .56f) }, .012f, 6);   // mirror stalks
            cf.Box(new Vector3(s * .54f, .81f, .56f), new Vector3(.13f, .06f, .04f), Quaternion.Euler(0, s * -12f, 0));   // mirrors
        }

        cf.Box(new Vector3(0, .72f, -2.42f), new Vector3(.05f, .4f, .12f), Quaternion.identity);                       // wing pylon
        cf.Wing(.92f, .16f, .022f, new Vector3(0, .5f, -2.36f), 10f);                                                 // beam wing
        cf.Wing(.92f, .12f, .018f, new Vector3(0, .56f, -2.5f), 24f);
        // floor edge: kicked-up edge wing and fences ahead of the rear tyres
        foreach (int s in new[] { -1, 1 })
        {
            cf.Box(new Vector3(s * .7f, .13f, -.33f), new Vector3(.018f, .06f, 1.75f), Quaternion.identity);
        }
        cf.Box(new Vector3(0, .38f, 2.42f), new Vector3(.05f, .14f, .1f), Quaternion.identity);                        // nose pylons
        // halo: front pillar into a loop around the cockpit
        var halo = new List<Vector3> { new Vector3(0, .76f, .92f), new Vector3(0, .9f, .74f) };
        for (int i = 0; i <= 16; i++) { float a = Mathf.PI * .5f + i / 16f * Mathf.PI * 2f; halo.Add(new Vector3(Mathf.Cos(a) * .34f, .94f, .3f + Mathf.Sin(a) * .42f - .02f)); }
        cf.Tube(halo, .028f, 10);
        cf.Tube(new[] { new Vector3(-.33f, .94f, -.1f), new Vector3(-.36f, .8f, -.16f), new Vector3(-.38f, .7f, -.2f) }, .025f, 8);
        cf.Tube(new[] { new Vector3(.33f, .94f, -.1f), new Vector3(.36f, .8f, -.16f), new Vector3(.38f, .7f, -.2f) }, .025f, 8);
        // suspension: upper and lower wishbones plus push rods, front and rear
        foreach (var (z, track) in new[] { (FrontZ, FrontTrack + .15f), (RearZ, RearTrack + .2f) })
            foreach (int s in new[] { -1, 1 })
            {
                var hubU = new Vector3(s * (track - .05f), WheelR + .1f, z); var hubL = new Vector3(s * (track - .05f), WheelR - .12f, z);
                float cx = z > 0 ? .16f : .2f;
                cf.Tube(new[] { new Vector3(s * cx, .55f, z + .3f), hubU }, .014f, 6);
                cf.Tube(new[] { new Vector3(s * cx, .55f, z - .3f), hubU }, .014f, 6);
                cf.Tube(new[] { new Vector3(s * cx, .3f, z + .35f), hubL }, .014f, 6);
                cf.Tube(new[] { new Vector3(s * cx, .3f, z - .35f), hubL }, .014f, 6);
                cf.Tube(new[] { hubL + new Vector3(-s * .05f, .02f, 0), new Vector3(s * cx, .62f, z) }, .012f, 6);
            }
        var carbonGo = Part(body, "Carbon", cf.ToMesh("Carbon"), carbon);

        // --- paint accents on the wings (top of the main planes) ---
        var acc = new MB();
        var cf2 = new MB();   // carbon parts built alongside the painted ones
        acc.WingCurved(1.92f, .2f, .022f, new Vector3(0, .13f, 2.62f), 14f, .05f, .03f, -6f, .45f);                  // front wing flaps
        acc.WingCurved(1.88f, .15f, .018f, new Vector3(0, .17f, 2.46f), 26f, .06f, .03f, -6f, .45f);
        acc.WingCurved(1.84f, .11f, .015f, new Vector3(0, .22f, 2.36f), 38f, .07f, .02f, -6f, .45f);
        // spoon rear wing: main plane and flap droop at the tips into rounded endplates
        acc.WingCurved(1.0f, .34f, .04f, new Vector3(0, .97f, -2.24f), 10f, -.07f, .02f, 0f, .35f);
        acc.WingCurved(1.0f, .2f, .028f, new Vector3(0, 1.02f, -2.56f), 38f, -.05f, .02f, 0f, .35f);
        foreach (int s in new[] { -1, 1 })
            cf2.Plate(s * .515f, new[] { new Vector2(-2.24f, .7f), new Vector2(-2.8f, .7f), new Vector2(-2.86f, .95f),
                new Vector2(-2.78f, 1.13f), new Vector2(-2.55f, 1.18f), new Vector2(-2.32f, 1.06f), new Vector2(-2.22f, .86f) }, .02f);
        foreach (int s in new[] { -1, 1 })   // painted panel over the top of each endplate (livery, breaks up the carbon slab)
            acc.Plate(s * .527f, new[] { new Vector2(-2.3f, 1.0f), new Vector2(-2.8f, 1.0f), new Vector2(-2.77f, 1.12f),
                new Vector2(-2.55f, 1.17f), new Vector2(-2.33f, 1.06f) }, .004f);
        // shark fin from the airbox to the rear wing
        cf2.Plate(0f, new[] { new Vector2(-.6f, .95f), new Vector2(-.75f, 1.05f), new Vector2(-2.2f, 1.03f), new Vector2(-2.26f, .9f) }, .012f);
        var stripe = new MB();
        stripe.Box(new Vector3(0, .99f, -2.31f), new Vector3(.98f, .006f, .05f), Quaternion.Euler(10f, 0, 0));          // white leading-edge line
        foreach (int s in new[] { -1, 1 }) stripe.Box(new Vector3(s * .527f, .9f, -2.55f), new Vector3(.004f, .06f, .6f), Quaternion.identity);
        stripe.Box(new Vector3(0, .79f, .9f), new Vector3(.05f, .006f, 1.4f), Quaternion.identity);                       // nose centre line
        Part(body, "Stripe", stripe.ToMesh("Stripe"), Look.Pbr(null, null, Vector2.one, .85f, new Color(.92f, .92f, .94f), 0f), false);
        Part(body, "Accents", acc.ToMesh("Accents"), paint);
        Part(body, "Carbon2", cf2.ToMesh("Carbon2"), carbon);

        // --- driver ---
        var hm = new MB();
        var hprof = new List<Vector2>();
        for (int i = 0; i <= 12; i++) { float a = -Mathf.PI / 2f + i / 12f * Mathf.PI; hprof.Add(new Vector2(Mathf.Sin(a) * .135f, Mathf.Cos(a) * .125f + .001f)); }
        hm.Lathe(hprof, 24, Vector3.zero);
        var helmetGo = Part(body, "Helmet", hm.ToMesh("Helmet"), helmet);
        helmetGo.transform.localPosition = new Vector3(0, .86f, .18f);
        var vm = new MB(); vm.Box(new Vector3(0, .875f, .30f), new Vector3(.2f, .05f, .03f), Quaternion.Euler(10, 0, 0));
        Part(body, "Visor", vm.ToMesh("Visor"), visor, false);
        var cock = new MB(); cock.Box(new Vector3(0, .76f, .2f), new Vector3(.42f, .02f, .7f), Quaternion.identity);
        cock.Box(new Vector3(0, .8f, .52f), new Vector3(.26f, .1f, .03f), Quaternion.Euler(-20f, 0, 0));          // steering wheel
        foreach (int s in new[] { -1, 1 }) cock.Box(new Vector3(s * .17f, .79f, .1f), new Vector3(.12f, .08f, .3f), Quaternion.identity);   // shoulders
        Part(body, "Cockpit", cock.ToMesh("Cockpit"), inlet, false);

        // --- lights: rain-light cluster under the diffuser lip and LEDs down both rear endplates ---
        var lm = new MB();
        for (int r = 0; r < 4; r++) for (int c = 0; c < 3; c++) lm.Box(new Vector3((c - 1) * .04f, .3f + r * .04f, -2.52f), new Vector3(.028f, .028f, .01f), Quaternion.identity);
        foreach (int s in new[] { -1, 1 }) for (int r = 0; r < 7; r++) lm.Box(new Vector3(s * .531f, .74f + r * .055f, -2.8f), new Vector3(.01f, .04f, .04f), Quaternion.identity);
        var bez = new MB(); bez.Box(new Vector3(0, .36f, -2.508f), new Vector3(.16f, .2f, .012f), Quaternion.identity);   // bezel behind the LED cluster
        Part(body, "RainLightBezel", bez.ToMesh("Bezel"), inlet, false);
        var lights = Part(body, "RainLights", lm.ToMesh("RainLights"), tailMat, false);
        tails.Add(lights.GetComponent<Renderer>());

        // --- wheels ---
        var bandMat = tyreBand;
        foreach (var (z, track, front) in new[] { (FrontZ, FrontTrack + .15f, true), (RearZ, RearTrack + .2f, false) })
            foreach (int s in new[] { -1, 1 })
            {
                var pivot = new GameObject("WheelPivot").transform; pivot.SetParent(root, false);
                pivot.localPosition = new Vector3(s * track, WheelR, z);
                var spin = new GameObject("Spin").transform; spin.SetParent(pivot, false);
                var face = new GameObject("Face").transform; face.SetParent(spin, false);
                face.localRotation = Quaternion.Euler(0, s > 0 ? 0f : 180f, 0);   // spokes face outward on both sides
                Part(face, "Tyre", front ? wheelFront : wheelRear, black);
                Part(face, "Band", front ? bandFront : bandRear, bandMat, false);
                Part(face, "Rim", front ? rimFront : rimRear, rim);
                var dg = Part(pivot, "Disc", discMesh, disc, false);
                dg.transform.localPosition = new Vector3(-s * .04f, 0, 0);
                wheels.Add((pivot, spin, front));
            }
    }
}
