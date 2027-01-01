using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace YuiPhysicalAI.UI
{
    // Use the legacy uGUI Text mesh so wrapping, scrolling and hit regions agree.
    // Rich text stays off. Only the URL list parsed by YuiChatLinkUtility is actionable.
    [RequireComponent(typeof(Text))]
    public sealed class YuiInlineCitation : BaseMeshEffect, IPointerClickHandler
    {
        private readonly List<(Rect bounds, string url)> hits = new();
        private readonly List<(int start, int end, string url)> markers = new();
        private static readonly Regex Index = new Regex(@"\[([1-9][0-9]?)\]");

        public void Bind(string text, IReadOnlyList<YuiChatLink> links)
        {
            markers.Clear();
            hits.Clear();
            if (links != null && links.Count != 0)
                foreach (Match m in Index.Matches(text))
                {
                    int n = int.Parse(m.Groups[1].Value);
                    if (n <= links.Count) markers.Add((m.Index, m.Index + m.Length, links[n-1].Url));
                }
            graphic.raycastTarget = markers.Count > 0;
            graphic.SetVerticesDirty();
        }

        public override void ModifyMesh(VertexHelper mesh)
        {
            hits.Clear();
            if (!IsActive() || markers.Count == 0) return;
            var label = graphic as Text;
            if (!label || label.supportRichText) return;
            // Depending on the font Unity may emit no quad for spaces/line breaks.
            // If a glyph cannot be mapped reliably leave the independent source rows.
            var text = label.text;
            int mode = GlyphLayout(text, mesh.currentVertCount/4);
            if (mode < 0) return;
            int offset = 0, glyph = 0;
            var v = new UIVertex();
            foreach (var m in markers)
                for (int i = m.start; i < m.end && i < label.text.Length; ++i)
                {
                    while (offset < i)
                    {
                        if (Draws(text[offset],mode)) glyph++;
                        offset++;
                    }
                    var min = Vector2.positiveInfinity;
                    var max = Vector2.negativeInfinity;
                    for (int q = 4*glyph; q < 4*glyph+4; q++)
                    {
                        mesh.PopulateUIVertex(ref v, q);
                        v.color = new Color32(123, 215, 255, v.color.a);
                        mesh.SetUIVertex(v, q);
                        min = Vector2.Min(min, v.position);
                        max = Vector2.Max(max, v.position);
                    }
                    if (max.x > min.x && max.y > min.y)
                        hits.Add((Rect.MinMaxRect(min.x-4,min.y-6,max.x+4,max.y+6),m.url));
                }
        }

        private static bool Draws(char c, int format) =>
            format == 0 || (format == 1 ? c != '\n' && c != '\r' : c != '\n' && c != '\r' && c != ' ' && c != '\t');

        public static int GlyphLayout(string text, int quads)
        {
            if (quads == text.Length) return 0;
            for (int mode = 1; mode <= 2; mode++)
            {
                int count = 0;
                foreach (char c in text) if (Draws(c, mode)) ++count;
                if (count == quads) return mode;
            }
            return -1;
        }

        public void OnPointerClick(PointerEventData e)
        {
            if (e.dragging || e.button != PointerEventData.InputButton.Left ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(graphic.rectTransform, e.position, e.pressEventCamera, out var p)) return;
            foreach (var hit in hits)
                if (hit.bounds.Contains(p)) { Application.OpenURL(hit.url); return; }
        }
    }
}
