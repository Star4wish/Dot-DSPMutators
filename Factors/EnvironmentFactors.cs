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

		// ===== P04 天基轰击 =====
		// 每 80 秒一次齐射：3 轮 × 3 发，落点围绕机甲 8–22 米，5 米内建筑受伤，15 秒预警。
		// 行星护盾（PlanetATField）有能量时优先由护盾承伤。
		// 简化说明：机甲不在行星上时本轮不生成打击（设计原文是「全球随机」），见 DEVLOG。
		private struct OrbitalStrike
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal Vector3 local;

			internal long at;

			internal int damage;
		}

		private const long BarragePeriod = 4800L;

		private const long BarrageWarningTicks = 900L;

		private const int BarrageRounds = 3;

		private const int BarrageShells = 3;

		private const int BarrageBuildingDamage = 1500;

		private const int BarrageMechaDamage = 150;

		private static readonly List<OrbitalStrike> PendingStrikes = new List<OrbitalStrike>();

		private static long nextBarrageTick;

		private static void InstallOrbitalBarrage(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyOrbitalBarrage");
		}

		private static void ApplyOrbitalBarrage()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			long num = (long)(BarragePeriod * EventScale);
			if (num < 120L)
			{
				num = 120L;
			}
			if (nextBarrageTick <= 0L)
			{
				nextBarrageTick = tick + num;
			}
			if (tick >= nextBarrageTick)
			{
				nextBarrageTick = tick + num;
				QueueBarrage(data, tick);
			}
			int[] entities = null;
			for (int i = PendingStrikes.Count - 1; i >= 0; i--)
			{
				OrbitalStrike strike = PendingStrikes[i];
				if (strike.game != data)
				{
					PendingStrikes.RemoveAt(i);
					continue;
				}
				if (tick < strike.at)
				{
					continue;
				}
				PendingStrikes.RemoveAt(i);
				DetonateStrike(strike, ref entities);
			}
		}

		private static void QueueBarrage(GameData data, long tick)
		{
			PlanetFactory factory = data.localPlanet?.factory;
			Player player = data.mainPlayer;
			if (factory == null || player == null)
			{
				return;
			}
			System.Random random = new System.Random((int)tick ^ factory.planetId);
			for (int i = 0; i < BarrageRounds; i++)
			{
				for (int j = 0; j < BarrageShells; j++)
				{
					double num = random.NextDouble() * Math.PI * 2.0;
					float num2 = 8f + (float)random.NextDouble() * 14f;
					Vector3 vector = new Vector3((float)Math.Cos(num) * num2, 0f, (float)Math.Sin(num) * num2);
					PendingStrikes.Add(new OrbitalStrike
					{
						game = data,
						factory = factory,
						local = player.position + vector,
						at = tick + (long)(BarrageWarningTicks * EventScale) + i * 120,
						damage = BarrageBuildingDamage
					});
				}
			}
			UIRealtimeTip.Popup("天基轰击：15 秒后 9 发轨道打击将落在机甲附近。", true, 0);
			if (LogEvents)
			{
				Plugin.Report("P04 天基轰击：排程 9 发，预警 15 秒");
			}
		}

		private static void DetonateStrike(OrbitalStrike strike, ref int[] entities)
		{
			PlanetFactory factory = strike.factory;
			if (factory == null)
			{
				return;
			}
			PlanetATField planetATField = factory.planetATField;
			if (planetATField != null && planetATField.energy > 0L)
			{
				planetATField.energy = Math.Max(0L, planetATField.energy - strike.damage);
				if (LogEvents)
				{
					Plugin.Report("P04 天基轰击：由行星护盾承伤 " + strike.damage);
				}
				return;
			}
			int count = 1;
			int cursor;
			do
			{
				cursor = count;
				int num = factory.GetEntitiesInArea(strike.local, 5f, ref entities, ref count, false);
				for (int i = 0; i < num; i++)
				{
					int num2 = entities[i];
					if (num2 > 0 && num2 < factory.entityPool.Length && factory.entityPool[num2].id == num2)
					{
						Vector3 vector = factory.entityPool[num2].pos - strike.local;
						if (vector.sqrMagnitude <= 25f)
						{
							DamageBuilding(factory, num2, strike.damage);
						}
					}
				}
			}
			while (count > cursor && count < factory.entityCursor);
			Player mainPlayer = GameMain.data?.mainPlayer;
			if (mainPlayer != null && mainPlayer.factory == factory && mainPlayer.isAlive)
			{
				Vector3 vector2 = mainPlayer.position - strike.local;
				if (vector2.sqrMagnitude <= 25f)
				{
					mainPlayer.mecha.TakeDamage(BarrageMechaDamage);
				}
			}
			if (LogEvents)
			{
				Plugin.Report("P04 天基轰击：落点 " + strike.local.ToString("F1") + " 伤害 " + strike.damage);
			}
		}

	}
}
