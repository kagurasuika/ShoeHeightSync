using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEngine;

namespace ShoeHeightSync
{
    /// <summary>
    /// What the avatar looks like while one particular object is worn, worked out from the MA menu items,
    /// object toggles, shape changers and blendshape syncs. Read-only: the scene is never touched.
    /// </summary>
    internal sealed class OutfitState
    {
        readonly Transform root;
        readonly Dictionary<GameObject, bool> active = new Dictionary<GameObject, bool>();
        readonly Dictionary<(SkinnedMeshRenderer, string), float> shapes = new Dictionary<(SkinnedMeshRenderer, string), float>();

        OutfitState(Transform root) => this.root = root;

        public bool SelfActive(GameObject go) => active.TryGetValue(go, out var on) ? on : go.activeSelf;

        public bool IsActive(Transform t)
        {
            for (; t && t != root; t = t.parent) if (!SelfActive(t.gameObject)) return false;
            return true;
        }

        public float Weight(SkinnedMeshRenderer skin, int index) =>
            shapes.TryGetValue((skin, skin.sharedMesh.GetBlendShapeName(index)), out var w) ? w : skin.GetBlendShapeWeight(index);

        /// <summary>The state in which <paramref name="worn"/> is visible. Null gives the avatar's default look.</summary>
        public static OutfitState For(Transform root, GameObject worn)
        {
            var plain = Solve(root, null);
            if (!worn || plain.IsActive(worn.transform)) return plain;

            // Menu items that switch on the object or something above it, the most specific one first.
            var items = root.GetComponentsInChildren<ModularAvatarObjectToggle>(true)
                .Where(t => !t.Inverted && t.Objects != null)
                .Select(t => (item: ItemOf(t.transform, root), depth: t.Objects.Where(o => o.Active)
                    .Select(o => o.Object?.Get(t)).Where(o => o && worn.transform.IsChildOf(o.transform))
                    .Select(o => Depth(o.transform)).DefaultIfEmpty(-1).Max()))
                .Where(x => x.item && x.depth >= 0).OrderBy(x => x.depth).Select(x => x.item).Distinct();
            foreach (var item in items)
            {
                var state = Solve(root, item);
                if (state.IsActive(worn.transform)) return state;
            }

            // Not driven by MA (hand-made animator, manual toggle): just switch its parents on.
            for (var t = worn.transform; t && t != root; t = t.parent) plain.active[t.gameObject] = true;
            plain.ApplyShapes(null);
            return plain;
        }

        static OutfitState Solve(Transform root, ModularAvatarMenuItem chosen)
        {
            var state = new OutfitState(root);
            var toggles = root.GetComponentsInChildren<ModularAvatarObjectToggle>(true);
            for (int pass = 0; pass < 5; pass++)
            {
                var next = new Dictionary<GameObject, bool>();
                foreach (var toggle in toggles)
                {
                    if (toggle.Objects == null || state.Applies(toggle, chosen) == toggle.Inverted) continue;
                    foreach (var o in toggle.Objects)
                    {
                        var go = o.Object?.Get(toggle);
                        if (go) next[go] = o.Active;
                    }
                }
                bool same = next.Count == state.active.Count && next.All(kv => state.active.TryGetValue(kv.Key, out var v) && v == kv.Value);
                if (same) break;
                state.active.Clear();
                foreach (var kv in next) state.active[kv.Key] = kv.Value;
            }
            state.ApplyShapes(chosen);
            return state;
        }

        void ApplyShapes(ModularAvatarMenuItem chosen)
        {
            shapes.Clear();
            var deleted = new HashSet<(SkinnedMeshRenderer, string)>(); // MA does not pass deletions on to synced meshes
            foreach (var changer in root.GetComponentsInChildren<ModularAvatarShapeChanger>(true))
            {
                if (changer.Shapes == null || Applies(changer, chosen) == changer.Inverted) continue;
                foreach (var s in changer.Shapes)
                {
                    var go = s?.Object?.Get(changer);
                    if (!go || !go.TryGetComponent(out SkinnedMeshRenderer skin) || string.IsNullOrEmpty(s.ShapeName)) continue;
                    bool delete = s.ChangeType == ShapeChangeType.Delete;
                    shapes[(skin, s.ShapeName)] = delete ? 100 : s.Value;
                    if (delete) deleted.Add((skin, s.ShapeName)); else deleted.Remove((skin, s.ShapeName));
                }
            }
            if (shapes.Count == 0) return;
            var syncs = root.GetComponentsInChildren<ModularAvatarBlendshapeSync>(true);
            for (int pass = 0; pass < 3; pass++)
            {
                bool changed = false;
                foreach (var sync in syncs)
                {
                    if (!sync.TryGetComponent(out SkinnedMeshRenderer target)) continue;
                    foreach (var b in sync.Bindings)
                    {
                        var source = b.ReferenceMesh?.Get(sync);
                        if (!source || !source.TryGetComponent(out SkinnedMeshRenderer from) || !shapes.TryGetValue((from, b.Blendshape), out var w) || deleted.Contains((from, b.Blendshape))) continue;
                        if (b.RemapCurveIsValid) w = Remap(b.RemapCurve, w);
                        var key = (target, string.IsNullOrWhiteSpace(b.LocalBlendshape) ? b.Blendshape : b.LocalBlendshape);
                        if (shapes.TryGetValue(key, out var old) && Mathf.Approximately(old, w)) continue;
                        shapes[key] = w; changed = true;
                    }
                }
                if (!changed) break;
            }
        }

        // Straight lines between the keys, as MA does it.
        static float Remap(AnimationCurve curve, float w)
        {
            if (curve == null || curve.length < 2) return w;
            int i = 0;
            while (i < curve.length - 2 && w > curve[i + 1].time) i++;
            Keyframe a = curve[i], b = curve[i + 1];
            return Mathf.Approximately(a.time, b.time) ? a.value : Mathf.LerpUnclamped(a.value, b.value, (w - a.time) / (b.time - a.time));
        }

        // MA's own rule: the nearest menu item must be on, and every object from the component up to the root must be active.
        bool Applies(Component rule, ModularAvatarMenuItem chosen)
        {
            var item = ItemOf(rule.transform, root);
            return (!item || IsOn(item, chosen)) && IsActive(rule.transform);
        }

        bool IsOn(ModularAvatarMenuItem item, ModularAvatarMenuItem chosen)
        {
            if (item == chosen) return true;
            string name = item.PortableControl.Parameter;
            if (chosen && !string.IsNullOrEmpty(name) && name == chosen.PortableControl.Parameter) return false;
            if (!string.IsNullOrEmpty(name))
                foreach (var list in root.GetComponentsInChildren<ModularAvatarParameters>(true))
                    foreach (var p in list.parameters)
                        if (!p.isPrefix && p.nameOrPrefix == name && p.HasDefaultValue)
                            return Mathf.Approximately(p.defaultValue, item.PortableControl.Value);
            return item.isDefault;
        }

        static ModularAvatarMenuItem ItemOf(Transform t, Transform root)
        {
            for (; t && t != root; t = t.parent)
                if (t.TryGetComponent(out ModularAvatarMenuItem item))
                    return item.PortableControl.Type == PortableControlType.Toggle || item.PortableControl.Type == PortableControlType.Button ? item : null;
            return null;
        }

        static int Depth(Transform t) { int d = 0; for (; t; t = t.parent) d++; return d; }
    }
}
