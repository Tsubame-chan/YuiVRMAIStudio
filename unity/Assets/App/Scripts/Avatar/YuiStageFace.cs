using System.Collections.Generic;
using UniVRM10;
using UnityEngine;

namespace YuiPhysicalAI.Avatar
{
    // Preview only. An emotion is optional and independent of the arm motion.
    // Prefer a working VRM preset. Never guess from substrings of clip names.
    public sealed class YuiStageFace
    {
        const float EyeWeight = 44f, BrowWeight = 38f, PresetWeight = .47f;
        readonly Vrm10Instance vrm;
        readonly SkinnedMeshRenderer renderer;
        readonly Mesh mesh;
        readonly HashSet<int> reserved = new HashSet<int>();
        int eye = -1, brow = -1;
        float initialEye, initialBrow, initialWeight, amount, lastEye, lastBrow;
        ExpressionKey key;
        bool preset;
        string active;
        // Only for the verified Kikyo and Lucife rigs. These channels are independent of
        // vowel shapes. Never write the blink channel or a VRM-owned shape.
        int blink = -1, otherBlink = -1;
        Detail smile, laugh, corners;
        struct Detail
        {
            public int Slot;
            public float Initial, Last;
            public void Set(SkinnedMeshRenderer skin,float value)
            {
                if (Slot > 0) skin.SetBlendShapeWeight(Slot-1,Last = Mathf.Lerp(Initial,100,value));
            }
            public void Restore(SkinnedMeshRenderer skin)
            {
                if (Slot>0 && Mathf.Approximately(skin.GetBlendShapeWeight(Slot-1),Last))
                    skin.SetBlendShapeWeight(Slot-1,Initial);
            }
        }

        Detail Capture(string name)
        {
            int index = mesh.GetBlendShapeIndex(name);
            if (index < 0 || reserved.Contains(index)) return default;
            float baseline = renderer.GetBlendShapeWeight(index);
            return new Detail {Slot=index+1, Initial=baseline, Last=baseline};
        }

        public YuiStageFace(Vrm10Instance instance, SkinnedMeshRenderer face)
        {
            vrm = instance;
            renderer = face;
            mesh = face ? face.sharedMesh : null;
            var bindings = vrm && vrm.Vrm ? vrm.Vrm.Expression : null;
            if (bindings == null) return;
            // Do not write a raw channel already owned by UniVRM, even if
            // its name happens to match one of the two verified face rigs.
            foreach (var pair in bindings.Clips)
                if (pair.Clip && pair.Clip.MorphTargetBindings != null)
                    foreach (var b in pair.Clip.MorphTargetBindings)
                        if (Target(b) == face) reserved.Add(b.Index);
        }

        SkinnedMeshRenderer Target(MorphTargetBinding b)
        {
            var t = string.IsNullOrEmpty(b.RelativePath) ? vrm.transform : vrm.transform.Find(b.RelativePath);
            return t ? t.GetComponent<SkinnedMeshRenderer>() : null;
        }

        public bool HandlesFace => vrm || HasPair("eye_喜", "eyebrow_喜") ||
            HasPair("eyelid_笑顔_穏やか_smile2", "mayu_楽しい_fun");

        bool HasPair(string eyes, string brows) =>
            mesh && mesh.GetBlendShapeIndex(eyes) >= 0 && mesh.GetBlendShapeIndex(brows) >= 0;

        bool Pair(string eyes, string brows)
        {
            if (!HasPair(eyes,brows)) return false;
            int e = mesh.GetBlendShapeIndex(eyes), b = mesh.GetBlendShapeIndex(brows);
            if (reserved.Contains(e) || reserved.Contains(b)) return false;
            eye = e;
            brow = b;
            initialEye = renderer.GetBlendShapeWeight(e);
            initialBrow = renderer.GetBlendShapeWeight(b);
            if ((eyes == "eye_喜" || eyes == "eye_楽") && HasPair("eye_笑い","mouth_笑い"))
            {
                smile = Capture("mouth_笑い");
                laugh = Capture("eye_笑い");
                blink = mesh.GetBlendShapeIndex("vrc.Blink");
            }
            else if ((eyes=="eye_怒" || eyes=="eye_哀") && HasPair("mouth_不機嫌","mouth_真面目"))
            {
                corners=Capture(eyes=="eye_怒" ? "mouth_不機嫌" : "mouth_真面目");
            }
            else if ((eyes == "eyelid_笑顔_穏やか_smile2" || eyes == "eyelid_笑顔_smile") &&
                     HasPair("eyelid_笑顔_smile","mouth_にこり_grinning"))
            {
                smile = Capture("mouth_にこり_grinning");
                if (eyes != "eyelid_笑顔_smile") laugh = Capture("eyelid_笑顔_smile");
                blink = mesh.GetBlendShapeIndex("vrc.blink_left");
                otherBlink = mesh.GetBlendShapeIndex("vrc.blink_right");
            }
            return true;
        }

        // Blocking or binary presets can suppress lip sync or blink, or snap
        // on mid-phrase. Reject them even if their names look appropriate.
        public static bool CanBlend(VRM10Expression clip, VRM10ObjectExpression bindings)
        {
            if (!clip || bindings == null || clip.IsBinary || clip.OverrideBlink != 0 ||
                clip.OverrideLookAt != 0 || clip.OverrideMouth != 0 || clip.MorphTargetBindings == null ||
                clip.MorphTargetBindings.Length == 0 || clip.MaterialColorBindings?.Length > 0 ||
                clip.MaterialUVBindings?.Length > 0 || clip.NodeTransformBindings?.Length > 0) return false;
            foreach (var pair in bindings.Clips)
            {
                switch (pair.Preset)
                {
                    case ExpressionPreset.happy: case ExpressionPreset.angry: case ExpressionPreset.relaxed:
                    case ExpressionPreset.sad: case ExpressionPreset.surprised: case ExpressionPreset.custom:
                        continue;
                }
                if (!pair.Clip || pair.Clip.MorphTargetBindings == null) continue;
                foreach (var a in clip.MorphTargetBindings)
                    foreach (var b in pair.Clip.MorphTargetBindings)
                        if (a.Index == b.Index && a.RelativePath == b.RelativePath) return false;
            }
            return true;
        }

        bool BindPreset(ExpressionPreset name, VRM10Expression clip)
        {
            if (!vrm || !vrm.Vrm || !clip || vrm.Runtime == null || !CanBlend(clip,vrm.Vrm.Expression)) return false;
            bool effective = false;
            foreach (var b in clip.MorphTargetBindings)
            {
                var r = Target(b);
                if (!r || !r.sharedMesh || b.Index < 0 || b.Index >= r.sharedMesh.blendShapeCount ||
                    !(b.Weight >= 0 && b.Weight <= 1)) return false;
                effective |= b.Weight > 0;
            }
            if (!effective) return false;
            key = new ExpressionKey(name);
            initialWeight = vrm.Runtime.Expression.GetWeight(key);
            preset = true;
            return true;
        }

        void Select(string face)
        {
            var b = vrm && vrm.Vrm ? vrm.Vrm.Expression : null;
            switch (face)
            {
                case "joy":
                    if (!BindPreset(ExpressionPreset.happy,b?.Happy) && !Pair("eye_喜","eyebrow_喜"))
                        Pair("eyelid_笑顔_穏やか_smile2","mayu_楽しい_fun");
                    break;
                case "fun":
                    if (!BindPreset(ExpressionPreset.relaxed,b?.Relaxed) && !Pair("eye_楽","eyebrow_楽"))
                        Pair("eyelid_笑顔_smile","mayu_楽しい_fun");
                    break;
                case "angry":
                    if (!BindPreset(ExpressionPreset.angry,b?.Angry) && !Pair("eye_怒","eyebrow_怒"))
                        Pair("eyelid_キリッ_angry","mayu_怒り_angry");
                    break;
                case "sorrow":
                    if (!BindPreset(ExpressionPreset.sad,b?.Sad)) Pair("eye_哀","eyebrow_哀");
                    break;
                case "surprised":
                    if (!BindPreset(ExpressionPreset.surprised,b?.Surprised)) Pair("eye_驚き","eyebrow_上");
                    break;
            }
        }

        public void Step(string face, float envelope, float dt, float grin = 0, float speaking = 0)
        {
            string requested = envelope > 0 ? face : null;
            if (active != requested && amount == 0)
            {
                active = requested;
                if (active != null) Select(active);
            }
            if (active == null) return;
            float next = Mathf.MoveTowards(amount, active == requested ? envelope : 0, dt*4f);
            if (next == 0) { Clear(); return; }
            amount = next;
            Apply(amount,grin,speaking);
        }

        void Apply(float level, float grin, float speaking)
        {
            if (preset && vrm && vrm.Runtime != null)
                vrm.Runtime.Expression.SetWeight(key, Mathf.Lerp(initialWeight, PresetWeight, level));
            if (eye < 0 || !renderer || !mesh || renderer.sharedMesh != mesh) return;
            float blinking = blink >= 0 ? renderer.GetBlendShapeWeight(blink)*.01f : 0;
            if (otherBlink >= 0) blinking = Mathf.Max(blinking, renderer.GetBlendShapeWeight(otherBlink)*.01f);
            laugh.Set(renderer, Mathf.Clamp01(grin)*level*(1-Mathf.Clamp01(blinking)));
            smile.Set(renderer,level*(.95f-.19f*Mathf.Clamp01(speaking)));
            // Keep the expressive mouth corners weaker than spoken vowels.
            corners.Set(renderer,level*(active=="angry" ? .53f : .50f)*(1-.27f*Mathf.Clamp01(speaking)));
            // A second eyelid pose on Lucife must not stack with the gentler pose.
            float eyeLevel = otherBlink >= 0 && laugh.Slot > 0 ? level*(1-Mathf.Max(grin,blinking)) : level;
            float eyes = active=="angry" ? 79 : active=="sorrow" ? 68 : active=="surprised" ? 66 : EyeWeight;
            float brows = active=="angry" || active=="sorrow" ? 76 : BrowWeight;
            renderer.SetBlendShapeWeight(eye, lastEye = Mathf.Lerp(initialEye, eyes, eyeLevel));
            renderer.SetBlendShapeWeight(brow, lastBrow = Mathf.Lerp(initialBrow, brows, level));
        }

        public void Clear()
        {
            // An external animation may have taken ownership since our last
            // update. Restore only the channels that still carry our weights.
            if (amount > 0 && preset && vrm && vrm.Runtime != null &&
                Mathf.Approximately(vrm.Runtime.Expression.GetWeight(key), Mathf.Lerp(initialWeight, PresetWeight, amount)))
                vrm.Runtime.Expression.SetWeight(key, initialWeight);
            if (amount > 0 && eye >= 0 && renderer && mesh && renderer.sharedMesh == mesh)
            {
                smile.Restore(renderer);
                laugh.Restore(renderer);
                corners.Restore(renderer);
                if (Mathf.Approximately(renderer.GetBlendShapeWeight(eye), lastEye))
                    renderer.SetBlendShapeWeight(eye,initialEye);
                if (Mathf.Approximately(renderer.GetBlendShapeWeight(brow),lastBrow))
                    renderer.SetBlendShapeWeight(brow,initialBrow);
            }
            active = null;
            amount = 0;
            preset = false;
            eye = brow = blink = otherBlink = -1;
            smile = laugh = corners = default;
        }
    }
}
