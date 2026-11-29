// 进度系统（对应设计文档 §5.1 Core/MutationRuntime.cs + Persistence/）。
//
// 经验：每项科研 100、每个黑雾击杀 5；第 1 级需 100，之后每级递增 35。
// 等级：3 级起每 3 级一次三选一，默认上限 27 级（P06 草案开启后 30 级）。
// 黑雾：读取存活基地/巢穴的最高进化等级，按 1/5/10/15 级解锁词条。
// 存档：不使用 .dsv 尾块，而是借用 GameHistoryData 的 4 个 feature 槽
//       （-2046010001..4 = 经验 / 黑雾峰值等级 / 已选词条位图 / 待选提案）。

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
	internal sealed class Progression : IDisposable
	{
		private sealed class ExperienceAward
		{
			internal GameData World;

			internal int Amount;
		}

		internal const int ExperienceKey = -2046010001;

		internal const int FogLevelKey = -2046010002;

		internal const int OwnedKey = -2046010003;

		internal const int OfferKey = -2046010004;

		private const int ResearchExperience = 100;

		private const int KillExperience = 5;

		private const int ChoiceInterval = 3;

		private const int ChoiceCount = 3;

		private const int ChoiceBits = 5;

		private const int ChoiceMask = 31;

		private static Progression instance;

		private readonly ConcurrentQueue<ExperienceAward> awards = new ConcurrentQueue<ExperienceAward>();

		private readonly System.Random random = new System.Random();

		private readonly HashSet<string> active = new HashSet<string>();

		private readonly HashSet<string> failed = new HashSet<string>();

		private readonly bool allowDraft;

		private readonly Func<Catalog.Factor, bool> applyFactor;

		private readonly Action removeFactors;

		private GameData world;

		private int experience;

		private int fogPeak;

		private int acquired;

		private int offer;

		private long nextFogScan;

		private bool warnedShortPool;

		internal int Level { get; private set; } = 1;

		internal int MaximumLevel { get; }

		internal int FogLevel { get; private set; }

		internal int ExperienceInLevel => experience - ExperienceAtLevel(Level);

		internal int ExperienceForLevel
		{
			get
			{
				if (Level != MaximumLevel)
				{
					return ExperienceAtLevel(Level + 1) - ExperienceAtLevel(Level);
				}
				return 0;
			}
		}

		internal int ExperienceRemaining => Math.Max(0, ExperienceForLevel - ExperienceInLevel);

		internal int PendingLevel => (CountOwned(acquired) + 1) * 3;

		internal Catalog.Factor[] PendingChoices { get; private set; } = Array.Empty<Catalog.Factor>();

		internal Catalog.Factor[] IcarusFactors { get; private set; } = Array.Empty<Catalog.Factor>();

		internal Catalog.Factor[] FogFactors { get; private set; } = Array.Empty<Catalog.Factor>();

		internal Progression(bool allowDraft, Func<Catalog.Factor, bool> applyFactor, Action removeFactors)
		{
			this.allowDraft = allowDraft;
			this.applyFactor = applyFactor;
			this.removeFactors = removeFactors;
			int num = Catalog.Icarus.Count(IsAvailable);
			MaximumLevel = (num - 3 + 1) * 3;
		}

		internal static int ExperienceAtLevel(int level)
		{
			int num = level - 1;
			return 100 * num + 35 * num * (num - 1) / 2;
		}

		internal static void InstallExperienceHooks(Harmony harmony, Progression progression)
		{
			instance = progression;
			Type type = typeof(CombatStat).MakeByRefType();
			harmony.Patch(Patch.Method(typeof(PlanetFactory), "KillEnemyFinally", typeof(int), type), new HarmonyMethod(typeof(Progression), "GroundKill"));
			harmony.Patch(Patch.Method(typeof(SpaceSector), "KillEnemyFinal", typeof(int), type), new HarmonyMethod(typeof(Progression), "SpaceKill"));
			harmony.Patch(Patch.Method(typeof(GameHistoryData), "Export", typeof(BinaryWriter)), new HarmonyMethod(typeof(Progression), "SaveExperience"));
		}

		private static void GroundKill(PlanetFactory __instance, int enemyId, ref CombatStat combatStat)
		{
			QueueKill(__instance.gameData, __instance.enemyPool, enemyId, combatStat);
		}

		private static void SpaceKill(SpaceSector __instance, int enemyId, ref CombatStat combatStat)
		{
			QueueKill(__instance.gameData, __instance.enemyPool, enemyId, combatStat);
		}

		private static void QueueKill(GameData game, EnemyData[] enemies, int enemyId, CombatStat stat)
		{
			Progression progression = instance;
			if (progression != null && game == progression.world && enemies != null && enemyId > 0 && enemyId < enemies.Length && enemies[enemyId].id == enemyId && stat.hpMax > 0 && stat.hp <= 0)
			{
				SkillTarget lastCaster = stat.lastCaster;
				if (lastCaster.type == ETargetType.Player || (lastCaster.id > 0 && (lastCaster.type == ETargetType.None || lastCaster.type == ETargetType.Craft || lastCaster.type == ETargetType.None)))
				{
					progression.awards.Enqueue(new ExperienceAward
					{
						World = game,
						Amount = 5
					});
				}
			}
		}

		private static void SaveExperience(GameHistoryData __instance)
		{
			Progression progression = instance;
			if (progression?.world != null && progression.world.history == __instance)
			{
				progression.DrainExperience();
			}
		}

		internal bool Update()
		{
			GameData data = GameMain.data;
			if (!GameMain.isRunning || GameMain.isEnded || DSPGame.IsMenuDemo || data?.history == null)
			{
				ReleaseWorld();
				return false;
			}
			if (world != data)
			{
				EnterWorld(data);
			}
			DrainExperience();
			if (GameMain.gameTick >= nextFogScan)
			{
				nextFogScan = GameMain.gameTick + 60;
				UpdateFog(HighestFogLevel(data));
			}
			EnsureOffer();
			return true;
		}

		private void EnterWorld(GameData game)
		{
			ReleaseWorld();
			world = game;
			GameHistoryData history = game.history;
			experience = Math.Max(0, history.GetFeatureValue(-2046010001));
			fogPeak = Math.Max(0, history.GetFeatureValue(-2046010002));
			acquired = history.GetFeatureValue(-2046010003) & ((1 << Catalog.Icarus.Length) - 1);
			offer = history.GetFeatureValue(-2046010004);
			RefreshLevel();
			Catalog.Factor[] fog = Catalog.Fog;
			foreach (Catalog.Factor factor in fog)
			{
				if (factor.FogLevel <= fogPeak)
				{
					Enable(factor);
				}
			}
			for (int j = 0; j < Catalog.Icarus.Length; j++)
			{
				if ((acquired & (1 << j)) != 0 && IsAvailable(Catalog.Icarus[j]))
				{
					Enable(Catalog.Icarus[j]);
				}
			}
			RefreshFactors();
			history.onTechUnlocked += OnTechUnlocked;
		}

		private void OnTechUnlocked(int techId, int level, bool unlockedDirect)
		{
			if (techId > 0 && !unlockedDirect && world != null)
			{
				awards.Enqueue(new ExperienceAward
				{
					World = world,
					Amount = 100
				});
			}
		}

		private void DrainExperience()
		{
			long num = 0L;
			ExperienceAward result;
			while (awards.TryDequeue(out result))
			{
				if (result.World == world)
				{
					num += result.Amount;
				}
			}
			if (num > 0)
			{
				GrantExperience((int)Math.Min(2147483647L, num));
			}
		}

		private void GrantExperience(int amount)
		{
			int num = ExperienceAtLevel(MaximumLevel);
			if (world != null && amount > 0 && experience < num)
			{
				experience = (int)Math.Min(num, (long)experience + (long)amount);
				world.history.SetFeatureValue(-2046010001, experience);
				RefreshLevel();
			}
		}

		private void RefreshLevel()
		{
			while (Level < MaximumLevel && experience >= ExperienceAtLevel(Level + 1))
			{
				Level++;
			}
		}

		private static int HighestFogLevel(GameData game)
		{
			if (!game.gameDesc.isCombatMode)
			{
				return 0;
			}
			int num = 0;
			EnemyDFHiveSystem[] array = game.spaceSector?.dfHivesByAstro;
			if (array != null)
			{
				EnemyDFHiveSystem[] array2 = array;
				foreach (EnemyDFHiveSystem enemyDFHiveSystem in array2)
				{
					if (enemyDFHiveSystem != null && enemyDFHiveSystem.isAlive)
					{
						num = Math.Max(num, enemyDFHiveSystem.evolve.level);
					}
				}
			}
			for (int j = 0; j < game.factoryCount; j++)
			{
				ObjectPool<DFGBaseComponent> objectPool = game.factories[j]?.enemySystem?.bases;
				if (objectPool?.buffer == null)
				{
					continue;
				}
				for (int k = 1; k < objectPool.cursor; k++)
				{
					DFGBaseComponent dFGBaseComponent = objectPool.buffer[k];
					if (dFGBaseComponent != null && dFGBaseComponent.id == k && dFGBaseComponent.enemyId > 0)
					{
						num = Math.Max(num, dFGBaseComponent.evolve.level);
					}
				}
			}
			return num;
		}

		private void UpdateFog(int level)
		{
			FogLevel = level;
			if (level <= fogPeak)
			{
				return;
			}
			List<string> list = new List<string>();
			Catalog.Factor[] fog = Catalog.Fog;
			foreach (Catalog.Factor factor in fog)
			{
				if (factor.FogLevel > fogPeak && factor.FogLevel <= level && Enable(factor))
				{
					list.Add(factor.Name);
				}
			}
			fogPeak = level;
			world.history.SetFeatureValue(-2046010002, fogPeak);
			RefreshFactors();
			if (list.Count > 0)
			{
				Announce(string.Format("黑雾 Lv.{0} 获得  {1}", level, string.Join("、", list)));
			}
		}

		private bool IsAvailable(Catalog.Factor factor)
		{
			if (!(factor.Id != "P06"))
			{
				return allowDraft;
			}
			return true;
		}

		private static int CountOwned(int bits)
		{
			int num = 0;
			for (int i = 0; i < Catalog.Icarus.Length; i++)
			{
				if ((bits & (1 << i)) != 0)
				{
					num++;
				}
			}
			return num;
		}

		private bool CanOffer(int i)
		{
			if (i >= 0 && i < Catalog.Icarus.Length && (acquired & (1 << i)) == 0 && IsAvailable(Catalog.Icarus[i]))
			{
				return !failed.Contains(Catalog.Icarus[i].Id);
			}
			return false;
		}

		private void EnsureOffer()
		{
			if (Level < PendingLevel || PendingChoices.Length != 0)
			{
				return;
			}
			if (!SetChoicesFromOffer())
			{
				List<int> list = Enumerable.Range(0, Catalog.Icarus.Length).Where(CanOffer).ToList();
				if (list.Count < 3)
				{
					if (!warnedShortPool)
					{
						warnedShortPool = true;
						Plugin.Warn("可用词条少于三个，保留此次奖励等待可用词条。");
					}
					return;
				}
				offer = 0;
				for (int i = 0; i < 3; i++)
				{
					int index = random.Next(list.Count);
					offer |= list[index] + 1 << i * 5;
					list.RemoveAt(index);
				}
				world.history.SetFeatureValue(-2046010004, offer);
				SetChoicesFromOffer();
			}
			Plugin.Report(string.Format("伊卡洛斯 Lv.{0} 待选  {1}", PendingLevel, string.Join("、", PendingChoices.Select((Catalog.Factor x) => x.Id))));
		}

		private bool SetChoicesFromOffer()
		{
			if (offer <= 0)
			{
				return false;
			}
			Catalog.Factor[] array = new Catalog.Factor[3];
			int num = 0;
			for (int i = 0; i < 3; i++)
			{
				int num2 = ((offer >> i * 5) & 0x1F) - 1;
				if (!CanOffer(num2) || (num & (1 << num2)) != 0)
				{
					return false;
				}
				array[i] = Catalog.Icarus[num2];
				num |= 1 << num2;
			}
			PendingChoices = array;
			return true;
		}

		internal bool Choose(string id)
		{
			if (world == null || world != GameMain.data)
			{
				return false;
			}
			Catalog.Factor factor = PendingChoices.FirstOrDefault((Catalog.Factor x) => x.Id == id);
			if (factor == null)
			{
				return false;
			}
			if (!Enable(factor))
			{
				Announce(factor.Name + " 加载失败，奖励保留。");
				ClearOffer();
				EnsureOffer();
				return false;
			}
			int pendingLevel = PendingLevel;
			acquired |= 1 << Array.IndexOf(Catalog.Icarus, factor);
			world.history.SetFeatureValue(-2046010003, acquired);
			ClearOffer();
			RefreshFactors();
			Announce($"伊卡洛斯 Lv.{pendingLevel} 获得  {factor.Name}");
			EnsureOffer();
			return true;
		}

		private void ClearOffer()
		{
			offer = 0;
			PendingChoices = Array.Empty<Catalog.Factor>();
			world.history.SetFeatureValue(-2046010004, 0);
		}

		private bool Enable(Catalog.Factor factor)
		{
			if (active.Contains(factor.Id))
			{
				return true;
			}
			if (failed.Contains(factor.Id))
			{
				return false;
			}
			if (applyFactor(factor))
			{
				active.Add(factor.Id);
				return true;
			}
			failed.Add(factor.Id);
			return false;
		}

		private void RefreshFactors()
		{
			IcarusFactors = Catalog.Icarus.Where((Catalog.Factor f) => active.Contains(f.Id)).ToArray();
			FogFactors = Catalog.Fog.Where((Catalog.Factor f) => active.Contains(f.Id)).ToArray();
		}

		private static void Announce(string message)
		{
			Plugin.Report(message);
			if (UIRoot.instance?.uiGame != null)
			{
				UIRealtimeTip.Popup(message);
			}
		}

		internal void ReleaseWorld()
		{
			if (world != null)
			{
				world.history.onTechUnlocked -= OnTechUnlocked;
				world = null;
				ExperienceAward result;
				while (awards.TryDequeue(out result))
				{
				}
				removeFactors();
				active.Clear();
				failed.Clear();
				experience = (fogPeak = (acquired = (offer = 0)));
				nextFogScan = 0L;
				warnedShortPool = false;
				Level = 1;
				FogLevel = 0;
				Catalog.Factor[] empty = (FogFactors = Array.Empty<Catalog.Factor>());
				PendingChoices = (IcarusFactors = empty);
			}
		}

		public void Dispose()
		{
			ReleaseWorld();
			if (instance == this)
			{
				instance = null;
			}
		}

	}
}
