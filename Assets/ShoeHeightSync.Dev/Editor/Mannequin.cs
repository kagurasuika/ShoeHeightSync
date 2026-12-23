using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Object = UnityEngine.Object;

namespace ShoeHeightSync.Dev
{
    /// <summary>
    /// A humanoid avatar made of boxes, built entirely in code, with three outfits whose soles sit at known depths.
    /// It stands in for a real avatar in tests and screenshots, so nobody needs a paid model to work on the tool.
    /// </summary>
    public static class Mannequin
    {
        public const string Name = "ShoeHeight Mannequin", Outfit = "Outfit", Folder = "Assets/ShoeHeightSync.Dev/Generated";
        public const float ViewHeight = 1.43f;

        /// <summary>Outfit value, outfit name, shoe name, and how far the sole is below the ground in millimetres. The last outfit is barefoot.</summary>
        public static readonly (int value, string outfit, string shoe, float mm)[] Outfits =
        {
            (0, "Everyday", "Sneakers", 10), (1, "Winter", "Boots", 25), (2, "Party", "PlatformHeels", 60), (3, "Barefoot", null, 0),
        };

        [MenuItem("Tools/鞋底高度同步 开发/创建测试人偶")]
        static void CreateFromMenu()
        {
            var go = Create(true);
            Undo.RegisterCreatedObjectUndo(go, Name);
            Selection.activeGameObject = go;
        }

        /// <param name="saved">True writes meshes and the humanoid avatar to <see cref="Folder"/>, which entering Play mode needs.</param>
        public static GameObject Create(bool saved)
        {
            var root = new GameObject(Name);
            var made = new List<Object>();
            var bones = Skeleton(root.transform);
            var human = Human(root, bones);
            made.Add(human);
            var animator = root.AddComponent<Animator>();
            animator.avatar = human; animator.applyRootMotion = false;

            // Before anything else: MA finds the path of an object only when the avatar root is known.
            var descriptor = root.AddComponent<VRCAvatarDescriptor>();
            descriptor.ViewPosition = new Vector3(0, ViewHeight, 0.1f);
            descriptor.customizeAnimationLayers = true;
            descriptor.baseAnimationLayers = new[] { VRCAvatarDescriptor.AnimLayerType.Base, VRCAvatarDescriptor.AnimLayerType.Additive, VRCAvatarDescriptor.AnimLayerType.Gesture, VRCAvatarDescriptor.AnimLayerType.Action, VRCAvatarDescriptor.AnimLayerType.FX }
                .Select(t => new VRCAvatarDescriptor.CustomAnimLayer { type = t, isDefault = true }).ToArray();
            descriptor.specialAnimationLayers = new[] { VRCAvatarDescriptor.AnimLayerType.Sitting, VRCAvatarDescriptor.AnimLayerType.TPose, VRCAvatarDescriptor.AnimLayerType.IKPose }
                .Select(t => new VRCAvatarDescriptor.CustomAnimLayer { type = t, isDefault = true }).ToArray();
            if (!root.GetComponent<VRC.Core.PipelineManager>()) root.AddComponent<VRC.Core.PipelineManager>();

            Material Paint(string name, Color color)
            {
                var m = new Material(Shader.Find("Standard")) { name = name, color = color };
                m.SetFloat("_Glossiness", 0.2f);
                made.Add(m);
                return m;
            }
            var skin = Paint("Skin", new Color(0.86f, 0.80f, 0.76f)); var eye = Paint("Eye", new Color(0.15f, 0.3f, 0.45f));
            var cloth = Paint("Shoe", new Color(0.24f, 0.27f, 0.34f)); var sole = Paint("Sole", new Color(0.92f, 0.62f, 0.28f));

            var body = new Boxes(bones);
            body.Add("Hips", V(0, 0.86f, 0), V(0.24f, 0.14f, 0.15f)); body.Add("Spine", V(0, 0.99f, 0), V(0.2f, 0.1f, 0.13f));
            body.Add("Chest", V(0, 1.16f, 0), V(0.26f, 0.22f, 0.15f)); body.Add("Neck", V(0, 1.31f, 0), V(0.07f, 0.08f, 0.07f)); body.Add("Head", V(0, 1.45f, 0.01f), V(0.17f, 0.21f, 0.18f));
            foreach (var (side, x) in new[] { ("Left", -1f), ("Right", 1f) })
            {
                body.Add(side + "UpperArm", V(x * 0.26f, 1.24f, 0), V(0.22f, 0.07f, 0.07f)); body.Add(side + "LowerArm", V(x * 0.49f, 1.24f, 0), V(0.21f, 0.055f, 0.055f));
                body.Add(side + "Hand", V(x * 0.66f, 1.24f, 0), V(0.12f, 0.03f, 0.07f));
                body.Add(side + "UpperLeg", V(x * 0.08f, 0.63f, 0), V(0.11f, 0.34f, 0.11f)); body.Add(side + "LowerLeg", V(x * 0.08f, 0.27f, 0), V(0.085f, 0.34f, 0.085f));
                body.Add(side + "Foot", V(x * 0.08f, 0.045f, 0.02f), V(0.07f, 0.09f, 0.12f)); body.Add(side + "Toes", V(x * 0.08f, 0.02f, 0.12f), V(0.07f, 0.04f, 0.08f));
                body.Add(side + "Eye", V(x * 0.035f, ViewHeight, 0.1f), V(0.025f, 0.03f, 0.01f), 1);
            }
            made.Add(body.Skin(root.transform, "Body", skin, eye).sharedMesh);

            var menu = Child(root.transform, "Menu");
            var parameters = menu.AddComponent<ModularAvatarParameters>();
            parameters.parameters.Add(new ParameterConfig { nameOrPrefix = Outfit, remapTo = "", syncType = ParameterSyncType.Int, defaultValue = 0, hasExplicitDefaultValue = true });
            menu.AddComponent<ModularAvatarMenuInstaller>();
            var folder = menu.AddComponent<ModularAvatarMenuItem>();
            folder.Control = new VRCExpressionsMenu.Control { name = Outfit, type = VRCExpressionsMenu.Control.ControlType.SubMenu };
            folder.MenuSource = SubmenuSource.Children;

            foreach (var (value, outfit, shoe, mm) in Outfits)
            {
                var item = Child(menu.transform, outfit).AddComponent<ModularAvatarMenuItem>();
                item.Control = new VRCExpressionsMenu.Control
                { name = outfit, type = VRCExpressionsMenu.Control.ControlType.Toggle, value = value, parameter = new VRCExpressionsMenu.Control.Parameter { name = Outfit } };
                item.isDefault = value == 0;
                if (shoe == null) continue;

                var worn = Child(root.transform, outfit);
                float depth = mm * 0.001f;
                var mesh = new Boxes(bones);
                foreach (var (side, x) in new[] { ("Left", -1f), ("Right", 1f) })
                {
                    mesh.Add(side + "Foot", V(x * 0.08f, 0.065f, 0.02f), V(0.085f, 0.13f, 0.14f)); mesh.Add(side + "Toes", V(x * 0.08f, 0.03f, 0.125f), V(0.085f, 0.06f, 0.09f));
                    mesh.Add(side + "Foot", V(x * 0.08f, (0.005f - depth) / 2, 0.0575f), V(0.095f, 0.005f + depth, 0.235f), 1);
                }
                made.Add(mesh.Skin(worn.transform, shoe, cloth, sole).sharedMesh);
                worn.SetActive(false); // like most outfits: off in the scene, switched on by the menu
                item.gameObject.AddComponent<ModularAvatarObjectToggle>().Objects = new List<ToggledObject> { new ToggledObject { Object = new AvatarObjectReference(worn), Active = true } };
            }

            if (saved) Save(made);
            return root;
        }

        static void Save(List<Object> made)
        {
            Directory.CreateDirectory(Folder);
            var path = Folder + "/Mannequin.asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(made[0], path);
            foreach (var o in made.Skip(1)) AssetDatabase.AddObjectToAsset(o, path);
            AssetDatabase.SaveAssets();
        }

        static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);
        static GameObject Child(Transform parent, string name) { var go = new GameObject(name); go.transform.SetParent(parent, false); return go; }

        static Dictionary<string, Transform> Skeleton(Transform root)
        {
            var bones = new Dictionary<string, Transform>();
            var armature = Child(root, "Armature").transform;
            void Bone(string name, string parent, float x, float y, float z)
            {
                var t = Child(parent == null ? armature : bones[parent], name).transform;
                t.position = V(x, y, z);
                bones[name] = t;
            }
            Bone("Hips", null, 0, 0.85f, 0); Bone("Spine", "Hips", 0, 0.94f, 0); Bone("Chest", "Spine", 0, 1.06f, 0); Bone("Neck", "Chest", 0, 1.28f, 0); Bone("Head", "Neck", 0, 1.35f, 0);
            foreach (var (side, x) in new[] { ("Left", -1f), ("Right", 1f) })
            {
                Bone(side + "Eye", "Head", x * 0.035f, ViewHeight, 0.08f);
                Bone(side + "Shoulder", "Chest", x * 0.04f, 1.23f, 0); Bone(side + "UpperArm", side + "Shoulder", x * 0.15f, 1.24f, 0);
                Bone(side + "LowerArm", side + "UpperArm", x * 0.38f, 1.24f, 0); Bone(side + "Hand", side + "LowerArm", x * 0.6f, 1.24f, 0);
                Bone(side + "UpperLeg", "Hips", x * 0.08f, 0.8f, 0); Bone(side + "LowerLeg", side + "UpperLeg", x * 0.08f, 0.45f, 0.005f);
                Bone(side + "Foot", side + "LowerLeg", x * 0.08f, 0.08f, 0); Bone(side + "Toes", side + "Foot", x * 0.08f, 0.02f, 0.09f);
            }
            return bones;
        }

        static Avatar Human(GameObject root, Dictionary<string, Transform> bones)
        {
            var description = new HumanDescription
            {
                human = bones.Keys.Select(b => new HumanBone { boneName = b, humanName = b, limit = new HumanLimit { useDefaultValues = true } }).ToArray(),
                skeleton = root.GetComponentsInChildren<Transform>().Select(t => new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale }).ToArray(),
                upperArmTwist = 0.5f, lowerArmTwist = 0.5f, upperLegTwist = 0.5f, lowerLegTwist = 0.5f, armStretch = 0.05f, legStretch = 0.05f, feetSpacing = 0, hasTranslationDoF = false,
            };
            var avatar = AvatarBuilder.BuildHumanAvatar(root, description);
            avatar.name = "Mannequin";
            if (!avatar.isValid || !avatar.isHuman) throw new InvalidOperationException("测试人偶的 Humanoid 骨架无效。");
            return avatar;
        }

        /// <summary>Boxes in avatar space, each one bound to a single bone.</summary>
        sealed class Boxes
        {
            readonly Dictionary<string, Transform> bones; readonly List<string> used = new List<string>();
            readonly List<Vector3> points = new List<Vector3>(); readonly List<BoneWeight> weights = new List<BoneWeight>();
            readonly List<int>[] triangles = { new List<int>(), new List<int>() };

            public Boxes(Dictionary<string, Transform> bones) => this.bones = bones;

            public void Add(string bone, Vector3 centre, Vector3 size, int material = 0)
            {
                if (!used.Contains(bone)) used.Add(bone);
                foreach (var normal in new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back })
                {
                    Vector3 u = Mathf.Abs(normal.y) > 0.5f ? Vector3.right : Vector3.up, v = Vector3.Cross(normal, u);
                    int first = points.Count;
                    foreach (var corner in new[] { -u - v, u - v, u + v, v - u })
                    { points.Add(centre + Vector3.Scale(normal + corner, size / 2)); weights.Add(new BoneWeight { boneIndex0 = used.IndexOf(bone), weight0 = 1 }); }
                    triangles[material].AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
                }
            }

            public SkinnedMeshRenderer Skin(Transform parent, string name, params Material[] materials)
            {
                var mesh = new Mesh { name = name, vertices = points.ToArray(), boneWeights = weights.ToArray(), subMeshCount = 2 };
                for (int i = 0; i < 2; i++) mesh.SetTriangles(triangles[i], i);
                mesh.bindposes = used.Select(b => bones[b].worldToLocalMatrix).ToArray();
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                var r = Child(parent, name).AddComponent<SkinnedMeshRenderer>();
                r.sharedMesh = mesh; r.bones = used.Select(b => bones[b]).ToArray(); r.rootBone = bones["Hips"]; r.sharedMaterials = materials;
                r.localBounds = new Bounds(Vector3.zero, Vector3.one * 2);
                return r;
            }
        }
    }
}
