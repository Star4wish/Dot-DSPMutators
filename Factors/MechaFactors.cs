// 机甲词条：M01 星图迷雾、M02 短视、M03 机甲过载、M05 双刃剑。
// M01 属于 UI 侧限制（星图信息过滤），其余为数值/伤害侧。
// 设计出处：设计方案 §4.6 星图迷雾（M01）、§3 因子清单（M 组）。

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
		// M03 机甲过载：能量上限 ×2，自身发电与护盾恢复减半
		private static void InstallOverdrive(Harmony h)
		{
			Transpile(h, typeof(Mecha), "GenerateEnergy", "Overdrive", typeof(double));
			Transpile(h, typeof(Mecha), "UpdateCombatStats", "Overdrive", typeof(double));
			Transpile(h, typeof(Mecha), "EnergyIsLow", "Overdrive");
			Transpile(h, typeof(Mecha), "EnergyNearEmpty", "Overdrive");
			PatchReaders(h, typeof(UIMechaWindow), "OverdriveUI", OverdriveUIFactor);
			Transpile(h, typeof(UIMechaEnergy), "_OnUpdate", "OverdriveUI");
			Transpile(h, typeof(PowerSystem), "GameTick", "OverdriveUI", typeof(long), typeof(bool), typeof(bool), typeof(int));
		}

		private static double? OverdriveUIFactor(FieldInfo f)
		{
			if (!(f.DeclaringType == typeof(Mecha)) || !(f.Name == "coreEnergyCap"))
			{
				return null;
			}
			return 2.0;
		}

		private static IEnumerable<CodeInstruction> OverdriveUI(IEnumerable<CodeInstruction> input)
		{
			return ScaleReads(input, OverdriveUIFactor);
		}

		private static IEnumerable<CodeInstruction> Overdrive(IEnumerable<CodeInstruction> input)
		{
			// 能量上限 ×2；自身发电与护盾恢复 ×0.5；其余字段不改
			return ScaleReads(input, f =>
				f.DeclaringType != typeof(Mecha) ? null
				: f.Name == "coreEnergyCap" ? 2.0
				: f.Name == "corePowerGen" || f.Name == "reactorPowerGen" || f.Name == "energyShieldRechargeSpeed" ? 0.5
				: (double?)null);
		}

		// M05 双刃剑：机甲与建筑对黑雾伤害 ×2，受到黑雾伤害也 ×2
		private static void InstallDoubleEdged(Harmony h)
		{
			Prefix(h, typeof(SkillSystem), "DamageObject", "DoubleGlobal", typeof(int), typeof(int), Target, Target);
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByLocalCaster", "DoubleLocal", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, LocalTarget);
			Prefix(h, typeof(SkillSystem), "DamageGroundObjectByRemoteCaster", "DoubleRemote", typeof(PlanetFactory), typeof(int), typeof(int), LocalTarget, Target);
		}

		internal static int DoubleDamage(int damage, ETargetType target, ETargetType caster, int casterId)
		{
			if ((target != ETargetType.Enemy || (caster != ETargetType.Player && (caster != ETargetType.None || casterId <= 0))) && ((target != ETargetType.Player && target != ETargetType.None) || caster != ETargetType.Enemy))
			{
				return damage;
			}
			return ScalePositiveInt(damage, 2);
		}

		private static void DoubleGlobal(ref int damage, ref SkillTarget target, ref SkillTarget caster)
		{
			if (target.type == ETargetType.Player || !SpaceSector.IsPlanetAstro(target.astroId))
			{
				damage = DoubleDamage(damage, target.type, caster.type, caster.id);
			}
		}

		private static void DoubleLocal(ref int damage, ref SkillTargetLocal target, ref SkillTargetLocal caster)
		{
			damage = DoubleDamage(damage, target.type, caster.type, caster.id);
		}

		private static void DoubleRemote(ref int damage, ref SkillTargetLocal target, ref SkillTarget caster)
		{
			damage = DoubleDamage(damage, target.type, caster.type, caster.id);
		}

		private static double? MechaRange(FieldInfo f)
		{
			if (!(f.DeclaringType == typeof(Mecha)) || !f.Name.EndsWith("AttackRange", StringComparison.Ordinal) || !(f.FieldType == typeof(float)))
			{
				return null;
			}
			return 0.7;
		}

		private static IEnumerable<CodeInstruction> MyopiaMecha(IEnumerable<CodeInstruction> input)
		{
			return ScaleReads(input, MechaRange);
		}

		private static double? TurretRange(FieldInfo f, float scale)
		{
			if (!(f.DeclaringType == typeof(PrefabDesc)) || (!(f.Name == "turretMaxAttackRange") && !(f.Name == "turretSpaceAttackRange")))
			{
				return null;
			}
			return scale;
		}

		private static IEnumerable<CodeInstruction> MyopiaTurret(IEnumerable<CodeInstruction> input, MethodBase __originalMethod)
		{
			return ScaleReads(input, (FieldInfo f) => TurretRange(f, __originalMethod.Name.StartsWith("Search_", StringComparison.Ordinal) ? 0.5f : 0.7f));
		}

		// M02 短视：炮塔射程 -30%、索敌 -50%，机甲武器射程 -30%
		private static void InstallMyopia(Harmony h)
		{
			PatchReaders(h, typeof(Mecha), "MyopiaMecha", MechaRange);
			PatchReaders(h, typeof(PlayerAction_Combat), "MyopiaMecha", MechaRange);
			PatchReaders(h, typeof(TurretComponent), "MyopiaTurret", (FieldInfo f) => TurretRange(f, 0.7f));
		}

		// M01 星图迷雾：隐藏未到访星系的详情
		private static void InstallStarFog(Harmony h)
		{
			Postfix(h, typeof(UIStarmap), "UpdateCursorView", "FogCursor");
			InstallFogPanel(h, typeof(UIStarDetail), "FogStarPanel", "OnStarDataSet");
			InstallFogPanel(h, typeof(UIPlanetDetail), "FogPlanetPanel", "OnPlanetDataSet");
		}

		private static void InstallFogPanel(Harmony h, Type owner, string close, string dataSet)
		{
			string[] array = new string[2] { "_OnOpen", dataSet };
			foreach (string name in array)
			{
				h.Patch(Patch.Method(owner, name), Callback("RestoreFogPanel"), Callback(close));
			}
			Postfix(h, owner, "_OnUpdate", close);
			h.Patch(Patch.Method(owner, "OnTabButtonClick", typeof(int)), Callback("RestoreFogPanel"), Callback(close));
			Prefix(h, owner, "_OnClose", "RestoreFogPanel");
		}

		private static bool HasLanded(StarData star)
		{
			if (star?.planets == null)
			{
				return true;
			}
			PlanetData[] planets = star.planets;
			foreach (PlanetData planetData in planets)
			{
				if (planetData != null && planetData.type != EPlanetType.Gas && (planetData == GameMain.localPlanet || planetData.factory != null))
				{
					return true;
				}
			}
			return false;
		}

		private static void FogCursor(UIStarmap __instance, object ___cursorViewDisplayObject, ref bool ___forceUpdateCursorView)
		{
			StarData starData = null;
			if (___cursorViewDisplayObject is UIStarmapStar uIStarmapStar)
			{
				starData = uIStarmapStar.star;
			}
			else if (___cursorViewDisplayObject is UIStarmapPlanet { planet: var planet })
			{
				starData = planet?.star;
			}
			else if (___cursorViewDisplayObject is UIStarmapDFHive { hive: var hive })
			{
				starData = hive?.starData;
			}
			if (starData != null && !HasLanded(starData) && __instance.cursorViewTrans.gameObject.activeSelf)
			{
				__instance.cursorViewText.text = "星图迷雾：未登陆星系";
				Text cursorViewText = __instance.cursorViewText;
				__instance.cursorViewTrans.sizeDelta = new Vector2(cursorViewText.preferredWidth * 0.5f + 44f, cursorViewText.preferredHeight * 0.5f + 14f);
				__instance.cursorRightDeco.sizeDelta = new Vector2(__instance.cursorViewTrans.sizeDelta.y - 12f, 5f);
				___forceUpdateCursorView = true;
			}
		}

		private static void FogStarPanel(UIStarDetail __instance)
		{
			if (UIGame.viewMode != EViewMode.Starmap || HasLanded(__instance.star))
			{
				RestoreFogPanel(__instance);
				return;
			}
			HideFogGroup(__instance, __instance.baseInfoGroupGo);
			HideFogGroup(__instance, __instance.typeText?.gameObject);
		}

		private static void FogPlanetPanel(UIPlanetDetail __instance)
		{
			if (UIGame.viewMode != EViewMode.Starmap || HasLanded(__instance.planet?.star))
			{
				RestoreFogPanel(__instance);
				return;
			}
			HideFogGroup(__instance, __instance.baseInfoGroupGo);
			HideFogGroup(__instance, __instance.planetDescGroupGo);
			HideFogGroup(__instance, __instance.typeText?.gameObject);
		}

		private static void HideFogGroup(ManualBehaviour panel, GameObject target)
		{
			if (!(target == null) && target.activeSelf)
			{
				List<GameObject> active = FogGroups.GetOrCreateValue(panel).active;
				if (!active.Contains(target))
				{
					active.Add(target);
				}
				target.SetActive(value: false);
			}
		}

		private static void RestoreFogPanel(ManualBehaviour __instance)
		{
			if (!FogGroups.TryGetValue(__instance, out var value))
			{
				return;
			}
			foreach (GameObject item in value.active)
			{
				if (item != null)
				{
					item.SetActive(value: true);
				}
			}
			value.active.Clear();
		}

		// ===== M06 震荡攻击 =====
		// 伊卡洛斯被敌方攻击命中时，移动参数（walkPower / walkSpeed / jumpSpeed）临时压低到 30%，0.1 秒后还原。
		// 实现依据：这三个字段只在建机甲/读档时赋值（Mecha.FreeMode），运行期不会重算，因此可以安全地临时缩放。
		private const long ShockSlowTicks = 6L;

		private const double ShockSlowFactor = 0.3;

		private static bool shockSlowActive;

		private static long shockSlowUntil = -1L;

		private static double shockSavedWalkPower;

		private static float shockSavedWalkSpeed;

		private static float shockSavedJumpSpeed;

		private static void InstallShockSlow(Harmony h)
		{
			Prefix(h, typeof(SkillSystem), "DamageObject", "ShockSlow", typeof(int), typeof(int), Target, Target);
			Postfix(h, typeof(GameLogic), "LogicFrame", "RestoreShockSlow");
		}

		private static void ShockSlow(ref SkillTarget target)
		{
			if ((int)target.type != 15)
			{
				return;
			}
			Player mainPlayer = GameMain.mainPlayer;
			if (mainPlayer == null || !mainPlayer.isAlive || mainPlayer.sailing)
			{
				return;
			}
			Mecha mecha = mainPlayer.mecha;
			if (mecha == null)
			{
				return;
			}
			if (!shockSlowActive)
			{
				shockSlowActive = true;
				shockSavedWalkPower = mecha.walkPower;
				shockSavedWalkSpeed = mecha.walkSpeed;
				shockSavedJumpSpeed = mecha.jumpSpeed;
				mecha.walkPower *= ShockSlowFactor;
				mecha.walkSpeed = (float)((double)mecha.walkSpeed * ShockSlowFactor);
				mecha.jumpSpeed = (float)((double)mecha.jumpSpeed * ShockSlowFactor);
			}
			shockSlowUntil = GameMain.gameTick + ShockSlowTicks;
		}

		private static void RestoreShockSlow()
		{
			if (!shockSlowActive)
			{
				return;
			}
			Player mainPlayer = GameMain.mainPlayer;
			if (mainPlayer == null || GameMain.gameTick < shockSlowUntil)
			{
				return;
			}
			Mecha mecha = mainPlayer.mecha;
			if (mecha != null)
			{
				mecha.walkPower = shockSavedWalkPower;
				mecha.walkSpeed = shockSavedWalkSpeed;
				mecha.jumpSpeed = shockSavedJumpSpeed;
			}
			shockSlowActive = false;
			shockSlowUntil = -1L;
		}

	}
}
