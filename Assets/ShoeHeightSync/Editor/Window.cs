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
        static readonly string[] Methods = { "抬高人物，视角一起升高", "缩小骨架，视角不动" };

        [MenuItem("Tools/鞋底高度同步")]
        static void Open() => Show(Selection.activeGameObject ? Selection.activeGameObject.GetComponentInParent<VRCAvatarDescriptor>(true) : null);

        public static void Show(VRCAvatarDescriptor target)
        {
            var w = GetWindow<Window>("鞋底高度同步");
            if (target && target != w.avatar) w.SetAvatar(target);
            w.Focus();
        }

        void OnEnable()
        {
            minSize = new Vector2(510, 480);
            if (!avatar && Selection.activeGameObject) avatar = Selection.activeGameObject.GetComponentInParent<VRCAvatarDescriptor>(true);
            if (!avatar) avatar = FindObjectsOfType<VRCAvatarDescriptor>().FirstOrDefault();
            EditorApplication.hierarchyChanged += Changed;
            Undo.undoRedoPerformed += Changed;
            EditorApplication.playModeStateChanged += PlayChanged;
            stale = true;
        }
        void OnDisable()
        {
            EditorApplication.hierarchyChanged -= Changed;
            Undo.undoRedoPerformed -= Changed;
            EditorApplication.playModeStateChanged -= PlayChanged;
            Release();
        }
        void PlayChanged(PlayModeStateChange _) { Release(); Changed(); }
        void Release() { feet?.Dispose(); feet = null; }
        void Changed() { stale = true; Repaint(); }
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
                    if (diff.Count != 0) outdated = "请重新检测：" + string.Join("；", diff);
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
                    if (!float.IsFinite(values[i])) { notes[s] = "测量失败，请检查网格或手动填写高度"; continue; }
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
                GUILayout.Label("鞋底高度同步   /   2.1.0", EditorStyles.boldLabel);
                if (cfg) GUILayout.Label($"已启用 {cfg.shoes.Count(s => s.use)} / {cfg.shoes.Count}", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            }
            var next = (VRCAvatarDescriptor)EditorGUILayout.ObjectField("场景模型", avatar, typeof(VRCAvatarDescriptor), true);
            if (next != avatar) { SetAvatar(next); GUIUtility.ExitGUI(); }
            if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorGUILayout.HelpBox("运行模式下不能编辑，请先退出 Play。", MessageType.Info); return; }
            if (!avatar || EditorUtility.IsPersistent(avatar)) { EditorGUILayout.HelpBox("请选择场景里的模型根对象，或把它拖到上方。", MessageType.Info); return; }
            var configs = avatar.GetComponentsInChildren<ShoeHeightConfig>(true);
            if (configs.Length > 1) { EditorGUILayout.HelpBox("有多个鞋底高度同步配置，请只保留一个。", MessageType.Error); return; }
            if (cfg != configs.FirstOrDefault()) { cfg = configs.FirstOrDefault(); expanded.Clear(); notes.Clear(); stale = true; }
            if (!cfg)
            {
                EditorGUILayout.HelpBox("检测鞋底高度，在模型下新建配置和 MA 开关。高度调整只在构建副本中生成。", MessageType.Info);
                if (GUILayout.Button("检测鞋子并添加到模型", GUILayout.Height(32))) { Scan(); GUIUtility.ExitGUI(); }
                if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.Error);
                return;
            }
            if (stale && Event.current.type == EventType.Layout) Prepare(true);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("扫描鞋子", "重新检测并补充新鞋，保留已有设置"))) { Scan(); GUIUtility.ExitGUI(); }
                if (GUILayout.Button(adding ? "取消添加" : "手动加一项")) { adding = !adding; GUIUtility.ExitGUI(); }
                if (GUILayout.Button(new GUIContent("重新测量", "只更新列表内的测量值，不添加新鞋"))) { MeasureRows(); GUIUtility.ExitGUI(); }
                if (GUILayout.Button("重新载入")) { SetAvatar(avatar); GUIUtility.ExitGUI(); }
            }
            if (!string.IsNullOrEmpty(problem)) EditorGUILayout.HelpBox(problem, MessageType.Error);
            if (feet == null) return;
            if (adding)
            {
                var r = (Renderer)EditorGUILayout.ObjectField("加入鞋子网格", null, typeof(Renderer), true);
                if (r) { Add(r); GUIUtility.ExitGUI(); }
            }
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox)) Way();
            using (var list = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = list.scrollPosition;
                if (outdated != null) EditorGUILayout.HelpBox(outdated, MessageType.Warning);
                if (cfg.shoes.Count == 0) EditorGUILayout.HelpBox("没有检测到鞋子，可以手动加入网格。", MessageType.Info);
                int oldSocks = cfg.shoes.Count(s => s.mesh != cfg.main && Footwear.LegacySock(s));
                if (oldSocks > 0) EditorGUILayout.HelpBox($"旧列表含 {oldSocks} 个袜类网格。点击「扫描鞋子」只从配置中移除它们，不删除模型物件。需保留的网格可先「手动加一项」指定。", MessageType.Info);
                foreach (var shoe in cfg.shoes.ToArray()) Row(shoe);
            }
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var p = Setup.Parameters(cfg);
                if (p)
                {
                    bool on = Setup.DefaultOn(p), changed = EditorGUILayout.Toggle("首次使用默认开启", on);
                    if (changed != on) Setup.SetDefaultOn(cfg, p, changed);
                }
                else { EditorGUILayout.HelpBox("缺少 MA 参数 " + BuildPass.Param, MessageType.Warning); RepairButton(); }
                MenuPlace();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("全部预览", GUILayout.Height(26))) Comparison.Open(avatar, cfg, null);
                using (new EditorGUI.DisabledScope(!cfg.menuItem))
                    if (GUILayout.Button("选中 MA 开关", GUILayout.Height(26))) { Selection.activeGameObject = cfg.menuItem; EditorGUIUtility.PingObject(cfg.menuItem); }
            }
            GUILayout.Label("修改即时写入配置，可撤销。请保存场景。开关占 1 bit，换装开关也需同步。", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(3);
        }
        void Way()
        {
            var way = (ShoeHeightConfig.Method)EditorGUILayout.Popup("调整方式", (int)cfg.method, Methods);
            if (way != cfg.method) { Setup.Edit(cfg, () => cfg.method = way); Comparison.Refresh(cfg); GUIUtility.ExitGUI(); }
            var shoes = cfg.shoes.Where(s => s.use && s.IsOn(avatar.transform)).ToList();
            var names = shoes.Select(s => Title(s, avatar).Replace("/", "∕")).Prepend("不使用（保持模型原来的高度）").ToArray();
            int now = shoes.FindIndex(s => s.mesh == cfg.main) + 1;
            int next = EditorGUILayout.Popup(new GUIContent("主鞋", "上传时按主鞋设定基础站立高度与视角球。"), now, names.Select(n => new GUIContent(n)).ToArray());
            if (next != now) { Setup.Edit(cfg, () => { cfg.main = next == 0 ? null : shoes[next - 1].mesh; cfg.mainChosen = true; }); Comparison.Refresh(cfg); }
            float main = cfg.MainDrop(avatar.transform);
            var foot = float.IsNaN(feet.barefootY) ? "未识别赤脚" : $"赤脚 {feet.barefootY * 1000:+0.0;-0.0;0.0} mm";
            GUILayout.Label($"地面：{(feet.floor == 0 ? "模型原点" : "MA 地面调整器")}　{foot}　视角球 {feet.view.y:0.000} → {feet.view.y + main:0.000} m", EditorStyles.wordWrappedMiniLabel);
            if (cfg.method == ShoeHeightConfig.Method.Raise)
            {
                float worst = shoes.Select(s => Mathf.Abs(1 - Footwear.Factor(feet.view.y + main, s.Drop - main))).DefaultIfEmpty(0).Max();
                GUILayout.Label($"桌面、半身站稳后视角跟随。全身追踪用缩放补足差值（最多 {worst * 100:0.0}%），换鞋后请重新校准。", EditorStyles.wordWrappedMiniLabel);
            }
            else
            {
                bool flat = EditorGUILayout.ToggleLeft("站立不动时脚底放平（桌面和半身）", cfg.flatFeet);
                if (flat != cfg.flatFeet) Setup.Edit(cfg, () => cfg.flatFeet = flat);
            }
        }
        internal static string Title(Shoe shoe, VRCAvatarDescriptor av)
        {
            if (!shoe.mesh) return "（网格已丢失）";
            var t = shoe.mesh.transform;
            return t.parent && t.parent != av.transform ? $"{t.parent.name} / {t.name}" : t.name;
        }
        void Row(Shoe shoe)
        {
            bool valid = shoe.IsOn(avatar.transform);
            string path = valid ? AnimationUtility.CalculateTransformPath(shoe.mesh.transform, avatar.transform) : "网格或触发物体不在模型上";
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
                    if (shoe.mesh && shoe.mesh == cfg.main && shoe.use) GUILayout.Label("主鞋", EditorStyles.miniBoldLabel, GUILayout.Width(30));
                    string result = $"{shoe.Drop * 1000:+0.0;-0.0;0.0} mm";
                    if (cfg.method == ShoeHeightConfig.Method.Scale) result += $" → {Preview.Fit.For(cfg, feet, shoe.Drop).factor * 100:0.00}%";
                    GUILayout.Label(new GUIContent(valid ? result : "请检查", notes.TryGetValue(shoe, out var hint) ? hint : path), EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                    using (new EditorGUI.DisabledScope(!valid))
                        if (GUILayout.Button("预览", GUILayout.Width(48))) Comparison.Open(avatar, cfg, shoe);
                    if (GUILayout.Button(new GUIContent("×", "只从列表移除，不删除模型网格"), GUILayout.Width(24)))
                    {
                        Setup.Edit(cfg, () => { cfg.shoes.Remove(shoe); if (cfg.main == shoe.mesh) cfg.main = null; });
                        expanded.Remove(shoe); notes.Remove(shoe); Comparison.Refresh(cfg); GUIUtility.ExitGUI();
                    }
                }
                if (!valid) EditorGUILayout.HelpBox(path, MessageType.Warning);
                if (!expanded.Contains(shoe)) return;
                if (valid) GUILayout.Label(path, EditorStyles.wordWrappedMiniLabel);
                if (notes.TryGetValue(shoe, out string note)) GUILayout.Label(note, EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUI.DisabledScope(true)) EditorGUILayout.ObjectField("测量网格", shoe.mesh, typeof(Renderer), true);
                bool manual = EditorGUILayout.Toggle("手动指定高度", shoe.manual);
                float mm = shoe.manual ? EditorGUILayout.FloatField("低于地面 (mm)", shoe.manualMm) : shoe.manualMm;
                float trim = EditorGUILayout.Slider(new GUIContent("额外微调 (mm)", "正数抬高，负数降低"), shoe.trimMm, -10, 10);
                var trigger = (GameObject)EditorGUILayout.ObjectField(new GUIContent("换装触发物体", "一般留空；用材质或形态键隐藏时，指定随鞋一起开关的物体。"), shoe.trigger, typeof(GameObject), true);
                if (trigger != shoe.trigger && trigger && (trigger == avatar.gameObject || !trigger.transform.IsChildOf(avatar.transform)))
                { ShowNotification(new GUIContent("请选择当前模型下的触发物体")); trigger = shoe.trigger; }
                if (manual != shoe.manual || mm != shoe.manualMm || trim != shoe.trimMm || trigger != shoe.trigger)
                {
                    bool remeasure = trigger != shoe.trigger;
                    Setup.Edit(cfg, () => {
                        if (manual && !shoe.manual && mm == 0) mm = shoe.measuredMm;
                        shoe.manual = manual; shoe.manualMm = mm; shoe.trimMm = Mathf.Round(trim * 10) / 10; shoe.trigger = trigger;
                    });
                    if (remeasure) { stale = true; notes[shoe] = "触发物体已变化，建议重新测量。"; }
                    Comparison.Refresh(cfg);
                }
                if (shoe.mesh && GUILayout.Button("在场景中选中", EditorStyles.miniButton)) Selection.activeObject = shoe.mesh.gameObject;
            }
        }
        void Add(Renderer r)
        {
            if (!r.transform.IsChildOf(avatar.transform) || r.transform == avatar.transform) { ShowNotification(new GUIContent("这个网格不在当前模型里")); return; }
            var shoe = cfg.shoes.FirstOrDefault(s => s.mesh == r);
            if (shoe == null)
            {
                float drop = feet.Measure(r);
                shoe = new Shoe { mesh = r, addedByHand = true, manual = float.IsNaN(drop), measuredMm = float.IsNaN(drop) ? 0 : Mathf.Round(drop * 10000) / 10 };
                Setup.Edit(cfg, () => cfg.shoes.Add(shoe));
                notes[shoe] = shoe.manual ? "测不到鞋底，请手动填写高度" : "手动加入";
                scroll.y = float.MaxValue;
            }
            else if (!shoe.addedByHand) Setup.Edit(cfg, () => shoe.addedByHand = true);
            expanded.Add(shoe); adding = false; Comparison.Refresh(cfg);
        }
        void RepairButton() { if (GUILayout.Button("修复开关（保留鞋子设置）")) { Setup.Repair(cfg); GUIUtility.ExitGUI(); } }
        void MenuPlace()
        {
            if (!cfg.menuItem) { EditorGUILayout.HelpBox("菜单开关对象已被删除。", MessageType.Warning); RepairButton(); return; }
            var installer = cfg.menuItem.GetComponent<ModularAvatarMenuInstaller>();
            var place = Setup.MenuPlace(cfg, avatar);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("菜单位置", place ?? "没有放进任何菜单");
                if (!installer && place == null && GUILayout.Button("放回根菜单", GUILayout.Width(100))) Undo.AddComponent<ModularAvatarMenuInstaller>(cfg.menuItem);
                else if (installer && GUILayout.Button("更改位置…", GUILayout.Width(100))) installer.OpenSelectMenu();
            }
            if (installer && Setup.DraggedInto(cfg))
            {
                EditorGUILayout.HelpBox("已经拖进 MA 子菜单，同时保留安装器会出现两个开关。", MessageType.Warning);
                if (GUILayout.Button("只保留子菜单里的开关")) Undo.DestroyObjectImmediate(installer);
            }
            else if (installer && (installer.installTargetMenu || place == "根菜单"))
            {
                var target = (VRCExpressionsMenu)EditorGUILayout.ObjectField("安装到子菜单（可空）", installer.installTargetMenu, typeof(VRCExpressionsMenu), false);
                if (target != installer.installTargetMenu)
                {
                    Undo.RecordObject(installer, "更改菜单位置"); installer.installTargetMenu = target;
                    EditorUtility.SetDirty(installer); PrefabUtility.RecordPrefabInstancePropertyModifications(installer);
                }
            }
        }
    }

    internal sealed class Comparison : EditorWindow
    {
        static readonly Color Ground = new Color(.35f,.9f,.45f), View = new Color(.35f,.7f,1f);
        static readonly string[] Shots = { "鞋底", "全身", "眼位" }, Layouts = { "调整前", "调整后", "并排对照" };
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
            var w = GetWindow<Comparison>("鞋底高度同步 · 预览");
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
            current = this; minSize = new Vector2(580, 400);
            EditorApplication.hierarchyChanged += Invalidate; Undo.undoRedoPerformed += Invalidate;
            EditorApplication.playModeStateChanged += Mode;
        }
        void OnDisable()
        {
            if (current == this) current = null;
            EditorApplication.hierarchyChanged -= Invalidate; Undo.undoRedoPerformed -= Invalidate;
            EditorApplication.playModeStateChanged -= Mode; Release();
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
            { Release(); EditorGUILayout.HelpBox("请从鞋底高度同步窗口重新选择模型。", MessageType.Info); return; }
            var available = cfg.shoes.Where(s => s.IsOn(avatar.transform)).ToList();
            if (available.Count == 0) { Release(); dirty = true; EditorGUILayout.HelpBox("没有可预览的网格。", MessageType.Info); return; }
            int index = Mathf.Max(0, available.FindIndex(s => s.mesh == mesh)); mesh = available[index].mesh;
            using (new EditorGUILayout.HorizontalScope())
            {
                var choices = available.Select(s => Window.Title(s, avatar).Replace("/", "∕")).ToArray();
                var next = EditorGUILayout.Popup(index, choices);
                if (next != index) { mesh = available[next].mesh; all = false; scroll = Vector2.zero; Repaint(); GUIUtility.ExitGUI(); }
                bool multi = GUILayout.Toggle(all, "全部衣服", GUILayout.Width(84));
                if (multi != all) { all = multi; scroll = Vector2.zero; Repaint(); GUIUtility.ExitGUI(); }
                if (GUILayout.Button("重新取样", GUILayout.Width(84))) { Invalidate(); GUIUtility.ExitGUI(); }
            }
            layout = GUILayout.Toolbar(layout, Layouts);
            using (new EditorGUILayout.HorizontalScope())
            {
                var next = (Shot)GUILayout.Toolbar((int)shot, Shots);
                if (next != shot) { shot = next; ResetCamera(); scroll = Vector2.zero; }
                marks = GUILayout.Toggle(marks, "标记", GUILayout.Width(64));
            }
            if (dirty && Event.current.type == EventType.Layout) Rebuild();
            if (preview == null) { if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.Error); return; }
            var shoes = all ? available.Where(s => s.use).ToList() : new List<Shoe> { available[index] };
            using (var list = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = list.scrollPosition;
                if (shoes.Count == 0) GUILayout.Label("没有勾选可预览的鞋子。", EditorStyles.centeredGreyMiniLabel);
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
                if (GUILayout.Button("左侧")) yaw = 90;
                if (GUILayout.Button("正面")) yaw = 180;
                if (GUILayout.Button("右侧")) yaw = 270;
                if (GUILayout.Button("复位")) ResetCamera();
            }
            GUILayout.Label(all ? "拖动旋转，滚轮浏览。绿线为地面，蓝线为视角球。" : "拖动旋转，滚轮缩放。绿线为地面，蓝线为视角球。仅为几何预览。", EditorStyles.miniLabel);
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
            var fit = Preview.Fit.For(cfg, feet, shoe.Drop);
            float before = preview.VisibleSole(shoe);
            var r = area;
            if (layout == 2) r.width = (area.width - 6) / 2;
            if (layout != 1) Side(r, shoe, Preview.Fit.None(feet), "调整前", before);
            if (layout == 2) r.x += r.width + 6;
            if (layout != 0) Side(r, shoe, fit, shoe.use ? "调整后" : "调整后（未启用）", fit.Y(before), true);
        }
        void Side(Rect r, Shoe shoe, Preview.Fit fit, string title, float sole, bool adjusted = false)
        {
            const float header = 38;
            var label = new Rect(r.x + 6, r.y + 1, r.width - 12, 18);
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, header), new Color(.11f,.12f,.14f));
            float mm = sole * 1000;
            var state = !float.IsFinite(mm) ? "未测到可见鞋底" : mm < -1 ? $"陷地 {-mm:0.0} mm" : mm > 1 ? $"离地 {mm:0.0} mm" : $"贴地 {mm:+0.0;-0.0;0.0} mm";
            Text(label, title + "    " + state, mm < -1 ? new Color(1,.55f,.5f) : mm > 1 ? new Color(1,.85f,.4f) : Ground);
            label.y += 17;
            Text(label, $"比例 {fit.factor*100:0.00}%   抬高 {fit.lift*1000:0.#} mm   视角 {fit.viewY:0.000} m", new Color(.85f,.87f,.9f));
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
                Text(new Rect(r.xMax - 38, ground + 1, 38, 17), "地面", Ground);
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
        public override void OnInspectorGUI()
        {
            var cfg = (ShoeHeightConfig)target;
            EditorGUILayout.HelpBox($"已记录 {cfg.shoes.Count(s => s.use)} 双鞋。高度调整只在上传时的副本里生成。", MessageType.Info);
            if (GUILayout.Button("打开鞋底高度同步", GUILayout.Height(28))) Window.Show(cfg.GetComponentInParent<VRCAvatarDescriptor>(true));
        }
    }
}
