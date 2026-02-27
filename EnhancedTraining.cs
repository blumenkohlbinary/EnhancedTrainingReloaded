using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace EnhancedTrainingReloaded
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInProcess("Mad Games Tycoon 2.exe")]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid    = "tobi.Mad_Games_Tycoon_2.plugins.EnhancedTrainingReloaded";
        public const string PluginName    = "Enhanced Training Reloaded";
        public const string PluginVersion = "2.0.0";

        internal static ManualLogSource Log;

        internal static ConfigEntry<bool>  CfgEnabled;
        internal static ConfigEntry<float> CfgMaxSkillLevel;
        internal static ConfigEntry<float> CfgTrainingSpeed;

        private void Awake()
        {
            Log = Logger;

            CfgEnabled = Config.Bind("General", "Enabled", true,
                "Enable or disable the mod.");
            CfgMaxSkillLevel = Config.Bind("Training", "Max Skill Level", 500f,
                new ConfigDescription(
                    "Maximum skill level the training courses can train to. " +
                    "Should match 'Major Skill Cap' in CustomSkillCapReloaded.",
                    new AcceptableValueRange<float>(100f, 1000f)));
            CfgTrainingSpeed = Config.Bind("Training", "Training Speed", 1.0f,
                new ConfigDescription(
                    "Multiplier for training iterations per tick. " +
                    "Higher = faster leveling. 0.5 = half speed, 2.0 = double speed.",
                    new AcceptableValueRange<float>(0.25f, 4.0f)));

            if (CfgEnabled.Value)
            {
                var harmony = new Harmony(PluginGuid);
                harmony.PatchAll(typeof(Patches));
                Log.LogInfo($"{PluginName} v{PluginVersion} loaded.");
            }
            else
            {
                Log.LogInfo($"{PluginName} v{PluginVersion} is disabled via config.");
            }
        }
    }

    // -------------------------------------------------------------------------
    // Data
    // -------------------------------------------------------------------------

    internal static class CourseData
    {
        public const int SkillCount = 8;
        public const int TierCount  = 5;
        public const int TotalCourses = SkillCount * TierCount; // 40

        public static readonly string[] SkillNamesEN = {
            "Game Design", "Programming", "Graphics", "Sound",
            "Marketing", "Game Testing", "Hardware", "Research"
        };
        public static readonly string[] SkillNamesDE = {
            "Spieldesign", "Programmierung", "Grafik", "Sound",
            "Marketing", "Spiel-Testing", "Hardware", "Forschung"
        };
        public static readonly string[] SkillNamesFR = {
            "Game Design", "Programmation", "Graphisme", "Son",
            "Marketing", "Test de jeux", "Matériel", "Recherche"
        };
        public static readonly string[] SkillNamesES = {
            "Diseño de juegos", "Programación", "Gráficos", "Sonido",
            "Marketing", "Pruebas de juegos", "Hardware", "Investigación"
        };

        public static readonly int[]   TierCosts      = { 150_000, 400_000, 900_000, 2_500_000, 6_500_000 };
        public static readonly int[]   TierEfficiency = { 2, 4, 8, 16, 32 };
        public static readonly float[] TierWorkPoints = { 800f, 1750f, 2800f, 5200f, 8400f };
        public static readonly float[] TierCapFactor  = { 0.40f, 0.55f, 0.70f, 0.85f, 1.00f };

        public static readonly string[] TierRomanEN = { "I", "II", "III", "IV", "V" };

        public static string[] GetSkillNames(int languageIndex)
        {
            switch (languageIndex)
            {
                case 1:  return SkillNamesDE;
                case 4:  return SkillNamesFR;
                case 5:  return SkillNamesES;
                default: return SkillNamesEN;
            }
        }

        public static string BuildCourseName(int skillIndex, int tier, int languageIndex)
        {
            string[] names = GetSkillNames(languageIndex);
            string skill   = names[skillIndex];
            string tierStr = TierRomanEN[tier];
            switch (languageIndex)
            {
                case 1:  return $"{skill} für Legenden {tierStr}";
                case 4:  return $"{skill} pour Légendes {tierStr}";
                case 5:  return $"{skill} para Leyendas {tierStr}";
                default: return $"{skill} for Legends {tierStr}";
            }
        }
    }

    // -------------------------------------------------------------------------
    // State shared between patches
    // -------------------------------------------------------------------------

    internal static class ModState
    {
        // Current MTS instance — tracked to detect scene/save changes
        private static Menu_Training_Select _mts;
        public static Menu_Training_Select MTS => _mts;

        public static settingsScript Settings;
        public static int            VanillaLastID = int.MaxValue; // safe default: IsCustomSlot always false
        public static bool           Injected;

        // Maps custom myID -> skillIndex (0-7)
        public static readonly Dictionary<int, int> SlotToSkillIndex = new Dictionary<int, int>();

        // Cached reflection
        public static MethodInfo LearnMethod;
        public static MethodInfo GetSkillCapMethod;
        public static MethodInfo CreatePopInSecondsMethod;
        public static FieldInfo  UiVisibleField;
        public static FieldInfo  EPopTrainingField;

        // Pre-allocated argument arrays for Learn() — one per skill (0-7)
        public static readonly object[][] LearnArgs = {
            new object[] { true,  false, false, false, false, false, false, false },
            new object[] { false, true,  false, false, false, false, false, false },
            new object[] { false, false, true,  false, false, false, false, false },
            new object[] { false, false, false, true,  false, false, false, false },
            new object[] { false, false, false, false, true,  false, false, false },
            new object[] { false, false, false, false, false, true,  false, false },
            new object[] { false, false, false, false, false, false, true,  false },
            new object[] { false, false, false, false, false, false, false, true  },
        };

        // Pre-allocated for GetSkillCap_Skill (single-threaded Unity)
        private static readonly object[] _skillCapArgs = new object[1];

        // Pre-allocated for CreatePopInSeconds (reused per pop-up call)
        private static readonly object[] _popArgs = new object[4] { 0, 1f, 0f, 13 };

        public static float GetSkillCap(characterScript ch, int skillIndex)
        {
            if (GetSkillCapMethod == null) return 0f;
            _skillCapArgs[0] = skillIndex;
            return (float)GetSkillCapMethod.Invoke(ch, _skillCapArgs);
        }

        public static IEnumerator GetPopCoroutine(characterScript ch, int ePop)
        {
            if (CreatePopInSecondsMethod == null) return null;
            _popArgs[0] = ePop;
            return (IEnumerator)CreatePopInSecondsMethod.Invoke(ch, _popArgs);
        }

        public static bool IsReady => _mts != null && LearnMethod != null;
        public static bool IsCustomSlot(int slot) => slot > VanillaLastID;

        public static void CacheMethods()
        {
            if (LearnMethod != null) return;
            var bflags = BindingFlags.NonPublic | BindingFlags.Instance;

            LearnMethod = typeof(characterScript).GetMethod(
                "Learn", bflags, null,
                new Type[] {
                    typeof(bool), typeof(bool), typeof(bool), typeof(bool),
                    typeof(bool), typeof(bool), typeof(bool), typeof(bool)
                }, null);

            GetSkillCapMethod = typeof(characterScript).GetMethod(
                "GetSkillCap_Skill", bflags, null,
                new Type[] { typeof(int) }, null);

            CreatePopInSecondsMethod = typeof(characterScript).GetMethod(
                "CreatePopInSeconds", bflags, null,
                new Type[] { typeof(int), typeof(float), typeof(float), typeof(int) }, null);

            UiVisibleField    = typeof(characterScript).GetField("uiVisible", bflags);
            EPopTrainingField = typeof(characterScript).GetField("ePop_Training", bflags);

            if (LearnMethod == null)
                Plugin.Log.LogError("Failed to cache characterScript.Learn — mod will not function!");
            if (GetSkillCapMethod == null)
                Plugin.Log.LogError("Failed to cache characterScript.GetSkillCap_Skill");
            if (CreatePopInSecondsMethod == null)
                Plugin.Log.LogWarning("Failed to cache CreatePopInSeconds — pop-ups disabled");
        }

        /// <summary>
        /// Ensures references are initialized. Detects MTS instance changes (scene/save reload)
        /// and resets injection state. Safe to call multiple times.
        /// </summary>
        public static void EnsureInitialized(savegameScript gS)
        {
            if (gS == null) return;
            CacheMethods();

            GUI_Main guiMain = null;
            try
            {
                guiMain = Traverse.Create(gS).Field<GUI_Main>("guiMain_").Value;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"EnsureInitialized: Failed to get guiMain_: {e.Message}");
                return;
            }

            if (guiMain == null) return;

            var newMTS = guiMain.uiObjects[92].GetComponent<Menu_Training_Select>();
            if (newMTS == null) return;

            // Detect MTS instance change → new scene/save loaded
            if (newMTS != _mts)
            {
                _mts          = newMTS;
                VanillaLastID = _mts.trainingCosts.Length - 1;
                Injected      = false;
                SlotToSkillIndex.Clear();
                Plugin.Log.LogInfo($"MTS instance changed. Vanilla slots: {VanillaLastID + 1}. Injection state reset.");
            }

            if (Settings == null)
            {
                Settings = Traverse.Create(gS).Field<settingsScript>("settings_").Value;
                if (Settings == null)
                    Settings = UnityEngine.Object.FindObjectOfType<settingsScript>();
            }
        }

        public static float GetSkillLevel(characterScript ch, int skillIndex)
        {
            switch (skillIndex)
            {
                case 0: return ch.s_gamedesign;
                case 1: return ch.s_programmieren;
                case 2: return ch.s_grafik;
                case 3: return ch.s_sound;
                case 4: return ch.s_pr;
                case 5: return ch.s_gametests;
                case 6: return ch.s_technik;
                case 7: return ch.s_forschen;
                default: return 0f;
            }
        }
    }

    // -------------------------------------------------------------------------
    // Harmony Patches
    // -------------------------------------------------------------------------

    internal static class Patches
    {
        // ------------------------------------------------------------------
        // 1. savegameScript.Start → grab references + cache reflection
        // ------------------------------------------------------------------
        [HarmonyPostfix]
        [HarmonyPatch(typeof(savegameScript), "Start")]
        private static void OnSavegameStart(savegameScript __instance)
        {
            try
            {
                ModState.EnsureInitialized(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"OnSavegameStart failed: {e}");
            }
        }

        // ------------------------------------------------------------------
        // 2. savegameScript.LoadTasks (Prefix) → inject courses before save loads
        // ------------------------------------------------------------------
        [HarmonyPrefix]
        [HarmonyPatch(typeof(savegameScript), "LoadTasks")]
        private static void OnLoadTasks(savegameScript __instance)
        {
            try
            {
                ModState.EnsureInitialized(__instance);
                InjectCourses();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"OnLoadTasks failed: {e}");
            }
        }

        // ------------------------------------------------------------------
        // 3+4. Menu_NewGame / Menu_NewGame_Sandbox OnEnable → new game
        // ------------------------------------------------------------------
        [HarmonyPostfix]
        [HarmonyPatch(typeof(Menu_NewGame), "OnEnable")]
        private static void OnNewGame()
        {
            try { InjectCourses(); }
            catch (Exception e) { Plugin.Log.LogError($"OnNewGame failed: {e}"); }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Menu_NewGame_Sandbox), "OnEnable")]
        private static void OnNewGameSandbox()
        {
            try { InjectCourses(); }
            catch (Exception e) { Plugin.Log.LogError($"OnNewGameSandbox failed: {e}"); }
        }

        // ------------------------------------------------------------------
        // 5. Item_Training_Kurs.SetData (Postfix) → set name + effectiveness label
        // ------------------------------------------------------------------
        [HarmonyPostfix]
        [HarmonyPatch(typeof(Item_Training_Kurs), "SetData")]
        private static void OnSetData(Item_Training_Kurs __instance)
        {
            try
            {
                if (!ModState.IsCustomSlot(__instance.myID)) return;
                if (!ModState.SlotToSkillIndex.TryGetValue(__instance.myID, out int skillIndex)) return;

                int tier          = GetTierForSlot(__instance.myID);
                int languageIndex = ModState.Settings != null ? ModState.Settings.language : 0;
                string courseName = CourseData.BuildCourseName(skillIndex, tier, languageIndex);

                var nameText = __instance.uiObjects[0]?.GetComponent<Text>();
                if (nameText != null)
                    nameText.text = courseName;

                var effText = __instance.uiObjects[4]?.GetComponent<Text>();
                if (effText != null)
                {
                    int eff = ModState.MTS.trainingEffekt[__instance.myID];
                    effText.text = GetEffectivenessLabel(eff, languageIndex);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"OnSetData failed for myID={__instance.myID}: {e}");
            }
        }

        // ------------------------------------------------------------------
        // 6. roomScript.UpdateWindowTraining (Postfix)
        // ------------------------------------------------------------------
        [HarmonyPostfix]
        [HarmonyPatch(typeof(roomScript), "UpdateWindowTraining")]
        private static void OnUpdateWindowTraining(roomScript __instance, bool show)
        {
            try
            {
                if (!show) return;
                if (!__instance.taskGameObject) return;

                var taskTraining = __instance.GetTaskTraining();
                if (taskTraining == null) return;
                int slot = taskTraining.slot;
                if (!ModState.IsCustomSlot(slot)) return;
                if (!ModState.SlotToSkillIndex.TryGetValue(slot, out int skillIndex)) return;

                int tier          = GetTierForSlot(slot);
                int languageIndex = ModState.Settings != null ? ModState.Settings.language : 0;
                string courseName = CourseData.BuildCourseName(skillIndex, tier, languageIndex);

                var rbS = Traverse.Create(__instance).Field<roomButtonScript>("rbS_").Value;
                if (rbS == null) return;
                var window = rbS.uiWindows[5];
                if (window == null) return;
                var roomWin = window.GetComponent<roomWindow>();
                if (roomWin == null) return;
                var label = roomWin.uiObjects[0]?.GetComponent<Text>();
                if (label != null)
                    label.text = courseName;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"OnUpdateWindowTraining failed: {e}");
            }
        }

        // ------------------------------------------------------------------
        // 7. characterScript.TrainingState (Postfix)
        // ------------------------------------------------------------------
        [HarmonyPostfix]
        [HarmonyPatch(typeof(characterScript), "TrainingState")]
        private static void OnTrainingState(characterScript __instance, roomScript rS_, ref int __result)
        {
            try
            {
                if (!Plugin.CfgEnabled.Value || __result == 0 || __result == 1) return;
                if (!ModState.IsReady) return;

                var taskTraining = rS_.GetTaskTraining();
                if (taskTraining == null) return;
                int slot = taskTraining.slot;
                if (!ModState.IsCustomSlot(slot)) return;
                if (!ModState.SlotToSkillIndex.TryGetValue(slot, out int skillIndex)) return;

                float cap      = ModState.GetSkillCap(__instance, skillIndex);
                float current  = ModState.GetSkillLevel(__instance, skillIndex);
                float trainMax = ModState.MTS.trainingMaxLearn[slot];

                if (current < trainMax && cap > current)
                    __result = 1;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"OnTrainingState failed: {e}");
            }
        }

        // ------------------------------------------------------------------
        // 8. characterScript.WORK_Training (Postfix) → grant skill XP per tick
        // ------------------------------------------------------------------
        [HarmonyPostfix]
        [HarmonyPatch(typeof(characterScript), "WORK_Training")]
        private static void OnWorkTraining(characterScript __instance, roomScript rS_, ref bool __result)
        {
            try
            {
                if (!Plugin.CfgEnabled.Value || !__result) return;
                if (!ModState.IsReady) return;

                var taskTraining = rS_.GetTaskTraining();
                if (taskTraining == null) return;
                int slot = taskTraining.slot;
                if (!ModState.IsCustomSlot(slot)) return;
                if (!ModState.SlotToSkillIndex.TryGetValue(slot, out int skillIndex)) return;

                float trainMax = ModState.MTS.trainingMaxLearn[slot];
                if (ModState.GetSkillLevel(__instance, skillIndex) >= trainMax) return;

                if (__instance.objectUsingS_ == null) return;
                int quality    = __instance.objectUsingS_.qualitaet;
                int baseIter   = 10 + (quality - 1) * 2 + ModState.MTS.trainingEffekt[slot] * 10;
                int iterations = Mathf.RoundToInt(baseIter * Plugin.CfgTrainingSpeed.Value);
                if (iterations < 1) iterations = 1;

                object[] args = ModState.LearnArgs[skillIndex];

                for (int j = 0; j < iterations; j++)
                {
                    if (ModState.GetSkillLevel(__instance, skillIndex) >= trainMax) break;
                    ModState.LearnMethod.Invoke(__instance, args);
                }

                // Course progress — BEFORE pop-up so a pop-up failure can't block progress
                taskTraining.Work(1f);
                __result = true;

                // Show training pop-up icon (optional, failure here is non-fatal)
                if (ModState.UiVisibleField != null && ModState.EPopTrainingField != null)
                {
                    var settings = __instance.settings_;
                    if (settings != null && !settings.disableWorkIcons)
                    {
                        bool uiVisible = (bool)ModState.UiVisibleField.GetValue(__instance);
                        if (uiVisible)
                        {
                            int ePop = (int)ModState.EPopTrainingField.GetValue(__instance);
                            var coroutine = ModState.GetPopCoroutine(__instance, ePop);
                            if (coroutine != null)
                                ((MonoBehaviour)__instance).StartCoroutine(coroutine);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"OnWorkTraining failed: {e}");
            }
        }

        // ------------------------------------------------------------------
        // Course injection
        // ------------------------------------------------------------------
        private static void InjectCourses()
        {
            if (!ModState.IsReady) return;
            if (ModState.Injected) return;

            float maxLevel = Plugin.CfgMaxSkillLevel.Value;
            var content    = ModState.MTS.uiObjects[0]?.gameObject;
            if (content == null)
            {
                Plugin.Log.LogError("InjectCourses: content GameObject is null");
                return;
            }

            // Snapshot vanilla sprite references BEFORE resizing
            var vanillaSprites = new Sprite[CourseData.SkillCount];
            for (int i = 0; i < CourseData.SkillCount; i++)
            {
                int idx = i * 3;
                if (idx < ModState.MTS.trainingSprites.Length)
                    vanillaSprites[i] = ModState.MTS.trainingSprites[idx];
            }

            // Pre-calculate final array size and resize ONCE
            int oldLen = ModState.MTS.trainingCosts.Length;
            int newLen = oldLen + CourseData.TotalCourses;
            Array.Resize(ref ModState.MTS.trainingCosts,    newLen);
            Array.Resize(ref ModState.MTS.trainingMaxLearn, newLen);
            Array.Resize(ref ModState.MTS.trainingEffekt,   newLen);
            Array.Resize(ref ModState.MTS.workPoints,       newLen);
            Array.Resize(ref ModState.MTS.trainingSprites,  newLen);

            int coursesAdded = 0;

            for (int skillIdx = 0; skillIdx < CourseData.SkillCount; skillIdx++)
            {
                GameObject templateUI = FindUITemplate(content, skillIdx);
                if (templateUI == null)
                {
                    Plugin.Log.LogWarning($"InjectCourses: template UI not found for skill {skillIdx}");
                    continue;
                }

                for (int tier = 0; tier < CourseData.TierCount; tier++)
                {
                    int myID = oldLen + (skillIdx * CourseData.TierCount) + tier;

                    ModState.MTS.trainingCosts[myID]    = CourseData.TierCosts[tier];
                    ModState.MTS.trainingMaxLearn[myID]  = maxLevel * CourseData.TierCapFactor[tier];
                    ModState.MTS.trainingEffekt[myID]   = CourseData.TierEfficiency[tier];
                    ModState.MTS.workPoints[myID]       = CourseData.TierWorkPoints[tier];
                    ModState.MTS.trainingSprites[myID]  = vanillaSprites[skillIdx];

                    var clone = UnityEngine.Object.Instantiate(templateUI);
                    clone.transform.SetParent(content.transform, false);
                    clone.name = $"ET_{SkillIds[skillIdx]}_T{tier + 1}";

                    int siblingBase = GetVanillaSiblingIndex(content, skillIdx);
                    clone.transform.SetSiblingIndex(siblingBase + tier + 1);

                    var kurs = clone.GetComponent<Item_Training_Kurs>();
                    if (kurs != null)
                        kurs.myID = myID;

                    ModState.SlotToSkillIndex[myID] = skillIdx;
                    coursesAdded++;
                }
            }

            ModState.Injected = true;
            Plugin.Log.LogInfo($"Injected {coursesAdded} training courses (IDs {oldLen}–{newLen - 1})");
        }

        // ------------------------------------------------------------------
        // UI helpers
        // ------------------------------------------------------------------
        private static readonly string[] VanillaLevel3Names = {
            "Training_Kurs_GD3",  "Training_Kurs_P3",  "Training_Kurs_GR3", "Training_Kurs_SO3",
            "Training_Kurs_PR3",  "Training_Kurs_GT3", "Training_Kurs_HW3", "Training_Kurs_RE3"
        };
        private static readonly string[] VanillaLevel1Names = {
            "Training_Kurs_GD1",  "Training_Kurs_P1",  "Training_Kurs_GR1", "Training_Kurs_SO1",
            "Training_Kurs_PR1",  "Training_Kurs_GT1", "Training_Kurs_HW1", "Training_Kurs_RE1"
        };
        private static readonly string[] SkillIds = {
            "GD", "P", "GR", "SO", "PR", "GT", "HW", "RE"
        };

        private static GameObject FindUITemplate(GameObject content, int skillIdx)
        {
            var t = content.transform.Find(VanillaLevel1Names[skillIdx]);
            return t != null ? t.gameObject : null;
        }

        private static int GetVanillaSiblingIndex(GameObject content, int skillIdx)
        {
            var t = content.transform.Find(VanillaLevel3Names[skillIdx]);
            if (t != null) return t.GetSiblingIndex();
            t = content.transform.Find(VanillaLevel1Names[skillIdx]);
            return t != null ? t.GetSiblingIndex() + 2 : 0;
        }

        private static int GetTierForSlot(int slot)
        {
            int offset = slot - (ModState.VanillaLastID + 1);
            return offset % CourseData.TierCount;
        }

        // ------------------------------------------------------------------
        // Text helpers
        // ------------------------------------------------------------------
        private static string GetEffectivenessLabel(int eff, int lang)
        {
            switch (eff)
            {
                case 2:
                    switch (lang)
                    {
                        case 1:  return "Effektivität: <color=blue>Niedrig</color>";
                        case 4:  return "Efficacité: <color=blue>Faible</color>";
                        case 5:  return "Efectividad: <color=blue>Baja</color>";
                        default: return "Effectiveness: <color=blue>Low</color>";
                    }
                case 4:
                    switch (lang)
                    {
                        case 1:  return "Effektivität: <color=blue>Mittel</color>";
                        case 4:  return "Efficacité: <color=blue>Moyenne</color>";
                        case 5:  return "Efectividad: <color=blue>Media</color>";
                        default: return "Effectiveness: <color=blue>Medium</color>";
                    }
                case 8:
                    switch (lang)
                    {
                        case 1:  return "Effektivität: <color=blue>Hoch</color>";
                        case 4:  return "Efficacité: <color=blue>Élevée</color>";
                        case 5:  return "Efectividad: <color=blue>Alta</color>";
                        default: return "Effectiveness: <color=blue>High</color>";
                    }
                case 16:
                    switch (lang)
                    {
                        case 1:  return "Effektivität: <color=#cc00ff>Sehr hoch</color>";
                        case 4:  return "Efficacité: <color=#cc00ff>Très élevée</color>";
                        case 5:  return "Efectividad: <color=#cc00ff>Muy alta</color>";
                        default: return "Effectiveness: <color=#cc00ff>Very High</color>";
                    }
                case 32:
                    switch (lang)
                    {
                        case 1:  return "Effektivität: <color=#ff00dd>Legendär</color>";
                        case 4:  return "Efficacité: <color=#ff00dd>Légendaire</color>";
                        case 5:  return "Efectividad: <color=#ff00dd>Legendaria</color>";
                        default: return "Effectiveness: <color=#ff00dd>Legendary</color>";
                    }
                default:
                    switch (lang)
                    {
                        case 1:  return "Effektivität: <color=blue>Niedrig</color>";
                        case 4:  return "Efficacité: <color=blue>Faible</color>";
                        case 5:  return "Efectividad: <color=blue>Baja</color>";
                        default: return "Effectiveness: <color=blue>Low</color>";
                    }
            }
        }
    }
}
