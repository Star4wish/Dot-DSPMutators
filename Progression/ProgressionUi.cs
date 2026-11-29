// 进度 UI（对应设计文档 §5.8 UI）：右下角经验环 + 右侧词条侧栏 + 三选一窗口。
//
// 全部用 uGUI 运行时自建，不依赖游戏内部预制体；字体从现有 Text 里挑含中文字形的那个。
// 圆形底图与进度环用 64×64 的运行时贴图（MakeCircle）生成，不占资源文件。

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
	internal sealed class ProgressionUi : IDisposable
	{
		private const float RingSize = 44f;

		private static readonly Color Backdrop = new Color32(12, 24, 34, 246);

		private static readonly Color ButtonColor = new Color32(29, 53, 65, byte.MaxValue);

		private static readonly Color IcarusColor = new Color32(111, 230, 240, byte.MaxValue);

		private static readonly Color FogColor = new Color32(byte.MaxValue, 186, 122, byte.MaxValue);

		private static readonly Color BodyColor = new Color32(214, 228, 233, byte.MaxValue);

		private static readonly Vector2 Center = new Vector2(0.5f, 0.5f);

		private static readonly Vector2 TopLeft = new Vector2(0f, 1f);

		private RectTransform overlay;

		private RectTransform ring;

		private Text clock;

		private Image xpFill;

		private Text levelText;

		private RectTransform tooltip;

		private Text tooltipText;

		private Text toggleText;

		private RectTransform sidebar;

		private Text icarusTraits;

		private Text darkFogTraits;

		private Text icarusHeader;

		private Text darkFogHeader;

		private Button pendingButton;

		private RectTransform choice;

		private RectTransform choiceWindow;

		private Text choiceHeader;

		private readonly Text[] choiceTitles = new Text[3];

		private readonly Text[] choiceEffects = new Text[3];

		private readonly Vector3[] corners = new Vector3[4];

		private Sprite diskSprite;

		private Sprite ringSprite;

		private Font font;

		private Progression state;

		private Catalog.Factor[] choices = Array.Empty<Catalog.Factor>();

		private Catalog.Factor[] shownChoices;

		private Catalog.Factor[] shownIcarusTraits;

		private Catalog.Factor[] shownFogTraits;

		private int announcedLevel;

		private int shownLevel = -1;

		private int shownRemaining = -1;

		private int sidebarLevel = -1;

		private int sidebarFogLevel = -1;

		internal void Update(Progression current)
		{
			UIRoot instance = UIRoot.instance;
			UIGame uIGame = ((instance != null) ? instance.uiGame : null);
			UIMechaEnergy uIMechaEnergy = ((uIGame != null) ? uIGame.energyBar : null);
			if (uIMechaEnergy == null || uIMechaEnergy.energyText == null || uIMechaEnergy.energyText.font == null || instance.overlayCanvas == null)
			{
				return;
			}
			if (overlay == null || overlay.parent != instance.overlayCanvas.transform)
			{
				Reset();
				Build(instance.overlayCanvas.transform, uIGame, uIMechaEnergy);
			}
			state = current;
			choices = state.PendingChoices ?? Array.Empty<Catalog.Factor>();
			bool flag = uIGame.active && uIGame.gameObject.activeInHierarchy && (uIGame.escMenu == null || !uIGame.escMenu.active);
			overlay.gameObject.SetActive(flag);
			if (!flag)
			{
				return;
			}
			UpdateRing();
			RefreshSidebar();
			if (VFInput.escape && UIMessageBox.activeCount == 0 && (choice.gameObject.activeSelf || sidebar.gameObject.activeSelf))
			{
				VFInput.UseEscape();
				if (choice.gameObject.activeSelf)
				{
					CloseChoice();
				}
				else
				{
					sidebar.gameObject.SetActive(value: false);
				}
				return;
			}
			if (choices.Length != 3)
			{
				choice.gameObject.SetActive(value: false);
				return;
			}
			if (state.PendingLevel != announcedLevel && UIMessageBox.activeCount == 0)
			{
				ShowChoice();
			}
			if (choice.gameObject.activeSelf)
			{
				RefreshChoice();
			}
		}

		private void Build(Transform canvas, UIGame game, UIMechaEnergy hud)
		{
			overlay = CreateRect(canvas, "DSPMutators UI");
			Stretch(overlay);
			font = FindLabelFont(game, hud.energyText.font);
			BuildRing();
			BuildSidebar();
			BuildChoice();
		}

		private static Font FindLabelFont(UIGame game, Font fallback)
		{
			if (fallback.HasCharacter('伊') && fallback.HasCharacter('级'))
			{
				return fallback;
			}
			Text[] componentsInChildren = game.GetComponentsInChildren<Text>(includeInactive: true);
			for (int i = 0; i < componentsInChildren.Length; i++)
			{
				Font font = componentsInChildren[i].font;
				if (font != null && font.HasCharacter('伊') && font.HasCharacter('级'))
				{
					return font;
				}
			}
			return fallback;
		}

		private void BuildRing()
		{
			UIFpsStat uIFpsStat = UIRoot.instance.GetComponentInChildren<UIFpsStat>(includeInactive: true) ?? UnityEngine.Object.FindObjectOfType<UIFpsStat>(includeInactive: true);
			clock = ((uIFpsStat != null) ? uIFpsStat.timeTextComp : null);
			ring = CreateRect(overlay, "DSPMutators Level Ring");
			Place(ring, Center, Center, Vector2.zero, new Vector2(44f, 44f));
			if (diskSprite == null)
			{
				diskSprite = MakeCircle("Mutator level background", 0f, 31f);
			}
			if (ringSprite == null)
			{
				ringSprite = MakeCircle("Mutator XP ring", 25f, 31f);
			}
			Paint(ring, new Color32(9, 25, 34, 245), raycast: true).sprite = diskSprite;
			Paint(FullRect(ring, "XP Track"), new Color32(62, 90, 100, byte.MaxValue)).sprite = ringSprite;
			xpFill = Paint(FullRect(ring, "XP Fill"), IcarusColor);
			xpFill.sprite = ringSprite;
			xpFill.type = Image.Type.Filled;
			xpFill.fillMethod = Image.FillMethod.Radial360;
			xpFill.fillOrigin = 2;
			xpFill.fillClockwise = true;
			levelText = Label(FullRect(ring, "Level Value"), 18, IcarusColor, TextAnchor.MiddleCenter, FontStyle.Bold);
			tooltip = CreateRect(ring, "XP Tooltip Background");
			Place(tooltip, new Vector2(0.5f, 1f), new Vector2(0.5f, 0f), new Vector2(0f, 8f), new Vector2(200f, 34f));
			Paint(tooltip, Backdrop);
			tooltipText = Label(FullRect(tooltip, "XP Tooltip", 8f, 8f), 13, Color.white, TextAnchor.MiddleCenter);
			tooltip.gameObject.SetActive(value: false);
			EventTrigger trigger = ring.gameObject.AddComponent<EventTrigger>();
			Attach(trigger, EventTriggerType.PointerEnter, () =>
			{
				tooltip.gameObject.SetActive(value: true);
			});
			Attach(trigger, EventTriggerType.PointerExit, () =>
			{
				tooltip.gameObject.SetActive(value: false);
			});
		}

		private void UpdateRing()
		{
			Rect rect = overlay.rect;
			float y = rect.yMin + 22f + 5f;
			float value = rect.xMax - 102f;
			if (clock != null && clock.gameObject.activeInHierarchy)
			{
				RectTransform rectTransform = clock.rectTransform;
				rectTransform.GetWorldCorners(corners);
				float x = overlay.InverseTransformPoint(corners[2]).x;
				float x2 = overlay.InverseTransformPoint(corners[0]).x;
				float num = (x - x2) / Mathf.Max(1f, rectTransform.rect.width);
				float num2 = Mathf.Max(64f, clock.preferredWidth) * num;
				value = x - num2 - 22f - 9f;
			}
			Vector2 vector = new Vector2(Mathf.Clamp(value, rect.xMin + 22f, rect.xMax - 22f), y);
			ring.anchoredPosition = vector;
			if (tooltip.gameObject.activeSelf)
			{
				PositionTooltip(rect, vector);
			}
			bool flag = state.Level >= state.MaximumLevel;
			xpFill.fillAmount = (flag ? 1f : ((float)state.ExperienceInLevel / (float)Math.Max(1, state.ExperienceForLevel)));
			int level = state.Level;
			int experienceRemaining = state.ExperienceRemaining;
			if (shownLevel != level || shownRemaining != experienceRemaining)
			{
				shownLevel = level;
				shownRemaining = experienceRemaining;
				levelText.text = level.ToString();
				tooltipText.text = (flag ? "伊卡洛斯已达当前等级上限" : $"距离下一级还差 {experienceRemaining} 经验");
			}
		}

		private void PositionTooltip(Rect bounds, Vector2 ringPosition)
		{
			float num = tooltip.rect.width / 2f + 4f;
			float x = Mathf.Clamp(ringPosition.x, bounds.xMin + num, bounds.xMax - num) - ringPosition.x;
			bool flag = ringPosition.y + 22f + 8f + tooltip.rect.height < bounds.yMax;
			tooltip.anchorMin = (tooltip.anchorMax = new Vector2(0.5f, flag ? 1 : 0));
			tooltip.pivot = new Vector2(0.5f, (!flag) ? 1 : 0);
			tooltip.anchoredPosition = new Vector2(x, flag ? 8f : (-8f));
		}

		private void BuildSidebar()
		{
			RectTransform rectTransform = CreateRect(overlay, "Mutator Toggle");
			Vector2 vector = new Vector2(1f, 0.5f);
			Place(rectTransform, vector, vector, new Vector2(-10f, 0f), new Vector2(34f, 102f));
			MakeButton(rectTransform, () =>
			{
				sidebar.gameObject.SetActive(!sidebar.gameObject.activeSelf);
			});
			toggleText = Label(FullRect(rectTransform, "Toggle Label"), 14, IcarusColor, TextAnchor.MiddleCenter, FontStyle.Bold);
			sidebar = CreateRect(overlay, "Mutator Sidebar");
			sidebar.anchorMin = new Vector2(1f, 0.3f);
			sidebar.anchorMax = new Vector2(1f, 0.7f);
			sidebar.pivot = vector;
			sidebar.anchoredPosition = new Vector2(-54f, 0f);
			sidebar.sizeDelta = new Vector2(322f, 0f);
			Paint(sidebar, Backdrop, raycast: true);
			RectTransform rectTransform2 = CreateRect(sidebar, "Sidebar Heading");
			rectTransform2.anchorMin = new Vector2(0f, 1f);
			rectTransform2.anchorMax = Vector2.one;
			rectTransform2.offsetMin = new Vector2(16f, -48f);
			rectTransform2.offsetMax = new Vector2(-14f, -8f);
			Label(rectTransform2, 20, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold).text = "突变因子";
			RectTransform rectTransform3 = FullRect(sidebar, "Trait List", 16f, 15f, 52f, 54f);
			Paint(rectTransform3, Color.clear, raycast: true);
			rectTransform3.gameObject.AddComponent<RectMask2D>();
			ScrollRect scrollRect = rectTransform3.gameObject.AddComponent<ScrollRect>();
			RectTransform rectTransform4 = CreateRect(rectTransform3, "Traits Content");
			rectTransform4.anchorMin = TopLeft;
			rectTransform4.anchorMax = Vector2.one;
			rectTransform4.pivot = TopLeft;
			rectTransform4.sizeDelta = Vector2.zero;
			rectTransform4.anchoredPosition = Vector2.zero;
			VerticalLayoutGroup verticalLayoutGroup = rectTransform4.gameObject.AddComponent<VerticalLayoutGroup>();
			verticalLayoutGroup.spacing = 8f;
			verticalLayoutGroup.childControlWidth = true;
			verticalLayoutGroup.childControlHeight = true;
			verticalLayoutGroup.childForceExpandWidth = true;
			verticalLayoutGroup.childForceExpandHeight = false;
			rectTransform4.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
			scrollRect.viewport = rectTransform3;
			scrollRect.content = rectTransform4;
			scrollRect.horizontal = false;
			scrollRect.movementType = ScrollRect.MovementType.Clamped;
			scrollRect.scrollSensitivity = 27f;
			icarusHeader = Label(CreateRect(rectTransform4, "Icarus Heading"), 16, IcarusColor, TextAnchor.UpperLeft, FontStyle.Bold);
			icarusTraits = Label(CreateRect(rectTransform4, "Icarus Traits"), 14, BodyColor, TextAnchor.UpperLeft);
			darkFogHeader = Label(CreateRect(rectTransform4, "Dark Fog Heading"), 16, FogColor, TextAnchor.UpperLeft, FontStyle.Bold);
			darkFogTraits = Label(CreateRect(rectTransform4, "Dark Fog Traits"), 14, BodyColor, TextAnchor.UpperLeft);
			darkFogTraits.verticalOverflow = VerticalWrapMode.Overflow;
			icarusTraits.verticalOverflow = VerticalWrapMode.Overflow;
			RectTransform rectTransform5 = CreateRect(sidebar, "Pending Choice");
			rectTransform5.anchorMin = Vector2.zero;
			rectTransform5.anchorMax = new Vector2(1f, 0f);
			rectTransform5.offsetMin = new Vector2(16f, 12f);
			rectTransform5.offsetMax = new Vector2(-15f, 44f);
			pendingButton = MakeButton(rectTransform5, ShowChoice);
			Label(FullRect(rectTransform5, "Pending Choice Label"), 14, IcarusColor, TextAnchor.MiddleCenter, FontStyle.Bold).text = "查看待选词条";
			sidebar.gameObject.SetActive(value: false);
		}

		private void RefreshSidebar()
		{
			bool flag = choices.Length == 3;
			Text text = toggleText;
			string text2;
			if (sidebar.gameObject.activeSelf)
			{
				text2 = "收\n起";
			}
			else
			{
				text2 = (flag ? "待\n选\n词\n条" : "突\n变\n因\n子");
			}
			text.text = text2;
			if (sidebar.gameObject.activeSelf)
			{
				pendingButton.gameObject.SetActive(flag);
				if (sidebarLevel != state.Level)
				{
					sidebarLevel = state.Level;
					icarusHeader.text = $"伊卡洛斯 · Lv.{sidebarLevel}";
				}
				if (sidebarFogLevel != state.FogLevel)
				{
					sidebarFogLevel = state.FogLevel;
					darkFogHeader.text = $"黑雾 · Lv.{sidebarFogLevel}";
				}
				if (shownIcarusTraits != state.IcarusFactors)
				{
					icarusTraits.text = FormatTraits(shownIcarusTraits = state.IcarusFactors);
				}
				if (shownFogTraits != state.FogFactors)
				{
					darkFogTraits.text = FormatTraits(shownFogTraits = state.FogFactors);
				}
			}
		}

		private static string FormatTraits(Catalog.Factor[] factors)
		{
			if (factors == null || factors.Length == 0)
			{
				return "暂无词条";
			}
			return string.Join("\n\n", factors.Select((Catalog.Factor factor) => factor.Name + "\n" + factor.Description));
		}

		private void BuildChoice()
		{
			choice = FullRect(overlay, "Mutator Choice");
			Paint(choice, new Color32(0, 7, 12, 160), raycast: true);
			choiceWindow = CreateRect(choice, "Choice Window");
			Place(choiceWindow, Center, Center, Vector2.zero, new Vector2(560f, 336f));
			Paint(choiceWindow, Backdrop, raycast: true);
			RectTransform rectTransform = CreateRect(choiceWindow, "Choice Heading");
			rectTransform.anchorMin = TopLeft;
			rectTransform.anchorMax = Vector2.one;
			rectTransform.offsetMin = new Vector2(20f, -56f);
			rectTransform.offsetMax = new Vector2(-126f, -15f);
			choiceHeader = Label(rectTransform, 21, Color.white, TextAnchor.MiddleLeft, FontStyle.Bold);
			RectTransform rectTransform2 = CreateRect(choiceWindow, "Later");
			Place(rectTransform2, Vector2.one, Vector2.one, new Vector2(-18f, -18f), new Vector2(94f, 32f));
			MakeButton(rectTransform2, CloseChoice);
			Label(FullRect(rectTransform2, "Later Label"), 14, BodyColor, TextAnchor.MiddleCenter).text = "稍后选择";
			for (int i = 0; i < choiceTitles.Length; i++)
			{
				int index = i;
				RectTransform rectTransform3 = CreateRect(choiceWindow, "Choice " + (i + 1));
				rectTransform3.anchorMin = TopLeft;
				rectTransform3.anchorMax = Vector2.one;
				rectTransform3.offsetMin = new Vector2(20f, -144 - 86 * i);
				rectTransform3.offsetMax = new Vector2(-20f, -66 - 86 * i);
				MakeButton(rectTransform3, () =>
				{
					SelectChoice(index);
				});
				choiceTitles[i] = Label(FullRect(rectTransform3, "Trait Name", 14f, 12f, 4f, 43f), 17, IcarusColor, TextAnchor.MiddleLeft, FontStyle.Bold);
				choiceTitles[i].verticalOverflow = VerticalWrapMode.Overflow;
				choiceEffects[i] = Label(FullRect(rectTransform3, "Trait Effect", 14f, 12f, 38f, 6f), 14, BodyColor, TextAnchor.UpperLeft);
			}
			choice.gameObject.SetActive(value: false);
		}

		private void ShowChoice()
		{
			if (choices.Length == 3 && UIMessageBox.activeCount <= 0)
			{
				announcedLevel = state.PendingLevel;
				choice.SetAsLastSibling();
				choice.gameObject.SetActive(value: true);
				RefreshChoice();
			}
		}

		private void CloseChoice()
		{
			choice.gameObject.SetActive(value: false);
		}

		private void RefreshChoice()
		{
			float num = Mathf.Clamp(overlay.rect.width - 44f, 340f, 560f);
			if (!Mathf.Approximately(choiceWindow.rect.width, num))
			{
				choiceWindow.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, num);
			}
			if (shownChoices != choices)
			{
				shownChoices = choices;
				choiceHeader.text = $"伊卡洛斯 Lv.{state.PendingLevel} · 三选一";
				for (int i = 0; i < choices.Length; i++)
				{
					choiceTitles[i].text = choices[i].Name;
					choiceEffects[i].text = choices[i].Description;
				}
			}
		}

		private void SelectChoice(int index)
		{
			if (index < choices.Length && state.Choose(choices[index].Id))
			{
				CloseChoice();
			}
		}

		internal void Reset()
		{
			if (overlay != null)
			{
				overlay.gameObject.SetActive(value: false);
				UnityEngine.Object.Destroy(overlay.gameObject);
			}
			overlay = null;
			state = null;
			choices = Array.Empty<Catalog.Factor>();
			announcedLevel = 0;
			shownLevel = (shownRemaining = (sidebarLevel = (sidebarFogLevel = -1)));
			shownIcarusTraits = (shownFogTraits = (shownChoices = null));
		}

		public void Dispose()
		{
			Reset();
			DestroyCircle(diskSprite);
			DestroyCircle(ringSprite);
			diskSprite = (ringSprite = null);
		}

		private static RectTransform CreateRect(Transform parent, string name)
		{
			RectTransform component = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
			component.gameObject.layer = parent.gameObject.layer;
			component.SetParent(parent, worldPositionStays: false);
			return component;
		}

		private static RectTransform FullRect(Transform parent, string name, float left = 0f, float right = 0f, float top = 0f, float bottom = 0f)
		{
			RectTransform rectTransform = CreateRect(parent, name);
			Stretch(rectTransform);
			rectTransform.offsetMin = new Vector2(left, bottom);
			rectTransform.offsetMax = new Vector2(0f - right, 0f - top);
			return rectTransform;
		}

		private static void Stretch(RectTransform rect)
		{
			rect.anchorMin = Vector2.zero;
			rect.anchorMax = Vector2.one;
			rect.offsetMin = (rect.offsetMax = Vector2.zero);
		}

		private static void Place(RectTransform rect, Vector2 anchor, Vector2 pivot, Vector2 position, Vector2 size)
		{
			rect.anchorMin = (rect.anchorMax = anchor);
			rect.pivot = pivot;
			rect.anchoredPosition = position;
			rect.sizeDelta = size;
		}

		private static Image Paint(RectTransform rect, Color color, bool raycast = false)
		{
			Image image = rect.gameObject.AddComponent<Image>();
			image.color = color;
			image.raycastTarget = raycast;
			return image;
		}

		private Text Label(RectTransform rect, int size, Color color, TextAnchor align, FontStyle style = FontStyle.Normal)
		{
			Text text = rect.gameObject.AddComponent<Text>();
			text.font = font;
			text.fontSize = size;
			text.fontStyle = style;
			text.alignment = align;
			text.color = color;
			text.raycastTarget = false;
			return text;
		}

		private static Button MakeButton(RectTransform rect, Action onclick)
		{
			Image targetGraphic = Paint(rect, ButtonColor, raycast: true);
			Button button = rect.gameObject.AddComponent<Button>();
			button.targetGraphic = targetGraphic;
			button.colors = new ColorBlock
			{
				normalColor = Color.white,
				highlightedColor = new Color32(151, 234, byte.MaxValue, byte.MaxValue),
				pressedColor = new Color32(116, 203, 221, byte.MaxValue),
				selectedColor = new Color32(193, 241, byte.MaxValue, byte.MaxValue),
				disabledColor = new Color32(132, 141, 146, byte.MaxValue),
				colorMultiplier = 1f,
				fadeDuration = 0.08f
			};
			button.onClick.AddListener(() =>
			{
				onclick();
			});
			return button;
		}

		private static void Attach(EventTrigger trigger, EventTriggerType type, Action action)
		{
			EventTrigger.Entry entry = new EventTrigger.Entry
			{
				eventID = type
			};
			entry.callback.AddListener((BaseEventData _) =>
			{
				action();
			});
			trigger.triggers.Add(entry);
		}

		private static Sprite MakeCircle(string name, float inner, float outer)
		{
			Texture2D texture2D = new Texture2D(64, 64, TextureFormat.RGBA32, mipChain: false)
			{
				name = name,
				wrapMode = TextureWrapMode.Clamp,
				hideFlags = HideFlags.HideAndDontSave
			};
			Color32[] array = new Color32[4096];
			for (int i = 0; i < 64; i++)
			{
				for (int j = 0; j < 64; j++)
				{
					float num = (float)j + 0.5f - 32f;
					float num2 = (float)i + 0.5f - 32f;
					float num3 = Mathf.Sqrt(num * num + num2 * num2);
					float num4 = ((inner > 0f) ? Mathf.Min(outer - num3, num3 - inner) : (outer - num3));
					array[i * 64 + j] = new Color32(byte.MaxValue, byte.MaxValue, byte.MaxValue, (byte)(Mathf.Clamp01(num4 + 0.5f) * 255f));
				}
			}
			texture2D.SetPixels32(array);
			texture2D.Apply(updateMipmaps: false, makeNoLongerReadable: true);
			return Sprite.Create(texture2D, new Rect(0f, 0f, 64f, 64f), Center);
		}

		private static void DestroyCircle(Sprite sprite)
		{
			if (!(sprite == null))
			{
				UnityEngine.Object.Destroy(sprite.texture);
				UnityEngine.Object.Destroy(sprite);
			}
		}

	}
}
