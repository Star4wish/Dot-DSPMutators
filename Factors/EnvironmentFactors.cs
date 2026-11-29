// 环境词条：P02 永夜、P06 潮汐锁定（草案）、P07 恒星耀斑。
// 设计出处：设计方案 §3 因子清单（P 组）。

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
	internal static partial class FactorHooks
	{
		// P06 潮汐锁定（草案）：自转周期 ×3，公转周期 ×2
		private static void InstallTidal(Harmony h)
		{
			PatchReaders(h, typeof(PlanetData), "Tidal", TidalFactor);
		}

		private static IEnumerable<CodeInstruction> Tidal(IEnumerable<CodeInstruction> input)
		{
			return ScaleReads(input, TidalFactor);
		}

		private static double? TidalFactor(FieldInfo f)
		{
			if (!(f.DeclaringType != typeof(PlanetData)))
			{
				if (!(f.Name == "rotationPeriod"))
				{
					if (!(f.Name == "orbitalPeriod"))
					{
						return null;
					}
					return 2.0;
				}
				return 3.0;
			}
			return null;
		}

		// P02 永夜：光伏发电归零，本地行星呈现永夜
		private static void InstallNight(Harmony h)
		{
			Prefix(h, typeof(PowerGeneratorComponent), "EnergyCap_PV", "SolarOff", typeof(float), typeof(float), typeof(float), typeof(float));
			Transpile(h, typeof(PlanetSimulator), "LateRefresh", "NightSunDir");
			Transpile(h, typeof(PlanetSimulator), "UpdateUniversalPosition", "NightSunDir", typeof(VectorLF3), typeof(Vector3));
		}

		private static bool SolarOff(ref PowerGeneratorComponent __instance, ref long __result)
		{
			__instance.currentStrength = 0f;
			__instance.capacityCurrentTick = (__result = 0L);
			return false;
		}

		private static IEnumerable<CodeInstruction> NightSunDir(IEnumerable<CodeInstruction> input)
		{
			MethodInfo set = Patch.Method(typeof(Material), "SetVector", typeof(string), typeof(Vector4));
			MethodInfo night = Self.GetMethod("SetNightSun", Declared);
			int count = 0;
			foreach (CodeInstruction ins in input)
			{
				if (ins.Calls(set))
				{
					CodeInstruction codeInstruction = new CodeInstruction(OpCodes.Ldarg_0);
					codeInstruction.labels.AddRange(ins.labels);
					ins.labels.Clear();
					yield return codeInstruction;
					ins.opcode = OpCodes.Call;
					ins.operand = night;
					count++;
				}
				yield return ins;
			}
			if (count == 0)
			{
				throw new InvalidOperationException("未找到行星的材质光照设置。");
			}
		}

		private static void SetNightSun(Material material, string property, Vector4 value, PlanetSimulator simulator)
		{
			if (property == "_SunDir" && GameMain.localPlanet != null && simulator.planetData == GameMain.localPlanet && GameMain.mainPlayer != null)
			{
				Vector3 normalized = GameMain.mainPlayer.position.normalized;
				if (normalized.sqrMagnitude > 0.1f)
				{
					value = -normalized;
				}
			}
			material.SetVector(property, value);
		}

		// P07 恒星耀斑：光伏与射线接收器容量 ×2，每 45 分钟 30 秒耀斑
		private static void InstallFlare(Harmony h)
		{
			Postfix(h, typeof(PowerGeneratorComponent), "EnergyCap_PV", "FlareBoostSolar", typeof(float), typeof(float), typeof(float), typeof(float));
			Transpile(h, typeof(PowerGeneratorComponent), "EnergyCap_Gamma_Req", "FlareBoostGamma", typeof(float), typeof(float), typeof(float), typeof(float), typeof(float));
			Postfix(h, typeof(GameLogic), "LogicFrame", "FlareTick");
		}

		private static void FlareBoostSolar(ref PowerGeneratorComponent __instance, ref long __result)
		{
			__instance.capacityCurrentTick = (__result = ScalePositiveLong(__result, 2));
		}

		private static IEnumerable<CodeInstruction> FlareBoostGamma(IEnumerable<CodeInstruction> input)
		{
			List<CodeInstruction> list = input.ToList();
			FieldInfo cap = typeof(PowerGeneratorComponent).GetField("capacityCurrentTick");
			int num = list.FindIndex((CodeInstruction x) => x.opcode == OpCodes.Stfld && object.Equals(x.operand, cap));
			if (num < 0)
			{
				throw new InvalidOperationException("没有找到射线接收器容量。");
			}
			list.InsertRange(num, new CodeInstruction[2]
			{
				new CodeInstruction(OpCodes.Ldc_I4_2),
				new CodeInstruction(OpCodes.Call, Self.GetMethod("ScalePositiveLong", Declared))
			});
			return list;
		}

		private static void FlareTick()
		{
			GameData data = GameMain.data;
			long gameTick = GameMain.gameTick;
			if (data?.factories == null || DSPGame.IsMenuDemo || GameMain.isPaused || gameTick < 162000 || gameTick % 162000 >= 1800 || gameTick % 60 != 0L)
			{
				return;
			}
			if (gameTick % 162000 == 0L)
			{
				UIRealtimeTip.Popup("恒星耀斑：太阳能板和射线接收站正在受损。");
			}
			for (int i = 0; i < data.factoryCount; i++)
			{
				PlanetFactory planetFactory = data.factories[i];
				PowerSystem powerSystem = planetFactory?.powerSystem;
				if (powerSystem?.genPool == null)
				{
					continue;
				}
				for (int j = 1; j < powerSystem.genCursor; j++)
				{
					ref PowerGeneratorComponent reference = ref powerSystem.genPool[j];
					if (reference.id == j && (reference.photovoltaic || reference.gamma) && reference.entityId > 0 && reference.entityId < planetFactory.entityPool.Length)
					{
						ref EntityData reference2 = ref planetFactory.entityPool[reference.entityId];
						if (reference2.id == reference.entityId)
						{
							int num = SkillSystem.HpMaxByModelIndex[reference2.modelIndex];
							DamageBuilding(planetFactory, reference2.id, Math.Max(1, num / 20));
						}
					}
				}
			}
		}

	}
}
