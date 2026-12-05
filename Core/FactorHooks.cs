// 词条挂钩基础设施（对应设计文档 §5.1 Factors/ 与 Patches/ 的公共部分）。
//
// 内容：
//   1. 共享运行时状态：自爆队列、相位屏障表、隐匿面板表、电网跳闸周期；
//   2. Harmony 安装表 Installers：词条 ID -> 安装器；
//   3. IL 重写工具：Callback / Prefix / Postfix / Transpile / PatchReaders / ScaleReads；
//   4. 数值缩放工具与建筑伤害入口（C06 自爆与 P07 耀斑共用）。
//
// 设计原则（文档 §5.2）：Harmony 热路径只读预计算值，不加锁、不分配、不生成实体；
// 需要主线程的副作用（爆炸、掉落）统一排队到 GameLogic.LogicFrame 里处理。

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
		private struct Explosion
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal Vector3 local;

			internal VectorLF3 universal;

			internal int damage;
		}

		private sealed class Barrier
		{
			internal bool triggered;

			internal long expires;

			internal int remaining;
		}

		private sealed class HiddenGroup
		{
			internal readonly List<GameObject> active = new List<GameObject>();
		}

		private static readonly ConcurrentQueue<Explosion> Detonations = new ConcurrentQueue<Explosion>();

		internal static readonly Dictionary<string, Action<Harmony>> Installers = new Dictionary<string, Action<Harmony>>
		{
			["E01"] = InstallLeanVeins,
			["C04"] = InstallBarrier,
			["C06"] = InstallDetonation,
			["C10"] = InstallOverwatch,
			["C15"] = InstallRaiders,
			["L01"] = InstallLogistics,
			["L02"] = InstallGrid,
			["L03"] = InstallFuelFamine,
			["M01"] = InstallStarFog,
			["M02"] = InstallMyopia,
			["M03"] = InstallOverdrive,
			["M05"] = InstallDoubleEdged,
			["P02"] = InstallNight,
			["P06"] = InstallTidal,
			["P07"] = InstallFlare,
			["R03"] = InstallCountdown,
			["R05"] = InstallSupply,
			["C19"] = InstallUnseen,
			["C12"] = InstallBaseNuke,
			["C14"] = InstallScorch,
			["E04"] = InstallVeinTransmute,
			["L05"] = InstallStorageTax,
			["C09"] = InstallRevive,
			["P04"] = InstallOrbitalBarrage,
			["C01"] = InstallParatroops,
			["C02"] = InstallRebirth,
			["C05"] = InstallPlague,
			["M06"] = InstallShockSlow,
			["C07"] = InstallAdaptiveArmor,
			["R04"] = InstallGift,
			["C18"] = InstallRift,
			["C17"] = InstallReviver,
			["E02"] = InstallCrystalShield,
			["C03"] = InstallGrudge,
			["R06"] = InstallChaos,
			["C08"] = InstallStormHero,
			["C11"] = InstallKamikaze,
			["R07"] = InstallRequisition,
			["C13"] = InstallCounterfire,
			["C16"] = InstallEvolution
		};

		private static readonly Type Self = typeof(FactorHooks);

		/// <summary>调试开关：把事件类因子的排程/落地/伤害写进日志（[Dev] LogEvents）。</summary>
		internal static bool LogEvents;

		/// <summary>调试用事件周期缩放（[Dev] EventScale，1 为正常速度；0.02 表示 10 分钟压缩成 12 秒）。</summary>
		internal static float EventScale = 1f;

		private static readonly BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

		private static readonly Type Target = typeof(SkillTarget).MakeByRefType();

		private static readonly Type LocalTarget = typeof(SkillTargetLocal).MakeByRefType();

		private const long GridPeriod = 36000L;

		private const long GridDuration = 1800L;

		private static GameData gridGame;

		private static long gridCycle = -1L;

		private static int gridPlanet;

		private static readonly ConditionalWeakTable<object, ConcurrentDictionary<int, Barrier>> Barriers = new ConditionalWeakTable<object, ConcurrentDictionary<int, Barrier>>();

		private static readonly ConditionalWeakTable<ManualBehaviour, HiddenGroup> FogGroups = new ConditionalWeakTable<ManualBehaviour, HiddenGroup>();

		private const byte SupplyCapsuleFlag = 64;

		private const byte LeanCapsuleFlag = 32;

		private static HarmonyMethod Callback(string name)
		{
			HarmonyMethod harmonyMethod = new HarmonyMethod(Self.GetMethod(name, Declared) ?? throw new MissingMethodException(Self.Name, name));
			harmonyMethod.after = new string[1] { "org.LoShin.GenesisBook" };
			return harmonyMethod;
		}

		private static void Prefix(Harmony h, Type type, string original, string callback, params Type[] signature)
		{
			h.Patch(Patch.Method(type, original, signature), Callback(callback));
		}

		private static void Postfix(Harmony h, Type type, string original, string callback, params Type[] signature)
		{
			h.Patch(Patch.Method(type, original, signature), null, Callback(callback));
		}

		private static void Transpile(Harmony h, Type type, string original, string callback, params Type[] signature)
		{
			h.Patch(Patch.Method(type, original, signature), null, null, Callback(callback));
		}

		private static IEnumerable<CodeInstruction> ScaleReads(IEnumerable<CodeInstruction> input, Func<FieldInfo, double?> factor, bool require = true)
		{
			int changed = 0;
			foreach (CodeInstruction ins in input)
			{
				yield return ins;
				if (ins.opcode != OpCodes.Ldfld || !(ins.operand is FieldInfo fieldInfo))
				{
					continue;
				}
				double? num = factor(fieldInfo);
				if (!num.HasValue)
				{
					continue;
				}
				changed++;
				if (fieldInfo.FieldType == typeof(float))
				{
					yield return new CodeInstruction(OpCodes.Ldc_R4, (float)num.Value);
				}
				else
				{
					if (!(fieldInfo.FieldType == typeof(double)))
					{
						if (fieldInfo.FieldType == typeof(int))
						{
							if (num.Value != 0.8)
							{
								throw new InvalidOperationException(fieldInfo.Name);
							}
							yield return new CodeInstruction(OpCodes.Call, Self.GetMethod("ShorterInterval", Declared));
							continue;
						}
						throw new InvalidOperationException(fieldInfo.ToString());
					}
					yield return new CodeInstruction(OpCodes.Ldc_R8, num.Value);
				}
				yield return new CodeInstruction(OpCodes.Mul);
			}
			if (require && changed == 0)
			{
				throw new InvalidOperationException("没有匹配到已核对的读取指令。");
			}
		}

		private static int ShorterInterval(int ticks)
		{
			if (ticks > 1)
			{
				return Math.Max(1, (int)Math.Round((double)ticks * 0.8));
			}
			return ticks;
		}

		private static int ScalePositiveInt(int value, int multiplier)
		{
			if (value > 0)
			{
				return (int)Math.Min((long)value * (long)multiplier, 536870911L);
			}
			return value;
		}

		private static long ScalePositiveLong(long value, int multiplier)
		{
			if (value > 0)
			{
				return Math.Min(value, long.MaxValue / multiplier) * multiplier;
			}
			return value;
		}

		private static void PatchReaders(Harmony h, Type type, string callback, Func<FieldInfo, double?> factor)
		{
			int num = 0;
			MethodInfo[] methods = type.GetMethods(Declared);
			foreach (MethodInfo methodInfo in methods)
			{
				if (!methodInfo.ContainsGenericParameters && methodInfo.GetMethodBody() != null && PatchProcessor.GetOriginalInstructions(methodInfo).Any((CodeInstruction x) => x.opcode == OpCodes.Ldfld && x.operand is FieldInfo arg && factor(arg).HasValue))
				{
					h.Patch(methodInfo, null, null, Callback(callback));
					num++;
				}
			}
			if (num == 0)
			{
				throw new InvalidOperationException(type.Name + " 没有匹配的目标方法。");
			}
		}

		// 建筑伤害入口：走 SkillSystem 战斗系统，C06 自爆与 P07 耀斑共用
		private static void DamageBuilding(PlanetFactory factory, int id, int damage)
		{
			SkillTargetLocal target = new SkillTargetLocal
			{
				type = ETargetType.None,
				id = id
			};
			SkillTargetLocal caster = default;
			factory.skillSystem.DamageGroundObjectByLocalCaster(factory, damage, 1, ref target, ref caster);
		}

	}
}
