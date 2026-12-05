// 规则词条：R03 时间压力（黑雾威胁增量与进化经验 ×3）。
// 设计出处：设计方案 §3 因子清单（R 组）。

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
		// R03 时间压力：黑雾威胁增量与进化经验 ×3
		private static void InstallCountdown(Harmony h)
		{
			Prefix(h, typeof(EvolveData), "AddExp", "TripleExp", typeof(int));
			Prefix(h, typeof(EvolveData), "AddExpPoint", "TripleExp", typeof(int));
			Transpile(h, typeof(DFGBaseComponent), "UpdateFactoryThreat", "TripleThreat", typeof(EnemyBuilderComponent).MakeByRefType(), typeof(EAggressiveLevel), typeof(float), typeof(float), typeof(int));
			Transpile(h, typeof(EnemyDFHiveSystem), "DecisionAI", "TripleThreat", typeof(long));
			Transpile(h, typeof(SpaceSector), "AddHiveThreat", "TripleThreat", typeof(int), typeof(int));
			Type type = typeof(EnemyData).MakeByRefType();
			Transpile(h, typeof(SkillSystem), "AddSpaceEnemyHatred", "TripleThreat", typeof(EnemyDFHiveSystem), type, typeof(ETargetType), typeof(int), typeof(int), typeof(int));
			Type[][] array = new Type[2][]
			{
				new Type[2]
				{
					typeof(DFGBaseComponent),
					type
				},
				new Type[3]
				{
					typeof(DFGBaseComponent),
					type,
					typeof(int)
				}
			};
			foreach (Type[] signature in array)
			{
				Transpile(h, typeof(SkillSystem), "AddGroundEnemyThreat", "TripleThreat", signature);
			}
		}

		private static void TripleExp(ref int __0)
		{
			__0 = ScalePositiveInt(__0, 3);
		}

		private static bool ThreatAddition(List<CodeInstruction> list, int i)
		{
			if (i < 1)
			{
				return false;
			}
			CodeInstruction codeInstruction = list[i];
			FieldInfo field = typeof(EvolveData).GetField("threat");
			FieldInfo field2 = typeof(EvolveData).GetField("threatshr");
			bool flag = (codeInstruction.opcode == OpCodes.Call || codeInstruction.opcode == OpCodes.Callvirt) && codeInstruction.operand is MethodInfo methodInfo && methodInfo.DeclaringType == typeof(Interlocked) && methodInfo.Name == "Add";
			bool flag2 = codeInstruction.opcode == OpCodes.Stfld && object.Equals(codeInstruction.operand, field);
			bool flag3 = codeInstruction.opcode == OpCodes.Stind_I4;
			if (!flag && (!(flag2 | flag3) || !(list[i - 1].opcode == OpCodes.Add)))
			{
				return false;
			}
			for (int num = i - 2; num >= Math.Max(0, i - 28); num--)
			{
				if (((list[num].opcode == OpCodes.Ldfld) & flag2) && object.Equals(list[num].operand, field))
				{
					return true;
				}
				if (((list[num].opcode == OpCodes.Ldflda) & flag3) && object.Equals(list[num].operand, field) && num + 2 < i && list[num + 1].opcode == OpCodes.Dup && list[num + 2].opcode == OpCodes.Ldind_I4)
				{
					return true;
				}
				if (((list[num].opcode == OpCodes.Ldflda) & flag) && object.Equals(list[num].operand, field2))
				{
					return true;
				}
			}
			return false;
		}

		private static IEnumerable<CodeInstruction> TripleThreat(IEnumerable<CodeInstruction> input)
		{
			List<CodeInstruction> il = input.ToList();
			MethodInfo triple = Self.GetMethod("TripleThreatValue", Declared);
			int changed = 0;
			for (int i = 0; i < il.Count; i++)
			{
				if ((i + 1 < il.Count && ThreatAddition(il, i + 1) && il[i].opcode == OpCodes.Add && il[i + 1].opcode != OpCodes.Call) || (ThreatAddition(il, i) && il[i].opcode == OpCodes.Call))
				{
					CodeInstruction codeInstruction = new CodeInstruction(OpCodes.Call, triple);
					codeInstruction.labels.AddRange(il[i].labels);
					il[i].labels.Clear();
					changed++;
					yield return codeInstruction;
				}
				yield return il[i];
			}
			if (changed == 0)
			{
				throw new InvalidOperationException("没有找到威胁度增量。");
			}
		}

		private static int TripleThreatValue(int amount)
		{
			return ScalePositiveInt(amount, 3);
		}

		// ===== R04 黑雾馈赠 =====
		// 每 5 游戏分钟在机甲附近投放 1 个黑雾货舱（复用补给舱实体，右键即可领取）。
		// 30 秒内没被拾取则被黑雾吸收：货舱消失，所有存活巢穴的威胁值 +20%。
		private struct GiftDrop
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal int vegeId;

			internal long expires;
		}

		private static readonly List<GiftDrop> Gifts = new List<GiftDrop>();

		private static long nextGiftTick;

		private static void InstallGift(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyGift");
		}

		private static void ApplyGift()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			long num = (long)(18000f * EventScale);
			if (num < 60L)
			{
				num = 60L;
			}
			if (nextGiftTick <= 0L)
			{
				nextGiftTick = tick + num;
			}
			if (tick >= nextGiftTick)
			{
				nextGiftTick = tick + num;
				TryDropGift(data, tick);
			}
			for (int i = Gifts.Count - 1; i >= 0; i--)
			{
				GiftDrop gift = Gifts[i];
				if (gift.game != data)
				{
					Gifts.RemoveAt(i);
					continue;
				}
				if (tick < gift.expires)
				{
					continue;
				}
				Gifts.RemoveAt(i);
				PlanetFactory factory = gift.factory;
				if (factory == null || factory.vegePool == null)
				{
					continue;
				}
				if (gift.vegeId > 0 && gift.vegeId < factory.vegePool.Length && factory.vegePool[gift.vegeId].id == gift.vegeId)
				{
					factory.RemoveVegeWithComponents(gift.vegeId);
					AbsorbGift(data);
					if (LogEvents)
					{
						Plugin.Report("R04 黑雾馈赠：货舱超时未拾取，已被黑雾吸收（威胁 +20%）");
					}
					UIRealtimeTip.Popup("黑雾馈赠：货舱未及时拾取，已被黑雾吸收，威胁上升。", true, 0);
				}
			}
		}

		private static void TryDropGift(GameData data, long tick)
		{
			Player mainPlayer = data.mainPlayer;
			PlanetFactory factory = data.localPlanet?.factory;
			if (mainPlayer == null || factory == null || !mainPlayer.isAlive || mainPlayer.sailing)
			{
				return;
			}
			System.Random random = new System.Random((int)tick ^ factory.planetId ^ 0x47494646);
			int num = TryDropCapsule(factory, mainPlayer.position, false, random);
			if (num <= 0)
			{
				return;
			}
			Gifts.Add(new GiftDrop
			{
				game = data,
				factory = factory,
				vegeId = num,
				expires = tick + (long)(1800f * EventScale)
			});
			if (LogEvents)
			{
				Plugin.Report("R04 黑雾馈赠：货舱已投放（30 秒内拾取）");
			}
			UIRealtimeTip.Popup("黑雾馈赠：货舱已落地，30 秒内右键拾取。", factory.vegePool[num].pos, true, 0);
		}

		// ===== R06 混沌协议 =====
		// 每 10 游戏分钟随机卸下一个已挂载因子，换成另一个未挂载的因子。
		// 文档标注为「周常专用」；本版没有周常入口，因此作为可选因子放进伊卡洛斯池。
		private static long nextChaosTick;

		private static void InstallChaos(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyChaos");
		}

		private static void ApplyChaos()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			long num = (long)(36000f * EventScale);
			if (num < 600L)
			{
				num = 600L;
			}
			if (nextChaosTick <= 0L)
			{
				nextChaosTick = tick + num;
			}
			if (tick >= nextChaosTick)
			{
				nextChaosTick = tick + num;
				if (Plugin.Instance != null)
				{
					Plugin.Instance.ChaosSwap();
				}
			}
		}

		private static void AbsorbGift(GameData data)
		{
			EnemyDFHiveSystem[] array = data.spaceSector?.dfHivesByAstro;
			if (array == null)
			{
				return;
			}
			for (int i = 0; i < array.Length; i++)
			{
				EnemyDFHiveSystem enemyDFHiveSystem = array[i];
				if (enemyDFHiveSystem != null && enemyDFHiveSystem.isAlive)
				{
					enemyDFHiveSystem.evolve.threat += Math.Max(1, enemyDFHiveSystem.evolve.threat / 5);
				}
			}
		}

	}
}
