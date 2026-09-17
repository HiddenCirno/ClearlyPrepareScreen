using BepInEx;
using BepInEx.Unity.IL2CPP;
using EFT;
using EFT.UI;
using EFT.UI.Matchmaker;
using HarmonyLib;
using Il2CppInterop.Runtime;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ClearPreRaidScreen
{
    /// <summary>
    /// Clearly Pre-Raid Screen (清晰备战界面) —— SPT 5.0 (BepInEx 6 / Unity IL2CPP) 移植版。
    ///
    /// 功能：备战倒计时界面弹出时隐藏场景背景（EnvironmentUI），进战局时恢复。
    ///
    /// ══════════════════════════════════════════════════════════════════
    ///  移植要点
    ///
    ///  ① **`System.DateTime` ≠ `Il2CppSystem.DateTime`**
    ///     原版按签名匹配：
    ///         new Type[] { typeof(Profile), typeof(DateTime) }
    ///     而 5.0 里游戏的签名是：
    ///         Show(EFT.Profile activeProfile, Il2CppSystem.DateTime gameStartTime)
    ///     IL2CPP 下这是**两个完全不同的类型**，签名对不上 ⇒ AccessTools.Method
    ///     返回 null ⇒ **补丁静默挂不上，日志里可能只有一条 Harmony 警告**。
    ///     本版改为按「名字 + 参数个数」枚举，彻底不碰参数类型。
    ///
    ///  ② **这里的 `== null` / `!= null` 是可靠的**
    ///     FACT.md 记过「Il2CppObjectBase 未重载不等号，比较退化为托管引用比较」——
    ///     那说的是**裸 interop 类型**。而 `UnityEngine.Object` 在 interop 里
    ///     生成时**带了 `op_Equality(Object, Object)`**（已核实存根），
    ///     所以它派生类型上的 `!= null` 会走 Unity 的假空对象语义。
    ///     这很关键：`CachedEnvUI` 是跨场景缓存的，EnvironmentUI 可能已经被销毁，
    ///     若判空不可靠，`CachedEnvUI.gameObject` 就是访问违例（不可捕获，直接闪退）。
    ///
    ///  ③ `FindObjectOfType&lt;T&gt;()` 是泛型方法 → 改用非泛型 `FindObjectOfType(Type)`。
    /// ══════════════════════════════════════════════════════════════════
    /// </summary>
    [BepInPlugin(PluginsInfo.GUID, PluginsInfo.NAME, PluginsInfo.VERSION)]
    [BepInProcess("EscapeFromTarkov.exe")]
    public class PluginsCore : BasePlugin
    {
        public static EnvironmentUI CachedEnvUI = null;

        public override void Load()
        {
            Log.LogInfo("清晰备战界面 (5.0 移植版) 正在加载...");

            var harmony = new Harmony(PluginsInfo.GUID);

            // ⚠ 不用无参 PatchAll()（扫整个程序集）—— 显式指定目标，
            //   挂不上时才能定位到具体是哪一个。
            Type[] patches = { typeof(Patch_MatchmakerFinalCountdown_Show), typeof(GameStartPatch) };

            int ok = 0, fail = 0;
            foreach (Type t in patches)
            {
                try
                {
                    harmony.PatchAll(t);
                    ok++;
                    Log.LogInfo($"[备战界面] 补丁已挂载: {t.Name}");
                }
                catch (Exception ex)
                {
                    fail++;
                    // 挂不上必须吵出来 —— TargetMethod() 返回 null 会让 PatchAll 静默通过
                    Log.LogError($"[备战界面] 补丁挂载失败 {t.Name}: {ex}");
                }
            }

            Log.LogInfo($"[备战界面] 补丁统计: 成功 {ok}, 失败 {fail}");
        }

        /// <summary>
        /// 备战倒计时界面显示时，隐藏场景背景。
        /// </summary>
        [HarmonyPatch]
        internal class Patch_MatchmakerFinalCountdown_Show
        {
            private static MethodBase TargetMethod()
            {
                // ⚠ 按「名字 + 参数个数」找，不匹配参数类型 ——
                //   5.0 的第二个参数是 Il2CppSystem.DateTime，
                //   拿 System.DateTime 去匹配必然落空（见类注释 ①）。
                var found = new List<MethodBase>();
                foreach (var m in AccessTools.GetDeclaredMethods(typeof(MatchmakerFinalCountdown)))
                {
                    if (m.Name == "Show" && m.GetParameters().Length == 2) found.Add(m);
                }

                if (found.Count == 0)
                {
                    // 绝不返回 null
                    throw new MissingMethodException(
                        "MatchmakerFinalCountdown.Show(2 参数) 未找到，备战界面背景将不会被隐藏");
                }

                Debug.Log($"[备战界面] MatchmakerFinalCountdown.Show 找到 {found.Count} 个 2 参数重载");
                return found[0];
            }

            [HarmonyPostfix]
            static void Postfix()
            {
                try
                {
                    // 非泛型 FindObjectOfType（见类注释 ③）
                    var found = UnityEngine.Object.FindObjectOfType(Il2CppType.Of<EnvironmentUI>());
                    if (found == null) return;

                    var envUI = found.TryCast<EnvironmentUI>();
                    if (envUI == null) return;

                    var go = envUI.gameObject;
                    if (go == null) return;

                    if (go.activeSelf)
                    {
                        CachedEnvUI = envUI;
                        go.SetActive(false);
                        Debug.Log("[备战界面] 已隐藏 EnvironmentUI（备战界面背景）");
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[备战界面] 隐藏 EnvironmentUI 时出错: {ex}");
                }
            }
        }

        /// <summary>
        /// 进战局时把背景恢复回来。
        /// </summary>
        [HarmonyPatch]
        public class GameStartPatch
        {
            private static MethodBase TargetMethod()
            {
                // 不用 nameof(GameWorld.OnGameStarted) —— 该方法非 public，nameof 编译期不可见
                var m = AccessTools.Method(typeof(GameWorld), "OnGameStarted");
                if (m == null) throw new MissingMethodException("GameWorld.OnGameStarted 未找到");
                return m;
            }

            [HarmonyPostfix]
            public static void Postfix(GameWorld __instance)
            {
                try
                {
                    // ★ 这里的 != null 走的是 UnityEngine.Object 的 op_Inequality，
                    //   也就是 Unity 的假空对象语义 —— 对象已被销毁时会正确地判为 null。
                    //   （见类注释 ②：这正是本插件最需要的地方）
                    if (CachedEnvUI == null) return;

                    var go = CachedEnvUI.gameObject;
                    if (go == null) return;

                    if (!go.activeSelf)
                    {
                        go.SetActive(true);
                        Debug.Log("[备战界面] 已恢复 EnvironmentUI");
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[备战界面] 恢复 EnvironmentUI 时出错: {ex}");
                }
            }
        }
    }
}
