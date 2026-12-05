// DSP 突变因子 —— BepInEx 入口。
//
// 职责：环境校验（原版程序集 SHA256 + 创世之书 3.2.4 兼容判定）、生命周期、
//       按词条逐个挂载 / 卸载独立 Harmony 实例、驱动进度与 UI。
// 设计出处：docs/戴森球计划-异变协议-设计方案.md §5.1 插件结构（Plugin.cs）、§5.2 运行时架构。

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DSPMutators
{
	[BepInDependency("org.LoShin.GenesisBook", BepInDependency.DependencyFlags.SoftDependency)]
	[BepInPlugin("dot.dsp.mutators", "DSP 突变因子", "0.3.0")]
	public sealed class Plugin : BaseUnityPlugin
	{
		public const string Id = "dot.dsp.mutators";

		public const string GenesisId = "org.LoShin.GenesisBook";

		public const string GameHash = "ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c";

		/// <summary>已实测可用的游戏程序集哈希。0.2.0 发布时只认 29151；2026-12 游戏更新后追加了新版。</summary>
		private static readonly string[] SupportedGameHashes = new string[2]
		{
			"ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c",
			"4b7be590d837495f24e1fb15cc4be5363ba9d23bd2b2b396187cf42a47b2c099"
		};

		private readonly Dictionary<string, Harmony> installed = new Dictionary<string, Harmony>();

		private Harmony lifecycle;

		private Progression progression;

		private ProgressionUi ui;

		private bool ignoreMenuDemo;

		internal static Plugin Instance;

		internal static Action<string> Report = (string _) =>
		{
		};

		internal static Action<string> Warn = (string _) =>
		{
		};

		private void Awake()
		{
			Instance = this;
			Report = (string message) =>
			{
				Logger.LogInfo(message);
			};
			Warn = (string message) =>
			{
				Logger.LogWarning(message);
			};
			ConfigEntry<bool> configEntry = Config.Bind("General", "Enabled", defaultValue: true, "Enable Dark Fog and Icarus progression. Existing supply pods can still be opened while disabled.");
			ConfigEntry<bool> configEntry2 = Config.Bind("Draft", "AllowDraftP06", defaultValue: false, "Include the provisional P06 rotation/orbit modifier in Icarus rewards.");
			ConfigEntry<string> configEntry3 = Config.Bind("Dev", "ForceFactors", defaultValue: "", "Debug only: extra factor ids to install at startup regardless of progression (comma separated, e.g. C12,C14). Leave empty for normal play.");
			ConfigEntry<bool> configEntry4 = Config.Bind("Dev", "SkipVersionCheck", defaultValue: false, "Debug only: load even when the game assembly hash does not match the supported version. Use at your own risk.");
			ConfigEntry<bool> configEntry5 = Config.Bind("Dev", "LogEvents", defaultValue: false, "Debug only: log event-factor scheduling / spawning / damage to the BepInEx log.");
			ConfigEntry<float> configEntry6 = Config.Bind("Dev", "EventScale", defaultValue: 1f, "Debug only: scale event periods (1 = normal, 0.02 = 10 minutes becomes 12 seconds).");
			FactorHooks.LogEvents = configEntry5.Value;
			FactorHooks.EventScale = (configEntry6.Value > 0f) ? configEntry6.Value : 1f;
			ConfigEntry<bool> configEntry7 = Config.Bind("Dev", "IgnoreMenuDemo", defaultValue: false, "Debug only: clear DSPGame.IsMenuDemo once a save is actually loaded (needed when the save was auto-loaded from the title screen and the menu-demo flag was left set).");
			ignoreMenuDemo = configEntry7.Value;
			if (configEntry5.Value || configEntry6.Value != 1f || configEntry7.Value)
			{
				Report("调试开关：LogEvents=" + configEntry5.Value + " EventScale=" + configEntry6.Value + " IgnoreMenuDemo=" + configEntry7.Value);
			}
			if (!ValidateGame() && !configEntry4.Value)
			{
				return;
			}
			bool flag = Chainloader.PluginInfos.TryGetValue("org.LoShin.GenesisBook", out var value);
			if (flag && (value.Metadata.Version.Major != 3 || value.Metadata.Version.Minor != 2 || value.Metadata.Version.Build != 4))
			{
				Warn("创世之书版本需要 3.2.4，已跳过突变因子。");
				if (!configEntry4.Value)
				{
					return;
				}
			}
			if (!flag && Enum.IsDefined(typeof(EVeinType), "Aluminum"))
			{
				Warn("创世之书预加载已生效，但主插件未就绪，已跳过突变因子。");
				if (!configEntry4.Value)
				{
					return;
				}
			}
			Report(flag ? "环境：创世之书 3.2.4（可选兼容）" : "环境：原版 DSP");
			lifecycle = new Harmony("dot.dsp.mutators.lifecycle");
			try
			{
				FactorHooks.InstallSupplyInteraction(lifecycle);
				if (!configEntry.Value)
				{
					Report("词条进度已暂停。现有补给舱仍可拆解。");
					return;
				}
				progression = new Progression(configEntry2.Value, ApplyFactor, RemoveFactors);
				Progression.InstallExperienceHooks(lifecycle, progression);
				ui = new ProgressionUi();
				GameMain.onGameEnded += ReleaseWorld;
				Report("黑雾词条按等级解锁。伊卡洛斯每 3 级获得一次词条选择。");
				string forceText = configEntry3.Value;
				if (!string.IsNullOrEmpty(forceText))
				{
					foreach (string raw in forceText.Split(new char[1] { ',' }, StringSplitOptions.RemoveEmptyEntries))
					{
						Catalog.Factor factor = Catalog.Find(raw.Trim());
						if (factor == null)
						{
							Warn("调试强制挂载：未找到词条 " + raw.Trim());
							continue;
						}
						if (ApplyFactor(factor))
						{
							Report("调试强制挂载 " + factor.Id + " " + factor.Name);
						}
					}
				}
			}
			catch (Exception data)
			{
				lifecycle.UnpatchSelf();
				progression?.Dispose();
				progression = null;
				Logger.LogError(data);
			}
		}

		// R06 混沌协议：随机卸掉一个已挂载因子，换成另一个未挂载的因子。
		internal void ChaosSwap()
		{
			List<string> list = new List<string>();
			foreach (string key in installed.Keys)
			{
				if (key != "R06")
				{
					list.Add(key);
				}
			}
			List<string> list2 = new List<string>();
			foreach (string key2 in FactorHooks.Installers.Keys)
			{
				if (!installed.ContainsKey(key2))
				{
					list2.Add(key2);
				}
			}
			if (list.Count == 0 || list2.Count == 0)
			{
				return;
			}
			System.Random random = new System.Random((int)GameMain.gameTick);
			string text = list[random.Next(list.Count)];
			string text2 = list2[random.Next(list2.Count)];
			Harmony harmony = installed[text];
			installed.Remove(text);
			try
			{
				harmony.UnpatchSelf();
			}
			catch (Exception ex)
			{
				Logger.LogError(ex);
			}
			Harmony harmony2 = new Harmony("dot.dsp.mutators." + text2);
			try
			{
				FactorHooks.Installers[text2](harmony2);
				installed.Add(text2, harmony2);
			}
			catch (Exception arg)
			{
				try
				{
					harmony2.UnpatchSelf();
				}
				catch (Exception ex2)
				{
					Logger.LogError(ex2);
				}
				Logger.LogError("混沌协议：挂载 " + text2 + " 失败：" + arg);
				return;
			}
			Report("混沌协议：" + text + " 被替换为 " + text2);
			UIRealtimeTip.Popup("混沌协议：" + text + " 被替换为 " + text2, true, 0);
		}

		private void Update()
		{
			if (ignoreMenuDemo && DSPGame.IsMenuDemo && GameMain.data != null && GameMain.data.localPlanet != null)
			{
				DSPGame.IsMenuDemo = false;
				Warn("调试：存档已加载但 IsMenuDemo 仍为 true，已复位（[Dev] IgnoreMenuDemo）。");
			}
			if (progression != null)
			{
				if (!progression.Update())
				{
					ui.Reset();
				}
				else
				{
					ui.Update(progression);
				}
			}
		}

		private bool ApplyFactor(Catalog.Factor factor)
		{
			if (installed.ContainsKey(factor.Id))
			{
				return true;
			}
			Harmony harmony = new Harmony("dot.dsp.mutators." + factor.Id);
			try
			{
				FactorHooks.Installers[factor.Id](harmony);
				installed.Add(factor.Id, harmony);
				foreach (MethodBase patchedMethod in harmony.GetPatchedMethods())
				{
					string[] array = Harmony.GetPatchInfo(patchedMethod)?.Owners.Where((string x) => !x.StartsWith("dot.dsp.mutators.", StringComparison.Ordinal)).ToArray();
					if (array != null && array.Length != 0)
					{
						Report("补丁共享：" + patchedMethod.DeclaringType?.Name + "." + patchedMethod.Name + " | " + string.Join(", ", array));
					}
				}
				Report("已挂载 " + factor.Id + " " + factor.Name);
				return true;
			}
			catch (Exception arg)
			{
				installed.Remove(factor.Id);
				try
				{
					harmony.UnpatchSelf();
				}
				catch (Exception data)
				{
					Logger.LogError(data);
				}
				Logger.LogError($"{factor.Id} {factor.Name} 补丁失败：{arg}");
				return false;
			}
		}

		private void RemoveFactors()
		{
			foreach (Harmony value in installed.Values)
			{
				try
				{
					value.UnpatchSelf();
				}
				catch (Exception data)
				{
					Logger.LogError(data);
				}
			}
			installed.Clear();
		}

		private void ReleaseWorld()
		{
			ui?.Reset();
			progression?.ReleaseWorld();
		}

		private void OnDestroy()
		{
			GameMain.onGameEnded -= ReleaseWorld;
			ui?.Dispose();
			progression?.Dispose();
			lifecycle?.UnpatchSelf();
		}

		private bool ValidateGame()
		{
			try
			{
				using SHA256 sHA = SHA256.Create();
				using FileStream inputStream = File.OpenRead(Path.Combine(Paths.ManagedPath, "Assembly-CSharp.dll"));
				string text = BitConverter.ToString(sHA.ComputeHash(inputStream)).Replace("-", "").ToLowerInvariant();
				if (Array.IndexOf(SupportedGameHashes, text) >= 0)
				{
					return true;
				}
				Warn("游戏程序集不匹配 0.10.35.29151，已跳过突变因子。实际 SHA256=" + text + "（可在 Dev/SkipVersionCheck 下强制加载用于调试）");
			}
			catch (Exception ex)
			{
				Warn("无法核验原版程序集，已跳过突变因子：" + ex.Message);
			}
			return false;
		}

	}
}
