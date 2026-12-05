// 经济词条：E01 贫矿协议。
// 采集速度 -50%；补给舱投放见 Supply/SupplyCapsule.cs（与 R05 轨道补给共用同一套胶囊机制）。
// 设计出处：设计方案 §4.1 贫矿协议（E01）。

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
		// E01 贫矿协议：矿脉采集速度 -50%
		private static void InstallLeanVeins(Harmony h)
		{
			Prefix(h, typeof(MinerComponent), "InternalUpdate", "SlowVeinMining", typeof(PlanetFactory), typeof(VeinData[]), typeof(float), typeof(float), typeof(float), typeof(int[]));
			Postfix(h, typeof(GameLogic), "LogicFrame", "LeanCacheTick");
		}

		private static void SlowVeinMining(ref MinerComponent __instance, ref float miningSpeed)
		{
			if (__instance.type == EMinerType.Vein)
			{
				miningSpeed *= 0.5f;
			}
		}

		// ===== E04 矿脉嬗变 =====
		// 每 30 游戏分钟随机挑一处「有矿机的矿簇」，把它的产物换成同级另一种资源，持续 10 分钟。
		// 矿机在 productCount < 50 时会重新读取 vein.productId，因此只改矿脉字段就能让产物在下一个
		// 采矿周期自然切换，不需要逐个改 MinerComponent。
		// 只处理固体矿（铁/铜/硅/钛/石/煤 + 稀有矿），石油与火冰有专属采矿逻辑，不参与嬗变。
		private const long TransmutePeriod = 108000L;

		private const long TransmuteDuration = 36000L;

		private struct VeinChange
		{
			internal int veinId;

			internal int original;
		}

		private sealed class Transmutation
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal long expires;

			internal readonly List<VeinChange> changes = new List<VeinChange>();
		}

		private static readonly EVeinType[][] SolidTiers = new EVeinType[2][]
		{
			new EVeinType[4] { EVeinType.Iron, EVeinType.Copper, EVeinType.Stone, EVeinType.Coal },
			new EVeinType[8] { EVeinType.Silicium, EVeinType.Titanium, EVeinType.Diamond, EVeinType.Fractal, EVeinType.Crysrub, EVeinType.Grat, EVeinType.Bamboo, EVeinType.Mag }
		};

		private static Transmutation activeTransmutation;

		private static long nextTransmuteTick;

		private static void InstallVeinTransmute(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyVeinTransmute");
		}

		private static void ApplyVeinTransmute()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			if (nextTransmuteTick <= 0L)
			{
				nextTransmuteTick = tick + TransmutePeriod;
			}
			if (activeTransmutation != null && (tick >= activeTransmutation.expires || activeTransmutation.game != data))
			{
				RestoreTransmutation();
			}
			if (tick < nextTransmuteTick)
			{
				return;
			}
			nextTransmuteTick = tick + TransmutePeriod;
			TryBeginTransmutation(data, tick);
		}

		private static void TryBeginTransmutation(GameData data, long tick)
		{
			PlanetFactory factory = data.localPlanet?.factory;
			if (factory == null || factory.veinPool == null)
			{
				return;
			}
			List<int> groups = new List<int>();
			List<EVeinType> types = new List<EVeinType>();
			for (int i = 1; i < factory.veinCursor; i++)
			{
				ref VeinData reference = ref factory.veinPool[i];
				if (reference.id != i || reference.minerCount <= 0 || IndexOfTier(reference.type) < 0 || groups.Contains(reference.groupIndex))
				{
					continue;
				}
				groups.Add(reference.groupIndex);
				types.Add(reference.type);
			}
			if (groups.Count == 0)
			{
				return;
			}
			System.Random random = new System.Random((int)tick ^ data.galaxy.seed ^ factory.planetId);
			int num = random.Next(groups.Count);
			int num2 = groups[num];
			EVeinType eVeinType = PickOther(IndexOfTier(types[num]), types[num], random);
			int num3 = ProductOf(eVeinType);
			if (num3 <= 0)
			{
				return;
			}
			Transmutation transmutation = new Transmutation
			{
				game = data,
				factory = factory,
				expires = tick + TransmuteDuration
			};
			for (int j = 1; j < factory.veinCursor; j++)
			{
				ref VeinData reference2 = ref factory.veinPool[j];
				if (reference2.id == j && reference2.groupIndex == num2)
				{
					transmutation.changes.Add(new VeinChange
					{
						veinId = j,
						original = reference2.productId
					});
					reference2.productId = num3;
				}
			}
			activeTransmutation = transmutation;
			UIRealtimeTip.Popup("矿脉嬗变：一处矿簇的产物被临时改写，持续 10 分钟。", false, 0);
		}

		private static void RestoreTransmutation()
		{
			Transmutation transmutation = activeTransmutation;
			activeTransmutation = null;
			if (transmutation == null)
			{
				return;
			}
			PlanetFactory factory = transmutation.factory;
			if (factory == null || factory.veinPool == null)
			{
				return;
			}
			foreach (VeinChange change in transmutation.changes)
			{
				if (change.veinId > 0 && change.veinId < factory.veinCursor)
				{
					ref VeinData reference = ref factory.veinPool[change.veinId];
					if (reference.id == change.veinId)
					{
						reference.productId = change.original;
					}
				}
			}
		}

		private static int IndexOfTier(EVeinType type)
		{
			for (int i = 0; i < SolidTiers.Length; i++)
			{
				for (int j = 0; j < SolidTiers[i].Length; j++)
				{
					if (SolidTiers[i][j] == type)
					{
						return i;
					}
				}
			}
			return -1;
		}

		private static EVeinType PickOther(int tier, EVeinType current, System.Random random)
		{
			EVeinType[] array = SolidTiers[tier];
			int num = 0;
			for (int i = 0; i < array.Length; i++)
			{
				if (array[i] != current && ProductOf(array[i]) > 0)
				{
					num++;
				}
			}
			if (num == 0)
			{
				return current;
			}
			int num2 = random.Next(num);
			for (int j = 0; j < array.Length; j++)
			{
				if (array[j] != current && ProductOf(array[j]) > 0)
				{
					if (num2-- == 0)
					{
						return array[j];
					}
				}
			}
			return current;
		}

		private static int ProductOf(EVeinType type)
		{
			VeinProto veinProto = ((ProtoSet<VeinProto>)(object)LDB.veins).Select((int)type);
			return (veinProto != null) ? veinProto.MiningItem : 0;
		}

	}
}
