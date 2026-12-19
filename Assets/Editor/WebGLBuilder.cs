using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// One-click / command-line WebGL build. The game scene is generated here (a single GameObject carrying the
/// game's bootstrap component), so nothing in the scene is hand-authored.
///   Menu:  Build > WebGL
///   CLI:   Unity -batchmode -quit -projectPath <proj> -buildTarget WebGL -executeMethod WebGLBuilder.Build [-outDir <dir>]
public static class WebGLBuilder
{
    const string GameType = "SpeedRacerGame";
    const string Product = "Apex Line";
    const string ScenePath = "Assets/Scenes/Main.unity";

    [MenuItem("Build/Generate Scene")]
    public static void GenerateScene()
    {
        EnsureMaterials();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        // Fog on in the saved scene so the Standard shader keeps its fog variants; games configure it at runtime.
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        var type = System.Type.GetType(GameType + ", Assembly-CSharp");
        if (type == null) throw new System.Exception("Game type not found: " + GameType);
        new GameObject("Game", type);
        Directory.CreateDirectory("Assets/Scenes");
        EditorSceneManager.SaveScene(scene, ScenePath);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        AssetDatabase.SaveAssets();
    }

    static void EnsureMaterials()
    {
        Directory.CreateDirectory("Assets/Resources");
        URPSetup.Ensure();   // URP Lit / Line / sky materials live in Resources (see URPSetup)
    }

    /// Native macOS build (Metal, runs on the discrete GPU): the flagship tier of QUALITY_BAR.md.
    ///   CLI: Unity -batchmode -quit -projectPath <proj> -buildTarget OSXUniversal -executeMethod WebGLBuilder.BuildMac
    [MenuItem("Build/macOS")]
    public static void BuildMac()
    {
        URPSetup.Ensure();
        GenerateScene();
        PlayerSettings.companyName = "Prateek Kumar";
        PlayerSettings.productName = Product;
        PlayerSettings.SplashScreen.show = false;
        PlayerSettings.SplashScreen.showUnityLogo = false;
        PlayerSettings.runInBackground = true;
        PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;
        PlayerSettings.defaultIsNativeResolution = true;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneOSX, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneOSX, new[] { GraphicsDeviceType.Metal });
        string outPath = "Builds/Mac/" + Product.Replace(" ", "") + ".app";
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = outPath,
            target = BuildTarget.StandaloneOSX,
            options = BuildOptions.None,
        });
        Debug.Log($"[WebGLBuilder] {report.summary.result} → {outPath} ({report.summary.totalSize / 1024 / 1024} MB, {report.summary.totalErrors} errors)");
        if (Application.isBatchMode && report.summary.result != BuildResult.Succeeded) EditorApplication.Exit(1);
    }

    [MenuItem("Build/WebGL")]
    public static void Build()
    {
        string outDir = "Builds/WebGL";
        var args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "-outDir") outDir = args[i + 1];

        URPSetup.Ensure();
        GenerateScene();
        // Pass -buildTarget WebGL on the command line: switching targets inside this method reloads the domain mid-build.
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
            EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.WebGL, BuildTarget.WebGL);
        PlayerSettings.companyName = "Prateek Kumar";
        PlayerSettings.productName = Product;
        PlayerSettings.WebGL.template = "PROJECT:FullWindow";
        PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Gzip;
        PlayerSettings.WebGL.decompressionFallback = true;   // GitHub Pages serves .gz without Content-Encoding
        PlayerSettings.WebGL.dataCaching = true;
        // Hashed file names: each build gets new URLs, so a browser (or the Pages CDN) never pairs new code with a stale
        // cached .data file. That mismatch crashed start-up with "memory access out of bounds".
        PlayerSettings.WebGL.nameFilesAsHashes = true;
        if (Directory.Exists(outDir + "/Build")) Directory.Delete(outDir + "/Build", true);   // drop old hashed files
        PlayerSettings.runInBackground = true;
        PlayerSettings.SplashScreen.show = false;            // no Unity splash on start-up
        PlayerSettings.SplashScreen.showUnityLogo = false;

        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = outDir,
            target = BuildTarget.WebGL,
            options = BuildOptions.None,
        });
        Debug.Log($"[WebGLBuilder] {report.summary.result} → {outDir} ({report.summary.totalSize / 1024 / 1024} MB, {report.summary.totalErrors} errors)");
        if (Application.isBatchMode && report.summary.result != BuildResult.Succeeded) EditorApplication.Exit(1);
    }
}
