using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// Model loading for Apex Line (glTFast imports Assets/Resources/Models): the hero car "Azura" (Sketchfab, CC BY 4.0)
/// and the Poly Haven (CC0) concrete barrier and old tyre, decimated offline. The car is measured once, scaled to a
/// realistic length, stood on y = 0, and its wheel nodes are re-parented onto steer/spin pivots.
public static class RacerModels
{
    static readonly Dictionary<string, GameObject> prefabs = new Dictionary<string, GameObject>();
    static Material glass, glassOrange, blackPlastic, tailOn, tailOff;
    public static string Info = "";

    public class CarParts
    {
        public List<Renderer> tails = new List<Renderer>();
        public float wheelR = .36f;
    }

    static GameObject Prefab(string name)
    {
        if (!prefabs.TryGetValue(name, out var p)) { p = Resources.Load<GameObject>("Models/" + name); prefabs[name] = p; }
        return p;
    }

    public static bool Has(string model) => Prefab(model) != null;

    /// First mesh of a model (for chunk batching) and its bounds in model space.
    public static Mesh MeshOf(string model, out Bounds b)
    {
        b = new Bounds();
        var p = Prefab(model);
        if (!p) return null;
        var mf = p.GetComponentInChildren<MeshFilter>();
        if (!mf || !mf.sharedMesh) return null;
        b = mf.sharedMesh.bounds;
        return mf.sharedMesh;
    }

    static Bounds WorldBounds(Transform root, System.Func<Renderer, bool> use)
    {
        bool first = true; Bounds b = new Bounds();
        foreach (var r in root.GetComponentsInChildren<Renderer>())
        {
            if (!use(r)) continue;
            if (first) { b = r.bounds; first = false; } else b.Encapsulate(r.bounds);
        }
        return b;
    }

    static bool UnderShadow(Renderer r) => r.transform.name.StartsWith("Shadow") || (r.transform.parent && r.transform.parent.name == "Shadow");

    /// Azura at `length` metres, facing +Z, wheels appended to `wheels`. Returns null if the model is missing.
    public static Transform Car(Transform parent, Color paint, float length, List<(Transform pivot, Transform wheel, bool front)> wheels, CarParts parts)
    {
        var prefab = Prefab("Azura");
        if (!prefab) return null;
        var go = Object.Instantiate(prefab);
        foreach (var col in go.GetComponentsInChildren<Collider>()) Object.Destroy(col);
        go.transform.position = Vector3.zero; go.transform.rotation = Quaternion.identity;

        // The FBX-derived model may be lying on any axis: pick the 90-degree turn that makes the body longest along Z,
        // shortest along Y (it is a low coupe), with the wheels below the body centre.
        Vector3 WheelsMid()
        {
            Vector3 sum = Vector3.zero; int n = 0;
            foreach (var t in go.GetComponentsInChildren<Transform>())
                if (t.name.Length == 5 && t.name.StartsWith("WH_")) { sum += WorldBounds(t, _ => true).center; n++; }
            return n > 0 ? sum / n : Vector3.zero;
        }
        Bounds b = default; bool found = false;
        for (int rx = 0; rx < 4; rx++) for (int ry = 0; ry < 4; ry++) for (int rz = 0; rz < 4; rz++)
        {
            go.transform.rotation = Quaternion.Euler(rx * 90, ry * 90, rz * 90);
            b = WorldBounds(go.transform, r => !UnderShadow(r));
            if (b.size.z > b.size.x * 1.2f && b.size.x > b.size.y && WheelsMid().y < b.center.y) { rx = ry = rz = 9; found = true; }
        }
        if (!found) go.transform.rotation = Quaternion.identity;
        b = WorldBounds(go.transform, r => !UnderShadow(r));
        float s = length / b.size.z;

        var root = new GameObject("Azura").transform;
        root.SetParent(parent, false);
        var holder = new GameObject("Scale").transform;
        holder.SetParent(root, false);
        holder.localScale = Vector3.one * s;
        holder.localPosition = new Vector3(-b.center.x * s, -b.min.y * s + .02f, -b.center.z * s);
        go.transform.SetParent(holder, false);   // keeps the 90 degree yaw (local rotation) and origin position

        // which way is front? WH_F* are the front wheels; turn the whole car if they sit at -Z
        Vector3 Centre(string n)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>()) if (t.name == n) { var wb = WorldBounds(t, _ => true); return parent.InverseTransformPoint(wb.center); }
            return Vector3.zero;
        }
        if (Centre("WH_FL").z + Centre("WH_FR").z < Centre("WH_RL").z + Centre("WH_RR").z) root.localRotation = Quaternion.Euler(0, 180, 0);

        EnsureMats();
        var body = Look.Pbr(null, null, Vector2.one, .82f, paint, .35f);
        foreach (var r in go.GetComponentsInChildren<Renderer>())
        {
            var mats = r.sharedMaterials;
            bool isShadow = UnderShadow(r), transparent = false;
            for (int i = 0; i < mats.Length; i++)
            {
                string mn = mats[i] ? mats[i].name : "";
                if (mn.Contains("Azura_Body")) mats[i] = body;
                else if (mn.Contains("Azura_Black") || mn.Contains("Azura_Plastic")) mats[i] = blackPlastic;
                else if (mn.Contains("Glass_Red")) { mats[i] = tailOff; parts.tails.Add(r); transparent = true; }
                else if (mn.Contains("Glass_Orange")) { mats[i] = glassOrange; transparent = true; }
                else if (mn.Contains("Azura_Glass")) { if (r.name.StartsWith("Details")) { mats[i] = tailOff; parts.tails.Add(r); } else mats[i] = glass; transparent = true; }
            }
            r.sharedMaterials = mats;
            r.shadowCastingMode = (isShadow || transparent) ? ShadowCastingMode.Off : ShadowCastingMode.On;
            r.receiveShadows = !isShadow && !transparent;
        }

        foreach (var t in go.GetComponentsInChildren<Transform>())
        {
            if (!(t.name.Length == 5 && t.name.StartsWith("WH_"))) continue;
            var wb = WorldBounds(t, _ => true);
            var c = parent.InverseTransformPoint(wb.center);
            parts.wheelR = Mathf.Min(wb.extents.y, wb.extents.z);
            var pivot = new GameObject("WheelPivot").transform; pivot.SetParent(parent, false); pivot.localPosition = c;
            var spin = new GameObject("Spin").transform; spin.SetParent(pivot, false);
            t.SetParent(spin, true);
            wheels.Add((pivot, spin, c.z > 0f));
            Merge(t.GetComponentsInChildren<Renderer>(), spin, "WheelMerged");
        }
        // everything opaque on the body becomes one renderer with a submesh per material: far fewer draw calls (WebGL is draw-call bound)
        var body0 = new List<Renderer>();
        foreach (var r in go.GetComponentsInChildren<Renderer>())
        {
            if (UnderShadow(r) || parts.tails.Contains(r)) continue;
            bool opaque = true;
            foreach (var m in r.sharedMaterials) if (m == glass || m == glassOrange || m == tailOff) opaque = false;
            if (opaque) body0.Add(r);
        }
        Merge(body0.ToArray(), root, "BodyMerged");
        return root;
    }

    /// Combine `rs` (all readable) into one mesh with one submesh per distinct material, rendered by a new child of `space`.
    static void Merge(Renderer[] rs, Transform space, string name)
    {
        var groups = new Dictionary<Material, List<CombineInstance>>();
        foreach (var r in rs)
        {
            var mf = r.GetComponent<MeshFilter>();
            if (!mf || !mf.sharedMesh) continue;
            if (!mf.sharedMesh.isReadable) { Info += " unreadable:" + name; return; }
            var mats = r.sharedMaterials;
            for (int i = 0; i < mats.Length && i < mf.sharedMesh.subMeshCount; i++)
            {
                if (!groups.TryGetValue(mats[i], out var l)) groups[mats[i]] = l = new List<CombineInstance>();
                l.Add(new CombineInstance { mesh = mf.sharedMesh, subMeshIndex = i, transform = space.worldToLocalMatrix * mf.transform.localToWorldMatrix });
            }
        }
        if (groups.Count == 0) return;
        var parts = new List<CombineInstance>(); var matList = new List<Material>();
        foreach (var kv in groups)
        {
            var m = new Mesh { indexFormat = IndexFormat.UInt32 };
            m.CombineMeshes(kv.Value.ToArray(), true, true);
            parts.Add(new CombineInstance { mesh = m, subMeshIndex = 0, transform = Matrix4x4.identity });
            matList.Add(kv.Key);
        }
        var final = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
        final.CombineMeshes(parts.ToArray(), false, false);
        final.RecalculateBounds();
        var go = new GameObject(name);
        go.transform.SetParent(space, false);
        go.AddComponent<MeshFilter>().sharedMesh = final;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = matList.ToArray();
        mr.shadowCastingMode = ShadowCastingMode.On; mr.receiveShadows = true;
        foreach (var r in rs) { var mf = r.GetComponent<MeshFilter>(); Object.Destroy(r); if (mf) Object.Destroy(mf); }
        Info += " merged:" + name + "=" + matList.Count;
    }

    static void EnsureMats()
    {
        if (glass) return;
        var tr = Resources.Load<Material>("LitTransparent");
        Material T(Color c, float smooth, float metal)
        {
            var m = new Material(tr) { enableInstancing = true };
            m.SetColor("_BaseColor", c); m.SetFloat("_Smoothness", smooth); m.SetFloat("_Metallic", metal);
            return m;
        }
        glass = T(new Color(.015f, .02f, .028f, .78f), .97f, .9f);
        glassOrange = T(new Color(.5f, .12f, .0f, .8f), .9f, .2f);
        tailOff = Look.Emissive(new Color(1f, .04f, .05f), 1.6f);   // night: tail lights always glow, brighter on the brakes
        tailOn = Look.Emissive(new Color(1f, .04f, .06f), 9f);
        blackPlastic = Look.Pbr(null, null, Vector2.one, .45f, new Color(.025f, .025f, .028f), .1f);
    }

    public static Material TailOn { get { EnsureMats(); return tailOn; } }
    public static Material TailOff { get { EnsureMats(); return tailOff; } }
}
