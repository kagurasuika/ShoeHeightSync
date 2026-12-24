using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.modular_avatar.core;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using Object = UnityEngine.Object;

namespace ShoeHeightSync
{
    /// <summary>Bakes renderers in the avatar's rest pose with a given outfit state, in avatar space.</summary>
    internal sealed class Baker : IDisposable
    {
        readonly Matrix4x4 toAvatar;
        readonly Scene scene = EditorSceneManager.NewPreviewScene();

        public Baker(Matrix4x4 toAvatar) => this.toAvatar = toAvatar;

        /// <summary>World to avatar space: metres from the root, without its scale. ViewPosition is stored the same way.</summary>
        public static Matrix4x4 AvatarSpace(Transform root) => Matrix4x4.TRS(root.position, root.rotation, Vector3.one).inverse;

        /// <returns>A mesh plus its matrix to avatar space, or null. <c>owned</c> meshes must be destroyed by the caller.</returns>
        public (Mesh mesh, Matrix4x4 matrix, bool owned)? Bake(Renderer r, OutfitState state, Func<string, bool> zeroShape = null)
        {
            if (r is MeshRenderer)
                return r.TryGetComponent(out MeshFilter f) && f.sharedMesh
                    ? (f.sharedMesh, toAvatar * r.transform.localToWorldMatrix, false) : ((Mesh, Matrix4x4, bool)?)null;
            if (!(r is SkinnedMeshRenderer src) || !src.sharedMesh || src.sharedMesh.vertexCount == 0) return null;

            // A bare renderer that borrows the original bones: no avatar scripts are cloned and no weights change in the scene.
            var go = new GameObject("bake") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                SceneManager.MoveGameObjectToScene(go, scene);
                go.transform.SetPositionAndRotation(src.transform.position, src.transform.rotation);
                go.transform.localScale = src.transform.lossyScale;
                var skin = go.AddComponent<SkinnedMeshRenderer>();
                skin.enabled = false; skin.sharedMesh = src.sharedMesh; skin.bones = src.bones; skin.rootBone = src.rootBone; skin.quality = SkinQuality.Bone4;
                for (int i = 0; i < src.sharedMesh.blendShapeCount; i++)
                {
                    float w = zeroShape != null && zeroShape(src.sharedMesh.GetBlendShapeName(i)) ? 0 : state.Weight(src, i);
                    if (w != 0) skin.SetBlendShapeWeight(i, w);
                }
                var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                skin.BakeMesh(mesh, true);
                return (mesh, toAvatar * go.transform.localToWorldMatrix, true);
            }
            finally { Object.DestroyImmediate(go); }
        }

        public void Dispose() => EditorSceneManager.ClosePreviewScene(scene);
    }

    /// <summary>Finds the feet and everything worn on them, and measures how deep the soles sit.</summary>
    internal sealed class Footwear : IDisposable
    {
        public const float MinDrop = 0.0015f, MinAdjust = 0.0002f;
        static readonly Regex ShoeName = new Regex(@"shoe|shose|boot|heel|loafer|sneaker|pumps?\b|slipper|sandal|footwear|stiletto|geta|zori|mule|靴(?!下)|鞋|草履|下駄|シューズ|ヒール|ブーツ|パンプス|サンダル|スニーカー|신발|구두|부츠", RegexOptions.IgnoreCase);
        static readonly Regex LegwearName = new Regex(@"stocking|sock|tights?|taitu|taitsu|pantyhose|hosiery|garter|legging|ニーソ|靴下|タイツ|ストッキング|ソックス|袜|襪|连裤|스타킹|양말", RegexOptions.IgnoreCase);
        static string MeshName(Renderer r) => r is SkinnedMeshRenderer s && s.sharedMesh ? s.sharedMesh.name :
            r.TryGetComponent(out MeshFilter filter) && filter.sharedMesh ? filter.sharedMesh.name : "";
        // Mesh/object names only: a boot can share a material atlas with stockings.
        internal static bool IsLegwear(Renderer r) => r && (LegwearName.IsMatch(r.name) ||
            (!ShoeName.IsMatch(r.name) && LegwearName.IsMatch(MeshName(r))));
        internal static bool IsShoe(Renderer r) => r && !IsLegwear(r) && (ShoeName.IsMatch(r.name) || ShoeName.IsMatch(MeshName(r)));
        internal static bool LegacySock(ShoeHeightConfig.Shoe s) => !s.addedByHand && !s.manual && !s.trigger &&
            Mathf.Approximately(s.trimMm, 0) && IsLegwear(s.mesh);
        static readonly Regex FootShape = new Regex(@"heel|tiptoe|toe|foot|feet|shoe|shrink|hide|ヒール|つま先|足|踮|鞋|靴", RegexOptions.IgnoreCase);
        static readonly Regex FootBone = new Regex(@"foot|toe|ankle|足首|つま先", RegexOptions.IgnoreCase);

        public readonly Transform root, armature, leftFoot, rightFoot;
        public readonly Vector3 view;
        /// <summary>Height of the floor above the avatar origin. Not 0 only when the avatar already has an MA Floor Adjuster.</summary>
        public readonly float floor;
        /// <summary>Sole of the bare foot, or NaN when the avatar has no bare-foot mesh. Shown for reference; the ground is the avatar origin.</summary>
        public float barefootY { get; private set; }
        public readonly float eyeY;
        public readonly Baker baker;
        readonly HashSet<Transform> footBones = new HashSet<Transform>();
        public readonly Vector3 left, right, armaturePivot;

        public sealed class Found { public Renderer mesh; public float dropMm; public bool recommended; public string note; }

        public Footwear(VRCAvatarDescriptor avatar)
        {
            if (!avatar) throw new InvalidOperationException("请选择带 VRC Avatar Descriptor 的模型。");
            root = avatar.transform;
            var adjuster = Adjuster(root);
            floor = adjuster ? Baker.AvatarSpace(root).MultiplyPoint3x4(adjuster.transform.position).y : 0;
            view = avatar.ViewPosition - Vector3.up * floor;
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.isHuman) throw new InvalidOperationException("模型不是 Humanoid，无法识别脚骨。");
            armature = Armature(animator);
            leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot); rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            if (!armature || !leftFoot || !rightFoot) throw new InvalidOperationException("没有找到独立的骨架根节点或脚骨。");
            if (view.y < 0.05f) throw new InvalidOperationException("视角球高度异常，请先在 Avatar Descriptor 里设置好视角。");
            var toAvatar = Matrix4x4.Translate(Vector3.down * floor) * Baker.AvatarSpace(root);
            left = toAvatar.MultiplyPoint3x4(leftFoot.position); right = toAvatar.MultiplyPoint3x4(rightFoot.position);
            Transform le = animator.GetBoneTransform(HumanBodyBones.LeftEye), re = animator.GetBoneTransform(HumanBodyBones.RightEye);
            eyeY = le && re ? toAvatar.MultiplyPoint3x4((le.position + re.position) / 2).y : view.y;
            armaturePivot = toAvatar.MultiplyPoint3x4(armature.position);
            CollectFootBones();
            baker = new Baker(toAvatar);
            MeasureBarefoot();
        }

        public void Dispose() => baker.Dispose();

        /// <summary>The one active MA Floor Adjuster, or null. MA ignores them all when there are several.</summary>
        public static ModularAvatarFloorAdjuster Adjuster(Transform root)
        {
            var all = root.GetComponentsInChildren<ModularAvatarFloorAdjuster>(false);
            return all.Length == 1 ? all[0] : null;
        }

        /// <summary>The top-level object that holds the hips. Scaling anything lower would fight the IK.</summary>
        public static Transform Armature(Animator animator)
        {
            var t = animator.GetBoneTransform(HumanBodyBones.Hips);
            if (!t || t.parent == animator.transform) return null;
            while (t.parent && t.parent != animator.transform) t = t.parent;
            return t.parent ? t : null;
        }

        void CollectFootBones()
        {
            void Add(Transform bone) { foreach (var t in bone.GetComponentsInChildren<Transform>(true)) footBones.Add(t); }
            Add(leftFoot); Add(rightFoot);
            foreach (var merge in root.GetComponentsInChildren<ModularAvatarMergeArmature>(true))
            {
                var pairs = merge.GetBonesMapping();
                if (pairs == null) continue;
                foreach (var (bone, worn) in pairs) if (bone && worn && footBones.Contains(bone)) Add(worn);
            }
        }

        bool OnFoot(Transform bone) => bone && (footBones.Contains(bone) || (!bone.IsChildOf(armature) && FootBone.IsMatch(bone.name)));

        /// <summary>Lowest vertex that belongs to a foot, or +inf. Hems, tails and coats that merely hang low are ignored.</summary>
        float SoleY(Renderer r, OutfitState state, out int count, Func<string, bool> zeroShape = null)
        {
            count = 0;
            var baked = baker.Bake(r, state, zeroShape);
            if (baked == null) return float.PositiveInfinity;
            var (mesh, matrix, owned) = baked.Value;
            try
            {
                Vector3[] points;
                bool[] foot = null;
                if (r is SkinnedMeshRenderer skin)
                {
                    points = mesh.vertices;
                    if (skin.sharedMesh.isReadable) foot = FootVertices(skin);
                }
                else
                {
                    if (!mesh.isReadable) return float.PositiveInfinity;
                    points = mesh.vertices;
                    if (!r.transform.GetComponentsInParent<Transform>(true).Any(OnFoot)) return float.PositiveInfinity;
                }
                float limit = Mathf.Max(left.y, right.y) + 0.02f * view.y, reach = 0.2f * view.y, low = float.PositiveInfinity;
                for (int i = 0; i < points.Length; i++)
                {
                    if (foot != null && !foot[i]) continue;
                    var p = matrix.MultiplyPoint3x4(points[i]);
                    if (p.y > limit || Mathf.Min(Flat(p, left), Flat(p, right)) > reach) continue;
                    count++; if (p.y < low) low = p.y;
                }
                return low;
            }
            finally { if (owned) Object.DestroyImmediate(mesh); }
        }

        static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        bool[] FootVertices(SkinnedMeshRenderer skin)
        {
            var bones = skin.bones.Select(OnFoot).ToArray();
            if (bones.Length == 0) return null;
            var result = new bool[skin.sharedMesh.vertexCount];
            var per = skin.sharedMesh.GetBonesPerVertex(); var weights = skin.sharedMesh.GetAllBoneWeights();
            if (per.Length != result.Length) return null;
            for (int v = 0, at = 0; v < per.Length; v++)
            {
                float sum = 0;
                for (int k = 0; k < per[v]; k++, at++) { var w = weights[at]; if (w.boneIndex < bones.Length && bones[w.boneIndex]) sum += w.weight; }
                result[v] = sum > 0.5f;
            }
            return result;
        }

        void MeasureBarefoot()
        {
            var state = OutfitState.For(root, null);
            int most = 0; barefootY = float.NaN;
            foreach (var skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                // The body is part of the avatar's own armature; outfits bring their own or are named as footwear.
                if (!skin.sharedMesh || Stripped(skin.transform) || ShoeName.IsMatch(skin.name) || LegwearName.IsMatch(skin.name)) continue;
                if (!skin.bones.Contains(leftFoot) && !skin.bones.Contains(rightFoot)) continue;
                float y = SoleY(skin, state, out int count, FootShape.IsMatch);
                if (count < 30 || count <= most || Mathf.Abs(y) > 0.06f * view.y) continue;
                most = count; barefootY = y;
            }
        }

        /// <summary>How far one mesh reaches below the floor while it is worn, in metres. NaN if it has no sole.</summary>
        public float Measure(Renderer r, GameObject trigger = null)
        {
            float y = SoleY(r, OutfitState.For(root, trigger ? trigger : r.gameObject), out int count);
            return count >= 6 && !float.IsInfinity(y) ? -y : float.NaN;
        }

        public List<Found> Scan(ISet<Renderer> alreadyMeasured = null)
        {
            var list = new List<Found>();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!(r is SkinnedMeshRenderer || r is MeshRenderer) || Stripped(r.transform)) continue;
                if (alreadyMeasured?.Contains(r) == true || !IsShoe(r)) continue;
                float drop = Measure(r);
                if (!float.IsFinite(drop)) continue;
                list.Add(new Found { mesh = r, dropMm = Mathf.Round(drop * 10000f) / 10f, recommended = drop >= MinDrop,
                    note = drop < MinDrop ? "鞋底没有明显低于地面，不需要调整" : null });
            }
            return list.OrderBy(f => f.mesh.transform.GetSiblingIndex()).ToList();
        }

        public static bool Stripped(Transform t) { for (; t; t = t.parent) if (t.CompareTag("EditorOnly")) return true; return false; }

        /// <summary>
        /// VRChat pins the viewpoint at the descriptor's height. Scaling the skeleton until "eyes to sole" equals the view height
        /// puts the sole exactly on the ground, with the eyes unmoved.
        /// </summary>
        public static float Factor(float viewY, float drop) => Mathf.Abs(drop) <= MinAdjust ? 1 : Mathf.Clamp(Mathf.Round(viewY / (viewY + drop) * 10000) / 10000, 0.5f, 1.5f);
    }
}
