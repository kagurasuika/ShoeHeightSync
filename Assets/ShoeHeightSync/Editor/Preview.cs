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

        sealed class Part { public Mesh mesh; public Matrix4x4 matrix; public bool owned; public Material[] materials; }

        readonly Footwear feet;
        readonly PreviewRenderUtility stage = new PreviewRenderUtility();
        readonly Material plain = new Material(Shader.Find("Standard")) { hideFlags = HideFlags.HideAndDontSave, color = new Color(0.6f, 0.6f, 0.62f) };
        readonly Dictionary<GameObject, List<Part>> looks = new Dictionary<GameObject, List<Part>>();
        readonly Dictionary<(GameObject, Fit, Shot, float, float, int, int), Texture2D> images = new Dictionary<(GameObject, Fit, Shot, float, float, int, int), Texture2D>();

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
            foreach (var look in looks.Values) foreach (var p in look) if (p.owned) Object.DestroyImmediate(p.mesh);
            Forget();
            Object.DestroyImmediate(plain);
            stage.Cleanup();
        }

        void Forget() { foreach (var t in images.Values) Object.DestroyImmediate(t); images.Clear(); }

        List<Part> Look(GameObject worn)
        {
            if (looks.TryGetValue(worn, out var parts)) return parts;
            looks[worn] = parts = new List<Part>();
            var state = OutfitState.For(feet.root, worn);
            foreach (var r in feet.root.GetComponentsInChildren<Renderer>(true))
            {
                if (!r.enabled || !state.IsActive(r.transform) || Footwear.Stripped(r.transform)) continue;
                var baked = feet.baker.Bake(r, state);
                if (baked != null) parts.Add(new Part { mesh = baked.Value.mesh, matrix = baked.Value.matrix, owned = baked.Value.owned, materials = r.sharedMaterials });
            }
            return parts;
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

        public Texture2D Draw(GameObject worn, Fit fit, Shot shot, float yaw, float zoom, int width, int height)
        {
            var key = (worn, fit, shot, yaw, zoom, width, height);
            if (images.TryGetValue(key, out var image) && image) return image;
            if (images.Count > 60) Forget();

            var parts = Look(worn);
            stage.BeginStaticPreview(new Rect(0, 0, width, height));
            var cam = stage.camera;
            var turn = Quaternion.Euler(0, yaw, 0);
            cam.transform.SetPositionAndRotation(Centre(shot) - turn * Vector3.forward * 20, turn);
            cam.orthographicSize = HalfHeight(shot, feet.view.y, zoom);
            stage.lights[0].transform.rotation = turn * Quaternion.Euler(35, -30, 0);
            stage.lights[1].transform.rotation = turn * Quaternion.Euler(-20, 150, 0);
            var pivot = feet.armaturePivot;
            var move = Matrix4x4.TRS(new Vector3(pivot.x * (1 - fit.factor), fit.lift, pivot.z * (1 - fit.factor)), Quaternion.identity, Vector3.one * fit.factor);
            foreach (var p in parts)
                for (int i = 0; i < p.materials.Length; i++) // missing materials still show the shape, in grey
                    stage.DrawMesh(p.mesh, move * p.matrix, p.materials[i] ? p.materials[i] : plain, Mathf.Min(i, p.mesh.subMeshCount - 1));
            stage.Render();
            image = stage.EndStaticPreview();
            image.hideFlags = HideFlags.HideAndDontSave;
            return images[key] = image;
        }
    }
}
