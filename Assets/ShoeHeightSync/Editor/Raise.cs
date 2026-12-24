using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.ndmf.animator;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;
using Mode = UnityEditor.Animations.AnimatorConditionMode;
using Type = UnityEngine.AnimatorControllerParameterType;

namespace ShoeHeightSync
{
    internal static class When
    {
        public static void Declare(this VirtualAnimatorController c, string name, Type type, float value = 0)
        {
            if (!c.Parameters.ContainsKey(name))
                c.SetParameter(name, new AnimatorControllerParameter { name = name, type = type, defaultFloat = value, defaultInt = (int)value, defaultBool = value > 0.5f });
        }

        public static bool IsNumber(this VirtualAnimatorController c, string name) => c.Parameters[name].type == Type.Float || c.Parameters[name].type == Type.Int;
        public static AnimatorCondition Is(this VirtualAnimatorController c, string name, bool on)
        {
            switch (c.Parameters[name].type)
            {
                case Type.Float: return new AnimatorCondition { parameter = name, mode = on ? Mode.Greater : Mode.Less, threshold = 0.5f };
                case Type.Int: return new AnimatorCondition { parameter = name, mode = on ? Mode.NotEqual : Mode.Equals, threshold = 0 };
                default: return new AnimatorCondition { parameter = name, mode = on ? Mode.If : Mode.IfNot };
            }
        }
        public static AnimatorCondition Above(this VirtualAnimatorController c, string name, float v) =>
            new AnimatorCondition { parameter = name, mode = Mode.Greater, threshold = c.Parameters[name].type == Type.Int ? Mathf.Floor(v) : v };
        public static AnimatorCondition Below(this VirtualAnimatorController c, string name, float v) =>
            new AnimatorCondition { parameter = name, mode = Mode.Less, threshold = c.Parameters[name].type == Type.Int ? Mathf.Ceil(v) : v };
        public static VirtualStateTransition To(VirtualState state, float duration, params AnimatorCondition[] when)
        {
            var t = VirtualStateTransition.Create();
            t.SetDestination(state); t.CanTransitionToSelf = false; t.ExitTime = null; t.HasFixedDuration = true; t.Duration = duration;
            t.Conditions = when.ToImmutableList();
            return t;
        }
        public static VirtualStateTransition After(VirtualState state, float exitTime)
        {
            var t = To(state, 0); t.ExitTime = exitTime; return t;
        }
    }

    // Height is a displacement, never a replacement pose. Do not write tracking modes, IK goals or Upright.
    internal static class Raise
    {
        const string P = BuildPass.Param;
        public const string Level = P + "/Level", Busy = P + "/Busy", Lost = P + "/Lost";
        const string Applied = P + "/ViewLevel", Clock = P + "/Clock", Own = P + "/ViewOwned";
        const float Blend = .18f;
        public static VRCAvatarParameterDriver Drive(bool localOnly, params VRC_AvatarParameterDriver.Parameter[] what)
        {
            var d = ScriptableObject.CreateInstance<VRCAvatarParameterDriver>();
            d.localOnly = localOnly; d.parameters = what.ToList(); return d;
        }
        public static VRC_AvatarParameterDriver.Parameter Set(string name, float value) =>
            new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Set, name = name, value = value };
        static VRCAnimatorTemporaryPoseSpace PoseSpace(bool enter)
        {
            var b = ScriptableObject.CreateInstance<VRCAnimatorTemporaryPoseSpace>();
            b.enterPoseSpace = enter; b.fixedDelay = true; b.delayTime = 0; return b;
        }
        public static string Install(AnimatorServicesContext asc, VRCAvatarDescriptor avatar, Animator animator, IReadOnlyList<float> offsets)
        {
            if (!asc.ControllerContext.Controllers.TryGetValue(VRCAvatarDescriptor.AnimLayerType.Base, out var c) || c == null) return Ui.BaseError;
            foreach (var (name, type) in new[] { ("IsLocal", Type.Bool), ("Seated", Type.Bool), ("InStation", Type.Bool), ("AFK", Type.Bool),
                ("VRCEmote", Type.Int), (Level, Type.Int), (Busy, Type.Bool), (Lost, Type.Bool), (Applied, Type.Int), (Own, Type.Bool), (Clock, Type.Float) }) c.Declare(name, type);
            if (c.Parameters[Level].type != Type.Int || c.Parameters[Applied].type != Type.Int) return Ui.TypeError;
            // Watch pre-existing pose-space behaviours before adding our own. Never run a second copy of their motions.
            foreach (var pair in asc.ControllerContext.Controllers.Where(p => p.Key is VRCAvatarDescriptor.AnimLayerType).ToList())
                foreach (var state in pair.Value.Layers.Where(l => l.StateMachine != null).SelectMany(l => l.StateMachine.AllStates()).Distinct())
                {
                    var last = state.Behaviours.OfType<VRCAnimatorTemporaryPoseSpace>().LastOrDefault();
                    if (!last) continue;
                    pair.Value.Declare(Busy, Type.Bool); pair.Value.Declare(Lost, Type.Bool);
                    state.Behaviours = state.Behaviours.Add(last.enterPoseSpace ? Drive(true, Set(Busy, 1)) : Drive(true, Set(Busy, 0), Set(Lost, 1)));
                }
            float unit = 1 / (animator.humanScale * animator.transform.lossyScale.y);
            var locomotion = c.Layers.FirstOrDefault(l => l.SyncedLayerIndex < 0 && l.StateMachine != null);
            if (locomotion == null) return Ui.LayerError;
            var mask = new AvatarMask();
            for (var i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++) mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, i == (int)AvatarMaskBodyPart.Root);
            var rootOnly = asc.ControllerContext.CloneContext.Clone(mask);
            rootOnly.Name = "ShoeHeight Root";
            Object.DestroyImmediate(mask);
            // RootT is in the current humanoid frame. Put the translation between reciprocal
            // rotations so blending a prone pose does not turn a lift into forward motion.
            Frame(c, locomotion, rootOnly, true);
            BodyLayer(c, offsets.Select(o => o * unit).ToList());
            Frame(c, locomotion, rootOnly, false);
            var poses = DesktopSignals(c, locomotion);
            ViewLayer(c, offsets.Count, poses);
            return null;
        }
        static VirtualLayer Layer(VirtualAnimatorController c, string name)
        {
            var layer = c.AddLayer(new LayerPriority(100000), name); layer.DefaultWeight = 1; return layer;
        }
        static AnimatorCondition Index(string name, int i, bool equal = true) =>
            new AnimatorCondition { parameter = name, mode = equal ? Mode.Equals : Mode.NotEqual, threshold = i };

        const string Seen = P + "/DesktopSeen";
        // Read the actual three locomotion state weights, not the requested Upright. Desktop C/Z can
        // cross an intermediate state and blend for more than one transition before the head settles.
        // Never classify unknown custom poses, never modify the source state or replay its behaviours.
        static string[] DesktopSignals(VirtualAnimatorController c, VirtualLayer main)
        {
            var states = main.StateMachine.AllStates().Distinct().ToArray();
            var names = new[] { "Standing", "Crouching", "Prone" };
            if (names.Any(n => states.Count(s => s.Name == n) != 1)) return new string[0];
            if (!c.Parameters.ContainsKey("Upright") || c.Parameters["Upright"].type != Type.Float) return new string[0];
            c.Declare("VRMode", Type.Int);
            c.Declare(Seen, Type.Int);
            var keys = names.Select(n => P + "/Desktop/" + n).ToArray();
            foreach (var key in keys) c.Declare(key, Type.Float);
            var read = Layer(c, "ShoeHeight Desktop weights");
            read.SyncedLayerIndex = main.VirtualLayerIndex;
            read.SyncedLayerAffectsTiming = false;
            read.SyncedLayerBehaviourOverrides = states.ToImmutableDictionary(s => s, s => ImmutableList<StateMachineBehaviour>.Empty);
            read.SyncedLayerMotionOverrides = states.ToImmutableDictionary(s => s, s => {
                var clip = VirtualClip.Create("Desktop weight " + s.Name);
                for (int i = 0; i < keys.Length; i++) clip.SetFloatCurve("", typeof(Animator), keys[i], AnimationCurve.Constant(0, 1, s.Name == names[i] ? 1 : 0));
                return (VirtualMotion)clip;
            });
            return keys;
        }

        // Keep shoe lift continuous. On desktop only, let native locomotion own the view during
        // a stance transition, then sample the final head even when a double tap returns to the start.
        static void ViewLayer(VirtualAnimatorController c, int levels, string[] poses)
        {
            var machine = Layer(c, "ShoeHeight View").StateMachine;
            VirtualState State(string name, float seconds, params StateMachineBehaviour[] behaviours)
            {
                var clip = VirtualClip.Create(name);
                clip.SetFloatCurve("", typeof(Animator), Clock, AnimationCurve.Constant(0, seconds, 0));
                var s = machine.AddState(name, clip); s.WriteDefaultValues = false;
                s.Behaviours = behaviours.ToImmutableList(); return s;
            }
            var boot = State("Loading", 1.5f);
            var watch = State("Watch height", 1);
            var yieldToTool = State("External pose", 1, Drive(true, Set(Own, 0), Set(Applied, 0)));
            // A bare external Exit is not a request to seize the camera again. Remember the last level.
            var forget = State("External exit", .05f, Drive(true, Set(Own, 0), Set(Lost, 0)));
            var clear = State("Release owned view", .06f, PoseSpace(false), Drive(true, Set(Own, 0), Set(Applied, 0)));
            var zero = State("No view", .04f, Drive(true, Set(Applied, 0)));
            machine.DefaultState = boot;
            boot.Transitions = ImmutableList.Create(When.After(watch, 1));
            yieldToTool.Transitions = ImmutableList.Create(When.To(forget, 0, c.Is(Busy, false)));
            foreach (var s in new[] { clear, zero, forget }) s.Transitions = ImmutableList.Create(When.After(watch, 1));
            var ready = new[] { c.Is("IsLocal", true), c.Is("Seated", false), c.Is("InStation", false), c.Is("AFK", false), c.Is("VRCEmote", false) };
            var blocked = new[] { c.Is("IsLocal", false), c.Is("Seated", true), c.Is("InStation", true), c.Is("AFK", true), c.Is("VRCEmote", true) };
            if (poses.Length != 0)
            {
                // Catch the input edge even during a shoe debounce or a just-entered sample. Exit once,
                // before the target has weight. Clearing Applied invalidates the sample, not the shoe level.
                // Never exit somebody else's pose space. No reaction to continuous VR Upright changes.
                var native = State("Desktop native transition", .02f, PoseSpace(false),
                    Drive(true, Set(Own, 0), Set(Applied, 0), Set(Seen, 0)));
                native.Transitions = ImmutableList.Create(When.After(watch, 1));
                var exit = ImmutableList.CreateBuilder<VirtualStateTransition>();
                var ours = ready.Concat(new[] { c.Is("VRMode", false), c.Is(Own, true), c.Is(Busy, false), c.Is(Lost, false) });
                for (int p = 0; p < poses.Length; p++)
                {
                    var other = ours.Append(Index(Seen, p + 1, false));
                    exit.Add(When.To(native, 0, other.Concat(Request(p)).ToArray()));
                }
                machine.AnyStateTransitions = exit.ToImmutable();
            }
            var pick = ImmutableList.CreateBuilder<VirtualStateTransition>();
            pick.Add(When.To(yieldToTool, 0, c.Is("IsLocal", true), c.Is(Busy, true)));
            pick.Add(When.To(forget, 0, c.Is("IsLocal", true), c.Is(Lost, true)));
            for (var i = 0; i < levels; i++)
            {
                var wait = State("Settle " + i, Blend + .09f);
                pick.Add(When.To(wait, 0, ready.Append(Index(Level, i)).Append(Index(Applied, i, false)).ToArray()));
                var tests = ImmutableList.CreateBuilder<VirtualStateTransition>();
                tests.Add(When.To(yieldToTool, 0, c.Is(Busy, true)));
                tests.Add(When.To(forget, 0, c.Is(Lost, true)));
                foreach (var stop in blocked.Append(Index(Level, i, false))) tests.Add(When.To(watch, 0, stop));
                if (i == 0)
                {
                    var release = When.After(clear, 1); release.Conditions = ImmutableList.Create(c.Is(Own, true));
                    tests.Add(release); tests.Add(When.After(zero, 1));
                }
                else
                {
                    var capture = State("Sample " + i, .04f, PoseSpace(true), Drive(true, Set(Applied, i), Set(Own, 1)));
                    capture.Transitions = ImmutableList.Create(When.After(watch, 1));
                    if (poses.Length == 0) tests.Add(When.After(capture, 1));
                    else
                    {
                        // A level change during a pose blend must not sample the intermediate head.
                        var route = State("Ready " + i, 1);
                        tests.Add(When.After(route, 1));
                        var dispatch = tests.Take(tests.Count - 1).ToImmutableList().ToBuilder();
                        dispatch.Add(When.To(capture, 0, c.Is("VRMode", true)));
                        for (int p = 0; p < poses.Length; p++)
                        {
                            var take = State($"Sample {i} pose {p + 1}", .04f, PoseSpace(true),
                                Drive(true, Set(Applied, i), Set(Own, 1), Set(Seen, p + 1)));
                            take.Transitions = ImmutableList.Create(When.After(watch, 1));
                            var stable = State($"Desktop stable {i} pose {p + 1}", 1);
                            var target = Request(p).Append(c.Above(poses[p], .999f)).ToArray();
                            dispatch.Add(When.To(stable, 0, target));
                            // Validate again after the blend. A second input, an outfit change, a station
                            // or another tool can invalidate the candidate without ever sampling it.
                            var valid = ready.Concat(target).Concat(new[] { c.Is("VRMode", false),
                                c.Is(Busy, false), c.Is(Lost, false), Index(Level, i) });
                            // One more Animator evaluation instead of a fixed settling delay.
                            stable.Transitions = ImmutableList.Create(When.To(take, 0, valid.ToArray()), When.After(route, .001f));
                        }
                        // A different custom pose might never reach a known state. Stay hands-off there.
                        route.Transitions = dispatch.ToImmutable();
                    }
                }
                wait.Transitions = tests.ToImmutable();
            }
            watch.Transitions = pick.ToImmutable();

            // Desktop inputs are 1 / .60 / .35. Guard against an intermediate crouch during direct Z.
            AnimatorCondition[] Request(int pose)
            {
                if (pose == 0) return new[] { c.Above("Upright", .8f) };
                if (pose == 2) return new[] { c.Below("Upright", .43f) };
                return new[] { c.Above("Upright", .43f), c.Below("Upright", .8f) };
            }
        }

        static void Frame(VirtualAnimatorController c, VirtualLayer main, VirtualAvatarMask rootOnly, bool undo)
        {
            var frame = Layer(c, undo ? "ShoeHeight To floor" : "ShoeHeight From floor");
            frame.BlendingMode = AnimatorLayerBlendingMode.Additive;
            frame.AvatarMask = rootOnly;
            frame.SyncedLayerIndex = main.VirtualLayerIndex;
            frame.SyncedLayerAffectsTiming = false;
            var states = main.StateMachine.AllStates().Distinct().ToArray();
            var cache = new Dictionary<VirtualMotion, VirtualMotion>();
            VirtualClip identity = null;
            identity = Rotation(null);
            frame.SyncedLayerBehaviourOverrides = states.ToImmutableDictionary(s => s, s => ImmutableList<StateMachineBehaviour>.Empty);
            frame.SyncedLayerMotionOverrides = states.ToImmutableDictionary(s => s, s => Project(s.Motion));

            VirtualMotion Project(VirtualMotion motion)
            {
                if (motion == null) return identity;
                if (cache.TryGetValue(motion, out var known)) return known;
                if (motion is VirtualClip source) return cache[motion] = Rotation(source);
                if (!(motion is VirtualBlendTree original)) return identity;
                var copy = VirtualBlendTree.Create("Floor frame " + original.Name);
                cache[motion] = copy;
                copy.BlendType = original.BlendType; copy.BlendParameter = original.BlendParameter;
                copy.BlendParameterY = original.BlendParameterY; copy.MinThreshold = original.MinThreshold; copy.MaxThreshold = original.MaxThreshold;
                copy.UseAutomaticThresholds = original.UseAutomaticThresholds; copy.NormalizedBlendValues = original.NormalizedBlendValues;
                copy.Children = original.Children.Select(child => new VirtualBlendTree.VirtualChildMotion {
                    Motion = Project(child.Motion), TimeScale = child.TimeScale, Threshold = child.Threshold,
                    Position = child.Position, Mirror = child.Mirror, CycleOffset = child.CycleOffset, DirectBlendParameter = child.DirectBlendParameter
                }).ToImmutableList();
                return copy;
            }
            VirtualClip Rotation(VirtualClip input)
            {
                var src = input?.Settings;
                var clip = VirtualClip.Create(input == null ? "Floor identity" : frame.Name + " " + input.Name);
                // NDMF intentionally leaves the curve cache of immutable VRC proxy clips empty.
                // Read only the SDK reference rotation. The actual locomotion motion remains a proxy.
                var proxy = input != null && input.IsMarkerClip && input.Name.StartsWith("proxy_")
                    ? UnityEditor.AssetDatabase.LoadAssetAtPath<AnimationClip>("Packages/com.vrchat.avatars/Samples/AV3 Demo Assets/Animation/ProxyAnim/" + input.Name + ".anim") : null;
                var axes = "xyzw".Select(axis => proxy ? UnityEditor.AnimationUtility.GetEditorCurve(proxy,
                    UnityEditor.EditorCurveBinding.FloatCurve("", typeof(Animator), "RootQ." + axis)) : input?.GetFloatCurve("", typeof(Animator), "RootQ." + axis)).ToArray();
                float length = Mathf.Max(1f/60, src?.stopTime ?? 1, axes.Max(curve => curve != null && curve.length > 0 ? curve[curve.length-1].time : 0));
                var times = new SortedSet<float> { 0, length };
                foreach (var curve in axes.Where(x => x != null && x.length > 0))
                    foreach (var key in curve.keys) if (key.time > 0 && key.time < length) times.Add(key.time);
                var curves = new[] { new AnimationCurve(), new AnimationCurve(), new AnimationCurve(), new AnimationCurve() };
                var turn = Quaternion.Euler(0, -(src?.orientationOffsetY ?? 0), 0);
                Quaternion previous = Quaternion.identity;
                foreach (var t in times)
                {
                    var q = turn * new Quaternion(axes[0]?.Evaluate(t) ?? 0, axes[1]?.Evaluate(t) ?? 0, axes[2]?.Evaluate(t) ?? 0, axes[3]?.Evaluate(t) ?? 1).normalized;
                    if (src?.mirror == true) q = new Quaternion(q.x,-q.y,-q.z,q.w);
                    if (undo) q = Quaternion.Inverse(q);
                    if (Quaternion.Dot(previous, q) < 0) q = new Quaternion(-q.x,-q.y,-q.z,-q.w);
                    previous = q;
                    for (int i = 0; i < 4; i++) curves[i].AddKey(new Keyframe(t, q[i]));
                }
                for (int i = 0; i < 4; i++) clip.SetFloatCurve("", typeof(Animator), "RootQ." + "xyzw"[i], curves[i]);
                foreach (var key in new[] { "RootT.x", "RootT.y", "RootT.z", "Spine Front-Back" })
                    clip.SetFloatCurve("", typeof(Animator), key, AnimationCurve.Constant(0, length, 0));
                var cfg = clip.Settings; cfg.loopTime = src?.loopTime ?? true;
                cfg.loopBlendOrientation = cfg.loopBlendPositionY = cfg.loopBlendPositionXZ = true;
                cfg.keepOriginalOrientation = cfg.keepOriginalPositionY = cfg.keepOriginalPositionXZ = true; cfg.heightFromFeet = false;
                cfg.hasAdditiveReferencePose = input != null; clip.Settings = cfg;
                if (input != null) { clip.AdditiveReferencePoseClip = identity; clip.AdditiveReferencePoseTime = 0; }
                return clip;
            }
        }

        static void BodyLayer(VirtualAnimatorController c, IReadOnlyList<float> offsets)
        {
            var layer = Layer(c, "ShoeHeight Body"); layer.BlendingMode = AnimatorLayerBlendingMode.Additive;
            var machine = layer.StateMachine;
            VirtualClip Offset(string name, float y)
            {
                var clip = VirtualClip.Create(name);
                // Identical identity rotation and zero muscle in reference and targets: the only delta is RootT.y.
                // Unity's humanoid importer ignores a root-only additive motion without a muscle binding.
                foreach (var (key, value) in new[] { ("RootT.x", 0f), ("RootT.y", 1 + y), ("RootT.z", 0f),
                    ("RootQ.x", 0f), ("RootQ.y", 0f), ("RootQ.z", 0f), ("RootQ.w", 1f), ("Spine Front-Back", 0f) })
                    clip.SetFloatCurve("", typeof(Animator), key, AnimationCurve.Constant(0, 1, value));
                var s = clip.Settings; s.loopTime = s.loopBlendOrientation = s.loopBlendPositionY = s.loopBlendPositionXZ = true;
                s.keepOriginalOrientation = s.keepOriginalPositionY = s.keepOriginalPositionXZ = true; s.heightFromFeet = false;
                clip.Settings = s; return clip;
            }
            var reference = Offset("Neutral", 0);
            machine.AnyStateTransitions = offsets.Select((offset, i) =>
            {
                var clip = Offset("Rise " + i, offset);
                var settings = clip.Settings; settings.hasAdditiveReferencePose = true; clip.Settings = settings;
                clip.AdditiveReferencePoseClip = reference; clip.AdditiveReferencePoseTime = 0;
                var state = machine.AddState("Height " + i, clip); state.WriteDefaultValues = true;
                if (i == 0) machine.DefaultState = state;
                return When.To(state, Blend, Index(Level, i));
            }).ToImmutableList();
        }
    }
}
