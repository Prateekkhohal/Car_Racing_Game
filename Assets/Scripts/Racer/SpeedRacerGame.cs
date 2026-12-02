using System.Collections.Generic;
using UnityEngine;

/// Speed Racer: 3-lap race against three AI cars on a procedurally generated spline circuit.
/// Arcade vehicle model (throttle curve, speed-sensitive steering, lateral grip, handbrake drift, grass drag),
/// tyre-wall and car-to-car collisions, ordered checkpoints for lap counting, live positions and a minimap.
public class SpeedRacerGame : MonoBehaviour
{
    const int N = 600, LAPS = 3, CPS = 8;
    const float HALF = 7.5f;

    class Car
    {
        public Transform t; public List<(Transform pivot, Transform wheel, bool front)> wheels = new List<(Transform, Transform, bool)>();
        public Vector3 pos, vel; public float heading, steer, speed, skill, lapStart, best = float.PositiveInfinity, finishTime;
        public int idx, lap, nextCp; public bool ai, finished; public Color color;
        public float Progress => (lap - 1) * N + idx;
    }

    Vector3[] pts, tan, nrm;
    readonly List<Car> cars = new List<Car>();
    Car player;
    Camera cam;
    Light sun;
    int camMode;
    readonly TouchUI ui = new TouchUI()
        .Button("left", "<", .09f, .80f, .095f).Button("right", ">", .25f, .80f, .095f)
        .Button("gas", "GAS", .89f, .76f, .11f).Button("brake", "BRAKE", .72f, .84f, .08f)
        .Button("drift", "DRIFT", .76f, .58f, .06f).Button("cam", "CAM", .5f, .12f, .05f);
    float raceTime = -3;
    Vector2 mapMin, mapMax;

    static readonly Vector2[] CTRL = {
        new Vector2(0,0), new Vector2(90,-10), new Vector2(150,40), new Vector2(140,120), new Vector2(80,150), new Vector2(40,110),
        new Vector2(-20,140), new Vector2(-90,120), new Vector2(-130,60), new Vector2(-110,-20), new Vector2(-60,-50) };

    void Start()
    {
        RenderSettings.fog = true; RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = G.Hex("87b6e8"); RenderSettings.fogStartDistance = 120; RenderSettings.fogEndDistance = 380;
        sun = Meshes.Sun(new Vector3(50, -40, 0), 1.2f);
        QualitySettings.shadowDistance = 80;

        BuildTrack();
        G.Prim(PrimitiveType.Plane, new Vector3(0, -.01f, 50), Vector3.one * 120, G.Hex("4f8a3c"), null, false).name = "Grass";
        BuildScenery();

        cam = new GameObject("Camera").AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = G.Hex("87b6e8");
        cam.farClipPlane = 800; cam.fieldOfView = 65;

        player = NewCar(G.Hex("e63946"), 0, false);
        cars.Add(player);
        cars.Add(NewCar(G.Hex("1d70e0"), 1, true));
        cars.Add(NewCar(G.Hex("f4c430"), 2, true));
        cars.Add(NewCar(G.Hex("2ec4b6"), 3, true));
        UpdateCamera(1);
    }

    // ---------- track ----------
    static Vector2 CatmullRom(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return .5f * (2 * p1 + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3);
    }

    void BuildTrack()
    {
        // dense closed spline, then resample to N evenly spaced points
        var dense = new List<Vector3>();
        int n = CTRL.Length;
        for (int i = 0; i < n; i++)
            for (int k = 0; k < 40; k++)
            {
                var p = CatmullRom(CTRL[(i - 1 + n) % n], CTRL[i], CTRL[(i + 1) % n], CTRL[(i + 2) % n], k / 40f);
                dense.Add(new Vector3(p.x, 0, p.y));
            }
        var cum = new float[dense.Count + 1];
        for (int i = 0; i < dense.Count; i++) cum[i + 1] = cum[i] + Vector3.Distance(dense[i], dense[(i + 1) % dense.Count]);
        float total = cum[dense.Count];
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

        Ribbon("Road", -HALF, HALF, .02f, G.Hex("3b3d42"), _ => true);
        foreach (int side in new[] { -1, 1 })
        {
            Ribbon("KerbRed", side * HALF, side * (HALF + 1.2f), .03f, G.Hex("d91a1a"), i => (i / 3) % 2 == 0);
            Ribbon("KerbWhite", side * HALF, side * (HALF + 1.2f), .03f, Color.white, i => (i / 3) % 2 == 1);
        }

        var deco = new GameObject("TrackDeco");
        for (int i = 0; i < N; i += 6)
        {
            var d = G.Prim(PrimitiveType.Quad, pts[i] + Vector3.up * .04f, new Vector3(.3f, 2.5f, 1), new Color(.87f, .87f, .87f), deco.transform, false);
            d.transform.rotation = Quaternion.Euler(90, Mathf.Atan2(tan[i].x, tan[i].z) * Mathf.Rad2Deg, 0);
        }
        for (int i = 0; i < N; i += 2)
            foreach (int side in new[] { -1, 1 })
                G.Prim(PrimitiveType.Cylinder, pts[i] + nrm[i] * side * (HALF + 4) + Vector3.up * .4f, new Vector3(1.2f, .4f, 1.2f), G.Hex("1d1d1d"), deco.transform, false);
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
            // wind clockwise seen from above whichever side of the centre line this strip is on
            bool flip = outer < inner;
            if (!flip) { tri.AddRange(new[] { b, b + 1, b + 2, b + 1, b + 3, b + 2 }); }
            else { tri.AddRange(new[] { b, b + 2, b + 1, b + 1, b + 2, b + 3 }); }
        }
        var m = new Mesh { name = name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        m.SetVertices(v); m.SetTriangles(tri, 0); m.RecalculateNormals(); m.RecalculateBounds();
        var go = new GameObject(name);
        go.AddComponent<MeshFilter>().sharedMesh = m;
        var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = G.Mat(c);
    }

    void BuildScenery()
    {
        var forest = new GameObject("Forest");
        int placed = 0, guard = 0;
        while (placed < 220 && guard++ < 5000)
        {
            var p = new Vector3(Random.Range(-250f, 250f), 0, Random.Range(-200f, 300f));
            bool near = false;
            foreach (var q in pts) if ((q - p).sqrMagnitude < 20 * 20) { near = true; break; }
            if (near) continue;
            Meshes.Pine(p, 1.2f + Random.value * 1.4f, forest.transform);
            placed++;
        }
        StaticBatchingUtility.Combine(forest);
    }

    // ---------- cars ----------
    Car NewCar(Color color, int lane, bool ai)
    {
        var c = new Car { ai = ai, color = color, skill = .9f + Random.value * .12f, idx = (N - 6 - lane * 6 + N) % N };
        c.pos = pts[c.idx] + nrm[c.idx] * (lane % 2 == 1 ? -2.8f : 2.8f);
        c.heading = Mathf.Atan2(tan[c.idx].x, tan[c.idx].z);
        c.t = new GameObject(ai ? "AICar" : "PlayerCar").transform;
        var dark = new Color(.07f, .07f, .07f);
        G.Prim(PrimitiveType.Cube, new Vector3(0, .55f, 0), new Vector3(1.9f, .5f, 4.2f), color, c.t, false);
        G.Prim(PrimitiveType.Cube, new Vector3(0, 1.0f, -.2f), new Vector3(1.5f, .45f, 1.9f), G.Hex("223344"), c.t, false);
        G.Prim(PrimitiveType.Cube, new Vector3(0, 1.05f, -1.9f), new Vector3(2f, .08f, .5f), dark, c.t, false);
        foreach (var (x, z) in new[] { (-.95f, 1.35f), (.95f, 1.35f), (-.95f, -1.35f), (.95f, -1.35f) })
        {
            var pivot = new GameObject("WheelPivot").transform; pivot.SetParent(c.t, false); pivot.localPosition = new Vector3(x, .38f, z);
            var spin = new GameObject("Spin").transform; spin.SetParent(pivot, false);
            var w = G.Prim(PrimitiveType.Cylinder, Vector3.zero, new Vector3(.76f, .15f, .76f), dark, spin, false);
            w.transform.localRotation = Quaternion.Euler(0, 0, 90);
            c.wheels.Add((pivot, spin, z > 0));
        }
        return c;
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
        float maxF = onTrack ? 52 : 22;
        if (throttle) vF += (vF < maxF ? 22 * (1 - vF / (maxF * 1.05f)) + 4 : -10) * dt;
        if (brake) vF -= (vF > .5f ? 40 : 10) * dt;
        if (!throttle && !brake) vF -= Mathf.Sign(vF) * Mathf.Min(Mathf.Abs(vF), 4 * dt);
        vF = Mathf.Max(vF, -10);
        vF -= vF * (onTrack ? .04f : .9f) * dt;
        float lockAmt = .55f / (1 + Mathf.Abs(vF) * .03f);
        c.steer += (steerIn * lockAmt - c.steer) * Mathf.Min(1, dt * 8);
        c.heading += c.steer * vF * dt * .35f;
        float grip = hand ? 1.5f : (onTrack ? 9 : 5);
        vR -= vR * Mathf.Min(1, grip * dt);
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
            float vn = Vector3.Dot(c.vel, n); if (vn > 0) c.vel -= n * vn * 1.4f;
            c.vel *= .85f;
        }
        c.speed = vF;

        // laps via ordered checkpoints spread along the spline
        int cpIdx = c.idx / (N / CPS);
        if (cpIdx == c.nextCp % CPS)
        {
            if (c.nextCp % CPS == 0)
            {
                c.lap++; float lt = raceTime - c.lapStart; c.lapStart = raceTime;
                if (c.lap > 1) c.best = Mathf.Min(c.best, lt);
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
                if (dist < 2.6f && dist > 0)
                {
                    d /= dist; float push = (2.6f - dist) / 2;
                    a.pos -= d * push; b.pos += d * push;
                    float rel = Vector3.Dot(b.vel - a.vel, d);
                    if (rel < 0) { a.vel += d * rel * .5f; b.vel -= d * rel * .5f; }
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
        float curv = 1 - Vector3.Dot(tan[(c.idx + 40) % N], tan[c.idx]);
        float targetSpeed = Mathf.Max(14, (52 - curv * 140) * c.skill);
        Step(c, c.speed < targetSpeed, c.speed > targetSpeed + 4, Mathf.Clamp(diff * 2.5f, -1, 1), false, dt);
    }

    void Update()
    {
        ui.Update();
        float dt = Mathf.Min(Time.deltaTime, 1 / 30f);
        raceTime += dt;
        bool go = raceTime >= 0;
        if (Input.GetKeyDown(KeyCode.C) || ui.Down("cam")) camMode = (camMode + 1) % 3;
        if (Input.GetKeyDown(KeyCode.R)) { player.pos = pts[player.idx]; player.vel = Vector3.zero; player.heading = Mathf.Atan2(tan[player.idx].x, tan[player.idx].z); }
        if ((Input.GetKeyDown(KeyCode.Return) || ui.AnyTap) && player.finished) UnityEngine.SceneManagement.SceneManager.LoadScene(0);

        float steer = (Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.A) || ui.Held("left") ? -1 : 0) + (Input.GetKey(KeyCode.RightArrow) || Input.GetKey(KeyCode.D) || ui.Held("right") ? 1 : 0);
        bool up = Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.W) || ui.Held("gas"), down = Input.GetKey(KeyCode.DownArrow) || Input.GetKey(KeyCode.S) || ui.Held("brake");
        if (player.finished) Step(player, false, true, 0, false, dt);
        else Step(player, go && up, go && down, steer, Input.GetKey(KeyCode.Space) || ui.Held("drift"), dt);
        foreach (var c in cars) if (c.ai) { if (go) AIDrive(c, dt); else Step(c, false, false, 0, false, dt); }
        CarCollisions();

        foreach (var c in cars)
        {
            c.t.position = c.pos;
            c.t.rotation = Quaternion.Euler(0, c.heading * Mathf.Rad2Deg, 0);
            foreach (var (pivot, wheel, front) in c.wheels)
            {
                wheel.Rotate(Vector3.right, c.speed * dt / .38f * Mathf.Rad2Deg, Space.Self);
                if (front) pivot.localRotation = Quaternion.Euler(0, c.steer * 1.2f * Mathf.Rad2Deg, 0);
            }
        }
        UpdateCamera(Mathf.Min(1, dt * 6));
        sun.transform.position = player.pos;
    }

    void UpdateCamera(float lerp)
    {
        var f = new Vector3(Mathf.Sin(player.heading), 0, Mathf.Cos(player.heading));
        Vector3 pos, look;
        if (camMode == 0) { pos = player.pos - f * 9 + Vector3.up * 3.8f; look = player.pos + f * 6; }
        else if (camMode == 1) { pos = player.pos + f * .3f + Vector3.up * 1.25f; look = player.pos + f * 20 + Vector3.up; lerp = 1; }
        else { pos = player.pos + new Vector3(0, 45, -1); look = player.pos; lerp = 1; }
        cam.transform.position = Vector3.Lerp(cam.transform.position, pos, lerp);
        cam.transform.LookAt(look);
        cam.fieldOfView = 65 + Mathf.Max(0, player.speed) * .25f;
    }

    static string Fmt(float t) => float.IsInfinity(t) || t < 0 ? "--" : $"{Mathf.FloorToInt(t / 60)}:{(t % 60):00.00}";

    void OnGUI()
    {
        float w = Screen.width, h = Screen.height;
        var order = new List<Car>(cars);
        order.Sort((a, b) =>
        {
            if (a.finished && b.finished) return a.finishTime.CompareTo(b.finishTime);
            if (a.finished != b.finished) return a.finished ? -1 : 1;
            return b.Progress.CompareTo(a.Progress);
        });
        int place = order.IndexOf(player) + 1;
        G.Text(new Rect(16, 10, 400, 120), $"LAP {Mathf.Clamp(player.lap, 1, LAPS)}/{LAPS}\nTIME {Fmt(raceTime - player.lapStart)}\nBEST {Fmt(player.best)}", .032f);
        G.Text(new Rect(w - 220, 10, 200, 60), $"P{place}/{cars.Count}", .06f, TextAnchor.UpperRight);
        G.Text(new Rect(w - 320, h - h * .1f, 300, 70), $"{Mathf.RoundToInt(Mathf.Abs(player.speed) * 3.6f)} km/h", .06f, TextAnchor.UpperRight);
        if (TouchUI.Enabled) ui.Draw();
        else G.Text(new Rect(16, h - 32, w, 30), "W/Up throttle · S/Down brake · A D / Left Right steer · Space handbrake · C camera · R reset to track", .022f);

        // minimap
        float size = h * .26f, mx = 16, my = TouchUI.Enabled ? h * .2f : h - size - 44;
        var old = GUI.color;
        GUI.color = new Color(0, 0, 0, .35f); GUI.DrawTexture(new Rect(mx, my, size, size), Texture2D.whiteTexture);
        float scale = (size - 20) / Mathf.Max(mapMax.x - mapMin.x, mapMax.y - mapMin.y);
        Vector2 M(Vector3 p) => new Vector2(mx + 10 + (p.x - mapMin.x) * scale, my + size - 10 - (p.z - mapMin.y) * scale);
        GUI.color = new Color(.85f, .85f, .85f);
        for (int i = 0; i < N; i += 4) { var q = M(pts[i]); GUI.DrawTexture(new Rect(q.x - 1.5f, q.y - 1.5f, 3, 3), Texture2D.whiteTexture); }
        foreach (var c in cars) { GUI.color = c.color; var q = M(c.pos); float s = c == player ? 10 : 8; GUI.DrawTexture(new Rect(q.x - s / 2, q.y - s / 2, s, s), Texture2D.whiteTexture); }
        GUI.color = old;

        string msg = raceTime < 0 ? Mathf.CeilToInt(-raceTime).ToString() : raceTime < 1 ? "GO!" : "";
        if (player.finished) msg = $"FINISHED P{place}";
        if (msg != "") G.Text(new Rect(0, h * .3f, w, h * .12f), msg, .1f, TextAnchor.MiddleCenter);
        if (player.finished)
            G.Text(new Rect(0, h * .43f, w, 40), $"Total {Fmt(player.finishTime)} · Best lap {Fmt(player.best)} · " + (TouchUI.Enabled ? "tap" : "Enter") + " to race again", .032f, TextAnchor.MiddleCenter);
    }
}
