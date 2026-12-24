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
    /// <summary>Adds the one child object to the avatar and keeps its shoe list up to date. Every edit can be undone.</summary>
    internal static class Setup
    {
        public const string Name = "ShoeHeightSync";

        // The hierarchy is branded independently of the in-game toggle and editor language.
        const string LegacyName = "鞋底高度同步";
        static bool LegacyMenu(ShoeHeightConfig cfg) => cfg.menuItem && cfg.menuItem.name == LegacyName
            && cfg.menuItem.TryGetComponent(out ModularAvatarMenuItem item) && item.Control?.parameter?.name == BuildPass.Param;
        internal static bool HasLegacyNames(ShoeHeightConfig cfg) => cfg.name == LegacyName || LegacyMenu(cfg);
        internal static void RenameLegacy(ShoeHeightConfig cfg)
        {
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            void Rename(GameObject go)
            {
                Undo.RecordObject(go, Ui.Rename);
                go.name = Name;
                PrefabUtility.RecordPrefabInstancePropertyModifications(go);
            }
            if (cfg.name == LegacyName) Rename(cfg.gameObject);
            if (LegacyMenu(cfg))
            {
                var item = cfg.menuItem.GetComponent<ModularAvatarMenuItem>();
                if (string.IsNullOrEmpty(item.label))
                {
                    Undo.RecordObject(item, Ui.Rename);
                    item.label = LegacyName;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(item);
                }
                Rename(cfg.menuItem);
            }
            Undo.CollapseUndoOperations(group);
        }

        public static void Edit(ShoeHeightConfig cfg, Action change)
        {
            Undo.RecordObject(cfg, Name);
            change();
            EditorUtility.SetDirty(cfg);
            PrefabUtility.RecordPrefabInstancePropertyModifications(cfg);
        }

        public static ShoeHeightConfig Create(VRCAvatarDescriptor avatar)
        {
            var go = new GameObject(Name);
            Undo.RegisterCreatedObjectUndo(go, Name);
            go.transform.SetParent(avatar.transform, false);
            var cfg = go.AddComponent<ShoeHeightConfig>();
            Repair(cfg);
            return cfg;
        }

        /// <summary>Adds whatever is missing of the synced parameter and the menu switch. The shoe list is not touched.</summary>
        public static void Repair(ShoeHeightConfig cfg)
        {
            if (!Parameters(cfg))
            {
                if (!cfg.TryGetComponent(out ModularAvatarParameters p)) p = Undo.AddComponent<ModularAvatarParameters>(cfg.gameObject);
                Undo.RecordObject(p, Name);
                p.parameters.Add(new ParameterConfig
                { nameOrPrefix = BuildPass.Param, remapTo = "", syncType = ParameterSyncType.Bool, defaultValue = 1, hasExplicitDefaultValue = true, saved = true });
                PrefabUtility.RecordPrefabInstancePropertyModifications(p);
            }
            if (cfg.menuItem) return;
            var menu = new GameObject(Name);
            Undo.RegisterCreatedObjectUndo(menu, Name);
            menu.transform.SetParent(cfg.transform, false);
            var item = menu.AddComponent<ModularAvatarMenuItem>();
            item.Control = new VRCExpressionsMenu.Control
            { name = LegacyName, type = VRCExpressionsMenu.Control.ControlType.Toggle, value = 1, parameter = new VRCExpressionsMenu.Control.Parameter { name = BuildPass.Param } };
            item.label = LegacyName;
            item.isDefault = DefaultOn(Parameters(cfg));
            menu.AddComponent<ModularAvatarMenuInstaller>();
            Edit(cfg, () => cfg.menuItem = menu);
        }

        /// <summary>
        /// Measures again. New shoes are added, changed ones updated, removed ones only flagged.
        /// Choices the user made (on/off, manual height, fine-tuning, trigger) are kept.
        /// </summary>
        public static Dictionary<Shoe, string> Rescan(ShoeHeightConfig cfg, Footwear feet)
        {
            var notes = new Dictionary<Shoe, string>();
            Edit(cfg, () =>
            {
                // Explicit rescan only. Never remove a GameObject, a manually configured row or the selected main shoe.
                cfg.shoes.RemoveAll(s => s.mesh != cfg.main && Footwear.LegacySock(s));
                foreach (var shoe in cfg.shoes)
                {
                    if (!shoe.IsOn(feet.root)) { notes[shoe] = Ui.Gone; continue; }
                    float now = Mathf.Round(feet.Measure(shoe.mesh, shoe.Trigger) * 10000) / 10;
                    if (float.IsNaN(now)) { notes[shoe] = shoe.manual ? Ui.UseManual : Ui.SetManual; continue; }
                    if (Mathf.Abs(now - shoe.measuredMm) >= 0.1f) notes[shoe] = string.Format(Ui.Delta, shoe.measuredMm, now);
                    shoe.measuredMm = now;
                }
                foreach (var found in feet.Scan(new HashSet<Renderer>(cfg.shoes.Select(s => s.mesh))))
                {
                    var shoe = new Shoe { mesh = found.mesh, measuredMm = found.dropMm, use = found.recommended };
                    cfg.shoes.Add(shoe);
                    notes[shoe] = found.note ?? Ui.New;
                }
                if (cfg.mainChosen) return;
                var outfit = OutfitState.For(feet.root, null);
                var worn = cfg.shoes.Where(s => s.use && s.IsOn(feet.root) && s.Drop > Footwear.MinAdjust && outfit.IsActive(s.Trigger.transform)).OrderByDescending(s => s.Drop).FirstOrDefault();
                cfg.main = worn?.mesh;
                cfg.mainChosen = cfg.shoes.Count > 0;
            });
            return notes;
        }

        /// <summary>What a rescan would change, in words. Used by the window and by the check before upload.</summary>
        public static List<string> Differences(ShoeHeightConfig cfg, Footwear feet)
        {
            var list = new List<string>();
            foreach (var s in cfg.shoes.Where(s => s.use))
            {
                if (!s.IsOn(feet.root)) { list.Add((s.mesh ? s.mesh.name : Ui.SomeShoe) + Ui.Colon + Ui.Gone); continue; }
                if (s.manual) continue;
                float now = feet.Measure(s.mesh, s.Trigger) * 1000;
                if (float.IsNaN(now)) list.Add(s.mesh.name + Ui.Colon + Ui.MissingSole);
                else if (Mathf.Abs(now - s.measuredMm) > 0.5f) list.Add(s.mesh.name + Ui.Colon + $"{s.measuredMm:0.0} → {now:0.0} mm");
            }
            foreach (var f in feet.Scan(new HashSet<Renderer>(cfg.shoes.Select(s => s.mesh))).Where(f => f.recommended))
                list.Add(string.Format(Ui.Found, f.mesh.name, f.dropMm));
            return list;
        }

        public static ModularAvatarParameters Parameters(ShoeHeightConfig cfg) =>
            cfg.TryGetComponent(out ModularAvatarParameters p) && p.parameters.Any(x => x.nameOrPrefix == BuildPass.Param) ? p : null;

        public static bool DefaultOn(ModularAvatarParameters p) => p.parameters.First(x => x.nameOrPrefix == BuildPass.Param).defaultValue > 0.5f;

        public static void SetDefaultOn(ShoeHeightConfig cfg, ModularAvatarParameters p, bool on)
        {
            var item = cfg.menuItem ? cfg.menuItem.GetComponent<ModularAvatarMenuItem>() : null;
            Undo.RecordObjects(item ? new UnityEngine.Object[] { p, item } : new UnityEngine.Object[] { p }, Name);
            int i = p.parameters.FindIndex(x => x.nameOrPrefix == BuildPass.Param);
            var value = p.parameters[i];
            value.defaultValue = on ? 1 : 0; value.hasExplicitDefaultValue = true;
            p.parameters[i] = value;
            PrefabUtility.RecordPrefabInstancePropertyModifications(p);
            if (!item) return;
            item.isDefault = on;
            PrefabUtility.RecordPrefabInstancePropertyModifications(item);
        }

        /// <summary>The MA submenu the switch was dragged into by hand, or null.</summary>
        public static Transform DraggedInto(ShoeHeightConfig cfg)
        {
            var parent = cfg.menuItem ? cfg.menuItem.transform.parent : null;
            if (!parent) return null;
            if (parent.TryGetComponent(out ModularAvatarMenuGroup g) && (!g.targetObject || g.targetObject == parent.gameObject)) return parent;
            return parent.TryGetComponent(out ModularAvatarMenuItem m) && m.PortableControl.Type == PortableControlType.SubMenu && m.MenuSource == SubmenuSource.Children
                && (!m.menuSource_otherObjectChildren || m.menuSource_otherObjectChildren == parent.gameObject) ? parent : null;
        }

        public static string MenuPlace(ShoeHeightConfig cfg, VRCAvatarDescriptor avatar)
        {
            var into = DraggedInto(cfg);
            if (into) return into.name;
            if (!cfg.menuItem.TryGetComponent(out ModularAvatarMenuInstaller installer)) return null;
            // MA's own menu picker marks a submenu with an install target; the type is internal, so read the serialized field.
            foreach (var target in avatar.GetComponentsInChildren<AvatarTagComponent>(true).Where(c => c.GetType().Name == "ModularAvatarMenuInstallTarget"))
                using (var data = new SerializedObject(target))
                    if (data.FindProperty("installer")?.objectReferenceValue == installer) return target.transform.parent.name;
            return installer.installTargetMenu ? installer.installTargetMenu.name : Ui.Root;
        }
    }
}
