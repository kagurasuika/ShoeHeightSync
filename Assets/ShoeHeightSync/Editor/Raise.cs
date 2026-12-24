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
    /// Makes the avatar stand higher or lower while it is worn, and takes the viewpoint along. No pose is ever played for it.
    /// The body: an additive layer changes nothing but the height of whatever pose is playing, on every client.
    /// The viewpoint of the wearer: VRChat's Temporary Pose Space puts it where the head of the playing pose is, so it is entered
    /// over and over while the body changes height, and then left alone until the shoes change again.
    /// Pose tools adjust their height the same way.
    /// </summary>
    internal static class Raise
    {
        const string P = BuildPass.Param;
        public const string Level = P + "/Level", Busy = P + "/Busy";
        public const string Still = P + "/Still", Follow = P + "/Follow", Count = P + "/Count";
        const string Held = P + "/Held", Clock = P + "/Clock", Nothing = P + "/Nothing";
        const int Enters = 14;              // one call is not reliable while the IK is blending; pose tools repeat it as well
        const float BodySeconds = 0.15f;    // the body glides to its new height
        const float FollowSeconds = 0.35f;  // and the viewpoint follows until it has certainly arrived
        const float SettleSeconds = 0.4f;   // time for the standing pose to blend in after walking or landing
        const float RiseSeconds = 1f;       // and after crouching or lying: that goes through the crouching pose first
        // The playing pose must be a standing one. VRChat's own controller stands above 0.7, pose tools have a half crouch up to 0.8.
        const float Standing = 0.82f, NotStanding = 0.8f;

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

        // The head and hands stay with the wearer all the time. The hip goes by the animation while the height changes, as in pose tools.
        static VRCAnimatorTrackingControl Hip(Tracking to)
        {
            var b = ScriptableObject.CreateInstance<VRCAnimatorTrackingControl>();
            b.trackingHip = to;
            return b;
        }

        /// <param name="offsets">Metres for every value of the Level parameter. Entry 0 is 0.</param>
        /// <returns>What went wrong, or null.</returns>
        public static string Install(AnimatorServicesContext asc, Animator animator, IReadOnlyList<float> offsets)
        {
            if (!asc.ControllerContext.Controllers.TryGetValue(VRCAvatarDescriptor.AnimLayerType.Base, out var c) || c == null) return "模型没有动作（Base）控制器";
            foreach (var (name, type) in new[] { ("IsLocal", Type.Bool), ("Grounded", Type.Bool), ("Seated", Type.Bool), ("InStation", Type.Bool), ("AFK", Type.Bool),
                ("VRCEmote", Type.Int), ("VelocityMagnitude", Type.Float), ("Upright", Type.Float), (Level, Type.Int), (Busy, Type.Bool),
                (Still, Type.Float), (Follow, Type.Bool), (Held, Type.Int), (Count, Type.Int), (Clock, Type.Float), (Nothing, Type.Float) }) c.Declare(name, type);
            if (c.Parameters["Upright"].type != Type.Float || !c.IsNumber("VelocityMagnitude")) return "动作控制器里 Upright 或 VelocityMagnitude 的参数类型不对";

            WatchOthers(asc);
            float unit = 1 / (animator.humanScale * animator.transform.lossyScale.y); // metres to RootT
            StillLayer(c);
            ClockLayer(c);
            ViewLayer(c, offsets.Count);
            BodyLayer(c, offsets.Select(o => o * unit).ToList());
            return null;
        }

        /// <summary>
        /// Sitting and posing tools use the same pose space. Learn when they take it and when they are done with it.
        /// Many of them also clear it whenever the avatar is back in a plain standing pose, whether they had moved the viewpoint or not.
        /// That would drop the viewpoint of the shoes after every crouch, so the clearing is left to our own layer, which does it when they had.
        /// Seats always move the viewpoint, so the sitting layer keeps its own.
        /// </summary>
        static void WatchOthers(AnimatorServicesContext asc)
        {
            foreach (var pair in asc.ControllerContext.Controllers.Where(p => p.Key is VRCAvatarDescriptor.AnimLayerType).ToList())
                foreach (var state in pair.Value.Layers.Where(l => l.StateMachine != null).SelectMany(l => l.StateMachine.AllStates()))
                {
                    var last = state.Behaviours.OfType<VRCAnimatorTemporaryPoseSpace>().LastOrDefault();
                    if (!last) continue;
                    pair.Value.Declare(Busy, Type.Bool);
                    if (!last.enterPoseSpace && !Equals(pair.Key, VRCAvatarDescriptor.AnimLayerType.Sitting))
                        state.Behaviours = state.Behaviours.RemoveAll(b => b is VRCAnimatorTemporaryPoseSpace);
                    state.Behaviours = state.Behaviours.Add(Drive(true, Set(Busy, last.enterPoseSpace ? 1 : 0)));
                }
        }

        static AnimationCurve Flat(float v, float seconds) => AnimationCurve.Constant(0, seconds, v);

        static VirtualClip Number(string name, string parameter, AnimationCurve curve)
        {
            var clip = VirtualClip.Create(name);
            clip.SetFloatCurve("", typeof(Animator), parameter, curve);
            return clip;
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

        /// <summary>Still = 1 while the wearer has been standing without moving for a moment, so the playing pose is a plain standing one.</summary>
        static void StillLayer(VirtualAnimatorController c)
        {
            var machine = Layer(c, "ShoeHeight Still").StateMachine;
            var moving = State(machine, "Moving", Number("0", Still, Flat(0, 1)));
            var settle = State(machine, "Settling", Number("0", Still, Flat(0, SettleSeconds)));
            var low = State(machine, "Low", Number("0", Still, Flat(0, 1)));
            var rise = State(machine, "Getting up", Number("0", Still, Flat(0, RiseSeconds)));
            var still = State(machine, "Still", Number("1", Still, Flat(1, 1)));
            machine.DefaultState = moving;

            // Walking off while getting up counts as getting up again, so the longer wait is never skipped.
            ImmutableList<VirtualStateTransition> Moved(VirtualState to) => new[] { c.Is("Grounded", false), c.Is("Seated", true), c.Is("InStation", true), c.Is("AFK", true), c.Is("VRCEmote", true),
                c.Above("VelocityMagnitude", 0.05f) }.Select(n => When.To(to, 0, n)).Prepend(When.To(low, 0, c.Below("Upright", NotStanding))).ToImmutableList();
            VirtualStateTransition Standstill(VirtualState to) => When.To(to, 0, c.Is("Grounded", true), c.Is("Seated", false), c.Is("InStation", false), c.Is("AFK", false),
                c.Is("VRCEmote", false), c.Below("VelocityMagnitude", 0.05f), c.Above("Upright", Standing));
            moving.Transitions = ImmutableList.Create(When.To(low, 0, c.Below("Upright", NotStanding)), Standstill(settle));
            low.Transitions = ImmutableList.Create(Standstill(rise));
            settle.Transitions = Moved(moving).Add(When.After(still, 1));
            rise.Transitions = Moved(low).Add(When.After(still, 1));
            still.Transitions = Moved(moving);
        }

        /// <summary>Clock = seconds since the viewpoint started to follow. The behaviour also keeps optimizers from turning the layer into a blend tree, which has no time.</summary>
        static void ClockLayer(VirtualAnimatorController c)
        {
            var machine = Layer(c, "ShoeHeight Clock").StateMachine;
            var stop = State(machine, "Stopped", Number("0", Clock, Flat(0, 1)));
            var run = State(machine, "Running", Number("Seconds", Clock, AnimationCurve.Linear(0, 0, 1, 1)), Drive(true, Set(Count, 0)));
            machine.DefaultState = stop;
            stop.Transitions = ImmutableList.Create(When.To(run, 0, c.Is(Follow, true)));
            run.Transitions = ImmutableList.Create(When.To(stop, 0, c.Is(Follow, false)));
        }

        /// <summary>
        /// Runs for the wearer only, once for every change of shoes: enter pose space until the body has arrived, then keep the viewpoint.
        /// Deliberately not a reason to do it again: Upright. It changes with every crouch, and for good when the headset sits higher or lower
        /// than VRChat expects (SteamVR seated/standing, playspace movers), which used to send the avatar up and down without end.
        /// Once another tool or a seat has moved the viewpoint and is done, it is cleared here first, for them too.
        /// </summary>
        static void ViewLayer(VirtualAnimatorController c, int levels)
        {
            var machine = Layer(c, "ShoeHeight View").StateMachine;
            VirtualClip Wait(float seconds) => Number("Wait", Nothing, Flat(0, seconds));
            VRC_AvatarParameterDriver.Parameter Param(VRC_AvatarParameterDriver.ChangeType type, string name, float value, string source = null) =>
                new VRC_AvatarParameterDriver.Parameter { type = type, name = name, value = value, source = source };
            VRCAvatarParameterDriver Another() => Drive(true, Param(VRC_AvatarParameterDriver.ChangeType.Add, Count, 1));

            var boot = State(machine, "Loading", Wait(1.5f));
            var idle = State(machine, "Default view", Wait(1));
            var start = State(machine, "Start", Wait(1), PoseSpace(true), Hip(Tracking.Animation),
                Drive(true, Param(VRC_AvatarParameterDriver.ChangeType.Copy, Held, 0, Level), Set(Follow, 1)));
            var a = State(machine, "Follow A", Wait(1), PoseSpace(true), Another());
            var b = State(machine, "Follow B", Wait(1), PoseSpace(true), Another());
            var done = State(machine, "Arrived", Wait(1), PoseSpace(true), Hip(Tracking.Tracking), Drive(true, Set(Follow, 0)));
            var stop = State(machine, "Interrupted", Wait(1), Hip(Tracking.Tracking), Drive(true, Set(Follow, 0)));
            var handOver = State(machine, "Hand over", Wait(1), Drive(true, Set(Follow, 0))); // whoever takes over has set the tracking it needs
            var release = State(machine, "Clear and release", Wait(0.1f), PoseSpace(false), Hip(Tracking.Tracking));
            var away = State(machine, "Waiting", Wait(1));
            var clear = State(machine, "Clear", Wait(0.1f), PoseSpace(false));
            machine.DefaultState = boot;

            var taken = new[] { c.Is("Seated", true), c.Is("InStation", true), c.Is(Busy, true) };
            var free = new[] { c.Is("Seated", false), c.Is("InStation", false), c.Is(Busy, false) };
            var go = new[] { c.Is(Level, true), c.Is(Still, true), c.Is(Busy, false) };

            var loaded = When.After(away, 1);
            loaded.Conditions = ImmutableList.Create(c.Is("IsLocal", true));
            boot.Transitions = ImmutableList.Create(loaded);
            List<VirtualStateTransition> Taken() => taken.Select(t => When.To(away, 0, t)).ToList();
            idle.Transitions = Taken().Append(When.To(start, 0, go)).ToImmutableList();
            start.Transitions = ImmutableList.Create(When.To(a, 0, c.Is(Follow, true), c.Above(Clock, 0))); // the clock runs and Count starts from 0
            foreach (var (here, next) in new[] { (a, b), (b, a) })
                here.Transitions = taken.Select(t => When.To(handOver, 0, t)).Append(When.To(stop, 0, c.Is(Still, false)))
                    .Append(When.To(done, 0, c.Above(Count, Enters - 1), c.Above(Clock, FollowSeconds)))
                    .Append(When.To(next, 0, c.Below(Count, Enters))).Append(When.To(next, 0, c.Below(Clock, FollowSeconds + 0.001f))).ToImmutableList();
            stop.Transitions = Taken().Append(When.To(clear, 0, c.Is(Level, false))).Append(When.To(start, 0, go)).ToImmutableList();
            handOver.Transitions = ImmutableList.Create(When.To(release, 0, free));
            away.Transitions = ImmutableList.Create(When.To(clear, 0, free));
            release.Transitions = ImmutableList.Create(When.After(idle, 1));
            clear.Transitions = ImmutableList.Create(When.After(idle, 1));

            var held = ImmutableList.CreateBuilder<VirtualStateTransition>();
            for (int i = 1; i < levels; i++)
            {
                var view = State(machine, $"View {i}", Wait(1));
                held.Add(When.To(view, 0, new AnimatorCondition { parameter = Held, mode = Mode.Equals, threshold = i }));
                view.Transitions = Taken()
                    .Append(When.To(clear, 0, c.Is(Level, false)))
                    .Append(When.To(start, 0, go.Append(new AnimatorCondition { parameter = Level, mode = Mode.NotEqual, threshold = i }).ToArray())).ToImmutableList();
            }
            done.Transitions = held.ToImmutable();
        }

        /// <summary>Moves the body, whatever the layers above are playing. Additive, so standing, walking, crouching and poses stay as they are.</summary>
        static void BodyLayer(VirtualAnimatorController c, IReadOnlyList<float> rise)
        {
            var layer = Layer(c, "ShoeHeight Body");
            layer.BlendingMode = AnimatorLayerBlendingMode.Additive;
            var machine = layer.StateMachine;
            // Unity ignores the body height of an additive clip that has no muscle curve at all, so one is kept at 0.
            VirtualClip Body(string name, float height)
            {
                var body = Root(name, height);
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
                return When.To(state, BodySeconds, new AnimatorCondition { parameter = Level, mode = Mode.Equals, threshold = i });
            }).ToImmutableList();
        }

        static VirtualClip Root(string name, float height)
        {
            var clip = VirtualClip.Create(name);
            foreach (var (curve, value) in new[] { ("RootT.x", 0), ("RootT.y", height), ("RootT.z", 0), ("RootQ.x", 0), ("RootQ.y", 0), ("RootQ.z", 0), ("RootQ.w", 1) })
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
