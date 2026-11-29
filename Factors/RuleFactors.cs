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

	}
}
