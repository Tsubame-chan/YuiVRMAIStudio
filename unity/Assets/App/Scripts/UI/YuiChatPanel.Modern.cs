using UnityEngine;
using UnityEngine.UI;
using YuiPhysicalAI.Core;

namespace YuiPhysicalAI.UI
{
    public sealed partial class YuiChatPanel
    {
        private Vector2 conversationLayoutSize;
        private Vector2 conversationParentSize;
        private int conversationLayoutState = -1;
        private Vector2 floatingToolbarLayoutSize;
        private Vector2 floatingToolbarParentSize;
        private Rect floatingToolbarSafeArea;
        private Button cachedFloatingSettingsButton;
        private Button cachedFloatingHelpButton;

        private void RefreshFloatingUtilityButtonsLayout()
        {
            var parent = transform.parent as RectTransform;
            var rootCanvas = GetComponentInParent<Canvas>()?.rootCanvas;
            var viewportRect = rootCanvas != null ? rootCanvas.transform as RectTransform : parent;
            if (viewportRect == null) return;

            var viewportSize = viewportRect.rect.size;
            var parentSize = parent != null ? parent.rect.size : viewportSize;
            var safe = Screen.safeArea;
            if (viewportSize == floatingToolbarLayoutSize
                && parentSize == floatingToolbarParentSize
                && safe == floatingToolbarSafeArea)
            {
                return;
            }

            floatingToolbarLayoutSize = viewportSize;
            floatingToolbarParentSize = parentSize;
            floatingToolbarSafeArea = safe;

            if (cachedFloatingSettingsButton == null && parent != null)
            {
                cachedFloatingSettingsButton = parent.Find("YuiSettingsButton")?.GetComponent<Button>();
            }
            if (cachedFloatingHelpButton == null && parent != null)
            {
                cachedFloatingHelpButton = parent.Find("YuiHelpButton")?.GetComponent<Button>();
            }

            YuiToolbarIconUtility.PositionFloatingIcon(cachedFloatingSettingsButton, 0);
            YuiToolbarIconUtility.PositionFloatingIcon(secretModeButton, 1);
            YuiToolbarIconUtility.PositionFloatingIcon(cachedFloatingHelpButton, 2);
        }

        private void RefreshConversationLayout()
        {
            RefreshFloatingUtilityButtonsLayout();
            var parent = transform.parent as RectTransform;
            if (parent == null || composerAttachButton == null) return;
            var rootCanvas = GetComponentInParent<Canvas>()?.rootCanvas;
            var viewportRect = rootCanvas != null ? rootCanvas.transform as RectTransform : parent;
            var parentSize = parent.rect.size;
            var viewportSize = viewportRect != null && viewportRect.rect.size.x > 1f && viewportRect.rect.size.y > 1f
                ? viewportRect.rect.size
                : parentSize;
            if (viewportSize.x <= 1f || viewportSize.y <= 1f) viewportSize = parentSize;

            var work = YuiChatRequestModes.IsWork(chatInteractionMode);
            var image = pendingVisionImageAttachment.HasImage || pendingDocument != null;
            var externalWork = work && !secretMode && workActionButton != null
                && (MuseTrialAvailable || HasCompanionWorkTrialConfig());
            var state = (work ? 1 : 0) | (image ? 2 : 0) | (externalWork ? 4 : 0);
            if (workActionButton != null)
            {
                workActionButton.gameObject.SetActive(externalWork);
                workActionButton.interactable = !isSending && !isRecording && !deviceSyncBusy && !realtimeStreamActive;
            }
            if (viewportSize == conversationLayoutSize
                && parentSize == conversationParentSize
                && state == conversationLayoutState) return;
            conversationLayoutSize = viewportSize;
            conversationParentSize = parentSize;
            conversationLayoutState = state;

            var rect = (RectTransform)transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, 0f);
            var landscape = viewportSize.x > viewportSize.y;
            var width = landscape
                ? Mathf.Min(1080f, viewportSize.x * 0.72f)
                : Mathf.Min(1080f, viewportSize.x * 0.94f);
            width = Mathf.Max(Mathf.Min(viewportSize.x * 0.94f, 640f), width);
            var effectiveHeightRef = landscape ? viewportSize.y : Mathf.Min(parentSize.y, viewportSize.y);
            var height = Mathf.Min(
                effectiveHeightRef * (landscape ? 0.56f : 0.78f),
                Mathf.Max(landscape ? 460f : 530f, effectiveHeightRef * (work ? 0.49f : 0.40f)));
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(0f, effectiveHeightRef * (work ? 0.035f : 0.02f));

            var compact = width < 760f;
            var pad = compact ? 16f : 24f;
            var gap = compact ? 10f : 14f;
            var modeWidth = compact ? Mathf.Clamp(width * 0.30f, 164f, 210f) : 238f;
            var closeWidth = compact ? 68f : 80f;
            var historyWidth = compact ? 96f : 120f;
            var closeX = width - pad - closeWidth;
            var historyX = closeX - gap - historyWidth;
            var statusX = pad + modeWidth + gap;
            var statusWidth = Mathf.Max(120f, historyX - gap - statusX);

            ConversationRect(transform.Find("ChatInteractionMode"), pad, height - 96f, modeWidth, 80f);
            ConversationRect(statusText?.transform, statusX, height - 100f, statusWidth, 88f);
            ConversationRect(historyButton?.transform, historyX, height - 96f, historyWidth, 80f);
            ConversationRect(transform.Find("HideConsoleButton"), closeX, height - 96f, closeWidth, 80f);

            var attachWidth = compact ? 72f : 88f;
            var recordWidth = compact ? 80f : 96f;
            var sendWidth = compact ? 92f : 108f;
            var workMenuWidth = externalWork ? (compact ? 60f : 64f) : 0f;
            var workMenuSlot = externalWork ? workMenuWidth + gap : 0f;
            var sendX = width - pad - workMenuSlot - sendWidth;
            var recordX = sendX - gap - recordWidth;
            var inputX = pad + attachWidth + gap;
            var inputWidth = Mathf.Max(180f, recordX - gap - inputX);

            ConversationRect(composerAttachButton.transform, pad, 24f, attachWidth, 112f);
            ConversationRect(inputField?.transform, inputX, 24f, inputWidth, 112f);
            ConversationRect(recordButton?.transform, recordX, 24f, recordWidth, 112f);
            ConversationRect(sendButton?.transform, sendX, 24f, sendWidth, 112f);
            if (externalWork) ConversationRect(workActionButton.transform, width - pad - workMenuWidth, 24f, workMenuWidth, 112f);

            ConversationRect(transform.Find("MicrophoneLevel"), pad, 143f, width - pad * 2f, 5f);
            var logBottom = image ? 238f : 158f;
            ConversationRect(scrollRect?.transform, pad, logBottom, width - pad * 2f, height - logBottom - 112f);
            if (image)
            {
                ConversationRect(composerImagePreview?.transform, pad, 160f, 64f, 64f);
                ConversationRect(composerRemoveAttachment?.transform, pad + 80f, 160f, width - pad * 2f - 80f, 64f);
            }
        }

        private static void ConversationRect(Transform target,float x,float y,float width,float height)
        {
            if (!(target is RectTransform rect)) return;
            rect.anchorMin=rect.anchorMax=rect.pivot=Vector2.zero;
            rect.anchoredPosition=new Vector2(x,y);rect.sizeDelta=new Vector2(width,height);
        }

        private void StyleConversationSurface()
        {
            YuiUiTheme.SurfaceOn(GetComponent<Image>(), YuiUiTheme.Surface);
            foreach (var button in new[] { composerAttachButton, composerRemoveAttachment, recordButton, historyButton, talkModeButton, workModeButton })
                YuiUiTheme.ButtonStyle(button);
            YuiUiTheme.ButtonStyle(sendButton, true);
            YuiToolbarIconUtility.ApplyCloseIcon(transform.Find("HideConsoleButton")?.GetComponent<Button>());
            YuiToolbarIconUtility.ApplyAttachmentIcon(composerAttachButton);
            if (inputField != null)
            {
                YuiControlAffordance.Input(inputField);
                inputField.caretColor = YuiUiTheme.Accent;
                inputField.customCaretColor = true;
                inputField.selectionColor = new Color(.6f,.5f,.85f,.4f);
                foreach (var text in inputField.GetComponentsInChildren<Text>(true))
                {
                    text.fontSize = YuiUiTypography.Body; text.resizeTextForBestFit = false;
                    text.color = text == inputField.textComponent ? YuiUiTheme.Text : YuiUiTheme.Muted;
                    text.rectTransform.offsetMin = new Vector2(18,12);
                    text.rectTransform.offsetMax = new Vector2(-18,-12);
                }
            }
            if (statusText != null) { statusText.fontSize = YuiUiTypography.Caption; statusText.color = YuiUiTheme.Muted; }
            if (scrollRect != null)
            {
                if (scrollRect.TryGetComponent<Image>(out var background)) background.color = Color.clear;
                if (scrollRect.viewport != null && scrollRect.viewport.TryGetComponent<Image>(out var viewport)) viewport.color = new Color(1,1,1,.01f);
            }
            if (composerMenuSurface != null)
            {
                YuiUiTheme.SurfaceOn(composerMenuSurface.GetComponent<Image>(), YuiUiTheme.Surface);
                foreach (var button in composerMenuSurface.GetComponentsInChildren<Button>(true)) YuiUiTheme.ButtonStyle(button);
            }
            var modeRoot = transform.Find("ChatInteractionMode") as RectTransform;
            if (modeRoot != null) Place(modeRoot,.035f,.875f,.30f,.975f);
            if (statusText != null) Place(statusText.rectTransform,.32f,.87f,.78f,.98f);
            var micLabel = transform.Find("MicrophoneDeviceText");
            if (micLabel != null) micLabel.gameObject.SetActive(false); // Full device name stays in Settings.
            UpdateChatInteractionModeUi();
            ConfigureConversationNavigation();
        }

        private void ConfigureConversationNavigation()
        {
            var close=transform.Find("HideConsoleButton")?.GetComponent<Button>();
            NavigationFor(talkModeButton,inputField,inputField,null,workModeButton);
            NavigationFor(workModeButton,inputField,inputField,talkModeButton,historyButton);
            NavigationFor(historyButton,workModeButton,inputField,workModeButton,close);
            NavigationFor(close,secretModeButton,sendButton,historyButton,null);
            NavigationFor(secretModeButton,close,close,close,close);
            NavigationFor(composerAttachButton,talkModeButton,talkModeButton,null,inputField);
            NavigationFor(inputField,workModeButton,talkModeButton,composerAttachButton,recordButton);
            NavigationFor(recordButton,workModeButton,workModeButton,inputField,sendButton);
            var workAction = workActionButton != null && workActionButton.gameObject.activeSelf ? workActionButton : null;
            NavigationFor(sendButton,close,close,recordButton,workAction);
            NavigationFor(workAction,close,close,sendButton,null);
        }

        private void MoveComposerFocus(bool reverse)
        {
            var current=UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject;
            var modal = savedDataPanel != null ? savedDataPanel.transform : avatarLibraryPanel != null ? avatarLibraryPanel.transform : composerMenu != null && composerMenu.gameObject.activeSelf ? composerMenuSurface : null;
            if (modal != null)
            {
                var choices = System.Array.FindAll(modal.GetComponentsInChildren<Selectable>(), c => c.isActiveAndEnabled && c.IsInteractable());
                if (choices.Length == 0) return;
                var at = System.Array.FindIndex(choices, c => c.gameObject == current);
                choices[(at + (reverse ? -1 : 1) + choices.Length) % choices.Length].Select();
                return;
            }
            if(current==null) return;
            // Do not steal focus from Settings, Help, source links or other dialogs.
            var controls=new Selectable[]{talkModeButton,workModeButton,historyButton,composerAttachButton,inputField,recordButton,sendButton,workActionButton,transform.Find("HideConsoleButton")?.GetComponent<Button>(),secretModeButton};
            var index=System.Array.FindIndex(controls,c=>c!=null && c.gameObject==current);
            if(index<0) return;
            for(var step=1;step<=controls.Length;step++)
            {
                var next=controls[(index+(reverse ? -step : step)+controls.Length)%controls.Length];
                if(next!=null && next.isActiveAndEnabled && next.IsInteractable()) {next.Select();return;}
            }
        }

        private static void NavigationFor(Selectable control,Selectable up,Selectable down,Selectable left,Selectable right)
        {
            if(control!=null) control.navigation=new Navigation {mode=Navigation.Mode.Explicit,selectOnUp=up,selectOnDown=down,selectOnLeft=left,selectOnRight=right};
        }
    }
}
