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

		// ===== C14 焦土政策 =====
		// 黑雾被击毁后在地面留下 6 米火场，持续 10 秒；建筑与机甲每秒损失 2% 最大生命，不叠加。
		// 触发用与 C06 相同的死亡入口（KillEnemyFinally），伤害在主线程每秒结算一次。
		private struct Scorch
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal Vector3 local;

			internal long expires;
		}

		private static readonly ConcurrentQueue<Scorch> Scorches = new ConcurrentQueue<Scorch>();

		private static readonly List<Scorch> ActiveScorches = new List<Scorch>();

		private static long nextScorchTick;

		private static void InstallScorch(Harmony h)
		{
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "QueueScorch", typeof(int), typeof(CombatStat).MakeByRefType());
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyScorch");
		}

		private static void QueueScorch(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			if (enemyId <= 0 || enemyId >= __instance.enemyPool.Length)
			{
				return;
			}
			ref EnemyData reference = ref __instance.enemyPool[enemyId];
			if (reference.id == enemyId && reference.unitId > 0)
			{
				Scorches.Enqueue(new Scorch
				{
					game = __instance.gameData,
					factory = __instance,
					local = reference.pos,
					expires = GameMain.gameTick + 600L
				});
			}
		}

		private static void ApplyScorch()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			Scorch zone;
			while (Scorches.TryDequeue(out zone))
			{
				if (zone.game != data)
				{
					continue;
				}
				bool merged = false;
				for (int i = 0; i < ActiveScorches.Count; i++)
				{
					Scorch other = ActiveScorches[i];
					if (other.factory == zone.factory && (other.local - zone.local).sqrMagnitude <= 1f)
					{
						other.expires = Math.Max(other.expires, zone.expires);
						ActiveScorches[i] = other;
						merged = true;
						break;
					}
				}
				if (!merged)
				{
					ActiveScorches.Add(zone);
				}
			}
			long tick = GameMain.gameTick;
			for (int j = ActiveScorches.Count - 1; j >= 0; j--)
			{
				if (tick >= ActiveScorches[j].expires || ActiveScorches[j].game != data)
				{
					ActiveScorches.RemoveAt(j);
				}
			}
			if (tick < nextScorchTick)
			{
				return;
			}
			nextScorchTick = tick + 60L;
			Player player = data.mainPlayer;
			int[] entities = null;
			for (int k = 0; k < ActiveScorches.Count; k++)
			{
				Scorch scorch = ActiveScorches[k];
				PlanetFactory factory = scorch.factory;
				if (factory == null || factory.planet == null)
				{
					continue;
				}
				int count = 1;
				int cursor;
				do
				{
					cursor = count;
					int num = factory.GetEntitiesInArea(scorch.local, 6f, ref entities, ref count, false);
					for (int m = 0; m < num; m++)
					{
						int num2 = entities[m];
						if (num2 > 0 && num2 < factory.entityPool.Length && factory.entityPool[num2].id == num2)
						{
							Vector3 vector = factory.entityPool[num2].pos - scorch.local;
							if (vector.sqrMagnitude <= 36f)
							{
								int damage = Math.Max(1, SkillSystem.HpMaxByModelIndex[factory.entityPool[num2].modelIndex] * 2 / 100);
								DamageBuilding(factory, num2, damage);
							}
						}
					}
				}
				while (count > cursor && count < factory.entityCursor);
				if (player != null && player.factory == factory && player.isAlive)
				{
					Vector3 vector2 = player.position - scorch.local;
					if (vector2.sqrMagnitude <= 36f)
					{
						player.mecha.TakeDamage(Math.Max(1, player.mecha.hpMax * 2 / 100));
					}
				}
			}
		}

		// ===== C12 殉爆协议 =====
		// 黑雾基地被摧毁时核爆：3 秒预警后 30 米内建筑受到 2000 伤害。
		// 触发点选在 KillEnemyFinally 前缀：它拿到的 enemyId 若正是某个基地的本体
		// （dfGBaseId 指向的基地，且该基地记录的 enemyId 与之一致），说明基地被打掉了。
		// 这里不依赖 NotifyBaseKilled（它由 KillEnemyFinally 内部调用，时序上更靠后）。
		// 中继站（太空侧 dfRelayId）不产生地面建筑伤害，本轮不接入，见 DEVLOG 待办。
		private struct Nuke
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal Vector3 local;

			internal long at;
		}

		private static readonly ConcurrentQueue<Nuke> Nukes = new ConcurrentQueue<Nuke>();

		private static readonly List<Nuke> PendingNukes = new List<Nuke>();

		private static readonly ConditionalWeakTable<EnemyDFGroundSystem, HashSet<int>> NukedBases = new ConditionalWeakTable<EnemyDFGroundSystem, HashSet<int>>();

		private static void InstallBaseNuke(Harmony h)
		{
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "QueueBaseNuke", typeof(int), typeof(CombatStat).MakeByRefType());
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyNukes");
		}

		private static void QueueBaseNuke(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			if (enemyId <= 0 || enemyId >= __instance.enemyPool.Length)
			{
				return;
			}
			ref EnemyData reference = ref __instance.enemyPool[enemyId];
			if (reference.id != enemyId || reference.dfGBaseId <= 0)
			{
				return;
			}
			EnemyDFGroundSystem system = __instance.enemySystem;
			if (system == null || system.bases == null || system.bases.buffer == null)
			{
				return;
			}
			int baseId = reference.dfGBaseId;
			if (baseId >= system.bases.buffer.Length)
			{
				return;
			}
			DFGBaseComponent component = system.bases.buffer[baseId];
			if (component == null || component.id != baseId || component.enemyId != enemyId)
			{
				return;
			}
			HashSet<int> seen = NukedBases.GetOrCreateValue(system);
			bool added;
			lock (seen)
			{
				added = seen.Add(baseId);
			}
			if (!added)
			{
				return;
			}
			Vector3 site = reference.pos;
			Nukes.Enqueue(new Nuke
			{
				game = __instance.gameData,
				factory = __instance,
				local = site,
				at = GameMain.gameTick + 180L
			});
			UIRealtimeTip.Popup("殉爆协议：黑雾基地即将核爆，请远离 30 米。", site, true, 0);
		}

		private static void ApplyNukes()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			Nuke nuke;
			while (Nukes.TryDequeue(out nuke))
			{
				if (nuke.game == data)
				{
					PendingNukes.Add(nuke);
				}
			}
			long tick = GameMain.gameTick;
			int[] entities = null;
			for (int i = PendingNukes.Count - 1; i >= 0; i--)
			{
				Nuke item = PendingNukes[i];
				if (item.game != data)
				{
					PendingNukes.RemoveAt(i);
					continue;
				}
				if (tick < item.at)
				{
					continue;
				}
				PendingNukes.RemoveAt(i);
				PlanetFactory factory = item.factory;
				if (factory == null)
				{
					continue;
				}
				int count = 1;
				int cursor;
				do
				{
					cursor = count;
					int num = factory.GetEntitiesInArea(item.local, 30f, ref entities, ref count, false);
					for (int j = 0; j < num; j++)
					{
						int num2 = entities[j];
						if (num2 > 0 && num2 < factory.entityPool.Length && factory.entityPool[num2].id == num2)
						{
							Vector3 vector = factory.entityPool[num2].pos - item.local;
							if (vector.sqrMagnitude <= 900f)
							{
								DamageBuilding(factory, num2, 2000);
							}
						}
					}
				}
				while (count > cursor && count < factory.entityCursor);
			}
		}

		// ===== C09 黑雾复生 =====
		// 黑雾被击毁时以满血复活一次（每个敌人一次）。
		// 只对「非基地本体」生效：基地拆除会牵连中继站、废墟与建造队列，强行取消风险太高，见 DEVLOG 偏差说明。
		// 通过取消 KillEnemyFinally 的死亡处理实现：血量当场回满，敌人留在场上。
		private static readonly ConditionalWeakTable<PlanetFactory, HashSet<int>> RevivedEnemies = new ConditionalWeakTable<PlanetFactory, HashSet<int>>();

		private static void InstallRevive(Harmony h)
		{
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "ReviveOnce", typeof(int), typeof(CombatStat).MakeByRefType());
		}

		private static bool ReviveOnce(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			if (enemyId <= 0 || enemyId >= __instance.enemyPool.Length || combatStat.hpMax <= 0)
			{
				return true;
			}
			ref EnemyData reference = ref __instance.enemyPool[enemyId];
			if (reference.id != enemyId || reference.dfGBaseId != 0)
			{
				return true;
			}
			HashSet<int> seen = RevivedEnemies.GetOrCreateValue(__instance);
			bool added;
			lock (seen)
			{
				added = seen.Add(enemyId);
			}
			if (!added)
			{
				return true;
			}
			combatStat.hp = combatStat.hpMax;
			UIRealtimeTip.Popup("黑雾复生：一个黑雾单位重新站了起来。", true, 0);
			return false;
		}

		// ===== C01 前置空降 =====
		// 每 10 游戏分钟向有矿机的矿区空降 4–8 个地面黑雾单位，提前 30 秒预警，同时最多 3 波。
		private struct DropWave
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal Vector3 center;

			internal long at;

			internal int count;
		}

		private static readonly List<DropWave> DropWaves = new List<DropWave>();

		private static long nextDropTick;

		private static void InstallParatroops(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyParatroops");
		}

		private static void ApplyParatroops()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			long num = (long)(36000f * EventScale);
			if (num < 60L)
			{
				num = 60L;
			}
			if (nextDropTick <= 0L)
			{
				nextDropTick = tick + num;
			}
			if (tick >= nextDropTick)
			{
				nextDropTick = tick + num;
				if (DropWaves.Count < 3)
				{
					QueueDrop(data, tick);
				}
			}
			for (int i = DropWaves.Count - 1; i >= 0; i--)
			{
				DropWave wave = DropWaves[i];
				if (wave.game != data)
				{
					DropWaves.RemoveAt(i);
					continue;
				}
				if (tick < wave.at)
				{
					continue;
				}
				DropWaves.RemoveAt(i);
				ExecuteDrop(wave, tick);
			}
		}

		private static void QueueDrop(GameData data, long tick)
		{
			PlanetFactory factory = data.localPlanet?.factory;
			if (factory == null || factory.veinPool == null)
			{
				return;
			}
			List<int> list = new List<int>();
			List<int> list2 = new List<int>();
			for (int i = 1; i < factory.veinCursor; i++)
			{
				ref VeinData reference = ref factory.veinPool[i];
				if (reference.id != i)
				{
					continue;
				}
				list2.Add(i);
				if (reference.minerCount > 0)
				{
					list.Add(i);
				}
			}
			if (list.Count == 0)
			{
				list = list2;
			}
			if (list.Count == 0)
			{
				if (LogEvents)
				{
					Plugin.Report("C01 前置空降：本地行星没有可用矿簇，本次跳过");
				}
				return;
			}
			System.Random random = new System.Random((int)tick ^ factory.planetId);
			Vector3 center = factory.veinPool[list[random.Next(list.Count)]].pos;
			int num = random.Next(4, 9);
			DropWaves.Add(new DropWave
			{
				game = data,
				factory = factory,
				center = center,
				at = tick + (long)(1800f * EventScale),
				count = num
			});
			if (LogEvents)
			{
				Plugin.Report("C01 前置空降：30 秒后向矿区空降 " + num + " 个单位");
			}
			UIRealtimeTip.Popup("前置空降：30 秒后黑雾将空降矿区。", center, false, 0);
		}

		private static void ExecuteDrop(DropWave wave, long tick)
		{
			PlanetFactory factory = wave.factory;
			if (factory == null || factory.planet == null || !factory.planet.factoryLoaded)
			{
				return;
			}
			int baseId = FirstBaseId(factory);
			if (baseId <= 0)
			{
				if (LogEvents)
				{
					Plugin.Report("C01 前置空降：本地行星没有黑雾基地，空降取消（地面单位必须挂在基地下）");
				}
				return;
			}
			System.Random random = new System.Random((int)tick ^ factory.planetId ^ 0x5F5E);
			int num = 0;
			try
			{
				for (int i = 0; i < wave.count; i++)
				{
					int protoId = PickGroundProto(random, 0);
					if (protoId <= 0)
					{
						break;
					}
					double num2 = random.NextDouble() * Math.PI * 2.0;
					float num3 = 6f + (float)random.NextDouble() * 8f;
					Vector3 pos = wave.center + new Vector3((float)Math.Cos(num2) * num3, 0f, (float)Math.Sin(num2) * num3);
					if (TrySnapGround(factory, pos, out var site) && factory.CreateEnemyFinal(protoId, baseId, 0, site, Quaternion.identity, Vector3.zero) > 0)
					{
						num++;
					}
				}
			}
			catch (Exception ex)
			{
				Plugin.Warn("C01 前置空降：生成失败（已跳过本波）" + ex.GetType().Name + " " + ex.Message);
			}
			if (LogEvents)
			{
				Plugin.Report("C01 前置空降：实际降落 " + num + " 个单位");
			}
			if (num > 0)
			{
				UIRealtimeTip.Popup("前置空降：黑雾已降落矿区，数量 " + num + "。", wave.center, true, 0);
			}
		}

		// 取本地行星上第一个有效的黑雾基地 id（地面单位必须挂在基地下，owner=0 会空引用）。
		private static int FirstBaseId(PlanetFactory factory)
		{
			EnemyDFGroundSystem enemySystem = factory.enemySystem;
			if (enemySystem == null || enemySystem.bases == null || enemySystem.bases.buffer == null)
			{
				return 0;
			}
			DFGBaseComponent[] buffer = enemySystem.bases.buffer;
			for (int i = 1; i < buffer.Length && i < enemySystem.bases.cursor; i++)
			{
				DFGBaseComponent dFGBaseComponent = buffer[i];
				if (dFGBaseComponent != null && dFGBaseComponent.id == i && dFGBaseComponent.enemyId > 0)
				{
					return i;
				}
			}
			return 0;
		}

		// ===== C02 战场重组 =====
		// 黑雾单位死亡后在残骸附近孵化 2 只科技等级更低的地面单位（按 ForceID 降一档）。
		// 每 tick 生成预算 6 只，避免大规模战斗时卡顿与无限增殖。
		private const int RebirthBudgetPerTick = 6;

		private static long rebirthTick = -1L;

		private static int rebirthBudget;

		private static void InstallRebirth(Harmony h)
		{
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "QueueRebirth", typeof(int), typeof(CombatStat).MakeByRefType());
		}

		private static void QueueRebirth(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			if (enemyId <= 0 || enemyId >= __instance.enemyPool.Length)
			{
				return;
			}
			ref EnemyData reference = ref __instance.enemyPool[enemyId];
			if (reference.id != enemyId || reference.dfGBaseId != 0)
			{
				return;
			}
			EnemyProto enemyProto = ((ProtoSet<EnemyProto>)(object)LDB.enemies).Select(reference.protoId);
			if (enemyProto == null || enemyProto.IsSpace || enemyProto.IsBuilding)
			{
				return;
			}
			long gameTick = GameMain.gameTick;
			if (rebirthTick != gameTick)
			{
				rebirthTick = gameTick;
				rebirthBudget = RebirthBudgetPerTick;
			}
			if (rebirthBudget <= 0 || !TrySnapGround(__instance, reference.pos, out var site))
			{
				return;
			}
			int owner = reference.owner;
			if (owner <= 0)
			{
				return;
			}
			System.Random random = new System.Random(enemyId * 397 ^ (int)gameTick);
			int num = 0;
			try
			{
				for (int i = 0; i < 2; i++)
				{
					if (rebirthBudget <= 0)
					{
						break;
					}
					int protoId = PickGroundProto(random, enemyProto.ForceID);
					if (protoId <= 0)
					{
						break;
					}
					Vector3 vector = site + new Vector3((float)(random.NextDouble() - 0.5) * 4f, 0f, (float)(random.NextDouble() - 0.5) * 4f);
					if (__instance.CreateEnemyFinal(protoId, owner, 0, vector, Quaternion.identity, Vector3.zero) > 0)
					{
						rebirthBudget--;
						num++;
					}
				}
			}
			catch (Exception ex)
			{
				Plugin.Warn("C02 战场重组：生成失败（已跳过）" + ex.GetType().Name + " " + ex.Message);
			}
			if (num > 0 && LogEvents)
			{
				Plugin.Report("C02 战场重组：孵化 " + num + " 只低阶单位");
			}
		}

		// 在全部地面黑雾原型里随机取一个（forceLimit > 0 时只取 ForceID 更低的）。
		private static int PickGroundProto(System.Random random, int forceLimit)
		{
			EnemyProto[] dataArray = ((ProtoSet<EnemyProto>)(object)LDB.enemies).dataArray;
			int num = 0;
			int num2 = 0;
			for (int i = 0; i < dataArray.Length; i++)
			{
				EnemyProto enemyProto = dataArray[i];
				if (enemyProto == null || enemyProto.IsSpace || enemyProto.IsBuilding)
				{
					continue;
				}
				if (forceLimit > 0 && enemyProto.ForceID >= forceLimit)
				{
					continue;
				}
				num2++;
				if (random.Next(num2) == 0)
				{
					num = enemyProto.ID;
				}
			}
			return num;
		}

		private static bool TrySnapGround(PlanetFactory factory, Vector3 pos, out Vector3 site)
		{
			site = pos;
			PlanetData planet = factory.planet;
			if (planet == null || planet.aux == null)
			{
				return false;
			}
			Vector3 vector = planet.aux.Snap(pos, true);
			if (vector.sqrMagnitude <= 0.01f)
			{
				return false;
			}
			site = vector.normalized * (planet.data.QueryModifiedHeight(vector) + 0.5f);
			return true;
		}

		// ===== C05 电子瘟疫 =====
		// 约 33% 的黑雾单位是携带者；携带者被击毁时，感染 15 米内最多 3 个建筑或机甲。
		// 感染每秒损失 1% 最大生命，持续 150 秒；不叠加，重复感染只刷新持续时间。
		private const int PlagueDurationTicks = 9000;

		private const float PlagueRadiusSqr = 225f;

		private const int PlagueMaxTargets = 3;

		private sealed class PlagueSite
		{
			internal int entityId;

			internal long expires;
		}

		private static readonly ConditionalWeakTable<PlanetFactory, Dictionary<int, PlagueSite>> PlagueBuildings = new ConditionalWeakTable<PlanetFactory, Dictionary<int, PlagueSite>>();

		private static long plagueMechaExpires = -1L;

		private static void InstallPlague(Harmony h)
		{
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "QueuePlague", typeof(int), typeof(CombatStat).MakeByRefType());
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyPlague");
		}

		private static void QueuePlague(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			if (enemyId <= 0 || enemyId >= __instance.enemyPool.Length)
			{
				return;
			}
			ref EnemyData reference = ref __instance.enemyPool[enemyId];
			if (reference.id != enemyId || reference.dfGBaseId != 0)
			{
				return;
			}
			if ((uint)(enemyId * 2654435761u) % 100u >= 33u)
			{
				return;
			}
			Vector3 site = reference.pos;
			long expires = GameMain.gameTick + PlagueDurationTicks;
			Dictionary<int, PlagueSite> dictionary = PlagueBuildings.GetOrCreateValue(__instance);
			int[] entities = null;
			int count = 1;
			int num = 0;
			int cursor;
			do
			{
				cursor = count;
				int num2 = __instance.GetEntitiesInArea(site, 15f, ref entities, ref count, false);
				for (int i = 0; i < num2; i++)
				{
					if (num >= PlagueMaxTargets)
					{
						break;
					}
					int num3 = entities[i];
					if (num3 <= 0 || num3 >= __instance.entityPool.Length || __instance.entityPool[num3].id != num3 || __instance.entityPool[num3].combatStatId <= 0)
					{
						continue;
					}
					Vector3 vector = __instance.entityPool[num3].pos - site;
					if (vector.sqrMagnitude <= PlagueRadiusSqr)
					{
						PlagueSite plagueSite = new PlagueSite();
						plagueSite.entityId = num3;
						plagueSite.expires = expires;
						dictionary[num3] = plagueSite;
						num++;
					}
				}
			}
			while (count > cursor && count < __instance.entityCursor && num < PlagueMaxTargets);
			Player mainPlayer = __instance.gameData?.mainPlayer;
			if (num < PlagueMaxTargets && mainPlayer != null && mainPlayer.factory == __instance && mainPlayer.isAlive && (mainPlayer.position - site).sqrMagnitude <= PlagueRadiusSqr)
			{
				plagueMechaExpires = expires;
			}
			if (LogEvents)
			{
				Plugin.Report("C05 电子瘟疫：携带者死亡，感染 " + num + " 个建筑" + ((plagueMechaExpires == expires) ? " + 机甲" : ""));
			}
		}

		private static void ApplyPlague()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			if (plagueMechaExpires > 0L)
			{
				Player mainPlayer = data.mainPlayer;
				if (tick >= plagueMechaExpires || mainPlayer == null || !mainPlayer.isAlive)
				{
					plagueMechaExpires = -1L;
				}
				else if (tick % 60L == 0L)
				{
					mainPlayer.mecha.TakeDamage(Math.Max(1, mainPlayer.mecha.hpMax / 100));
				}
			}
			if (data.factories == null || tick % 60L != 0L)
			{
				return;
			}
			for (int i = 0; i < data.factoryCount; i++)
			{
				PlanetFactory factory = data.factories[i];
				if (factory == null || factory.entityPool == null)
				{
					continue;
				}
				Dictionary<int, PlagueSite> dictionary;
				if (!PlagueBuildings.TryGetValue(factory, out dictionary))
				{
					continue;
				}
				List<int> list = null;
				foreach (KeyValuePair<int, PlagueSite> item in dictionary)
				{
					int key = item.Key;
					PlagueSite value = item.Value;
					bool flag = key > 0 && key < factory.entityPool.Length && factory.entityPool[key].id == key;
					if (!flag || tick >= value.expires)
					{
						if (list == null)
						{
							list = new List<int>();
						}
						list.Add(key);
						continue;
					}
					int damage = Math.Max(1, SkillSystem.HpMaxByModelIndex[factory.entityPool[key].modelIndex] / 100);
					DamageBuilding(factory, key, damage);
				}
				if (list != null)
				{
					foreach (int item2 in list)
					{
						dictionary.Remove(item2);
					}
				}
			}
		}

		// ===== C07 适应装甲 =====
		// 顶级（地面黑雾里 ForceID 最高一档）单位受伤时，若 12 米内还有其他非精英单位，本次伤害只吃 10%。
		// 「精英」没有现成标记，这里按 ForceID 顶端一档定义；非精英当肉盾的设计由此成立。
		private const float AdaptiveRadiusSqr = 144f;

		private static int maxGroundForce = -1;

		private static void InstallAdaptiveArmor(Harmony h)
		{
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByLocalCaster", "AdaptiveLocal", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, LocalTarget);
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByRemoteCaster", "AdaptiveRemote", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, Target);
		}

		private static void AdaptiveLocal(PlanetFactory __instance, ref int damage, ref SkillTargetLocal target)
		{
			damage = AbsorbElite(__instance, damage, (int)target.type, target.id);
		}

		private static void AdaptiveRemote(PlanetFactory __instance, ref int damage, ref SkillTargetLocal target)
		{
			damage = AbsorbElite(__instance, damage, (int)target.type, target.id);
		}

		private static int AbsorbElite(PlanetFactory factory, int damage, int targetType, int targetId)
		{
			if (damage <= 0 || targetType != 4 || factory == null || targetId <= 0 || targetId >= factory.enemyPool.Length)
			{
				return damage;
			}
			ref EnemyData reference = ref factory.enemyPool[targetId];
			if (reference.id != targetId || reference.unitId <= 0)
			{
				return damage;
			}
			EnemyProto enemyProto = ((ProtoSet<EnemyProto>)(object)LDB.enemies).Select(reference.protoId);
			if (enemyProto == null || enemyProto.IsSpace || enemyProto.ForceID < MaxGroundForce())
			{
				return damage;
			}
			Vector3 site = reference.pos;
			for (int i = 1; i < factory.enemyCursor && i < factory.enemyPool.Length; i++)
			{
				ref EnemyData reference2 = ref factory.enemyPool[i];
				if (reference2.id != i || i == targetId || reference2.unitId <= 0)
				{
					continue;
				}
				Vector3 other = reference2.pos;
				if ((other - site).sqrMagnitude > AdaptiveRadiusSqr)
				{
					continue;
				}
				EnemyProto enemyProto2 = ((ProtoSet<EnemyProto>)(object)LDB.enemies).Select(reference2.protoId);
				if (enemyProto2 != null && !enemyProto2.IsSpace && enemyProto2.ForceID < MaxGroundForce())
				{
					return Math.Max(1, damage / 10);
				}
			}
			return damage;
		}

		private static int MaxGroundForce()
		{
			if (maxGroundForce >= 0)
			{
				return maxGroundForce;
			}
			maxGroundForce = 0;
			EnemyProto[] dataArray = ((ProtoSet<EnemyProto>)(object)LDB.enemies).dataArray;
			for (int i = 0; i < dataArray.Length; i++)
			{
				EnemyProto enemyProto = dataArray[i];
				if (enemyProto != null && !enemyProto.IsSpace && !enemyProto.IsBuilding && enemyProto.ForceID > maxGroundForce)
				{
					maxGroundForce = enemyProto.ForceID;
				}
			}
			return maxGroundForce;
		}

		// ===== C18 空间裂隙 =====
		// 每 8 游戏分钟生成 1–2 个裂隙（上限 4），裂隙存活期间每 30 秒在周围刷 2 个地面单位；摧毁后停止。
		// 裂隙用「地面建筑类」黑雾原型承载（没有现成的裂隙原型）；HP 沿用原型数值，见 DEVLOG 偏差说明。
		private sealed class Rift
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal int enemyId;

			internal long nextSpawn;
		}

		private static readonly List<Rift> Rifts = new List<Rift>();

		private static long nextRiftTick;

		private static void InstallRift(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyRifts");
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "ForgetRift", typeof(int), typeof(CombatStat).MakeByRefType());
		}

		private static void ForgetRift(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			for (int i = Rifts.Count - 1; i >= 0; i--)
			{
				if (Rifts[i].factory == __instance && Rifts[i].enemyId == enemyId)
				{
					Rifts.RemoveAt(i);
					if (LogEvents)
					{
						Plugin.Report("C18 空间裂隙：一个裂隙被摧毁");
					}
				}
			}
		}

		private static void ApplyRifts()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			long num = (long)(28800f * EventScale);
			if (num < 120L)
			{
				num = 120L;
			}
			if (nextRiftTick <= 0L)
			{
				nextRiftTick = tick + num;
			}
			if (tick >= nextRiftTick)
			{
				nextRiftTick = tick + num;
				TrySpawnRifts(data, tick);
			}
			for (int i = Rifts.Count - 1; i >= 0; i--)
			{
				Rift rift = Rifts[i];
				PlanetFactory factory = rift.factory;
				if (rift.game != data || factory == null || !IsEnemyAlive(factory, rift.enemyId))
				{
					Rifts.RemoveAt(i);
					continue;
				}
				if (tick >= rift.nextSpawn)
				{
					rift.nextSpawn = tick + (long)(1800f * EventScale);
					Rifts[i] = rift;
					int baseId = FirstBaseId(factory);
					if (baseId > 0)
					{
						Vector3 site = factory.enemyPool[rift.enemyId].pos;
						SpawnUnitsAround(factory, baseId, site, 2, 5f, 0);
					}
				}
			}
		}

		private static void TrySpawnRifts(GameData data, long tick)
		{
			PlanetFactory factory = data.localPlanet?.factory;
			if (factory == null || Rifts.Count >= 4)
			{
				return;
			}
			int baseId = FirstBaseId(factory);
			if (baseId <= 0)
			{
				return;
			}
			System.Random random = new System.Random((int)tick ^ factory.planetId ^ 0x52494654);
			int num = 1 + random.Next(2);
			for (int i = 0; i < num && Rifts.Count < 4; i++)
			{
				int protoId = PickGroundBuildingProto(random);
				if (protoId <= 0)
				{
					continue;
				}
				Vector3 site = RandomSiteNearBase(factory, baseId, random);
				if (!TrySnapGround(factory, site, out var site2))
				{
					continue;
				}
				int num2 = 0;
				try
				{
					num2 = factory.CreateEnemyFinal(protoId, baseId, 0, site2, Quaternion.identity, Vector3.zero);
				}
				catch (Exception ex)
				{
					Plugin.Warn("C18 空间裂隙：生成失败 " + ex.GetType().Name + " " + ex.Message);
				}
				if (num2 > 0)
				{
					Rifts.Add(new Rift
					{
						game = data,
						factory = factory,
						enemyId = num2,
						nextSpawn = tick + (long)(1800f * EventScale)
					});
				}
			}
			if (LogEvents)
			{
				Plugin.Report("C18 空间裂隙：当前裂隙数 " + Rifts.Count);
			}
		}

		// ===== C17 虚空复生者 =====
		// 每 55 秒生成 1 个复生者（上限 3）；复生者每 55 秒复活 30 米内最近的黑雾尸体（只在最近 20 条记录里找）。
		private sealed class Reviver
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal int enemyId;

			internal long nextRevive;
		}

		private struct DeathRecord
		{
			internal PlanetFactory factory;

			internal Vector3 local;

			internal int force;
		}

		private static readonly List<Reviver> Revivers = new List<Reviver>();

		private static readonly LinkedList<DeathRecord> RecentDeaths = new LinkedList<DeathRecord>();

		private static long nextReviverTick;

		private static void InstallReviver(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyRevivers");
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "RememberDeath", typeof(int), typeof(CombatStat).MakeByRefType());
		}

		private static void RememberDeath(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			if (enemyId <= 0 || enemyId >= __instance.enemyPool.Length)
			{
				return;
			}
			ref EnemyData reference = ref __instance.enemyPool[enemyId];
			if (reference.id != enemyId || reference.dfGBaseId != 0 || reference.unitId <= 0)
			{
				return;
			}
			EnemyProto enemyProto = ((ProtoSet<EnemyProto>)(object)LDB.enemies).Select(reference.protoId);
			if (enemyProto == null || enemyProto.IsSpace || enemyProto.IsBuilding)
			{
				return;
			}
			if (RecentDeaths.Count >= 20)
			{
				RecentDeaths.RemoveFirst();
			}
			RecentDeaths.AddLast(new DeathRecord
			{
				factory = __instance,
				local = reference.pos,
				force = enemyProto.ForceID
			});
		}

		private static void ApplyRevivers()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			long num = (long)(3300f * EventScale);
			if (num < 120L)
			{
				num = 120L;
			}
			if (nextReviverTick <= 0L)
			{
				nextReviverTick = tick + num;
			}
			if (tick >= nextReviverTick)
			{
				nextReviverTick = tick + num;
				TrySpawnReviver(data, tick);
			}
			for (int i = Revivers.Count - 1; i >= 0; i--)
			{
				Reviver reviver = Revivers[i];
				PlanetFactory factory = reviver.factory;
				if (reviver.game != data || factory == null || !IsEnemyAlive(factory, reviver.enemyId))
				{
					Revivers.RemoveAt(i);
					continue;
				}
				if (tick < reviver.nextRevive)
				{
					continue;
				}
				reviver.nextRevive = tick + (long)(3300f * EventScale);
				Revivers[i] = reviver;
				int baseId = FirstBaseId(factory);
				if (baseId <= 0)
				{
					continue;
				}
				Vector3 vector = factory.enemyPool[reviver.enemyId].pos;
				LinkedListNode<DeathRecord> linkedListNode = null;
				for (LinkedListNode<DeathRecord> linkedListNode2 = RecentDeaths.First; linkedListNode2 != null; linkedListNode2 = linkedListNode2.Next)
				{
					if (linkedListNode2.Value.factory == factory && (linkedListNode2.Value.local - vector).sqrMagnitude <= 900f)
					{
						linkedListNode = linkedListNode2;
						break;
					}
				}
				if (linkedListNode == null)
				{
					continue;
				}
				Vector3 local = linkedListNode.Value.local;
				int force = linkedListNode.Value.force;
				RecentDeaths.Remove(linkedListNode);
				SpawnUnitsAround(factory, baseId, local, 1, 3f, force);
			}
		}

		private static void TrySpawnReviver(GameData data, long tick)
		{
			PlanetFactory factory = data.localPlanet?.factory;
			if (factory == null || Revivers.Count >= 3)
			{
				return;
			}
			int baseId = FirstBaseId(factory);
			if (baseId <= 0)
			{
				return;
			}
			System.Random random = new System.Random((int)tick ^ factory.planetId ^ 0x524556);
			Vector3 site = RandomSiteNearBase(factory, baseId, random);
			if (!TrySnapGround(factory, site, out var site2))
			{
				return;
			}
			int protoId = PickGroundProto(random, MaxGroundForce() + 1);
			if (protoId <= 0)
			{
				return;
			}
			int num = 0;
			try
			{
				num = factory.CreateEnemyFinal(protoId, baseId, 0, site2, Quaternion.identity, Vector3.zero);
			}
			catch (Exception ex)
			{
				Plugin.Warn("C17 虚空复生者：生成失败 " + ex.GetType().Name + " " + ex.Message);
			}
			if (num > 0)
			{
				Revivers.Add(new Reviver
				{
					game = data,
					factory = factory,
					enemyId = num,
					nextRevive = tick + (long)(3300f * EventScale)
				});
			}
			if (LogEvents)
			{
				Plugin.Report("C17 虚空复生者：当前复生者数 " + Revivers.Count);
			}
		}

		private static bool IsEnemyAlive(PlanetFactory factory, int enemyId)
		{
			return enemyId > 0 && enemyId < factory.enemyPool.Length && factory.enemyPool[enemyId].id == enemyId;
		}

		private static void SpawnUnitsAround(PlanetFactory factory, int baseId, Vector3 center, int count, float radius, int forceLimit)
		{
			System.Random random = new System.Random((int)GameMain.gameTick ^ center.GetHashCode());
			for (int i = 0; i < count; i++)
			{
				int protoId = PickGroundProto(random, forceLimit);
				if (protoId <= 0)
				{
					return;
				}
				Vector3 vector = center + new Vector3((float)(random.NextDouble() - 0.5) * radius * 2f, 0f, (float)(random.NextDouble() - 0.5) * radius * 2f);
				if (!TrySnapGround(factory, vector, out var site))
				{
					continue;
				}
				try
				{
					factory.CreateEnemyFinal(protoId, baseId, 0, site, Quaternion.identity, Vector3.zero);
				}
				catch (Exception ex)
				{
					Plugin.Warn("裂隙/复生者刷兵失败 " + ex.GetType().Name + " " + ex.Message);
				}
			}
		}

		private static Vector3 RandomSiteNearBase(PlanetFactory factory, int baseId, System.Random random)
		{
			DFGBaseComponent dFGBaseComponent = factory.enemySystem.bases.buffer[baseId];
			if (dFGBaseComponent == null)
			{
				return Vector3.zero;
			}
			Vector3 vector = factory.enemyPool[dFGBaseComponent.enemyId].pos;
			double num = random.NextDouble() * Math.PI * 2.0;
			float num2 = 8f + (float)random.NextDouble() * 12f;
			return vector + new Vector3((float)Math.Cos(num) * num2, 0f, (float)Math.Sin(num) * num2);
		}

		private static int PickGroundBuildingProto(System.Random random)
		{
			EnemyProto[] dataArray = ((ProtoSet<EnemyProto>)(object)LDB.enemies).dataArray;
			int num = 0;
			int num2 = 0;
			for (int i = 0; i < dataArray.Length; i++)
			{
				EnemyProto enemyProto = dataArray[i];
				if (enemyProto == null || enemyProto.IsSpace || !enemyProto.IsBuilding)
				{
					continue;
				}
				num2++;
				if (random.Next(num2) == 0)
				{
					num = enemyProto.ID;
				}
			}
			return num;
		}

		// ===== E02 结晶壁垒 =====
		// 每 1 游戏分钟挑一个有矿机、且还没有护盾的矿簇，生成一个护盾核心（地面建筑类原型，挂在基地下）。
		// 核心存活期间，该矿簇所有矿机的采集速度 ×0.1；核心被击毁后恢复。
		// 已知偏差：文档里的 HP=储量×2%+矿机数×200（3k–30k）无法直接写入（CombatStat 没有可写池），
		// 本轮沿用原型血量，见 DEVLOG。
		private sealed class ShieldCore
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal int enemyId;

			internal short group;
		}

		private static readonly List<ShieldCore> ShieldCores = new List<ShieldCore>();

		private static readonly ConditionalWeakTable<PlanetFactory, HashSet<int>> ShieldedMiners = new ConditionalWeakTable<PlanetFactory, HashSet<int>>();

		private static long nextShieldTick;

		private static long nextShieldScanTick;

		private static void InstallCrystalShield(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyCrystalShield");
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "ForgetShieldCore", typeof(int), typeof(CombatStat).MakeByRefType());
			Prefix(h, typeof(MinerComponent), "InternalUpdate", "ShieldedMining", typeof(PlanetFactory), typeof(VeinData[]), typeof(float), typeof(float), typeof(float), typeof(int[]));
		}

		private static void ShieldedMining(PlanetFactory factory, ref MinerComponent __instance, ref float miningSpeed)
		{
			if (factory == null)
			{
				return;
			}
			HashSet<int> hashSet;
			if (ShieldedMiners.TryGetValue(factory, out hashSet) && hashSet.Contains(__instance.id))
			{
				miningSpeed *= 0.1f;
			}
		}

		private static void ForgetShieldCore(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			for (int i = ShieldCores.Count - 1; i >= 0; i--)
			{
				if (ShieldCores[i].factory == __instance && ShieldCores[i].enemyId == enemyId)
				{
					ShieldCores.RemoveAt(i);
					if (LogEvents)
					{
						Plugin.Report("E02 结晶壁垒：护盾核心被击毁，采集恢复");
					}
				}
			}
		}

		private static void ApplyCrystalShield()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			long num = (long)(3600f * EventScale);
			if (num < 120L)
			{
				num = 120L;
			}
			if (nextShieldTick <= 0L)
			{
				nextShieldTick = tick + num;
			}
			if (tick >= nextShieldTick)
			{
				nextShieldTick = tick + num;
				TrySpawnShieldCore(data, tick);
			}
			if (tick >= nextShieldScanTick)
			{
				nextShieldScanTick = tick + 60L;
				RefreshShieldedMiners();
			}
		}

		private static void TrySpawnShieldCore(GameData data, long tick)
		{
			PlanetFactory factory = data.localPlanet?.factory;
			if (factory == null || factory.veinPool == null)
			{
				return;
			}
			int baseId = FirstBaseId(factory);
			if (baseId <= 0)
			{
				return;
			}
			System.Random random = new System.Random((int)tick ^ factory.planetId ^ 0x53484945);
			List<int> list = new List<int>();
			for (int i = 1; i < factory.veinCursor; i++)
			{
				ref VeinData reference = ref factory.veinPool[i];
				if (reference.id != i || reference.minerCount <= 0 || HasShield(factory, reference.groupIndex))
				{
					continue;
				}
				list.Add(i);
			}
			if (LogEvents)
			{
				Plugin.Report("E02 结晶壁垒：候选矿簇 " + list.Count + " 个，基地 id " + baseId);
			}
			if (list.Count == 0)
			{
				return;
			}
			ref VeinData reference2 = ref factory.veinPool[list[random.Next(list.Count)]];
			short group = reference2.groupIndex;
			Vector3 pos = reference2.pos;
			int protoId = PickGroundBuildingProto(random);
			if (protoId <= 0)
			{
				return;
			}
			int num = 0;
			try
			{
				num = factory.CreateEnemyFinal(protoId, baseId, 0, pos, Quaternion.identity, Vector3.zero);
			}
			catch (Exception ex)
			{
				Plugin.Warn("E02 结晶壁垒：护盾核心生成失败 " + ex.GetType().Name + " " + ex.Message);
			}
			if (LogEvents)
			{
				Plugin.Report("E02 结晶壁垒：生成结果 enemyId=" + num + "，原型 " + protoId);
			}
			if (num <= 0)
			{
				return;
			}
			ShieldCores.Add(new ShieldCore
			{
				game = data,
				factory = factory,
				enemyId = num,
				group = group
			});
			if (LogEvents)
			{
				Plugin.Report("E02 结晶壁垒：矿区出现护盾核心（组 " + group + "），采集 -90%");
			}
			UIRealtimeTip.Popup("结晶壁垒：一处矿区被护盾核心覆盖，采集速度大幅下降。", pos, true, 0);
		}

		private static bool HasShield(PlanetFactory factory, short group)
		{
			for (int i = 0; i < ShieldCores.Count; i++)
			{
				if (ShieldCores[i].factory == factory && ShieldCores[i].group == group)
				{
					return true;
				}
			}
			return false;
		}

		private static void RefreshShieldedMiners()
		{
			for (int i = ShieldCores.Count - 1; i >= 0; i--)
			{
				if (!IsEnemyAlive(ShieldCores[i].factory, ShieldCores[i].enemyId))
				{
					ShieldCores.RemoveAt(i);
				}
			}
			HashSet<PlanetFactory> hashSet = new HashSet<PlanetFactory>();
			for (int j = 0; j < ShieldCores.Count; j++)
			{
				hashSet.Add(ShieldCores[j].factory);
			}
			foreach (PlanetFactory item in hashSet)
			{
				HashSet<int> orCreateValue = ShieldedMiners.GetOrCreateValue(item);
				orCreateValue.Clear();
				for (int k = 0; k < ShieldCores.Count; k++)
				{
					ShieldCore shieldCore = ShieldCores[k];
					if (shieldCore.factory != item)
					{
						continue;
					}
					for (int l = 1; l < item.veinCursor; l++)
					{
						ref VeinData reference = ref item.veinPool[l];
						if (reference.id != l || reference.groupIndex != shieldCore.group)
						{
							continue;
						}
						AddMiner(item, orCreateValue, reference.minerId0);
						AddMiner(item, orCreateValue, reference.minerId1);
						AddMiner(item, orCreateValue, reference.minerId2);
						AddMiner(item, orCreateValue, reference.minerId3);
					}
				}
			}
		}

		private static void AddMiner(PlanetFactory factory, HashSet<int> set, int entityId)
		{
			if (entityId > 0 && entityId < factory.entityPool.Length && factory.entityPool[entityId].id == entityId && factory.entityPool[entityId].minerId > 0)
			{
				set.Add(factory.entityPool[entityId].minerId);
			}
		}

		// ===== C03 亡语复仇 =====
		// 黑雾单位死亡时，12 米内的其他黑雾各叠 1 层（最多 10 层，20 秒不刷新清零）。
		// 每层：造成的伤害 +10%，受到的伤害 -1/1.1（近似「护甲」）。攻速、移速、血量需要改原型/组件，本轮未实现，见 DEVLOG。
		private const float GrudgeRadiusSqr = 144f;

		private const int GrudgeMaxStacks = 10;

		private const long GrudgeDurationTicks = 1200L;

		private sealed class Grudge
		{
			internal int stacks;

			internal long expires;
		}

		private static readonly ConditionalWeakTable<PlanetFactory, Dictionary<int, Grudge>> Grudges = new ConditionalWeakTable<PlanetFactory, Dictionary<int, Grudge>>();

		private static void InstallGrudge(Harmony h)
		{
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "SpreadGrudge", typeof(int), typeof(CombatStat).MakeByRefType());
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByLocalCaster", "GrudgeLocal", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, LocalTarget);
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByRemoteCaster", "GrudgeRemote", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, Target);
			Postfix(h, typeof(GameLogic), "LogicFrame", "ExpireGrudge");
		}

		private static void SpreadGrudge(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			if (enemyId <= 0 || enemyId >= __instance.enemyPool.Length)
			{
				return;
			}
			ref EnemyData reference = ref __instance.enemyPool[enemyId];
			if (reference.id != enemyId || reference.dfGBaseId != 0 || reference.unitId <= 0)
			{
				return;
			}
			Dictionary<int, Grudge> orCreateValue = Grudges.GetOrCreateValue(__instance);
			long num = GameMain.gameTick + GrudgeDurationTicks;
			Vector3 site = reference.pos;
			for (int i = 1; i < __instance.enemyCursor && i < __instance.enemyPool.Length; i++)
			{
				ref EnemyData reference2 = ref __instance.enemyPool[i];
				if (reference2.id != i || i == enemyId || reference2.unitId <= 0)
				{
					continue;
				}
				Vector3 other = reference2.pos;
				if ((other - site).sqrMagnitude > GrudgeRadiusSqr)
				{
					continue;
				}
				Grudge value;
				if (!orCreateValue.TryGetValue(i, out value))
				{
					value = new Grudge();
					orCreateValue[i] = value;
				}
				if (value.stacks < GrudgeMaxStacks)
				{
					value.stacks++;
				}
				value.expires = num;
			}
		}

		private static void GrudgeLocal(PlanetFactory __instance, ref int damage, ref SkillTargetLocal target, ref SkillTargetLocal caster)
		{
			damage = ScaleGrudge(__instance, damage, (int)caster.type, caster.id, (int)target.type, target.id);
		}

		private static void GrudgeRemote(PlanetFactory __instance, ref int damage, ref SkillTargetLocal target, ref SkillTarget caster)
		{
			damage = ScaleGrudge(__instance, damage, (int)caster.type, caster.id, (int)target.type, target.id);
		}

		private static int ScaleGrudge(PlanetFactory factory, int damage, int casterType, int casterId, int targetType, int targetId)
		{
			if (damage <= 0 || factory == null)
			{
				return damage;
			}
			Dictionary<int, Grudge> dictionary;
			if (!Grudges.TryGetValue(factory, out dictionary))
			{
				return damage;
			}
			long gameTick = GameMain.gameTick;
			double num = 1.0;
			if (casterType == 4 && casterId > 0)
			{
				Grudge value;
				if (dictionary.TryGetValue(casterId, out value) && value.expires > gameTick)
				{
					num *= 1.0 + 0.1 * value.stacks;
				}
			}
			if (targetType == 4 && targetId > 0)
			{
				Grudge value2;
				if (dictionary.TryGetValue(targetId, out value2) && value2.expires > gameTick)
				{
					num /= 1.0 + 0.1 * value2.stacks;
				}
			}
			if (num == 1.0)
			{
				return damage;
			}
			return Math.Max(1, (int)Math.Round(damage * num));
		}

		private static void ExpireGrudge()
		{
			if (GameMain.data == null || GameMain.gameTick % 60L != 0L)
			{
				return;
			}
			long gameTick = GameMain.gameTick;
			PlanetFactory[] array = GameMain.data.factories;
			if (array == null)
			{
				return;
			}
			for (int i = 0; i < array.Length; i++)
			{
				PlanetFactory planetFactory = array[i];
				if (planetFactory == null)
				{
					continue;
				}
				Dictionary<int, Grudge> dictionary;
				if (!Grudges.TryGetValue(planetFactory, out dictionary))
				{
					continue;
				}
				List<int> list = null;
				foreach (KeyValuePair<int, Grudge> item in dictionary)
				{
					if (item.Value.expires <= gameTick)
					{
						if (list == null)
						{
							list = new List<int>();
						}
						list.Add(item.Key);
					}
				}
				if (list != null)
				{
					foreach (int item2 in list)
					{
						dictionary.Remove(item2);
					}
				}
			}
		}

		// ===== C13 结构反击 =====
		// 黑雾建筑被攻击时，在它旁边临时生成一个黑雾炮塔，持续 15 秒（同一建筑 15 秒内最多触发一次）。
		private sealed class TempTurret
		{
			internal PlanetFactory factory;

			internal int enemyId;

			internal long expires;
		}

		private static readonly List<TempTurret> TempTurrets = new List<TempTurret>();

		private static readonly ConditionalWeakTable<PlanetFactory, Dictionary<int, long>> TurretCooldown = new ConditionalWeakTable<PlanetFactory, Dictionary<int, long>>();

		private const long TurretLifetimeTicks = 900L;

		private static void InstallCounterfire(Harmony h)
		{
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByLocalCaster", "CounterfireLocal", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, LocalTarget);
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByRemoteCaster", "CounterfireRemote", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, Target);
			Postfix(h, typeof(GameLogic), "LogicFrame", "ExpireTurrets");
		}

		private static void CounterfireLocal(PlanetFactory __instance, ref SkillTargetLocal target)
		{
			TryCounterfire(__instance, (int)target.type, target.id);
		}

		private static void CounterfireRemote(PlanetFactory __instance, ref SkillTargetLocal target)
		{
			TryCounterfire(__instance, (int)target.type, target.id);
		}

		private static void TryCounterfire(PlanetFactory factory, int targetType, int targetId)
		{
			if (factory == null || targetType != 4 || targetId <= 0 || targetId >= factory.enemyPool.Length)
			{
				return;
			}
			ref EnemyData reference = ref factory.enemyPool[targetId];
			if (reference.id != targetId)
			{
				return;
			}
			EnemyProto enemyProto = ((ProtoSet<EnemyProto>)(object)LDB.enemies).Select(reference.protoId);
			if (enemyProto == null || enemyProto.IsSpace || !enemyProto.IsBuilding)
			{
				return;
			}
			long gameTick = GameMain.gameTick;
			Dictionary<int, long> orCreateValue = TurretCooldown.GetOrCreateValue(factory);
			long num;
			if (orCreateValue.TryGetValue(targetId, out num) && num > gameTick)
			{
				return;
			}
			orCreateValue[targetId] = gameTick + TurretLifetimeTicks;
			int protoId = PickGroundTurretProto(enemyProto);
			if (protoId <= 0)
			{
				return;
			}
			int num2 = reference.owner;
			if (num2 <= 0)
			{
				return;
			}
			Vector3 site = reference.pos;
			int num3 = 0;
			try
			{
				num3 = factory.CreateEnemyFinal(protoId, num2, 0, site, Quaternion.identity, Vector3.zero);
			}
			catch (Exception ex)
			{
				Plugin.Warn("C13 结构反击：临时炮塔生成失败 " + ex.GetType().Name + " " + ex.Message);
			}
			if (num3 > 0)
			{
				TempTurrets.Add(new TempTurret
				{
					factory = factory,
					enemyId = num3,
					expires = gameTick + TurretLifetimeTicks
				});
				if (LogEvents)
				{
					Plugin.Report("C13 结构反击：黑雾建筑召唤临时炮塔");
				}
			}
		}

		private static int PickGroundTurretProto(EnemyProto ignore)
		{
			EnemyProto[] dataArray = ((ProtoSet<EnemyProto>)(object)LDB.enemies).dataArray;
			for (int i = 0; i < dataArray.Length; i++)
			{
				EnemyProto enemyProto = dataArray[i];
				if (enemyProto != null && !enemyProto.IsSpace && enemyProto.prefabDesc != null && enemyProto.prefabDesc.isDFGroundTurret && enemyProto.ModelIndex > 0)
				{
					return enemyProto.ID;
				}
			}
			return 0;
		}

		private static void ExpireTurrets()
		{
			if (GameMain.data == null)
			{
				return;
			}
			long gameTick = GameMain.gameTick;
			for (int i = TempTurrets.Count - 1; i >= 0; i--)
			{
				TempTurret tempTurret = TempTurrets[i];
				if (gameTick < tempTurret.expires && IsEnemyAlive(tempTurret.factory, tempTurret.enemyId))
				{
					continue;
				}
				TempTurrets.RemoveAt(i);
				if (tempTurret.factory != null && IsEnemyAlive(tempTurret.factory, tempTurret.enemyId))
				{
					try
					{
						tempTurret.factory.RemoveEnemyFinal(tempTurret.enemyId);
					}
					catch (Exception ex)
					{
						Plugin.Warn("C13 结构反击：临时炮塔回收失败 " + ex.GetType().Name + " " + ex.Message);
					}
				}
			}
		}

		// ===== C16 黑雾进化 =====
		// 黑雾单位造成伤害时有 10% 概率「进化」：把原型换成 ForceID 更高一档的地面单位（显示模型可能不刷新，属已知偏差）。
		private static void InstallEvolution(Harmony h)
		{
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByLocalCaster", "EvolveLocal", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, LocalTarget);
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByRemoteCaster", "EvolveRemote", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, Target);
		}

		private static void EvolveLocal(PlanetFactory __instance, ref SkillTargetLocal caster)
		{
			TryEvolve(__instance, (int)caster.type, caster.id);
		}

		private static void EvolveRemote(PlanetFactory __instance, ref SkillTarget caster)
		{
			TryEvolve(__instance, (int)caster.type, caster.id);
		}

		private static void TryEvolve(PlanetFactory factory, int casterType, int casterId)
		{
			if (factory == null || casterType != 4 || casterId <= 0 || casterId >= factory.enemyPool.Length)
			{
				return;
			}
			long gameTick = GameMain.gameTick;
			if ((casterId * 2654435761u + (uint)gameTick) % 100u >= 10u)
			{
				return;
			}
			ref EnemyData reference = ref factory.enemyPool[casterId];
			if (reference.id != casterId || reference.unitId <= 0)
			{
				return;
			}
			EnemyProto enemyProto = ((ProtoSet<EnemyProto>)(object)LDB.enemies).Select(reference.protoId);
			if (enemyProto == null || enemyProto.IsSpace || enemyProto.IsBuilding)
			{
				return;
			}
			int next = FindNextGroundProto(enemyProto.ForceID);
			if (next <= 0)
			{
				return;
			}
			EnemyProto enemyProto2 = ((ProtoSet<EnemyProto>)(object)LDB.enemies).Select(next);
			if (enemyProto2 == null)
			{
				return;
			}
			reference.protoId = (short)next;
			reference.modelIndex = (short)enemyProto2.ModelIndex;
			try
			{
				factory.enemySystem.SetupReferenceOnEnemyCreate(casterId);
			}
			catch (Exception ex)
			{
				if (LogEvents)
				{
					Plugin.Report("C16 黑雾进化：刷新组件失败（已忽略）" + ex.GetType().Name);
				}
			}
			if (LogEvents)
			{
				Plugin.Report("C16 黑雾进化：" + enemyProto.ForceID + " → " + enemyProto2.ForceID);
			}
		}

		private static int FindNextGroundProto(int force)
		{
			EnemyProto[] dataArray = ((ProtoSet<EnemyProto>)(object)LDB.enemies).dataArray;
			int num = 0;
			int force2 = int.MaxValue;
			for (int i = 0; i < dataArray.Length; i++)
			{
				EnemyProto enemyProto = dataArray[i];
				if (enemyProto != null && !enemyProto.IsSpace && !enemyProto.IsBuilding && enemyProto.ModelIndex > 0 && enemyProto.ForceID > force && enemyProto.ForceID < force2)
				{
					force2 = enemyProto.ForceID;
					num = enemyProto.ID;
				}
			}
			return num;
		}

		// ===== C08 风暴英雄 =====
		// 每 10 游戏分钟由基地带出 1 个「精英」（最强地面原型，上限 2）：造成伤害 ×3，12 米内友军伤害 ×1.2，自身受伤 ÷1.2。
		// 被击杀时掉落一个补给舱（用补给舱实体近似「掉落 5 个稀有资源」）。
		// 已知偏差：文档的「血量 +200%」需要写 CombatStat，本轮无法写入，未实现。
		private sealed class StormElite
		{
			internal PlanetFactory factory;

			internal int enemyId;
		}

		private static readonly List<StormElite> Elites = new List<StormElite>();

		private static long nextEliteTick;

		private static void InstallStormHero(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyStormHero");
			Prefix(h, typeof(PlanetFactory), "KillEnemyFinally", "OnEliteDeath", typeof(int), typeof(CombatStat).MakeByRefType());
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByLocalCaster", "StormLocal", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, LocalTarget);
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByRemoteCaster", "StormRemote", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, Target);
		}

		private static void ApplyStormHero()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			long num = (long)(36000f * EventScale);
			if (num < 120L)
			{
				num = 120L;
			}
			if (nextEliteTick <= 0L)
			{
				nextEliteTick = tick + num;
			}
			if (tick < nextEliteTick)
			{
				return;
			}
			nextEliteTick = tick + num;
			PlanetFactory factory = data.localPlanet?.factory;
			if (factory == null || Elites.Count >= 2)
			{
				return;
			}
			int baseId = FirstBaseId(factory);
			if (baseId <= 0)
			{
				return;
			}
			System.Random random = new System.Random((int)tick ^ factory.planetId ^ 0x53544F52);
			Vector3 site = RandomSiteNearBase(factory, baseId, random);
			if (!TrySnapGround(factory, site, out var site2))
			{
				return;
			}
			int protoId = PickGroundProto(random, MaxGroundForce() + 1);
			if (protoId <= 0)
			{
				return;
			}
			int num2 = 0;
			try
			{
				num2 = factory.CreateEnemyFinal(protoId, baseId, 0, site2, Quaternion.identity, Vector3.zero);
			}
			catch (Exception ex)
			{
				Plugin.Warn("C08 风暴英雄：生成失败 " + ex.GetType().Name + " " + ex.Message);
			}
			if (num2 > 0)
			{
				Elites.Add(new StormElite
				{
					factory = factory,
					enemyId = num2
				});
				if (LogEvents)
				{
					Plugin.Report("C08 风暴英雄：精英已出现（enemyId=" + num2 + "）");
				}
				UIRealtimeTip.Popup("风暴英雄：一名精英黑雾单位带着光环出现。", site2, true, 0);
			}
		}

		private static void OnEliteDeath(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			for (int i = Elites.Count - 1; i >= 0; i--)
			{
				if (Elites[i].factory == __instance && Elites[i].enemyId == enemyId)
				{
					Elites.RemoveAt(i);
					if (enemyId > 0 && enemyId < __instance.enemyPool.Length)
					{
						Vector3 pos = __instance.enemyPool[enemyId].pos;
						try
						{
							System.Random random = new System.Random(enemyId ^ (int)GameMain.gameTick);
							TryDropCapsule(__instance, pos, false, random);
						}
						catch (Exception ex)
						{
							Plugin.Warn("C08 风暴英雄：掉落失败 " + ex.GetType().Name + " " + ex.Message);
						}
						if (LogEvents)
						{
							Plugin.Report("C08 风暴英雄：精英被击杀，掉落补给");
						}
					}
				}
			}
		}

		private static void StormLocal(PlanetFactory __instance, ref int damage, ref SkillTargetLocal target, ref SkillTargetLocal caster)
		{
			damage = ScaleStorm(__instance, damage, (int)caster.type, caster.id, (int)target.type, target.id);
		}

		private static void StormRemote(PlanetFactory __instance, ref int damage, ref SkillTargetLocal target, ref SkillTarget caster)
		{
			damage = ScaleStorm(__instance, damage, (int)caster.type, caster.id, (int)target.type, target.id);
		}

		private static int ScaleStorm(PlanetFactory factory, int damage, int casterType, int casterId, int targetType, int targetId)
		{
			if (damage <= 0 || factory == null || Elites.Count == 0)
			{
				return damage;
			}
			Vector3 site = Vector3.zero;
			bool hasSite = false;
			for (int i = 0; i < Elites.Count; i++)
			{
				StormElite stormElite = Elites[i];
				if (stormElite.factory != factory || stormElite.enemyId <= 0 || stormElite.enemyId >= factory.enemyPool.Length)
				{
					continue;
				}
				if (!hasSite)
				{
					site = factory.enemyPool[stormElite.enemyId].pos;
					hasSite = true;
				}
				if (casterType == 4 && casterId == stormElite.enemyId)
				{
					damage = ScalePositiveInt(damage, 3);
					break;
				}
				if (targetType == 4 && targetId == stormElite.enemyId)
				{
					damage = Math.Max(1, damage * 5 / 6);
					break;
				}
			}
			if (hasSite && casterType == 4 && casterId > 0 && casterId < factory.enemyPool.Length)
			{
				Vector3 other = factory.enemyPool[casterId].pos;
				if ((other - site).sqrMagnitude <= 144f)
				{
					damage = Math.Max(1, damage * 6 / 5);
				}
			}
			return damage;
		}

		// ===== C11 弹幕封锁 =====
		// 每 30 游戏秒向建筑区派出 2 个自杀单位（上限 8 个在场）；到达目标 6 米内或超时后自爆：
		// 以自身最大生命值为伤害，打 2 米内的建筑。
		// 已知偏差：无法禁用它们的武器模组，飞行途中仍会攻击；「飞机」用地面单位原型承载。
		private struct Kamikaze
		{
			internal GameData game;

			internal PlanetFactory factory;

			internal int enemyId;

			internal Vector3 target;

			internal long expire;
		}

		private static readonly List<Kamikaze> Kamikazes = new List<Kamikaze>();

		private static long nextKamikazeTick;

		private static void InstallKamikaze(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "ApplyKamikaze");
		}

		private static void ApplyKamikaze()
		{
			GameData data = GameMain.data;
			if (data == null || DSPGame.IsMenuDemo || GameMain.isPaused)
			{
				return;
			}
			long tick = GameMain.gameTick;
			long num = (long)(1800f * EventScale);
			if (num < 120L)
			{
				num = 120L;
			}
			if (nextKamikazeTick <= 0L)
			{
				nextKamikazeTick = tick + num;
			}
			if (tick >= nextKamikazeTick)
			{
				nextKamikazeTick = tick + num;
				if (Kamikazes.Count < 8)
				{
					TrySpawnKamikazes(data, tick);
				}
			}
			int[] entities = null;
			for (int i = Kamikazes.Count - 1; i >= 0; i--)
			{
				Kamikaze kamikaze = Kamikazes[i];
				PlanetFactory factory = kamikaze.factory;
				if (kamikaze.game != data || factory == null || !IsEnemyAlive(factory, kamikaze.enemyId))
				{
					Kamikazes.RemoveAt(i);
					continue;
				}
				Vector3 vector = factory.enemyPool[kamikaze.enemyId].pos;
				if ((vector - kamikaze.target).sqrMagnitude > 36f && tick < kamikaze.expire)
				{
					continue;
				}
				Kamikazes.RemoveAt(i);
				DetonateKamikaze(factory, kamikaze.enemyId, ref entities);
			}
		}

		private static void TrySpawnKamikazes(GameData data, long tick)
		{
			PlanetFactory factory = data.localPlanet?.factory;
			if (factory == null)
			{
				return;
			}
			int baseId = FirstBaseId(factory);
			if (baseId <= 0)
			{
				return;
			}
			System.Random random = new System.Random((int)tick ^ factory.planetId ^ 0x4B414D);
			List<int> list = new List<int>();
			for (int i = 1; i < factory.entityCursor; i++)
			{
				ref EntityData reference = ref factory.entityPool[i];
				if (reference.id == i && reference.combatStatId > 0 && reference.storageId == 0)
				{
					list.Add(i);
				}
			}
			if (LogEvents)
			{
				Plugin.Report("C11 弹幕封锁：候选建筑 " + list.Count + " 个，基地 " + baseId);
			}
			if (list.Count == 0)
			{
				return;
			}
			Vector3 target = factory.entityPool[list[random.Next(list.Count)]].pos;
			for (int j = 0; j < 2; j++)
			{
				int protoId = PickGroundProto(random, 0);
				if (protoId <= 0)
				{
					return;
				}
				Vector3 site = RandomSiteNearBase(factory, baseId, random);
				if (!TrySnapGround(factory, site, out var site2))
				{
					continue;
				}
				int num = 0;
				try
				{
					num = factory.CreateEnemyFinal(protoId, baseId, 0, site2, Quaternion.identity, Vector3.zero);
				}
				catch (Exception ex)
				{
					Plugin.Warn("C11 弹幕封锁：生成失败 " + ex.GetType().Name + " " + ex.Message);
				}
				if (num > 0)
				{
					Kamikazes.Add(new Kamikaze
					{
						game = data,
						factory = factory,
						enemyId = num,
						target = target,
						expire = tick + (long)(3600f * EventScale)
					});
				}
			}
			if (LogEvents)
			{
				Plugin.Report("C11 弹幕封锁：派出自杀单位，当前在场 " + Kamikazes.Count);
			}
		}

		private static void DetonateKamikaze(PlanetFactory factory, int enemyId, ref int[] entities)
		{
			if (enemyId <= 0 || enemyId >= factory.enemyPool.Length)
			{
				return;
			}
			Vector3 center = factory.enemyPool[enemyId].pos;
			int damage = Math.Max(1, SkillSystem.HpMaxByModelIndex[factory.enemyPool[enemyId].modelIndex]);
			int count = 1;
			int cursor;
			do
			{
				cursor = count;
				int num = factory.GetEntitiesInArea(center, 2f, ref entities, ref count, false);
				for (int i = 0; i < num; i++)
				{
					int num2 = entities[i];
					if (num2 > 0 && num2 < factory.entityPool.Length && factory.entityPool[num2].id == num2)
					{
						Vector3 vector = factory.entityPool[num2].pos - center;
						if (vector.sqrMagnitude <= 4f)
						{
							DamageBuilding(factory, num2, damage);
						}
					}
				}
			}
			while (count > cursor && count < factory.entityCursor);
			try
			{
				factory.RemoveEnemyFinal(enemyId);
			}
			catch (Exception ex)
			{
				Plugin.Warn("C11 弹幕封锁：自爆回收失败 " + ex.GetType().Name + " " + ex.Message);
			}
		}

		// ===== R07 强行征用 =====
		// 玩家建筑被黑雾摧毁时，所有正在建造的黑雾基地建造进度前推（每座 +600 进度），相当于「立刻补一个建筑」。
		// 已知偏差：无法精确完成一个建筑，只能加速建造队列。
		private static void InstallRequisition(Harmony h)
		{
			Prefix(h, typeof(PlanetFactory), "KillEntityFinally", "RushBaseBuild", typeof(Player), typeof(int), typeof(CombatStat).MakeByRefType(), typeof(bool));
		}

		private static void RushBaseBuild(PlanetFactory __instance, int objId)
		{
			if (objId <= 0 || objId >= __instance.entityPool.Length || __instance.entityPool[objId].id != objId)
			{
				return;
			}
			EnemyDFGroundSystem enemySystem = __instance.enemySystem;
			if (enemySystem == null || enemySystem.bases == null || enemySystem.builders == null)
			{
				return;
			}
			DFGBaseComponent[] buffer = enemySystem.bases.buffer;
			if (buffer == null || enemySystem.builders.buffer == null)
			{
				return;
			}
			int num = 0;
			for (int i = 1; i < enemySystem.bases.cursor && i < buffer.Length; i++)
			{
				DFGBaseComponent dFGBaseComponent = buffer[i];
				if (dFGBaseComponent == null || dFGBaseComponent.id != i || dFGBaseComponent.builderId <= 0)
				{
					continue;
				}
				int builderId = dFGBaseComponent.builderId;
				if (builderId >= enemySystem.builders.cursor)
				{
					continue;
				}
				ref EnemyBuilderComponent reference = ref enemySystem.builders.buffer[builderId];
				if (reference.id == builderId && reference.spMax > 0)
				{
					reference.sp = Math.Min(reference.spMax, reference.sp + 600);
					num++;
				}
			}
			if (num > 0 && LogEvents)
			{
				Plugin.Report("R07 强行征用：玩家建筑被毁，加速 " + num + " 座基地建造");
			}
		}

	}
}
