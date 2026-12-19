using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// URP look and performance layer shared by the 3D games.
///   Look.Setup(cam, grade)   camera + post FX (ACES, bloom, grading, vignette) + quality tier + adaptive resolution
///   Look.Sky(hdri, ...)      HDRI skybox, ambient and reflections from it
///   Look.Reflections(...)    one realtime reflection probe rendered once (car paint, wet asphalt, metal)
///   Look.Pbr(...)            URP Lit material with albedo / normal maps and tiling
///   Look.CullSmall(...)      per-layer cull distances: small props vanish past a distance (fog hides the pop)
/// Every runtime keyword used here exists on a Resources material made by Editor/URPSetup, so builds keep the variants.
public static class Look
{
    public static bool Mobile => Application.isMobilePlatform || TouchUI.Enabled;
    public static UniversalRenderPipelineAsset Pipeline => GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;

    public struct Grade
    {
        public float exposure, contrast, saturation, temperature, tint;
        public float bloom, bloomThreshold, vignette, shadowDistance;
        public Color filter;
        public bool motionBlur;
        public static Grade Default => new Grade
        {
            exposure = 0f, contrast = 10f, saturation = 5f, temperature = 0f, tint = 0f,
            bloom = .5f, bloomThreshold = 1.1f, vignette = .22f, shadowDistance = 60f, filter = Color.white
        };
    }

    public static Volume Setup(Camera cam, Grade g)
    {
        var a = Pipeline;
        if (a)
        {
            a.shadowDistance = Mobile ? Mathf.Min(g.shadowDistance, 35f) : g.shadowDistance;
            a.shadowCascadeCount = Mobile ? 1 : 2;
            a.mainLightShadowmapResolution = Mobile ? 1024 : 2048;
            a.renderScale = Mobile ? .8f : 1f;
            a.msaaSampleCount = 1;
        }
        cam.allowHDR = true;
        cam.allowMSAA = false;
        var cd = cam.GetUniversalAdditionalCameraData();
        cd.renderPostProcessing = true;
        cd.antialiasing = Mobile ? AntialiasingMode.FastApproximateAntialiasing : AntialiasingMode.SubpixelMorphologicalAntiAliasing;
        cd.antialiasingQuality = AntialiasingQuality.Medium;
        cd.dithering = true;
        cd.renderShadows = true;

        var go = new GameObject("PostFX");
        var v = go.AddComponent<Volume>();
        v.isGlobal = true;
        var p = ScriptableObject.CreateInstance<VolumeProfile>();
        v.sharedProfile = p;
        p.Add<Tonemapping>(true).mode.Override(TonemappingMode.ACES);
        var b = p.Add<Bloom>(true);
        b.intensity.Override(g.bloom); b.threshold.Override(g.bloomThreshold); b.scatter.Override(.65f);
        b.highQualityFiltering.Override(false);
        b.maxIterations.Override(Mobile ? 4 : 6);
        var ca = p.Add<ColorAdjustments>(true);
        ca.postExposure.Override(g.exposure); ca.contrast.Override(g.contrast); ca.saturation.Override(g.saturation);
        ca.colorFilter.Override(g.filter);
        var wb = p.Add<WhiteBalance>(true);
        wb.temperature.Override(g.temperature); wb.tint.Override(g.tint);
        var vg = p.Add<Vignette>(true);
        vg.intensity.Override(g.vignette); vg.smoothness.Override(.45f);
        if (g.motionBlur && !Mobile)
        {
            var mb = p.Add<MotionBlur>(true);
            mb.mode.Override(MotionBlurMode.CameraOnly); mb.quality.Override(MotionBlurQuality.Low); mb.intensity.Override(.18f);
        }
        cam.gameObject.AddComponent<Adaptive>();
        return v;
    }

    /// HDRI (equirectangular) as the skybox; ambient light and default reflections are recomputed from it.
    public static void Sky(Texture hdri, float exposure = 1f, float rotation = 0f, Color? tint = null)
    {
        if (!hdri) return;
        var m = new Material(Resources.Load<Material>("SkyPanoramic"));
        m.SetTexture("_MainTex", hdri);
        m.SetFloat("_Exposure", exposure);
        m.SetFloat("_Rotation", rotation);
        m.SetColor("_Tint", tint ?? new Color(.5f, .5f, .5f));
        RenderSettings.skybox = m;
        RenderSettings.ambientMode = AmbientMode.Skybox;
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
        DynamicGI.UpdateEnvironment();
    }

    /// One realtime probe, rendered once after the scene is built (no per-frame cost).
    public static ReflectionProbe Reflections(Vector3 center, Vector3 size, int resolution = 128)
    {
        var rp = new GameObject("Reflections").AddComponent<ReflectionProbe>();
        rp.transform.position = center;
        rp.size = size;
        rp.mode = ReflectionProbeMode.Realtime;
        rp.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
        rp.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
        rp.resolution = Mobile ? 64 : resolution;
        rp.hdr = true;
        rp.boxProjection = false;
        rp.importance = 1;
        rp.RenderProbe();
        return rp;
    }

    /// URP Lit with textures. `albedo` may be null (flat colour); `normal` must be imported as a normal map.
    public static Material Pbr(Texture albedo, Texture normal, Vector2 tiling, float smoothness, Color tint, float metallic = 0f, float normalScale = 1f)
    {
        var m = new Material(Resources.Load<Material>(normal ? "LitTex" : "Lit")) { enableInstancing = true };
        m.SetColor("_BaseColor", tint);
        if (albedo) { m.SetTexture("_BaseMap", albedo); m.SetTextureScale("_BaseMap", tiling); }
        if (normal) { m.SetTexture("_BumpMap", normal); m.SetFloat("_BumpScale", normalScale); }
        m.SetFloat("_Smoothness", smoothness);
        m.SetFloat("_Metallic", metallic);
        return m;
    }

    public static Material Emissive(Color c, float intensity)
    {
        var m = new Material(Resources.Load<Material>("LitEmissive")) { enableInstancing = true };
        m.SetColor("_BaseColor", c);
        m.SetColor("_EmissionColor", c * intensity);
        return m;
    }

    /// Objects on `layer` are culled beyond `distance` (spherical, so turning the camera does not pop them).
    public static void CullSmall(Camera cam, int layer, float distance)
    {
        var d = cam.layerCullDistances;
        d[layer] = distance;
        cam.layerCullDistances = d;
        cam.layerCullSpherical = true;
    }

    /// Put every renderer under `root` on `layer` (used with CullSmall for props).
    public static void SetLayer(GameObject root, int layer)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
    }

    /// Dynamic resolution: when frames run long the render scale drops (down to Floor); when there is clear headroom it
    /// climbs back. Keeps the game fluid on integrated GPUs and phones without a settings menu. Text/HUD (IMGUI) stays sharp.
    /// Wide hysteresis: a resolution that keeps stepping up and down every second reads as flicker, so a raise that
    /// does not hold freezes further raises for 45 s.
    public class Adaptive : MonoBehaviour
    {
        public static float TargetFps = 58f, Floor = .55f;
        float avg = 1f / 60f, hold = 3f, lastRaise = -99f, noRaiseUntil;

        void Update()
        {
            var a = Pipeline;
            if (!a) return;
            float dt = Mathf.Min(Time.unscaledDeltaTime, .25f);
            avg = Mathf.Lerp(avg, dt, .03f);
            hold -= dt;
            if (hold > 0) return;
            float max = Mobile ? .85f : 1f, fps = 1f / avg, t = Time.unscaledTime;
            float floor = fps < 28f ? Mathf.Min(Floor, .55f) : Floor;   // a machine that is really struggling may go lower
            if (fps < TargetFps - 5f && a.renderScale > floor)
            {
                a.renderScale = Mathf.Max(floor, a.renderScale - .1f); hold = 2.5f;
                if (t - lastRaise < 12f) noRaiseUntil = t + 45f;
            }
            else if (fps > Mathf.Min(TargetFps + 10f, 58.5f) && a.renderScale < max && t > noRaiseUntil)
            { a.renderScale = Mathf.Min(max, a.renderScale + .05f); hold = 6f; lastRaise = t; }
        }
    }
}
