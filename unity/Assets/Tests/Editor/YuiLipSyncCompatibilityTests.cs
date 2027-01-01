using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using YuiPhysicalAI.Avatar;
namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiLipSyncCompatibilityTests
    {
        [Test]
        public void PackageMouthAndSmoothedWeightStayWithTheirAvatar()
        {
            var root = new GameObject("Switch");
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero };
                foreach (var name in new[] { "CustomShape", "vrc.v_aa" })
                    mesh.AddBlendShapeFrame(name, 100, new[] { Vector3.forward }, new Vector3[1], new Vector3[1]);
                SkinnedMeshRenderer Face(string name)
                {
                    var face = new GameObject(name).AddComponent<SkinnedMeshRenderer>();
                    face.transform.SetParent(root.transform);
                    face.sharedMesh = mesh;
                    return face;
                }
                var first = Face("Package");
                first.gameObject.AddComponent<YuiAvatarPackageMetadata>().Configure("id", "Test", "", new[]
                {
                    new YuiAvatarPackageMetadata.Viseme { Vowel = "aa", BlendShape = "CustomShape" }
                });
                var next = Face("Plain");
                var sync = root.AddComponent<YuiSimpleLipSync>();
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                var set = typeof(YuiSimpleLipSync).GetMethod("SetVisemes", fields);
                var weight = typeof(YuiSimpleLipSync).GetField("currentWeight", fields);
                var speed = typeof(YuiSimpleLipSync).GetField("velocity", fields);
                var open = new object[] { 80f, 0f, 0f, 0f, 0f };
                sync.Configure(first.gameObject, null);
                set.Invoke(sync, open);
                Assert.AreEqual(80f, first.GetBlendShapeWeight(0));
                weight.SetValue(sync, 80f);
                speed.SetValue(sync, 20f);
                sync.Configure(next.gameObject, null);
                set.Invoke(sync, open);
                Assert.AreEqual(0f, next.GetBlendShapeWeight(0));
                Assert.AreEqual(80f, next.GetBlendShapeWeight(1));
                Assert.AreEqual(0f, weight.GetValue(sync));
                Assert.AreEqual(0f, speed.GetValue(sync));

                var noMouth = new GameObject("NoMouth");
                noMouth.transform.SetParent(root.transform);
                sync.Configure(noMouth, null);
                typeof(YuiSimpleLipSync).GetMethod("ResolveRenderer", fields).Invoke(sync, null);
                Assert.IsNull(typeof(YuiSimpleLipSync).GetField("faceRenderer", fields).GetValue(sync),
                    "Auto-discovery must not bind a sibling avatar.");
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void SharedMouthShapeKeepsStrongestVowelAndSwitchDoesNotDrivePreviousAvatar()
        {
            var first = new GameObject("First"); var second = new GameObject("Second");
            var controller = new GameObject("LipSync"); var mesh = new Mesh();
            mesh.vertices = new [] { Vector3.zero }; mesh.AddBlendShapeFrame("vrc.v_aa", 100, new [] { Vector3.forward }, new Vector3[1], new Vector3[1]);
            var renderer = first.AddComponent<SkinnedMeshRenderer>(); renderer.sharedMesh = mesh;
            try
            {
                var sync = controller.AddComponent<YuiSimpleLipSync>(); sync.Configure(first, null);
                var set = typeof(YuiSimpleLipSync).GetMethod("SetVisemes", BindingFlags.Instance | BindingFlags.NonPublic);
                set.Invoke(sync, new object[] { 80f, 20f, 10f, 5f, 3f });
                Assert.AreEqual(80, renderer.GetBlendShapeWeight(0));
                sync.Configure(second, null); set.Invoke(sync, new object[] { 0f, 0f, 0f, 0f, 0f });
                Assert.AreEqual(80, renderer.GetBlendShapeWeight(0));
            }
            finally { Object.DestroyImmediate(controller); Object.DestroyImmediate(first); Object.DestroyImmediate(second); Object.DestroyImmediate(mesh); }
        }
        [Test]
        public void AngryShapeIsNotUsedAsMouthA()
        {
            var root = new GameObject("Face"); var mesh = new Mesh();
            mesh.vertices = new [] { Vector3.zero }; mesh.AddBlendShapeFrame("Fcl_MTH_Angry", 100, new [] { Vector3.forward }, new Vector3[1], new Vector3[1]);
            var renderer = root.AddComponent<SkinnedMeshRenderer>(); renderer.sharedMesh = mesh;
            try
            {
                var sync = root.AddComponent<YuiSimpleLipSync>(); sync.Configure(root, null);
                typeof(YuiSimpleLipSync).GetMethod("SetVisemes", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(sync, new object[] { 80f, 20f, 10f, 5f, 3f });
                Assert.AreEqual(0, renderer.GetBlendShapeWeight(0));
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }
    }
}
