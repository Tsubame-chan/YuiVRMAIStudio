using System;
using System.Collections.Generic;
using UnityEngine;

namespace YuiPhysicalAI.Core
{
    public static class YuiAnimationCatalog
    {
        private const string ResourcePath = "yui_animation_catalog";

        private static readonly string[] DefaultFaces =
        {
            "Neutral",
            "Joy",
            "Fun",
            "Angry",
            "Sorrow",
            "Surprised",
        };

        private static readonly string[] DefaultAnimations =
        {
            "idle_normal",
            "idle_relaxed",
            "nod_small",
            "nod_big",
            "wave_small",
            "wave_big",
            "thinking",
            "surprised_body",
            "happy_body",
            "troubled_body",
            "proud_pose",
            "tsukkomi_point",
            "look_away",
            "talk_gesture_small",
        };

#if YUI_STAGE_PREVIEW
        internal static readonly bool StagePreviewEnabled = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "--yui-classic") < 0;
#else
        internal static readonly bool StagePreviewEnabled = false;
#endif

        // Public players use procedural gestures without loading preview motion assets.
#if YUI_PROFILE_PUBLIC
        internal static bool ConversationMotionEnabled => true;
#else
        internal static bool ConversationMotionEnabled => StagePreviewEnabled;
#endif

        // Data-only access for prompts and worker-thread normalization. The shipped
        // catalog and its C# fallback are checked together in EditMode.
        public static readonly IReadOnlyList<string> FaceNames = Array.AsReadOnly(DefaultFaces);
        public static readonly IReadOnlyList<string> AnimationNames = Array.AsReadOnly(DefaultAnimations);
        public const string Direction = "Choose face and gesture for this turn. Joy for good news, Fun for laughter and play, Angry for annoyance, Sorrow for sadness. Keep introductions calm. Wave only for greetings or by request. Reserve proud_pose for an explicit victory pose. ";
        public static readonly string TextDirection = Direction +
            "Start with two tags, then a newline and the answer without tags. " +
            "Examples: [face:Joy][anim:happy_body] for delight, [face:Fun][anim:happy_body] for amusement, [face:Joy][anim:idle_normal] for introductions, " +
            "[face:Joy][anim:wave_small] for a requested wave, [face:Neutral][anim:nod_small] for agreement. Face: " + string.Join(", ", DefaultFaces) +
            ". Gesture: " + string.Join(", ", DefaultAnimations) + ".";

        private static HashSet<string> faceSet;
        private static HashSet<string> animationSet;

        public static bool IsKnownFace(string face)
        {
            EnsureLoaded();
            return !string.IsNullOrWhiteSpace(face) && faceSet.Contains(face);
        }

        public static bool IsKnownAnimation(string animation)
        {
            EnsureLoaded();
            return !string.IsNullOrWhiteSpace(animation) && animationSet.Contains(animation);
        }

        private static void EnsureLoaded()
        {
            if (faceSet != null && animationSet != null)
            {
                return;
            }

            var faces = DefaultFaces;
            var animations = DefaultAnimations;
            var asset = Resources.Load<TextAsset>(ResourcePath);
            if (asset != null)
            {
                try
                {
                    var catalog = JsonUtility.FromJson<CatalogData>(asset.text);
                    if (catalog?.faces != null && catalog.faces.Length > 0)
                    {
                        faces = catalog.faces;
                    }
                    if (catalog?.animations != null && catalog.animations.Length > 0)
                    {
                        animations = catalog.animations;
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"Yui animation catalog could not be parsed; using defaults. {ex.Message}");
                }
            }

            faceSet = new HashSet<string>(faces, StringComparer.OrdinalIgnoreCase);
            animationSet = new HashSet<string>(animations, StringComparer.OrdinalIgnoreCase);
        }

        [Serializable]
        private sealed class CatalogData
        {
            public string[] faces = Array.Empty<string>();
            public string[] animations = Array.Empty<string>();
        }
    }
}
