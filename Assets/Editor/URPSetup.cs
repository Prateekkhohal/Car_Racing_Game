using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// Puts the project on URP from code (the scenes are code-generated, so the pipeline is too). Run before every
/// build by WebGLBuilder.Build; safe to run repeatedly. Creates:
///   Assets/Settings/URP.asset + URP_Renderer.asset  (the pipeline, tuned for WebGL)
///   Assets/Resources/Lit*.mat                       (URP Lit bases; each keyword combo the games use at runtime
///                                                    must exist on a material in the build or URP strips it)
/// Runtime tuning (quality tier, adaptive resolution, post FX) lives in Common/Look.cs.
public static class URPSetup
{
    const string Dir = "Assets/Settings";
    const string AssetPath = Dir + "/URP.asset", RendererPath = Dir + "/URP_Renderer.asset";

    [MenuItem("Build/Setup URP")]
    public static void Ensure()
    {
        Directory.CreateDirectory(Dir);
        Directory.CreateDirectory("Assets/Resources");

        var rd = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererPath);
        if (!rd)
        {
            rd = ScriptableObject.CreateInstance<UniversalRendererData>();
            // PostProcessData.GetDefaultPostProcessData is internal in URP 17: call it by reflection.
            rd.postProcessData = (PostProcessData)typeof(PostProcessData).GetMethod("GetDefaultPostProcessData",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                .Invoke(null, null);
            AssetDatabase.CreateAsset(rd, RendererPath);
        }
        rd.renderingMode = RenderingMode.Forward;
        EditorUtility.SetDirty(rd);

        var a = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(AssetPath);
        if (!a)
        {
            a = UniversalRenderPipelineAsset.Create(rd);
            AssetDatabase.CreateAsset(a, AssetPath);
        }
        a.supportsHDR = true;
        a.msaaSampleCount = 1;                 // FXAA/SMAA instead: MSAA is the biggest fill-rate cost on integrated GPUs
        a.renderScale = 1f;                    // lowered at runtime by Look.Adaptive when frames run long
        a.upscalingFilter = UpscalingFilterSelection.Linear;
        a.useSRPBatcher = true;
        a.supportsCameraDepthTexture = false;
        a.supportsCameraOpaqueTexture = false;
        a.shadowDistance = 60f;
        a.shadowCascadeCount = 2;
        a.mainLightShadowmapResolution = 2048;
        a.maxAdditionalLightsCount = 4;
        var so = new SerializedObject(a);
        Set(so, "m_SoftShadowsSupported", true);
        Set(so, "m_AdditionalLightsRenderingMode", (int)LightRenderingMode.PerPixel);
        Set(so, "m_MainLightShadowsSupported", true);
        Set(so, "m_AdditionalLightShadowsSupported", false);
        Set(so, "m_ReflectionProbeBlending", true);
        Set(so, "m_ReflectionProbeBoxProjection", true);
        Set(so, "m_ColorGradingMode", 1);      // HDR grading: ACES tonemapping in the uber pass
        Set(so, "m_ColorGradingLutSize", 32);
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(a);

        GraphicsSettings.defaultRenderPipeline = a;
        int keep = QualitySettings.GetQualityLevel();
        for (int i = 0; i < QualitySettings.names.Length; i++)
        {
            QualitySettings.SetQualityLevel(i, false);
            QualitySettings.renderPipeline = a;
        }
        QualitySettings.SetQualityLevel(keep, false);

        // Material bases. Lit = plain colour; LitTex = albedo + normal map; LitEmissive = glow (muzzle, lamps, HUD bits).
        var lit = Shader.Find("Universal Render Pipeline/Lit");
        MakeMat("Assets/Resources/Lit.mat", lit, m => { m.SetFloat("_Smoothness", .35f); });
        MakeMat("Assets/Resources/LitTex.mat", lit, m =>
        {
            m.SetFloat("_Smoothness", .4f);
            m.SetTexture("_BumpMap", Texture2D.normalTexture);
            m.EnableKeyword("_NORMALMAP");
        });
        MakeMat("Assets/Resources/LitEmissive.mat", lit, m =>
        {
            m.SetColor("_EmissionColor", Color.white);
            m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        });
        MakeMat("Assets/Resources/LitTransparent.mat", lit, m =>
        {
            m.SetFloat("_Surface", 1); m.SetFloat("_Blend", 0);
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0); m.renderQueue = (int)RenderQueue.Transparent;
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.SetOverrideTag("RenderType", "Transparent");
        });
        // Alpha-tested double-sided Lit (foliage cards, flags). Keywords must exist on a Resources material or URP strips them.
        MakeMat("Assets/Resources/LitCutout.mat", lit, m =>
        {
            m.SetFloat("_AlphaClip", 1); m.SetFloat("_Cutoff", .5f); m.SetFloat("_Cull", 0); m.SetFloat("_Smoothness", .15f);
            m.EnableKeyword("_ALPHATEST_ON");
            m.renderQueue = (int)RenderQueue.AlphaTest;
            m.SetOverrideTag("RenderType", "TransparentCutout");
        });
        // Lit with a tiled detail albedo + detail normal over a large-scale base map: terrain without visible tiling.
        MakeMat("Assets/Resources/LitDetail.mat", lit, m =>
        {
            m.SetFloat("_Smoothness", .12f);
            m.EnableKeyword("_DETAIL_MULX2");
        });
        if (!File.Exists("Assets/Resources/Line.mat"))
            AssetDatabase.CreateAsset(new Material(Shader.Find("Sprites/Default")), "Assets/Resources/Line.mat");
        var glowShader = Shader.Find("ApexLine/Glow");   // additive glow (light pools, wet streaks, cones, rain)
        if (glowShader) MakeMat("Assets/Resources/Glow.mat", glowShader, m => { });
        var wetShader = Shader.Find("ApexLine/WetReflect");   // planar reflection overlay on the wet track
        if (wetShader) MakeMat("Assets/Resources/WetReflect.mat", wetShader, m => { });
        var bbShader = Shader.Find("ApexLine/GlowBillboard");   // floodlight halos
        if (bbShader) MakeMat("Assets/Resources/GlowBillboard.mat", bbShader, m => { });
        var skyShader = Shader.Find("Skybox/Panoramic");
        if (skyShader) MakeMat("Assets/Resources/SkyPanoramic.mat", skyShader, m => { });

        // glTFast picks its shaders at import time: reimport models once after the switch so they use the URP graphs.
        const string marker = Dir + "/.models_urp";
        if (!File.Exists(marker) && AssetDatabase.IsValidFolder("Assets/Resources/Models"))
        {
            AssetDatabase.ImportAsset("Assets/Resources/Models", ImportAssetOptions.ImportRecursive | ImportAssetOptions.ForceUpdate);
            File.WriteAllText(marker, "models reimported under URP");
        }
        AssetDatabase.SaveAssets();
        Debug.Log("[URPSetup] URP active: " + (GraphicsSettings.currentRenderPipeline ? GraphicsSettings.currentRenderPipeline.name : "none"));
    }

    static void Set(SerializedObject so, string prop, bool v) { var p = so.FindProperty(prop); if (p != null) p.boolValue = v; else Debug.LogWarning("[URPSetup] no " + prop); }
    static void Set(SerializedObject so, string prop, int v) { var p = so.FindProperty(prop); if (p != null) p.intValue = v; else Debug.LogWarning("[URPSetup] no " + prop); }

    static void MakeMat(string path, Shader shader, System.Action<Material> init)
    {
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m && m.shader == shader) return;
        if (m) AssetDatabase.DeleteAsset(path);
        m = new Material(shader) { enableInstancing = true };
        init(m);
        AssetDatabase.CreateAsset(m, path);
    }
}
