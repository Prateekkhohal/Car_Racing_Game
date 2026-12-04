using System.Collections.Generic;
using UnityEngine;

/// Sketchfab models for Speed Racer (Assets/Resources/Models, imported by glTFast). Each model is normalised to the
/// size and pivot of the old primitive: centred on x/z, standing on y = 0, forward along +Z, colliders removed, and
/// materials swapped for palette colours. Every method returns null when a model is missing, so callers fall back
/// to the procedural mesh.
public static class RacerModels
{
    static readonly Dictionary<string, GameObject> prefabs = new Dictionary<string, GameObject>();

    static GameObject Prefab(string name)
    {
        if (!prefabs.TryGetValue(name, out var p))
        {
            p = Resources.Load<GameObject>("Models/" + name);
            prefabs[name] = p;   // cache misses too, so a missing file costs one lookup
        }
        return p;
    }

    /// Generic low-poly car, tinted per racer. Length (z) is fitted to 4.2 m, the old body's length.
    public static Transform Car(Transform parent, Color body) =>
        Build("RacerCar", "CarModel", parent, Vector3.zero, 4.2f, true, true, n => CarPaint(n, body));

    /// Low-poly pine. Height is fitted to 4.4 m times the scale, as the procedural pine was.
    public static Transform Pine(Vector3 pos, float scale, Transform parent) =>
        Build("RacerPine", "PineModel", parent, pos, 4.4f * scale, false, false, PinePaint);

    public static Transform Rock(Vector3 pos, float height, Transform parent) =>
        Build("RacerRock", "RockModel", parent, pos, height, false, false, RockPaint);

    static Transform Build(string model, string name, Transform parent, Vector3 pos, float fit, bool byLength, bool orient,
        System.Func<string, Color> paint)
    {
        var prefab = Prefab(model);
        if (!prefab) return null;

        // Measured at the world origin with identity transforms, so renderer bounds are in model space.
        var go = Object.Instantiate(prefab);
        if (go.GetComponentsInChildren<Renderer>().Length == 0) { Object.Destroy(go); return null; }
        var b = BoundsOf(go);
        float span = byLength ? Mathf.Max(b.size.x, b.size.z) : b.size.y;
        float s = fit / Mathf.Max(span, 1e-4f);
        // long axis across X means the model lies sideways: turn it so its length runs along Z
        Quaternion yaw = orient && b.size.x > b.size.z ? Quaternion.Euler(0, 90, 0) : Quaternion.identity;
        bool flip = orient && FacesMinusZ(go, b, yaw);
        Quaternion rot = (flip ? Quaternion.Euler(0, 180, 0) : Quaternion.identity) * yaw;

        var root = new GameObject(name).transform;
        root.SetParent(parent, false);
        root.localPosition = pos;
        var holder = new GameObject("Scale").transform;
        holder.SetParent(root, false);
        holder.localRotation = rot;
        holder.localScale = Vector3.one * s;
        go.transform.SetParent(holder, false);

        // after scale and turn, centre the model on x/z and stand it on y = 0
        Vector3 c = holder.localRotation * (b.center * s);
        holder.localPosition = new Vector3(-c.x, -b.min.y * s, -c.z);

        foreach (var r in go.GetComponentsInChildren<Renderer>())
        {
            var mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length; i++)
                mats[i] = G.Mat(paint(mats[i] ? mats[i].name.ToLowerInvariant() : ""));   // cached, one per colour
            r.sharedMaterials = mats;
        }
        foreach (var col in go.GetComponentsInChildren<Collider>()) Object.Destroy(col);
        return root;
    }

    static Bounds BoundsOf(GameObject go)
    {
        var rs = go.GetComponentsInChildren<Renderer>();
        var b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
        return b;
    }

    /// Cars carry their roof toward the rear, so the taller back half is the rear. True when the front is at -Z.
    static bool FacesMinusZ(GameObject go, Bounds b, Quaternion yaw)
    {
        float hi = b.min.y + b.size.y * .6f, sum = 0f;
        int n = 0;
        foreach (var mf in go.GetComponentsInChildren<MeshFilter>())
        {
            var m = mf.sharedMesh;
            if (!m || !m.isReadable) continue;
            foreach (var v in m.vertices)
            {
                var w = yaw * (mf.transform.TransformPoint(v) - b.center);
                if (w.y > hi - b.center.y) { sum += w.z; n++; }
            }
        }
        return n > 0 && sum > 0f;
    }

    /// Bounds of a built model's renderers in the local space of `root` (call while root has identity transform).
    /// Used to anchor brake lights to the real rear of the body.
    public static Bounds LocalBounds(Transform root)
    {
        var rs = root.GetComponentsInChildren<Renderer>();
        bool first = true;
        Bounds r = new Bounds();
        foreach (var rd in rs)
        {
            var wb = rd.bounds;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
                var p = root.InverseTransformPoint(wb.min + Vector3.Scale(corner, wb.size));
                if (first) { r = new Bounds(p, Vector3.zero); first = false; }
                else r.Encapsulate(p);
            }
        }
        return r;
    }

    static Color CarPaint(string n, Color body)
    {
        if (n.Contains("glass") || n.Contains("window")) return G.Hex("1e2a4a");
        if (n.Contains("tire") || n.Contains("tyre") || n.Contains("wheel") || n.Contains("rubber") || n.Contains("black") || n.Contains("rim"))
            return G.Hex("1b1530");
        return body;
    }

    static Color PinePaint(string n) => n.Contains("bark") || n.Contains("trunk") || n.Contains("wood") ? G.Hex("6b4a2b") : G.Hex("2f6b4a");

    static Color RockPaint(string n) => G.Hex("5b5673");
}
