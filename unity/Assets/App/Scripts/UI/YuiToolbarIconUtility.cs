using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace YuiPhysicalAI.UI
{
    public static class YuiToolbarIconUtility
    {
        private const string SettingsIconPath = "YuiSymbols/settings";
        private const string SecretIconPath = "YuiSymbols/visibility_off";
        private const string HelpIconPath = "YuiSymbols/help";

        private static readonly Dictionary<string, Sprite> SpriteCache = new Dictionary<string, Sprite>();

        public static void ApplySettingsIcon(Button button)
        {
            ApplyFloatingIcon(button, SettingsIconPath, 0);
        }

        public static void ApplySecretIcon(Button button)
        {
            ApplyFloatingIcon(button, SecretIconPath, 1);
        }

        public static void ApplyHelpIcon(Button button)
        {
            ApplyFloatingIcon(button, HelpIconPath, 2);
        }

        public static void ApplyCloseIcon(Button button) => ApplyIcon(button, "YuiSymbols/close", 22f);
        public static void ApplyAttachmentIcon(Button button)
        {
            ApplyIcon(button, "YuiSymbols/attach_file", 22f);
            var old=button != null ? button.transform.Find("Paperclip") : null;
            if(old!=null) old.gameObject.SetActive(false);
        }

        public static void PositionFloatingIcon(Button button, int index)
        {
            if (button == null) return;
            var rect = (RectTransform)button.transform;
            var parentRect = rect.parent as RectTransform;
            var canvas = button.GetComponentInParent<Canvas>();
            var rootRect = canvas != null ? canvas.rootCanvas.transform as RectTransform : parentRect;
            if (rootRect == null) rootRect = parentRect;
            if (rootRect == null) return;

            var viewportSize = rootRect.rect.size;
            if (viewportSize.x <= 1f || viewportSize.y <= 1f)
            {
                viewportSize = new Vector2(Mathf.Max(390f, Screen.width), Mathf.Max(600f, Screen.height));
            }

            var parentSize = parentRect != null && parentRect.rect.size.x > 1f && parentRect.rect.size.y > 1f
                ? parentRect.rect.size
                : viewportSize;

            var safe = Screen.safeArea;
            var scaleX = Screen.width > 0 ? viewportSize.x / Screen.width : 1f;
            var scaleY = Screen.height > 0 ? viewportSize.y / Screen.height : 1f;
            var rightSafe = Screen.width > 0 ? Mathf.Max(0f, (Screen.width - safe.xMax) * scaleX) : 0f;
            var topSafe = Screen.height > 0 ? Mathf.Max(0f, (Screen.height - safe.yMax) * scaleY) : 0f;

            var landscape = viewportSize.x > viewportSize.y;
            var buttonSize = landscape ? 68f : 96f;
            var iconSize = landscape ? 32f : 44f;
            var gap = landscape ? 12f : 16f;
            var rightMargin = landscape ? 24f : 28f;
            var topMargin = landscape ? 24f : 32f;

            // PortraitSafeArea is centered in rootCanvas; extend to full-screen SafeArea top-right.
            var extraRight = parentRect != null && parentRect != rootRect
                ? Mathf.Max(0f, (viewportSize.x - parentSize.x) * 0.5f)
                : 0f;
            var extraTop = parentRect != null && parentRect != rootRect
                ? Mathf.Max(0f, (viewportSize.y - parentSize.y) * 0.5f)
                : 0f;

            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.one;
            rect.sizeDelta = new Vector2(buttonSize, buttonSize);
            rect.anchoredPosition = new Vector2(
                extraRight - rightMargin - rightSafe,
                extraTop - topMargin - topSafe - index * (buttonSize + gap));

            var iconTransform = rect.Find("Icon");
            if (iconTransform is RectTransform iconRect)
            {
                iconRect.sizeDelta = new Vector2(iconSize, iconSize);
            }
        }

        private static void ApplyFloatingIcon(Button button, string path, int index)
        {
            ApplyIcon(button, path, 24f);
            PositionFloatingIcon(button, index);
        }

        private static void ApplyIcon(Button button, string resourcePath, float padding)
        {
            if (button == null)
            {
                return;
            }

            var sprite = LoadSprite(resourcePath);
            if (sprite == null)
            {
                return;
            }

            YuiUiTheme.ButtonStyle(button);
            HideTextLabels(button.transform);

            var icon = EnsureIconImage(button.transform);
            icon.sprite = sprite;
            icon.preserveAspect = true;
            icon.raycastTarget = false;
            icon.color = YuiUiTheme.Text;

            var iconRect = icon.GetComponent<RectTransform>();
            iconRect.anchorMin = iconRect.anchorMax = iconRect.pivot = new Vector2(.5f,.5f);
            iconRect.sizeDelta = new Vector2(48,48);
            iconRect.anchoredPosition = Vector2.zero;
            icon.transform.SetAsLastSibling();
        }

        public static Sprite LoadSymbol(string name) => LoadSprite("YuiSymbols/" + name);

        private static Sprite LoadSprite(string resourcePath)
        {
            if (SpriteCache.TryGetValue(resourcePath, out var sprite))
            {
                return sprite;
            }

            var texture = Resources.Load<Texture2D>(resourcePath);
            if (texture == null)
            {
                Debug.LogWarning($"Yui toolbar icon not found: Resources/{resourcePath}");
                return null;
            }

            sprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, texture.width, texture.height),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect);
            SpriteCache[resourcePath] = sprite;
            return sprite;
        }

        private static Image EnsureIconImage(Transform parent)
        {
            var iconTransform = parent.Find("Icon");
            if (iconTransform != null && iconTransform.TryGetComponent<Image>(out var existing))
            {
                return existing;
            }

            var iconObject = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            iconObject.transform.SetParent(parent, false);
            return iconObject.GetComponent<Image>();
        }

        private static void HideTextLabels(Transform parent)
        {
            var labels = parent.GetComponentsInChildren<Text>(true);
            foreach (var label in labels)
            {
                label.gameObject.SetActive(false);
            }
        }
    }
}
