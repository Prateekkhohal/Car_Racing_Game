using System.Collections.Generic;
using UnityEngine;

/// Speed Racer: 3 laps against three rivals on a procedural spline circuit at sunset over an alpine forest.
/// Arcade handling (throttle curve, speed-sensitive steering, grip, handbrake drift with a drift boost, grass drag),
/// wall and car collisions with hit-stop and camera shake, near-miss bonuses, checkpoint lap timing with best lap,
/// time and score saved to PlayerPrefs, and a title / countdown / pause / results flow. See DESIGN.md.
public class SpeedRacerGame : MonoBehaviour
{
    const int N = 600, LAPS = 3, CPS = 8;
    const float HALF = 7.5f, FOV_BASE = 62f;
    const string K_LAP = "SpeedRacer.BestLap", K_TOTAL = "SpeedRacer.BestTotal", K_SCORE = "SpeedRacer.BestScore";

    // Palette (mirrored in DESIGN.md)
    const string C_SKY = "2b1d52", C_HORIZON = "f2785c", C_SUN = "ffb07a", C_GRASS = "1d4a4f", C_ROAD = "2e2a45",
        C_KERB_RED = "ff3d7f", C_KERB_WHITE = "f5efe6", C_GOLD = "ffd166", C_CYAN = "4cc9f0", C_PINK = "ff3d7f",
        C_TAIL = "7a1a2e", C_TAIL_ON = "ff3d5a", C_MOUNT_A = "3d2b66", C_MOUNT_B = "2a1f4f", C_GLASS = "1e2a4a", C_DARK = "1b1530";

    class Car
    {
        public Transform t;
        public readonly List<(Transform pivot, Transform wheel, bool front)> wheels = new List<(Transform, Transform, bool)>();
        public Renderer tailL, tailR;
        public Vector3 pos, vel;
        public float heading, steer, speed, skill, lapStart, best = float.PositiveInfinity, lastLap, finishTime;
        public float impact, nmCool, boostT;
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
    float spacing = 1.7f;   // metres between samples, set in BuildTrack
    readonly List<Car> cars = new List<Car>();
    readonly List<Car> order = new List<Car>();
    Car player;
    Camera cam;
    Light sunLight;
    Transform sunDisk;
    RacerAudio snd;
    RacerFx fx;
    Vector3 sunDir = new Vector3(.45f, .22f, 1f).normalized;
    Color cTailOn, cTailOff, cGold, cCyan, cPink;
    Vector2 mapMin, mapMax;

    readonly TouchUI ui = new TouchUI()
        .Button("left", "<", .09f, .80f, .095f).Button("right", ">", .25f, .80f, .095f)
        .Button("gas", "GAS", .89f, .76f, .11f).Button("brake", "BRAKE", .72f, .84f, .08f)
        .Button("drift", "DRIFT", .76f, .58f, .06f).Button("cam", "CAM", .5f, .12f, .05f)
        .Button("pause", "II", .95f, .09f, .04f).Button("mute", "SND", .86f, .09f, .04f);

    Phase phase = Phase.Title;
    float phaseT, transition = 1f;
    float raceTime = -3f, finishT, shake, fovKick, hitStop, crashCool, popupT, score, driftCharge;
    float bestLap, bestTotal, bestScore;          // saved values, 0 = none yet
    float rpm, gasLoad;
    int gear, lastCountdown = -1, lastLap, place = 1, camMode;
    bool wasDrifting, camInit, newBestLap, newBestTotal, newBestScore;
    string popup = "";
    Color popupCol = Color.white;
    Vector3 camBase;

    void Start()
    {
        Time.timeScale = 1f;
        RenderSettings.fog = true; RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = G.Hex(C_HORIZON); RenderSettings.fogStartDistance = 160; RenderSettings.fogEndDistance = 520;
        sunLight = Meshes.Sun(new Vector3(38, -35, 0), 1.2f);
        sunLight.color = G.Hex("ffd6b0");
        RenderSettings.ambientSkyColor = G.Hex("8f7ab8");
        RenderSettings.ambientEquatorColor = G.Hex("c98aa0");
        RenderSettings.ambientGroundColor = G.Hex("3a2e4a");
        QualitySettings.shadowDistance = Application.isMobilePlatform ? 40f : 80f;
        cTailOn = G.Hex(C_TAIL_ON); cTailOff = G.Hex(C_TAIL); cGold = G.Hex(C_GOLD); cCyan = G.Hex(C_CYAN); cPink = G.Hex(C_PINK);
        LoadBest();

        BuildTrack();
        G.Prim(PrimitiveType.Plane, new Vector3(-13, -.01f, 200), Vector3.one * 70, G.Hex(C_GRASS), null, false).name = "Grass";
        BuildScenery();
        BuildMountains();
        sunDisk = G.SpriteObj("SunDisk", G.Circle(), Vector2.zero, new Vector2(80, 80), G.Hex(C_SUN), null, -10).transform;

        foreach (var other in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(other.gameObject);
        foreach (var al in FindObjectsByType<AudioListener>(FindObjectsSortMode.None)) Destroy(al);
        cam = new GameObject("Camera").AddComponent<Camera>();
        cam.gameObject.AddComponent<AudioListener>();
        cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = G.Hex(C_SKY);
        cam.farClipPlane = 900; cam.nearClipPlane = .3f; cam.fieldOfView = FOV_BASE;

        player = NewCar(cGold, 0, false);
        cars.Add(player);
        cars.Add(NewCar(cCyan, 1, true));
        cars.Add(NewCar(G.Hex("b388ff"), 2, true));
        cars.Add(NewCar(G.Hex("06d6a0"), 3, true));
        fx = new RacerFx(transform);
        fx.AttachTrails(player.t);
        snd = new RacerAudio(transform);
        UpdateOrder();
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

        Ribbon("Road", -HALF, HALF, .02f, G.Hex(C_ROAD), _ => true);
        foreach (int side in new[] { -1, 1 })
        {
            Ribbon("KerbRed", side * HALF, side * (HALF + 1.2f), .03f, G.Hex(C_KERB_RED), i => (i / 3) % 2 == 0);
            Ribbon("KerbWhite", side * HALF, side * (HALF + 1.2f), .03f, G.Hex(C_KERB_WHITE), i => (i / 3) % 2 == 1);
        }

        var deco = new GameObject("TrackDeco");
        for (int i = 0; i < N; i += 6)
        {
            var d = G.Prim(PrimitiveType.Quad, pts[i] + Vector3.up * .04f, new Vector3(.3f, 2.5f, 1), G.Hex("c9c3d6"), deco.transform, false);
            d.transform.rotation = Quaternion.Euler(90, Mathf.Atan2(tan[i].x, tan[i].z) * Mathf.Rad2Deg, 0);
        }
        for (int i = 0; i < N; i += 2)
            foreach (int side in new[] { -1, 1 })
                G.Prim(PrimitiveType.Cylinder, pts[i] + nrm[i] * side * (HALF + 4) + Vector3.up * .4f, new Vector3(1.2f, .4f, 1.2f), G.Hex(C_DARK), deco.transform, false);
        StaticBatchingUtility.Combine(deco);

        // chequered start/finish line
        var tex = new Texture2D(16, 2) { filterMode = FilterMode.Point };
        for (int x = 0; x < 16; x++) for (int y = 0; y < 2; y++) tex.SetPixel(x, y, (x + y) % 2 == 0 ? Color.white : new Color(.07f, .07f, .07f));
        tex.Apply();
        var line = G.Prim(PrimitiveType.Quad, pts[0] + Vector3.up * .05f, new Vector3(HALF * 2, 2, 1), Color.white, null, false);
        line.transform.rotation = Quaternion.Euler(90, Mathf.Atan2(tan[0].x, tan[0].z) * Mathf.Rad2Deg, 0);
        line.GetComponent<Renderer>().material = new Material(G.Mat(Color.white)) { mainTexture = tex };
    }

    void Ribbon(string name, float inner, float outer, float y, Color c, System.Func<int, bool> include)
    {
        var v = new List<Vector3>(); var tri = new List<int>();
        for (int i = 0; i < N; i++)
        {
            if (!include(i)) continue;
            int j = (i + 1) % N, b = v.Count;
            v.Add(pts[i] + nrm[i] * inner + Vector3.up * y); v.Add(pts[i] + nrm[i] * outer + Vector3.up * y);
            v.Add(pts[j] + nrm[j] * inner + Vector3.up * y); v.Add(pts[j] + nrm[j] * outer + Vector3.up * y);
            bool flip = outer < inner;   // keep every strip facing up whichever side of the centre line it is on
            if (!flip) tri.AddRange(new[] { b, b + 1, b + 2, b + 1, b + 3, b + 2 });
            else tri.AddRange(new[] { b, b + 2, b + 1, b + 1, b + 2, b + 3 });
        }
        var m = new Mesh { name = name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        m.SetVertices(v); m.SetTriangles(tri, 0); m.RecalculateNormals(); m.RecalculateBounds();
        var go = new GameObject(name);
        go.AddComponent<MeshFilter>().sharedMesh = m;
        go.AddComponent<MeshRenderer>().sharedMaterial = G.Mat(c);
    }

    void BuildScenery()
    {
        var forest = new GameObject("Forest");
        int placed = 0, guard = 0;
        while (placed < 240 && guard++ < 6000)
        {
            var p = new Vector3(Random.Range(-260f, 260f), 0, Random.Range(-160f, 470f));
            if (NearTrack(p, 20f)) continue;
            float s = 1.2f + Random.value * 1.4f;
            if (!RacerModels.Pine(p, s, forest.transform)) Meshes.Pine(p, s, forest.transform);   // procedural fallback
            placed++;
        }
        StaticBatchingUtility.Combine(forest);

        // rocks on the verges, just outside the tyre walls
        var rocks = new GameObject("Rocks");
        for (int i = 0; i < 60; i++)
        {
            int k = Random.Range(0, N);
            float side = Random.value < .5f ? -1f : 1f, h = .8f + Random.value * 1.6f;
            var p = pts[k] + nrm[k] * side * (HALF + 4f + Random.value * 6f);
            if (!RacerModels.Rock(p, h, rocks.transform))
                G.Prim(PrimitiveType.Sphere, p + Vector3.up * h * .3f, new Vector3(h, h * .7f, h), G.Hex("5b5673"), rocks.transform, false);
        }
        StaticBatchingUtility.Combine(rocks);
    }

    bool NearTrack(Vector3 p, float r)
    {
        foreach (var q in pts) if ((q - p).sqrMagnitude < r * r) return true;
        return false;
    }

    /// A ring of low-poly peaks on the horizon; fog softens them into a sunset silhouette.
    void BuildMountains()
    {
        var root = new GameObject("Mountains");
        for (int i = 0; i < 36; i++)
        {
            float a = i / 36f * Mathf.PI * 2f + Random.Range(-.05f, .05f);
            float r = Random.Range(430f, 490f);
            var p = new Vector3(-10 + Mathf.Cos(a) * r, 0, 150 + Mathf.Sin(a) * r);
            Meshes.ConeObj(p, Random.Range(55f, 90f), Random.Range(120f, 210f), G.Hex(i % 2 == 0 ? C_MOUNT_A : C_MOUNT_B), root.transform);
        }
        StaticBatchingUtility.Combine(root);
    }

    // ---------- cars ----------
    Car NewCar(Color color, int lane, bool ai)
    {
        var c = new Car { ai = ai, color = color, lane = lane, skill = ai ? .9f + Random.value * .12f : 1f };
        c.t = new GameObject(ai ? "AICar" : "PlayerCar").transform;
        var dark = G.Hex(C_DARK);
        bool modelled = RacerModels.Car(c.t, color) != null;
        if (!modelled)
        {
            // procedural fallback when the Sketchfab car is missing
            G.Prim(PrimitiveType.Cube, new Vector3(0, .55f, 0), new Vector3(1.9f, .5f, 4.2f), color, c.t, false);
            G.Prim(PrimitiveType.Cube, new Vector3(0, 1.0f, -.2f), new Vector3(1.5f, .45f, 1.9f), G.Hex(C_GLASS), c.t, false);
            G.Prim(PrimitiveType.Cube, new Vector3(0, 1.05f, -1.9f), new Vector3(2f, .08f, .5f), dark, c.t, false);
            foreach (var (x, z) in new[] { (-.95f, 1.35f), (.95f, 1.35f), (-.95f, -1.35f), (.95f, -1.35f) })
            {
                var pivot = new GameObject("WheelPivot").transform; pivot.SetParent(c.t, false); pivot.localPosition = new Vector3(x, .38f, z);
                var spin = new GameObject("Spin").transform; spin.SetParent(pivot, false);
                var w = G.Prim(PrimitiveType.Cylinder, Vector3.zero, new Vector3(.76f, .15f, .76f), dark, spin, false);
                w.transform.localRotation = Quaternion.Euler(0, 0, 90);
                c.wheels.Add((pivot, spin, z > 0));
            }
        }
        // brake lights sit on the rear face of the body: anchored to the model's real bounds, or the procedural body's rear
        Vector3 tailPos = new Vector3(.65f, .72f, -2.2f), tailSize = new Vector3(.4f, .18f, .05f);
        if (modelled)
        {
            var lb = RacerModels.LocalBounds(c.t);   // c.t is still at the origin, so these are model-space extents
            float hw = lb.extents.x;
            tailPos = new Vector3(hw * .6f, lb.min.y + lb.size.y * .4f, lb.min.z - .02f);
            tailSize = new Vector3(hw * .45f, lb.size.y * .08f, .05f);
        }
        c.tailL = G.Prim(PrimitiveType.Cube, new Vector3(-tailPos.x, tailPos.y, tailPos.z), tailSize, cTailOff, c.t, false).GetComponent<Renderer>();
        c.tailR = G.Prim(PrimitiveType.Cube, tailPos, tailSize, cTailOff, c.t, false).GetComponent<Renderer>();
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

        // tyre wall
        float off2 = Vector3.Dot(c.pos - pts[c.idx], nrm[c.idx]), lim = HALF + 3.2f;
        if (Mathf.Abs(off2) > lim)
        {
            c.pos += nrm[c.idx] * (Mathf.Sign(off2) * lim - off2);
            var n = nrm[c.idx] * Mathf.Sign(off2);
            float vn = Vector3.Dot(c.vel, n);
            if (vn > 0f) { c.impact = Mathf.Max(c.impact, vn); c.vel -= n * vn * 1.4f; }
            c.vel *= .85f;
        }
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

    void CarCollisions()
    {
        for (int i = 0; i < cars.Count; i++)
            for (int j = i + 1; j < cars.Count; j++)
            {
                Car a = cars[i], b = cars[j];
                var d = b.pos - a.pos; float dist = d.magnitude;
                if (dist < 2.6f && dist > 0f)
                {
                    d /= dist; float push = (2.6f - dist) / 2f;
                    a.pos -= d * push; b.pos += d * push;
                    float rel = Vector3.Dot(b.vel - a.vel, d);
                    if (rel < 0f)
                    {
                        a.vel += d * rel * .5f; b.vel -= d * rel * .5f;
                        a.impact = Mathf.Max(a.impact, -rel); b.impact = Mathf.Max(b.impact, -rel);
                    }
                }
            }
    }

    void AIDrive(Car c, float dt)
    {
        int look = Mathf.FloorToInt(8 + Mathf.Max(0, c.speed) * .35f);
        int ti = (c.idx + look) % N;
        var target = pts[ti] + nrm[ti] * Mathf.Sin(ti * .02f + c.skill * 10) * 2.5f;
        var to = target - c.pos;
        float diff = Mathf.DeltaAngle(c.heading * Mathf.Rad2Deg, Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg) * Mathf.Deg2Rad;
        // corner speed from curvature (v = sqrt(a / k)) over three look-aheads, so the hairpin, chicane and sweeper
        // each get their own speed and the AI brakes before them, whatever their radius
        float need = 52f;
        for (int w = 10; w <= 40; w += 15)
        {
            float ang = Mathf.Acos(Mathf.Clamp(Vector3.Dot(tan[(c.idx + w) % N], tan[c.idx]), -1f, 1f));
            float kappa = ang / (w * spacing);
            if (kappa > 1e-4f) need = Mathf.Min(need, Mathf.Sqrt(45f / kappa));
        }
        float targetSpeed = Mathf.Max(14f, need * c.skill);
        Step(c, c.speed < targetSpeed, c.speed > targetSpeed + 4, Mathf.Clamp(diff * 2.5f, -1, 1), false, dt);
    }

    // ---------- flow ----------
    void Update()
    {
        ui.Update();
        float dt = Mathf.Min(Time.deltaTime, 1f / 30f);
        phaseT += dt;
        transition = Mathf.Max(0f, transition - dt * 2.2f);
        popupT = Mathf.Max(0f, popupT - dt);
        crashCool = Mathf.Max(0f, crashCool - dt);

        if (!snd.Started && (Input.anyKeyDown || Input.GetMouseButtonDown(0) || ui.AnyTap)) snd.Begin();   // web audio needs a gesture

        bool pausePressed = Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.P) || ui.Down("pause");
        bool confirm = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space) || ui.AnyTap;
        if (Input.GetKeyDown(KeyCode.M) || ui.Down("mute")) { snd.ToggleMute(); Popup(snd.Muted ? "SOUND OFF" : "SOUND ON", cCyan); }
        if (Input.GetKeyDown(KeyCode.C) || ui.Down("cam")) camMode = (camMode + 1) % 3;

        switch (phase)
        {
            case Phase.Title:
                if (confirm) StartRace();
                break;
            case Phase.Race:
                if (pausePressed) { SetPaused(true); break; }
                RunRace(dt);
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
        Visuals(dt, phase == Phase.Race ? dt : 0f);
    }

    void StartRace()
    {
        Time.timeScale = 1f;
        phase = Phase.Race; phaseT = 0f; transition = 1f;
        raceTime = -3f; lastCountdown = -1; lastLap = 0; finishT = 0f;
        score = 0f; driftCharge = 0f; wasDrifting = false;
        shake = 0f; fovKick = 0f; hitStop = 0f; popupT = 0f; crashCool = 0f;
        newBestLap = newBestTotal = newBestScore = false;
        foreach (var c in cars) ResetCar(c);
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
        if (Input.GetKeyDown(KeyCode.R)) ResetOnTrack(player);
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
            else Step(player, go && up, go && down, steer, go && hand, dt);
            foreach (var c in cars)
                if (c.ai) { if (go && !c.finished) AIDrive(c, dt); else Step(c, false, c.finished, 0f, false, dt); }
            CarCollisions();
            if (player.impact > 3f && crashCool <= 0f) Crash(player.impact);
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
    }

    void Crash(float impact)
    {
        float k = Mathf.Clamp01(impact / 14f);
        shake = Mathf.Min(.6f, shake + .15f + k * .35f);
        fx.Sparks(player.pos + Vector3.up * .6f, 6 + (int)(k * 14f));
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
            c.t.position = c.pos;
            c.t.rotation = Quaternion.Euler(0, c.heading * Mathf.Rad2Deg, 0);
            foreach (var (pivot, wheel, front) in c.wheels)
            {
                wheel.Rotate(Vector3.right, c.speed * simDt / .38f * Mathf.Rad2Deg, Space.Self);
                if (front) pivot.localRotation = Quaternion.Euler(0, c.steer * 1.2f * Mathf.Rad2Deg, 0);
            }
            c.tailL.sharedMaterial = G.Mat(c.braking ? cTailOn : cTailOff);
            c.tailR.sharedMaterial = c.tailL.sharedMaterial;
        }

        bool racing = phase == Phase.Race;
        float sr = Mathf.Clamp01(Mathf.Abs(player.speed) / 52f);
        float g5 = sr * 5f;
        gear = Mathf.Min(4, (int)g5);
        rpm = .25f + .75f * (g5 - gear);                 // sawtooth: each gear revs up, then drops on the shift
        snd.Engine(rpm, gasLoad, racing);

        UpdateCamera(dt, sr);
        float intensity = racing ? Mathf.Clamp01((sr - .55f) / .45f) : 0f;
        fx.Update(cam.transform, intensity, sr, dt);
        sunDisk.position = cam.transform.position + sunDir * 600f;
        sunDisk.rotation = cam.transform.rotation;
        sunLight.transform.position = player.pos;
    }

    void UpdateCamera(float dt, float sr)
    {
        Vector3 pos, look;
        float lerp = 1f - Mathf.Exp(-dt * 6f);
        if (phase == Phase.Title)
        {
            float a = Time.time * .18f;
            look = player.pos + Vector3.up * 1.2f;
            pos = player.pos + new Vector3(Mathf.Sin(a) * 15f, 4.5f + Mathf.Sin(Time.time * .4f), Mathf.Cos(a) * 15f);
            lerp = 1f;
        }
        else
        {
            var f = new Vector3(Mathf.Sin(player.heading), 0, Mathf.Cos(player.heading));
            if (camMode == 0) { pos = player.pos - f * 9f + Vector3.up * 3.8f; look = player.pos + f * 6f; }
            else if (camMode == 1) { pos = player.pos + f * .3f + Vector3.up * 1.25f; look = player.pos + f * 20f + Vector3.up; lerp = 1f; }
            else { pos = player.pos + new Vector3(0, 45, -1); look = player.pos; lerp = 1f; }
        }
        if (!camInit) { camBase = pos; camInit = true; }
        camBase = Vector3.Lerp(camBase, pos, lerp);

        // shake = impacts (decaying) plus a rumble that grows with speed
        float amp = shake + sr * sr * .03f;
        float tt = Time.time * 24f;
        var off = new Vector3(Mathf.PerlinNoise(tt, .5f) - .5f, Mathf.PerlinNoise(tt, 9.5f) - .5f, Mathf.PerlinNoise(tt + 40f, 4.5f) - .5f) * (2f * amp);
        cam.transform.position = camBase + off;
        cam.transform.LookAt(look);
        shake = Mathf.Max(0f, shake - dt * 1.6f);

        // FOV kick: widens with speed, a little more while boosting, plus event kicks that decay
        float targetFov = FOV_BASE + sr * 14f + (player.boostT > 0f ? 5f : 0f) + fovKick;
        cam.fieldOfView = Mathf.Lerp(cam.fieldOfView, targetFov, 1f - Mathf.Exp(-dt * 4f));
        fovKick *= Mathf.Exp(-dt * 6f);
    }

    // ---------- UI ----------
    static string Fmt(float t) => float.IsInfinity(t) || t <= 0f ? "--" : $"{Mathf.FloorToInt(t / 60f)}:{(t % 60f):00.00}";

    static void Panel(Rect r, float a)
    {
        var old = GUI.color;
        GUI.color = new Color(.06f, .04f, .12f, a);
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
                DrawHud(w, h, m);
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

        // top-left: lap, lap timer, best lap
        var tl = new Rect(m, m, h * .34f, h * .2f);
        Panel(tl, .45f);
        Accent(new Rect(tl.x, tl.y, h * .006f, tl.height), cCyan);
        float x = tl.x + h * .025f;
        G.Text(new Rect(x, tl.y + h * .012f, h * .3f, h * .06f), $"LAP {lapShown}/{LAPS}", .045f);
        G.Text(new Rect(x, tl.y + h * .07f, h * .3f, h * .05f), $"TIME {Fmt(Mathf.Max(0f, raceTime - player.lapStart))}", .03f);
        G.Text(new Rect(x, tl.y + h * .12f, h * .3f, h * .05f), $"BEST LAP {Fmt(bestLap)}", .03f, TextAnchor.UpperLeft, cGold);

        // top-right: position and score
        var tr = new Rect(w - m - h * .24f, m, h * .24f, h * .2f);
        Panel(tr, .45f);
        Accent(new Rect(tr.xMax - h * .006f, tr.y, h * .006f, tr.height), cPink);
        G.Text(new Rect(tr.x, tr.y + h * .01f, tr.width - h * .02f, h * .1f), $"P{place}/{cars.Count}", .07f, TextAnchor.UpperRight);
        G.Text(new Rect(tr.x, tr.y + h * .12f, tr.width - h * .02f, h * .05f), $"SCORE {(int)score}", .03f, TextAnchor.UpperRight);

        // bottom-right: speed, gear and rev bar
        var br = new Rect(w - m - h * .28f, h - m - h * .17f, h * .28f, h * .17f);
        Panel(br, .45f);
        float kmh = Mathf.Abs(player.speed) * 3.6f;
        G.Text(new Rect(br.x, br.y + h * .01f, br.width - h * .02f, h * .09f), $"{Mathf.RoundToInt(kmh)}", .075f, TextAnchor.UpperRight);
        G.Text(new Rect(br.x, br.y + h * .085f, br.width - h * .02f, h * .04f), "KM/H", .022f, TextAnchor.UpperRight, cCyan);
        G.Text(new Rect(br.x + h * .015f, br.y + h * .085f, br.width, h * .04f), $"GEAR {gear + 1}", .028f);
        G.Bar(new Rect(br.x + h * .015f, br.yMax - h * .028f, br.width - h * .03f, h * .012f), rpm, Color.Lerp(cCyan, cPink, rpm));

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
                G.Text(new Rect(0, h - m - h * .035f, w, h * .04f), "W/S gas-brake · A/D steer · Space drift (release for boost) · C camera · M mute · Esc pause", .022f, TextAnchor.MiddleCenter, new Color(1, 1, 1, hint));
        }

        // minimap
        float size = h * .24f, mx = m, my = TouchUI.Enabled ? tl.yMax + m : h - size - m - h * .03f;
        Panel(new Rect(mx, my, size, size), .4f);
        float scale = (size - 20) / Mathf.Max(mapMax.x - mapMin.x, mapMax.y - mapMin.y);
        Vector2 M(Vector3 p) => new Vector2(mx + 10 + (p.x - mapMin.x) * scale, my + size - 10 - (p.z - mapMin.y) * scale);
        GUI.color = new Color(.85f, .85f, .95f, .7f * fade);
        for (int i = 0; i < N; i += 4) { var q = M(pts[i]); GUI.DrawTexture(new Rect(q.x - 1.5f, q.y - 1.5f, 3, 3), Texture2D.whiteTexture); }
        foreach (var c in cars)
        {
            GUI.color = c.color;
            var q = M(c.pos); float s = c == player ? 10 : 8;
            GUI.DrawTexture(new Rect(q.x - s / 2, q.y - s / 2, s, s), Texture2D.whiteTexture);
        }
        GUI.color = new Color(1, 1, 1, fade);
    }

    void DrawTitle(float w, float h)
    {
        G.Dim(.45f);
        G.Text(new Rect(0, h * .14f, w, h * .16f), "SPEED RACER", .13f, TextAnchor.MiddleCenter, cGold);
        G.Text(new Rect(0, h * .31f, w, h * .05f), "3 LAPS · 3 RIVALS · DRIFT FOR BOOST", .028f, TextAnchor.MiddleCenter, cCyan);
        float pulse = .6f + .4f * Mathf.Sin(Time.unscaledTime * 3.2f);
        G.Text(new Rect(0, h * .66f, w, h * .06f), TouchUI.Enabled ? "TAP TO START" : "PRESS ENTER OR SPACE TO START", .036f, TextAnchor.MiddleCenter, new Color(1, 1, 1, pulse));
        G.Text(new Rect(0, h * .76f, w, h * .05f), $"BEST LAP {Fmt(bestLap)}   ·   BEST TIME {Fmt(bestTotal)}   ·   BEST SCORE {(int)bestScore}", .026f, TextAnchor.MiddleCenter);
        G.Text(new Rect(0, h * .9f, w, h * .05f), TouchUI.Enabled ? "Right-hand buttons drive · II pauses · SND mutes" : "W/S gas-brake · A/D steer · Space drift · C camera · M mute · Esc pause", .022f, TextAnchor.MiddleCenter, new Color(1, 1, 1, .7f));
        G.Text(new Rect(0, h * .955f, w, h * .035f), "Models: liltoba, Avramania via Sketchfab (CC BY)", .018f, TextAnchor.MiddleCenter, new Color(1, 1, 1, .45f));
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
