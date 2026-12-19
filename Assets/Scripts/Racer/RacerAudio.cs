using System;
using UnityEngine;

public enum RacerSfx { Beep, Go, Click, Crash, Whoosh, Lap, Finish, Boost }

/// Procedural audio for Apex Line. Every clip is synthesised at start-up (no imported files): a one-second
/// harmonic engine loop whose pitch follows the simulated RPM, a looping drift squeal, a short synth-pop loop and
/// one-shot effects. Mute goes through AudioListener.volume. Nothing here allocates per frame.
public class RacerAudio
{
    const int RATE = 22050;
    readonly AudioSource sfx, music, engine, squeal;
    readonly AudioClip[] shots = new AudioClip[8];
    public bool Muted { get; private set; }
    public bool Started { get; private set; }

    public RacerAudio(Transform parent)
    {
        var root = new GameObject("RacerAudio");
        root.transform.SetParent(parent, false);
        sfx = Src(root, false, .55f);
        music = Src(root, true, .3f);
        engine = Src(root, true, 0f);
        squeal = Src(root, true, 0f);

        engine.clip = Make("engine", 1f, t =>
        {
            float s = 0f;
            for (int k = 1; k <= 10; k++) s += Mathf.Sin(2f * Mathf.PI * 110f * k * t) / k;   // 110 Hz sawtooth: whole cycles per second, seamless loop
            return s * .11f;
        });

        var r3 = new System.Random(11);
        var sf = new float[14]; var sp = new float[14];
        for (int i = 0; i < sf.Length; i++) { sf[i] = 1400 + r3.Next(0, 2200); sp[i] = 2f * Mathf.PI * (float)r3.NextDouble(); }
        squeal.clip = Make("squeal", 1f, t =>
        {
            float s = 0f;
            for (int i = 0; i < sf.Length; i++) s += Mathf.Sin(2f * Mathf.PI * sf[i] * t + sp[i]);
            return s / sf.Length * .9f * (.8f + .2f * Sin(7f, t));
        });

        music.clip = BuildMusic();

        var r1 = new System.Random(5);
        shots[(int)RacerSfx.Crash] = Make("crash", .7f, t => ((float)r1.NextDouble() * 2f - 1f) * .5f * Mathf.Exp(-t * 8f) + Sin(70f, t) * .8f * Mathf.Exp(-t * 5f));
        shots[(int)RacerSfx.Beep] = Make("beep", .15f, t => Sin(660f, t) * .5f * Mathf.Exp(-t * 14f) * Mathf.Min(1f, t * 400f));
        shots[(int)RacerSfx.Go] = Make("go", .5f, t => (Sin(990f, t) * .5f + Sin(1980f, t) * .2f) * Mathf.Exp(-t * 3f) * Mathf.Min(1f, t * 400f));
        shots[(int)RacerSfx.Click] = Make("click", .05f, t => Sin(1400f, t) * .25f * Mathf.Exp(-t * 70f));
        var r2 = new System.Random(9);
        float lp = 0f;
        shots[(int)RacerSfx.Whoosh] = Make("whoosh", .45f, t =>
        {
            lp = lp * .92f + ((float)r2.NextDouble() * 2f - 1f) * .08f;
            return lp * Mathf.Sin(Mathf.PI * t / .45f) * 2.2f;
        });
        shots[(int)RacerSfx.Lap] = Seq("lap", new[] { 784f, 988f, 1319f }, .09f, .45f);
        shots[(int)RacerSfx.Finish] = Seq("finish", new[] { 523f, 659f, 784f, 1047f, 1319f }, .12f, .5f);
        shots[(int)RacerSfx.Boost] = Make("boost", .4f, t => Mathf.Sin(2f * Mathf.PI * (300f * t + 350f * t * t / .4f)) * .35f * Mathf.Sin(Mathf.PI * t / .4f));
    }

    static AudioSource Src(GameObject go, bool loop, float vol)
    {
        var s = go.AddComponent<AudioSource>();
        s.playOnAwake = false; s.loop = loop; s.volume = vol; s.spatialBlend = 0f;
        return s;
    }

    static float Sin(float f, float t) => Mathf.Sin(2f * Mathf.PI * f * t);

    static AudioClip Make(string name, float dur, Func<float, float> f)
    {
        int n = Mathf.Max(1, (int)(dur * RATE));
        var d = new float[n];
        for (int i = 0; i < n; i++) d[i] = Mathf.Clamp(f(i / (float)RATE), -1f, 1f);
        var c = AudioClip.Create(name, n, 1, RATE, false);
        c.SetData(d, 0);
        return c;
    }

    static AudioClip Seq(string name, float[] freqs, float step, float vol)
    {
        return Make(name, freqs.Length * step + .3f, t =>
        {
            int i = (int)(t / step);
            if (i >= freqs.Length) return 0f;
            float tl = t - i * step;
            return (Sin(freqs[i], t) * .7f + Sin(freqs[i] * 2f, t) * .2f) * Mathf.Exp(-tl * 9f) * Mathf.Min(1f, tl * 500f) * vol;
        });
    }

    // ---------- synth-pop loop: Am - F - C - G, 16 beats, wraps seamlessly ----------
    static float Pluck(float t, float f) => (Sin(f, t) + .4f * Sin(2f * f, t) + .15f * Sin(3f * f, t)) * Mathf.Exp(-t * 4.5f) * Mathf.Min(1f, t * 300f) * .22f;
    static float Bass(float t, float f) => Sin(f, t) * Mathf.Exp(-t * 2.2f) * Mathf.Min(1f, t * 80f) * .38f;
    static float Freq(int midi) => 440f * Mathf.Pow(2f, (midi - 69) / 12f);

    static void Mix(float[] buf, float t0, float f, bool bassVoice, float tail)
    {
        int n0 = Mathf.RoundToInt(t0 * RATE), n = Mathf.RoundToInt(tail * RATE);
        for (int k = 0; k < n; k++)
        {
            float t = k / (float)RATE;
            buf[(n0 + k) % buf.Length] += bassVoice ? Bass(t, f) : Pluck(t, f);
        }
    }

    static void Hat(float[] buf, float t0, System.Random rnd, float amp)
    {
        int n0 = Mathf.RoundToInt(t0 * RATE), n = Mathf.RoundToInt(.06f * RATE);
        for (int k = 0; k < n; k++)
        {
            float t = k / (float)RATE;
            buf[(n0 + k) % buf.Length] += (float)(rnd.NextDouble() * 2.0 - 1.0) * Mathf.Exp(-t * 90f) * amp;
        }
    }

    static AudioClip BuildMusic()
    {
        const float beat = 60f / 104f;
        const int beats = 16;
        int len = Mathf.RoundToInt(beats * beat * RATE);
        var buf = new float[len];
        int[][] chords = { new[] { 57, 60, 64 }, new[] { 53, 57, 60 }, new[] { 60, 64, 67 }, new[] { 55, 59, 62 } };
        int[] bass = { 45, 41, 48, 43 };
        int[] arp = { 0, 1, 2, 1, 0, 1, 2, 1 };
        var rnd = new System.Random(3);
        for (int bar = 0; bar < 4; bar++)
        {
            var ch = chords[bar];
            Mix(buf, bar * 4 * beat, Freq(bass[bar]), true, 1.8f * beat);
            Mix(buf, (bar * 4 + 2) * beat, Freq(bass[bar]), true, 1.6f * beat);
            for (int e = 0; e < 8; e++)
            {
                float t0 = (bar * 4 + e * .5f) * beat;
                int midi = ch[arp[e]] + (e >= 4 ? 12 : 0);
                Mix(buf, t0, Freq(midi), false, 1.6f * beat);
                Hat(buf, t0, rnd, e % 2 == 1 ? .07f : .035f);
            }
        }
        for (int i = 0; i < len; i++) buf[i] *= .6f;
        var clip = AudioClip.Create("music", len, 1, RATE, false);
        clip.SetData(buf, 0);
        return clip;
    }

    // ---------- playback API ----------
    public void Begin()
    {
        if (Started) return;
        Started = true;
        music.Play(); engine.Play(); squeal.Play();
    }

    public void Play(RacerSfx k, float vol)
    {
        var c = shots[(int)k];
        if (c && Started) sfx.PlayOneShot(c, vol);
    }

    public void Play(RacerSfx k)
    {
        var c = shots[(int)k];
        if (c && Started) sfx.PlayOneShot(c);
    }

    /// rpm 0..1 sets the pitch, load 0..1 sets the volume.
    public void Engine(float rpm, float load, bool on)
    {
        engine.pitch = Mathf.Lerp(.55f, 2.1f, Mathf.Clamp01(rpm));
        engine.volume = on ? Mathf.Lerp(.14f, .3f, Mathf.Clamp01(load)) : 0f;
    }

    public void Squeal(float amount)
    {
        float a = Mathf.Clamp01(amount);
        squeal.volume = a * .32f;
        squeal.pitch = .9f + a * .25f;
    }

    public void SetPaused(bool p)
    {
        if (!Started) return;
        if (p) { music.Pause(); engine.Pause(); squeal.Pause(); }
        else { music.UnPause(); engine.UnPause(); squeal.UnPause(); }
    }

    public void ToggleMute()
    {
        Muted = !Muted;
        AudioListener.volume = Muted ? 0f : 1f;
    }
}
