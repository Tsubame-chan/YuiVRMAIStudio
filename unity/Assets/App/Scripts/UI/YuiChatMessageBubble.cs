using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace YuiPhysicalAI.UI
{
    public sealed class YuiChatMessageBubble : MonoBehaviour
    {
        [SerializeField] private RectTransform bubbleRect;
        [SerializeField] private LayoutElement bubbleElement;
        [SerializeField] private Image background;
        [SerializeField] private Text speakerText;
        [SerializeField] private Text bodyText;
        internal RectTransform BodyRect => bodyText != null ? bodyText.rectTransform : null;
        [SerializeField] private RectTransform actionsRect;
        [SerializeField] private Button copyButton;
        [SerializeField] private Text copyButtonText;
        [SerializeField] private Button linksButton;
        [SerializeField] private Text linksButtonText;
        [SerializeField] private RectTransform linksRect;

        private readonly List<GameObject> linkRows = new List<GameObject>();
        private static Sprite pillSprite;
        private bool linksExpanded;
        private Button saveButton;
        private Button editButton;
        private string resultMetadata;
        private string messageMode;
        private string messageSpeaker;
        private string copyText = string.Empty;
        private IReadOnlyList<YuiChatLink> currentLinks = System.Array.Empty<YuiChatLink>();

        public RectTransform RectTransform => transform as RectTransform;

        public static YuiChatMessageBubble CreateTemplate(Font font, Sprite bubbleSprite)
        {
            var root = new GameObject("YuiChatMessageBubbleTemplate", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            var view = root.AddComponent<YuiChatMessageBubble>();
            view.EnsureStructure(font, bubbleSprite);
            root.SetActive(false);
            return view;
        }

        public void Bind(
            string speaker,
            string text,
            float width,
            bool alignRight,
            Color backgroundColor,
            Color speakerColor,
            Color bodyColor,
            Font font,
            Sprite bubbleSprite,
            string originalText = null,
            IReadOnlyList<YuiChatLink> links = null,
            string resultMetadata = null, bool localizeBody = false, System.Action<string> editMessage = null, string mode = null)
        {
            EnsureStructure(font, bubbleSprite);
            this.resultMetadata = resultMetadata;
            messageMode = mode; messageSpeaker = speaker;
            copyText = originalText ?? text ?? string.Empty;
            currentLinks = links ?? System.Array.Empty<YuiChatLink>();
            const string separator = "\n\nSources\n";
            int end = text?.LastIndexOf(separator, System.StringComparison.Ordinal) ?? -1;
            bool cited = !alignRight && !localizeBody && speaker != "System" && end >= 0 && currentLinks.Count > 0;
            if (cited)
            {
                // Keep the original (with URLs) for copy/save. Expand real link controls
                // below the answer instead of drawing walls of duplicated URLs.
                var list = text.Substring(end + separator.Length);
                var rows = list.Split('\n');
                bool firstLink = rows[0].Contains("http");
                if ((firstLink || rows.Length > 1) && System.Array.TrueForAll(rows, line =>
                        line.Length == 0 || line.Contains("http") || line.StartsWith("参照先") || line.StartsWith("Pages consulted")))
                    text = text.Substring(0, end).TrimEnd();
                if (!text.Contains('\u0060'))
                    text = System.Text.RegularExpressions.Regex.Replace(text, @"\*\*([^\r\n*]+)\*\*", "$1");
            }
            // A long bibliography can fill the entire scrolled-to-bottom chat.
            // Leave inline citations active and expose single-action links immediately.
            linksExpanded = cited && currentLinks.Count == 1;

            if (speakerText != null)
            {
                speakerText.text = speaker;
                speakerText.color = speakerColor;
            }

            if (bodyText != null)
            {
                if (speaker == "System" || localizeBody) YuiUiLocalization.Set(bodyText,text); else bodyText.text = text;
                bodyText.color = bodyColor;
                var inline = bodyText.GetComponent<YuiInlineCitation>();
                if (cited && !inline) inline = bodyText.gameObject.AddComponent<YuiInlineCitation>();
                if (inline) inline.Bind(text, cited ? currentLinks : null);
            }

            if (background != null)
            {
                background.color = backgroundColor;
            }

            var rowLayout = GetComponent<HorizontalLayoutGroup>();
            if (rowLayout != null)
            {
                rowLayout.childAlignment = alignRight ? TextAnchor.UpperRight : TextAnchor.UpperLeft;
            }

            if (bubbleRect != null)
            {
                bubbleRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            }

            if (bubbleElement != null)
            {
                bubbleElement.preferredWidth = width;
                bubbleElement.flexibleWidth = 0f;
            }

            BindActionButtons(font);
            if (editMessage != null && alignRight && !localizeBody)
            {
                if (editButton == null) editButton = CreateActionButton("EditButton", actionsRect, "編集", font, 100f, new Color(1,1,1,.08f), Color.white);
                editButton.gameObject.SetActive(true);
                editButton.onClick.RemoveAllListeners();
                editButton.onClick.AddListener(() => editMessage(copyText));
            }
            else if (editButton != null) editButton.gameObject.SetActive(false);
        }

        private void EnsureStructure(Font font, Sprite bubbleSprite)
        {
            EnsureRootLayout();

            if (bubbleRect == null)
            {
                bubbleRect = FindChildRect(transform, "Bubble");
            }

            if (bubbleRect == null)
            {
                var bubble = new GameObject("Bubble", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter), typeof(LayoutElement));
                bubble.transform.SetParent(transform, false);
                bubbleRect = bubble.GetComponent<RectTransform>();
            }

            background = background != null ? background : bubbleRect.GetComponent<Image>();
            if (background == null)
            {
                background = bubbleRect.gameObject.AddComponent<Image>();
            }
            if (bubbleSprite != null)
            {
                background.sprite = bubbleSprite;
                background.type = Image.Type.Sliced;
            }

            var bubbleLayout = bubbleRect.GetComponent<VerticalLayoutGroup>();
            if (bubbleLayout == null)
            {
                bubbleLayout = bubbleRect.gameObject.AddComponent<VerticalLayoutGroup>();
            }
            bubbleLayout.padding = new RectOffset(22, 22, 18, 18);
            bubbleLayout.spacing = 7f;
            bubbleLayout.childAlignment = TextAnchor.UpperLeft;
            bubbleLayout.childControlWidth = true;
            bubbleLayout.childControlHeight = true;
            bubbleLayout.childForceExpandWidth = true;
            bubbleLayout.childForceExpandHeight = false;

            var fitter = bubbleRect.GetComponent<ContentSizeFitter>();
            if (fitter == null)
            {
                fitter = bubbleRect.gameObject.AddComponent<ContentSizeFitter>();
            }
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            bubbleElement = bubbleElement != null ? bubbleElement : bubbleRect.GetComponent<LayoutElement>();
            if (bubbleElement == null)
            {
                bubbleElement = bubbleRect.gameObject.AddComponent<LayoutElement>();
            }

            speakerText = speakerText != null ? speakerText : FindChildText(bubbleRect, "Speaker");
            if (speakerText == null)
            {
                speakerText = CreateText("Speaker", bubbleRect, YuiChatLogStyle.SpeakerFontSize, FontStyle.Bold, font);
            }

            bodyText = bodyText != null ? bodyText : FindChildText(bubbleRect, "Body");
            if (bodyText == null)
            {
                bodyText = CreateText("Body", bubbleRect, YuiChatLogStyle.BodyFontSize, FontStyle.Normal, font);
            }

            speakerText.fontSize = YuiChatLogStyle.SpeakerFontSize;
            bodyText.fontSize = YuiChatLogStyle.BodyFontSize;
            bodyText.lineSpacing = 1.08f;
            ApplyFont(speakerText, font);
            ApplyFont(bodyText, font);
            EnsureActions(font);
        }

        private void EnsureRootLayout()
        {
            var rowLayout = GetComponent<HorizontalLayoutGroup>();
            if (rowLayout == null)
            {
                rowLayout = gameObject.AddComponent<HorizontalLayoutGroup>();
            }
            rowLayout.padding = new RectOffset(0, 0, 0, 0);
            rowLayout.spacing = 0f;
            rowLayout.childControlWidth = false;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = false;

            var rowElement = GetComponent<LayoutElement>();
            if (rowElement == null)
            {
                rowElement = gameObject.AddComponent<LayoutElement>();
            }
            rowElement.minHeight = 56f;
            rowElement.flexibleWidth = 1f;
        }

        private static Text CreateText(string name, Transform parent, int size, FontStyle style, Font font)
        {
            var textObject = new GameObject(name, typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            textObject.transform.SetParent(parent, false);
            var text = textObject.GetComponent<Text>();
            text.fontSize = size;
            text.fontStyle = style;
            text.color = Color.white;
            text.alignment = TextAnchor.UpperLeft;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = name == "Body" ? VerticalWrapMode.Overflow : VerticalWrapMode.Truncate;
            text.supportRichText = false;
            ApplyFont(text, font);
            return text;
        }

        private void EnsureActions(Font font)
        {
            if (actionsRect == null)
            {
                actionsRect = FindChildRect(bubbleRect, "Actions");
            }

            if (actionsRect == null)
            {
                var actions = new GameObject("Actions", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                actions.transform.SetParent(bubbleRect, false);
                actionsRect = actions.GetComponent<RectTransform>();
            }

            var actionsLayout = actionsRect.GetComponent<HorizontalLayoutGroup>();
            if (actionsLayout == null)
            {
                actionsLayout = actionsRect.gameObject.AddComponent<HorizontalLayoutGroup>();
            }
            actionsLayout.spacing = 8f;
            actionsLayout.childAlignment = TextAnchor.MiddleLeft;
            actionsLayout.childControlWidth = false;
            actionsLayout.childControlHeight = true;
            actionsLayout.childForceExpandWidth = false;
            actionsLayout.childForceExpandHeight = false;

            var actionsElement = actionsRect.GetComponent<LayoutElement>();
            if (actionsElement == null)
            {
                actionsElement = actionsRect.gameObject.AddComponent<LayoutElement>();
            }
            actionsElement.minHeight = 44f;
            actionsElement.preferredHeight = 44f;

            copyButton = copyButton != null ? copyButton : FindChildButton(actionsRect, "CopyButton");
            if (copyButton == null)
            {
                copyButton = CreateActionButton(
                    "CopyButton",
                    actionsRect,
                    "Copy",
                    font,
                    100f,
                    new Color(1f, 1f, 1f, 0.08f),
                    new Color(0.86f, 0.9f, 1f, 0.92f));
            }
            if(saveButton==null)saveButton=FindChildButton(actionsRect,"SaveButton");
            if(saveButton==null)saveButton=CreateActionButton("SaveButton",actionsRect,"Save",font,100f,new Color(1f,1f,1f,.08f),Color.white);
            saveButton.onClick.RemoveAllListeners();saveButton.onClick.AddListener(SaveCurrentText);
            copyButtonText = copyButtonText != null ? copyButtonText : copyButton.GetComponentInChildren<Text>(true);

            linksButton = linksButton != null ? linksButton : FindChildButton(actionsRect, "LinksButton");
            if (linksButton == null)
            {
                linksButton = CreateActionButton(
                    "LinksButton",
                    actionsRect,
                    "Sources",
                    font,
                    156f,
                    new Color(0.38f, 0.58f, 0.95f, 0.22f),
                    new Color(0.9f, 0.95f, 1f, 0.96f));
            }
            linksButtonText = linksButtonText != null ? linksButtonText : linksButton.GetComponentInChildren<Text>(true);

            if (linksRect == null)
            {
                linksRect = FindChildRect(bubbleRect, "Links");
            }

            if (linksRect == null)
            {
                var linksObject = new GameObject("Links", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
                linksObject.transform.SetParent(bubbleRect, false);
                linksRect = linksObject.GetComponent<RectTransform>();
            }

            var linksLayout = linksRect.GetComponent<VerticalLayoutGroup>();
            if (linksLayout == null)
            {
                linksLayout = linksRect.gameObject.AddComponent<VerticalLayoutGroup>();
            }
            linksLayout.spacing = 6f;
            linksLayout.childAlignment = TextAnchor.UpperLeft;
            linksLayout.childControlWidth = true;
            linksLayout.childControlHeight = true;
            linksLayout.childForceExpandWidth = true;
            linksLayout.childForceExpandHeight = false;
        }

        private void BindActionButtons(Font font)
        {
            if(saveButton!=null)YuiUiLocalization.Set(saveButton.GetComponentInChildren<Text>(),"Save");
            var hasText = !string.IsNullOrWhiteSpace(copyText);
            var hasLinks = currentLinks != null && currentLinks.Count > 0;

            if (actionsRect != null)
            {
                actionsRect.gameObject.SetActive(hasText || hasLinks);
            }

            if (copyButton != null)
            {
                copyButton.gameObject.SetActive(hasText);
                copyButton.onClick.RemoveAllListeners();
                copyButton.onClick.AddListener(CopyCurrentText);
            }

            if (copyButtonText != null)
            {
                YuiUiLocalization.Set(copyButtonText,"Copy");
                ApplyFont(copyButtonText, font);
            }

            if (linksButton != null)
            {
                linksButton.gameObject.SetActive(hasLinks);
                linksButton.onClick.RemoveAllListeners();
                linksButton.onClick.AddListener(ToggleLinks);
            }

            if (linksButtonText != null)
            {
                YuiUiLocalization.Set(linksButtonText,hasLinks ? $"Sources {currentLinks.Count}" : "Sources");
                ApplyFont(linksButtonText, font);
            }

            RebuildLinkRows(font);
        }

        private void CopyCurrentText()
        {
            GUIUtility.systemCopyBuffer = copyText ?? string.Empty;
            if (copyButtonText != null)
            {
                YuiUiLocalization.Set(copyButtonText,"Done");
            }
        }

        private async void SaveCurrentText()
        {
            if (saveButton == null || !saveButton.interactable) return;
            var store = new YuiSavedResultStore(System.IO.Path.Combine(Application.persistentDataPath,"SavedResults"));
            var text = copyText ?? string.Empty;
            var metadata = resultMetadata;
            var mode = messageMode; var speaker = messageSpeaker;
            saveButton.interactable = false;
            try
            {
                await System.Threading.Tasks.Task.Run(() => store.Save(text, metadata, speaker, mode));
                if (this != null && saveButton != null) YuiUiLocalization.Set(saveButton.GetComponentInChildren<Text>(),"Saved");
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("Could not save answer: " + ex.Message);
                if (this != null && saveButton != null)
                { saveButton.interactable = true; YuiUiLocalization.Set(saveButton.GetComponentInChildren<Text>(),"Retry"); }
            }
        }

        private void ToggleLinks()
        {
            linksExpanded = !linksExpanded;
            if (linksRect != null)
            {
                linksRect.gameObject.SetActive(linksExpanded);
            }

            Canvas.ForceUpdateCanvases();
            if (bubbleRect != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(bubbleRect);
            }
            if (linksExpanded && linkRows.Count > 0)
            {
                // Reveal the first entry where it was expanded, including in older turns.
                YuiScrollIntoView.Reveal((RectTransform)linkRows[0].transform);
            }
        }

        private void RebuildLinkRows(Font font)
        {
            foreach (var row in linkRows)
            {
                if (row != null)
                {
                    Destroy(row);
                }
            }
            linkRows.Clear();

            var hasLinks = currentLinks != null && currentLinks.Count > 0;
            if (linksRect != null)
            {
                linksRect.gameObject.SetActive(hasLinks && linksExpanded);
            }

            if (!hasLinks || linksRect == null)
            {
                return;
            }

            foreach (var link in currentLinks)
            {
                var row = CreateLinkRow(linksRect, link, font, linkRows.Count + 1);
                linkRows.Add(row);
            }
        }

        private static Button CreateActionButton(
            string name,
            Transform parent,
            string label,
            Font font,
            float preferredWidth,
            Color backgroundColor,
            Color textColor)
        {
            var root = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            root.transform.SetParent(parent, false);

            var image = root.GetComponent<Image>();
            image.color = backgroundColor;
            image.sprite = ResolvePillSprite();
            image.type = Image.Type.Sliced;

            var element = root.GetComponent<LayoutElement>();
            element.minWidth = preferredWidth;
            element.preferredWidth = preferredWidth;
            element.minHeight = 44f;
            element.preferredHeight = 44f;

            var button = root.GetComponent<Button>();
            button.targetGraphic = image;

            var text = CreateText("Label", root.transform, YuiChatLogStyle.ActionFontSize, FontStyle.Bold, font);
            if (name != "OpenLinkButton") YuiUiLocalization.Set(text,label); else text.text = label;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = textColor;
            var textRect = text.transform as RectTransform;
            if (textRect != null)
            {
                textRect.anchorMin = Vector2.zero;
                textRect.anchorMax = Vector2.one;
                textRect.offsetMin = Vector2.zero;
                textRect.offsetMax = Vector2.zero;
            }

            return button;
        }

        private static GameObject CreateLinkRow(Transform parent, YuiChatLink link, Font font, int index)
        {
            var row = new GameObject("LinkRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            row.transform.SetParent(parent, false);

            var layout = row.GetComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(8, 8, 5, 5);
            layout.spacing = 8f;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            var element = row.GetComponent<LayoutElement>();
            element.minHeight = 82f;
            element.preferredHeight = 82f;

            var rowImage = row.AddComponent<Image>();
            rowImage.color = new Color(1f, 1f, 1f, 0.075f);
            rowImage.sprite = ResolvePillSprite();
            rowImage.type = Image.Type.Sliced;

            var openButton = CreateActionButton(
                "OpenLinkButton",
                row.transform,
                link.CompactLabel,
                font,
                190f,
                new Color(0f, 0f, 0f, 0f),
                new Color(0.9f, 0.95f, 1f, 0.98f));
            var openElement = openButton.GetComponent<LayoutElement>();
            openElement.preferredWidth = 210f;
            openElement.flexibleWidth = 1f;
            openElement.minHeight = 70f; openElement.preferredHeight = 70f;
            var openLabel = openButton.GetComponentInChildren<Text>(true);
            if (openLabel != null)
            {
                var host = System.Uri.TryCreate(link.Url, System.UriKind.Absolute, out var uri) ? uri.Host : "";
                var name = link.CompactLabel;
                openLabel.supportRichText = false;
                openLabel.text = $"[{index}] {host}" + (name.StartsWith(host) ? name.Substring(host.Length) : "  " + name);
                openLabel.color = new Color32(123, 215, 255, 255);
                openLabel.alignment = TextAnchor.MiddleLeft;
            }
            openButton.onClick.AddListener(() => Application.OpenURL(link.Url));

            var copyButton = CreateActionButton(
                "CopyLinkButton",
                row.transform,
                "Copy",
                font,
                54f,
                new Color(1f, 1f, 1f, 0.08f),
                new Color(0.86f, 0.9f, 1f, 0.92f));
            var copyElement = copyButton.GetComponent<LayoutElement>();
            copyElement.preferredWidth = 90f;
            copyButton.onClick.AddListener(() => GUIUtility.systemCopyBuffer = link.Url);

            return row;
        }

        private static void ApplyFont(Text text, Font font)
        {
            if (text != null && font != null)
            {
                text.font = font;
            }
        }

        private static Sprite ResolvePillSprite()
        {
            if (pillSprite == null)
            {
                pillSprite = YuiChatLogStyle.CreateRoundedBubbleSprite();
            }

            return pillSprite;
        }

        private static RectTransform FindChildRect(Transform parent, string childName)
        {
            if (parent == null)
            {
                return null;
            }

            for (var index = 0; index < parent.childCount; index++)
            {
                var child = parent.GetChild(index);
                if (child.name == childName)
                {
                    return child as RectTransform;
                }
            }

            return null;
        }

        private static Text FindChildText(Transform parent, string childName)
        {
            var child = FindChildRect(parent, childName);
            return child != null ? child.GetComponent<Text>() : null;
        }

        private static Button FindChildButton(Transform parent, string childName)
        {
            var child = FindChildRect(parent, childName);
            return child != null ? child.GetComponent<Button>() : null;
        }
    }
}
