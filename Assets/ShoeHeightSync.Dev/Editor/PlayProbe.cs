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
        const float Settle = 3;
        const float Fall = 100; // mm. While the head is held, the rest pose may sit a few centimetres lower than the idle animation. More than that is the body falling to the floor.

        [MenuItem("Tools/鞋底高度同步 开发/运行模式：逐套换装并记录")]
        public static void RunOnMannequin() => Run(Mannequin.Name, Mannequin.Outfit, Mannequin.Outfits.Select(o => (o.value, o.shoe ?? o.outfit, (float?)(o.mm - Mannequin.Outfits[0].mm))).ToArray());

        [MenuItem("Tools/鞋底高度同步 开发/运行模式：逐套换装并记录", true)]
        static bool CanRun() => EditorApplication.isPlaying;

        /// <param name="avatar">Name of the avatar object in the scene.</param>
        /// <param name="parameter">The Int or Bool parameter that changes outfits.</param>
        /// <param name="outfits">Value, label, and the expected height over the main shoe in millimetres (null = do not judge). The first one must be the main shoe.</param>
        public static void Run(string avatar, string parameter, params (int value, string label, float? mm)[] outfits)
        {
            if (!EditorApplication.isPlaying) throw new InvalidOperationException("先进入 Play。");
            Application.runInBackground = true;
            Directory.CreateDirectory(Path.GetDirectoryName(Result));
            File.WriteAllText(Result, "");

            LyumaAv3Runtime me = UnityEngine.Object.FindObjectsOfType<LyumaAv3Runtime>().First(r => r.name == avatar);
            LyumaAv3Runtime Mirror() => UnityEngine.Object.FindObjectsOfType<LyumaAv3Runtime>().FirstOrDefault(r => r.name.StartsWith(avatar) && r.name.Contains("Mirror"));
            void Set(string name, int value)
            {
                if (me.IntToIndex.TryGetValue(name, out int i)) me.Ints[i].value = value;
                else if (me.BoolToIndex.TryGetValue(name, out i)) me.Bools[i].value = value != 0;
                else throw new ArgumentException($"模型没有参数 {name}");
            }
            // The mirror copy has no humanoid avatar in the emulator, so go by the path of the bone.
            var bone = me.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Hips);
            string path = AnimationUtility.CalculateTransformPath(bone, me.transform);
            float Hips(LyumaAv3Runtime r) => r && r.transform.Find(path) ? (r.transform.Find(path).position.y - r.transform.position.y) * 1000 : float.NaN;
            float uploaded = me.GetComponent<VRCAvatarDescriptor>().ViewPosition.y;
            float View() => (me.IKTrackingOutputData.ViewPosition.y - uploaded) * 1000;

            var steps = new List<(string label, float? mm, bool standing, Action act)>();
            foreach (var o in outfits) steps.Add((o.label, o.mm, true, () => Set(parameter, o.value)));
            if (outfits.Any(o => o.mm > 0))
            {
                var t = outfits.OrderByDescending(o => o.mm ?? 0).First(); // the postures are tried in the tallest shoe
                steps.Add((t.label + " again", t.mm, true, () => Set(parameter, t.value)));
                steps.Add(("crouch", null, false, () => me.Upright = 0.5f));
                steps.Add(("stand up", t.mm, true, () => me.Upright = 1));
                steps.Add(("sit", null, false, () => me.Seated = true));
                steps.Add(("leave seat", t.mm, true, () => me.Seated = false));
                steps.Add(("full-body", null, true, () => { me.VRMode = true; me.TrackingType = LyumaAv3Runtime.TrackingTypeIndex.HeadHandsHipFeet; }));
                steps.Add(("half-body", t.mm, true, () => me.TrackingType = LyumaAv3Runtime.TrackingTypeIndex.HeadHands));
                steps.Add(("switch off", 0, true, () => Set(BuildPass.Param, 0)));
                steps.Add(("switch on", t.mm, true, () => Set(BuildPass.Param, 1)));
            }

            var log = new StringBuilder("step                 level  hips mm  mirror  lowest   view mm  verdict\n");
            int at = -1, frame = -1, failed = 0; float since = Time.time, zero = 0, lowest = 0; bool up = true;
            void Tick()
            {
                if (!EditorApplication.isPlaying || !me) { EditorApplication.update -= Tick; return; }
                EditorApplication.QueuePlayerLoopUpdate();
                if (Time.frameCount == frame) return;
                frame = Time.frameCount;
                float now = Hips(me) - zero;
                if (up |= now > -Fall) lowest = Mathf.Min(lowest, now); // after crouching or sitting, wait until the body has come up once
                if (Time.time - since < Settle) return;
                if (at >= 0)
                {
                    var (label, mm, standing, _) = steps[at];
                    if (at == 0) { zero = Hips(me); lowest = 0; }
                    float rise = Hips(me) - zero, view = View(), mirror = Hips(Mirror()) - zero;
                    bool fell = standing && lowest < -Fall;
                    bool ok = !fell && (mm == null || Mathf.Abs(rise - mm.Value) < 1 && Mathf.Abs(view - mm.Value) < 2 && (float.IsNaN(mirror) || Mathf.Abs(mirror - rise) < 1));
                    if (!ok) failed++;
                    log.AppendLine($"{label,-20} {me.Ints[me.IntToIndex[Raise.Level]].value,5} {rise,8:+0.0;-0.0;0} {mirror,7:+0.0;-0.0;0} {lowest,7:0} {view,9:+0.0;-0.0;0}  {(fell ? "FELL" : mm == null ? "-" : ok ? "ok" : $"EXPECTED {mm}")}");
                }
                if (++at >= steps.Count)
                {
                    EditorApplication.update -= Tick;
                    log.AppendLine(failed == 0 ? "PASS" : $"FAIL {failed}");
                    File.WriteAllText(Result, log.ToString());
                    if (failed == 0) Debug.Log("[ShoeHeightSync probe]\n" + log); else Debug.LogError("[ShoeHeightSync probe]\n" + log);
                    return;
                }
                steps[at].act(); since = Time.time; up = at == 0 || now > -Fall; lowest = at > 0 && up ? now : 0;
            }
            EditorApplication.update += Tick;
        }
    }
}
#endif
