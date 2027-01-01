using System;
using UnityEngine;
using System.IO;
using System.Collections.Generic;

namespace YuiPhysicalAI.Avatar
{
    // Optional, curated Humanoid muscle tracks. A missing library leaves the
    // built-in gesture available. Never load an Animator or code from a package.
    [Serializable]
    public sealed class YuiGestureLibrary
    {
        [Serializable]
        public sealed class Track
        {
            public string cue;
            public string variant;
            public float duration;
            public float weight;
            public int[] muscles;
            public float[] samples;
            public int frames;
        }
        public const int MaxBytes = 512 * 1024;
        public string attribution;
        public Track[] tracks;

        private static YuiGestureLibrary cached;
        public static YuiGestureLibrary Load()
        {
            if (cached != null) return cached;
            string path = Path.Combine(Application.streamingAssetsPath,"YuiStageGestures.json");
            try
            {
                if (!File.Exists(path)) return null;
                if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("Gesture library too large");
                var data = JsonUtility.FromJson<YuiGestureLibrary>(File.ReadAllText(path));
                if (data?.tracks == null) throw new InvalidDataException("Empty gesture library");
                return cached = data;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("Using procedural gestures: " + ex.Message);
                return null;
            }
        }

        // The library is shared. Each performer keeps its own shuffle bags.
        // A first impression is curated. Later cycles never repeat the last pick.
        public sealed class Sequence
        {
            private readonly Dictionary<string,List<Track>> bags = new Dictionary<string,List<Track>>();
            private readonly Dictionary<string,Track> last = new Dictionary<string,Track>();
            private readonly System.Random random = new System.Random();

            public Track Next(YuiGestureLibrary library, string cue)
            {
                if (library?.tracks == null || string.IsNullOrEmpty(cue)) return null;
                if (!bags.TryGetValue(cue, out var bag))
                {
                    if (library.Find(cue) == null) return null;
                    bags.Add(cue, bag = new List<Track>());
                }
                if (bag.Count == 0)
                {
                    foreach (var track in library.tracks)
                        if (track != null && track.cue == cue) bag.Add(track);
                }
                if (bag.Count == 0) return null;
                int index = 0;
                if (last.TryGetValue(cue, out var previous) && bag.Count > 1)
                {
                    int exclude = bag.IndexOf(previous);
                    index = random.Next(bag.Count - (exclude >= 0 ? 1 : 0));
                    if (exclude >= 0 && index >= exclude) index++;
                }
                Track next = bag[index];
                bag.RemoveAt(index);
                last[cue] = next;
                return next;
            }
        }

        public Track Find(string cue)
        {
            if (tracks != null)
                foreach (var track in tracks)
                    if (track != null && track.cue == cue) return track;
            return null;
        }
    }
}
