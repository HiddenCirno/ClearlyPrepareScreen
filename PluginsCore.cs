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
    ///  上一次「补丁挂载成功但毫无效果」的教训 —— 两条，都记在这里
    ///
    ///  ① **静默 early return**。上一版 Postfix 里有三个 `return` 是不打日志的：
    ///         if (found == null) return;
    ///         if (envUI == null) return;
    ///         if (go == null) return;
    ///     结果实机「什么都没发生、日志一行没有」，完全无法定位是
    ///     「补丁没触发」还是「触发了但没找到对象」。
    ///     ⇒ 现在**每个分支都必须留下痕迹**。
    ///
    ///  ② **`MatchmakerFinalCountdown` 有两个 `Show` 重载**：
    ///         Show(FinalCountdownScreenController)          public virtual  ← 框架入口
    ///         Show(Profile, Il2CppSystem.DateTime)          private         ← 内部数据入口
    ///     上一版只挂了后者。若游戏实际走的是公开虚方法那条路，补丁就永远不会触发。
    ///     ⇒ 现在**两个都挂**（Postfix 幂等，重复执行无害）。
    ///
    ///  ③ 诊断用 `FindObjectsOfType(Type, true)`（**含未激活**）——
    ///     若 EnvironmentUI 存在但处于 inactive，单靠 FindObjectOfType 是找不到的，
    ///     而那正好会解释「找不到对象」。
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
            /// <summary>
            /// 把 MatchmakerFinalCountdown 上**所有**叫 Show 的重载都挂上，
            /// 不按参数类型匹配 —— 5.0 里第二个参数是 Il2CppSystem.DateTime，
            /// 拿 System.DateTime 去匹配必然落空。
            /// </summary>
            private static IEnumerable<MethodBase> TargetMethods()
            {
                var found = new List<MethodBase>();
                foreach (var m in AccessTools.GetDeclaredMethods(typeof(MatchmakerFinalCountdown)))
                {
                    if (m.Name == "Show") found.Add(m);
                }

                if (found.Count == 0)
                {
                    throw new MissingMethodException("MatchmakerFinalCountdown.Show 未找到");
                }

                foreach (var m in found)
                {
                    Debug.Log($"[备战界面] 将挂钩 Show({m.GetParameters().Length} 参数)");
                }
                return found;
            }

            [HarmonyPostfix]
            static void Postfix(MethodBase __originalMethod)
            {
                // ★ 第一行就留痕：能区分「补丁没触发」和「触发了但后面失败」
                Debug.Log($"[备战界面] Show 被调用（{__originalMethod?.GetParameters().Length} 参数重载）");

                try
                {
                    // 诊断：先按「含未激活」查一遍，看看 EnvironmentUI 到底存不存在
                    var all = UnityEngine.Object.FindObjectsOfType(
                        Il2CppType.Of<EnvironmentUI>(), true);
                    Debug.Log($"[备战界面] EnvironmentUI 实例总数（含未激活）= {all?.Length ?? -1}");

                    if (all != null)
                    {
                        for (int i = 0; i < all.Length && i < 4; i++)
                        {
                            var o = all[i];
                            if (o == null) { Debug.Log($"[备战界面]   #{i} <null>"); continue; }
                            var c = o.TryCast<EnvironmentUI>();
                            var g = c?.gameObject;
                            Debug.Log($"[备战界面]   #{i} '{g?.name}' active={g?.activeSelf} " +
                                      $"activeInHierarchy={g?.activeInHierarchy}");
                        }
                    }

                    // 正式逻辑：只对【激活】的那个动手（与原版语义一致）
                    var found = UnityEngine.Object.FindObjectOfType(Il2CppType.Of<EnvironmentUI>());
                    if (found == null)
                    {
                        Debug.LogWarning("[备战界面] FindObjectOfType<EnvironmentUI> 返回空 " +
                                         "（上面若有实例但 active=False，就是它没被激活）");
                        return;
                    }

                    var envUI = found.TryCast<EnvironmentUI>();
                    if (envUI == null)
                    {
                        Debug.LogWarning("[备战界面] TryCast<EnvironmentUI> 失败");
                        return;
                    }

                    var go = envUI.gameObject;
                    if (go == null)
                    {
                        Debug.LogWarning("[备战界面] EnvironmentUI.gameObject 为空");
                        return;
                    }

                    if (go.activeSelf)
                    {
                        CachedEnvUI = envUI;
                        go.SetActive(false);
                        Debug.Log("[备战界面] ★ 已隐藏 EnvironmentUI（备战界面背景）");
                    }
                    else
                    {
                        Debug.Log("[备战界面] EnvironmentUI 本来就是隐藏的，无需处理");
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
                var m = AccessTools.Method(typeof(GameWorld), "OnGameStarted");
                if (m == null) throw new MissingMethodException("GameWorld.OnGameStarted 未找到");
                return m;
            }

            [HarmonyPostfix]
            public static void Postfix(GameWorld __instance)
            {
                try
                {
                    if (CachedEnvUI == null)
                    {
                        // 也留痕：说明这次战局全程没隐藏过背景
                        Debug.Log("[备战界面] 进战局，但本次没有隐藏过 EnvironmentUI（无需恢复）");
                        return;
                    }

                    var go = CachedEnvUI.gameObject;
                    if (go == null)
                    {
                        Debug.LogWarning("[备战界面] 缓存的 EnvironmentUI 已失效");
                        CachedEnvUI = null;
                        return;
                    }

                    if (!go.activeSelf)
                    {
                        go.SetActive(true);
                        Debug.Log("[备战界面] ★ 已恢复 EnvironmentUI");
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
