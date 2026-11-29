// Harmony 反射辅助：按「声明类型 + 方法名 + 精确签名」取方法，避免重载歧义。
// 对应设计文档 §5.4「挂钩点清单（已从 Assembly-CSharp 核对签名）」。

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
	internal static class Patch
	{
		internal static MethodInfo Method(Type owner, string name, params Type[] signature)
		{
			return owner.GetMethod(name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, signature, null) ?? throw new MissingMethodException(owner.FullName, name);
		}

	}
}
