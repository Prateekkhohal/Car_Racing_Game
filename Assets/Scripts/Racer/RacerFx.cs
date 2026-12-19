using UnityEngine;

/// Visual effects for Apex Line: tyre smoke and sparks (ParticleSystems emitted from code), a pool of speed
/// streaks that rush past the camera, and tyre-mark trails for the player. Everything is pooled or created once.
public class RacerFx
{
    const int StreakCount = 26;
    readonly ParticleSystem smoke, sparks;
    readonly TrailRenderer[] trails = new TrailRenderer[2];
    readonly LineRenderer[] streaks = new LineRenderer[StreakCount];
    readonly float[] depth = new float[StreakCount], lx = new float[StreakCount], ly = new float[StreakCount];

    public RacerFx(Transform parent)
    {
        smoke = MakePS("TyreSmoke", parent, 1.3f, .9f, 0f, new Color(1f, 1f, 1f, .6f), 2.6f, 500);
        sparks = MakePS("Sparks", parent, .5f, .15f, 1f, Color.white, .4f, 200);
        for (int i = 0; i < StreakCount; i++)
        {
            streaks[i] = G.Line(null, new Color(.8f, .85f, .95f, .18f), .012f, 2);   // faint rain-like streaks, not arcade lines
            streaks[i].enabled = false;
            depth[i] = Random.Range(1.2f, 30f); lx[i] = Random.Range(-1f, 1f); ly[i] = Random.Range(-1f, 1f);
        }
    }

    static ParticleSystem MakePS(string name, Transform parent, float life, float size, float gravity, Color col, float growTo, int max)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var ps = go.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.loop = false;
        main.playOnAwake = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = life;
        main.startSpeed = 0f;
        main.startSize = size;
        main.startColor = col;
        main.gravityModifier = gravity;
        main.maxParticles = max;
        var emission = ps.emission;
        emission.enabled = false;
        var sol = ps.sizeOverLifetime;
        sol.enabled = true;
        sol.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, growTo));
        var col2 = ps.colorOverLifetime;
        col2.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, .12f), new GradientAlphaKey(0f, 1f) });
        col2.color = new ParticleSystem.MinMaxGradient(g);
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.renderMode = ParticleSystemRenderMode.Billboard;
        r.sharedMaterial = new Material(G.LineMat()) { mainTexture = G.Circle().texture };
        return ps;
    }

    /// Tyre trails attached to the car's rear wheels; switched on while drifting.
    public void AttachTrails(Transform car)
    {
        for (int i = 0; i < 2; i++)
        {
            var go = new GameObject("TyreTrail");
            go.transform.SetParent(car, false);
            go.transform.localPosition = new Vector3(i == 0 ? -.95f : .95f, .04f, -1.35f);
            var tr = go.AddComponent<TrailRenderer>();
            tr.time = 3.5f; tr.startWidth = .26f; tr.endWidth = .26f; tr.minVertexDistance = .08f;
            tr.sharedMaterial = G.LineMat();
            tr.startColor = new Color(.08f, .06f, .1f, .7f);
            tr.endColor = new Color(.08f, .06f, .1f, 0f);
            tr.emitting = false;
            trails[i] = tr;
        }
    }

    public void Trails(bool on)
    {
        foreach (var tr in trails) if (tr) tr.emitting = on;
    }

    public void ClearTrails()
    {
        foreach (var tr in trails) if (tr) tr.Clear();
    }

    public void Smoke(Vector3 p, Vector3 carVel, float size)
    {
        smoke.Emit(new ParticleSystem.EmitParams
        {
            position = p + Random.insideUnitSphere * .12f,
            velocity = -carVel * .15f + new Vector3(Random.Range(-.3f, .3f), Random.Range(.3f, .9f), Random.Range(-.3f, .3f)),
            startSize = size * Random.Range(.8f, 1.2f),
            startLifetime = Random.Range(.9f, 1.4f),
            startColor = new Color(.92f, .9f, .95f, .55f)
        }, 1);
    }

    public void Sparks(Vector3 p, int n)
    {
        for (int i = 0; i < n; i++)
            sparks.Emit(new ParticleSystem.EmitParams
            {
                position = p,
                velocity = new Vector3(Random.Range(-4f, 4f), Random.Range(2f, 6f), Random.Range(-4f, 4f)),
                startColor = Random.value < .5f ? new Color(1f, .82f, .4f, 1f) : new Color(1f, .4f, .6f, 1f),
                startSize = Random.Range(.12f, .2f),
                startLifetime = Random.Range(.25f, .5f)
            }, 1);
    }

    /// Speed streaks: intensity 0..1 turns them on, speed01 sets how fast they rush toward the camera.
    public void Update(Transform cam, float intensity, float speed01, float dt)
    {
        bool on = intensity > .01f;
        Vector3 o = cam.position, f = cam.forward, r = cam.right, u = cam.up;
        for (int i = 0; i < StreakCount; i++)
        {
            var lr = streaks[i];
            lr.enabled = on;
            if (!on) continue;
            depth[i] -= dt * (25f + 60f * speed01);
            if (depth[i] < 1.2f) { depth[i] = Random.Range(14f, 30f); lx[i] = Random.Range(-1f, 1f); ly[i] = Random.Range(-1f, 1f); }
            float d = depth[i];
            Vector3 p = o + f * d + r * (lx[i] * d * .6f) + u * (ly[i] * d * .35f);
            Vector3 q = p + f * (1f + 4f * speed01);
            lr.SetPosition(0, p);
            lr.SetPosition(1, q);
            var c = new Color(.85f, .95f, 1f, intensity * .35f * Mathf.Clamp01(d / 6f));
            lr.startColor = c;
            lr.endColor = c;
        }
    }
}
