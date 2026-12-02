using System.Collections.Generic;
using UnityEngine;

/// Shared runtime helpers: cached materials, primitive spawning, generated sprites and OnGUI text.
/// Every game builds its scene from code, so the project has no art assets to import.
public static class G
{
    static Material litBase, lineBase;
    static readonly Dictionary<Color, Material> litCache = new Dictionary<Color, Material>();

    /// Standard-shader material in a given colour (Resources/Lit.mat keeps the shader in the build).
    public static Material Mat(Color c)
    {
        if (litCache.TryGetValue(c, out var m) && m) return m;
        if (!litBase) litBase = Resources.Load<Material>("Lit");
        m = new Material(litBase) { color = c, enableInstancing = true };
        litCache[c] = m;
        return m;
    }

    /// Unlit vertex-colour material for LineRenderers.
    public static Material LineMat()
    {
        if (!lineBase) lineBase = Resources.Load<Material>("Line");
        return lineBase;
    }

    public static Color Hex(string hex)
    {
        ColorUtility.TryParseHtmlString(hex.StartsWith("#") ? hex : "#" + hex, out var c);
        return c;
    }

    public static GameObject Prim(PrimitiveType t, Vector3 pos, Vector3 scale, Color c, Transform parent = null, bool keepCollider = true)
    {
        var go = GameObject.CreatePrimitive(t);
        if (parent) go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        go.GetComponent<Renderer>().sharedMaterial = Mat(c);
        if (!keepCollider) Object.Destroy(go.GetComponent<Collider>());
        return go;
    }

    public static LineRenderer Line(Transform parent, Color c, float width, int points)
    {
        var go = new GameObject("Line");
        go.transform.SetParent(parent, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.sharedMaterial = LineMat();
        lr.startColor = lr.endColor = c;
        lr.startWidth = lr.endWidth = width;
        lr.positionCount = points;
        lr.useWorldSpace = true;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return lr;
    }

    // ---------- generated sprites ----------
    static Sprite square, circle;

    public static Sprite Square()
    {
        if (square) return square;
        var t = new Texture2D(4, 4) { filterMode = FilterMode.Point };
        var px = new Color[16]; for (int i = 0; i < 16; i++) px[i] = Color.white;
        t.SetPixels(px); t.Apply();
        return square = Sprite.Create(t, new Rect(0, 0, 4, 4), new Vector2(.5f, .5f), 4);   // 1x1 world unit
    }

    public static Sprite Circle()
    {
        if (circle) return circle;
        const int n = 64;
        var t = new Texture2D(n, n) { filterMode = FilterMode.Bilinear };
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float d = Vector2.Distance(new Vector2(x + .5f, y + .5f), new Vector2(n / 2f, n / 2f));
                t.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp01(n / 2f - d)));
            }
        t.Apply();
        return circle = Sprite.Create(t, new Rect(0, 0, n, n), new Vector2(.5f, .5f), n);  // 1 unit diameter
    }

    public static SpriteRenderer SpriteObj(string name, Sprite s, Vector2 pos, Vector2 size, Color c, Transform parent = null, int order = 0)
    {
        var go = new GameObject(name);
        if (parent) go.transform.SetParent(parent, false);
        go.transform.localPosition = pos;
        go.transform.localScale = new Vector3(size.x, size.y, 1);
        var sr = go.AddComponent<SpriteRenderer>();
        sr.sprite = s; sr.color = c; sr.sortingOrder = order;
        return sr;
    }

    // ---------- OnGUI text ----------
    static readonly Dictionary<int, GUIStyle> styles = new Dictionary<int, GUIStyle>();

    public static GUIStyle Style(int size, TextAnchor anchor = TextAnchor.UpperLeft)
    {
        int key = size * 16 + (int)anchor;
        if (styles.TryGetValue(key, out var s)) return s;
        s = new GUIStyle(GUI.skin.label) { fontSize = size, alignment = anchor, fontStyle = FontStyle.Bold, wordWrap = false };
        s.normal.textColor = Color.white;
        styles[key] = s;
        return s;
    }

    /// Text with a drop shadow, sized relative to screen height so it reads the same at any resolution.
    public static void Text(Rect r, string text, float relSize, TextAnchor anchor = TextAnchor.UpperLeft, Color? color = null)
    {
        var st = Style(Mathf.Max(10, Mathf.RoundToInt(Screen.height * relSize)), anchor);
        var old = st.normal.textColor;
        st.normal.textColor = new Color(0, 0, 0, .7f);
        GUI.Label(new Rect(r.x + 2, r.y + 2, r.width, r.height), text, st);
        st.normal.textColor = color ?? Color.white;
        GUI.Label(r, text, st);
        st.normal.textColor = old;
    }

    public static void Dim(float a = .6f)
    {
        var old = GUI.color; GUI.color = new Color(0, 0, 0, a);
        GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
        GUI.color = old;
    }

    public static void Bar(Rect r, float t, Color fill)
    {
        var old = GUI.color;
        GUI.color = new Color(0, 0, 0, .5f); GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = fill; GUI.DrawTexture(new Rect(r.x, r.y, r.width * Mathf.Clamp01(t), r.height), Texture2D.whiteTexture);
        GUI.color = old;
    }
}
