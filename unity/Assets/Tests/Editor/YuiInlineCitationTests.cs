using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using YuiPhysicalAI.UI;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiInlineCitationTests
    {
        [TestCase("例 [1]", 5, 0)]
        [TestCase("例 [1]", 4, 2)]
        [TestCase("a\n　b [1]", 7, 1)]
        [TestCase("a\n　b [1]", 6, 2)]
        [TestCase("a\n　b [1]", 4, -1)]
        public void MapVisibleGlyphsOrUseIndependentLinks(string text, int count, int mode) =>
            Assert.That(YuiInlineCitation.GlyphLayout(text,count),Is.EqualTo(mode));

        [Test]
        public void OnlyValidIndicesGetClickableRegionsAndRebindDisablesThem()
        {
            var obj = new GameObject("Body",typeof(RectTransform),typeof(Text),typeof(YuiInlineCitation));
            try
            {
                var label = obj.GetComponent<Text>();
                label.text = "A[1][9]";
                label.supportRichText = false;
                var inline = obj.GetComponent<YuiInlineCitation>();
                inline.Bind(label.text, new[] { new YuiChatLink("Page","https://example.org") });
                Assert.That(label.raycastTarget, Is.True);
                using var mesh = new VertexHelper();
                for(int i=0; i<label.text.Length; ++i)
                    for(int j=0; j<4; ++j)
                        mesh.AddVert(new Vector3(i*10+j%2,j/2,0), Color.white, Vector2.zero);
                inline.ModifyMesh(mesh);
                var v = new UIVertex();
                mesh.PopulateUIVertex(ref v,4);
                Assert.That(v.color.b,Is.GreaterThan(v.color.r));
                mesh.PopulateUIVertex(ref v,16);
                Assert.That(v.color.r,Is.EqualTo(255));
                inline.Bind("次の発言",null);
                Assert.That(label.raycastTarget,Is.False);
            }
            finally { Object.DestroyImmediate(obj); }
        }
    }
}
