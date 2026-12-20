using System.Runtime.InteropServices;

/// Which browser the WebGL build runs in (Browser.jslib). False in the editor and native builds.
public static class Browser
{
#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")] static extern int BrowserIsSafari();
    static int safari = -1;
    public static bool IsSafari { get { if (safari < 0) safari = BrowserIsSafari(); return safari == 1; } }
#else
    public static bool IsSafari => false;
#endif
}
