using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace BetterPerception
{
    [BepInPlugin("com.january.betterperception", "january-BetterPerception", BuildInfo.Version)]
    [BepInDependency("com.sptushonka.custom", "~5.0.0")]
    public class Plugin : BasePlugin
    {
        public static Plugin Instance { get; private set; }

        // 静态 Log 遮蔽了 BasePlugin.Log 实例属性，取基类属性必须显式转型
        public static new ManualLogSource Log => Instance == null ? null : ((BasePlugin)Instance).Log;

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> ShapeMultiplier;
        public static ConfigEntry<bool> UseSkillBonus;
        public static ConfigEntry<bool> OutlineContainers;
        public static ConfigEntry<bool> OutlineItems;
        public static ConfigEntry<float> ScanRate;
        public static ConfigEntry<float> Hysteresis;
        public static ConfigEntry<bool> DebugLog;
        public static ConfigEntry<bool> BlockLineOfSight;

        public override void Load()
        {
            Instance = this;
            try
            {
                Enabled = Config.Bind("General", "1. Enabled", true, "Enable perception loot outline");
                ShapeMultiplier = Config.Bind("Perception", "2. Vanilla shape multiplier", 1.35f, "Vanilla sense shape multiplied by this. Vanilla: normal sphereRadius=0.1*(1+skill) cast 1.5m; elite 1.1m cast 2.35m");
                UseSkillBonus = Config.Bind("Perception", "3. Use perception skill bonus", true, "Use PerceptionLootDot buff in the vanilla sphere radius formula");
                OutlineContainers = Config.Bind("Targets", "4. Outline containers", true, "Include lootable containers as candidates");
                OutlineItems = Config.Bind("Targets", "5. Outline loose items", true, "Include loose loot items on the ground as candidates");
                ScanRate = Config.Bind("General", "6. Scan rate (Hz)", 8f, "Candidate scan frequency per second");
                Hysteresis = Config.Bind("General", "7. Switch hysteresis", 0.75f, "New candidate must be this much closer to screen center (ratio) to steal the outline");
                DebugLog = Config.Bind("General", "8. Debug log", false, "Log target switches to BepInEx log");
                BlockLineOfSight = Config.Bind("General", "9. Block line of sight", true, "Require clear line of sight to the target (no outline through walls)");

                ClassInjector.RegisterTypeInIl2Cpp<PerceptionBehaviour>();
                var go = new GameObject("BetterPerception.Behaviour");
                GameObject.DontDestroyOnLoad(go);
                go.hideFlags = HideFlags.HideAndDontSave;
                go.AddComponent(Il2CppType.Of<PerceptionBehaviour>());

                Log.LogInfo($"BetterPerception {BuildInfo.Version} loaded (vanilla shape x{ShapeMultiplier.Value}, skill bonus {(UseSkillBonus.Value ? "on" : "off")})");
            }
            catch (Exception ex)
            {
                Log.LogError("BetterPerception load failed: " + ex);
            }
        }

        public static void Dbg(string msg)
        {
            try
            {
                if (DebugLog != null && DebugLog.Value) Log?.LogInfo("[BetterPerception] " + msg);
            }
            catch { }
        }
    }
}
