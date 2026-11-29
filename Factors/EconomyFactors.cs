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

	}
}
