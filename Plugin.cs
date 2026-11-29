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
	[BepInPlugin("dot.dsp.mutators", "DSP 突变因子", "0.2.0")]
	public sealed class Plugin : BaseUnityPlugin
	{
		public const string Id = "dot.dsp.mutators";

		public const string GenesisId = "org.LoShin.GenesisBook";

		public const string GameHash = "ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c";

		private readonly Dictionary<string, Harmony> installed = new Dictionary<string, Harmony>();

		private Harmony lifecycle;

		private Progression progression;

		private ProgressionUi ui;

		internal static Action<string> Report = (string _) =>
		{
		};

		internal static Action<string> Warn = (string _) =>
		{
		};

		private void Awake()
		{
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
			if (!ValidateGame())
			{
				return;
			}
			bool flag = Chainloader.PluginInfos.TryGetValue("org.LoShin.GenesisBook", out var value);
			if (flag && (value.Metadata.Version.Major != 3 || value.Metadata.Version.Minor != 2 || value.Metadata.Version.Build != 4))
			{
				Warn("创世之书版本需要 3.2.4，已跳过突变因子。");
				return;
			}
			if (!flag && Enum.IsDefined(typeof(EVeinType), "Aluminum"))
			{
				Warn("创世之书预加载已生效，但主插件未就绪，已跳过突变因子。");
				return;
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
			}
			catch (Exception data)
			{
				lifecycle.UnpatchSelf();
				progression?.Dispose();
				progression = null;
				Logger.LogError(data);
			}
		}

		private void Update()
		{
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
				if (BitConverter.ToString(sHA.ComputeHash(inputStream)).Replace("-", "").ToLowerInvariant() == "ef314425dade51f529f184f07be136cd3c2660a6a81515603c7226fbe7ab1d8c")
				{
					return true;
				}
				Warn("游戏程序集不匹配 0.10.35.29151，已跳过突变因子。");
			}
			catch (Exception ex)
			{
				Warn("无法核验原版程序集，已跳过突变因子：" + ex.Message);
			}
			return false;
		}

	}
}
