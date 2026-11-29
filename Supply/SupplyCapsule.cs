// 补给舱：E01 贫矿协议与 R05 轨道补给共用的世界实体。
//
// 实现方式：用开场降落舱的植被原型（vege proto 9999）在地表生成，stateFlags 里编码
// 「是否贫矿协议 / 资源种数 / 科技阶段」；右键拆解走 PlayerAction_Mine.GameTick 的转译补丁，
// 由 OpenSupplyCapsule 直接发物品，跳过原版采集流程。
// 对应设计文档 §5.5「实体生成与回收」中的「直接造实体」路径。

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
		// 补给舱交互（E01 / R05 共用）：右键拆解直接领取资源，不计入采集教学
		internal static void InstallSupplyInteraction(Harmony h)
		{
			Transpile(h, typeof(PlayerAction_Mine), "GameTick", "SupplyDismantle", typeof(long));
			Transpile(h, typeof(PlanetFactory), "RemoveVegeWithComponents", "SupplyRemoval", typeof(int));
			Transpile(h, typeof(GameScenarioLogic), "CollectSpaceCapsuleRecycleProgress", "SupplyRecycleProgress");
		}

		// R05 轨道补给：每 2 游戏分钟在机甲附近投放补给舱
		private static void InstallSupply(Harmony h)
		{
			Postfix(h, typeof(GameLogic), "LogicFrame", "OrbitalSupplyTick");
		}

		private static void LeanCacheTick()
		{
			SupplyTick(300, lean: true, "贫矿协议");
		}

		private static void OrbitalSupplyTick()
		{
			SupplyTick(120, lean: false, "轨道补给");
		}

		private static void SupplyTick(int seconds, bool lean, string factor)
		{
			Player mainPlayer = GameMain.mainPlayer;
			PlanetFactory planetFactory = mainPlayer?.factory;
			long gameTick = GameMain.gameTick;
			long num = (long)seconds * 60L;
			if (gameTick <= 0 || gameTick % num != 0L || DSPGame.IsMenuDemo || GameMain.isPaused || planetFactory?.planet?.data == null || !planetFactory.planet.factoryLoaded || !mainPlayer.isAlive || mainPlayer.sailing)
			{
				return;
			}
			try
			{
				System.Random rng = new System.Random(((int)gameTick * 486187739) ^ planetFactory.planetId ^ seconds);
				int num2 = TryDropCapsule(planetFactory, mainPlayer.position, lean, rng);
				if (num2 > 0)
				{
					UIRealtimeTip.Popup(factor + "：补给舱已落地，右键拆解领取。", planetFactory.vegePool[num2].pos);
				}
			}
			catch (Exception ex)
			{
				Plugin.Warn(factor + "：本次补给投放失败，已跳过：" + ex.Message);
			}
		}

		internal static int TryDropCapsule(PlanetFactory factory, Vector3 origin, bool lean, System.Random rng)
		{
			PlanetData planet = factory.planet;
			GPUInstancingManager gPUInstancingManager = planet.factoryModel?.gpuiManager;
			VegeProto vegeProto = LDB.veges.Select(9999);
			ColliderData[] array = vegeProto?.prefabDesc?.colliders;
			if (planet.type == EPlanetType.Gas || gPUInstancingManager == null || gPUInstancingManager.activeFactory != factory || planet.physics == null || array == null || array.Length == 0)
			{
				return 0;
			}
			GameHistoryData history = factory.gameData.history;
			int count = UnlockedOres(history).Count;
			int num = ((!lean) ? 1 : 3);
			if (count < num || !TrySupplySite(factory, origin, rng, out var site))
			{
				return 0;
			}
			int num2 = 0;
			for (int i = 6002; i <= 6006; i++)
			{
				if (history.ItemUnlocked(i))
				{
					num2++;
				}
			}
			int num3 = Math.Min(count - num, rng.Next(3));
			VegeData vege = new VegeData
			{
				protoId = 9999,
				modelIndex = (short)vegeProto.ModelIndex,
				pos = site,
				rot = Quaternion.FromToRotation(Vector3.up, site.normalized),
				scl = Vector3.one,
				stateFlags = (byte)(0x40 | (lean ? 32 : 0) | (num2 << 2) | num3)
			};
			vege.original = true;
			vege.hash.InitHashBits(site.x, site.y, site.z);
			int num4 = factory.AddVegeData(vege);
			try
			{
				ref VegeData reference = ref factory.vegePool[num4];
				reference.modelId = gPUInstancingManager.AddModel(reference.modelIndex, num4, site, reference.rot);
				ColliderData[] array2 = array;
				foreach (ColliderData colliderData in array2)
				{
					reference.colliderId = planet.physics.AddColliderData(colliderData.BindToObject(num4, reference.colliderId, EObjectType.Vegetable, site, reference.rot, reference.scl));
				}
				planet.physics.SetPlanetPhysicsColliderDirty();
				return num4;
			}
			catch
			{
				factory.RemoveVegeWithComponents(num4);
				throw;
			}
		}

		internal static bool IsSupplyCapsule(VegeData vegetation)
		{
			if (vegetation.id > 0 && vegetation.protoId == 9999)
			{
				return (vegetation.stateFlags & 0x40) != 0;
			}
			return false;
		}

		private static List<int> UnlockedOres(GameHistoryData history)
		{
			return (from id in (from vein in LDB.veins.dataArray
					select vein?.MiningItem ?? 0 into id
					where id > 0
					select id).Distinct().Where((int id) =>
				{
					if (history.ItemUnlocked(id))
					{
						ItemProto itemProto = LDB.items.Select(id);
						if (itemProto == null)
						{
							return false;
						}
						return itemProto.StackSize > 0;
					}
					return false;
				})
				orderby id
				select id).ToList();
		}

		private static IEnumerable<CodeInstruction> SupplyDismantle(IEnumerable<CodeInstruction> input, ILGenerator generator)
		{
			List<CodeInstruction> list = input.ToList();
			MethodInfo select = Patch.Method(typeof(ProtoSet<VegeProto>), "Select", typeof(int));
			int num = list.FindIndex((CodeInstruction instruction) => instruction.Calls(select));
			if (num < 2 || !object.Equals(list[num - 1].operand, typeof(VegeData).GetField("protoId")))
			{
				throw new InvalidOperationException("未找到原版拆解目标。");
			}
			FieldInfo miningTime = typeof(VegeProto).GetField("MiningTime");
			int num2 = list.FindIndex(num + 1, (CodeInstruction instruction) => instruction.LoadsField(miningTime));
			int num3 = ((num2 < 0) ? (-1) : list.FindIndex(num2 + 1, (CodeInstruction instruction) => instruction.LoadsField(miningTime)));
			if (num3 < 0 || num3 + 4 >= list.Count || !list[num3 + 1].LoadsConstant(10000L) || list[num3 + 2].opcode != OpCodes.Mul || (list[num3 + 3].opcode != OpCodes.Blt && list[num3 + 3].opcode != OpCodes.Blt_S))
			{
				throw new InvalidOperationException("未找到原版拆解完成检查。");
			}
			MethodInfo notify = Patch.Method(typeof(GameScenarioLogic), "NotifyOnVegetableMined", typeof(int));
			int num4 = list.FindIndex(num3 + 4, (CodeInstruction instruction) => instruction.Calls(notify)) + 1;
			if (num4 == 0 || num4 + 2 >= list.Count || list[num4].opcode != OpCodes.Ldarg_0 || !object.Equals(list[num4 + 2].operand, typeof(PlayerAction_Mine).GetField("miningType")))
			{
				throw new InvalidOperationException("未找到原版拆解状态复位。");
			}
			int index = num3 + 4;
			CodeInstruction codeInstruction = list[num - 2];
			Label label = generator.DefineLabel();
			list[num4].labels.Add(label);
			CodeInstruction codeInstruction2 = new CodeInstruction(OpCodes.Ldarg_0);
			codeInstruction2.labels.AddRange(list[index].labels);
			list[index].labels.Clear();
			list.InsertRange(index, new CodeInstruction[4]
			{
				codeInstruction2,
				new CodeInstruction(codeInstruction.opcode, codeInstruction.operand),
				new CodeInstruction(OpCodes.Call, Self.GetMethod("OpenSupplyCapsule", Declared)),
				new CodeInstruction(OpCodes.Brtrue, label)
			});
			return list;
		}

		private static bool OpenSupplyCapsule(PlayerAction_Mine action, VegeData vegetation)
		{
			if (!IsSupplyCapsule(vegetation))
			{
				return false;
			}
			Player player = action.player;
			PlanetFactory factory = player.factory;
			List<int> list = UnlockedOres(factory.gameData.history);
			bool flag = (vegetation.stateFlags & 0x20) != 0;
			int num = Math.Min(list.Count, ((!flag) ? 1 : 3) + (vegetation.stateFlags & 3));
			int count = Math.Min(1000, 50 << ((vegetation.stateFlags >> 2) & 7));
			System.Random random = new System.Random((int)((uint)(vegetation.id * 486187739) ^ vegetation.hash.bits) ^ factory.planet.seed);
			factory.RemoveVegeWithComponents(vegetation.id);
			VegeProto vegeProto = LDB.veges.Select(9999);
			VFEffectEmitter.Emit(vegeProto.MiningEffect, vegetation.pos, vegetation.rot);
			VFAudio.Create(vegeProto.MiningAudio, null, vegetation.pos, play: true, 0, -1, -1L);
			for (int i = 0; i < num; i++)
			{
				int index = random.Next(list.Count);
				int itemId = list[index];
				list.RemoveAt(index);
				int num2 = player.TryAddItemToPackage(itemId, count, 0, throwTrash: true);
				if (num2 > 0)
				{
					UIItemup.Up(itemId, num2);
				}
				UIRealtimeTip.PopupItemGet(itemId, count, vegetation.pos + vegetation.pos.normalized, i);
			}
			return true;
		}

		private static IEnumerable<CodeInstruction> SupplyRemoval(IEnumerable<CodeInstruction> input)
		{
			List<CodeInstruction> list = input.ToList();
			MethodInfo notify = Patch.Method(typeof(GameScenarioLogic), "NotifyOnVegetableRemoved", typeof(int));
			int num = list.FindIndex((CodeInstruction instruction) => instruction.Calls(notify));
			if (num < 0)
			{
				throw new InvalidOperationException("未找到原版拆解通知。");
			}
			CodeInstruction codeInstruction = new CodeInstruction(OpCodes.Ldarg_0);
			codeInstruction.labels.AddRange(list[num].labels);
			list[num].labels.Clear();
			list[num].opcode = OpCodes.Call;
			list[num].operand = Self.GetMethod("NotifyVegetationRemoved", Declared);
			list.InsertRange(num, new CodeInstruction[2]
			{
				codeInstruction,
				new CodeInstruction(OpCodes.Ldarg_1)
			});
			return list;
		}

		private static void NotifyVegetationRemoved(GameScenarioLogic scenario, int protoId, PlanetFactory factory, int id)
		{
			if (!IsSupplyCapsule(factory.vegePool[id]))
			{
				scenario.NotifyOnVegetableRemoved(protoId);
			}
		}

		private static IEnumerable<CodeInstruction> SupplyRecycleProgress(IEnumerable<CodeInstruction> input)
		{
			MethodInfo getter = typeof(PlayerAction_Mine).GetProperty("miningProtoId").GetMethod;
			bool found = false;
			foreach (CodeInstruction item in input)
			{
				if (item.Calls(getter))
				{
					item.opcode = OpCodes.Call;
					item.operand = Self.GetMethod("TutorialMiningProtoId", Declared);
					found = true;
				}
				yield return item;
			}
			if (!found)
			{
				throw new InvalidOperationException("未找到原版降落舱教学进度检查。");
			}
		}

		private static int TutorialMiningProtoId(PlayerAction_Mine action)
		{
			int miningProtoId = action.miningProtoId;
			if (miningProtoId != 9999 || action.miningType != EObjectType.Vegetable)
			{
				return miningProtoId;
			}
			VegeData[] array = action.player?.factory?.vegePool;
			int miningId = action.miningId;
			if (array == null || (uint)miningId >= (uint)array.Length || !IsSupplyCapsule(array[miningId]))
			{
				return miningProtoId;
			}
			return 0;
		}

		private static bool TrySupplySite(PlanetFactory factory, Vector3 origin, System.Random rng, out Vector3 site)
		{
			PlanetData planet = factory.planet;
			Vector3 normalized = origin.normalized;
			Vector3 lhs = normalized;
			Vector3 normalized2 = Vector3.Cross(rhs: (Math.Abs(lhs.y) < 0.95f) ? Vector3.up : Vector3.forward, lhs: lhs).normalized;
			Vector3 vector = Vector3.Cross(normalized, normalized2);
			for (int i = 0; i < 20; i++)
			{
				float num = (float)(rng.NextDouble() * 2.0 * Math.PI);
				Vector3 vector2 = (float)Math.Cos(num) * normalized2 + (float)Math.Sin(num) * vector;
				Vector3 vpos = planet.aux.Snap(origin + vector2 * rng.Next(12, 27), onTerrain: true);
				float num2 = planet.data.QueryModifiedHeight(vpos);
				vpos = vpos.normalized * (num2 + 0.2f);
				if ((vpos - origin).sqrMagnitude > 900f || (vpos - origin).sqrMagnitude < 36f || (planet.waterItemId > 0 && num2 <= planet.realRadius + planet.waterHeight) || Math.Abs(planet.data.QueryModifiedHeight(vpos + 2f * normalized2) - num2) > 0.45f || Math.Abs(planet.data.QueryModifiedHeight(vpos + 2f * vector) - num2) > 0.45f)
				{
					continue;
				}
				int cursor = 1;
				if (factory.HasAnyEntityInArea(vpos, 6f, instant: true, ref cursor))
				{
					continue;
				}
				bool flag = false;
				for (int j = 1; j < factory.prebuildCursor; j++)
				{
					if (flag)
					{
						break;
					}
					flag = factory.prebuildPool[j].id == j && (factory.prebuildPool[j].pos - vpos).sqrMagnitude < 36f;
				}
				for (int k = 1; k < factory.veinCursor; k++)
				{
					if (flag)
					{
						break;
					}
					flag = factory.veinPool[k].id == k && (factory.veinPool[k].pos - vpos).sqrMagnitude < 25f;
				}
				for (int l = 1; l < factory.enemyCursor; l++)
				{
					if (flag)
					{
						break;
					}
					flag = factory.enemyPool[l].id == l && ((Vector3)factory.enemyPool[l].pos - vpos).sqrMagnitude < 36f;
				}
				for (int m = 1; m < factory.vegeCursor; m++)
				{
					if (flag)
					{
						break;
					}
					ref VegeData reference = ref factory.vegePool[m];
					float num3 = ((reference.protoId == 9999) ? 36f : 4f);
					flag = reference.id == m && (reference.pos - vpos).sqrMagnitude < num3;
				}
				if (!flag)
				{
					site = vpos;
					return true;
				}
			}
			site = default;
			return false;
		}

	}
}
