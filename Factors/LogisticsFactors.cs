// 物流 / 电力词条：L01 物流迟滞、L02 电网超频、L03 燃料饥荒。
// 设计出处：设计方案 §3 因子清单（L 组）。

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
		// L03 燃料饥荒：燃料机容量 ×2，同发电量燃料消耗 ×2
		private static void InstallFuelFamine(Harmony h)
		{
			Postfix(h, typeof(PowerGeneratorComponent), "EnergyCap_Fuel", "FuelCapacity");
			Prefix(h, typeof(PowerGeneratorComponent), "GenEnergyByFuel", "FuelUse", typeof(long), typeof(int[]));
		}

		private static void FuelCapacity(ref PowerGeneratorComponent __instance, ref long __result)
		{
			__instance.capacityCurrentTick = (__result = ScalePositiveLong(__result, 2));
		}

		private static void FuelUse(ref long energy)
		{
			energy = ScalePositiveLong(energy, 2);
		}

		// L01 物流迟滞：运输机/物流船速度 -50%，起降能耗 ×2，塔充电功率 ×2
		private static void InstallLogistics(Harmony h)
		{
			Type typeFromHandle = typeof(StationComponent);
			Prefix(h, typeFromHandle, "InternalTickLocal", "DroneSpeed", typeof(PlanetFactory), typeof(int), typeof(float), typeof(float), typeof(int), typeof(StationComponent[]));
			Transpile(h, typeFromHandle, "InternalTickLocal", "DroneEnergy", typeof(PlanetFactory), typeof(int), typeof(float), typeof(float), typeof(int), typeof(StationComponent[]));
			Prefix(h, typeFromHandle, "InternalTickRemote", "ShipSpeed", typeof(PlanetFactory), typeof(int), typeof(float), typeof(float), typeof(int), typeof(StationComponent[]), typeof(AstroData[]), typeof(VectorLF3).MakeByRefType(), typeof(Quaternion).MakeByRefType(), typeof(bool), typeof(int[]));
			Postfix(h, typeFromHandle, "CalcTripEnergyCost", "ShipEnergy", typeof(double), typeof(float), typeof(bool));
			Postfix(h, typeFromHandle, "SetPCState", "ChargeStation", typeof(PowerConsumerComponent[]));
		}

		private static void DroneSpeed(ref float droneSpeed)
		{
			droneSpeed *= 0.5f;
		}

		private static void ShipSpeed(ref float shipSailSpeed, ref float shipWarpSpeed)
		{
			shipSailSpeed *= 0.5f;
			shipWarpSpeed *= 0.5f;
		}

		private static void ShipEnergy(ref long __result)
		{
			__result = ScalePositiveLong(__result, 2);
		}

		private static void ChargeStation(StationComponent __instance, PowerConsumerComponent[] pcPool)
		{
			if (__instance.energy < __instance.energyMax && __instance.pcId > 0)
			{
				ref PowerConsumerComponent reference = ref pcPool[__instance.pcId];
				reference.requiredEnergy = (__instance.energyPerTick = ScalePositiveLong(reference.requiredEnergy, 2));
			}
		}

		private static IEnumerable<CodeInstruction> DroneEnergy(IEnumerable<CodeInstruction> instructions)
		{
			List<CodeInstruction> list = instructions.ToList();
			int num = 0;
			int num2 = 0;
			foreach (CodeInstruction item in list)
			{
				if (!(item.opcode != OpCodes.Ldc_R8) && item.operand is double num3)
				{
					if (num3 == 800000.0)
					{
						item.operand = 1600000.0;
						num++;
					}
					if (num3 == 20000.0)
					{
						item.operand = 40000.0;
						num2++;
					}
				}
			}
			if (num != 2 || num2 != 2)
			{
				throw new InvalidOperationException($"无人机能耗表达式数量变化：{num} / {num2}");
			}
			return list;
		}

		// L02 电网超频：发电 +50%，每 10 分钟随机一颗行星电网跳闸 30 秒
		private static void InstallGrid(Harmony h)
		{
			Prefix(h, typeof(GameLogic), "LogicFrame", "SelectBlackout");
			Prefix(h, typeof(PowerSystem), "GameTick", "FreezeGrid", typeof(long), typeof(bool), typeof(bool), typeof(int));
			string[] array = new string[2] { "EnergyCap_Fuel", "EnergyCap_GTH" };
			foreach (string original in array)
			{
				Postfix(h, typeof(PowerGeneratorComponent), original, "BoostGrid");
			}
			Postfix(h, typeof(PowerGeneratorComponent), "EnergyCap_Wind", "BoostGrid", typeof(float));
			Postfix(h, typeof(PowerGeneratorComponent), "EnergyCap_PV", "BoostGrid", typeof(float), typeof(float), typeof(float), typeof(float));
			Postfix(h, typeof(PowerGeneratorComponent), "EnergyCap_Gamma", "BoostGrid", typeof(float));
		}

		private static void SelectBlackout()
		{
			GameData data = GameMain.data;
			long gameTick = GameMain.gameTick;
			long num = gameTick / 36000;
			if (gameTick < 36000 || data?.factories == null || DSPGame.IsMenuDemo || gameTick % 36000 >= 1800 || (gridGame == data && gridCycle == num))
			{
				return;
			}
			gridGame = data;
			gridCycle = num;
			List<int> list = new List<int>();
			for (int i = 0; i < data.factoryCount; i++)
			{
				PlanetFactory planetFactory = data.factories[i];
				if (planetFactory?.powerSystem != null && planetFactory.powerSystem.netCursor > 1)
				{
					list.Add(planetFactory.planetId);
				}
			}
			gridPlanet = ((list.Count != 0) ? list[new System.Random((int)num * 1299721 + data.galaxy.seed).Next(list.Count)] : 0);
			if (gridPlanet > 0)
			{
				UIRealtimeTip.Popup("电网超频：一颗行星的电网跳闸，30 秒后恢复。", sound: false);
			}
		}

		private static bool FreezeGrid(PowerSystem __instance, long time)
		{
			if (gridPlanet == 0 || time / 36000 != gridCycle || time % 36000 >= 1800 || __instance.planet.id != gridPlanet || gridGame != __instance.factory.gameData)
			{
				return true;
			}
			int num = __instance.netPool.Length;
			if (__instance.networkServes == null || __instance.networkServes.Length != num)
			{
				__instance.networkServes = new float[num];
			}
			else
			{
				Array.Clear(__instance.networkServes, 0, num);
			}
			if (__instance.networkGenerates == null || __instance.networkGenerates.Length != num)
			{
				__instance.networkGenerates = new float[num];
			}
			else
			{
				Array.Clear(__instance.networkGenerates, 0, num);
			}
			for (int i = 1; i < __instance.netCursor; i++)
			{
				PowerNetwork powerNetwork = __instance.netPool[i];
				if (powerNetwork != null && powerNetwork.id == i)
				{
					powerNetwork.consumerRatio = (powerNetwork.generaterRatio = 0.0);
					powerNetwork.energyServed = (powerNetwork.energyCapacity = (powerNetwork.energyCharge = (powerNetwork.energyDischarge = 0L)));
				}
			}
			FactoryProductionStat factoryProductionStat = GameMain.statistics.production.factoryStatPool[__instance.factory.index];
			lock (factoryProductionStat)
			{
				factoryProductionStat.powerGenRegister = (factoryProductionStat.powerConRegister = (factoryProductionStat.powerDisRegister = (factoryProductionStat.powerChaRegister = (factoryProductionStat.powerExpRegister = 0L))));
			}
			return false;
		}

		private static void BoostGrid(ref PowerGeneratorComponent __instance, ref long __result)
		{
			if (__result > 0)
			{
				long num = __result / 2;
				__instance.capacityCurrentTick = (__result = ((__result > long.MaxValue - num) ? long.MaxValue : (__result + num)));
			}
		}

		// ===== L05 仓储税 =====
		// 每座没有耗电的仓储建筑（仓库、储液罐等）额外挂 1 MW 电力消费者；缺电时按原版电网逻辑停机。
		// 已经有电力消费者的建筑（物流塔、装配机、采矿机等）不重复计税，避免与它们原本的功耗叠加。
		// 消费者挂在实体上（entityPool.powerConId），实体被拆掉后下一次巡检会回收，不泄漏。
		private const long StorageTaxWatts = 1000000L;

		private const int StorageTaxScanTicks = 300;

		private static readonly ConditionalWeakTable<PlanetFactory, Dictionary<int, int>> StorageTaxConsumers = new ConditionalWeakTable<PlanetFactory, Dictionary<int, int>>();

		private static void InstallStorageTax(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyStorageTax");
		}

		private static void ApplyStorageTax()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused || data.factories == null)
			{
				return;
			}
			if (GameMain.gameTick % StorageTaxScanTicks != 0L)
			{
				return;
			}
			for (int i = 0; i < data.factoryCount; i++)
			{
				PlanetFactory factory = data.factories[i];
				PowerSystem powerSystem = factory?.powerSystem;
				if (powerSystem == null || factory.entityPool == null)
				{
					continue;
				}
				Dictionary<int, int> dictionary = StorageTaxConsumers.GetOrCreateValue(factory);
				List<int> list = null;
				foreach (KeyValuePair<int, int> item in dictionary)
				{
					int key = item.Key;
					int value = item.Value;
					bool flag = key > 0 && key < factory.entityPool.Length && factory.entityPool[key].id == key && (factory.entityPool[key].storageId > 0 || factory.entityPool[key].tankId > 0) && value > 0 && value < powerSystem.consumerCursor && powerSystem.consumerPool[value].id == value;
					if (!flag)
					{
						if (value > 0 && value < powerSystem.consumerCursor && powerSystem.consumerPool[value].id == value)
						{
							powerSystem.RemoveConsumerComponent(value);
						}
						if (key > 0 && key < factory.entityPool.Length && factory.entityPool[key].powerConId == value)
						{
							factory.entityPool[key].powerConId = 0;
						}
						if (list == null)
						{
							list = new List<int>();
						}
						list.Add(key);
					}
				}
				if (list != null)
				{
					foreach (int item2 in list)
					{
						dictionary.Remove(item2);
					}
				}
				for (int j = 1; j < factory.entityCursor; j++)
				{
					ref EntityData reference = ref factory.entityPool[j];
					if (reference.id == j && (reference.storageId > 0 || reference.tankId > 0) && reference.powerConId == 0 && !dictionary.ContainsKey(j))
					{
						dictionary[j] = powerSystem.NewConsumerComponent(j, StorageTaxWatts, StorageTaxWatts);
					}
				}
			}
		}

	}
}
