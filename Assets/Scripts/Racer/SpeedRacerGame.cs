using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Unity.Profiling;
using UnityEngine.Rendering.Universal;

/// Apex Line: 3 laps against three rivals on a procedural spline circuit in alpine sunshine (Poly Haven HDRI sky, PBR road, forest).
/// Arcade handling (throttle curve, speed-sensitive steering, grip, handbrake drift with a drift boost, grass drag),
/// wall and car collisions with hit-stop and camera shake, near-miss bonuses, checkpoint lap timing with best lap,
/// time and score saved to PlayerPrefs, and a title / countdown / pause / results flow. See DESIGN.md.
public class SpeedRacerGame : MonoBehaviour
{
    const int N = 600, LAPS = 3, CPS = 8;
    const float HALF = 7.5f, FOV_BASE = 62f, AI_GRIP = 38f,
        WALL_IN = HALF + 3f, CAR_HW = 1.4f;   // inner face of the barrier line, and the car's half-width incl. corners
    const string K_LAP = "SpeedRacer.BestLap", K_TOTAL = "SpeedRacer.BestTotal", K_SCORE = "SpeedRacer.BestScore";

    // Palette (mirrored in DESIGN.md)
    const string C_FOG = "a9bdd3", C_KERB_RED = "c4121f", C_KERB_WHITE = "ece9e2", C_GOLD = "ffb627", C_CYAN = "36c5f4", C_PINK = "ff3b4e",
        C_GLASS = "1e2a4a", C_DARK = "1b1530";
    const float SUN_AZ = 330f, SUN_EL = 42f, HDRI_SUN_ANGLE = -36f;   // sun direction; where the sun sits in the HDRI (atan2(z,x) of its pixel)

    class Car
    {
        public Transform t;
        public readonly List<(Transform pivot, Transform wheel, bool front)> wheels = new List<(Transform, Transform, bool)>();
        public List<Renderer> tails;
        public float wheelR = .36f;
        public Vector3 pos, vel;
        public Vector3 prevPos, rpos;       // simulation pose one fixed step ago, and the interpolated pose that is drawn
        public float prevHeading, rheading;
        public float heading, steer, speed, skill, lapStart, best = float.PositiveInfinity, lastLap, finishTime;
        public float impact, nmCool, boostT, bias;
        public ParticleSystem spray;
        public Vector3 hitN;
        public int idx, lap, nextCp, lane;
        public bool ai, finished, braking;
        public Color color;
        public float Progress => (lap - 1) * N + idx;
    }

    enum Phase { Title, Race, Paused, Results }

    static readonly int[] PRIZE = { 500, 300, 150, 50 };
    static readonly System.Comparison<Car> byPlace = (a, b) =>
    {
        if (a.finished && b.finished) return a.finishTime.CompareTo(b.finishTime);
        if (a.finished != b.finished) return a.finished ? -1 : 1;
        return b.Progress.CompareTo(a.Progress);
    };
    // Hand-designed circuit (~1 km, metres, z = north). Start/finish on a 210 m straight heading north, then:
    // a tight 180-degree hairpin (r 13, the drift zone), a 14 m east swing (S-bend chicane) on the way back down,
    // and a fast 180-degree sweeper (r 39) at the south end that closes the loop back up the west side.
    static readonly Vector2[] CTRL = {
        new Vector2(0,190), new Vector2(0,260), new Vector2(0,340), new Vector2(0,400),
        new Vector2(0,418), new Vector2(3.8f,427.2f), new Vector2(13,431), new Vector2(22.2f,427.2f), new Vector2(26,418), new Vector2(26,400),   // hairpin
        new Vector2(26,330), new Vector2(26,290), new Vector2(40,265), new Vector2(26,240),                                                   // chicane
        new Vector2(26,160), new Vector2(26,60), new Vector2(26,0),
        new Vector2(20.8f,-19.5f), new Vector2(6.5f,-33.8f), new Vector2(-13,-39), new Vector2(-32.5f,-33.8f), new Vector2(-46.8f,-19.5f), new Vector2(-52,0),   // sweeper
        new Vector2(-52,60), new Vector2(-46,115), new Vector2(-30,150), new Vector2(-6,170) };   // closing bend back to the start

    Vector3[] pts, tan, nrm;
    float[] line;   // racing-line offset from the centre line per sample (+ = left), within HALF - 1.5
    readonly List<Vector3> keepOut = new List<Vector3>();   // grandstand centres: no trees here
    float spacing = 1.7f;   // metres between samples, set in BuildTrack
    readonly List<Car> cars = new List<Car>();
    readonly List<Car> order = new List<Car>();
    Car player;
    Camera cam;
    Light sunLight;
    Renderer[] gantryLights;
    Material lightOff, lightRed, lightGreen;
    RacerAudio snd;
    RacerFx fx;
    Vector3 sunDir;
    Color cGold, cCyan, cPink;
    Vector2 mapMin, mapMax;

    readonly TouchUI ui = new TouchUI()
        .Button("left", "<", .09f, .80f, .095f).Button("right", ">", .25f, .80f, .095f)
        .Button("gas", "GAS", .89f, .76f, .11f).Button("brake", "BRAKE", .72f, .84f, .08f)
        .Button("drift", "DRIFT", .76f, .58f, .06f).Button("cam", "CAM", .5f, .12f, .05f)
        .Button("pause", "II", .95f, .09f, .04f).Button("mute", "SND", .86f, .09f, .04f);

    Phase phase = Phase.Title;
    float phaseT, transition = 1f;
    float scrapeCool, raceTime = -3f, finishT, shake, fovKick, hitStop, crashCool, popupT, score, driftCharge;
    float bestLap, bestTotal, bestScore;          // saved values, 0 = none yet
    float rpm, gasLoad;
    int gear, lastCountdown = -1, lastLap, place = 1, camMode;
    int dbgPlayerWall, dbgAiWall, dbgBumps;
    float dbgAiMaxOff, dbgPlayerMaxOff;
    bool dbg;
    bool showCredits, wasDrifting, camInit, newBestLap, newBestTotal, newBestScore;
    string popup = "";
    Color popupCol = Color.white;
    Vector3 camBase, camOff;

    void Start()
    {
        Time.timeScale = 1f;
        // Simulation runs in FixedUpdate at 60 Hz; rendering interpolates between steps (LateUpdate).
        // maximumDeltaTime caps catch-up at 6 steps a frame, so a very slow frame cannot snowball.
        Time.fixedDeltaTime = 1f / 60f; Time.maximumDeltaTime = .1f;
        Physics.simulationMode = SimulationMode.Script;   // the racing model is our own; PhysX has nothing to step
        float az = SUN_AZ * Mathf.Deg2Rad, el = SUN_EL * Mathf.Deg2Rad;
        sunDir = new Vector3(Mathf.Sin(az) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Cos(az) * Mathf.Cos(el));
        sunLight = Meshes.Sun(Vector3.zero, 1.5f);
        sunLight.transform.rotation = Quaternion.LookRotation(-sunDir);
        sunLight.shadows = LightShadows.Hard;   // only the cars cast shadows, so keep the pass cheap
        sunLight.shadowBias = .05f; sunLight.shadowNormalBias = .4f;
        // Night after rain: generated sky, trilight ambient, haze; the directional light becomes cool moonlight.
        NightCircuit.Atmosphere(sunLight);
        QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
        cGold = G.Hex(C_GOLD); cCyan = G.Hex(C_CYAN); cPink = G.Hex(C_PINK);
        LoadBest();

        BuildTrack();
        RacerWorld.InitDistance(pts);
        NightCircuit.Ground(RacerWorld.Tex("concrete_diff"), RacerWorld.Tex("concrete_nor"), RacerWorld.Tex("asphalt_nor"));
        BuildDressing();
        NightCircuit.City(NearStand);
        NightCircuit.Marina();
        NightCircuit.Floodlights(pts, tan, nrm, spacing, HALF, WALL_IN);

        foreach (var other in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(other.gameObject);
        foreach (var al in FindObjectsByType<AudioListener>(FindObjectsSortMode.None)) Destroy(al);
        cam = new GameObject("Camera").AddComponent<Camera>();
        cam.gameObject.AddComponent<AudioListener>();
        cam.clearFlags = CameraClearFlags.Skybox;
        cam.farClipPlane = 1600; cam.nearClipPlane = .5f; cam.fieldOfView = FOV_BASE;
        var grade = Look.Grade.Default;
        grade.motionBlur = true; grade.shadowDistance = 50f;
        Look.Adaptive.TargetFps = 50f; Look.Adaptive.Floor = .62f;   // browser target: smooth first (50+ fps); fence, wall strips and resolution steps no longer shimmer at lower scale
        // Cool night grade: lifted exposure, strong contrast, restrained saturation, heavy bloom on the practicals.
        grade.exposure = .75f; grade.contrast = 24f; grade.saturation = -4f; grade.temperature = 3f; grade.tint = 0f;
        grade.bloom = .9f; grade.bloomThreshold = 1.35f; grade.vignette = .38f;
        var post = Look.Setup(cam, grade);
        if (post.sharedProfile.TryGet(out Bloom bq)) { bq.downscale.Override(BloomDownscaleMode.Quarter); bq.maxIterations.Override(4); bq.filter.Override(BloomFilterMode.Dual); bq.intensity.Override(.62f); bq.threshold.Override(1.5f); }   // dual filter: the Gaussian pyramid alone cost ~9 ms a frame on an integrated GPU
        // Frame budget for integrated GPUs (measured pass by pass in the browser): one 1024 shadow cascade, since only the cars cast.
        if (Look.Pipeline)
        {
            Look.Pipeline.shadowCascadeCount = 1; Look.Pipeline.mainLightShadowmapResolution = 1024; Look.Pipeline.shadowDistance = 40f;
        }   // quarter-res bloom: the glow in rain is wide and soft anyway, and full-res bloom was the largest post cost in the browser
        if (!Look.Mobile)
        {
            var fg = post.sharedProfile.Add<FilmGrain>(true);   // fine film grain: breaks up banding in the dark sky and road
            fg.type.Override(FilmGrainLookup.Thin1); fg.intensity.Override(.14f); fg.response.Override(.8f);
            var lgg = post.sharedProfile.Add<LiftGammaGain>(true);   // neutral, slightly lifted blacks (charcoal, not indigo); a touch of warmth in the highlights
            lgg.lift.Override(new Vector4(1f, 1f, 1.01f, .012f));
            lgg.gain.Override(new Vector4(1.03f, 1f, .96f, 0f));
        }
        PerfFlags(post);
        // camera-and-object blur: the car moving with the camera stays sharp, the world streaks past
        // batchmode stills render only on capture frames, so the blur's previous frame would be seconds old: off there
        if (captureDir != null && post.sharedProfile.TryGet(out MotionBlur mbc)) mbc.active = false;
        else if (post.sharedProfile.TryGet(out MotionBlur mbl)) { mbl.mode.Override(MotionBlurMode.CameraAndObjects); mbl.intensity.Override(.12f); mbl.clamp.Override(.025f); mbl.quality.Override(MotionBlurQuality.Low); }   // gentle and clamped: at browser frame rates a stronger blur smeared the roadside into shimmer
        if (!Look.Mobile && !noRefl) WetOverlay();
        Look.CullSmall(cam, RacerWorld.TreeLayer, 400f);
        Look.CullSmall(cam, RacerWorld.RoadsideLayer, 480f);

        Look.Reflections(new Vector3(-10, 3, 200), new Vector3(260, 60, 700), Look.Mobile ? 64 : 256);   // wet road and paint mirror the lit city   // one-off probe: paint and glass reflect the sky and roadside
        player = NewCar(G.Hex("f2430c"), 0, false);
        cars.Add(player);
        cars.Add(NewCar(G.Hex("1f6fe0"), 1, true));
        cars.Add(NewCar(G.Hex("d8d8dc"), 2, true));
        cars.Add(NewCar(G.Hex("c4121f"), 3, true));
        if (perfNoCars) foreach (var cc in cars) if (cc.ai) cc.t.gameObject.SetActive(false);
        foreach (var cc in cars) { cc.spray = NightCircuit.Spray(cc.t); NightCircuit.ContactShadow(cc.t); NightCircuit.RearGlow(cc.t); }
        NightCircuit.Headlights(player.t);
        gameObject.AddComponent<NightCircuit.LampRig>().target = player.t;
        NightCircuit.Rain(cam.transform, Look.Mobile);
        fx = new RacerFx(transform);
        fx.AttachTrails(player.t);
        snd = new RacerAudio(transform);
        UpdateOrder();
    }

    /// QA switches read from the page URL (?noPost&noAA&noShadow&noMB&noBloom&noTrees&noProps&scale=.6): used to find what costs frame time.
    bool perfNoCars, qaAuto, noHud, autoGo, noRefl, dbgHud;
    int shotMode;   // ?shot=1..4: camera presets matched to the reference frames (QUALITY_BAR.md gate 3)
    // Native capture mode: `-capture <dir>` renders the four reference shots (plus a free chase frame) to PNG through an
    // offscreen RenderTexture, so stills come out at full quality with no window and no HUD, then the player quits.
    string captureDir; int captureStep; float captureT;
    static readonly float[] CaptureAt = { 7f, 9f, 11f, 13f, 15f, 17f, 19f, 21f };

    void ReadCaptureArgs()
    {
        var args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "-capture") captureDir = args[i + 1];
        if (captureDir == null) return;
        System.IO.Directory.CreateDirectory(captureDir);
        qaAuto = true; autoGo = true; shotMode = 1; noHud = true;
    }

    void CaptureTick()
    {
        if (captureDir == null || phase != Phase.Race) return;
        if (captureStep >= CaptureAt.Length) { Application.Quit(); return; }
        if (raceTime < CaptureAt[captureStep]) return;
        int[] modes = { 1, 2, 3, 4, 0, 1, 5, 6 };
        if (captureStep > 0 && shotMode != modes[captureStep]) { shotMode = modes[captureStep]; return; }   // let the camera settle a frame
        const int W = 1920, H = 1080;
        var rt = RenderTexture.GetTemporary(W, H, 24, RenderTextureFormat.ARGB32);
        var prev = cam.targetTexture;
        cam.targetTexture = rt;
        if (WetRoad.Instance) WetRoad.Instance.RenderFor(W, H);
        cam.Render(); cam.targetTexture = prev;
        var old = RenderTexture.active; RenderTexture.active = rt;
        var tex = new Texture2D(W, H, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, W, H), 0, 0); tex.Apply();
        RenderTexture.active = old; RenderTexture.ReleaseTemporary(rt);
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(captureDir, $"shot{captureStep + 1}_mode{shotMode}.png"), tex.EncodeToPNG());
        Destroy(tex);
        captureStep++;
        if (captureStep < CaptureAt.Length) shotMode = modes[captureStep];
    }

    void PerfFlags(Volume post)
    {
        ReadCaptureArgs();
        string url = Application.absoluteURL ?? "";
        int q = url.IndexOf('?');
        if (q < 0) return;
        string f = "&" + url.Substring(q + 1) + "&";
        var cd = cam.GetUniversalAdditionalCameraData();
        if (f.Contains("&noPost")) cd.renderPostProcessing = false;
        if (f.Contains("&noAA")) cd.antialiasing = AntialiasingMode.None;
        if (f.Contains("&noShadow")) { sunLight.shadows = LightShadows.None; cd.renderShadows = false; }
        if (f.Contains("&noMB") && post.sharedProfile.TryGet(out MotionBlur mb)) mb.active = false;
        if (f.Contains("&noBloom") && post.sharedProfile.TryGet(out Bloom bl)) bl.active = false;
        noRefl = f.Contains("&noRefl");
        perfNoCars = f.Contains("&noCars"); qaAuto = f.Contains("&auto");
        noHud = f.Contains("&noHud"); dbgHud = f.Contains("&dbg"); if (f.Contains("&stats")) dbg = true;
        autoGo = f.Contains("&go");
        int shi = f.IndexOf("&shot=");
        if (shi >= 0 && shi + 6 < f.Length) { shotMode = f[shi + 6] - '0'; qaAuto = true; autoGo = true; }
        if (f.Contains("&noTerrain")) { var t = GameObject.Find("Terrain"); if (t) t.SetActive(false); }
        if (f.Contains("&noSky")) cam.clearFlags = CameraClearFlags.SolidColor;
        if (f.Contains("&noTrees")) { var t = GameObject.Find("Forest"); if (t) t.SetActive(false); }
        if (f.Contains("&noProps")) { var t = GameObject.Find("TrackDressing"); if (t) t.SetActive(false); }
        int si = f.IndexOf("&scale=");
        if (si >= 0)
        {
            var rest = f.Substring(si + 7); rest = rest.Substring(0, rest.IndexOf('&'));
            if (float.TryParse(rest, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sc))
            { Look.Pipeline.renderScale = sc; var ad = cam.GetComponent<Look.Adaptive>(); if (ad) Destroy(ad); }
        }
    }

    // ---------- track ----------
    static Vector2 CatmullRom(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return .5f * (2 * p1 + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3);
    }

    void BuildTrack()
    {
        var dense = new List<Vector3>();
        int n = CTRL.Length;
        for (int i = 0; i < n; i++)
            for (int k = 0; k < 40; k++)
            {
                var p = CatmullRom(CTRL[(i - 1 + n) % n], CTRL[i], CTRL[(i + 1) % n], CTRL[(i + 2) % n], k / 40f);
                dense.Add(new Vector3(p.x, 0, p.y));
            }
        var cum = new float[dense.Count + 1];   // arc length table, so the N samples are evenly spaced
        for (int i = 0; i < dense.Count; i++) cum[i + 1] = cum[i] + Vector3.Distance(dense[i], dense[(i + 1) % dense.Count]);
        float total = cum[dense.Count];
        spacing = total / N;
        pts = new Vector3[N];
        int seg = 0;
        for (int i = 0; i < N; i++)
        {
            float d = total * i / N;
            while (cum[seg + 1] < d) seg++;
            float f = (d - cum[seg]) / (cum[seg + 1] - cum[seg]);
            pts[i] = Vector3.Lerp(dense[seg], dense[(seg + 1) % dense.Count], f);
        }
        tan = new Vector3[N]; nrm = new Vector3[N];
        for (int i = 0; i < N; i++)
        {
            tan[i] = (pts[(i + 1) % N] - pts[(i - 1 + N) % N]).normalized;
            nrm[i] = new Vector3(-tan[i].z, 0, tan[i].x);
        }
        mapMin = new Vector2(float.MaxValue, float.MaxValue); mapMax = -mapMin;
        foreach (var p in pts) { mapMin = Vector2.Min(mapMin, new Vector2(p.x, p.z)); mapMax = Vector2.Max(mapMax, new Vector2(p.x, p.z)); }

        // Soaked surfaces: darker albedo, high smoothness (the reflection probe does the mirror work), softer normals.
        var asphalt = Look.Pbr(RacerWorld.Tex("asphalt_diff"), RacerWorld.Tex("asphalt_nor"), Vector2.one, .45f, new Color(.15f, .15f, .155f), 0f, .8f);
        var gravel = Look.Pbr(RacerWorld.Tex("gravel_diff"), RacerWorld.Tex("gravel_nor"), Vector2.one, .5f, new Color(.14f, .14f, .145f), 0f, 1f);   // paved street run-off, darker than kerbs
        var paintRed = Look.Pbr(null, null, Vector2.one, .82f, G.Hex(C_KERB_RED) * .85f, 0f);
        var paintWhite = Look.Pbr(null, null, Vector2.one, .82f, G.Hex(C_KERB_WHITE) * .8f, 0f);
        var line = Look.Pbr(null, null, Vector2.one, .8f, new Color(.75f, .75f, .74f), 0f);
        Ribbon("Road", -HALF, HALF, .02f, asphalt, _ => true, 3f, true);
        foreach (int side in new[] { -1, 1 })
        {
            Ribbon("Gravel", side * (HALF + 1.2f), side * (WALL_IN + .2f), .012f, gravel, _ => true, 2.2f, true);
            Ribbon("KerbRed", side * HALF, side * (HALF + 1.2f), .045f, paintRed, i => (i / 3) % 2 == 0, 3f, false);
            Ribbon("KerbWhite", side * HALF, side * (HALF + 1.2f), .045f, paintWhite, i => (i / 3) % 2 == 1, 3f, false);
            Ribbon("EdgeLine", side * (HALF - .75f), side * (HALF - .55f), .035f, line, _ => true, 3f, false);
        }
        Ribbon("CentreLine", -.1f, .1f, .035f, line, i => i % 5 < 2, 3f, false);
        BuildRacingLine();

        // chequered start/finish line
        var tex = new Texture2D(64, 8, TextureFormat.RGBA32, true) { filterMode = FilterMode.Trilinear, anisoLevel = 4, wrapMode = TextureWrapMode.Clamp };
        for (int x = 0; x < 64; x++) for (int y = 0; y < 8; y++) tex.SetPixel(x, y, (x / 4 + y / 4) % 2 == 0 ? Color.white : new Color(.07f, .07f, .07f));
        tex.Apply(true);
        var sfLine = G.Prim(PrimitiveType.Quad, pts[0] + Vector3.up * .05f, new Vector3(HALF * 2, 2, 1), Color.white, null, false);
        sfLine.transform.rotation = Quaternion.Euler(90, Mathf.Atan2(tan[0].x, tan[0].z) * Mathf.Rad2Deg, 0);
        sfLine.GetComponent<Renderer>().sharedMaterial = Look.Pbr(tex, null, Vector2.one, .4f, Color.white, 0f);
        sfLine.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
    }

    /// Wet-road reflection: a strip over the asphalt and kerbs that adds the planar mirror image (WetRoad).
    /// Vertex alpha fades the mirror at the kerbs, where the camber drains the water.
    void WetOverlay()
    {
        var mat = new Material(Resources.Load<Material>("WetReflect"));
        mat.SetTexture("_Noise", WetRoad.Noise());
        mat.SetFloat("_Strength", 1f);
        mat.SetFloat("_Smear", .008f);
        var v = new System.Collections.Generic.List<Vector3>(); var c = new System.Collections.Generic.List<Color>(); var tri = new System.Collections.Generic.List<int>();
        float[] lat = { -(HALF + 1.25f), -HALF, -HALF + 1.5f, HALF - 1.5f, HALF, HALF + 1.25f };
        float[] a = { .35f, .8f, 1f, 1f, .8f, .35f };
        int L = lat.Length;
        for (int i = 0; i <= N; i++)
        {
            int k = i % N;
            for (int j = 0; j < L; j++) { v.Add(pts[k] + nrm[k] * lat[j] + Vector3.up * .05f); c.Add(new Color(1, 1, 1, a[j])); }
        }
        for (int i = 0; i < N; i++)
            for (int j = 0; j < L - 1; j++)
            {
                int b = i * L + j, n2 = b + L;
                tri.AddRange(new[] { b, n2, b + 1, b + 1, n2, n2 + 1 });
            }
        var m = new Mesh { name = "WetOverlay", indexFormat = IndexFormat.UInt32 };
        m.SetVertices(v); m.SetColors(c); m.SetTriangles(tri, 0); m.RecalculateBounds();
        var go = new GameObject("WetOverlay") { layer = WetRoad.OverlayLayer };
        go.AddComponent<MeshFilter>().sharedMesh = m;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false;
        WetRoad.Attach(cam, .02f, .32f, mat);
    }

    /// Strip along the circuit. UVs are in texture repeats (`tile` metres each), so textures never stretch.
    void Ribbon(string name, float inner, float outer, float y, Material mat, System.Func<int, bool> include, float tile, bool receive)
    {
        var v = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>(); var nr = new List<Vector3>(); var tg = new List<Vector4>();
        float lat0 = Mathf.Min(inner, outer);
        for (int i = 0; i < N; i++)
        {
            if (!include(i)) continue;
            int j = (i + 1) % N, b = v.Count;
            v.Add(pts[i] + nrm[i] * inner + Vector3.up * y); v.Add(pts[i] + nrm[i] * outer + Vector3.up * y);
            v.Add(pts[j] + nrm[j] * inner + Vector3.up * y); v.Add(pts[j] + nrm[j] * outer + Vector3.up * y);
            float u0 = (inner - lat0) / tile, u1 = (outer - lat0) / tile, v0 = i * spacing / tile, v1 = (i + 1) * spacing / tile;
            uv.Add(new Vector2(u0, v0)); uv.Add(new Vector2(u1, v0)); uv.Add(new Vector2(u0, v1)); uv.Add(new Vector2(u1, v1));
            for (int k = 0; k < 4; k++) { nr.Add(Vector3.up); var t = nrm[k < 2 ? i : j]; tg.Add(new Vector4(t.x, 0, t.z, 1)); }
            bool flip = outer < inner;   // keep every strip facing up whichever side of the centre line it is on
            if (!flip) tri.AddRange(new[] { b, b + 1, b + 2, b + 1, b + 3, b + 2 });
            else tri.AddRange(new[] { b, b + 2, b + 1, b + 1, b + 2, b + 3 });
        }
        var m = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
        m.SetVertices(v); m.SetUVs(0, uv); m.SetNormals(nr); m.SetTangents(tg); m.SetTriangles(tri, 0); m.RecalculateBounds();
        var go = new GameObject(name);
        go.AddComponent<MeshFilter>().sharedMesh = m;
        var r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat; r.receiveShadows = receive; r.shadowCastingMode = ShadowCastingMode.Off;
    }

    /// Rolling terrain: flat around the circuit, hills beyond, grass from a macro colour map plus tiled detail maps.
    void BuildGround()
    {
        var mat = RacerWorld.Terrain(RacerWorld.MacroGrass(), RacerWorld.Tex("grass_diff"), RacerWorld.Tex("grass_nor"), 380f);
        RacerWorld.TerrainMesh(mat, new Vector2(-10, 200), 1500f, 150);
    }

    /// Conifer forest in natural clusters (noise-driven density), random scale and yaw, merged into chunks per 80 m cell.
    void BuildScenery()
    {
        var forest = new GameObject("Forest").transform;
        var trunkMat = RacerWorld.Cutout(RacerWorld.Tex("fir_atlas"));
        var variants = new Mesh[5];
        for (int i = 0; i < variants.Length; i++) variants[i] = RacerWorld.Conifer(11 + i * 7, 1f);
        var batch = new RacerWorld.Batch(80f);
        var rng = new System.Random(7);
        int placed = 0, guard = 0;
        while (placed < 520 && guard++ < 20000)
        {
            float x = Mathf.Lerp(-330f, 330f, (float)rng.NextDouble()), z = Mathf.Lerp(-240f, 640f, (float)rng.NextDouble());
            float d = RacerWorld.DistToTrack(x, z);
            if (d < 17f) continue;
            float dens = Mathf.Clamp01((Mathf.PerlinNoise(x * .016f + 7f, z * .016f + 3f) - .38f) * 3.2f) * (d < 40f ? 1f : .8f);
            if (rng.NextDouble() > dens) continue;
            var p = new Vector3(x, RacerWorld.Height(x, z), z);
            if (NearStand(p)) continue;
            float h = 9f + (float)rng.NextDouble() * 9f;
            var xf = Matrix4x4.TRS(p, Quaternion.Euler(0, (float)rng.NextDouble() * 360f, 0), new Vector3(h * (.85f + (float)rng.NextDouble() * .3f), h, h * (.85f + (float)rng.NextDouble() * .3f)));
            batch.Add(variants[rng.Next(variants.Length)], xf, trunkMat);
            placed++;
        }
        batch.Flush(forest, RacerWorld.TreeLayer, false, false, false);
    }

    bool NearStand(Vector3 p)
    {
        foreach (var k in keepOut) if ((k - p).sqrMagnitude < 18f * 18f) return true;
        return false;
    }

    int FindIdx(float z, bool north)
    {
        int best = 0; float bd = float.MaxValue;
        for (int i = 0; i < N; i++)
        {
            if ((tan[i].z > .9f) != north || Mathf.Abs(tan[i].z) < .9f) continue;
            float d = Mathf.Abs(pts[i].z - z);
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    static float Heading(Vector3 t) => Mathf.Atan2(t.x, t.z) * Mathf.Rad2Deg;

    /// Concrete barriers (Poly Haven), tyre walls on the outside of tight bends, start gantry, grandstands and flags.
    void BuildDressing()
    {
        var root = new GameObject("TrackDressing").transform;
        var barrierMat = Look.Pbr(RacerWorld.Tex("barrier_diff"), RacerWorld.Tex("barrier_nor"), Vector2.one, .22f, new Color(1.25f, 1.25f, 1.25f), 0f, 1f);
        var beltA = Look.Pbr(null, null, Vector2.one, .55f, G.Hex(C_KERB_RED) * .9f, 0f);
        var beltB = Look.Pbr(null, null, Vector2.one, .55f, new Color(.85f, .86f, .88f), 0f);
        var tyreMat = Look.Pbr(RacerWorld.Tex("tyre_diff"), RacerWorld.Tex("tyre_nor"), Vector2.one, .3f, Color.white, 0f, 1f);
        var barrierMesh = RacerModels.MeshOf("RacerBarrier", out var bb);
        var tyreMesh = RacerModels.MeshOf("RacerTyre", out var tb);
        var side = new RacerWorld.Batch(48f);
        var tyres = new RacerWorld.Batch(48f);
        var rng = new System.Random(3);
        float bs = 1.78f / Mathf.Max(.01f, bb.size.x);   // barrier piece length (1.7 m spacing + overlap)
        float halfW = bb.size.z * bs * .5f, ts = 1.12f;

        for (int i = 0; i < N; i++)
            foreach (int sd in new[] { -1, 1 })
            {
                float cy = Vector3.Cross(tan[i], tan[(i + 4) % N]).y;   // < 0 turns left, so the left (+nrm) side is the inside
                float curv = Mathf.Abs(cy) / (4f * spacing);
                bool inside = (cy < 0f ? 1 : -1) == sd;
                if (inside && curv * (WALL_IN + .5f) > .9f) continue;   // inside of a tight bend: barrier would fold over itself
                bool tyreWall = !inside && curv > .042f;
                float tyreDepth = tyreWall ? tb.size.x * ts + .02f : 0f;
                if (barrierMesh != null && false)   // replaced by ConcreteWalls (white wall, red band, catch fence)
                {
                    var p = pts[i] + nrm[i] * sd * (WALL_IN + tyreDepth + halfW);
                    var rot = Quaternion.Euler(0, Heading(tan[i]) - 90f, 0);
                    var xf = Matrix4x4.TRS(p, rot, Vector3.one * bs) * Matrix4x4.Translate(new Vector3(-bb.center.x, -bb.min.y, -bb.center.z));
                    side.Add(barrierMesh, xf, barrierMat);
                }
                if (tyreWall && tyreMesh != null && i % 2 == 0)   // conveyor-belt wrap in front of the tyre stack
                {
                    var bp = pts[i] + nrm[i] * sd * (WALL_IN - .02f) + Vector3.up * .55f;
                    tyres.Add(NightCircuit.Box(), Matrix4x4.TRS(bp, Quaternion.LookRotation(tan[i]), new Vector3(.04f, 1.1f, spacing * 2f + .05f)), (i / 2) % 2 == 0 ? beltA : beltB);
                }
                if (tyreWall && tyreMesh != null)
                    for (int c = 0; c < 3; c++)
                    {
                        float along = (c - 1) * (tb.size.x * ts * .98f);
                        for (int k = 0; k < 3; k++)
                        {
                            var p = pts[i] + tan[i] * along + nrm[i] * sd * (WALL_IN + tb.size.x * ts * .5f + (float)(rng.NextDouble() - .5) * .04f);
                            p.y = (k + .5f) * tb.size.z * ts;
                            var rot = Quaternion.Euler(0, (float)rng.NextDouble() * 360f, 0) * Quaternion.Euler(90, 0, 0);
                            tyres.Add(tyreMesh, Matrix4x4.TRS(p, rot, Vector3.one * ts) * Matrix4x4.Translate(-bb2(tb)), tyreMat);
                        }
                    }
            }
        side.Flush(root, RacerWorld.RoadsideLayer, true, false, true);
        ConcreteWalls(root);
        tyres.Flush(root, RacerWorld.RoadsideLayer, true, false, true);

        BuildGantry(root);
        BuildStands(root);
        BuildFlags(root);
    }

    static Vector3 bb2(Bounds b) => b.center;

    /// Street-circuit walls on both sides: white concrete with a red band along the top, and a catch fence above
    /// (steel posts, chain-link cutout). Built as continuous ribbons, so there are no seams between barrier pieces.
    void ConcreteWalls(Transform root)
    {
        var conc = Look.Pbr(RacerWorld.Tex("concrete_diff"), RacerWorld.Tex("concrete_nor"), Vector2.one, .6f, new Color(.21f, .21f, .22f), 0f, 1f);
        var grime = Look.Pbr(null, null, Vector2.one, .7f, new Color(.07f, .07f, .075f), 0f);   // tyre rubber and road grime along the foot of the wall
        var seam = Look.Pbr(null, null, Vector2.one, .3f, new Color(.3f, .3f, .31f), 0f);
        // trackside hoarding band: 24 m repeat of three made-up advertising panels (no real brands), printed vinyl
        var liv = new Texture2D(512, 32, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
        Color navy = new Color(.03f, .05f, .12f), yel = new Color(1f, .74f, .06f), wht = new Color(.86f, .87f, .88f), rd = G.Hex(C_KERB_RED), tl = new Color(.0f, .55f, .62f);
        for (int x = 0; x < 512; x++)
            for (int y = 0; y < 32; y++)
            {
                int p = x / 171, lx = x % 171; Color c;
                if (lx < 2) c = Color.black;                                                       // panel joint
                else if (p == 0) c = ((lx + y) % 48 < 10 && lx > 110) ? yel : (y > 26 ? yel : navy); // navy, yellow slashes, top rule
                else if (p == 1) c = (lx < 40) ? rd : (Mathf.Abs(((lx - y / 2) % 22) - 11) < 4 && lx > 60 ? navy : wht);
                else c = (y < 6 || y > 26) ? navy : ((lx % 34) < 22 && lx > 30 ? tl : navy);
                liv.SetPixel(x, y, c);
            }
        liv.Apply(true);
        var red = Look.Pbr(liv, null, Vector2.one, .45f, Color.white, 0f);
        var post = Look.Pbr(null, null, Vector2.one, .5f, new Color(.32f, .33f, .35f), .8f);
        var chain = new Texture2D(64, 64, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                // diamond chain-link: two diagonal wire families
                float a = Mathf.Abs(((x + y) % 32) - 16f), b = Mathf.Abs(((x - y + 64) % 32) - 16f);
                float wire = Mathf.Clamp01((Mathf.Max(a, b) - 13.1f) / 1.1f);   // soft-edged wire, anti-aliased in the texture
                chain.SetPixel(x, y, new Color(.62f, .64f, .66f, wire));
            }
        // Blended, not cutout: the mip chain averages the wire coverage, so with distance the mesh fades into a steady
        // grey veil. A cutout fence's thin wires popped in and out from pixel to pixel and shimmered along both sides.
        chain.mipMapBias = .25f; chain.Apply(true);
        var fenceMat = new Material(Resources.Load<Material>("LitTransparent"));
        fenceMat.SetTexture("_BaseMap", chain); fenceMat.SetColor("_BaseColor", Color.white);
        fenceMat.SetFloat("_Smoothness", .15f); fenceMat.SetFloat("_Metallic", 0f);
        fenceMat.SetTextureScale("_BaseMap", Vector2.one);
        var box = NightCircuit.Box();
        var posts = new RacerWorld.Batch(60f);
        const float WH = 1.05f, TOP = .5f, FENCE = 3.4f;
        foreach (int sd in new[] { -1, 1 })
        {
            var wv = new List<Vector3>(); var wn = new List<Vector3>(); var wu = new List<Vector2>(); var wt = new List<int>();
            var rv = new List<Vector3>(); var rn = new List<Vector3>(); var ru = new List<Vector2>(); var rt = new List<int>();
            var fv = new List<Vector3>(); var fn = new List<Vector3>(); var fu = new List<Vector2>(); var ft = new List<int>();
            var gv = new List<Vector3>(); var gn = new List<Vector3>(); var gu = new List<Vector2>(); var gt = new List<int>();
            void Q(List<Vector3> v, List<Vector3> n, List<Vector2> u, List<int> t, Vector3 a, Vector3 b2, Vector3 c, Vector3 d, Vector3 nr, float u0, float u1, float v0, float v1)
            {
                int i0 = v.Count;
                v.Add(a); v.Add(b2); v.Add(c); v.Add(d);
                n.Add(nr); n.Add(nr); n.Add(nr); n.Add(nr);
                u.Add(new Vector2(u0, v0)); u.Add(new Vector2(u1, v0)); u.Add(new Vector2(u0, v1)); u.Add(new Vector2(u1, v1));
                // face the given normal whichever way the strip runs
                var cr = Vector3.Cross(b2 - a, c - a);
                if (Vector3.Dot(cr, nr) > 0f) t.AddRange(new[] { i0, i0 + 1, i0 + 2, i0 + 1, i0 + 3, i0 + 2 });
                else t.AddRange(new[] { i0, i0 + 2, i0 + 1, i0 + 1, i0 + 2, i0 + 3 });
            }
            for (int i = 0; i < N; i++)
            {
                int j = (i + 1) % N;
                float cy = Vector3.Cross(tan[i], tan[(i + 4) % N]).y, curv = Mathf.Abs(cy) / (4f * spacing);
                bool inside = (cy < 0f ? 1 : -1) == sd;
                if (inside && curv * (WALL_IN + .5f) > .9f) continue;
                var ni = nrm[i] * sd; var nj = nrm[j] * sd;
                Vector3 a = pts[i] + ni * WALL_IN, b2 = pts[j] + nj * WALL_IN, ao = pts[i] + ni * (WALL_IN + TOP), bo = pts[j] + nj * (WALL_IN + TOP);
                float u0 = i * spacing / 3f, u1 = (i + 1) * spacing / 3f;
                var inward = -(ni + nj).normalized;
                Q(wv, wn, wu, wt, a, b2, a + Vector3.up * WH, b2 + Vector3.up * WH, inward, u0, u1, 0f, WH / 3f);
                Q(wv, wn, wu, wt, a + Vector3.up * WH, b2 + Vector3.up * WH, ao + Vector3.up * WH, bo + Vector3.up * WH, Vector3.up, u0, u1, 0f, TOP / 3f);
                Q(wv, wn, wu, wt, ao, bo, ao + Vector3.up * WH, bo + Vector3.up * WH, -inward, u0, u1, 0f, WH / 3f);
                Vector3 off = inward * .03f;   // band and grime stand clear of the wall face: at .012 they depth-fought it (flicker) a few hundred metres out
                Q(rv, rn, ru, rt, a + Vector3.up * .42f + off, b2 + Vector3.up * .42f + off, a + Vector3.up * .97f + off, b2 + Vector3.up * .97f + off, inward, i * spacing / 24f, (i + 1) * spacing / 24f, 0, 1);
                Q(gv, gn, gu, gt, a + off * .5f, b2 + off * .5f, a + Vector3.up * (.18f + (i % 5) * .02f) + off * .5f, b2 + Vector3.up * (.18f + (j % 5) * .02f) + off * .5f, inward, 0, 1, 0, 1);
                if (i % 2 == 1)   // panel joints every few metres
                    posts.Add(box, Matrix4x4.TRS(a + off + Vector3.up * WH / 2f, Quaternion.LookRotation(tan[i]), new Vector3(.02f, WH - .02f, .015f)), seam);
                Vector3 fa = pts[i] + ni * (WALL_IN + .25f) + Vector3.up * WH, fb = pts[j] + nj * (WALL_IN + .25f) + Vector3.up * WH;
                Q(fv, fn, fu, ft, fa, fb, fa + Vector3.up * FENCE, fb + Vector3.up * FENCE, inward, i * spacing / .45f, (i + 1) * spacing / .45f, 0f, FENCE / .45f);
                if (i % 2 == 0)
                    posts.Add(box, Matrix4x4.TRS(fa + Vector3.up * FENCE / 2f, Quaternion.LookRotation(tan[i]), new Vector3(.09f, FENCE + .1f, .09f)), post);
            }
            Mesh Make(string nm, List<Vector3> v, List<Vector3> n, List<Vector2> u, List<int> t, Material mat, bool cast)
            {
                var m = new Mesh { name = nm, indexFormat = IndexFormat.UInt32 };
                m.SetVertices(v); m.SetNormals(n); m.SetUVs(0, u); m.SetTriangles(t, 0); m.RecalculateTangents(); m.RecalculateBounds();
                var go = new GameObject(nm) { layer = RacerWorld.RoadsideLayer };
                go.transform.SetParent(root, false);
                go.AddComponent<MeshFilter>().sharedMesh = m;
                var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = mat;
                r.shadowCastingMode = cast ? ShadowCastingMode.On : ShadowCastingMode.Off;
                return m;
            }
            Make("Wall", wv, wn, wu, wt, conc, false);   // night: lamps light the walls; only the cars cast the moon shadow
            Make("WallBand", rv, rn, ru, rt, red, false);
            Make("WallGrime", gv, gn, gu, gt, grime, false);
            Make("CatchFence", fv, fn, fu, ft, fenceMat, false);
            root.GetChild(root.childCount - 1).gameObject.layer = 2;   // kept out of the wet-road mirror: a reflected fence is pure moiré
        }
        posts.Flush(root, RacerWorld.RoadsideLayer, false, false, true);
    }

    void BuildGantry(Transform root)
    {
        var steel = Look.Pbr(null, null, Vector2.one, .55f, G.Hex("2b2f36"), .7f);
        var white = Look.Pbr(null, null, Vector2.one, .5f, G.Hex("e6e6e8"), .4f);
        var red = Look.Pbr(null, null, Vector2.one, .5f, G.Hex(C_KERB_RED), .2f);
        var chk = new Texture2D(64, 8, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
        for (int x = 0; x < 64; x++) for (int y = 0; y < 8; y++) chk.SetPixel(x, y, (x / 4 + y / 4) % 2 == 0 ? Color.white : new Color(.06f, .06f, .06f));
        chk.Apply(true);
        var banner = Look.Pbr(chk, null, new Vector2(8, 1), .35f, Color.white, 0f);
        var b = new RacerWorld.Batch(200f);
        float xo = HALF + 4.2f, hgt = 7.2f;
        var fwdRot = Quaternion.Euler(0, Heading(tan[0]), 0);
        Vector3 At(float lat, float y, float along = 0f) => pts[0] + nrm[0] * lat + tan[0] * along + Vector3.up * y;
        foreach (int sd in new[] { -1, 1 })
        {
            b.Add(RacerWorld.Box(new Vector3(.9f, hgt, .9f), 2f), Matrix4x4.TRS(At(sd * xo, hgt / 2f), fwdRot, Vector3.one), steel);
            b.Add(RacerWorld.Box(new Vector3(1.4f, .5f, 1.4f), 2f), Matrix4x4.TRS(At(sd * xo, .25f), fwdRot, Vector3.one), white);
        }
        b.Add(RacerWorld.Box(new Vector3(xo * 2f + 1.6f, 1.3f, 1.1f), 2f), Matrix4x4.TRS(At(0, hgt + .1f), fwdRot, Vector3.one), white);
        b.Add(RacerWorld.Box(new Vector3(xo * 2f + 1.8f, .22f, 1.3f), 2f), Matrix4x4.TRS(At(0, hgt - .65f), fwdRot, Vector3.one), steel);
        b.Add(RacerWorld.Box(new Vector3(xo * 2f + 1.8f, .22f, 1.3f), 2f), Matrix4x4.TRS(At(0, hgt + .85f), fwdRot, Vector3.one), red);
        b.Flush(root, 0, true, true, true);
        // chequered banner under the beam, both faces
        foreach (float al in new[] { -.57f, .57f })
        {
            var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(q.GetComponent<Collider>());
            q.transform.position = At(0, hgt + .1f, al);
            q.transform.rotation = fwdRot * Quaternion.Euler(0, al < 0 ? 180 : 0, 0);
            q.transform.localScale = new Vector3(xo * 2f - .6f, .9f, 1f);
            var r = q.GetComponent<Renderer>(); r.sharedMaterial = banner; r.shadowCastingMode = ShadowCastingMode.Off;
        }
        // five start lights under the beam (lit during the countdown)
        lightOff = Look.Pbr(null, null, Vector2.one, .8f, G.Hex("160709"), 0f);
        lightRed = Look.Emissive(new Color(1f, .05f, .04f), 5f);
        lightGreen = Look.Emissive(new Color(.1f, 1f, .25f), 5f);
        gantryLights = new Renderer[5];
        for (int k = 0; k < 5; k++)
        {
            var s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(s.GetComponent<Collider>());
            s.transform.position = At((k - 2) * 2.1f, hgt - 1.1f);
            s.transform.localScale = Vector3.one * .75f;
            gantryLights[k] = s.GetComponent<Renderer>();
            gantryLights[k].sharedMaterial = lightOff; gantryLights[k].shadowCastingMode = ShadowCastingMode.Off;
        }
    }

    void BuildStands(Transform root)
    {
        var concrete = Look.Pbr(RacerWorld.Tex("concrete_diff"), RacerWorld.Tex("concrete_nor"), Vector2.one, .25f, new Color(1.5f, 1.5f, 1.5f), 0f, 1f);
        var roofMat = Look.Pbr(null, null, Vector2.one, .25f, G.Hex("f2f4f7"), 0f);
        var post = Look.Pbr(null, null, Vector2.one, .5f, G.Hex("2b2f36"), .6f);
        var crowd = MakeCrowd();
        var seats = Look.Pbr(crowd, null, Vector2.one, .15f, new Color(1.7f, 1.7f, 1.7f), 0f);
        var b = new RacerWorld.Batch(300f);
        var bs = new RacerWorld.Batch(300f);
        var standLed = Look.Emissive(new Color(1f, .93f, .82f), 9f);
        void Stand(int idx, float w)
        {
            var toTrack = -nrm[idx];
            var c = pts[idx] + nrm[idx] * (HALF + 3.7f + 5.2f + 6f);
            keepOut.Add(c);
            var rot = Quaternion.Euler(0, Heading(toTrack), 0);   // local +z faces the track
            const int steps = 7; float depth = 1.5f, rise = .72f;
            for (int k = 0; k < steps; k++)
            {
                float h = (k + 1) * rise;
                var ctr = c + rot * new Vector3(0, h / 2f, -(k - 3) * depth * -1f + 0f) ;
                ctr = c + rot * new Vector3(0, h / 2f, (3 - k) * depth);
                b.Add(RacerWorld.Box(new Vector3(w, h, depth), 2.5f), Matrix4x4.TRS(ctr, rot, Vector3.one), concrete);
                var top = c + rot * new Vector3(0, h + .03f, (3 - k) * depth);
                var sq = RacerWorld.Quad(w - .4f, depth * .9f, w / 3f, 1f);
                bs.Add(sq, Matrix4x4.TRS(top, rot, Vector3.one), seats);
            }
            // roof on four posts
            float roofY = steps * rise + 3.4f;
            foreach (float px in new[] { -w / 2f + .5f, w / 2f - .5f })
                foreach (float pz in new[] { -3.2f * depth, -.6f * depth })
                    b.Add(RacerWorld.Box(new Vector3(.3f, roofY, .3f), 2f), Matrix4x4.TRS(c + rot * new Vector3(px, roofY / 2f, pz), rot, Vector3.one), post);
            b.Add(RacerWorld.Box(new Vector3(w + 1.2f, .3f, steps * depth + 1.6f), 2f), Matrix4x4.TRS(c + rot * new Vector3(0, roofY + .15f, -.5f * depth), rot * Quaternion.Euler(-4, 0, 0), Vector3.one), roofMat);
            // night lighting: an LED strip along the roof's front edge, two more under the roof, and warm lights on the crowd
            foreach (float lz in new[] { 3.6f * depth, 1.2f * depth, -1.4f * depth })
                b.Add(RacerWorld.Box(new Vector3(w - 1f, .08f, .12f), 1f), Matrix4x4.TRS(c + rot * new Vector3(0, roofY - .05f + lz * .07f, lz), rot, Vector3.one), standLed);
            foreach (float lx in new[] { -w * .25f, w * .25f })
            {
                var l = new GameObject("StandLight").AddComponent<Light>();
                l.transform.SetParent(root, false);
                l.transform.position = c + rot * new Vector3(lx, roofY - 1.2f, .5f * depth);
                l.type = LightType.Point; l.range = 15f; l.intensity = 5f; l.color = new Color(1f, .86f, .68f); l.shadows = LightShadows.None;
            }
        }
        Stand(FindIdx(235f, true), 26f);
        Stand(FindIdx(315f, true), 22f);
        Stand(FindIdx(110f, false), 26f);
        b.Flush(root, 0, true, false, true);
        bs.Flush(root, 0, true, false, true);
    }

    static Texture2D MakeCrowd()
    {
        var t = new Texture2D(128, 16, TextureFormat.RGB24, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
        var pal = new[] { "c4121f", "1f6fe0", "e8e8ea", "f2c230", "2b2f36", "3aa05a", "d8602a", "8a8f98" };
        var rng = new System.Random(5);
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 128; x++)
            {
                var c = (y % 4 == 0) ? new Color(.09f, .09f, .1f) : G.Hex(pal[rng.Next(pal.Length)]) * (.55f + (float)rng.NextDouble() * .5f);
                if (y % 4 == 3 && rng.Next(3) == 0) c = G.Hex("d9b08c") * (.6f + (float)rng.NextDouble() * .3f);   // heads
                t.SetPixel(x, y, c);
            }
        t.Apply(true);
        return t;
    }

    /// Backlit trackside boards on the catch fence: original graphics (dark panel, ember slash, white chevrons in the
    /// direction of travel). No text and no real brands. Emission keeps them readable at night.
    void BuildFlags(Transform root)
    {
        const int W = 512, H = 64;
        var tex = new Texture2D(W, H, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
        var em = new Texture2D(W, H, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
        var ember = new Color(.85f, .3f, .09f); var navy = new Color(.03f, .04f, .07f);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                Color c = navy, e = Color.black;
                float u = x + y * .6f;
                if (u > 40 && u < 150) { c = ember; e = ember * .9f; }                         // ember slash
                int cx = (x - 200) % 64; if (x > 200 && cx >= 0)
                {
                    float d = Mathf.Abs(cx - 20 - Mathf.Abs(y - 32) * .55f);                 // chevrons >
                    if (d < 5f) { c = Color.white; e = Color.white * .8f; }
                }
                if (y < 3 || y > H - 4) { c = new Color(.6f, .62f, .66f); e = Color.black; }   // frame
                tex.SetPixel(x, y, c); em.SetPixel(x, y, e);
            }
        tex.Apply(true); em.Apply(true);
        var mat = new Material(Resources.Load<Material>("LitEmissive"));
        mat.SetTexture("_BaseMap", tex); mat.SetColor("_BaseColor", Color.white);
        mat.SetTexture("_EmissionMap", em); mat.SetColor("_EmissionColor", Color.white * .7f);
        mat.SetFloat("_Smoothness", .7f);
        var frameMat = Look.Pbr(null, null, Vector2.one, .45f, new Color(.08f, .085f, .09f), .7f);
        var b = new RacerWorld.Batch(250f);
        var box = NightCircuit.Box();
        for (int i = 8, k = 0; i < N; i += 24, k++)
            foreach (int sd in new[] { -1, 1 })
            {
                var p = pts[i] + nrm[i] * sd * (WALL_IN + .2f) + Vector3.up * 1.75f;
                if (NearStand(p)) continue;
                var rot = Quaternion.LookRotation(-nrm[i] * sd, Vector3.up);   // faces the track
                b.Add(box, Matrix4x4.TRS(p, rot, new Vector3(9f, 1.1f, .06f)), mat);
                // steel frame and two legs down to the wall top, so the board is visibly mounted
                b.Add(box, Matrix4x4.TRS(p + rot * new Vector3(0, 0, -.06f), rot, new Vector3(9.2f, 1.26f, .05f)), frameMat);
                foreach (float lx in new[] { -4.2f, 4.2f })
                    b.Add(box, Matrix4x4.TRS(p + rot * new Vector3(lx, -.85f, -.12f), rot, new Vector3(.1f, 1.7f, .1f)), frameMat);
            }
        b.Flush(root, RacerWorld.RoadsideLayer, false, false, false);
    }

    /// Racing line: swing wide before a corner, clip the apex, drift wide on the way out. Within HALF - 1.5 of the centre.
    void BuildRacingLine()
    {
        var s = new float[N];
        for (int i = 0; i < N; i++) s[i] = Vector3.Cross(tan[i], tan[(i + 8) % N]).y;   // < 0 turns left
        System.Func<int, int, float> avg = (c, r) => { float a = 0; for (int k = -r; k <= r; k++) a += s[((c + k) % N + N) % N]; return a / (2 * r + 1); };
        var raw = new float[N];
        for (int i = 0; i < N; i++)
            raw[i] = Mathf.Clamp(-5.5f * avg(i, 8) + 3.5f * (avg(i + 22, 8) + avg(i - 22, 8)), -5.2f, 5.2f);
        line = new float[N];
        for (int i = 0; i < N; i++)
        {
            float a = 0;
            for (int k = -8; k <= 8; k++) a += raw[((i + k) % N + N) % N];
            line[i] = Mathf.Clamp(a / 17f, -(HALF - 1.5f), HALF - 1.5f);
        }
    }

    bool NearTrack(Vector3 p, float r)
    {
        foreach (var q in pts) if ((q - p).sqrMagnitude < r * r) return true;
        return false;
    }

    // ---------- cars ----------
    Car NewCar(Color color, int lane, bool ai)
    {
        var c = new Car { ai = ai, color = color, lane = lane, skill = ai ? .9f + Random.value * .12f : 1f, bias = new[] { 0f, -2f, 2f, -.5f }[lane] };
        c.t = new GameObject(ai ? "AICar" : "PlayerCar").transform;
        // The hero car is generated in code (RacerCar): an original open-wheel racer.
        c.tails = new List<Renderer>();
        RacerCar.Build(c.t, color, c.wheels, c.tails, RacerModels.TailOff);
        c.wheelR = RacerCar.WheelR;
        bool modelled = true;
        if (modelled) { }
        else
        {
            // procedural fallback when the car model is missing
            var dark = G.Hex(C_DARK);
            G.Prim(PrimitiveType.Cube, new Vector3(0, .55f, 0), new Vector3(1.9f, .5f, 4.2f), color, c.t, false);
            G.Prim(PrimitiveType.Cube, new Vector3(0, 1.0f, -.2f), new Vector3(1.5f, .45f, 1.9f), G.Hex(C_GLASS), c.t, false);
            foreach (var (x, z) in new[] { (-.95f, 1.35f), (.95f, 1.35f), (-.95f, -1.35f), (.95f, -1.35f) })
            {
                var pivot = new GameObject("WheelPivot").transform; pivot.SetParent(c.t, false); pivot.localPosition = new Vector3(x, .38f, z);
                var spin = new GameObject("Spin").transform; spin.SetParent(pivot, false);
                var w = G.Prim(PrimitiveType.Cylinder, Vector3.zero, new Vector3(.76f, .15f, .76f), dark, spin, false);
                w.transform.localRotation = Quaternion.Euler(0, 0, 90);
                c.wheels.Add((pivot, spin, z > 0));
            }
            c.tails = new List<Renderer> { G.Prim(PrimitiveType.Cube, new Vector3(0, .72f, -2.2f), new Vector3(1.3f, .18f, .05f), Color.red, c.t, false).GetComponent<Renderer>() };
        }
        ResetCar(c);
        return c;
    }

    void ResetCar(Car c)
    {
        c.idx = (N - 6 - c.lane * 6 + N) % N;   // grid stands behind the line, staggered
        c.pos = pts[c.idx] + nrm[c.idx] * (c.lane % 2 == 1 ? -2.8f : 2.8f);
        c.heading = Mathf.Atan2(tan[c.idx].x, tan[c.idx].z);
        c.vel = Vector3.zero; c.steer = 0f; c.speed = 0f; c.impact = 0f; c.boostT = 0f; c.nmCool = 0f; c.braking = false;
        c.lap = 0; c.nextCp = 0; c.lapStart = 0f; c.lastLap = 0f; c.best = float.PositiveInfinity;
        c.finished = false; c.finishTime = 0f;
        c.t.position = c.pos;
        c.t.rotation = Quaternion.Euler(0, c.heading * Mathf.Rad2Deg, 0);
    }

    int NearestIdx(Vector3 p, int hint)
    {
        int best = hint; float bd = float.MaxValue;
        for (int k = -25; k <= 25; k++)
        {
            int i = (hint + k + N) % N;
            float d = (pts[i].x - p.x) * (pts[i].x - p.x) + (pts[i].z - p.z) * (pts[i].z - p.z);
            if (d < bd) { bd = d; best = i; }
        }
        return best;
    }

    void Step(Car c, bool throttle, bool brake, float steerIn, bool hand, float dt)
    {
        var fwd = new Vector3(Mathf.Sin(c.heading), 0, Mathf.Cos(c.heading));
        var right = new Vector3(fwd.z, 0, -fwd.x);
        float vF = Vector3.Dot(c.vel, fwd), vR = Vector3.Dot(c.vel, right);
        c.idx = NearestIdx(c.pos, c.idx);
        float off = Vector3.Dot(c.pos - pts[c.idx], nrm[c.idx]);
        bool onTrack = Mathf.Abs(off) < HALF + 1.2f;
        float maxF = (onTrack ? 52f : 22f) * (c.boostT > 0f ? 1.18f : 1f);
        if (throttle) vF += (vF < maxF ? 22f * (1f - vF / (maxF * 1.05f)) + 4f : -10f) * dt;
        if (brake) vF -= (vF > .5f ? 40f : 10f) * dt;
        if (!throttle && !brake) vF -= Mathf.Sign(vF) * Mathf.Min(Mathf.Abs(vF), 4f * dt);
        vF = Mathf.Max(vF, -10f);
        vF -= vF * (onTrack ? .04f : .9f) * dt;
        float lockAmt = .55f / (1f + Mathf.Abs(vF) * .03f);
        c.steer += (steerIn * lockAmt - c.steer) * Mathf.Min(1f, dt * 8f);
        c.heading += c.steer * vF * dt * .35f;
        float grip = hand ? 1.5f : (onTrack ? 9f : 5f);
        vR -= vR * Mathf.Min(1f, grip * dt);
        if (hand) vF -= vF * .6f * dt;
        var nf = new Vector3(Mathf.Sin(c.heading), 0, Mathf.Cos(c.heading));
        var nr = new Vector3(nf.z, 0, -nf.x);
        c.vel = nf * vF + nr * vR;
        c.pos += c.vel * dt;

        Wall(c, dt);
        vF = Vector3.Dot(c.vel, new Vector3(Mathf.Sin(c.heading), 0, Mathf.Cos(c.heading)));
        c.speed = vF;
        c.braking = brake;

        // laps via ordered checkpoints spread along the spline
        int cpIdx = c.idx / (N / CPS);
        if (cpIdx == c.nextCp % CPS)
        {
            if (c.nextCp % CPS == 0)
            {
                c.lap++;
                float lt = raceTime - c.lapStart; c.lapStart = raceTime;
                if (c.lap > 1) { c.lastLap = lt; c.best = Mathf.Min(c.best, lt); }
                if (c.lap > LAPS && !c.finished) { c.finished = true; c.finishTime = raceTime; }
            }
            c.nextCp++;
        }
    }

    /// Keeps a car inside the barrier line using the local nearest sample (so it can never snap to a parallel section).
    /// A hit reflects the outward velocity with damping, cuts speed by 2% (scrape) to 25% (head-on), and sets impact.
    void Wall(Car c, float dt)
    {
        c.idx = NearestIdx(c.pos, c.idx);
        int i = c.idx;
        float off = Vector3.Dot(c.pos - pts[i], nrm[i]), lim = WALL_IN - CAR_HW;
        if (c.ai) dbgAiMaxOff = Mathf.Max(dbgAiMaxOff, Mathf.Abs(off)); else dbgPlayerMaxOff = Mathf.Max(dbgPlayerMaxOff, Mathf.Abs(off));
        if (Mathf.Abs(off) <= lim) return;
        if (dt > 0f) { if (c.ai) dbgAiWall++; else dbgPlayerWall++; }
        float sg = Mathf.Sign(off);
        c.pos += nrm[i] * (sg * lim - off);
        var n = nrm[i] * sg;
        c.hitN = n;
        float vn = Vector3.Dot(c.vel, n);
        if (vn > 0f)
        {
            float sp = Mathf.Max(c.vel.magnitude, 1f);
            float along = Vector3.Dot(c.vel, tan[i]);
            if (dt > 0f && Mathf.Abs(along) > 1f)
            {
                // turn the nose toward the wall's tangent so the car scrapes along it instead of sticking nose-first
                float tgt = Mathf.Atan2(tan[i].x * Mathf.Sign(along), tan[i].z * Mathf.Sign(along)) * Mathf.Rad2Deg;
                c.heading = Mathf.LerpAngle(c.heading * Mathf.Rad2Deg, tgt, 1f - Mathf.Exp(-7f * dt)) * Mathf.Deg2Rad;
            }
            c.vel -= n * vn * 1.3f;
            c.vel *= 1f - Mathf.Lerp(.02f, .25f, Mathf.Clamp01(vn / sp * 2.5f));
            c.impact = Mathf.Max(c.impact, vn);
        }
        c.vel *= 1f - Mathf.Min(.5f, 1.2f * dt);   // scraping friction
    }

    void CarCollisions()
    {
        for (int i = 0; i < cars.Count; i++)
            for (int j = i + 1; j < cars.Count; j++)
            {
                Car a = cars[i], b = cars[j];
                var fa = new Vector3(Mathf.Sin(a.heading), 0, Mathf.Cos(a.heading));
                var fb = new Vector3(Mathf.Sin(b.heading), 0, Mathf.Cos(b.heading));
                for (int ca = -1; ca <= 1; ca += 2)
                    for (int cb = -1; cb <= 1; cb += 2)
                    {
                        // each car is two circles (front and rear axle), 2.4 m between centres of touching circles
                        var d = (b.pos + fb * (cb * 1.3f)) - (a.pos + fa * (ca * 1.3f));
                        float dist = d.magnitude;
                        if (dist >= 2.4f || dist < 1e-4f) continue;
                        d /= dist; float push = (2.4f - dist) / 2f;
                        a.pos -= d * push; b.pos += d * push;
                        float rel = Vector3.Dot(b.vel - a.vel, d);
                        if (rel < 0f)
                        {
                            a.vel += d * rel * .55f; b.vel -= d * rel * .55f;
                            a.impact = Mathf.Max(a.impact, -rel); b.impact = Mathf.Max(b.impact, -rel);
                            a.hitN = d; b.hitN = -d;
                            dbgBumps++;
                        }
                    }
            }
    }

    void AIDrive(Car c, float dt)
    {
        var fwd = new Vector3(Mathf.Sin(c.heading), 0, Mathf.Cos(c.heading));
        var right = new Vector3(fwd.z, 0, -fwd.x);
        // look-ahead on the spline grows with speed; aim at the racing line plus this car's lane bias
        int look = Mathf.Max(3, Mathf.RoundToInt((5f + Mathf.Max(0f, c.speed) * .33f) / spacing));
        int ti = (c.idx + look) % N;
        float want = line[ti] + c.bias;
        float cap = 1000f;
        foreach (var o in cars)
        {
            if (o == c) continue;
            var d = o.pos - c.pos;
            float fd = Vector3.Dot(d, fwd), lt = Vector3.Dot(d, right);
            if (fd < -1.5f || fd > 18f || Mathf.Abs(lt) > 3.4f) continue;
            // another car ahead and close in lateral terms: slide away from it, and sit behind it if it is dead ahead
            float push = (3.4f - Mathf.Abs(lt)) * (1f - Mathf.Max(0f, fd) / 18f) * 1.3f;
            want += (Mathf.Abs(lt) < .25f ? (c.lane % 2 == 0 ? 1f : -1f) : (lt > 0f ? 1f : -1f)) * push;
            if (fd > 0f && fd < 7f && Mathf.Abs(lt) < 1.9f) cap = Mathf.Min(cap, Mathf.Max(8f, o.speed - 1f));
        }
        want = Mathf.Clamp(want, -(HALF - 1.5f), HALF - 1.5f);
        var target = pts[ti] + nrm[ti] * want;
        var to = target - c.pos;
        float diff = Mathf.DeltaAngle(c.heading * Mathf.Rad2Deg, Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg) * Mathf.Deg2Rad;
        // corner speed from curvature (v = sqrt(a / k)) over three look-aheads, so the hairpin, chicane and sweeper
        // each get their own speed and the AI brakes before them, whatever their radius
        float need = 52f;
        for (int w = 10; w <= 40; w += 15)
        {
            float ang = Mathf.Acos(Mathf.Clamp(Vector3.Dot(tan[(c.idx + w) % N], tan[c.idx]), -1f, 1f));
            float kappa = ang / (w * spacing);
            if (kappa > 1e-4f) need = Mathf.Min(need, Mathf.Sqrt(AI_GRIP / kappa));
        }
        float targetSpeed = Mathf.Min(cap, Mathf.Max(14f, need * c.skill));
        Step(c, c.speed < targetSpeed, c.speed > targetSpeed + 4, Mathf.Clamp(diff * 2.5f, -1, 1), false, dt);
    }

    // ---------- flow ----------
    void Update()
    {
        ui.Update();
        // Real time, never capped low: the old 1/30 s cap made every frame under 30 fps play in slow motion.
        // The race runs in sub-steps of at most 1/60 s, so the physics stays stable on a long frame.
        float dt = Mathf.Min(Time.deltaTime, .25f);
        phaseT += dt;
        transition = Mathf.Max(0f, transition - dt * 2.2f);
        popupT = Mathf.Max(0f, popupT - dt);
        crashCool = Mathf.Max(0f, crashCool - dt);

        if (!snd.Started && (Input.anyKeyDown || Input.GetMouseButtonDown(0) || ui.AnyTap)) snd.Begin();   // web audio needs a gesture

        bool pausePressed = Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.P) || ui.Down("pause");
        bool confirm = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space) || ui.AnyTap;
        if (Input.GetKeyDown(KeyCode.M) || ui.Down("mute")) { snd.ToggleMute(); Popup(snd.Muted ? "SOUND OFF" : "SOUND ON", cCyan); }
        if (Input.GetKeyDown(KeyCode.F3)) dbg = !dbg;   // QA readout
        if (Input.GetKeyDown(KeyCode.C) || ui.Down("cam")) camMode = (camMode + 1) % 3;

        switch (phase)
        {
            case Phase.Title:
                if (showCredits) { if (confirm || pausePressed) showCredits = false; }
                else if ((confirm && !(OverCredits() && (ui.AnyTap || Input.GetMouseButtonDown(0)))) || (autoGo && phaseT > 1.5f)) StartRace();
                break;
            case Phase.Race:
                if (pausePressed) { SetPaused(true); break; }
                if (Input.GetKeyDown(KeyCode.R)) resetReq = true;   // edge input is read here and consumed by the next fixed step
                break;
            case Phase.Paused:
                if (pausePressed) SetPaused(false);
                else if (Input.GetKeyDown(KeyCode.R)) StartRace();
                break;
            case Phase.Results:
                if (phaseT > .8f && confirm) StartRace();
                break;
        }
        UpdateOrder();
    }

    bool resetReq;
    // live render and memory counters for the F3 readout (release-build counters)
    ProfilerRecorder recBatches, recSetPass, recTris, recGcAlloc, recDraw;
    void OnEnable()
    {
        recBatches = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
        recSetPass = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
        recDraw = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        recTris = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
        recGcAlloc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
    }
    void OnDisable() { recBatches.Dispose(); recSetPass.Dispose(); recDraw.Dispose(); recTris.Dispose(); recGcAlloc.Dispose(); }
    float smoothDt = 1f / 60f;

    /// Fixed 60 Hz race simulation: the same physics at every frame rate, and real-time speed.
    void FixedUpdate()
    {
        foreach (var c in cars) { c.prevPos = c.pos; c.prevHeading = c.heading; }
        if (phase == Phase.Race) RunRace(Time.fixedDeltaTime);
    }

    /// After every Update: draw the cars between their last two simulation poses, then camera and effects.
    void LateUpdate()
    {
        float a = Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime);
        foreach (var c in cars)
        {
            c.rpos = Vector3.Lerp(c.prevPos, c.pos, a);
            c.rheading = Mathf.LerpAngle(c.prevHeading * Mathf.Rad2Deg, c.heading * Mathf.Rad2Deg, a) * Mathf.Deg2Rad;
        }
        smoothDt = Mathf.Lerp(smoothDt, Time.unscaledDeltaTime, .05f);
        if (dbg && auditT > 0f && (auditT -= Time.unscaledDeltaTime) <= 0f) Audit();
        Visuals(Mathf.Min(Time.deltaTime, .05f), phase == Phase.Race ? Time.deltaTime : 0f);
        CaptureTick();
    }

    /// ?stats: once, log visible triangles and renderers grouped by scene object (budget audit).
    float auditT = 12f;
    void Audit()
    {
        var tri = new Dictionary<string, (int n, long t)>();
        foreach (var r in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
        {
            if (!r.isVisible || !r.enabled) continue;
            var mf = r.GetComponent<MeshFilter>(); if (!mf || !mf.sharedMesh) continue;
            var tr = r.transform; string key = tr.name;
            while (tr.parent && tr.parent.parent) { tr = tr.parent; }
            key = (tr.parent ? tr.parent.name + "/" : "") + tr.name;
            long t = 0; var m = mf.sharedMesh; for (int i = 0; i < m.subMeshCount; i++) t += m.GetIndexCount(i) / 3;
            tri.TryGetValue(key, out var v); tri[key] = (v.n + 1, v.t + t);
        }
        var list = new List<KeyValuePair<string, (int n, long t)>>(tri); list.Sort((x, y) => y.Value.t.CompareTo(x.Value.t));
        var sb = new System.Text.StringBuilder("[audit]");
        for (int i = 0; i < Mathf.Min(14, list.Count); i++) sb.Append($" | {list[i].Key} r{list[i].Value.n} t{list[i].Value.t / 1000}k");
        Debug.Log(sb.ToString());
    }

    /// QA hook (page: unityInstance.SendMessage("Game","Perf","refl")): toggles one render cost at runtime, so passes
    /// can be A/B-timed back to back in one session instead of across reloads.
    List<Renderer> perfTransp;
    public void Perf(string cmd)
    {
        var cd = cam.GetUniversalAdditionalCameraData();
        var prof = FindFirstObjectByType<Volume>().sharedProfile;
        if (cmd == "refl") { var w = cam.GetComponent<WetRoad>(); if (w) w.enabled = !w.enabled; }
        else if (cmd == "shadow") sunLight.shadows = sunLight.shadows == LightShadows.None ? LightShadows.Soft : LightShadows.None;
        else if (cmd == "post") cd.renderPostProcessing = !cd.renderPostProcessing;
        else if (cmd == "aa") cd.antialiasing = cd.antialiasing == AntialiasingMode.None ? AntialiasingMode.SubpixelMorphologicalAntiAliasing : AntialiasingMode.None;
        else if (cmd == "mb" && prof.TryGet(out MotionBlur mb)) mb.active = !mb.active;
        else if (cmd == "bloom" && prof.TryGet(out Bloom bl)) bl.active = !bl.active;
        else if (cmd == "grain" && prof.TryGet(out FilmGrain fg)) fg.active = !fg.active;
        else if (cmd.StartsWith("scale:")) { Look.Pipeline.renderScale = float.Parse(cmd.Substring(6), System.Globalization.CultureInfo.InvariantCulture); var ad = cam.GetComponent<Look.Adaptive>(); if (ad) Destroy(ad); }
        else if (cmd == "transp")
        {
            if (perfTransp == null)
            {
                perfTransp = new List<Renderer>();
                foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                    if (r is ParticleSystemRenderer || (r.sharedMaterial && r.sharedMaterial.renderQueue >= 2500)) perfTransp.Add(r);
            }
            foreach (var r in perfTransp) if (r) r.enabled = !r.enabled;
        }
        else if (cmd == "listt")
        {
            var cnt = new Dictionary<string, int>();
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                if (r is ParticleSystemRenderer || (r.sharedMaterial && r.sharedMaterial.renderQueue >= 2500))
                { string k = (r is ParticleSystemRenderer ? "P:" : "M:") + r.name + "/" + (r.sharedMaterial ? r.sharedMaterial.shader.name : "-"); cnt.TryGetValue(k, out int n); cnt[k] = n + 1; }
            var sb = new System.Text.StringBuilder("[transp]"); foreach (var kv in cnt) sb.Append($" | {kv.Key} x{kv.Value}");
            Debug.Log(sb.ToString());
        }
        else if (cmd.StartsWith("t:"))   // toggle transparent renderers whose object name contains the text ("P" = all particles)
        {
            string q = cmd.Substring(2);
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (r is ParticleSystemRenderer ? q == "P" || r.name.Contains(q) : (r.sharedMaterial && r.sharedMaterial.renderQueue >= 2500 && r.name.Contains(q))) r.enabled = !r.enabled;
        }
        else if (cmd.StartsWith("root:")) { foreach (var t in FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None)) if (t.name == cmd.Substring(5) && t.parent == null) t.gameObject.SetActive(!t.gameObject.activeSelf); }
        Debug.Log("[perf] " + cmd);
    }

    static void Snap(Car c) { c.prevPos = c.rpos = c.pos; c.prevHeading = c.rheading = c.heading; }

    void StartRace()
    {
        Time.timeScale = 1f;
        dbgPlayerWall = dbgAiWall = dbgBumps = 0; dbgAiMaxOff = dbgPlayerMaxOff = 0f;
        phase = Phase.Race; phaseT = 0f; transition = 1f;
        raceTime = -3f; lastCountdown = -1; lastLap = 0; finishT = 0f;
        score = 0f; driftCharge = 0f; wasDrifting = false;
        shake = 0f; fovKick = 0f; hitStop = 0f; popupT = 0f; crashCool = 0f;
        newBestLap = newBestTotal = newBestScore = false;
        foreach (var c in cars) { ResetCar(c); Snap(c); }
        fx.ClearTrails();
        snd.Begin();
        snd.SetPaused(false);
        UpdateOrder();
    }

    void SetPaused(bool p)
    {
        phase = p ? Phase.Paused : Phase.Race;
        phaseT = 0f; transition = .35f;
        snd.SetPaused(p);
        snd.Play(RacerSfx.Click);
    }

    void EnterResults()
    {
        phase = Phase.Results; phaseT = 0f; transition = 1f;
        UpdateOrder();
        score += PRIZE[Mathf.Clamp(place - 1, 0, PRIZE.Length - 1)];
        float total = player.finishTime;
        newBestTotal = bestTotal <= 0f || total < bestTotal;
        if (newBestTotal) { bestTotal = total; PlayerPrefs.SetFloat(K_TOTAL, total); }
        newBestScore = score > bestScore;
        if (newBestScore) { bestScore = score; PlayerPrefs.SetFloat(K_SCORE, score); }
        PlayerPrefs.Save();
        snd.Play(RacerSfx.Finish);
        snd.Squeal(0f);
        fx.Trails(false);
    }

    void RunRace(float dt)
    {
        if (dbgHud && Time.frameCount % 30 == 0)
        {
            float off = Vector3.Dot(player.pos - pts[player.idx], nrm[player.idx]);
            Debug.Log($"[dbg] t {raceTime:F1} idx {player.idx}/{N} off {off:F2} spd {player.speed:F1} pos {player.pos} hdg {player.heading:F2} auto {qaAuto} hit {hitStop:F2} bumps {dbgBumps} pw {dbgPlayerWall} dt {dt:F3} fin {player.finished}");
        }
        if (resetReq) { resetReq = false; ResetOnTrack(player); }
        raceTime += dt;
        bool go = raceTime >= 0f;
        if (!go)
        {
            int n = Mathf.CeilToInt(-raceTime);
            if (n != lastCountdown) { lastCountdown = n; snd.Play(RacerSfx.Beep); }
        }
        else if (lastCountdown != 0) { lastCountdown = 0; snd.Play(RacerSfx.Go); }

        float steer = (Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.A) || ui.Held("left") ? -1f : 0f)
                    + (Input.GetKey(KeyCode.RightArrow) || Input.GetKey(KeyCode.D) || ui.Held("right") ? 1f : 0f);
        bool up = Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.W) || ui.Held("gas");
        bool down = Input.GetKey(KeyCode.DownArrow) || Input.GetKey(KeyCode.S) || ui.Held("brake");
        bool hand = Input.GetKey(KeyCode.Space) || ui.Held("drift");
        gasLoad = go ? (up ? 1f : .35f) : 0f;

        if (hitStop > 0f) hitStop -= dt;   // hit-stop: freeze the simulation for a few frames, visuals keep going
        else
        {
            foreach (var c in cars) c.impact = 0f;
            if (player.finished) Step(player, false, true, 0f, false, dt);
            else if (qaAuto && go) AIDrive(player, dt);   // ?auto: the player car drives itself (QA of laps, finish and restarts)
            else Step(player, go && up, go && down, steer, go && hand, dt);
            foreach (var c in cars)
                if (c.ai) { if (go && !c.finished) AIDrive(c, dt); else Step(c, false, c.finished, 0f, false, dt); }
            CarCollisions();
            foreach (var c in cars) Wall(c, 0f);   // a bump must not shove anyone through a barrier
            scrapeCool = Mathf.Max(0f, scrapeCool - dt);
            if (player.impact > 3f && crashCool <= 0f) Crash(player.impact);
            else if (player.impact > .2f && scrapeCool <= 0f)
            {
                scrapeCool = .18f;
                shake = Mathf.Min(.6f, shake + .05f);
                fx.Sparks(player.pos + player.hitN * 1.3f + Vector3.up * .3f, 3);
                snd.Play(RacerSfx.Crash, .3f);
            }
            CheckNearMiss(dt);
            foreach (var c in cars) c.boostT = Mathf.Max(0f, c.boostT - dt);
            DriveFx(dt, go, hand);
        }
        CheckLap();
        if (player.finished)
        {
            finishT += dt;
            if (finishT > 2.2f) EnterResults();
        }
    }

    void UpdateOrder()
    {
        order.Clear(); order.AddRange(cars);
        order.Sort(byPlace);
        place = order.IndexOf(player) + 1;
    }

    void ResetOnTrack(Car c)
    {
        c.pos = pts[c.idx]; c.vel = Vector3.zero; c.steer = 0f; c.boostT = 0f;
        c.heading = Mathf.Atan2(tan[c.idx].x, tan[c.idx].z);
        Snap(c);   // a teleport is not interpolated
    }

    void Crash(float impact)
    {
        float k = Mathf.Clamp01(impact / 14f);
        shake = Mathf.Min(.6f, shake + .15f + k * .35f);
        fx.Sparks(player.pos + player.hitN * 1.3f + Vector3.up * .5f, 6 + (int)(k * 14f));
        snd.Play(RacerSfx.Crash);
        if (impact > 8f) hitStop = .05f;
        crashCool = .25f;
    }

    void CheckNearMiss(float dt)
    {
        foreach (var c in cars)
        {
            if (!c.ai) continue;
            c.nmCool = Mathf.Max(0f, c.nmCool - dt);
            if (c.nmCool > 0f || player.finished || player.speed < 15f) continue;
            float dist = Vector3.Distance(c.pos, player.pos);
            float rel = (c.vel - player.vel).magnitude;
            if (dist > 2.6f && dist < 3.8f && rel > 12f)
            {
                c.nmCool = 1.2f;
                int bonus = 100 + Mathf.RoundToInt(rel * 4f);
                score += bonus;
                Popup("NEAR MISS +" + bonus, cCyan);
                snd.Play(RacerSfx.Whoosh);
                fovKick += 5f;
                shake = Mathf.Min(.6f, shake + .08f);
            }
        }
    }

    /// Drift detection, tyre smoke and squeal, and the drift boost released when the handbrake lets go.
    void DriveFx(float dt, bool go, bool hand)
    {
        var right = new Vector3(Mathf.Cos(player.heading), 0, -Mathf.Sin(player.heading));
        float lat = Vector3.Dot(player.vel, right);
        bool drift = go && hand && !player.finished && player.speed > 12f && Mathf.Abs(lat) > 3f;
        if (drift)
        {
            driftCharge += dt;
            score += Mathf.Abs(lat) * dt * 12f;
            for (int s = -1; s <= 1; s += 2)
                if (Random.value < .7f)
                    fx.Smoke(player.t.TransformPoint(new Vector3(.95f * s, .1f, -1.35f)), player.vel * .25f, .6f + Mathf.Min(1f, Mathf.Abs(lat) / 10f));
            fx.Trails(true);
        }
        else
        {
            fx.Trails(false);
            if (wasDrifting && driftCharge > .8f) Boost();
            driftCharge = 0f;
        }
        wasDrifting = drift;
        snd.Squeal(drift ? Mathf.Abs(lat) / 8f : 0f);
    }

    void Boost()
    {
        player.boostT = Mathf.Min(1.6f, .6f + driftCharge * .35f);
        player.vel += new Vector3(Mathf.Sin(player.heading), 0, Mathf.Cos(player.heading)) * 3f;
        int bonus = Mathf.RoundToInt(driftCharge * 150f);
        score += bonus;
        Popup("DRIFT BOOST +" + bonus, cGold);
        snd.Play(RacerSfx.Boost);
        fovKick += 6f;
        shake = Mathf.Min(.6f, shake + .12f);
    }

    void CheckLap()
    {
        if (player.lap == lastLap) return;
        lastLap = player.lap;
        if (player.lap < 2) return;
        float lt = player.lastLap;
        bool isBest = bestLap <= 0f || lt < bestLap;
        if (isBest)
        {
            bestLap = lt; newBestLap = true;
            PlayerPrefs.SetFloat(K_LAP, lt); PlayerPrefs.Save();
        }
        snd.Play(RacerSfx.Lap);
        if (!player.finished)
            Popup("LAP " + (player.lap - 1) + "  " + Fmt(lt) + (isBest ? "  NEW BEST" : ""), isBest ? cGold : Color.white);
    }

    void Popup(string text, Color c)
    {
        popup = text; popupCol = c; popupT = 1.8f;
    }

    void LoadBest()
    {
        bestLap = PlayerPrefs.GetFloat(K_LAP, 0f);
        bestTotal = PlayerPrefs.GetFloat(K_TOTAL, 0f);
        bestScore = PlayerPrefs.GetFloat(K_SCORE, 0f);
    }

    // ---------- per-frame visuals (cars, camera, sky, sound) ----------
    void Visuals(float dt, float simDt)
    {
        foreach (var c in cars)
        {
            c.t.position = c.rpos;
            c.t.rotation = Quaternion.Euler(0, c.rheading * Mathf.Rad2Deg, 0);
            foreach (var (pivot, wheel, front) in c.wheels)
            {
                wheel.Rotate(Vector3.right, c.speed * simDt / c.wheelR * Mathf.Rad2Deg, Space.Self);
                if (front) pivot.localRotation = Quaternion.Euler(0, c.steer * 1.2f * Mathf.Rad2Deg, 0);
            }
            if (c.tails != null) foreach (var tr in c.tails) tr.sharedMaterial = c.braking ? RacerModels.TailOn : RacerModels.TailOff;
            if (c.spray)
            {
                // LOD by distance to the camera: full spray close up, fading out by 90 m; rooster tails only within 35 m
                float cd2 = (c.rpos - cam.transform.position).magnitude, lod = Mathf.Clamp01((90f - cd2) / 50f);
                var em = c.spray.emission; float v = Mathf.Abs(c.speed); em.rateOverTime = v > 4f ? v * 16f * lod : 0f;
                var st = c.spray.transform;
                for (int k = 0; k < st.childCount; k++) { var rp = st.GetChild(k).GetComponent<ParticleSystem>(); if (rp) { var re = rp.emission; re.rateOverTime = v > 12f && cd2 < 35f ? (v - 12f) * 9f : 0f; } }
            }
        }

        bool racing = phase == Phase.Race;
        float sr = Mathf.Clamp01(Mathf.Abs(player.speed) / 52f);
        float g5 = sr * 5f;
        gear = Mathf.Min(4, (int)g5);
        rpm = .25f + .75f * (g5 - gear);                 // sawtooth: each gear revs up, then drops on the shift
        snd.Engine(rpm, gasLoad, racing);

        UpdateCamera(dt, sr);
        float intensity = racing && shotMode == 0 && camMode == 0 ? Mathf.Clamp01((sr - .7f) / .3f) : 0f;   // streaks only in the chase view
        fx.Update(cam.transform, intensity, sr, dt);
        UpdateStartLights();
        sunLight.transform.position = player.pos;
    }

    /// Gantry lights: one more red each countdown second, all green on GO, then dark.
    void UpdateStartLights()
    {
        if (gantryLights == null) return;
        int lit = 0; Material on = lightRed;
        if (phase == Phase.Race || phase == Phase.Paused)
        {
            if (raceTime < 0f) lit = Mathf.Clamp(Mathf.RoundToInt(5f * (3f + raceTime) / 3f) + 1, 1, 5);
            else if (raceTime < 1.2f) { lit = 5; on = lightGreen; }
        }
        for (int k = 0; k < gantryLights.Length; k++) gantryLights[k].sharedMaterial = k < lit ? on : lightOff;
    }

    void UpdateCamera(float dt, float sr)
    {
        Vector3 pos, look;
        float lerp = 1f - Mathf.Exp(-dt * 6f);
        if (phase == Phase.Title)
        {
            // slow sweep around the front of the player's car (the rivals sit behind it)
            float a = player.rheading + Mathf.Deg2Rad * (35f + Mathf.Sin(Time.time * .25f) * 28f);
            look = player.rpos + Vector3.up * .8f;
            pos = player.rpos + new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a)) * 8.5f + Vector3.up * (1.5f + Mathf.Sin(Time.time * .4f) * .3f);
            lerp = 1f;
        }
        else
        {
            var f = new Vector3(Mathf.Sin(player.rheading), 0, Mathf.Cos(player.rheading));
            var rt = new Vector3(f.z, 0, -f.x);
            if (shotMode == 2 || shotMode == 5 || shotMode == 6)
            {
                // shoot from whichever side keeps the camera clear of the other cars
                float Clear(Vector3 p) { float m = 1e9f; foreach (var c in cars) if (c != player) m = Mathf.Min(m, (c.pos - p).sqrMagnitude, (c.pos - Vector3.Lerp(p, player.rpos, .5f)).sqrMagnitude); return m; }
                if (Clear(player.rpos - rt * 5f) > Clear(player.rpos + rt * 5f)) rt = -rt;
            }
            if (shotMode == 1) { pos = player.rpos - f * 5.5f + Vector3.up * 1.25f; look = player.rpos + f * 25f + Vector3.up; lerp = 1f; }
            else if (shotMode == 2) { pos = player.rpos - f * 3.6f + rt * 2.6f + Vector3.up * .6f; look = player.rpos + f * .6f + Vector3.up * .55f; lerp = 1f; }
            else if (shotMode == 3) { pos = player.rpos - f * 5.2f + Vector3.up * .9f; look = player.rpos + f * 4f + Vector3.up * .9f; lerp = 1f; }
            else if (shotMode == 4)
            {
                // aerial from the harbour side (east, +x), so the marina sits under the camera and the city beyond
                float sw = Mathf.Sign(Vector3.Dot(rt, Vector3.right)); if (sw == 0f) sw = 1f;
                pos = player.rpos - f * 30f + rt * sw * 45f + Vector3.up * 70f; look = player.rpos + f * 35f - rt * sw * 10f; lerp = 1f;
            }
            else if (shotMode == 5) { pos = player.rpos + f * 5.2f + rt * 3.3f + Vector3.up * 1.15f; look = player.rpos + Vector3.up * .45f; lerp = 1f; }   // 3/4 front, studio check
            else if (shotMode == 6) { pos = player.rpos + rt * 5.6f - f * .3f + Vector3.up * .8f; look = player.rpos + Vector3.up * .45f; lerp = 1f; }              // profile
            else if (camMode == 0) { pos = player.rpos - f * 6.8f + Vector3.up * 1.9f; look = player.rpos + f * 9f + Vector3.up * .9f; }
            else if (camMode == 1) { pos = player.rpos + f * .3f + Vector3.up * 1.25f; look = player.rpos + f * 20f + Vector3.up; lerp = 1f; }
            else { pos = player.rpos + new Vector3(0, 45, -1); look = player.rpos; lerp = 1f; }
        }
        // smooth the camera's offset from the car, not its world position: a world-space lag grows with speed and
        // left the car a speck down the road at top speed
        if (!camInit) { camOff = pos - player.rpos; camInit = true; }
        camOff = Vector3.Lerp(camOff, pos - player.rpos, lerp);
        camBase = player.rpos + camOff;

        // shake = impacts (decaying) plus a rumble that grows with speed
        float amp = shake + sr * sr * .008f;
        float tt = Time.time * 24f;
        var off = new Vector3(Mathf.PerlinNoise(tt, .5f) - .5f, Mathf.PerlinNoise(tt, 9.5f) - .5f, Mathf.PerlinNoise(tt + 40f, 4.5f) - .5f) * (2f * amp);
        cam.transform.position = camBase + off;
        cam.transform.LookAt(look);
        cam.nearClipPlane = camMode == 1 && shotMode == 0 ? .5f : 1f;   // chase/studio views: a 1 m near plane doubles depth precision on the far walls
        shake = Mathf.Max(0f, shake - dt * 1.6f);

        // FOV kick: widens with speed, a little more while boosting, plus event kicks that decay
        float targetFov = FOV_BASE + sr * 14f + (player.boostT > 0f ? 5f : 0f) + fovKick;
        cam.fieldOfView = Mathf.Lerp(cam.fieldOfView, targetFov, 1f - Mathf.Exp(-dt * 4f));
        fovKick *= Mathf.Exp(-dt * 6f);
    }

    // ---------- UI ----------
    static string Fmt(float t) => float.IsInfinity(t) || t <= 0f ? "--" : $"{Mathf.FloorToInt(t / 60f)}:{(t % 60f):00.00}";

    static readonly string[] Tags = { "YOU", "NOVA", "VOLT", "RUSH" };
    string CarTag(Car c) => Tags[Mathf.Clamp(cars.IndexOf(c), 0, Tags.Length - 1)];
    float Progress(Car c) => c.lap * N * spacing + c.idx * spacing;

    static void Panel(Rect r, float a)
    {
        var old = GUI.color;
        GUI.color = new Color(.02f, .03f, .05f, a);
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = old;
    }

    static void Accent(Rect r, Color c)
    {
        var old = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = old;
    }

    void OnGUI()
    {
        float w = Screen.width, h = Screen.height, m = h * .03f;
        var oldCol = GUI.color;

        switch (phase)
        {
            case Phase.Title:
                DrawTitle(w, h);
                break;
            case Phase.Race:
            case Phase.Paused:
                if (!noHud) DrawHud(w, h, m);
                break;
            case Phase.Results:
                DrawResults(w, h);
                break;
        }
        if (phase == Phase.Paused) DrawPause(w, h);
        if (phase != Phase.Results)
        {
            GUI.color = oldCol;
            ui.Draw();
        }
        GUI.color = oldCol;
        if (transition > .001f) G.Dim(transition * .85f);   // fade between states
        GUI.color = oldCol;
    }

    void DrawHud(float w, float h, float m)
    {
        float fade = 1f - transition * .6f;
        GUI.color = new Color(1, 1, 1, fade);
        int lapShown = Mathf.Clamp(player.lap, 1, LAPS);

        // Broadcast-style HUD: a timing tower top-left, lap and time top-centre, speed and gear bottom-centre.
        // Thin dark glass rows and one ember accent (the player's colour); no boxed panels.
        var ember = new Color(1f, .42f, .16f);
        var tl = new Rect(m, m, h * .25f, h * .2f);
        float rowH = h * .042f, rowW = h * .25f;
        G.Text(new Rect(m, m - h * .002f, rowW, rowH * .8f), $"LAP {lapShown} / {LAPS}", .022f, TextAnchor.MiddleLeft, new Color(1, 1, 1, .75f * fade));
        for (int k = 0; k < order.Count; k++)
        {
            var c = order[k]; bool me = c == player;
            var row = new Rect(m, m + rowH * .9f + k * (rowH + h * .004f), rowW, rowH);
            Panel(row, me ? .62f : .42f);
            Accent(new Rect(row.x, row.y, h * .004f, row.height), me ? ember : new Color(1, 1, 1, .18f));
            G.Text(new Rect(row.x + h * .014f, row.y, h * .04f, row.height), (k + 1).ToString(), .024f, TextAnchor.MiddleLeft, me ? ember : Color.white);
            Accent(new Rect(row.x + h * .055f, row.y + row.height * .3f, h * .005f, row.height * .4f), c.color);
            G.Text(new Rect(row.x + h * .07f, row.y, h * .12f, row.height), CarTag(c), .022f, TextAnchor.MiddleLeft, me ? Color.white : new Color(1, 1, 1, .8f));
            if (k > 0)
            {
                float gap = Mathf.Max(0f, (Progress(order[0]) - Progress(c)) / Mathf.Max(20f, Mathf.Abs(order[0].speed)));
                G.Text(new Rect(row.x, row.y, row.width - h * .012f, row.height), $"+{gap:0.0}", .019f, TextAnchor.MiddleRight, new Color(1, 1, 1, .6f));
            }
            else G.Text(new Rect(row.x, row.y, row.width - h * .012f, row.height), "LEADER", .016f, TextAnchor.MiddleRight, new Color(1, 1, 1, .45f));
        }

        // top-centre: current lap time, best lap under it
        G.Text(new Rect(0, m * .6f, w, h * .055f), Fmt(Mathf.Max(0f, raceTime - player.lapStart)), .044f, TextAnchor.MiddleCenter);
        G.Text(new Rect(0, m * .6f + h * .05f, w, h * .03f), $"BEST  {Fmt(bestLap)}", .018f, TextAnchor.MiddleCenter, new Color(1, 1, 1, .55f));

        // bottom-centre: speed, gear, rev bar, boost
        float kmh = Mathf.Abs(player.speed) * 3.6f;
        float cx = w * .5f, by = h - m - h * .13f;
        G.Text(new Rect(cx - h * .2f, by, h * .4f, h * .09f), $"{Mathf.RoundToInt(kmh)}", .08f, TextAnchor.MiddleCenter);
        G.Text(new Rect(cx - h * .2f, by + h * .075f, h * .4f, h * .03f), "KM/H", .016f, TextAnchor.MiddleCenter, new Color(1, 1, 1, .55f));
        G.Text(new Rect(cx + h * .1f, by + h * .012f, h * .08f, h * .06f), (gear + 1).ToString(), .04f, TextAnchor.MiddleCenter, ember);
        G.Text(new Rect(cx + h * .1f, by + h * .062f, h * .08f, h * .02f), "GEAR", .013f, TextAnchor.MiddleCenter, new Color(1, 1, 1, .5f));
        var rb = new Rect(cx - h * .16f, by + h * .108f, h * .32f, h * .006f);
        Panel(rb, .45f);
        Accent(new Rect(rb.x, rb.y, rb.width * Mathf.Clamp01(rpm), rb.height), Color.Lerp(Color.white, ember, Mathf.InverseLerp(.6f, .95f, rpm)));

        // bottom-right: score
        G.Text(new Rect(w - m - h * .3f, h - m - h * .05f, h * .3f, h * .04f), $"SCORE  {(int)score}", .02f, TextAnchor.MiddleRight, new Color(1, 1, 1, .7f));

        if (dbg)
        {
            G.Text(new Rect(0, h * .31f, w, h * .04f), $"{1f / smoothDt:0} fps  {smoothDt * 1000f:0.0} ms | render scale {(Look.Pipeline ? Look.Pipeline.renderScale : 1f):0.00} | {Screen.width}x{Screen.height} | {SystemInfo.graphicsDeviceName} | {(Browser.IsSafari ? "Safari" : "other")} | heap {System.GC.GetTotalMemory(false) / 1048576} MB", .018f, TextAnchor.MiddleCenter, Color.yellow);
            G.Text(new Rect(0, h * .35f, w, h * .04f), $"draws {recDraw.LastValue} | batches {recBatches.LastValue} | setpass {recSetPass.LastValue} | tris {recTris.LastValue / 1000}k | GC alloc/frame {recGcAlloc.LastValue / 1024} KB", .018f, TextAnchor.MiddleCenter, Color.yellow);
            float po = Vector3.Dot(player.pos - pts[player.idx], nrm[player.idx]);
            G.Text(new Rect(0, h * .27f, w, h * .04f), $"QA off {po:0.0} (lim {WALL_IN - CAR_HW:0.0}) lap {player.lap} cp {player.nextCp} | player wall frames {dbgPlayerWall} max {dbgPlayerMaxOff:0.0} | AI wall frames {dbgAiWall} max {dbgAiMaxOff:0.0} | car bumps {dbgBumps} | {RacerModels.Info} {RacerWorld.Info}", .018f, TextAnchor.MiddleCenter, Color.yellow);
        }

        // popups, countdown and hints
        if (popupT > 0f)
        {
            float a = Mathf.Clamp01(popupT / .4f);
            G.Text(new Rect(0, h * .2f, w, h * .06f), popup, .04f, TextAnchor.MiddleCenter, new Color(popupCol.r, popupCol.g, popupCol.b, a));
        }
        if (raceTime < 0f)
            G.Text(new Rect(0, h * .06f, w, h * .2f), Mathf.CeilToInt(-raceTime).ToString(), .16f, TextAnchor.MiddleCenter, cGold);
        else if (raceTime < .9f)
            G.Text(new Rect(0, h * .06f, w, h * .2f), "GO!", .16f, TextAnchor.MiddleCenter, cCyan);
        if (!TouchUI.Enabled)
        {
            float hint = Mathf.Clamp01(1f - (raceTime - 14f) / 6f);
            if (hint > 0f)
                G.Text(new Rect(0, h - m - h * .185f, w, h * .04f), "W/S gas-brake · A/D steer · Space drift (release for boost) · C camera · M mute · Esc pause", .022f, TextAnchor.MiddleCenter, new Color(1, 1, 1, hint));
        }

        // minimap
        float size = h * .24f, mx = m, my = TouchUI.Enabled ? tl.yMax + m : h - size - m - h * .03f;
        float scale = (size - 20) / Mathf.Max(mapMax.x - mapMin.x, mapMax.y - mapMin.y);
        Vector2 M(Vector3 p) => new Vector2(mx + 10 + (p.x - mapMin.x) * scale, my + size - 10 - (p.z - mapMin.y) * scale);
        // The track outline is baked into one texture once: drawing it as 150 dots cost 150 draw calls a frame, which
        // ANGLE/Metal in Chrome turns into tens of milliseconds.
        GUI.color = new Color(.85f, .85f, .95f, .7f * fade);
        GUI.DrawTexture(new Rect(mx + 10, my + 10, size - 20, size - 20), MapTexture());
        foreach (var c in cars)
        {
            GUI.color = c.color;
            var q = M(c.pos); float s = c == player ? 10 : 8;
            GUI.DrawTexture(new Rect(q.x - s / 2, q.y - s / 2, s, s), Texture2D.whiteTexture);
        }
        GUI.color = new Color(1, 1, 1, fade);
    }

    Texture2D mapTex;
    /// Track outline rendered once into a texture (same mapping as the HUD's M(): x right, z up, uniform scale).
    Texture2D MapTexture()
    {
        if (mapTex) return mapTex;
        const int R = 256;
        mapTex = new Texture2D(R, R, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        var px = new Color32[R * R];
        float span = Mathf.Max(mapMax.x - mapMin.x, mapMax.y - mapMin.y), k = (R - 1) / span;
        for (int i = 0; i < N; i++)
        {
            Vector3 a = pts[i], b = pts[(i + 1) % N];
            for (int st = 0; st <= 4; st++)
            {
                var p = Vector3.Lerp(a, b, st / 4f);
                int cx = Mathf.RoundToInt((p.x - mapMin.x) * k), cy = Mathf.RoundToInt((p.z - mapMin.y) * k);
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (x >= 0 && y >= 0 && x < R && y < R) px[y * R + x] = new Color32(255, 255, 255, 255);
                }
            }
        }
        mapTex.SetPixels32(px); mapTex.Apply(false, true);
        return mapTex;
    }

    void DrawTitle(float w, float h)
    {
        if (showCredits) { DrawCredits(w, h); return; }
        G.Dim(.28f);
        G.Text(new Rect(0, h * .14f, w, h * .16f), "APEX LINE", .13f, TextAnchor.MiddleCenter, cGold);
        G.Text(new Rect(0, h * .31f, w, h * .05f), "3 LAPS · 3 RIVALS · DRIFT FOR BOOST", .028f, TextAnchor.MiddleCenter, cCyan);
        float pulse = .6f + .4f * Mathf.Sin(Time.unscaledTime * 3.2f);
        G.Text(new Rect(0, h * .66f, w, h * .06f), TouchUI.Enabled ? "TAP TO START" : "PRESS ENTER OR SPACE TO START", .036f, TextAnchor.MiddleCenter, new Color(1, 1, 1, pulse));
        G.Text(new Rect(0, h * .76f, w, h * .05f), $"BEST LAP {Fmt(bestLap)}   ·   BEST TIME {Fmt(bestTotal)}   ·   BEST SCORE {(int)bestScore}", .026f, TextAnchor.MiddleCenter);
        G.Text(new Rect(0, h * .9f, w, h * .05f), TouchUI.Enabled ? "Right-hand buttons drive · II pauses · SND mutes" : "W/S gas-brake · A/D steer · Space drift · C camera · M mute · Esc pause", .022f, TextAnchor.MiddleCenter, new Color(1, 1, 1, .7f));
        var cr = CreditsRect(w, h);
        G.Text(cr, "Credits", .02f, TextAnchor.MiddleCenter, new Color(1, 1, 1, .5f));
        if (Event.current.type == EventType.MouseUp && cr.Contains(Event.current.mousePosition)) { showCredits = true; Event.current.Use(); }
    }

    static Rect CreditsRect(float w, float h) => new Rect(w - h * .16f, h - h * .06f, h * .14f, h * .04f);

    void DrawCredits(float w, float h)
    {
        G.Dim(.8f);
        G.Text(new Rect(0, h * .2f, w, h * .08f), "CREDITS", .06f, TextAnchor.MiddleCenter, cGold);
        G.Text(new Rect(0, h * .32f, w, h * .05f), "Cars, city, lights and rain: modelled in code for this game", .03f, TextAnchor.MiddleCenter);
        G.Text(new Rect(0, h * .39f, w, h * .05f), "Asphalt, concrete, barrier and tyre textures: Poly Haven, CC0", .03f, TextAnchor.MiddleCenter);
        G.Text(new Rect(0, h * .46f, w, h * .05f), "Music, sound effects, code and design: made for this game", .03f, TextAnchor.MiddleCenter);
        G.Text(new Rect(0, h * .6f, w, h * .05f), TouchUI.Enabled ? "Tap to close" : "Press Enter or Esc to close", .028f, TextAnchor.MiddleCenter, new Color(1, 1, 1, .7f));
        if (Event.current.type == EventType.MouseUp) { showCredits = false; Event.current.Use(); }
    }

    /// True when the pointer (mouse or first touch) is over the Credits button, so tapping it does not start the race.
    bool OverCredits()
    {
        Vector2 p = Input.touchCount > 0 ? Input.GetTouch(0).position : (Vector2)Input.mousePosition;
        var r = CreditsRect(Screen.width, Screen.height);
        return r.Contains(new Vector2(p.x, Screen.height - p.y));
    }

    void DrawPause(float w, float h)
    {
        G.Dim(.5f);
        G.Text(new Rect(0, h * .36f, w, h * .1f), "PAUSED", .09f, TextAnchor.MiddleCenter, cGold);
        G.Text(new Rect(0, h * .48f, w, h * .05f), TouchUI.Enabled ? "Tap II to resume" : "Esc or P to resume · R to restart", .03f, TextAnchor.MiddleCenter);
    }

    void DrawResults(float w, float h)
    {
        G.Dim(.6f);
        float pulse = .6f + .4f * Mathf.Sin(Time.unscaledTime * 3.2f);
        G.Text(new Rect(0, h * .14f, w, h * .05f), "RACE COMPLETE", .03f, TextAnchor.MiddleCenter, cCyan);
        G.Text(new Rect(0, h * .19f, w, h * .16f), "P" + place, .13f, TextAnchor.MiddleCenter, place == 1 ? cGold : Color.white);
        G.Text(new Rect(0, h * .37f, w, h * .06f), "TIME " + Fmt(player.finishTime) + (newBestTotal ? "   NEW BEST" : ""), .042f, TextAnchor.MiddleCenter);
        G.Text(new Rect(0, h * .46f, w, h * .05f), "BEST LAP " + Fmt(bestLap) + (newBestLap ? "   NEW BEST" : ""), .03f, TextAnchor.MiddleCenter, cGold);
        G.Text(new Rect(0, h * .53f, w, h * .05f), $"SCORE {(int)score}" + (newBestScore ? "   NEW BEST" : "") + $"   ·   BEST {(int)bestScore}", .03f, TextAnchor.MiddleCenter);
        if (phaseT > .8f)
            G.Text(new Rect(0, h * .68f, w, h * .05f), TouchUI.Enabled ? "Tap to race again" : "Enter to race again", .032f, TextAnchor.MiddleCenter, new Color(1, 1, 1, pulse));
    }
}
