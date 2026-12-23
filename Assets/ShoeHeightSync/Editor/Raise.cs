using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using nadena.dev.ndmf.animator;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;
using Mode = UnityEditor.Animations.AnimatorConditionMode;
using Type = UnityEngine.AnimatorControllerParameterType;
using Tracking = VRC.SDKBase.VRC_AnimatorTrackingControl.TrackingType;

namespace ShoeHeightSync
{
    /// <summary>Conditions that fit whatever type another tool already gave the parameter.</summary>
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
            var t = To(state, 0);
            t.ExitTime = exitTime;
            return t;
        }
    }

    /// <summary>
    /// Makes the avatar stand higher or lower while it is worn, and takes the viewpoint along.
    /// The body is moved by the height of the humanoid pose, on every client. The viewpoint of the wearer can only be moved by
    /// VRChat's Temporary Pose Space, which puts it where the head is: so the head is held still at exactly the wanted height for a moment.
    /// </summary>
    internal static class Raise
    {
        const string P = BuildPass.Param;
        public const string Level = P + "/Level", Busy = P + "/Busy", Lost = P + "/Lost";
        const string Up = P + "/Up", Latched = P + "/Latched", Held = P + "/Held", Count = P + "/Count", Clock = P + "/Clock", Hold = P + "/Hold";
        const string StandStill = "91e5518865a04934b82b8aba11398609"; // proxy_stand_still of the VRChat SDK
        const int Enters = 14;          // one call is not reliable while the IK is blending; locomotion tools repeat it as well
        const float LowUpright = 0.8f, StandingUpright = 0.9f;

        public static VRCAvatarParameterDriver Drive(bool localOnly, params VRC_AvatarParameterDriver.Parameter[] what)
        {
            var d = ScriptableObject.CreateInstance<VRCAvatarParameterDriver>();
            d.localOnly = localOnly; d.parameters = what.ToList();
            return d;
        }

        public static VRC_AvatarParameterDriver.Parameter Set(string name, float value) =>
            new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Set, name = name, value = value };

        static VRCAnimatorTemporaryPoseSpace PoseSpace(bool enter)
        {
            var b = ScriptableObject.CreateInstance<VRCAnimatorTemporaryPoseSpace>();
            b.enterPoseSpace = enter; b.fixedDelay = true; b.delayTime = 0;
            return b;
        }

        static VRCAnimatorTrackingControl HeadAndHip(Tracking to)
        {
            var b = ScriptableObject.CreateInstance<VRCAnimatorTrackingControl>();
            b.trackingHead = to; b.trackingHip = to;
            return b;
        }

        /// <param name="offsets">Metres for every value of the Level parameter. Entry 0 is 0.</param>
        /// <returns>What went wrong, or null.</returns>
        public static string Install(AnimatorServicesContext asc, VRCAvatarDescriptor avatar, Animator animator, IReadOnlyList<float> offsets)
        {
            if (!asc.ControllerContext.Controllers.TryGetValue(VRCAvatarDescriptor.AnimLayerType.Base, out var c) || c == null) return "模型没有动作（Base）控制器";
            foreach (var (name, type) in new[] { ("IsLocal", Type.Bool), ("Grounded", Type.Bool), ("Seated", Type.Bool), ("InStation", Type.Bool), ("AFK", Type.Bool),
                ("VRCEmote", Type.Int), ("VelocityMagnitude", Type.Float), ("Upright", Type.Float), (Level, Type.Int), (Busy, Type.Bool), (Lost, Type.Bool),
                (Up, Type.Float), (Latched, Type.Bool), (Held, Type.Int), (Count, Type.Int), (Clock, Type.Float), (Hold, Type.Bool) }) c.Declare(name, type, name == Up ? 1 : 0);
            if (c.Parameters["Upright"].type != Type.Float || !c.IsNumber("VelocityMagnitude")) return "动作控制器里 Upright 或 VelocityMagnitude 的参数类型不对";

            WatchOthers(asc);
            var pose = StandingPose(animator);
            float unit = 1 / (animator.humanScale * animator.transform.lossyScale.y); // metres to RootT
            UprightLayer(c);
            ViewLayer(c, offsets.Count);
            PoseLayer(c, pose, avatar.ViewPosition.y * unit);
            BodyLayer(c, offsets.Select(o => o * unit).ToList());
            return null;
        }

        /// <summary>Sitting and posing tools use the same pose space. Learn when they take it and when they have cleared it.</summary>
        static void WatchOthers(AnimatorServicesContext asc)
        {
            foreach (var pair in asc.ControllerContext.Controllers.Where(p => p.Key is VRCAvatarDescriptor.AnimLayerType).ToList())
                foreach (var state in pair.Value.Layers.Where(l => l.StateMachine != null).SelectMany(l => l.StateMachine.AllStates()))
                {
                    var last = state.Behaviours.OfType<VRCAnimatorTemporaryPoseSpace>().LastOrDefault();
                    if (!last) continue;
                    pair.Value.Declare(Busy, Type.Bool); pair.Value.Declare(Lost, Type.Bool);
                    state.Behaviours = state.Behaviours.Add(last.enterPoseSpace ? Drive(true, Set(Busy, 1)) : Drive(true, Set(Busy, 0), Set(Lost, 1)));
                }
        }

        static AnimationCurve Flat(float v, float seconds) => AnimationCurve.Constant(0, seconds, v);

        static VirtualClip Number(string name, string parameter, float value, float seconds = 1)
        {
            var clip = VirtualClip.Create(name);
            clip.SetFloatCurve("", typeof(Animator), parameter, Flat(value, seconds));
            return clip;
        }

        static VirtualBlendTree Mix(string name, string by, params (float at, VirtualMotion motion)[] items)
        {
            var tree = VirtualBlendTree.Create(name);
            tree.BlendType = BlendTreeType.Simple1D; tree.BlendParameter = by; tree.UseAutomaticThresholds = false;
            tree.Children = items.Select(i => new VirtualBlendTree.VirtualChildMotion { Motion = i.motion, Threshold = i.at }).ToImmutableList();
            return tree;
        }

        static VirtualLayer Layer(VirtualAnimatorController c, string name)
        {
            var layer = c.AddLayer(new LayerPriority(100000), name); // after everything that poses the body
            layer.DefaultWeight = 1;
            return layer;
        }

        static VirtualState State(VirtualStateMachine machine, string name, VirtualMotion motion, params StateMachineBehaviour[] does)
        {
            var s = machine.AddState(name, motion);
            s.WriteDefaultValues = true;
            s.Behaviours = does.ToImmutableList();
            return s;
        }

        /// <summary>Follows Upright until told to keep the value: once pose space moves the viewpoint, Upright moves with it.</summary>
        static void UprightLayer(VirtualAnimatorController c)
        {
            var machine = Layer(c, "ShoeHeight Upright").StateMachine;
            VirtualMotion Copy(string from) => Mix("Copy " + from, from, (0, Number("0", Up, 0)), (1, Number("1", Up, 1)));
            var follow = State(machine, "Follow", Copy("Upright"));
            var keep = State(machine, "Keep", Copy(Up));
            machine.DefaultState = follow;
            follow.Transitions = ImmutableList.Create(When.To(keep, 0, c.Is(Latched, true)));
            keep.Transitions = ImmutableList.Create(When.To(follow, 0, c.Is(Latched, false)));
        }

        /// <summary>Runs for the wearer only. Off -> wait until standing still -> hold the head at the right height -> move the viewpoint there -> track again.</summary>
        static void ViewLayer(VirtualAnimatorController c, int levels)
        {
            var machine = Layer(c, "ShoeHeight View").StateMachine;
            VirtualClip Wait(float seconds) => Number("Wait", Clock, 0, seconds);

            var boot = State(machine, "Loading", Wait(1.5f));
            var idle = State(machine, "Default view", Wait(1));
            var settle = State(machine, "Settle", Wait(0.25f), Drive(true, Set(Latched, 0), Set(Lost, 0), Set(Count, 0)));
            var latch = State(machine, "Latch", Wait(0.05f), Drive(true, Set(Latched, 1),
                new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Copy, source = Level, name = Held }));
            var freeze = State(machine, "Hold head", Wait(1), Drive(true, Set(Hold, 1)));
            var one = new VRC_AvatarParameterDriver.Parameter { type = VRC_AvatarParameterDriver.ChangeType.Add, name = Count, value = 1 };
            var a = State(machine, "Move view A", Wait(1), PoseSpace(true), Drive(true, one));
            var b = State(machine, "Move view B", Wait(1), PoseSpace(true), Drive(true, one));
            var release = State(machine, "Track again", Wait(0.1f), HeadAndHip(Tracking.Tracking), Drive(true, Set(Hold, 0)));
            var away = State(machine, "Seat or pose tool", Wait(1));
            var clear = State(machine, "Clear", Wait(0.1f), PoseSpace(false), Drive(true, Set(Lost, 0)));
            machine.DefaultState = boot;

            var standing = new[] { c.Is("Grounded", true), c.Is("Seated", false), c.Is("InStation", false), c.Is("AFK", false), c.Is("VRCEmote", false), c.Is(Busy, false),
                c.Below("VelocityMagnitude", 0.05f), c.Above("Upright", StandingUpright), c.Is(Level, true) };
            var not = new[] { c.Is("Grounded", false), c.Is("Seated", true), c.Is("InStation", true), c.Is("AFK", true), c.Is("VRCEmote", true), c.Is(Busy, true),
                c.Above("VelocityMagnitude", 0.05f), c.Below("Upright", StandingUpright), c.Is(Level, false) };

            var loaded = When.After(idle, 1);
            loaded.Conditions = ImmutableList.Create(c.Is("IsLocal", true));
            boot.Transitions = ImmutableList.Create(loaded);
            idle.Transitions = ImmutableList.Create(When.To(settle, 0, standing));
            settle.Transitions = not.Select(n => When.To(idle, 0, n)).Append(When.After(latch, 1)).ToImmutableList();
            latch.Transitions = ImmutableList.Create(When.After(freeze, 1));
            freeze.Transitions = ImmutableList.Create(When.After(a, 0.3f));
            a.Transitions = ImmutableList.Create(When.To(release, 0, c.Above(Count, Enters - 1)), When.To(b, 0, c.Below(Count, Enters)));
            b.Transitions = ImmutableList.Create(When.To(release, 0, c.Above(Count, Enters - 1)), When.To(a, 0, c.Below(Count, Enters)));
            clear.Transitions = ImmutableList.Create(When.After(idle, 1));
            away.Transitions = ImmutableList.Create(When.To(clear, 0, c.Is("Seated", false), c.Is("InStation", false), c.Is(Busy, false)));

            var held = ImmutableList.CreateBuilder<VirtualStateTransition>();
            for (int i = 1; i < levels; i++)
            {
                var hold = State(machine, $"View {i}", Wait(1));
                held.Add(When.To(hold, 0, new AnimatorCondition { parameter = Held, mode = Mode.Equals, threshold = i }));
                hold.Transitions = ImmutableList.Create(
                    When.To(away, 0, c.Is("Seated", true)), When.To(away, 0, c.Is("InStation", true)), When.To(away, 0, c.Is(Busy, true)),
                    When.To(clear, 0, new AnimatorCondition { parameter = Level, mode = Mode.NotEqual, threshold = i }),
                    When.To(clear, 0, c.Is(Lost, true)),
                    When.To(clear, 0, c.Below("Upright", LowUpright))); // crouching starts from the normal viewpoint; put back after standing up
            }
            release.Transitions = held.ToImmutable();
        }

        /// <summary>
        /// Holds the head for the view layer. It is a layer of its own, with exactly these two states: once a layer has played a humanoid pose,
        /// Unity lets only the state it came from pass the layers below through. Any further empty state would drop the body to the floor.
        /// The behaviour also keeps optimizers from merging the two into one blend tree, which would have the same effect.
        /// </summary>
        static void PoseLayer(VirtualAnimatorController c, StandPose pose, float viewHeight)
        {
            var machine = Layer(c, "ShoeHeight Pose").StateMachine;
            var pass = State(machine, "Pass", Number("Wait", Clock, 0));
            var stand = State(machine, "Stand", Mix("Stand", Up, (LowUpright, pose.Clip("Stand low", (LowUpright - 1) * viewHeight)), (1, pose.Clip("Stand", 0))), HeadAndHip(Tracking.Animation));
            machine.DefaultState = pass;
            pass.Transitions = ImmutableList.Create(When.To(stand, 0, c.Is(Hold, true)));
            stand.Transitions = ImmutableList.Create(When.To(pass, 0, c.Is(Hold, false)));
        }

        /// <summary>Moves the body, whatever the layers above are playing. Additive, so walking, crouching and poses stay as they are.</summary>
        static void BodyLayer(VirtualAnimatorController c, IReadOnlyList<float> rise)
        {
            var layer = Layer(c, "ShoeHeight Body");
            layer.BlendingMode = AnimatorLayerBlendingMode.Additive;
            var machine = layer.StateMachine;
            // Unity ignores the body height of an additive clip that has no muscle curve at all, so one is kept at 0.
            VirtualClip Body(string name, float height)
            {
                var body = StandPose.Root(name, Vector3.up * height, Quaternion.identity);
                body.SetFloatCurve("", typeof(Animator), "Spine Front-Back", Flat(0, 1));
                return body;
            }
            var neutral = Body("Neutral", 1);
            machine.AnyStateTransitions = rise.Select((r, i) =>
            {
                var clip = Body($"Rise {i}", 1 + r);
                var settings = clip.Settings; settings.hasAdditiveReferencePose = true; clip.Settings = settings;
                clip.AdditiveReferencePoseClip = neutral; clip.AdditiveReferencePoseTime = 0;
                var state = State(machine, $"Height {i}", clip);
                if (i == 0) machine.DefaultState = state;
                return When.To(state, 0.15f, new AnimatorCondition { parameter = Level, mode = Mode.Equals, threshold = i });
            }).ToImmutableList();
        }

        /// <summary>The avatar's own rest pose with the arms hanging, with the head exactly where the view ball expects it.</summary>
        static StandPose StandingPose(Animator animator)
        {
            var root = animator.transform;
            var saved = root.GetComponentsInChildren<Transform>(true).Select(t => (t, t.localPosition, t.localRotation, t.localScale)).ToList();
            try
            {
                root.position = Vector3.zero; root.rotation = Quaternion.identity;
                var head = animator.GetBoneTransform(HumanBodyBones.Head);
                var target = head.position;
                using (var handler = new HumanPoseHandler(animator.avatar, root))
                {
                    var pose = new HumanPose();
                    handler.GetHumanPose(ref pose);
                    var idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(StandStill));
                    if (idle)
                        for (int i = 0; i < HumanTrait.MuscleCount; i++)
                        {
                            if (!StandPose.Arm(HumanTrait.MuscleName[i])) continue;
                            var curve = AnimationUtility.GetEditorCurve(idle, EditorCurveBinding.FloatCurve("", typeof(Animator), HumanTrait.MuscleName[i]));
                            pose.muscles[i] = curve?.Evaluate(0) ?? 0;
                        }
                    // The pose is stored around its centre of mass, which the arms move. Correct until the head is back.
                    for (int i = 0; i < 6; i++)
                    {
                        handler.SetHumanPose(ref pose);
                        pose.bodyPosition += (target - head.position) / (animator.humanScale * root.lossyScale.y);
                    }
                    return new StandPose { position = pose.bodyPosition, rotation = pose.bodyRotation, muscles = (float[])pose.muscles.Clone() };
                }
            }
            finally { foreach (var (t, p, r, s) in saved) { t.localPosition = p; t.localRotation = r; t.localScale = s; } }
        }

        sealed class StandPose
        {
            public Vector3 position; public Quaternion rotation; public float[] muscles;

            public static bool Arm(string muscle) => muscle.Contains("Arm") || muscle.Contains("Forearm") || muscle.Contains("Shoulder") || muscle.Contains("Hand");

            public VirtualClip Clip(string name, float rise)
            {
                var clip = Root(name, position + Vector3.up * rise, rotation);
                for (int i = 0; i < muscles.Length; i++)
                {
                    var muscle = HumanTrait.MuscleName[i];
                    // Eyes, jaw and fingers have nothing to do with the height, and fingers are named differently in clips.
                    if (HumanTrait.BoneFromMuscle(i) is int bone && (bone == (int)HumanBodyBones.LeftEye || bone == (int)HumanBodyBones.RightEye || bone == (int)HumanBodyBones.Jaw
                        || bone >= (int)HumanBodyBones.LeftThumbProximal && bone <= (int)HumanBodyBones.RightLittleDistal)) continue;
                    clip.SetFloatCurve("", typeof(Animator), muscle, Flat(muscles[i], 1));
                }
                return clip;
            }

            public static VirtualClip Root(string name, Vector3 t, Quaternion q)
            {
                var clip = VirtualClip.Create(name);
                foreach (var (curve, value) in new[] { ("RootT.x", t.x), ("RootT.y", t.y), ("RootT.z", t.z), ("RootQ.x", q.x), ("RootQ.y", q.y), ("RootQ.z", q.z), ("RootQ.w", q.w) })
                    clip.SetFloatCurve("", typeof(Animator), curve, Flat(value, 1));
                // Bake the root into the pose, as VRChat's own standing clips do: no root motion.
                var s = clip.Settings;
                s.loopTime = true; s.loopBlendOrientation = s.loopBlendPositionY = s.loopBlendPositionXZ = true;
                s.keepOriginalOrientation = s.keepOriginalPositionY = s.keepOriginalPositionXZ = true; s.heightFromFeet = false;
                clip.Settings = s;
                return clip;
            }
        }
    }
}
