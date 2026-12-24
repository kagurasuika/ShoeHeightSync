using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using Shoe = ShoeHeightSync.ShoeHeightConfig.Shoe;

namespace ShoeHeightSync
{
    internal sealed class Window : EditorWindow
    {
        [SerializeField] VRCAvatarDescriptor avatar;
        ShoeHeightConfig cfg;
        Footwear feet;
        readonly HashSet<Shoe> expanded = new HashSet<Shoe>();
        Dictionary<Shoe, string> notes = new Dictionary<Shoe, string>();
        Vector2 scroll;
        string problem, outdated;
        bool stale = true, adding;
        GUIStyle foldout;

        [MenuItem("Tools/" + Setup.Name)]
        static void Open() => Show(Selection.activeGameObject ? Selection.activeGameObject.GetComponentInParent<VRCAvatarDescriptor>(true) : null);

        public static void Show(VRCAvatarDescriptor target)
        {
            var w = GetWindow<Window>(Setup.Name);
            if (target && target != w.avatar) w.SetAvatar(target);
            w.Focus();
        }

        void OnEnable()
        {
            titleContent = new GUIContent(Setup.Name);
            minSize = new Vector2(540, 520);
            Ui.Changed += LanguageChanged;
            if (!avatar && Selection.activeGameObject) avatar = Selection.activeGameObject.GetComponentInParent<VRCAvatarDescriptor>(true);
            if (!avatar) avatar = FindObjectsOfType<VRCAvatarDescriptor>().FirstOrDefault();
            EditorApplication.hierarchyChanged += Changed;
            Undo.undoRedoPerformed += Changed;
            EditorApplication.playModeStateChanged += PlayChanged;
            stale = true;
        }
        void OnDisable()
        {
            Ui.Changed -= LanguageChanged;
            EditorApplication.hierarchyChanged -= Changed;
            Undo.undoRedoPerformed -= Changed;
            EditorApplication.playModeStateChanged -= PlayChanged;
            Release();
        }
        void PlayChanged(PlayModeStateChange _) { Release(); Changed(); }
        void Release() { feet?.Dispose(); feet = null; }
        void Changed() { stale = true; Repaint(); }
        void LanguageChanged()
        {
            notes.Clear(); problem = outdated = null;
            Changed();
        }
        void SetAvatar(VRCAvatarDescriptor value)
        {
            Release(); avatar = value; cfg = null; scroll = Vector2.zero; adding = false;
            notes.Clear(); expanded.Clear(); outdated = problem = null; Changed();
        }
        bool Prepare(bool check)
        {
            Release(); stale = false; problem = outdated = null;
            try
            {
                feet = new Footwear(avatar);
                if (cfg && check)
                {
                    var diff = Setup.Differences(cfg, feet);
                    if (diff.Count != 0) outdated = Ui.Rescan + string.Join(Ui.Separator, diff);
                }
                return true;
            }
            catch (InvalidOperationException e) { Release(); problem = e.Message; return false; }
        }
        void Scan()
        {
            if (!Prepare(false)) return;
            Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup();
            try
            {
                if (!cfg) cfg = Setup.Create(avatar);
                notes = Setup.Rescan(cfg, feet);
                expanded.RemoveWhere(s => !cfg.shoes.Contains(s));
                Comparison.Refresh(cfg, true); Undo.CollapseUndoOperations(group);
            }
            catch (Exception e) { Undo.RevertAllDownToGroup(group); problem = e.Message; }
        }
        void MeasureRows()
        {
            if (!Prepare(false)) return;
            notes.Clear();
            var values = cfg.shoes.Select(s => s.IsOn(avatar.transform) ? feet.Measure(s.mesh, s.Trigger) : float.NaN).ToArray();
            Setup.Edit(cfg, () => {
                for (int i = 0; i < values.Length; i++)
                {
                    var s = cfg.shoes[i];
                    if (!float.IsFinite(values[i])) { notes[s] = Ui.MeasureError; continue; }
                    s.measuredMm = Mathf.Round(values[i] * 10000) / 10;
                }
            });
            Comparison.Refresh(cfg, true);
        }
        void OnGUI()
        {
            EditorGUILayout.Space(5);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(Setup.Name + "   /   2.1.2", EditorStyles.boldLabel, GUILayout.ExpandWidth(false));
                if (cfg) GUILayout.Label(string.Format(Ui.Enabled, cfg.shoes.Count(s => s.use), cfg.shoes.Count), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
                Ui.Picker();
            }
            var next = (VRCAvatarDescriptor)EditorGUILayout.ObjectField(Ui.Avatar, avatar, typeof(VRCAvatarDescriptor), true);
            if (next != avatar) { SetAvatar(next); GUIUtility.ExitGUI(); }
            if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorGUILayout.HelpBox(Ui.Play, MessageType.Info); return; }
            if (!avatar || EditorUtility.IsPersistent(avatar)) { EditorGUILayout.HelpBox(Ui.Choose, MessageType.Info); return; }
            var configs = avatar.GetComponentsInChildren<ShoeHeightConfig>(true);
            if (configs.Length > 1) { EditorGUILayout.HelpBox(Ui.Duplicate, MessageType.Error); return; }
            if (cfg != configs.FirstOrDefault()) { cfg = configs.FirstOrDefault(); expanded.Clear(); notes.Clear(); stale = true; }
            if (!cfg)
            {
                EditorGUILayout.HelpBox(Ui.Intro, MessageType.Info);
                if (GUILayout.Button(Ui.Install, GUILayout.Height(32))) { Scan(); GUIUtility.ExitGUI(); }
                if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.Error);
                return;
            }
            if (Setup.HasLegacyNames(cfg) && GUILayout.Button(Ui.Rename))
            {
                Setup.RenameLegacy(cfg);
                GUIUtility.ExitGUI();
            }
            if (stale && Event.current.type == EventType.Layout) Prepare(true);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent(Ui.Scan, Ui.ScanTip))) { Scan(); GUIUtility.ExitGUI(); }
                if (GUILayout.Button(adding ? Ui.Cancel : Ui.Add)) { adding = !adding; GUIUtility.ExitGUI(); }
                if (GUILayout.Button(new GUIContent(Ui.Measure, Ui.MeasureTip))) { MeasureRows(); GUIUtility.ExitGUI(); }
                if (GUILayout.Button(Ui.Reload)) { SetAvatar(avatar); GUIUtility.ExitGUI(); }
            }
            if (!string.IsNullOrEmpty(problem)) EditorGUILayout.HelpBox(problem, MessageType.Error);
            if (feet == null) return;
            if (adding)
            {
                var r = (Renderer)EditorGUILayout.ObjectField(Ui.AddMesh, null, typeof(Renderer), true);
                if (r) { Add(r); GUIUtility.ExitGUI(); }
            }
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox)) MainShoe();
            using (var list = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = list.scrollPosition;
                if (outdated != null) EditorGUILayout.HelpBox(outdated, MessageType.Warning);
                if (cfg.shoes.Count == 0) EditorGUILayout.HelpBox(Ui.NoneFound, MessageType.Info);
                int oldSocks = cfg.shoes.Count(s => s.mesh != cfg.main && Footwear.LegacySock(s));
                if (oldSocks > 0) EditorGUILayout.HelpBox(string.Format(Ui.Socks, oldSocks), MessageType.Info);
                foreach (var shoe in cfg.shoes.ToArray()) Row(shoe);
            }
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var p = Setup.Parameters(cfg);
                if (p)
                {
                    bool on = Setup.DefaultOn(p), changed = EditorGUILayout.Toggle(Ui.Default, on);
                    if (changed != on) Setup.SetDefaultOn(cfg, p, changed);
                }
                else { EditorGUILayout.HelpBox(string.Format(Ui.MissingParam, BuildPass.Param), MessageType.Warning); RepairButton(); }
                MenuPlace();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(Ui.PreviewAll, GUILayout.Height(26))) Comparison.Open(avatar, cfg, null);
                using (new EditorGUI.DisabledScope(!cfg.menuItem))
                    if (GUILayout.Button(new GUIContent(Ui.Import, Ui.ImportTip), GUILayout.Height(26))) { Selection.activeGameObject = cfg.menuItem; EditorGUIUtility.PingObject(cfg.menuItem); }
            }
            GUILayout.Label(Ui.Footer, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(3);
        }
        void MainShoe()
        {
            var shoes = cfg.shoes.Where(s => s.use && s.IsOn(avatar.transform)).ToList();
            var names = shoes.Select(s => Title(s, avatar).Replace("/", "∕")).Prepend(Ui.NoMain).ToArray();
            int now = shoes.FindIndex(s => s.mesh == cfg.main) + 1;
            int next = EditorGUILayout.Popup(new GUIContent(Ui.Main, Ui.MainTip), now, names.Select(n => new GUIContent(n)).ToArray());
            if (next != now) { Setup.Edit(cfg, () => { cfg.main = next == 0 ? null : shoes[next - 1].mesh; cfg.mainChosen = true; }); Comparison.Refresh(cfg); }
            float main = cfg.MainDrop(avatar.transform);
            var foot = float.IsNaN(feet.barefootY) ? Ui.NoBare : string.Format(Ui.Bare, feet.barefootY * 1000);
            GUILayout.Label(string.Format(Ui.FloorSummary, feet.floor == 0 ? Ui.Origin : Ui.Adjuster, foot, feet.view.y, feet.view.y + main), EditorStyles.wordWrappedMiniLabel);
            float worst = shoes.Select(s => Mathf.Abs(1 - Footwear.Factor(feet.view.y + main, s.Drop - main))).DefaultIfEmpty(0).Max();
            GUILayout.Label(string.Format(Ui.How, worst * 100), EditorStyles.wordWrappedMiniLabel);
        }
        internal static string Title(Shoe shoe, VRCAvatarDescriptor av)
        {
            if (!shoe.mesh) return Ui.LostMesh;
            var t = shoe.mesh.transform;
            return t.parent && t.parent != av.transform ? $"{t.parent.name} / {t.name}" : t.name;
        }
        void Row(Shoe shoe)
        {
            bool valid = shoe.IsOn(avatar.transform);
            string path = valid ? AnimationUtility.CalculateTransformPath(shoe.mesh.transform, avatar.transform) : Ui.BadPath;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool use = EditorGUILayout.Toggle(shoe.use, GUILayout.Width(17));
                    if (use != shoe.use) { Setup.Edit(cfg, () => shoe.use = use); Comparison.Refresh(cfg); GUIUtility.ExitGUI(); }
                    foldout ??= new GUIStyle(EditorStyles.foldout) { clipping = TextClipping.Clip, wordWrap = false };
                    var rect = GUILayoutUtility.GetRect(30, EditorGUIUtility.singleLineHeight, GUILayout.ExpandWidth(true));
                    bool open = EditorGUI.Foldout(rect, expanded.Contains(shoe), new GUIContent(Title(shoe, avatar), path), true, foldout);
                    if (open != expanded.Contains(shoe)) { if (open) expanded.Add(shoe); else expanded.Remove(shoe); GUIUtility.ExitGUI(); }
                    if (shoe.mesh && shoe.mesh == cfg.main && shoe.use) GUILayout.Label(Ui.Badge, EditorStyles.miniBoldLabel, GUILayout.ExpandWidth(false));
                    string result = $"{shoe.Drop * 1000:+0.0;-0.0;0.0} mm";
                    GUILayout.Label(new GUIContent(valid ? result : Ui.Check, notes.TryGetValue(shoe, out var hint) ? hint : path), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                    using (new EditorGUI.DisabledScope(!valid))
                        if (GUILayout.Button(Ui.Preview, GUILayout.Width(82))) Comparison.Open(avatar, cfg, shoe);
                    if (GUILayout.Button(new GUIContent("×", Ui.Remove), GUILayout.Width(24)))
                    {
                        Setup.Edit(cfg, () => { cfg.shoes.Remove(shoe); if (cfg.main == shoe.mesh) cfg.main = null; });
                        expanded.Remove(shoe); notes.Remove(shoe); Comparison.Refresh(cfg); GUIUtility.ExitGUI();
                    }
                }
                if (!valid) EditorGUILayout.HelpBox(path, MessageType.Warning);
                if (!expanded.Contains(shoe)) return;
                if (valid) GUILayout.Label(path, EditorStyles.wordWrappedMiniLabel);
                if (notes.TryGetValue(shoe, out string note)) GUILayout.Label(note, EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUI.DisabledScope(true)) EditorGUILayout.ObjectField(Ui.Mesh, shoe.mesh, typeof(Renderer), true);
                bool manual = EditorGUILayout.Toggle(Ui.Manual, shoe.manual);
                float mm = shoe.manual ? EditorGUILayout.FloatField(Ui.Depth, shoe.manualMm) : shoe.manualMm;
                float trim = EditorGUILayout.Slider(new GUIContent(Ui.Trim, Ui.TrimTip), shoe.trimMm, -10, 10);
                var trigger = (GameObject)EditorGUILayout.ObjectField(new GUIContent(Ui.Trigger, Ui.TriggerTip), shoe.trigger, typeof(GameObject), true);
                if (trigger != shoe.trigger && trigger && (trigger == avatar.gameObject || !trigger.transform.IsChildOf(avatar.transform)))
                { ShowNotification(new GUIContent(Ui.PickTrigger)); trigger = shoe.trigger; }
                if (manual != shoe.manual || mm != shoe.manualMm || trim != shoe.trimMm || trigger != shoe.trigger)
                {
                    bool remeasure = trigger != shoe.trigger;
                    Setup.Edit(cfg, () => {
                        if (manual && !shoe.manual && mm == 0) mm = shoe.measuredMm;
                        shoe.manual = manual; shoe.manualMm = mm; shoe.trimMm = Mathf.Round(trim * 10) / 10; shoe.trigger = trigger;
                    });
                    if (remeasure) { stale = true; notes[shoe] = Ui.ChangedTrigger; }
                    Comparison.Refresh(cfg);
                }
                if (shoe.mesh && GUILayout.Button(Ui.Select, EditorStyles.miniButton)) Selection.activeObject = shoe.mesh.gameObject;
            }
        }
        void Add(Renderer r)
        {
            if (!r.transform.IsChildOf(avatar.transform) || r.transform == avatar.transform) { ShowNotification(new GUIContent(Ui.OtherMesh)); return; }
            var shoe = cfg.shoes.FirstOrDefault(s => s.mesh == r);
            if (shoe == null)
            {
                float drop = feet.Measure(r);
                shoe = new Shoe { mesh = r, addedByHand = true, manual = float.IsNaN(drop), measuredMm = float.IsNaN(drop) ? 0 : Mathf.Round(drop * 10000) / 10 };
                Setup.Edit(cfg, () => cfg.shoes.Add(shoe));
                notes[shoe] = shoe.manual ? Ui.ManualNeeded : Ui.ManualAdded;
                scroll.y = float.MaxValue;
            }
            else if (!shoe.addedByHand) Setup.Edit(cfg, () => shoe.addedByHand = true);
            expanded.Add(shoe); adding = false; Comparison.Refresh(cfg);
        }
        void RepairButton() { if (GUILayout.Button(Ui.Repair)) { Setup.Repair(cfg); GUIUtility.ExitGUI(); } }
        void MenuPlace()
        {
            if (!cfg.menuItem) { EditorGUILayout.HelpBox(Ui.Deleted, MessageType.Warning); RepairButton(); return; }
            var installer = cfg.menuItem.GetComponent<ModularAvatarMenuInstaller>();
            var place = Setup.MenuPlace(cfg, avatar);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(Ui.Location, place ?? Ui.Unplaced);
                if (!installer && place == null && GUILayout.Button(Ui.ToRoot, GUILayout.Width(130))) Undo.AddComponent<ModularAvatarMenuInstaller>(cfg.menuItem);
                else if (installer && GUILayout.Button(Ui.Change, GUILayout.Width(130))) installer.OpenSelectMenu();
            }
            if (installer && Setup.DraggedInto(cfg))
            {
                EditorGUILayout.HelpBox(Ui.TwoToggles, MessageType.Warning);
                if (GUILayout.Button(Ui.KeepOne)) Undo.DestroyObjectImmediate(installer);
            }
            else if (installer && (installer.installTargetMenu || place == Ui.Root))
            {
                var target = (VRCExpressionsMenu)EditorGUILayout.ObjectField(Ui.Submenu, installer.installTargetMenu, typeof(VRCExpressionsMenu), false);
                if (target != installer.installTargetMenu)
                {
                    Undo.RecordObject(installer, Ui.Move); installer.installTargetMenu = target;
                    EditorUtility.SetDirty(installer); PrefabUtility.RecordPrefabInstancePropertyModifications(installer);
                }
            }
        }
    }

    internal sealed class Comparison : EditorWindow
    {
        static readonly Color Ground = new Color(.35f,.9f,.45f), View = new Color(.35f,.7f,1f);
        static string[] Shots => new[] { Ui.Sole, Ui.Body, Ui.Eyes };
        static string[] Layouts => new[] { Ui.Before, Ui.After, Ui.SideBySide };
        [SerializeField] VRCAvatarDescriptor avatar;
        [SerializeField] ShoeHeightConfig cfg;
        [SerializeField] Renderer mesh;
        [SerializeField] bool all, marks = true;
        [SerializeField] int layout = 2;
        [SerializeField] Shot shot;
        [SerializeField] float yaw = 90, zoom = 1;
        Vector2 scroll;
        Footwear feet;
        Preview preview;
        bool dirty = true;
        string problem;
        static Comparison current;
        internal static void Open(VRCAvatarDescriptor avatar, ShoeHeightConfig cfg, Shoe shoe)
        {
            var w = GetWindow<Comparison>(Setup.Name + " · " + Ui.Preview);
            if (w.avatar != avatar || w.cfg != cfg || w.preview == null) w.Invalidate();
            w.avatar = avatar; w.cfg = cfg; w.mesh = shoe?.mesh; w.all = shoe == null;
            w.scroll = Vector2.zero; w.ResetCamera(); w.Repaint(); w.Focus();
        }
        internal static void Refresh(ShoeHeightConfig target, bool geometry = false)
        {
            if (!current || current.cfg != target) return;
            if (geometry) current.Invalidate(); else current.Repaint();
        }
        void OnEnable()
        {
            current = this; minSize = new Vector2(600, 400);
            Ui.Changed += LanguageChanged;
            LanguageChanged();
            EditorApplication.hierarchyChanged += Invalidate; Undo.undoRedoPerformed += Invalidate;
            EditorApplication.playModeStateChanged += Mode;
        }
        void OnDisable()
        {
            Ui.Changed -= LanguageChanged;
            if (current == this) current = null;
            EditorApplication.hierarchyChanged -= Invalidate; Undo.undoRedoPerformed -= Invalidate;
            EditorApplication.playModeStateChanged -= Mode; Release();
        }
        void LanguageChanged()
        {
            titleContent = new GUIContent(Setup.Name + " · " + Ui.Preview);
            if (problem != null) dirty = true;
            Repaint();
        }
        void Mode(PlayModeStateChange state) { if (state == PlayModeStateChange.ExitingEditMode) Close(); }
        void Release() { preview?.Dispose(); feet?.Dispose(); preview = null; feet = null; }
        void Invalidate() { dirty = true; Repaint(); }
        void ResetCamera() { yaw = shot == Shot.Feet ? 90 : 180; zoom = 1; }
        void Rebuild()
        {
            Release(); dirty = false; problem = null;
            try { feet = new Footwear(avatar); preview = new Preview(feet); }
            catch (InvalidOperationException e) { problem = e.Message; Release(); }
        }
        void OnGUI()
        {
            if (!avatar || !cfg || !cfg.transform.IsChildOf(avatar.transform) || EditorApplication.isPlayingOrWillChangePlaymode)
            { Release(); EditorGUILayout.HelpBox(Ui.Reselect, MessageType.Info); return; }
            var available = cfg.shoes.Where(s => s.IsOn(avatar.transform)).ToList();
            if (available.Count == 0) { Release(); dirty = true; EditorGUILayout.HelpBox(Ui.NoMesh, MessageType.Info); return; }
            int index = Mathf.Max(0, available.FindIndex(s => s.mesh == mesh)); mesh = available[index].mesh;
            using (new EditorGUILayout.HorizontalScope())
            {
                var choices = available.Select(s => Window.Title(s, avatar).Replace("/", "∕")).ToArray();
                var next = EditorGUILayout.Popup(index, choices);
                if (next != index) { mesh = available[next].mesh; all = false; scroll = Vector2.zero; Repaint(); GUIUtility.ExitGUI(); }
                bool multi = GUILayout.Toggle(all, Ui.All, GUILayout.Width(104));
                if (multi != all) { all = multi; scroll = Vector2.zero; Repaint(); GUIUtility.ExitGUI(); }
                if (GUILayout.Button(Ui.Resample, GUILayout.Width(104))) { Invalidate(); GUIUtility.ExitGUI(); }
            }
            layout = GUILayout.Toolbar(layout, Layouts);
            using (new EditorGUILayout.HorizontalScope())
            {
                var next = (Shot)GUILayout.Toolbar((int)shot, Shots);
                if (next != shot) { shot = next; ResetCamera(); scroll = Vector2.zero; }
                marks = GUILayout.Toggle(marks, Ui.Marks, GUILayout.Width(90));
            }
            if (dirty && Event.current.type == EventType.Layout) Rebuild();
            if (preview == null) { if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.Error); return; }
            var shoes = all ? available.Where(s => s.use).ToList() : new List<Shoe> { available[index] };
            using (var list = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = list.scrollPosition;
                if (shoes.Count == 0) GUILayout.Label(Ui.NoEnabled, EditorStyles.centeredGreyMiniLabel);
                foreach (var s in shoes)
                {
                    if (all) GUILayout.Label(Window.Title(s, avatar), EditorStyles.boldLabel);
                    float h = all ? (shot == Shot.Body ? 400 : 245) : Mathf.Max(200, position.height - 133);
                    var area = GUILayoutUtility.GetRect(100, 10000, h, h);
                    if (!all || (area.yMax >= scroll.y - 20 && area.y <= scroll.y + position.height)) Compare(area, s);
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(Ui.Left)) yaw = 90;
                if (GUILayout.Button(Ui.Front)) yaw = 180;
                if (GUILayout.Button(Ui.Right)) yaw = 270;
                if (GUILayout.Button(Ui.Reset)) ResetCamera();
            }
            GUILayout.Label(all ? Ui.DragAll : Ui.Drag, EditorStyles.wordWrappedMiniLabel);
        }
        void Compare(Rect area, Shoe shoe)
        {
            var e = Event.current;
            if (area.Contains(e.mousePosition))
            {
                if (e.type == EventType.MouseDrag && e.button == 0) { yaw = Mathf.Repeat(yaw + e.delta.x, 360); e.Use(); Repaint(); }
                else if (e.type == EventType.ScrollWheel && !all) { zoom = Mathf.Clamp(zoom * Mathf.Pow(1.05f, -e.delta.y), .5f, 6); e.Use(); Repaint(); }
            }
            if (e.type != EventType.Repaint || area.width < 20) return;
            var fit = Preview.Fit.For(feet, shoe.Drop);
            float before = preview.VisibleSole(shoe);
            var r = area;
            if (layout == 2) r.width = (area.width - 6) / 2;
            if (layout != 1) Side(r, shoe, Preview.Fit.None(feet), Ui.Before, before);
            if (layout == 2) r.x += r.width + 6;
            if (layout != 0) Side(r, shoe, fit, shoe.use ? Ui.After : Ui.Off, fit.Y(before), true);
        }
        void Side(Rect r, Shoe shoe, Preview.Fit fit, string title, float sole, bool adjusted = false)
        {
            const float header = 38;
            var label = new Rect(r.x + 6, r.y + 1, r.width - 12, 18);
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, header), new Color(.11f,.12f,.14f));
            float mm = sole * 1000;
            var state = !float.IsFinite(mm) ? Ui.NoSole : mm < -1 ? string.Format(Ui.Below, -mm) : mm > 1 ? string.Format(Ui.Above, mm) : string.Format(Ui.Touch, mm);
            Text(label, title + "    " + state, mm < -1 ? new Color(1,.55f,.5f) : mm > 1 ? new Color(1,.85f,.4f) : Ground);
            label.y += 17;
            Text(label, string.Format(Ui.Lift, fit.lift * 1000, fit.viewY), new Color(.85f,.87f,.9f));
            r.yMin += header;
            float scale = Mathf.Min(EditorGUIUtility.pixelsPerPoint, 1600f / Mathf.Max(r.width, r.height));
            // Preserve a useful horizontal field of view even in a narrow side-by-side window.
            float z = zoom * Mathf.Min(1, r.width / r.height / (shot == Shot.Feet ? 1.13f : .65f));
            GUI.DrawTexture(r, preview.Draw(shoe.Trigger, fit, shot, yaw, z, Mathf.RoundToInt(r.width * scale), Mathf.RoundToInt(r.height * scale), shoe.mesh, adjusted));
            if (!marks) return;
            float ground = r.y + preview.At(shot, z, 0) * r.height;
            if (ground >= r.y && ground < r.yMax)
            {
                EditorGUI.DrawRect(Rect.MinMaxRect(r.x, ground, r.xMax, r.yMax), new Color(1,.25f,.2f,.20f));
                EditorGUI.DrawRect(new Rect(r.x, ground - 1, r.width, 2), Ground);
                Text(new Rect(r.xMax - 46, ground + 1, 46, 17), Ui.Floor, Ground);
            }
            var ball = preview.Ball(shot, yaw, z, r.width / r.height, fit.viewY);
            if (ball.y > 0 && ball.y < 1)
            {
                float y = r.y + ball.y * r.height, x = r.x + ball.x * r.width;
                EditorGUI.DrawRect(new Rect(r.x, y - .5f, r.width, 1), View);
                if (ball.x > 0 && ball.x < 1) using (new Handles.DrawingScope(View))
                { Handles.DrawWireDisc(new Vector3(x,y), Vector3.forward, 7); Handles.DrawSolidDisc(new Vector3(x,y), Vector3.forward, 2); }
            }
        }
        static void Text(Rect rect, string text, Color color)
        {
            var style = new GUIStyle(EditorStyles.miniLabel); style.normal.textColor = style.hover.textColor = color;
            GUI.Label(rect, new GUIContent(text, text), style);
        }
    }

    [CustomEditor(typeof(ShoeHeightConfig))]
    internal sealed class ConfigEditor : Editor
    {
        void OnEnable() => Ui.Changed += Repaint;
        void OnDisable() => Ui.Changed -= Repaint;
        public override void OnInspectorGUI()
        {
            var cfg = (ShoeHeightConfig)target;
            EditorGUILayout.HelpBox(string.Format(Ui.Inspector, cfg.shoes.Count(s => s.use)), MessageType.Info);
            if (GUILayout.Button(Ui.Open, GUILayout.Height(28))) Window.Show(cfg.GetComponentInParent<VRCAvatarDescriptor>(true));
        }
    }
}
