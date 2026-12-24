using System;
using UnityEditor;
using UnityEngine;

namespace ShoeHeightSync
{
    // Editor-only preference. Never serialize the UI language on the avatar.
    internal static class Ui
    {
        internal const string Pref = "ShoeHeightSync.Editor.Language";
        static readonly string[] Languages = { "简体中文", "English", "日本語" };
        static int selected = -1;
        internal static int Language
        {
            get
            {
                if (selected < 0) selected = Mathf.Clamp(EditorPrefs.GetInt(Pref, 0), 0, Languages.Length - 1);
                return selected;
            }
            set
            {
                if (value < 0 || value >= Languages.Length || Language == value) return;
                selected = value;
                EditorPrefs.SetInt(Pref, value);
                Changed?.Invoke();
            }
        }
        internal static event Action Changed;
        internal static void Picker()
        {
            GUILayout.Label(LanguageLabel, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            var choice = EditorGUILayout.Popup(Language, Languages, GUILayout.Width(102));
            if (choice == Language) return;
            Language = choice;
            GUIUtility.ExitGUI();
        }
        static string Pick(string zh, string en, string ja) => Language == 1 ? en : Language == 2 ? ja : zh;
        internal static string Separator => Language == 1 ? "; " : "；";
        internal static string Colon => Language == 1 ? ": " : "：";
        internal static string Enabled => Pick("已启用 {0} / {1}", "Enabled {0} / {1}", "有効 {0} / {1}");
        internal static string Avatar => Pick("场景模型", "Scene avatar", "シーンのアバター");
        internal static string Play => Pick("运行模式下不能编辑，请先退出 Play。", "Exit Play mode to edit these settings.", "編集するには再生モードを終了してください。");
        internal static string Choose => Pick("请选择场景里的模型根对象，或把它拖到上方。", "Select the avatar root in the scene or drag it into the field above.", "シーンのアバターのルートを選択するか、上の欄にドラッグしてください。");
        internal static string Duplicate => Pick("检测到多个 ShoeHeightSync 配置，请只保留一个。", "Keep only one ShoeHeightSync configuration per avatar.", "アバターごとに ShoeHeightSync の設定を 1 つだけ残してください。");
        internal static string Intro => Pick("检测鞋底高度，在模型下新建配置和 MA 开关。高度调整只在构建副本中生成。", "Measure the soles and add a configuration and an MA toggle to this avatar. Height changes apply only to the build copy.", "靴底の高さを測定し、アバターに設定と MA スイッチを追加します。高さの調整はビルド時のコピーにのみ反映されます。");
        internal static string Install => Pick("检测鞋子并添加到模型", "Scan shoes and add to avatar", "靴を検出してアバターに追加");
        internal static string Scan => Pick("扫描鞋子", "Scan shoes", "靴をスキャン");
        internal static string ScanTip => Pick("重新检测并补充新鞋，保留已有设置", "Find new shoes without resetting existing settings.", "現在の設定を維持したまま新しい靴を検出します。");
        internal static string Cancel => Pick("取消添加", "Cancel", "キャンセル");
        internal static string Add => Pick("手动加一项", "Add manually", "手動で追加");
        internal static string Measure => Pick("重新测量", "Remeasure", "再測定");
        internal static string MeasureTip => Pick("只更新列表内的测量值，不添加新鞋", "Update measurements for listed shoes only.", "リストの靴だけを再測定します。新しい靴は追加しません。");
        internal static string Reload => Pick("重新载入", "Reload", "再読み込み");
        internal static string AddMesh => Pick("加入鞋子网格", "Add shoe mesh", "靴のメッシュを追加");
        internal static string NoneFound => Pick("没有检测到鞋子，可以手动加入网格。", "No shoes found. Add a mesh manually.", "靴が見つかりません。メッシュを手動で追加できます。");
        internal static string Socks => Pick("旧列表含 {0} 个袜类网格。点击「扫描鞋子」只从配置中移除它们，不删除模型物件。需保留的网格可先「手动加一项」指定。", "The list includes {0} sock meshes. Scan shoes removes them from the list, not the avatar. Use Add manually first to keep any of them.", "リストに靴下のメッシュが {0} 個あります。「靴をスキャン」で設定からのみ削除します。残したいものは先に「手動で追加」で指定してください。");
        internal static string Default => Pick("首次使用默认开启", "On by default", "初期状態で有効");
        internal static string MissingParam => Pick("缺少 MA 参数 {0}", "Missing MA parameter: {0}", "MA パラメーターがありません：{0}");
        internal static string PreviewAll => Pick("全部预览", "Preview all", "すべてプレビュー");
        internal static string Import => Pick("导入", "Import", "インポート");
        internal static string ImportTip => Pick("选中并定位 MA 开关。", "Select and locate the MA toggle.", "MA スイッチを選択し、ヒエラルキーに表示します。");
        internal static string Footer => Pick("修改即时写入配置，可撤销。请保存场景。开关占 1 bit，换装开关也需同步。", "Changes support Undo. Save the scene to keep them. The toggle uses 1 bit. Sync outfit toggles too.", "変更は元に戻せます。シーンを保存してください。スイッチは 1 bit を使用します。衣装切り替えも同期してください。");
        internal static string NoMain => Pick("不使用（保持模型原来的高度）", "None (keep original height)", "なし（元の高さを維持）");
        internal static string Main => Pick("主鞋", "Main shoes", "基準の靴");
        internal static string Badge => Pick("主鞋", "Main", "基準");
        internal static string MainTip => Pick("上传时按主鞋设定基础站立高度与视角球。", "The main shoes set the base height and viewpoint at build time.", "ビルド時に基準の靴に合わせて立ち位置と視点の高さを設定します。");
        internal static string NoBare => Pick("未识别赤脚", "Bare feet not detected", "素足を検出できません");
        internal static string Bare => Pick("赤脚 {0:+0.0;-0.0;0.0} mm", "Barefoot {0:+0.0;-0.0;0.0} mm", "素足 {0:+0.0;-0.0;0.0} mm");
        internal static string FloorSummary => Pick("地面：{0}　{1}　视角球 {2:0.000} → {3:0.000} m", "Floor: {0}   {1}   Viewpoint {2:0.000} → {3:0.000} m", "床：{0}　{1}　視点 {2:0.000} → {3:0.000} m");
        internal static string Origin => Pick("模型原点", "Avatar origin", "アバター原点");
        internal static string Adjuster => Pick("MA 地面调整器", "MA Floor Adjuster", "MA フロア調整");
        internal static string How => Pick("抬高人物，视角一起升高。桌面 C/Z 切换时暂时释放旧视角，最终姿势稳定后恢复鞋高跟随。VR 不因蹲趴起身更新。全身追踪用缩放补足差值（最多 {0:0.0}%），换鞋后请重新校准。", "The viewpoint rises with the avatar. On desktop, C/Z temporarily releases the viewpoint until the pose settles. VR ignores stance changes. Full-body tracking uses scale compensation (up to {0:0.0}%). Recalibrate after changing shoes.", "アバターと一緒に視点を上げます。デスクトップでは C/Z の姿勢切り替え中だけ視点の追従を解除します。VR では姿勢変更による再調整は行いません。フルトラ時はスケールで補正します（最大 {0:0.0}%）。履き替え後は再キャリブレーションしてください。");
        internal static string LostMesh => Pick("（网格已丢失）", "(Missing mesh)", "（メッシュなし）");
        internal static string BadPath => Pick("网格或触发物体不在模型上", "The mesh or trigger is outside this avatar.", "メッシュまたは切り替え用オブジェクトがアバター内にありません。");
        internal static string Check => Pick("请检查", "Check", "要確認");
        internal static string Preview => Pick("预览", "Preview", "プレビュー");
        internal static string Remove => Pick("只从列表移除，不删除模型网格", "Remove from the list without deleting the mesh.", "リストからのみ削除します。メッシュは削除しません。");
        internal static string Mesh => Pick("测量网格", "Measured mesh", "測定メッシュ");
        internal static string Manual => Pick("手动指定高度", "Set height manually", "高さを手動指定");
        internal static string Depth => Pick("低于地面 (mm)", "Below floor (mm)", "床からの沈み込み (mm)");
        internal static string Trim => Pick("额外微调 (mm)", "Fine adjustment (mm)", "微調整 (mm)");
        internal static string TrimTip => Pick("正数抬高，负数降低", "Positive lifts, negative lowers.", "正の値で上げ、負の値で下げます。");
        internal static string Trigger => Pick("换装触发物体", "Outfit trigger", "切り替え用オブジェクト");
        internal static string TriggerTip => Pick("一般留空；用材质或形态键隐藏时，指定随鞋一起开关的物体。", "Usually empty. For shoes hidden by materials or blend shapes, choose an object toggled with the shoes.", "通常は空欄で構いません。マテリアルやシェイプキーで靴を隠す場合は、靴と連動するオブジェクトを指定してください。");
        internal static string PickTrigger => Pick("请选择当前模型下的触发物体", "Choose a trigger under this avatar.", "このアバター内のオブジェクトを指定してください。");
        internal static string ChangedTrigger => Pick("触发物体已变化，建议重新测量。", "Trigger changed. Remeasure this shoe.", "切り替え用オブジェクトが変わりました。再測定をおすすめします。");
        internal static string Select => Pick("在场景中选中", "Select in scene", "シーンで選択");
        internal static string OtherMesh => Pick("这个网格不在当前模型里", "This mesh is not part of the current avatar.", "このメッシュは現在のアバターに含まれていません。");
        internal static string ManualNeeded => Pick("测不到鞋底，请手动填写高度", "Sole not detected. Enter a height manually.", "靴底を検出できません。高さを手動で入力してください。");
        internal static string ManualAdded => Pick("手动加入", "Added manually", "手動で追加済み");
        internal static string Repair => Pick("修复开关（保留鞋子设置）", "Repair toggle (keep shoe settings)", "スイッチを修復（靴の設定を維持）");
        internal static string Deleted => Pick("菜单开关对象已被删除。", "The menu toggle was deleted.", "メニューのスイッチが削除されています。");
        internal static string Location => Pick("菜单位置", "Menu location", "メニューの場所");
        internal static string Unplaced => Pick("没有放进任何菜单", "Not in a menu", "未配置");
        internal static string Root => Pick("根菜单", "Root menu", "ルートメニュー");
        internal static string ToRoot => Pick("放回根菜单", "Move to root", "ルートに戻す");
        internal static string Change => Pick("更改位置…", "Change location…", "場所を変更…");
        internal static string TwoToggles => Pick("已经拖进 MA 子菜单，同时保留安装器会出现两个开关。", "The toggle is already in an MA submenu. Keeping the installer creates a duplicate.", "すでに MA サブメニューに配置されています。インストーラーを残すとスイッチが重複します。");
        internal static string KeepOne => Pick("只保留子菜单里的开关", "Keep only the submenu toggle", "サブメニューのスイッチだけ残す");
        internal static string Submenu => Pick("安装到子菜单（可空）", "Submenu (optional)", "サブメニュー（任意）");
        internal static string Move => Pick("更改菜单位置", "Change menu location", "メニューの場所を変更");
        internal static string Sole => Pick("鞋底", "Soles", "靴底");
        internal static string Body => Pick("全身", "Full body", "全身");
        internal static string Eyes => Pick("眼位", "Eye level", "目の高さ");
        internal static string Before => Pick("调整前", "Before", "調整前");
        internal static string After => Pick("调整后", "After", "調整後");
        internal static string SideBySide => Pick("并排对照", "Side by side", "左右比較");
        internal static string Reselect => Pick("请从 ShoeHeightSync 窗口重新选择模型。", "Select the avatar again in ShoeHeightSync.", "ShoeHeightSync でアバターを選び直してください。");
        internal static string NoMesh => Pick("没有可预览的网格。", "No meshes to preview.", "プレビューできるメッシュがありません。");
        internal static string All => Pick("全部衣服", "All outfits", "全衣装");
        internal static string Resample => Pick("重新取样", "Resample", "再取得");
        internal static string Marks => Pick("标记", "Markers", "マーカー");
        internal static string NoEnabled => Pick("没有勾选可预览的鞋子。", "Enable at least one shoe to preview it.", "プレビューする靴を有効にしてください。");
        internal static string Left => Pick("左侧", "Left", "左");
        internal static string Front => Pick("正面", "Front", "正面");
        internal static string Right => Pick("右侧", "Right", "右");
        internal static string Reset => Pick("复位", "Reset", "リセット");
        internal static string DragAll => Pick("拖动旋转，滚轮浏览。绿线为地面，蓝线为视角球。", "Drag to rotate. Scroll to browse. Green: floor. Blue: viewpoint.", "ドラッグで回転、ホイールでスクロール。緑は床、青は視点です。");
        internal static string Drag => Pick("拖动旋转，滚轮缩放。绿线为地面，蓝线为视角球。仅为几何预览。", "Drag to rotate. Scroll to zoom. Green: floor. Blue: viewpoint. Geometry only.", "ドラッグで回転、ホイールで拡大縮小。緑は床、青は視点です。形状のみのプレビューです。");
        internal static string Off => Pick("调整后（未启用）", "After (disabled)", "調整後（無効）");
        internal static string NoSole => Pick("未测到可见鞋底", "No visible sole", "靴底を検出できません");
        internal static string Below => Pick("陷地 {0:0.0} mm", "Below floor {0:0.0} mm", "沈み込み {0:0.0} mm");
        internal static string Above => Pick("离地 {0:0.0} mm", "Above floor {0:0.0} mm", "浮き {0:0.0} mm");
        internal static string Touch => Pick("贴地 {0:+0.0;-0.0;0.0} mm", "Contact {0:+0.0;-0.0;0.0} mm", "接地 {0:+0.0;-0.0;0.0} mm");
        internal static string Lift => Pick("抬高 {0:0.#} mm   视角 {1:0.000} m", "Lift {0:0.#} mm   View {1:0.000} m", "上昇 {0:0.#} mm   視点 {1:0.000} m");
        internal static string Floor => Pick("地面", "Floor", "床");
        internal static string Inspector => Pick("已记录 {0} 双鞋。高度调整只在上传时的副本里生成。", "Enabled pairs: {0}. Height adjustments apply only to the build copy.", "有効な靴：{0} 足。高さの変更はビルド時のコピーにのみ適用されます。");
        internal static string Open => Pick("打开 ShoeHeightSync", "Open ShoeHeightSync", "ShoeHeightSync を開く");
        internal static string LanguageLabel => Pick("语言", "Language", "言語");
        internal static string Rename => Pick("将旧版层级名称更新为 ShoeHeightSync", "Rename legacy objects to ShoeHeightSync", "旧オブジェクト名を ShoeHeightSync に更新");
        internal static string Rescan => Pick("请重新检测：", "Scan again: ", "再スキャンしてください：");
        internal static string MeasureError => Pick("测量失败，请检查网格或手动填写高度", "Measurement failed. Check the mesh or enter a height.", "測定できません。メッシュを確認するか高さを手動入力してください。");
        internal static string Gone => Pick("已不在模型上", "No longer on this avatar", "アバター内にありません");
        internal static string UseManual => Pick("测不到鞋底，使用手动高度", "No sole detected. Using manual height.", "靴底を検出できないため手動の高さを使用します。");
        internal static string SetManual => Pick("测不到鞋底，请改用手动高度", "No sole detected. Set a manual height.", "靴底を検出できません。手動で高さを指定してください。");
        internal static string Delta => Pick("已变化：{0:0.0} → {1:0.0} mm", "Changed: {0:0.0} → {1:0.0} mm", "変更：{0:0.0} → {1:0.0} mm");
        internal static string New => Pick("新增", "New", "新規");
        internal static string SomeShoe => Pick("有一双鞋", "A shoe", "靴");
        internal static string MissingSole => Pick("测不到鞋底了", "Sole no longer detected", "靴底を検出できなくなりました");
        internal static string Found => Pick("发现新鞋子 {0}（低于地面 {1:0.0} mm）", "New shoes: {0} ({1:0.0} mm below floor)", "新しい靴：{0}（床下 {1:0.0} mm）");
        internal static string Descriptor => Pick("请选择带 VRC Avatar Descriptor 的模型。", "Select an avatar with a VRC Avatar Descriptor.", "VRC Avatar Descriptor のあるアバターを選択してください。");
        internal static string Humanoid => Pick("模型不是 Humanoid，无法识别脚骨。", "A Humanoid rig is required to find the foot bones.", "足のボーンを検出するには Humanoid が必要です。");
        internal static string NoRig => Pick("没有找到独立的骨架根节点或脚骨。", "Missing armature root or foot bones.", "アーマチュアのルートまたは足のボーンが見つかりません。");
        internal static string ViewError => Pick("视角球高度异常，请先在 Avatar Descriptor 里设置好视角。", "Set a valid viewpoint in the Avatar Descriptor first.", "先に Avatar Descriptor で視点の高さを設定してください。");
        internal static string TooLow => Pick("鞋底没有明显低于地面，不需要调整", "No adjustment needed. The sole is not significantly below the floor.", "靴底の沈み込みがわずかなため、調整は不要です。");
        internal static string Verify => Pick("核对鞋底高度", "Check sole heights", "靴底の高さを確認");
        internal static string Apply => Pick("按鞋底高度调整身高", "Apply shoe heights", "靴底に合わせて高さを調整");
        internal static string Different => Pick("与上次检测结果不同，请重新扫描。", "Shoes have changed. Scan again. ", "前回の検出結果と異なります。再スキャンしてください。");
        internal static string ConflictFloor => Pick("多个 MA Floor Adjuster 相互抵消。请只保留一个。", "Multiple MA Floor Adjusters conflict. Keep only one.", "MA フロア調整が競合しています。1 つだけ残してください。");
        internal static string RigError => Pick("没有找到 Humanoid 骨架根节点，已跳过。", "Humanoid armature root not found. Skipped.", "Humanoid のルートが見つからないためスキップしました。");
        internal static string NoFx => Pick("模型没有 FX 动画控制器，已跳过。", "No FX controller. Skipped.", "FX コントローラーがないためスキップしました。");
        internal static string ScaleConstraint => Pick("已有其他缩放约束在控制骨架", "Another scale constraint controls the armature", "別のスケール制約がアーマチュアを制御しています");
        internal static string ScaleAnimation => Pick("已有动画在改变骨架缩放", "An animation changes the armature scale", "アニメーションがアーマチュアのスケールを変更しています");
        internal static string ScaleError => Pick("{0}。已跳过全身追踪补偿，桌面和半身不受影响。", "{0}. Skipping full-body compensation. Desktop and half-body VR are unaffected.", "{0}。フルトラ補正をスキップします。デスクトップと上半身 VR には影響しません。");
        internal static string Hidden => Pick("{0} 一直显示，但形态键或材质会变化。若用它们隐藏鞋子，请指定「换装触发物体」。", "{0} stays enabled but its blend shapes or materials change. Set an outfit trigger if they hide these shoes.", "{0} は常に有効ですが、シェイプキーやマテリアルが変化します。靴を非表示にする場合は切り替え用オブジェクトを指定してください。");
        internal static string BaseError => Pick("模型没有动作（Base）控制器", "No Base controller", "Base コントローラーがありません");
        internal static string TypeError => Pick("鞋高档位参数类型冲突", "Shoe height parameter type mismatch", "靴の高さのパラメーター型が一致しません");
        internal static string LayerError => Pick("没有可用的基础动作层", "No usable locomotion layer", "使用できる移動レイヤーがありません");
    }
}
