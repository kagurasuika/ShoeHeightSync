#if SHOE_AV3EMULATOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Lyuma.Av3Emulator.Runtime;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

namespace ShoeHeightSync.Dev
{
    /// <summary>
    /// Changes outfits in Play mode with the Av3 Emulator and writes down what happened. This is the only check that runs the parameter drivers,
    /// tracking controls and pose space together, so run it after every change to Raise.cs.
    /// It cannot replace VRChat itself: the emulator has no IK.
    /// </summary>
    public static class PlayProbe
    {
        public const string Result = "Library/ShoeHeightSync/probe.txt";
        const float Settle = 2.5f;
        const float Fall = 100;   // mm. More than that is the body falling to the floor.
        const float Dip = 1;      // mm. How far the body may leave the range between its old and its new height on the way.
        const float Turn = 0.5f;  // degrees. Changing shoes must not change the pose.

        [MenuItem("Tools/鞋底高度同步 开发/运行模式：逐套换装并记录")]
        public static void RunOnMannequin() => Run(Mannequin.Name, Mannequin.Outfit, false, Mannequin.Outfits.Select(o => (o.value, o.shoe ?? o.outfit, (float?)(o.mm - Mannequin.Outfits[0].mm))).ToArray());

        [MenuItem("Tools/鞋底高度同步 开发/运行模式：逐套换装并记录", true)]
        static bool CanRun() => EditorApplication.isPlaying;

        /// <param name="avatar">Name of the avatar object in the scene.</param>
        /// <param name="parameter">The Int or Bool parameter that changes outfits.</param>
        /// <param name="vr">True starts in VR with headset and controllers, false on the desktop. Pose tools behave differently in the two.</param>
        /// <param name="outfits">Value, label, and the expected height over the main shoe in millimetres (null = do not judge). The first one must be the main shoe.</param>
        public static void Run(string avatar, string parameter, bool vr, params (int value, string label, float? mm)[] outfits)
        {
            if (!EditorApplication.isPlaying) throw new InvalidOperationException("先进入 Play。");
            Application.runInBackground = true;
            Directory.CreateDirectory(Path.GetDirectoryName(Result));
            File.WriteAllText(Result, "");

            LyumaAv3Runtime me = UnityEngine.Object.FindObjectsOfType<LyumaAv3Runtime>().First(r => r.name == avatar);
            LyumaAv3Runtime Mirror() => UnityEngine.Object.FindObjectsOfType<LyumaAv3Runtime>().FirstOrDefault(r => r.name.StartsWith(avatar) && r.name.Contains("Mirror"));
            if (vr) { me.VRMode = true; me.TrackingType = LyumaAv3Runtime.TrackingTypeIndex.HeadHands; }
            bool wobble = false, deep = false;
            void Set(string name, int value)
            {
                if (me.IntToIndex.TryGetValue(name, out int i)) me.Ints[i].value = value;
                else if (me.BoolToIndex.TryGetValue(name, out i)) me.Bools[i].value = value != 0;
                else throw new ArgumentException($"模型没有参数 {name}");
            }
            bool Is(string name) => me.BoolToIndex.TryGetValue(name, out int b) ? me.Bools[b].value : me.FloatToIndex.TryGetValue(name, out b) && me.Floats[b].value > 0.5f;
            // The mirror copy has no humanoid avatar in the emulator, so go by the path of the bone.
            var bone = me.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips);
            string path = AnimationUtility.CalculateTransformPath(bone, me.transform);
            float Hips(LyumaAv3Runtime r) => r && r.transform.Find(path) ? (r.transform.Find(path).position.y - r.transform.position.y) * 1000 : float.NaN;
            float uploaded = me.GetComponent<VRCAvatarDescriptor>().ViewPosition.y;
            float View() => (me.IKTrackingOutputData.ViewPosition.y - uploaded) * 1000;
            var animator = me.GetComponent<Animator>();
            var limbs = new[] { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Neck, HumanBodyBones.Head, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot }
                .Select(animator.GetBoneTransform).Where(t => t).ToArray();
            // How much lower the head is in the idle animation than in the rest pose the view ball was placed in, measured with the main shoe on.
            float Idle = 0;
            float Eyes() { var d = me.IKTrackingOutputData; var h = animator.GetBoneTransform(HumanBodyBones.Head); return me.transform.InverseTransformPoint(h.TransformPoint(d.HeadRelativeViewPosition)).y; }
            Quaternion[] Pose() => limbs.Select(t => t.localRotation).ToArray();

            // still: only the shoes change, so nothing but the height may move. moves: how often the viewpoint may go to another height.
            var steps = new List<(string label, float? mm, bool standing, bool still, int moves, Action act)>();
            void Step(string label, float? mm, bool standing, Action act, bool still = false, int moves = int.MaxValue) => steps.Add((label, mm, standing, still, moves, act));
            foreach (var o in outfits) Step(o.label, o.mm, true, () => Set(parameter, o.value), true);
            if (outfits.Any(o => o.mm > 0))
            {
                var t = outfits.OrderByDescending(o => o.mm ?? 0).First(); // the postures are tried in the tallest shoe
                Step(t.label + " again", t.mm, true, () => Set(parameter, t.value), true);
                if (vr)
                {
                    // Headset higher or lower than VRChat expects: SteamVR seated/standing, a playspace mover, leaning. The wearer still stands, so nothing may happen.
                    Step("headset lower", t.mm, true, () => me.Upright = 0.88f, true, 0);
                    Step("headset up and down", t.mm, true, () => wobble = true, true, 0);
                    // Leaning or bending the knees: the avatar's own pose tool may switch to a half crouch below 0.8, which is no reason to touch the viewpoint.
                    Step("bend and stretch", null, false, () => deep = true, false, 0);
                    Step("headset normal", t.mm, true, () => { wobble = deep = false; me.Upright = 1; }, false, 0);
                    Step("other shoe, lower", outfits[0].mm, true, () => { me.Upright = 0.88f; Set(parameter, outfits[0].value); }, true);
                    Step("back, lower", t.mm, true, () => Set(parameter, t.value), true);
                }
                int stanceMoves = vr ? 0 : 2;
                // VR keeps its view. Desktop can release and resample once per transition.
                Step("crouch", null, false, () => me.Upright = 0.5f, false, stanceMoves);
                Step("stand up", t.mm, true, () => me.Upright = 1, false, stanceMoves);
                Step("prone", null, false, () => me.Upright = 0.3f, false, stanceMoves);
                Step("get up", t.mm, true, () => me.Upright = 1, false, stanceMoves);
                Step("sit", null, false, () => me.Seated = true);
                Step("leave seat", t.mm, true, () => me.Seated = false);
                Step("full-body", null, true, () => { me.VRMode = true; me.TrackingType = LyumaAv3Runtime.TrackingTypeIndex.HeadHandsHipFeet; });
                Step("half-body", t.mm, true, () => me.TrackingType = LyumaAv3Runtime.TrackingTypeIndex.HeadHands);
                Step("switch off", 0, true, () => Set(BuildPass.Param, 0), true);
                Step("switch on", t.mm, true, () => Set(BuildPass.Param, 1), true);
            }

            var log = new StringBuilder("step                 level  hips mm  mirror  lowest   view mm  moves   sets    dip   turn  verdict\n");
            int at = -1, frame = -1, failed = 0, moves = 0, sets = 0; float since = Time.time, zero = 0, lowest = 0, start = 0, low = 0, high = 0, seen = 0, turn = 0; bool up = true, following = false, others = false;
            var pose = Pose();
            void Tick()
            {
                if (!EditorApplication.isPlaying || !me) { EditorApplication.update -= Tick; return; }
                EditorApplication.QueuePlayerLoopUpdate();
                if (Time.frameCount == frame) return;
                frame = Time.frameCount;
                float now = Hips(me) - zero;
                if (up |= now > -Fall) lowest = Mathf.Min(lowest, now); // after crouching or sitting, wait until the body has come up once
                low = Mathf.Min(low, now); high = Mathf.Max(high, now);
                if (Mathf.Abs(View() - seen) > 0.2f) { seen = View(); moves++; }
                if (Is(BuildPass.Param + "/ViewOwned") != following && (following = !following)) sets++;
                others |= Is(Raise.Busy); // another tool on the avatar moved the viewpoint
                for (int i = 0; i < limbs.Length; i++) turn = Mathf.Max(turn, Quaternion.Angle(pose[i], limbs[i].localRotation));
                if (wobble) me.Upright = (deep ? 0.82f : 0.9f) + (deep ? 0.12f : 0.06f) * Mathf.Sin(Time.time * 6);
                if (Time.time - since < Settle) return;
                if (at >= 0)
                {
                    var (label, mm, standing, still, allowed, _) = steps[at];
                    if (at == 0) { zero = Hips(me); lowest = 0; start = low = high = 0; turn = 0; Idle = (Eyes() - uploaded) * 1000; log.AppendLine($"(idle animation: eyes {Idle:+0.0;-0.0;0} mm from the view ball)"); }
                    float rise = Hips(me) - zero, view = View(), mirror = Hips(Mirror()) - zero;
                    bool fell = standing && lowest < -Fall;
                    // Further down or up than both the old and the new height: the body bounced on the way.
                    float dip = Mathf.Max(Mathf.Min(start, rise) - low, high - Mathf.Max(start, rise));
                    var wrong = new List<string>();
                    if (fell) wrong.Add("FELL");
                    if (mm != null && Mathf.Abs(rise - mm.Value) >= 1) wrong.Add($"EXPECTED {mm}");
                    // The viewpoint of other shoes goes by the head of the pose being played, the uploaded one by the rest pose.
                    if (mm != null && Mathf.Abs(view - mm.Value - (Mathf.Abs(mm.Value) < 0.5f ? 0 : Idle)) >= 2) wrong.Add("VIEW");
                    if (!float.IsNaN(mirror) && mm != null && Mathf.Abs(mirror - rise) >= 1) wrong.Add("MIRROR");
                    if (still && dip > Dip) wrong.Add("BOUNCED");
                    if (still && turn > Turn) wrong.Add("POSE CHANGED");
                    if (sets > allowed && !others) wrong.Add("VIEW SET AGAIN");
                    if (moves > allowed && !others) wrong.Add("VIEW MOVED");
                    if (wrong.Count > 0) failed++;
                    log.AppendLine($"{label,-20} {me.Ints[me.IntToIndex[Raise.Level]].value,5} {rise,8:+0.0;-0.0;0} {mirror,7:+0.0;-0.0;0} {lowest,7:0} {view,9:+0.0;-0.0;0} {moves,6} {sets,6} {(still ? dip : 0),6:0.0} {(still ? turn : 0),6:0.0}  {(wrong.Count > 0 ? string.Join(", ", wrong) : mm == null ? "-" : "ok")}{(others ? "  (another tool used the viewpoint)" : "")}");
                }
                if (++at >= steps.Count)
                {
                    EditorApplication.update -= Tick;
                    log.AppendLine(failed == 0 ? "PASS" : $"FAIL {failed}");
                    File.WriteAllText(Result, log.ToString());
                    if (failed == 0) Debug.Log("[ShoeHeightSync probe]\n" + log); else Debug.LogError("[ShoeHeightSync probe]\n" + log);
                    return;
                }
                now = Hips(me) - zero;
                start = low = high = now; seen = View(); moves = sets = 0; turn = 0;
                others &= at > 0 && steps[at - 1].mm == null; // a tool that moved the viewpoint while down: it has to be set again once up
                pose = Pose();
                steps[at].act(); since = Time.time; up = at == 0 || now > -Fall; lowest = at > 0 && up ? now : 0;
            }
            EditorApplication.update += Tick;
        }
    }
}
#endif
