using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using Shoe = ShoeHeightSync.ShoeHeightConfig.Shoe;

namespace ShoeHeightSync
{
    internal sealed class Window : EditorWindow
    {
        static readonly Color Ground = new Color(0.35f, 0.9f, 0.45f), Sunk = new Color(1f, 0.25f, 0.2f), View = new Color(0.35f, 0.7f, 1f);
        static readonly GUIContent[] Shots = { new GUIContent("脚部"), new GUIContent("全身"), new GUIContent("视角") };

        VRCAvatarDescriptor avatar;
        Shot shot = Shot.Feet;
        bool all = true;
        float yaw = 90, zoom = 1;
        [NonSerialized] ShoeHeightConfig cfg;
        [NonSerialized] Footwear feet;
        [NonSerialized] Preview preview;
        [NonSerialized] Dictionary<Shoe, string> notes = new Dictionary<Shoe, string>();
        [NonSerialized] int selected;
        [NonSerialized] string problem;
        [NonSerialized] bool stale;
        [NonSerialized] string outdated;
        Vector2 listScroll, viewScroll;

        [MenuItem("Tools/鞋底高度同步")]
        static void Open() => Show(null);

        public static void Show(VRCAvatarDescriptor target)
        {
            var w = GetWindow<Window>("鞋底高度同步");
            w.minSize = new Vector2(820, 480);
            if (target) w.SetAvatar(target);
        }

        void OnEnable()
        {
            wantsMouseMove = false;
            if (!avatar)
            {
                avatar = Selection.activeGameObject ? Selection.activeGameObject.GetComponentInParent<VRCAvatarDescriptor>() : null;
                if (!avatar) avatar = FindObjectsOfType<VRCAvatarDescriptor>().FirstOrDefault();
            }
            EditorApplication.hierarchyChanged += Changed;
            Undo.undoRedoPerformed += Repaint;
        }

        void OnDisable()
        {
            EditorApplication.hierarchyChanged -= Changed;
            Undo.undoRedoPerformed -= Repaint;
            Release();
        }

        void Changed() { stale = true; Repaint(); }
        void OnFocus() => stale = true;

        // Compare with the avatar as it is now, and rebuild the pictures. Only looks; the list changes when the user rescans.
        void Check()
        {
            stale = false; outdated = null;
            Release();
            if (!Ready()) return;
            var different = Setup.Differences(cfg, feet);
            if (different.Count > 0) outdated = "和上次检测不同，请重新检测：\n" + string.Join("\n", different);
        }

        void SetAvatar(VRCAvatarDescriptor target) { avatar = target; notes.Clear(); outdated = null; stale = true; selected = 0; Release(); Repaint(); }
        void Release() { preview?.Dispose(); feet?.Dispose(); preview = null; feet = null; problem = null; }

        bool Ready()
        {
            if (feet != null && feet.root && feet.armature) return true;
            Release();
            try { feet = new Footwear(avatar); preview = new Preview(feet); return true; }
            catch (InvalidOperationException e) { problem = e.Message; return false; }
        }

        void Scan()
        {
            Release();
            if (!Ready()) return;
            Undo.IncrementCurrentGroup();
            if (!cfg) cfg = avatar.GetComponentInChildren<ShoeHeightConfig>(true);
            if (!cfg) cfg = Setup.Create(avatar);
            notes = Setup.Rescan(cfg, feet);
            Undo.CollapseUndoOperations(Undo.GetCurrentGroup());
            selected = Mathf.Clamp(selected, 0, Mathf.Max(0, cfg.shoes.Count - 1));
            stale = false; outdated = null;
        }

        void OnGUI()
        {
            using (var change = new EditorGUI.ChangeCheckScope())
            {
                var next = (VRCAvatarDescriptor)EditorGUILayout.ObjectField("模型", avatar, typeof(VRCAvatarDescriptor), true);
                if (change.changed) SetAvatar(next);
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode) { EditorGUILayout.HelpBox("运行模式下不能编辑，请先退出 Play。", MessageType.Info); return; }
            if (!avatar) { EditorGUILayout.HelpBox("把场景里的模型拖到上面。", MessageType.Info); return; }
            if (EditorUtility.IsPersistent(avatar)) { EditorGUILayout.HelpBox("请选择场景里的模型，不是 Project 里的预制体文件。", MessageType.Warning); return; }

            var configs = avatar.GetComponentsInChildren<ShoeHeightConfig>(true);
            cfg = configs.FirstOrDefault();
            if (configs.Length > 1) EditorGUILayout.HelpBox("模型上有多个「鞋底高度同步」对象，请只保留一个。", MessageType.Error);
            if (!cfg)
            {
                EditorGUILayout.HelpBox("检测每双鞋的鞋底低于地面多少，并在模型下新建一个「鞋底高度同步」子对象保存设置和菜单开关。\n模型本身不会改动，高度调整只在上传时的副本里生成。", MessageType.Info);
                if (GUILayout.Button("检测鞋子并添加到模型", GUILayout.Height(32))) Scan();
                if (problem != null) EditorGUILayout.HelpBox(problem, MessageType.Error);
                return;
            }
            if (stale && Event.current.type == EventType.Layout && focusedWindow == this) Check();
            if (!Ready()) { EditorGUILayout.HelpBox(problem, MessageType.Error); return; }

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(350))) Settings();
                using (new EditorGUILayout.VerticalScope()) Pictures();
            }
        }

        void Settings()
        {
            using (var scroll = new EditorGUILayout.ScrollViewScope(listScroll))
            {
                listScroll = scroll.scrollPosition;
                if (GUILayout.Button("重新检测（加了新衣服或改了鞋子后点这里）", GUILayout.Height(28))) { Scan(); GUIUtility.ExitGUI(); }
                if (outdated != null) EditorGUILayout.HelpBox(outdated, MessageType.Warning);

                GUILayout.Space(4);
                GUILayout.Label("鞋子", EditorStyles.boldLabel);
                if (cfg.shoes.Count == 0) EditorGUILayout.HelpBox("没有检测到低于地面的鞋子。可以在下面手动加入。", MessageType.Info);
                for (int i = 0; i < cfg.shoes.Count; i++) Row(i);

                var added = (Renderer)EditorGUILayout.ObjectField("手动加入鞋子网格", null, typeof(Renderer), true);
                if (added) Add(added);

                GUILayout.Space(8);
                GUILayout.Label("选项", EditorStyles.boldLabel);
                var parameters = Setup.Parameters(cfg);
                if (parameters)
                {
                    bool on = Setup.DefaultOn(parameters), next = EditorGUILayout.ToggleLeft("开关默认开启", on);
                    if (next != on) Setup.SetDefaultOn(cfg, parameters, next);
                }
                else
                {
                    EditorGUILayout.HelpBox($"「{cfg.name}」上的 MA Parameters 缺少参数 {BuildPass.Param}，菜单开关不会生效。", MessageType.Error);
                    RepairButton();
                }
                Way();

                GUILayout.Space(8);
                GUILayout.Label("菜单位置", EditorStyles.boldLabel);
                MenuPlace();

                GUILayout.Space(8);
                var foot = float.IsNaN(feet.barefootY) ? "没有找到赤脚网格" : $"赤脚底高于地面 {feet.barefootY * 1000:0.0} mm";
                EditorGUILayout.HelpBox($"地面 = {(feet.floor == 0 ? "模型原点高度" : "MA Floor Adjuster 的高度")}。原来的视角球 {feet.view.y:0.000} m，{foot}。\n开关占用 1 bit 同步参数。高度跟随各自看到的鞋子，所以换装开关也要是同步的，别人看到的高度才和你一致。", MessageType.None);
            }
        }

        static readonly string[] Methods = { "抬高人物，视角一起升高", "缩小骨架，视角不动" };

        void Way()
        {
            var way = (ShoeHeightConfig.Method)EditorGUILayout.Popup("调整方式", (int)cfg.method, Methods);
            if (way != cfg.method) Setup.Edit(cfg, () => cfg.method = way);

            var shoes = cfg.shoes.Where(s => s.use && s.IsOn(avatar.transform)).ToList();
            var names = shoes.Select(s => Title(s).Replace("/", "∕")).Prepend("不使用（保持模型原来的高度）").ToArray();
            int now = shoes.FindIndex(s => s.mesh == cfg.main) + 1;
            int next = EditorGUILayout.Popup(new GUIContent("主鞋", "最常穿的那双。上传时就按它定好站立高度和视角球，三种模式都准确，也不依赖游戏里的切换。"), now, names.Select(n => new GUIContent(n)).ToArray());
            if (next != now) Setup.Edit(cfg, () => { cfg.main = next == 0 ? null : shoes[next - 1].mesh; cfg.mainChosen = true; });

            float main = cfg.MainDrop(avatar.transform);
            string ball = main > 0 ? $"上传后的视角球 {feet.view.y + main:0.000} m（比原来高 {main * 1000:0.0} mm）。\n" : "";
            if (cfg.method == ShoeHeightConfig.Method.Raise)
            {
                float worst = shoes.Select(s => Mathf.Abs(1 - Footwear.Factor(feet.view.y + main, s.Drop - main))).DefaultIfEmpty(0).Max();
                EditorGUILayout.HelpBox(ball + "桌面、半身：换鞋后整个人抬高，站稳约 1 秒后视角跟着升高。\n全身追踪：VRChat 不能在游戏里移动视角，主鞋以外的鞋改用小幅缩放补足"
                    + $"（最多 {worst * 100:0.0}%），换鞋后请重新校准。", MessageType.None);
                return;
            }
            if (ball != "") EditorGUILayout.HelpBox(ball.TrimEnd(), MessageType.None);
            bool flat = EditorGUILayout.ToggleLeft(new GUIContent("站立不动时脚底放平（桌面和半身）", "缩放后腿会短一点，VRChat 可能为了够到原来的脚踝高度而踮脚。站着不动时固定脚的俯仰角，走动、坐下、蹲下、AFK 和全身追踪时不生效。"), cfg.flatFeet);
            if (flat != cfg.flatFeet) Setup.Edit(cfg, () => cfg.flatFeet = flat);
        }

        void Row(int i)
        {
            var shoe = cfg.shoes[i];
            using (new EditorGUILayout.VerticalScope(i == selected ? EditorStyles.helpBox : GUIStyle.none))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool use = GUILayout.Toggle(shoe.use, GUIContent.none, GUILayout.Width(18));
                    if (use != shoe.use) Setup.Edit(cfg, () => shoe.use = use);
                    string name = shoe.mesh ? shoe.mesh.name : shoe.trigger ? shoe.trigger.name : "（已丢失）";
                    string outfit = shoe.IsOn(avatar.transform) && shoe.mesh.transform.parent != avatar.transform ? shoe.mesh.transform.parent.name : "";
                    if (GUILayout.Button(new GUIContent(name, outfit), EditorStyles.label)) { selected = i; all = false; }
                    GUILayout.FlexibleSpace();
                    var fit = Preview.Fit.For(cfg, feet, shoe.Drop);
                    string star = shoe.mesh && shoe.mesh == cfg.main && shoe.use ? "主鞋　" : "";
                    GUILayout.Label(star + (cfg.method == ShoeHeightConfig.Method.Raise ? $"抬高 {shoe.Drop * 1000:0.0} mm" : $"{shoe.Drop * 1000:0.0} mm → {fit.factor * 100:0.00}%"), EditorStyles.miniLabel);
                }
                if (notes.TryGetValue(shoe, out var note)) GUILayout.Label("      " + note, EditorStyles.miniLabel);
                if (i != selected) return;
                using (new EditorGUI.IndentLevelScope())
                {
                    if (shoe.IsOn(avatar.transform) && shoe.mesh.transform.parent != avatar.transform) EditorGUILayout.LabelField("所属服装", shoe.mesh.transform.parent.name);
                    using (var change = new EditorGUI.ChangeCheckScope())
                    {
                        bool manual = EditorGUILayout.Toggle("手动填写高度", shoe.manual);
                        float mm = shoe.manual ? EditorGUILayout.FloatField("低于地面 (mm)", shoe.manualMm) : shoe.manualMm;
                        float trim = EditorGUILayout.Slider(new GUIContent("微调 (mm)", "正数抬高，负数降低"), shoe.trimMm, -10, 10);
                        var trigger = (GameObject)EditorGUILayout.ObjectField(new GUIContent("换装触发物体", "一般留空。鞋子靠材质或形态键隐藏、物体本身一直开着时，指定一个随它一起开关的物体。"), shoe.trigger, typeof(GameObject), true);
                        if (change.changed) Setup.Edit(cfg, () =>
                        {
                            if (manual && !shoe.manual && mm == 0) mm = shoe.measuredMm; // keep an earlier manual value
                            shoe.manual = manual; shoe.manualMm = mm; shoe.trimMm = Mathf.Round(trim * 10) / 10;
                            shoe.trigger = trigger && trigger.transform.IsChildOf(avatar.transform) && trigger != avatar.gameObject ? trigger : null;
                        });
                    }
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(16);
                        if (shoe.mesh && GUILayout.Button("在场景中选中", EditorStyles.miniButton)) Selection.activeObject = shoe.mesh.gameObject;
                        if (GUILayout.Button("从列表移除", EditorStyles.miniButton)) { Setup.Edit(cfg, () => cfg.shoes.RemoveAt(i)); selected = Mathf.Max(0, i - 1); GUIUtility.ExitGUI(); }
                    }
                }
            }
        }

        void Add(Renderer r)
        {
            int at = cfg.shoes.FindIndex(s => s.mesh == r);
            if (at < 0)
            {
                if (!r.transform.IsChildOf(avatar.transform)) { ShowNotification(new GUIContent("这个网格不在当前模型里")); return; }
                float drop = feet.Measure(r);
                var shoe = new Shoe { mesh = r, manual = float.IsNaN(drop), measuredMm = float.IsNaN(drop) ? 0 : Mathf.Round(drop * 10000) / 10 };
                Setup.Edit(cfg, () => cfg.shoes.Add(shoe));
                notes[shoe] = shoe.manual ? "测不到鞋底，请手动填写高度" : "手动加入";
                at = cfg.shoes.Count - 1;
            }
            selected = at; all = false;
            GUIUtility.ExitGUI();
        }

        void RepairButton() { if (GUILayout.Button("修复开关（鞋子设置保留）")) Setup.Repair(cfg); }

        void MenuPlace()
        {
            if (!cfg.menuItem) { EditorGUILayout.HelpBox("菜单开关对象已被删除，高度同步会一直保持默认状态。", MessageType.Warning); RepairButton(); return; }
            var installer = cfg.menuItem.GetComponent<ModularAvatarMenuInstaller>();
            var place = Setup.MenuPlace(cfg, avatar);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("当前：" + (place ?? "没有放进任何菜单"));
                if (!installer && place == null && GUILayout.Button("放回根菜单", GUILayout.Width(110))) Undo.AddComponent<ModularAvatarMenuInstaller>(cfg.menuItem);
                else if (installer && GUILayout.Button("更改位置…", GUILayout.Width(110))) installer.OpenSelectMenu();
            }
            if (installer && Setup.DraggedInto(cfg))
            {
                EditorGUILayout.HelpBox("开关已经拖进 MA 子菜单，但还带着菜单安装器，会出现两个相同的开关。", MessageType.Warning);
                if (GUILayout.Button("只保留子菜单里的开关")) Undo.DestroyObjectImmediate(installer);
            }
            EditorGUILayout.LabelField("也可以把开关对象直接拖到 Hierarchy 里的 MA 子菜单下。", EditorStyles.wordWrappedMiniLabel);
        }

        void Pictures()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                var next = (Shot)GUILayout.Toolbar((int)shot, Shots, EditorStyles.toolbarButton, GUILayout.Width(180));
                if (next != shot) { shot = next; yaw = 90; zoom = 1; }
                GUILayout.Space(8);
                all = GUILayout.Toggle(all, "全部衣服", EditorStyles.toolbarButton, GUILayout.Width(70));
                GUILayout.FlexibleSpace();
                GUILayout.Label("拖动旋转，滚轮缩放", EditorStyles.miniLabel);
                if (GUILayout.Button("正面", EditorStyles.toolbarButton)) yaw = 180;
                if (GUILayout.Button("侧面", EditorStyles.toolbarButton)) yaw = 90;
            }
            var shoes = all ? cfg.shoes.Where(s => s.use && s.IsOn(avatar.transform)).ToList() : cfg.shoes.Skip(selected).Take(1).Where(s => s.IsOn(avatar.transform)).ToList();
            if (shoes.Count == 0) { GUILayout.FlexibleSpace(); GUILayout.Label("没有可以预览的鞋子", EditorStyles.centeredGreyMiniLabel); GUILayout.FlexibleSpace(); return; }
            using (var scroll = new EditorGUILayout.ScrollViewScope(viewScroll))
            {
                viewScroll = scroll.scrollPosition;
                float height = shoes.Count == 1 ? Mathf.Max(260, position.height - 110) : shot == Shot.Body ? 420 : 250;
                foreach (var shoe in shoes)
                {
                    GUILayout.Label(Title(shoe), EditorStyles.boldLabel);
                    var area = GUILayoutUtility.GetRect(200, 4000, height, height);
                    Compare(area, shoe);
                }
            }
        }

        string Title(Shoe shoe)
        {
            var t = shoe.Trigger.transform;
            return t.parent && t.parent != avatar.transform ? $"{t.parent.name} / {t.name}" : t.name;
        }

        void Compare(Rect area, Shoe shoe)
        {
            var fit = Preview.Fit.For(cfg, feet, shoe.Drop);
            float before = -(shoe.mesh && !float.IsNaN(shoe.measuredMm) && !(shoe.manual && shoe.measuredMm == 0) ? shoe.measuredMm : shoe.Drop * 1000) * 0.001f;
            float width = (area.width - 6) / 2;
            Side(new Rect(area.x, area.y, width, area.height), shoe, Preview.Fit.None(feet), "调整前", before);
            Side(new Rect(area.x + width + 6, area.y, width, area.height), shoe, fit, shoe.use ? "调整后" : "调整后（未启用，仅供参考）", fit.Y(before));

            var e = Event.current;
            if (!area.Contains(e.mousePosition)) return;
            if (e.type == EventType.MouseDrag && e.button == 0) { yaw = Mathf.Repeat(yaw + e.delta.x, 360); e.Use(); }
            else if (e.type == EventType.ScrollWheel && !all) { zoom = Mathf.Clamp(zoom * Mathf.Pow(1.05f, -e.delta.y), 0.5f, 6); e.Use(); }
        }

        void Side(Rect r, Shoe shoe, Preview.Fit fit, string title, float sole)
        {
            if (Event.current.type != EventType.Repaint || r.width < 10) return;
            float scale = EditorGUIUtility.pixelsPerPoint;
            GUI.DrawTexture(r, preview.Draw(shoe.Trigger, fit, shot, yaw, zoom, Mathf.RoundToInt(r.width * scale), Mathf.RoundToInt(r.height * scale)));

            float ground = r.y + preview.At(shot, zoom, 0) * r.height;
            if (ground < r.yMax)
            {
                EditorGUI.DrawRect(Rect.MinMaxRect(r.x, Mathf.Max(ground, r.y), r.xMax, r.yMax), new Color(Sunk.r, Sunk.g, Sunk.b, 0.28f));
                EditorGUI.DrawRect(new Rect(r.x, ground - 1, r.width, 2), Ground);
                Text(new Rect(r.xMax - 64, ground + 2, 60, 16), "地面", Ground, TextAnchor.UpperRight);
            }
            var ball = preview.Ball(shot, yaw, zoom, r.width / r.height, fit.viewY);
            if (ball.y > 0 && ball.y < 1)
            {
                float y = r.y + ball.y * r.height, x = r.x + ball.x * r.width;
                EditorGUI.DrawRect(new Rect(r.x, y - 0.5f, r.width, 1), View);
                Handles.color = View;
                Handles.DrawWireDisc(new Vector3(x, y), Vector3.forward, 7);
                Handles.DrawSolidDisc(new Vector3(x, y), Vector3.forward, 2);
                Text(new Rect(r.xMax - 124, y - 17, 120, 16), $"视角球 {fit.viewY:0.000} m", View, TextAnchor.UpperRight);
            }

            float mm = sole * 1000;
            bool bad = mm < -1, high = mm > 1;
            string state = bad ? $"鞋底陷入地面 {-mm:0.0} mm" : high ? $"鞋底高于地面 {mm:0.0} mm" : "鞋底贴合地面";
            string size = fit.factor != 1 ? $"　整体 {fit.factor * 100:0.00}%" : fit.lift != 0 ? $"　人物抬高 {fit.lift * 1000:0.0} mm" : "";
            if (fit.viewY != feet.view.y) size += $"　视角球 {(fit.viewY - feet.view.y) * 1000:+0.0;-0.0} mm";
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 20), new Color(0, 0, 0, 0.45f));
            Text(new Rect(r.x + 6, r.y + 2, r.width - 12, 16), $"{title}　{state}{size}", bad ? new Color(1, 0.55f, 0.5f) : high ? new Color(1, 0.85f, 0.4f) : Ground, TextAnchor.UpperLeft);
        }

        static void Text(Rect r, string text, Color color, TextAnchor anchor)
        {
            var style = new GUIStyle(EditorStyles.miniLabel) { alignment = anchor };
            style.normal.textColor = style.hover.textColor = color;
            GUI.Label(r, text, style);
        }
    }

    [CustomEditor(typeof(ShoeHeightConfig))]
    internal sealed class ConfigEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            var cfg = (ShoeHeightConfig)target;
            EditorGUILayout.HelpBox($"已记录 {cfg.shoes.Count(s => s.use)} 双鞋。高度调整只在上传时的副本里生成。", MessageType.Info);
            if (GUILayout.Button("打开鞋底高度同步", GUILayout.Height(28))) Window.Show(cfg.GetComponentInParent<VRCAvatarDescriptor>());
        }
    }
}
