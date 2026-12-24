using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using nadena.dev.ndmf.animator;
using nadena.dev.ndmf.localization;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.Constraint.Components;
using Object = UnityEngine.Object;

[assembly: ExportsPlugin(typeof(ShoeHeightSync.BuildPass))]

namespace ShoeHeightSync
{
    /// <summary>
    /// Runs on the build copy only, after every outfit switch (MA, VRCFury, hand-made) is in the final FX controller.
    /// The main shoe is handled for good: hips and view ball are raised by an MA Floor Adjuster, and nothing runs in game for it.
    /// For other shoes one state machine picks the tallest visible one. Raise.cs turns that into standing height and viewpoint.
    /// With full-body trackers VRChat cannot move the viewpoint, so the small rest is made up by scaling the skeleton:
    /// an object with its own scale constraint for every size, exactly one of them on. Only object toggles are animated,
    /// because VRChat copies those to the mirror and shadow avatars, unlike constraint settings.
    /// </summary>
    public sealed class BuildPass : Plugin<BuildPass>
    {
        public override string QualifiedName => "local.shoe-height-sync";
        public override string DisplayName => "鞋底高度同步";
        internal const string Param = "ShoeHeightSync", Holder = "__ShoeHeightSync";
        const string One = Param + "/One", Worn = Param + "/Worn", Ready = Param + "/Ready";
        const float BootSeconds = 0.5f;
        const float BareSeconds = 0.25f; // outfits often take the old shoes off a moment before the new ones are on

        protected override void Configure()
        {
            InPhase(BuildPhase.Resolving).BeforePlugin("nadena.dev.modular-avatar").Run("核对鞋底高度", Verify);
            InPhase(BuildPhase.Optimizing)
                .AfterPlugin("nadena.dev.modular-avatar").AfterPlugin("com.puddingkc.ma2bt")
                .BeforePlugin("dev.limitex.avatar-compressor").BeforePlugin("com.anatawa12.avatar-optimizer")
                .WithRequiredExtension(typeof(AnimatorServicesContext), s => s.Run("按鞋底高度调整身高", Execute));
        }

        sealed class Carried { public string master = Param; public float main, viewY; }

        sealed class Level
        {
            /// <summary>Metres to stand higher than the avatar already does for the main shoe.</summary>
            public float offset;
            public int value;       // of the Level parameter, 0 = no change
            public string size;     // object that holds the matching skeleton scale
            public readonly List<string> visible = new List<string>();
        }

        // The upload uses exactly the heights that were previewed; if the clothes have changed since, say so.
        static void Verify(BuildContext ctx)
        {
            var cfg = ctx.AvatarRootTransform.GetComponentInChildren<ShoeHeightConfig>();
            // MA may rename the switch (auto rename or a new name typed by the user); ask before its components are gone.
            if (cfg && ParameterInfo.ForContext(ctx).GetParameterRemappingsAt(cfg.gameObject).TryGetValue((ParameterNamespace.Animator, Param), out var renamed))
                ctx.GetState<Carried>().master = renamed.ParameterName;
            if (!cfg || !ctx.AvatarRootTransform.TryGetComponent(out VRCAvatarDescriptor avatar)) return;
            try
            {
                using (var feet = new Footwear(avatar))
                {
                    var different = Setup.Differences(cfg, feet);
                    if (different.Count > 0) Report(ErrorSeverity.NonFatal, "鞋底高度同步：和上次检测不同，请打开工具重新检测。" + string.Join("；", different), cfg);
                    StandOnMainShoe(ctx, cfg, feet);
                }
                if (cfg.method == ShoeHeightConfig.Method.Raise)
                {
                    // Local parameters cost no sync bits, but being listed is what carries them from one playable layer to the next.
                    if (!cfg.TryGetComponent(out ModularAvatarParameters p)) p = cfg.gameObject.AddComponent<ModularAvatarParameters>();
                    foreach (var (name, type) in new[] { (Raise.Level, ParameterSyncType.Int), (Raise.Busy, ParameterSyncType.Bool) })
                        p.parameters.Add(new ParameterConfig { nameOrPrefix = name, remapTo = "", syncType = type, localOnly = true, saved = false });
                }
            }
            catch (InvalidOperationException e) { Report(ErrorSeverity.NonFatal, "鞋底高度同步：" + e.Message, cfg); }
        }

        // Moves the floor to the sole of the main shoe. MA then raises the hips and the view ball together.
        static void StandOnMainShoe(BuildContext ctx, ShoeHeightConfig cfg, Footwear feet)
        {
            float main = cfg.MainDrop(feet.root);
            if (main <= Footwear.MinAdjust) return;
            var adjuster = Footwear.Adjuster(feet.root);
            if (!adjuster)
            {
                if (feet.root.GetComponentInChildren<ModularAvatarFloorAdjuster>(false))
                { Report(ErrorSeverity.NonFatal, "鞋底高度同步：模型上有多个 MA Floor Adjuster，它们互相抵消，主鞋高度没有生效。请只保留一个。", cfg); return; }
                adjuster = Child(feet.root, "ShoeHeight Floor").gameObject.AddComponent<ModularAvatarFloorAdjuster>();
            }
            adjuster.transform.position = feet.root.position + feet.root.rotation * Vector3.up * (feet.floor - main);
            var carried = ctx.GetState<Carried>();
            carried.main = main; carried.viewY = feet.view.y + main;
        }

        static void Execute(BuildContext ctx)
        {
            var root = ctx.AvatarRootTransform;
            var configs = root.GetComponentsInChildren<ShoeHeightConfig>(true);
            try
            {
                var used = configs.Where(c => c.enabled && c.gameObject.activeInHierarchy).ToArray();
                if (used.Length > 1) { Report(ErrorSeverity.Error, "一个模型上只能有一个「鞋底高度同步」对象，请删掉多余的。", used); return; }
                if (used.Length == 1) Install(ctx, used[0]);
            }
            finally { foreach (var c in configs) Object.DestroyImmediate(c); }
        }

        static void Install(BuildContext ctx, ShoeHeightConfig cfg)
        {
            var root = ctx.AvatarRootTransform;
            var avatar = root.GetComponent<VRCAvatarDescriptor>();
            var animator = root.GetComponent<Animator>();
            var armature = animator && animator.isHuman ? Footwear.Armature(animator) : null;
            if (!avatar || !armature) { Report(ErrorSeverity.Error, "鞋底高度同步：没有找到 Humanoid 骨架根节点，已跳过。", cfg); return; }
            var asc = ctx.Extension<AnimatorServicesContext>();
            if (!asc.ControllerContext.Controllers.TryGetValue(VRCAvatarDescriptor.AnimLayerType.FX, out var fx) || fx == null)
            { Report(ErrorSeverity.Error, "鞋底高度同步：模型没有 FX 动画控制器，已跳过。", cfg); return; }

            bool raise = cfg.method == ShoeHeightConfig.Method.Raise, scale = true;
            var rival = root.GetComponentsInChildren<VRCScaleConstraint>(true).FirstOrDefault(c => (c.TargetTransform ? c.TargetTransform : c.transform) == armature);
            string conflict = rival || armature.GetComponent<UnityEngine.Animations.ScaleConstraint>() ? "已经有别的缩放约束在控制骨架"
                : ScaleIsAnimated(asc, armature) ? "已经有动画在改变骨架的缩放（例如体型调节）" : null;
            if (conflict != null)
            {
                var where = rival ? rival.gameObject : armature.gameObject;
                if (!raise) { Report(ErrorSeverity.Error, $"鞋底高度同步：{conflict}，两者会互相覆盖，已跳过。", where); return; }
                Report(ErrorSeverity.NonFatal, $"鞋底高度同步：{conflict}，全身追踪时非主鞋的高度补足已跳过。桌面和半身不受影响。", where);
                scale = false;
            }

            var shoes = cfg.shoes.Where(s => s.use && s.IsOn(root) && s.Drop > Footwear.MinAdjust).ToList();
            if (shoes.Count == 0) return;

            var carried = ctx.GetState<Carried>();
            if (carried.main > 0) avatar.ViewPosition = new Vector3(avatar.ViewPosition.x, carried.viewY, avatar.ViewPosition.z);

            var builder = new Builder(ctx, asc, fx);
            var levels = new List<Level>(); // tallest first
            foreach (var group in shoes.GroupBy(s => Mathf.RoundToInt(s.Drop * 10000)).OrderByDescending(g => g.Key))
            {
                var level = new Level { offset = group.First().Drop - carried.main };
                level.visible.AddRange(group.Select(builder.Visibility).Where(v => v != null));
                if (level.visible.Count > 0) levels.Add(level);
            }
            if (levels.Count == 0) return;
            var bare = new Level { offset = -carried.main };

            var rises = new List<float> { 0 };
            foreach (var level in levels.Append(bare).Where(l => Mathf.Abs(l.offset) > Footwear.MinAdjust))
            { level.value = rises.Count; rises.Add(level.offset); }
            if (rises.Count == 1) return; // every shoe is as high as the main shoe: nothing to do in game

            var holder = Child(root, Holder);
            var sizes = new List<string>();
            if (scale)
                foreach (var level in levels.Append(bare).Prepend(new Level()))
                {
                    float factor = Footwear.Factor(avatar.ViewPosition.y, level.offset);
                    var name = factor == 1 ? "Original" : $"Level {factor * 100:F2}";
                    level.size = $"{Holder}/{name}";
                    if (sizes.Contains(level.size)) continue;
                    sizes.Add(level.size);
                    var size = Child(holder, name);
                    size.localScale = armature.localScale * factor;
                    size.gameObject.SetActive(factor == 1);
                    var c = size.gameObject.AddComponent<VRCScaleConstraint>();
                    c.TargetTransform = armature;
                    c.Sources.Add(new VRCConstraintSource(size, 1));
                    c.ScaleAtRest = armature.localScale; c.ScaleOffset = Vector3.one; c.SolveInLocalSpace = true;
                    c.AffectsScaleX = c.AffectsScaleY = c.AffectsScaleZ = true;
                    c.GlobalWeight = 1; c.Locked = true; c.IsActive = true;
                }

            if (raise && Raise.Install(asc, animator, rises) is string failed)
            { Report(ErrorSeverity.Error, $"鞋底高度同步：{failed}，已跳过。", cfg); return; }

            builder.VisibilityLayer();
            var synced = avatar.expressionParameters ? avatar.expressionParameters.FindParameter(carried.master) : null;
            builder.LevelLayer(levels, bare, sizes, raise, carried.master, synced == null || synced.defaultValue > 0.5f);
            if (!raise && cfg.flatFeet && FlatFeet(root, animator, holder) is Transform feet) builder.FeetLayer($"{Holder}/{feet.name}");
        }

        // Exported poses often key the armature at its normal size; only a different size is a conflict.
        static bool ScaleIsAnimated(AnimatorServicesContext asc, Transform armature)
        {
            var path = asc.ObjectPathRemapper.GetVirtualPathForObject(armature.gameObject);
            for (int axis = 0; axis < 3; axis++)
            {
                var binding = EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalScale." + "xyz"[axis]);
                float size = armature.localScale[axis];
                if (asc.AnimationIndex.GetClipsForBinding(binding).Any(c => c.GetFloatCurve(binding)?.keys.Any(k => Mathf.Abs(k.value - size) > 0.001f) == true)) return true;
            }
            return false;
        }

        // Only when scaling is the chosen method. A shorter leg is fully stretched, and VRChat's IK then points the toes to reach the original ankle height.
        // While standing still, hold the pitch of both feet at the rest pose instead.
        static Transform FlatFeet(Transform root, Animator animator, Transform holder)
        {
            var feet = new[] { animator.GetBoneTransform(HumanBodyBones.LeftFoot), animator.GetBoneTransform(HumanBodyBones.RightFoot) };
            if (feet.Any(f => !f)) return null;
            foreach (var c in root.GetComponentsInChildren<VRCConstraintBase>(true))
                if ((c is VRCRotationConstraint || c is VRCParentConstraint) && feet.Contains(c.TargetTransform ? c.TargetTransform : c.transform))
                { Report(ErrorSeverity.NonFatal, "鞋底高度同步：脚骨上已有旋转约束，「站立时脚底放平」已跳过，缩放照常生效。", c.gameObject); return null; }
            var group = Child(holder, "Feet");
            for (int i = 0; i < 2; i++)
            {
                var rest = Child(holder, i == 0 ? "RestL" : "RestR");
                rest.rotation = feet[i].rotation;
                var c = Child(group, i == 0 ? "L" : "R").gameObject.AddComponent<VRCRotationConstraint>();
                c.TargetTransform = feet[i];
                c.Sources.Add(new VRCConstraintSource(rest, 1));
                c.RotationAtRest = feet[i].localEulerAngles; c.RotationOffset = Vector3.zero; c.SolveInLocalSpace = false;
                c.AffectsRotationX = true; c.AffectsRotationY = c.AffectsRotationZ = false;
                c.GlobalWeight = 1; c.Locked = true; c.IsActive = true;
            }
            group.gameObject.SetActive(false);
            return group;
        }

        static Transform Child(Transform parent, string name)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            return t;
        }

        /// <summary>Writes the FX layers.</summary>
        sealed class Builder
        {
            readonly BuildContext ctx; readonly AnimatorServicesContext asc; readonly VirtualAnimatorController fx;
            readonly Dictionary<EditorCurveBinding, string> signals = new Dictionary<EditorCurveBinding, string>();
            readonly List<(string name, List<string> all)> visible = new List<(string, List<string>)>();
            readonly bool writeDefaults;

            public Builder(BuildContext ctx, AnimatorServicesContext asc, VirtualAnimatorController fx)
            {
                this.ctx = ctx; this.asc = asc; this.fx = fx;
                var states = fx.Layers.Where(l => l.StateMachine != null).SelectMany(l => l.StateMachine.AllStates()).Where(s => !(s.Motion is VirtualBlendTree)).ToList();
                writeDefaults = states.Count == 0 || states.Count(s => s.WriteDefaultValues) * 2 >= states.Count;
                Float(One, 1);
            }

            void Float(string name, float value) => fx.Declare(name, AnimatorControllerParameterType.Float, value);

            /// <summary>Returns the parameter that says whether the shoe can be seen, or null if it never can.</summary>
            public string Visibility(ShoeHeightConfig.Shoe shoe)
            {
                var needed = new List<string>();
                for (var t = shoe.Trigger.transform; t && t != ctx.AvatarRootTransform; t = t.parent)
                    if (!Signal(t.gameObject, typeof(GameObject), "m_IsActive", t.gameObject.activeSelf, needed)) return null;
                if (!shoe.trigger && !Signal(shoe.mesh.gameObject, shoe.mesh.GetType(), "m_Enabled", shoe.mesh.enabled, needed)) return null;
                if (needed.Count == 0 && !shoe.trigger) WarnIfHiddenAnotherWay(shoe.mesh);
                var name = $"{Param}/Shoe{visible.Count}";
                Float(name, 0);
                visible.Add((name, needed));
                return name;
            }

            void WarnIfHiddenAnotherWay(Renderer mesh)
            {
                var path = asc.ObjectPathRemapper.GetVirtualPathForObject(mesh.gameObject);
                if (asc.AnimationIndex.GetClipsForObjectPath(path).Any(c => c.GetObjectCurveBindings().Any(b => b.path == path)
                    || c.GetFloatCurveBindings().Any(b => b.path == path && (b.propertyName.StartsWith("blendShape.") || b.propertyName.StartsWith("material.")))))
                    Report(ErrorSeverity.NonFatal, $"鞋底高度同步：{mesh.name} 一直处于显示状态，但它的形态键或材质会变化。如果是靠这个隐藏鞋子，请在工具里指定「换装触发物体」，否则脱鞋后高度不会变回来。", mesh.gameObject);
            }

            // Copies every curve that switches the object into an animator parameter, so the state machine can read it.
            bool Signal(GameObject go, Type type, string property, bool initially, List<string> needed)
            {
                var binding = EditorCurveBinding.FloatCurve(asc.ObjectPathRemapper.GetVirtualPathForObject(go), type, property);
                if (signals.TryGetValue(binding, out var known)) { needed.Add(known); return true; }
                var clips = asc.AnimationIndex.GetClipsForBinding(binding).Where(c => !c.IsMarkerClip).ToList();
                if (clips.Count == 0) return initially;
                var name = $"{Param}/On{signals.Count}";
                foreach (var clip in clips) clip.SetFloatCurve("", typeof(Animator), name, clip.GetFloatCurve(binding));
                Float(name, initially ? 1 : 0);
                signals[binding] = name; needed.Add(name);
                return true;
            }

            static AnimationCurve Flat(float v, float length = 1f / 60) => AnimationCurve.Constant(0, length, v);

            static VirtualClip Set(string name, float length, params (string param, float value)[] values)
            {
                var clip = VirtualClip.Create(name);
                foreach (var (param, value) in values) clip.SetFloatCurve("", typeof(Animator), param, Flat(value, length));
                return clip;
            }

            VirtualLayer Layer(string name)
            {
                var layer = fx.AddLayer(LayerPriority.Default, name);
                layer.DefaultWeight = 1;
                return layer;
            }

            /// <summary>
            /// Object states -> one 0/1 parameter per shoe. Nothing is adjusted for the first half second,
            /// so VRChat measures the avatar as it was uploaded while it loads.
            /// </summary>
            public void VisibilityLayer()
            {
                Float(Ready, 0);
                var machine = Layer("ShoeHeight Signals").StateMachine;
                var boot = machine.AddState("Loading", Set("Loading", BootSeconds, visible.Select(v => (v.name, 0f)).Append((Ready, 0f)).ToArray()));
                boot.WriteDefaultValues = writeDefaults;
                machine.DefaultState = boot;

                var direct = VirtualBlendTree.Create("Shoes");
                direct.BlendType = BlendTreeType.Direct;
                direct.Children = visible.Select(v =>
                {
                    var off = Set("Off", 1f / 60, (v.name, 0));
                    VirtualMotion motion = Set("On", 1f / 60, (v.name, 1));
                    foreach (var signal in v.all)
                    {
                        var and = VirtualBlendTree.Create(signal);
                        and.BlendType = BlendTreeType.Simple1D; and.BlendParameter = signal; and.UseAutomaticThresholds = false;
                        and.Children = ImmutableList.Create(
                            new VirtualBlendTree.VirtualChildMotion { Motion = off, Threshold = 0 },
                            new VirtualBlendTree.VirtualChildMotion { Motion = motion, Threshold = 1 });
                        motion = and;
                    }
                    return new VirtualBlendTree.VirtualChildMotion { Motion = motion, DirectBlendParameter = One };
                }).Append(new VirtualBlendTree.VirtualChildMotion { Motion = Set("Ready", 1f / 60, (Ready, 1)), DirectBlendParameter = One }).ToImmutableList();
                var run = machine.AddState("Running", direct);
                run.WriteDefaultValues = true;

                var go = VirtualStateTransition.Create();
                go.SetDestination(run); go.ExitTime = 1; go.HasFixedDuration = true; go.Duration = 0;
                boot.Transitions = ImmutableList.Create(go);
            }

            /// <summary>Tallest visible shoe wins. All tracking modes share the one synced switch.</summary>
            public void LevelLayer(List<Level> levels, Level bare, List<string> sizes, bool raise, string master, bool defaultOn)
            {
                fx.Declare(master, AnimatorControllerParameterType.Bool, defaultOn ? 1 : 0);
                fx.Declare("TrackingType", AnimatorControllerParameterType.Int);
                if (raise) fx.Declare(Raise.Level, AnimatorControllerParameterType.Int);
                Float(Worn, 0);
                bool split = raise && sizes.Count > 0 && fx.IsNumber("TrackingType"); // more than three points: scale instead

                var machine = Layer("ShoeHeight Level").StateMachine;
                VirtualState State(string name, int value, string size, float length = 1f / 60)
                {
                    var clip = Set(name, length, (Worn, size != null && size != sizes[0] ? 1 : 0));
                    foreach (var s in sizes) clip.SetFloatCurve(s, typeof(GameObject), "m_IsActive", Flat(s == (size ?? sizes[0]) ? 1 : 0));
                    var state = machine.AddState(name, clip);
                    state.WriteDefaultValues = writeDefaults;
                    if (raise) state.Behaviours = ImmutableList.Create<StateMachineBehaviour>(Raise.Drive(false, Raise.Set(Raise.Level, value)));
                    return state;
                }
                var any = ImmutableList.CreateBuilder<VirtualStateTransition>();
                var off = State("As uploaded", 0, null);
                machine.DefaultState = off;
                any.Add(When.To(off, 0, fx.Is(master, false)));
                any.Add(When.To(off, 0, fx.Is(Ready, false)));

                // With trackers the height comes from the size, without them from the Level parameter.
                IEnumerable<(string name, int value, string size, AnimatorCondition[] when)> Ways(string name, Level level, IEnumerable<AnimatorCondition> when)
                {
                    var all = when.Append(fx.Is(master, true)).Append(fx.Is(Ready, true)).ToArray();
                    if (raise) yield return (name, level.value, null, split ? all.Append(fx.Below("TrackingType", 3.5f)).ToArray() : all);
                    if (!raise || split) yield return (raise ? name + " (full body)" : name, 0, level.size, split ? all.Append(fx.Above("TrackingType", 3.5f)).ToArray() : all);
                }

                var worn = new List<(VirtualState on, VirtualState leaving)>();
                var taller = new List<AnimatorCondition>();
                for (int i = 0; i < levels.Count; i++)
                {
                    var states = new Dictionary<string, VirtualState>();
                    foreach (var v in levels[i].visible)
                        foreach (var way in Ways($"Shoe {i + 1}", levels[i], taller.Append(fx.Is(v, true))))
                        {
                            if (!states.TryGetValue(way.name, out var on))
                            {
                                states[way.name] = on = State(way.name, way.value, way.size);
                                worn.Add((on, State(way.name + " taken off", way.value, way.size, BareSeconds)));
                            }
                            any.Add(When.To(on, 0, way.when));
                        }
                    taller.AddRange(levels[i].visible.Select(v => fx.Is(v, false)));
                }

                // Bare feet count only after a moment without any shoe; until then the last height stays, so the body does not dip while clothes change.
                var none = Ways("No shoe", bare, taller).Select(w => (state: State(w.name, w.value, w.size), w.when)).ToList();
                List<VirtualStateTransition> ToBare(VirtualState except = null) => none.Where(n => n.state != except).Select(n => When.To(n.state, 0, n.when)).ToList();
                off.Transitions = ToBare().ToImmutableList();
                foreach (var (state, _) in none) state.Transitions = ToBare(state).ToImmutableList();
                foreach (var (on, leaving) in worn)
                {
                    on.Transitions = ImmutableList.Create(When.To(leaving, 0, taller.ToArray()));
                    var later = ToBare(); foreach (var t in later) t.ExitTime = 1;
                    leaving.Transitions = later.ToImmutableList();
                }
                machine.AnyStateTransitions = any.ToImmutable();
            }

            /// <summary>Feet are held flat only while standing still. Never with foot trackers, and never seated, in a station or AFK.</summary>
            public void FeetLayer(string path)
            {
                fx.Declare("Grounded", AnimatorControllerParameterType.Bool); fx.Declare("Seated", AnimatorControllerParameterType.Bool);
                fx.Declare("InStation", AnimatorControllerParameterType.Bool); fx.Declare("AFK", AnimatorControllerParameterType.Bool);
                fx.Declare("VelocityMagnitude", AnimatorControllerParameterType.Float); fx.Declare("Upright", AnimatorControllerParameterType.Float);
                fx.Declare("TrackingType", AnimatorControllerParameterType.Int);

                if (new[] { "VelocityMagnitude", "Upright", "TrackingType" }.Any(n => !fx.IsNumber(n)))
                { Report(ErrorSeverity.NonFatal, "鞋底高度同步：FX 里 VelocityMagnitude、Upright 或 TrackingType 的参数类型不是数值，「站立时脚底放平」已跳过，缩放照常生效。"); return; }

                var machine = Layer("ShoeHeight Feet").StateMachine;
                VirtualState State(string name, float on)
                {
                    var clip = VirtualClip.Create(name);
                    clip.SetFloatCurve(path, typeof(GameObject), "m_IsActive", Flat(on));
                    var s = machine.AddState(name, clip);
                    s.WriteDefaultValues = writeDefaults;
                    return s;
                }
                var free = State("Free", 0); var flat = State("Flat", 1);
                machine.DefaultState = free;

                // TrackingType 5 and 6 mean real foot trackers.
                var enter = new[] { fx.Is(Worn, true), fx.Is("Grounded", true), fx.Is("Seated", false), fx.Is("InStation", false), fx.Is("AFK", false),
                    fx.Below("VelocityMagnitude", 0.03f), fx.Above("Upright", 0.87f), fx.Below("TrackingType", 4.5f) };
                var leave = new[] { fx.Is(Worn, false), fx.Is("Grounded", false), fx.Is("Seated", true), fx.Is("InStation", true), fx.Is("AFK", true),
                    fx.Above("VelocityMagnitude", 0.05f), fx.Below("Upright", 0.82f), fx.Above("TrackingType", 4.5f) };

                free.Transitions = ImmutableList.Create(When.To(flat, 0, enter));
                flat.Transitions = leave.Select(c => When.To(free, 0, c)).ToImmutableList();
            }
        }

        static void Report(ErrorSeverity severity, string text, params Object[] where) => ErrorReport.ReportError(new Message(severity, text, where));

        sealed class Message : SimpleError
        {
            static readonly Localizer Plain = new Localizer("zh-hans", () => new List<(string, Func<string, string>)> { ("zh-hans", key => key.EndsWith(":description") || key.EndsWith(":hint") ? null : key) });
            readonly string text; readonly ErrorSeverity severity;
            public Message(ErrorSeverity severity, string text, Object[] where)
            {
                this.severity = severity; this.text = text;
                foreach (var o in where) if (o) AddReference(ObjectRegistry.GetReference(o));
            }
            public override Localizer Localizer => Plain;
            public override string TitleKey => text;
            public override ErrorSeverity Severity => severity;
        }
    }
}
