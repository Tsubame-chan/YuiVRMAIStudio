using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using YuiPhysicalAI.UI;

namespace YuiPhysicalAI.Tests
{
    // Agreed 2026-12-31 pivot: Talk is the standard startup screen, and the × button
    // (HideConsole) goes straight into the 360° viewer mode. Stage 3 landscape fixes
    // (full-canvas top-right utility icons, adaptive landscape Talk width) are kept.
    public sealed class YuiHomeNavigationTests
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

        private sealed class TalkHarness : System.IDisposable
        {
            public readonly GameObject CanvasGo;
            public readonly GameObject ChatGo;
            public readonly GameObject CameraGo;
            public readonly GameObject AvatarGo;
            public readonly YuiChatPanel Panel;
            public readonly YuiConsoleVisibilityController Visibility;
            public readonly InputField Input;
            public readonly Button HideButton;
            public readonly CanvasGroup Group;

            public TalkHarness()
            {
                CanvasGo = new GameObject("TalkTestCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                CanvasGo.GetComponent<RectTransform>().sizeDelta = new Vector2(1089f, 1904f);

                ChatGo = new GameObject("ChatPanel", typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
                ChatGo.transform.SetParent(CanvasGo.transform, false);
                Group = ChatGo.GetComponent<CanvasGroup>();
                Panel = ChatGo.AddComponent<YuiChatPanel>();

                var inputGo = new GameObject("InputField", typeof(RectTransform), typeof(Image), typeof(InputField));
                inputGo.transform.SetParent(ChatGo.transform, false);
                var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
                textGo.transform.SetParent(inputGo.transform, false);
                Input = inputGo.GetComponent<InputField>();
                Input.textComponent = textGo.GetComponent<Text>();

                var hideGo = new GameObject("HideConsoleButton", typeof(RectTransform), typeof(Image), typeof(Button));
                hideGo.transform.SetParent(ChatGo.transform, false);
                HideButton = hideGo.GetComponent<Button>();

                CameraGo = new GameObject("MainCamera", typeof(Camera));
                var cam = CameraGo.GetComponent<Camera>();
                AvatarGo = new GameObject("AvatarRoot");

                var visGo = new GameObject("VisibilityController");
                Visibility = visGo.AddComponent<YuiConsoleVisibilityController>();
                Visibility.Configure(ChatGo, HideButton, AvatarGo.transform, cam);

                typeof(YuiChatPanel).GetField("inputField", Flags).SetValue(Panel, Input);
            }

            public void Dispose()
            {
                if (Visibility != null) Object.DestroyImmediate(Visibility.gameObject);
                if (AvatarGo != null) Object.DestroyImmediate(AvatarGo);
                if (CameraGo != null) Object.DestroyImmediate(CameraGo);
                if (CanvasGo != null) Object.DestroyImmediate(CanvasGo);
            }
        }

        private static bool ConsoleVisible(YuiConsoleVisibilityController visibility) =>
            (bool)typeof(YuiConsoleVisibilityController).GetField("consoleVisible", Flags).GetValue(visibility);

        private static void SimulateTapWithoutDrag(YuiConsoleVisibilityController visibility)
        {
            typeof(YuiConsoleVisibilityController).GetField("pointerDown", Flags).SetValue(visibility, true);
            typeof(YuiConsoleVisibilityController).GetField("dragged", Flags).SetValue(visibility, false);
            var pointerModeField = typeof(YuiConsoleVisibilityController).GetField("pointerMode", Flags);
            pointerModeField.SetValue(visibility, System.Enum.ToObject(pointerModeField.FieldType, 1)); // Orbit
            typeof(YuiConsoleVisibilityController).GetMethod("EndPointer", Flags).Invoke(visibility, null);
        }

        [Test]
        public void DefaultStartup_ShowsTalk_CloseEntersViewerDirectly_TapReturnsToTalkWithDraft()
        {
            using var h = new TalkHarness();

            // 1. Default startup: Talk (console) is visible, no separate home column exists.
            Assert.That(ConsoleVisible(h.Visibility), Is.True, "Talk must be the default startup screen");
            Assert.That(typeof(YuiChatPanel).GetField("homeMenuRoot", Flags), Is.Null, "Always-on Home column must be removed");
            Assert.That(typeof(YuiChatPanel).GetMethod("RefreshHomeUi", Flags), Is.Null);
            Assert.That(h.CanvasGo.transform.Find("YuiHomeMenu"), Is.Null);

            const string draft = "明日までに資料をまとめたい";
            h.Input.text = draft;

            // 2. × goes directly to the 360° viewer mode (console hidden), not to a home screen.
            h.HideButton.onClick.Invoke();
            Assert.That(ConsoleVisible(h.Visibility), Is.False, "× must enter viewer mode directly");
            Assert.That(h.Group.alpha, Is.EqualTo(0f).Within(0.001f));
            Assert.That(h.Group.blocksRaycasts, Is.False);
            Assert.That(h.Input.text, Is.EqualTo(draft), "Unsent draft must survive entering viewer mode");

            // 3. Non-drag tap returns directly to Talk with the draft intact.
            SimulateTapWithoutDrag(h.Visibility);
            Assert.That(ConsoleVisible(h.Visibility), Is.True, "Tap without drag in viewer mode must return to Talk");
            Assert.That(h.Group.alpha, Is.EqualTo(1f).Within(0.001f));
            Assert.That(h.Group.interactable, Is.True);
            Assert.That(h.Input.text, Is.EqualTo(draft), "Unsent draft must survive viewer -> Talk");
        }

        private sealed class LayoutFixture : System.IDisposable
        {
            public readonly GameObject CanvasGo;
            public readonly GameObject SafeAreaGo;
            public readonly GameObject ChatGo;
            public readonly YuiChatPanel Panel;
            public readonly RectTransform ChatRect;
            public readonly RectTransform StatusRect;
            public readonly RectTransform InputRect;
            public readonly RectTransform ModeRect;
            public readonly RectTransform HistoryRect;
            public readonly RectTransform HideRect;
            public readonly RectTransform AttachRect;
            public readonly RectTransform RecordRect;
            public readonly RectTransform SendRect;
            public readonly GameObject[] UtilityButtons;

            public LayoutFixture(Vector2 canvasSize, Vector2 safeAreaSize)
            {
                CanvasGo = new GameObject("LayoutRootCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                CanvasGo.GetComponent<RectTransform>().sizeDelta = canvasSize;

                SafeAreaGo = new GameObject("PortraitSafeArea", typeof(RectTransform));
                SafeAreaGo.transform.SetParent(CanvasGo.transform, false);
                var safeRect = SafeAreaGo.GetComponent<RectTransform>();
                safeRect.anchorMin = safeRect.anchorMax = new Vector2(0.5f, 0.5f);
                safeRect.sizeDelta = safeAreaSize;

                ChatGo = new GameObject("ChatPanel", typeof(RectTransform), typeof(Image), typeof(CanvasGroup));
                ChatGo.transform.SetParent(SafeAreaGo.transform, false);
                ChatGo.SetActive(false);
                Panel = ChatGo.AddComponent<YuiChatPanel>();
                ChatRect = ChatGo.GetComponent<RectTransform>();

                ModeRect = Make("ChatInteractionMode", typeof(RectTransform)).GetComponent<RectTransform>();
                var statusGo = Make("StatusText", typeof(RectTransform), typeof(Text));
                StatusRect = statusGo.GetComponent<RectTransform>();
                HistoryRect = Make("HistoryButton", typeof(RectTransform), typeof(Image), typeof(Button)).GetComponent<RectTransform>();
                HideRect = Make("HideConsoleButton", typeof(RectTransform), typeof(Image), typeof(Button)).GetComponent<RectTransform>();
                var attachGo = Make("AttachButton", typeof(RectTransform), typeof(Image), typeof(Button));
                AttachRect = attachGo.GetComponent<RectTransform>();
                var inputGo = Make("InputField", typeof(RectTransform), typeof(Image), typeof(InputField));
                InputRect = inputGo.GetComponent<RectTransform>();
                var recordGo = Make("RecordButton", typeof(RectTransform), typeof(Image), typeof(Button));
                RecordRect = recordGo.GetComponent<RectTransform>();
                var sendGo = Make("SendButton", typeof(RectTransform), typeof(Image), typeof(Button));
                SendRect = sendGo.GetComponent<RectTransform>();
                var workGo = Make("WorkActionButton", typeof(RectTransform), typeof(Image), typeof(Button));

                var settings = new GameObject("YuiSettingsButton", typeof(RectTransform), typeof(Image), typeof(Button));
                settings.transform.SetParent(SafeAreaGo.transform, false);
                var secret = new GameObject("YuiSecretModeButton", typeof(RectTransform), typeof(Image), typeof(Button));
                secret.transform.SetParent(SafeAreaGo.transform, false);
                var help = new GameObject("YuiHelpButton", typeof(RectTransform), typeof(Image), typeof(Button));
                help.transform.SetParent(SafeAreaGo.transform, false);
                UtilityButtons = new[] { settings, secret, help };

                typeof(YuiChatPanel).GetField("statusText", Flags).SetValue(Panel, statusGo.GetComponent<Text>());
                typeof(YuiChatPanel).GetField("historyButton", Flags).SetValue(Panel, HistoryRect.GetComponent<Button>());
                typeof(YuiChatPanel).GetField("composerAttachButton", Flags).SetValue(Panel, attachGo.GetComponent<Button>());
                typeof(YuiChatPanel).GetField("inputField", Flags).SetValue(Panel, inputGo.GetComponent<InputField>());
                typeof(YuiChatPanel).GetField("recordButton", Flags).SetValue(Panel, recordGo.GetComponent<Button>());
                typeof(YuiChatPanel).GetField("sendButton", Flags).SetValue(Panel, sendGo.GetComponent<Button>());
                typeof(YuiChatPanel).GetField("workActionButton", Flags).SetValue(Panel, workGo.GetComponent<Button>());
                typeof(YuiChatPanel).GetField("secretModeButton", Flags).SetValue(Panel, secret.GetComponent<Button>());
            }

            private GameObject Make(string name, params System.Type[] components)
            {
                var go = new GameObject(name, components);
                go.transform.SetParent(ChatGo.transform, false);
                return go;
            }

            public void Refresh() =>
                typeof(YuiChatPanel).GetMethod("RefreshConversationLayout", Flags).Invoke(Panel, null);

            public void Dispose()
            {
                if (CanvasGo != null) Object.DestroyImmediate(CanvasGo);
            }
        }

        [Test]
        public void LandscapeLayout_AnchorsTopRightUtilityIconsAndExpandsTalkPanel()
        {
            // 1280×758 screen through the 1080×1920 CanvasScaler (match 0.5) is about 1871×1108 canvas units.
            using var f = new LayoutFixture(new Vector2(1871f, 1108f), new Vector2(623f, 1108f));
            f.Refresh();

            Assert.That(f.ChatRect.sizeDelta.x, Is.GreaterThanOrEqualTo(900f), "Talk panel should expand for landscape instead of staying narrow inside PortraitSafeArea");
            Assert.That(f.ChatRect.sizeDelta.x, Is.LessThanOrEqualTo(1871f), "Talk panel must stay inside the landscape screen");
            Assert.That(f.StatusRect.sizeDelta.x, Is.GreaterThanOrEqualTo(200f), "StatusText width must not collapse in landscape");
            Assert.That(f.InputRect.sizeDelta.x, Is.GreaterThanOrEqualTo(400f), "Composer inputField must have room for a single-line placeholder");

            var expectedExtraRight = (1871f - 623f) * 0.5f;
            foreach (var btnGo in f.UtilityButtons)
            {
                var r = btnGo.GetComponent<RectTransform>();
                Assert.That(r.anchoredPosition.x, Is.GreaterThan(expectedExtraRight - 100f),
                    btnGo.name + " must anchor near full-screen top-right, not PortraitSafeArea center-right");
                Assert.That(r.sizeDelta.x, Is.LessThanOrEqualTo(80f), btnGo.name + " should stay reasonably sized in landscape");
            }

            Assert.That(f.SafeAreaGo.transform.Find("YuiHomeMenu"), Is.Null, "No always-on Home column in landscape");
        }

        [TestCase(1089f, 1904f, TestName = "PortraitLayout_732x1280_PreservesExistingTalkLayout")]
        [TestCase(979f, 2118f, TestName = "PortraitLayout_390x844_PreservesExistingTalkLayout")]
        public void PortraitLayout_PreservesExistingTalkLayout(float canvasWidth, float canvasHeight)
        {
            // Canvas-unit sizes for the 732×1280 and 390×844 portrait screens (CanvasScaler 1080×1920, match 0.5).
            using var f = new LayoutFixture(new Vector2(canvasWidth, canvasHeight), new Vector2(canvasWidth, canvasHeight));
            f.Refresh();

            // Pre-Stage-2 portrait formulas (YuiChatPanel.Modern.cs before the home work).
            var width = Mathf.Min(1080f, canvasWidth * 0.94f);
            var height = Mathf.Min(canvasHeight * 0.78f, Mathf.Max(530f, canvasHeight * 0.40f));
            Assert.That(f.ChatRect.sizeDelta.x, Is.EqualTo(width).Within(0.5f), "Portrait Talk width must match the existing layout");
            Assert.That(f.ChatRect.sizeDelta.y, Is.EqualTo(height).Within(0.5f), "Portrait Talk height must match the existing layout");
            Assert.That(f.ChatRect.anchoredPosition.y, Is.EqualTo(canvasHeight * 0.02f).Within(0.5f));

            AssertRect(f.ModeRect, 24f, height - 96f, 238f, 80f, "ChatInteractionMode");
            Assert.That(f.StatusRect.anchoredPosition.x, Is.EqualTo(282f).Within(8f), "StatusText x stays close to the existing portrait layout");
            Assert.That(f.StatusRect.sizeDelta.x, Is.GreaterThanOrEqualTo(width - 548f - 1f), "StatusText must not be narrower than the existing portrait layout");
            AssertRect(f.HistoryRect, width - 238f, height - 96f, 120f, 80f, "HistoryButton");
            AssertRect(f.HideRect, width - 104f, height - 96f, 80f, 80f, "HideConsoleButton");
            AssertRect(f.AttachRect, 24f, 24f, 88f, 112f, "AttachButton");
            AssertRect(f.InputRect, 126f, 24f, width - 382f, 112f, "InputField");
            AssertRect(f.RecordRect, width - 242f, 24f, 96f, 112f, "RecordButton");
            AssertRect(f.SendRect, width - 132f, 24f, 108f, 112f, "SendButton");

            // Utility icons stay inside the portrait column (no landscape offset) at the portrait size.
            foreach (var btnGo in f.UtilityButtons)
            {
                var r = btnGo.GetComponent<RectTransform>();
                Assert.That(r.anchoredPosition.x, Is.LessThanOrEqualTo(0f), btnGo.name + " must stay at the portrait top-right");
                Assert.That(r.sizeDelta.x, Is.EqualTo(96f).Within(0.5f), btnGo.name + " keeps the portrait size");
            }
        }

        private static void AssertRect(RectTransform rect, float x, float y, float w, float h, string label)
        {
            Assert.That(rect.anchoredPosition.x, Is.EqualTo(x).Within(0.5f), label + " x");
            Assert.That(rect.anchoredPosition.y, Is.EqualTo(y).Within(0.5f), label + " y");
            Assert.That(rect.sizeDelta.x, Is.EqualTo(w).Within(0.5f), label + " width");
            Assert.That(rect.sizeDelta.y, Is.EqualTo(h).Within(0.5f), label + " height");
        }
    }
}
