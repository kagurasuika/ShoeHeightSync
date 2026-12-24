using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;
using Shoe = ShoeHeightSync.ShoeHeightConfig.Shoe;

namespace ShoeHeightSync
{
    internal enum Shot { Feet, Body, Eyes }

    /// <summary>
    /// Draws the avatar in one outfit, before and after, the way it stands in a world.
    /// Works on baked copies in a preview scene; the avatar itself is not posed, cloned or changed.
    /// </summary>
    internal sealed class Preview : IDisposable
    {
        /// <summary>What is done to the avatar: scaled about its origin, then lifted. The view ball ends up at viewY.</summary>
        public struct Fit
        {
            public float factor, lift, viewY;
            public float Y(float y) => factor * y + lift;

            public static Fit None(Footwear feet) => new Fit { factor = 1, viewY = feet.view.y };

            public static Fit For(ShoeHeightConfig cfg, Footwear feet, float drop)
            {
                if (cfg.method == ShoeHeightConfig.Method.Raise) return new Fit { factor = 1, lift = drop, viewY = feet.view.y + drop };
                float main = cfg.MainDrop(feet.root), view = feet.view.y + main, factor = Footwear.Factor(view, drop - main);
                return new Fit { factor = factor, lift = view * (1 - factor) + factor * main, viewY = view };
            }
        }

        sealed class Part { public Mesh mesh; public Matrix4x4 matrix; public bool owned; public Material[] materials; public float low, high; }
        sealed class LookData
        {
            public readonly List<Part> parts = new List<Part>();
            public float bottom = float.PositiveInfinity;
            public void Release() { foreach (var p in parts) if (p.owned) Object.DestroyImmediate(p.mesh); }
        }
        sealed class Frame
        {
            public RenderTexture texture;
            public (Fit, Shot, float, float) view;
            public long stamp;
            public void Release() { if (texture) { texture.Release(); Object.DestroyImmediate(texture); } }
        }

        readonly Footwear feet;
        readonly PreviewRenderUtility stage = new PreviewRenderUtility();
        readonly Material plain = new Material(Shader.Find("Standard")) { hideFlags = HideFlags.HideAndDontSave, color = new Color(0.6f, 0.6f, 0.62f) };
        // Fixed slots for the two panels. A camera drag must not allocate a new CPU texture per angle.
        readonly Dictionary<(GameObject, Renderer), LookData> looks = new Dictionary<(GameObject, Renderer), LookData>();
        readonly Dictionary<(GameObject, Renderer, bool), Frame> frames = new Dictionary<(GameObject, Renderer, bool), Frame>();
        long clock;

        public Preview(Footwear feet)
        {
            this.feet = feet;
            var cam = stage.camera;
            cam.orthographic = true; cam.nearClipPlane = 0.01f; cam.farClipPlane = 40;
            cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.23f, 0.24f, 0.26f);
            stage.lights[0].intensity = 1.0f; stage.lights[1].intensity = 0.4f;
            stage.ambientColor = new Color(0.45f, 0.45f, 0.45f);
        }

        public void Dispose()
        {
            foreach (var look in looks.Values) look.Release();
            foreach (var frame in frames.Values) frame.Release();
            frames.Clear(); looks.Clear();
            Object.DestroyImmediate(plain);
            stage.Cleanup();
        }

        internal float VisibleSole(Shoe shoe) => Look(shoe.Trigger, shoe.mesh).bottom;

        LookData Look(GameObject worn, Renderer selected)
        {
            var key = (worn, selected);
            if (looks.TryGetValue(key, out var look)) return look;
            look = new LookData();
            var state = OutfitState.For(feet.root, worn);
            try
            {
                foreach (var r in feet.root.GetComponentsInChildren<Renderer>(true))
                {
                    if (!r.enabled || !state.IsActive(r.transform) || Footwear.Stripped(r.transform)) continue;
                    // A fallback toggle can leave the default pumps on. Keep the requested pair, not the other outfit.
                    bool shoe = Footwear.IsShoe(r);
                    if (shoe && selected && Footwear.IsShoe(selected) && r != selected && r.transform.parent != selected.transform.parent) continue;
                    var baked = feet.baker.Bake(r, state);
                    if (baked == null) continue;
                    var (mesh, matrix, owned) = baked.Value;
                    var part = new Part { mesh = mesh, matrix = matrix, owned = owned, materials = r.sharedMaterials };
                    look.parts.Add(part);
                    var b = mesh.bounds; var e = b.extents;
                    float cy = matrix.MultiplyPoint3x4(b.center).y;
                    float ey = Mathf.Abs(matrix.m10)*e.x + Mathf.Abs(matrix.m11)*e.y + Mathf.Abs(matrix.m12)*e.z;
                    part.low = cy - ey; part.high = cy + ey;
                    if ((!shoe && r != selected) || !mesh.isReadable || part.materials.Length == 0) continue;
                    // Sample the rendered geometry, independently of saved height and bone-weight classification.
                    var vertices = mesh.vertices;
                    float reach = feet.view.y * .2f;
                    for (int sub = 0; sub < Mathf.Min(mesh.subMeshCount, part.materials.Length); sub++)
                        foreach (var index in mesh.GetIndices(sub))
                        {
                            var p = matrix.MultiplyPoint3x4(vertices[index]);
                            if (p.y >= look.bottom || p.y > Mathf.Max(feet.left.y, feet.right.y) + feet.view.y * .02f) continue;
                            var l = p - feet.left; var rr = p - feet.right;
                            if (Mathf.Min(l.x*l.x + l.z*l.z, rr.x*rr.x + rr.z*rr.z) <= reach*reach) look.bottom = p.y;
                        }
                }
                looks[key] = look;
                return look;
            }
            catch { look.Release(); throw; }
        }

        static float HalfHeight(Shot shot, float eye, float zoom) => eye * (shot == Shot.Feet ? 0.09f : shot == Shot.Body ? 0.62f : 0.1f) / zoom;

        Vector3 Centre(Shot shot)
        {
            float eye = feet.view.y;
            var stand = (feet.left + feet.right) / 2;
            return shot == Shot.Feet ? new Vector3(stand.x, 0.045f * eye, stand.z + 0.03f * eye) : shot == Shot.Body ? new Vector3(stand.x, 0.55f * eye, stand.z) : feet.view;
        }

        /// <summary>Height in the picture (0 top, 1 bottom) of a height above the ground.</summary>
        public float At(Shot shot, float zoom, float y) => 0.5f - (y - Centre(shot).y) / (2 * HalfHeight(shot, feet.view.y, zoom));

        /// <summary>Where the view ball is, in picture fractions. The aspect is width / height.</summary>
        public Vector2 Ball(Shot shot, float yaw, float zoom, float aspect, float viewY)
        {
            float x = (Quaternion.Inverse(Quaternion.Euler(0, yaw, 0)) * (feet.view - Centre(shot))).x;
            return new Vector2(0.5f + x / (2 * HalfHeight(shot, feet.view.y, zoom) * aspect), At(shot, zoom, viewY));
        }

        public Texture Draw(GameObject worn, Fit fit, Shot shot, float yaw, float zoom, int width, int height, Renderer selected = null, bool adjusted = false)
        {
            var key = (worn, selected, adjusted);
            var view = (fit, shot, yaw, zoom);
            if (!frames.TryGetValue(key, out var frame))
            {
                if (frames.Count >= 12)
                {
                    var oldest = default((GameObject, Renderer, bool)); long stamp = long.MaxValue;
                    foreach (var kv in frames) if (kv.Value.stamp < stamp) { stamp = kv.Value.stamp; oldest = kv.Key; }
                    frames[oldest].Release(); frames.Remove(oldest);
                }
                frames[key] = frame = new Frame();
            }
            frame.stamp = ++clock;
            if (frame.texture && frame.texture.width == width && frame.texture.height == height && frame.texture.IsCreated())
            {
                if (frame.view.Equals(view)) return frame.texture;
            }
            else
            {
                frame.Release();
                frame.texture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.HideAndDontSave, name = "ShoeHeightSync panel" };
            }
            var parts = Look(worn, selected).parts;
            float dpi = EditorGUIUtility.pixelsPerPoint;
            stage.BeginPreview(new Rect(0, 0, width / dpi, height / dpi), GUIStyle.none);
            Texture result;
            try
            {
                var cam = stage.camera;
                var turn = Quaternion.Euler(0, yaw, 0);
                cam.transform.SetPositionAndRotation(Centre(shot) - turn * Vector3.forward * 20, turn);
                cam.orthographicSize = HalfHeight(shot, feet.view.y, zoom);
                stage.lights[0].transform.rotation = turn * Quaternion.Euler(35, -30, 0);
                stage.lights[1].transform.rotation = turn * Quaternion.Euler(-20, 150, 0);
                var pivot = feet.armaturePivot;
                var move = Matrix4x4.TRS(new Vector3(pivot.x * (1 - fit.factor), fit.lift, pivot.z * (1 - fit.factor)), Quaternion.identity, Vector3.one * fit.factor);
                float centre = Centre(shot).y, radius = cam.orthographicSize + .025f;
                foreach (var p in parts)
                {
                    if (fit.Y(p.low) > centre + radius || fit.Y(p.high) < centre - radius || p.mesh.subMeshCount == 0) continue;
                    var model = move * p.matrix;
                    for (int i = 0; i < p.materials.Length; i++)
                        stage.DrawMesh(p.mesh, model, p.materials[i] ? p.materials[i] : plain, Mathf.Min(i, p.mesh.subMeshCount - 1));
                }
                stage.Render();
            }
            finally { result = stage.EndPreview(); }
            // EndPreview returns the stage's reusable surface. Keep separate GPU copies for the two panels.
            var active = RenderTexture.active;
            try { Graphics.Blit(result, frame.texture); }
            finally { RenderTexture.active = active; }
            frame.view = view;
            return frame.texture;
        }
    }
}
