// 战斗 / 黑雾词条：C15 超频突袭、C06 临界自爆、C10 超视距、C04 相位屏障、C19 隐匿行军。
// 这组同时覆盖黑雾单位（地面 EnemyUnitComponent / 太空 SpaceSector）与建筑/机甲受伤入口。
// 设计出处：设计方案 §3 因子清单（C 组）、§5.4 伤害与死亡挂钩点。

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
		// C06 临界自爆：单位被击毁后 2 米内自爆，伤害 = 最大生命 30%
		private static void InstallDetonation(Harmony h)
		{
			Type type = typeof(CombatStat).MakeByRefType();
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "QueueGroundExplosion", typeof(int), type);
			Prefix(h, typeof(SpaceSector), "KillEnemyFinal", "QueueSpaceExplosion", typeof(int), type);
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyDetonations");
		}

		private static void QueueGroundExplosion(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			if (enemyId > 0 && enemyId < __instance.enemyPool.Length && combatStat.hpMax > 0)
			{
				ref EnemyData reference = ref __instance.enemyPool[enemyId];
				if (reference.id == enemyId && reference.unitId > 0)
				{
					Detonations.Enqueue(new Explosion
					{
						game = __instance.gameData,
						factory = __instance,
						local = reference.pos,
						damage = (int)((long)combatStat.hpMax * 3L / 10)
					});
				}
			}
		}

		private static void QueueSpaceExplosion(SpaceSector __instance, int enemyId, ref CombatStat combatStat)
		{
			if (enemyId <= 0 || enemyId >= __instance.enemyPool.Length || combatStat.hpMax <= 0)
			{
				return;
			}
			ref EnemyData reference = ref __instance.enemyPool[enemyId];
			if (reference.id == enemyId && reference.unitId > 0 && reference.positionIsValid)
			{
				SkillTarget obj = new SkillTarget
				{
					type = ETargetType.Enemy,
					id = enemyId,
					astroId = reference.astroId
				};
				GameData gameData = __instance.gameData;
				if (__instance.skillSystem != null && __instance.skillSystem.GetObjectUPosition(ref obj, out var upos))
				{
					Detonations.Enqueue(new Explosion
					{
						game = gameData,
						universal = upos,
						damage = (int)((long)combatStat.hpMax * 3L / 10)
					});
				}
			}
		}

		// 主线程结算自爆伤害（C06）
		private static void ApplyDetonations()
		{
			GameData data = GameMain.data;
			Player player = data?.mainPlayer;
			if (DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			int[] ids = null;
			Explosion result;
			while (Detonations.TryDequeue(out result))
			{
				if (data != result.game || result.damage <= 0 || data == null)
				{
					continue;
				}
				if (result.factory != null)
				{
					PlanetFactory factory = result.factory;
					int cursor = 1;
					int num;
					do
					{
						num = cursor;
						int entitiesInArea = factory.GetEntitiesInArea(result.local, 2f, ref ids, ref cursor, ignoreAltitude: false);
						for (int i = 0; i < entitiesInArea; i++)
						{
							int num2 = ids[i];
							if (num2 > 0 && num2 < factory.entityPool.Length && factory.entityPool[num2].id == num2 && (factory.entityPool[num2].pos - result.local).sqrMagnitude <= 4f)
							{
								DamageBuilding(factory, num2, result.damage);
							}
						}
					}
					while (cursor > num && cursor < factory.entityCursor);
					if (player?.factory == factory && player.isAlive && (player.position - result.local).sqrMagnitude <= 4f)
					{
						player.mecha.TakeDamage(result.damage);
					}
				}
				else if (player != null && player.isAlive && player.sailing && (player.uPosition - result.universal).sqrMagnitude <= 4.0)
				{
					player.mecha.TakeDamage(result.damage);
				}
			}
		}

		private static double? EnemyRange(FieldInfo f)
		{
			if (!(f.DeclaringType == typeof(PrefabDesc)) || !(f.Name == "unitSensorRange"))
			{
				if (!(f.DeclaringType == typeof(PrefabDesc)) || !f.Name.StartsWith("unitAttackRange", StringComparison.Ordinal))
				{
					return null;
				}
				return 1.5;
			}
			return 2.0;
		}

		private static double? EnemySpeed(FieldInfo f)
		{
			if (f.DeclaringType != typeof(PrefabDesc))
			{
				return null;
			}
			if (f.Name == "unitMaxMovementSpeed" || f.Name == "unitMarchMovementSpeed")
			{
				return 1.5;
			}
			if (!f.Name.StartsWith("unitAttackInterval", StringComparison.Ordinal))
			{
				return null;
			}
			return 0.8;
		}

		private static double? EnemyTurretSense(FieldInfo f)
		{
			if (!(f.DeclaringType == typeof(DFGTurretComponent)) || !(f.Name == "sensorRange"))
			{
				return null;
			}
			return 2.0;
		}

		// C10 超视距：黑雾武器射程 +50%，索敌距离 +100%
		private static void InstallOverwatch(Harmony h)
		{
			PatchReaders(h, typeof(EnemyUnitComponent), "OverwatchUnits", EnemyRange);
			PatchReaders(h, typeof(DFGTurretComponent), "OverwatchTurretSense", EnemyTurretSense);
			Postfix(h, typeof(DFGTurretComponent), "get_realAttactRange", "OverwatchTurretRange");
		}

		private static IEnumerable<CodeInstruction> OverwatchUnits(IEnumerable<CodeInstruction> input)
		{
			return ScaleReads(input, EnemyRange);
		}

		private static IEnumerable<CodeInstruction> OverwatchTurretSense(IEnumerable<CodeInstruction> input)
		{
			return ScaleReads(input, EnemyTurretSense);
		}

		private static void OverwatchTurretRange(ref float __result)
		{
			__result *= 1.5f;
		}

		// C15 超频突袭：移速 +50%，攻击间隔 -20%，新进入战斗单位生命 -20%
		private static void InstallRaiders(Harmony h)
		{
			PatchReaders(h, typeof(EnemyUnitComponent), "RaidersSpeed", EnemySpeed);
			Transpile(h, typeof(SkillSystem), "DamageObject", "RaidersSpaceHp", typeof(int), typeof(int), Target, Target);
			Transpile(h, typeof(SkillSystem), "DamageGroundObjectByLocalCaster", "RaidersGroundHp", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, LocalTarget);
			Transpile(h, typeof(SkillSystem), "DamageGroundObjectByRemoteCaster", "RaidersGroundHp", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, Target);
		}

		private static IEnumerable<CodeInstruction> RaidersSpaceHp(IEnumerable<CodeInstruction> input)
		{
			return RaidersHp(input);
		}

		private static IEnumerable<CodeInstruction> RaidersGroundHp(IEnumerable<CodeInstruction> input)
		{
			return RaidersHp(input);
		}

		private static IEnumerable<CodeInstruction> RaidersHp(IEnumerable<CodeInstruction> input)
		{
			List<CodeInstruction> list = input.ToList();
			FieldInfo field = typeof(EnemyData).GetField("modelIndex");
			FieldInfo field2 = typeof(EnemyData).GetField("unitId");
			FieldInfo max = typeof(CombatStat).GetField("hpMax");
			FieldInfo field3 = typeof(SkillSystem).GetField("HpMaxByModelIndex");
			for (int i = 0; i + 3 < list.Count; i++)
			{
				if (!(list[i].opcode != OpCodes.Ldsfld) && object.Equals(list[i].operand, field3) && !(list[i + 2].opcode != OpCodes.Ldfld) && object.Equals(list[i + 2].operand, field))
				{
					int num = list.FindIndex(i + 3, (CodeInstruction x) => x.opcode == OpCodes.Stfld && object.Equals(x.operand, max));
					if (num < 0 || num - i > 20)
					{
						break;
					}
					list.InsertRange(num, new CodeInstruction[3]
					{
						new CodeInstruction(list[i + 1].opcode, list[i + 1].operand),
						new CodeInstruction(OpCodes.Ldfld, field2),
						new CodeInstruction(OpCodes.Call, Self.GetMethod("RaidersUnitHp", Declared))
					});
					return list;
				}
			}
			throw new InvalidOperationException("没有找到黑雾单位初始生命值。");
		}

		private static int RaidersUnitHp(int hp, int unit)
		{
			if (unit <= 0)
			{
				return hp;
			}
			return Math.Max(1, (int)((long)hp * 4L / 5));
		}

		private static IEnumerable<CodeInstruction> RaidersSpeed(IEnumerable<CodeInstruction> input)
		{
			return ScaleReads(input, EnemySpeed);
		}

		// C19 隐匿行军：隐藏原版黑雾威胁与袭击方向提示
		private static void InstallUnseen(Harmony h)
		{
			Type[] array = new Type[2]
			{
				typeof(UIDarkFogMonitor),
				typeof(UIDarkFogAssaultTip)
			};
			foreach (Type type in array)
			{
				Prefix(h, type, "Determine", "HideThreatPanel");
				Prefix(h, type, "_OnUpdate", "HideThreatPanel");
			}
		}

		private static bool HideThreatPanel(ManualBehaviour __instance)
		{
			if (__instance.gameObject.activeSelf)
			{
				__instance.gameObject.SetActive(value: false);
			}
			return false;
		}

		// C04 相位屏障：首次非致命受伤获得 5 秒护盾，吸收 100 + 等级×50
		private static void InstallBarrier(Harmony h)
		{
			Transpile(h, typeof(SkillSystem), "DamageObject", "BarrierSpace", typeof(int), typeof(int), Target, Target);
			Transpile(h, typeof(SkillSystem), "DamageGroundObjectByLocalCaster", "BarrierGround", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, LocalTarget);
			Transpile(h, typeof(SkillSystem), "DamageGroundObjectByRemoteCaster", "BarrierGround", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, Target);
			Prefix(h, typeof(PlanetFactory), "RemoveEnemyWithComponents", "RemoveBarrier", typeof(int));
			Prefix(h, typeof(SpaceSector), "RemoveEnemyWithComponents", "RemoveBarrier", typeof(int));
		}

		private static void RemoveBarrier(object __instance, int id)
		{
			if (Barriers.TryGetValue(__instance, out var value))
			{
				value.TryRemove(id, out var _);
			}
		}

		private static IEnumerable<CodeInstruction> BarrierGround(IEnumerable<CodeInstruction> input)
		{
			return AddBarrierDamage(input, isSpace: false);
		}

		private static IEnumerable<CodeInstruction> BarrierSpace(IEnumerable<CodeInstruction> input)
		{
			return AddBarrierDamage(input, isSpace: true);
		}

		private static IEnumerable<CodeInstruction> AddBarrierDamage(IEnumerable<CodeInstruction> input, bool isSpace)
		{
			List<CodeInstruction> list = input.ToList();
			FieldInfo statField = typeof(EnemyData).GetField("combatStatId");
			FieldInfo levelField = typeof(EvolveData).GetField("level");
			int num = list.FindIndex((CodeInstruction ins) => ins.opcode == OpCodes.Ldfld && object.Equals(ins.operand, statField));
			if (num < 1)
			{
				throw new InvalidOperationException("未找到黑雾 HP 运算入口。");
			}
			int num2 = list.FindLastIndex(num - 1, (CodeInstruction ins) => ins.opcode == OpCodes.Ldfld && object.Equals(ins.operand, levelField));
			if (num2 < 0 || num2 + 1 >= num)
			{
				throw new InvalidOperationException("未找到该黑雾单位的科技等级。");
			}
			CodeInstruction codeInstruction = list[num2 + 1];
			OpCode opCode;
			if (!(codeInstruction.opcode == OpCodes.Stloc_0))
			{
				if (!(codeInstruction.opcode == OpCodes.Stloc_1))
				{
					if (!(codeInstruction.opcode == OpCodes.Stloc_2))
					{
						if (!(codeInstruction.opcode == OpCodes.Stloc_3))
						{
							if (!(codeInstruction.opcode == OpCodes.Stloc_S))
							{
								if (!(codeInstruction.opcode == OpCodes.Stloc))
								{
									throw new InvalidOperationException("科技等级的局部变量形态不符。");
								}
								opCode = OpCodes.Ldloc;
							}
							else
							{
								opCode = OpCodes.Ldloc_S;
							}
						}
						else
						{
							opCode = OpCodes.Ldloc_3;
						}
					}
					else
					{
						opCode = OpCodes.Ldloc_2;
					}
				}
				else
				{
					opCode = OpCodes.Ldloc_1;
				}
			}
			else
			{
				opCode = OpCodes.Ldloc_0;
			}
			OpCode opcode = opCode;
			CodeInstruction codeInstruction2 = list[num - 1];
			CodeInstruction codeInstruction3 = new CodeInstruction(isSpace ? OpCodes.Ldarg_1 : OpCodes.Ldarg_2);
			codeInstruction3.labels.AddRange(codeInstruction2.labels);
			codeInstruction2.labels.Clear();
			List<CodeInstruction> list2 = new List<CodeInstruction> { codeInstruction3 };
			if (isSpace)
			{
				list2.Add(new CodeInstruction(OpCodes.Ldarg_0));
				list2.Add(new CodeInstruction(OpCodes.Ldfld, typeof(SkillSystem).GetField("sector")));
			}
			else
			{
				list2.Add(new CodeInstruction(OpCodes.Ldarg_1));
			}
			list2.Add(new CodeInstruction(codeInstruction2.opcode, codeInstruction2.operand));
			list2.Add(new CodeInstruction(opcode, codeInstruction.operand));
			list2.Add(new CodeInstruction(OpCodes.Call, Self.GetMethod("Absorb", Declared)));
			list2.Add(new CodeInstruction(OpCodes.Starg_S, (byte)(isSpace ? 1u : 2u)));
			list.InsertRange(num - 1, list2);
			return list;
		}

		// 相位屏障吸收伤害（C04）：护盾未破时优先扣护盾，高爆发可直接击穿
		private static int Absorb(int damage, object pool, ref EnemyData enemy, int level)
		{
			if (enemy.id <= 0 || damage <= 0 || pool == null || enemy.isInvincible)
			{
				return damage;
			}
			Barrier orAdd = Barriers.GetOrCreateValue(pool).GetOrAdd(enemy.id, (int _) => new Barrier());
			long gameTick = GameMain.gameTick;
			lock (orAdd)
			{
				if (!orAdd.triggered)
				{
					orAdd.triggered = true;
					int num = SkillSystem.HpMaxByModelIndex[enemy.modelIndex] + level * SkillSystem.HpUpgradeByModelIndex[enemy.modelIndex];
					if (damage >= num)
					{
						return damage;
					}
					orAdd.expires = gameTick + 300;
					orAdd.remaining = 100 + level * 50;
				}
				if (gameTick >= orAdd.expires || orAdd.remaining <= 0)
				{
					return damage;
				}
				int num2 = Math.Min(orAdd.remaining, damage);
				orAdd.remaining -= num2;
				return damage - num2;
			}
		}

	}
}
