using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// Planar reflection for the soaked track. A mirror camera renders the scene flipped about the road plane into a
/// mip-mapped texture; the WetReflect overlay on the road samples it in screen space. The track is flat (y = 0), so a
/// single plane is exact. Rendered manually after the game camera moves, so it is always in step with the frame.
[DefaultExecutionOrder(10000)]
public class WetRoad : MonoBehaviour
{
    public static WetRoad Instance;
    public const int OverlayLayer = 4;   // built-in "Water" layer: the overlay never reflects itself

    Camera main, refl;
    RenderTexture rt;
    float planeY, scale;
    Material overlay;

    public static WetRoad Attach(Camera cam, float planeY, float scale, Material overlay)
    {
        var w = cam.gameObject.AddComponent<WetRoad>();
        w.main = cam; w.planeY = planeY; w.scale = scale; w.overlay = overlay;
        var go = new GameObject("ReflectionCamera");
        w.refl = go.AddComponent<Camera>();
        w.refl.enabled = false;
        w.refl.cullingMask = ~(1 << OverlayLayer) & ~(1 << 2);   // no overlay, no IgnoreRaycast (rain)
        w.refl.clearFlags = CameraClearFlags.Skybox;
        w.refl.allowMSAA = false; w.refl.allowHDR = true;
        var d = w.refl.GetUniversalAdditionalCameraData();
        d.renderPostProcessing = false; d.renderShadows = false; d.antialiasing = AntialiasingMode.None;
        d.requiresDepthTexture = false; d.requiresColorTexture = false;
        Instance = w;
        return w;
    }

    void Ensure(int width, int height)
    {
        int w = Mathf.Max(64, (int)(width * scale)), h = Mathf.Max(64, (int)(height * scale));
        if (rt && rt.width == w && rt.height == h) return;
        if (rt) { rt.Release(); Destroy(rt); }
        var fmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float) ? RenderTextureFormat.RGB111110Float : RenderTextureFormat.DefaultHDR;   // 32-bit HDR: half the bandwidth of half-float
        rt = new RenderTexture(w, h, 24, fmt) { useMipMap = true, autoGenerateMips = true, name = "WetReflection" };
        rt.filterMode = FilterMode.Trilinear; rt.wrapMode = TextureWrapMode.Clamp;
        rt.Create();
        refl.targetTexture = rt;
        overlay.SetTexture("_ReflTex", rt);
    }

    // The mirror re-renders every second frame: in a rain-distorted road a one-frame-old reflection is invisible, and it
    // halves the largest per-frame pass after post-processing.
    void LateUpdate() { if ((Time.frameCount & 1) == 0 && rt) return; RenderFor(main.targetTexture ? main.targetTexture.width : Screen.width, main.targetTexture ? main.targetTexture.height : Screen.height); }

    /// Renders the mirror view for the main camera at the given output size (the capture path calls this with 1920x1080).
    public void RenderFor(int width, int height)
    {
        if (!main || !refl) return;
        Ensure(width, height);
        refl.fieldOfView = main.fieldOfView;
        refl.aspect = width / (float)height;
        refl.nearClipPlane = main.nearClipPlane; refl.farClipPlane = Mathf.Min(main.farClipPlane, 550f);
        // the mirror only needs what reads in a rain-blurred road: small layers drop out sooner than in the main view
        var cull = main.layerCullDistances;
        for (int i = 0; i < cull.Length; i++) if (cull[i] > 0f) cull[i] *= .45f;
        refl.layerCullDistances = cull;

        var p = main.transform.position;
        refl.transform.position = new Vector3(p.x, 2f * planeY - p.y, p.z);
        var f = main.transform.forward; var u = main.transform.up;
        refl.transform.rotation = Quaternion.LookRotation(new Vector3(f.x, -f.y, f.z), new Vector3(u.x, -u.y, u.z));

        var R = Matrix4x4.identity;
        R.m11 = -1f; R.m13 = 2f * planeY;
        var view = main.worldToCameraMatrix * R;
        refl.worldToCameraMatrix = view;
        // oblique near plane on the road (+5 cm), so nothing under the surface leaks into the mirror
        var cpos = view.MultiplyPoint(new Vector3(0, planeY + .05f, 0));
        var cnrm = view.MultiplyVector(Vector3.up).normalized;
        var proj = Matrix4x4.Perspective(main.fieldOfView, refl.aspect, refl.nearClipPlane, refl.farClipPlane);
        refl.projectionMatrix = proj;
        refl.projectionMatrix = refl.CalculateObliqueMatrix(new Vector4(cnrm.x, cnrm.y, cnrm.z, -Vector3.Dot(cpos, cnrm)));

        GL.invertCulling = true;
        refl.Render();
        GL.invertCulling = false;
    }

    void OnDestroy() { if (rt) { rt.Release(); Destroy(rt); } }

    /// Puddle mask (r: large soft blobs) and two ripple channels (g, b), tileable.
    public static Texture2D Noise()
    {
        const int n = 256;
        var t = new Texture2D(n, n, TextureFormat.RGBA32, true, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
        var px = new Color[n * n];
        float Tile(float x, float y, float f, float ox)
        {
            // tileable perlin by blending four offset samples
            float u = x / n, v = y / n;
            float a = Mathf.PerlinNoise(ox + u * f, v * f), b = Mathf.PerlinNoise(ox + (u - 1) * f, v * f);
            float c = Mathf.PerlinNoise(ox + u * f, (v - 1) * f), d = Mathf.PerlinNoise(ox + (u - 1) * f, (v - 1) * f);
            return Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
        }
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float r = Tile(x, y, 4f, 3.1f) * .65f + Tile(x, y, 11f, 9.7f) * .35f;
                float g = Tile(x, y, 24f, 17.3f) * .6f + Tile(x, y, 57f, 41.1f) * .4f;
                float b = Tile(x, y, 23f, 71.9f) * .6f + Tile(x, y, 61f, 5.5f) * .4f;
                px[y * n + x] = new Color(r, g, b, 1);
            }
        t.SetPixels(px); t.Apply(true);
        return t;
    }
}
