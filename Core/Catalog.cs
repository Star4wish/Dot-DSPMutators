// 因子总表（对应设计文档 §5.1 Core/MutatorRegistry.cs）。
//
// 0.2.0 实际接入 18 条：黑雾 6 条（按进化等级解锁）+ 伊卡洛斯 12 条（每 3 级三选一）。
// 完整设计为 40 条（docs/突变因子清单.csv）；未接入的条目只保留在文档与 Name 表中。
// P06 潮汐锁定在文档中标注为「可选草案」，由配置 Draft/AllowDraftP06 控制是否进入奖励池。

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
	internal static class Catalog
	{
		internal sealed class Factor
		{
			internal readonly string Id;

			internal readonly string Description;

			internal readonly int FogLevel;

			internal string Name => Names[Id];

			internal Factor(string id, string description, int fogLevel = 0)
			{
				Id = id;
				Description = description;
				FogLevel = fogLevel;
			}
		}

		internal static readonly Factor[] Fog = new Factor[22]
		{
			new Factor("C15", "移速 +50%，攻击间隔缩短 20%，新进入战斗的单位生命 -20%。", 1),
			new Factor("C06", "单位被击毁后在 2 米内自爆，伤害为最大生命的 30%。", 5),
			new Factor("C10", "黑雾武器射程 +50%，索敌距离 +100%。", 5),
			new Factor("C04", "首次非致命受伤获得 5 秒护盾，吸收 100 + 等级 × 50 的伤害。", 10),
			new Factor("C19", "隐藏原版黑雾威胁和袭击方向提示。", 10),
			new Factor("R03", "黑雾威胁增量与进化经验 ×3。", 15),
			new Factor("C14", "黑雾被击毁后地面燃烧 10 秒（6 米），建筑与机甲每秒损失 2% 最大生命，不叠加。", 2),
			new Factor("C12", "黑雾基地被摧毁时核爆：3 秒预警后 30 米内建筑受到 2000 伤害。", 8),
			new Factor("C09", "黑雾单位被击毁时以满血复活一次（黑雾基地本体除外）。", 20),
			new Factor("C02", "黑雾单位死亡后在残骸附近孵化 2 只科技等级更低的地面单位（每 tick 有生成预算）。", 22),
			new Factor("C01", "每 10 游戏分钟向矿区空降 4–8 个地面黑雾单位，提前 30 秒预警，同时最多 3 波。", 25),
			new Factor("C05", "33% 黑雾携带电子瘟疫：死亡时感染 15 米内最多 3 个建筑或机甲，每秒损失 1% 最大生命，持续 150 秒，可刷新不叠加。", 30),
			new Factor("C07", "精英黑雾（ForceID 顶端一档）受伤时，若 12 米内有其他非精英单位，本次伤害只吃 10%。", 35),
			new Factor("C17", "每 55 秒生成 1 个复生者（上限 3），复生者每 55 秒复活 30 米内最近的黑雾尸体。", 40),
			new Factor("C18", "每 8 游戏分钟生成 1–2 个裂隙（上限 4），裂隙每 30 秒在周围刷 2 个黑雾单位，摧毁后停止。", 45),
			new Factor("E02", "每 1 游戏分钟一处有矿机的矿簇出现护盾核心，核心存活期间该矿簇采集 -90%，击毁核心即恢复。", 50),
			new Factor("C03", "黑雾单位死亡时，12 米内其他黑雾叠 1 层（最多 10 层，20 秒不刷新清零）：伤害 +10%/层、受伤 -1/1.1。", 55),
			new Factor("C08", "每 10 游戏分钟出现一个精英黑雾（上限 2）：伤害 ×3，12 米内友军伤害 ×1.2，自身受伤 ÷1.2，被击杀掉落补给。", 60),
			new Factor("C11", "每 30 游戏秒派出 2 个自杀单位（上限 8）：到达建筑 6 米内或超时后自爆，2 米内建筑受自身最大生命伤害。", 70),
			new Factor("R07", "玩家建筑被黑雾摧毁时，所有正在建造的黑雾基地建造进度前推。", 75),
			new Factor("C13", "黑雾建筑被攻击时，在旁临时生成一个黑雾炮塔，持续 15 秒（同一建筑 15 秒一次）。", 60),
			new Factor("C16", "黑雾单位造成伤害时有 10% 概率进化为更强原型。", 65)
		};

		internal static readonly Factor[] Icarus = new Factor[18]
		{
			new Factor("E01", "矿脉采集速度减半，每 5 游戏分钟投放装有 3–5 种资源的补给舱。"),
			new Factor("L01", "航速减半，航程能耗 ×2，物流塔充电功率 ×2。"),
			new Factor("L02", "发电容量 +50%，每 10 游戏分钟有一颗行星的电网断供 30 秒。"),
			new Factor("L03", "燃料机容量 ×2，相同发电量的燃料消耗 ×2。"),
			new Factor("M01", "星图隐藏未到访星系的详情。"),
			new Factor("M02", "炮塔和机甲的武器射程缩短，炮塔索敌距离减半。"),
			new Factor("M03", "机甲能量上限 ×2，自身发电与护盾恢复速度降低。"),
			new Factor("M05", "机甲和建筑对黑雾的伤害 ×2，受到黑雾的伤害也 ×2。"),
			new Factor("P02", "光伏发电归零，本地行星呈现永夜。"),
			new Factor("P07", "光伏与射线接收器容量 ×2，游戏中每 45 分钟触发 30 秒耀斑。"),
			new Factor("R05", "每 2 游戏分钟在附近投放装有 1–3 种资源的补给舱。"),
			new Factor("P06", "行星自转周期 ×3，公转周期 ×2。"),
			new Factor("E04", "每 30 游戏分钟随机一处有矿机的矿簇产物变为同级另一种资源，持续 10 分钟；矿机产物随之切换。"),
			new Factor("L05", "仓库、储液罐等无耗电仓储每座额外耗电 1 MW；缺电时按原版电网逻辑停机。"),
			new Factor("P04", "每 80 秒 3 轮 × 3 发天基打击，围绕机甲 5 米范围；行星护盾有能量时优先承伤。"),
			new Factor("M06", "伊卡洛斯被敌方攻击命中时，移动速度短暂降低（0.1 秒）。"),
			new Factor("R04", "每 5 游戏分钟在机甲附近投放一个黑雾货舱，30 秒内不拾取则被黑雾吸收、威胁 +20%。"),
			new Factor("R06", "每 10 游戏分钟随机卸下一个已挂载因子，替换为另一个因子。")
		};

		internal static readonly Dictionary<string, string> Names = new Dictionary<string, string>
		{
			["E01"] = "贫矿协议",
			["E02"] = "结晶壁垒",
			["E04"] = "矿脉嬗变",
			["L01"] = "物流迟滞",
			["L02"] = "电网超频",
			["L03"] = "燃料饥荒",
			["L05"] = "仓储税",
			["C01"] = "前置空降",
			["C02"] = "战场重组",
			["C03"] = "亡语复仇",
			["C04"] = "相位屏障",
			["C05"] = "电子瘟疫",
			["C06"] = "临界自爆",
			["C07"] = "适应装甲",
			["C08"] = "风暴英雄",
			["C09"] = "黑雾复生",
			["C10"] = "超视距",
			["C11"] = "弹幕封锁",
			["C12"] = "殉爆协议",
			["C13"] = "结构反击",
			["C14"] = "焦土政策",
			["C15"] = "超频突袭",
			["C16"] = "黑雾进化",
			["C17"] = "虚空复生者",
			["C18"] = "空间裂隙",
			["C19"] = "隐匿行军",
			["P02"] = "永夜",
			["P04"] = "天基轰击",
			["P06"] = "潮汐锁定",
			["P07"] = "恒星耀斑",
			["M01"] = "星图迷雾",
			["M02"] = "短视",
			["M03"] = "机甲过载",
			["M05"] = "双刃剑",
			["M06"] = "震荡攻击",
			["R03"] = "时间压力",
			["R04"] = "黑雾馈赠",
			["R05"] = "轨道补给",
			["R06"] = "混沌协议",
			["R07"] = "强行征用"
		};

		/// <summary>按 ID 在两套池子里查找因子定义；找不到返回 null。</summary>
		internal static Factor Find(string id)
		{
			for (int i = 0; i < Fog.Length; i++)
			{
				if (Fog[i].Id == id)
				{
					return Fog[i];
				}
			}
			for (int j = 0; j < Icarus.Length; j++)
			{
				if (Icarus[j].Id == id)
				{
					return Icarus[j];
				}
			}
			return null;
		}

	}
}
