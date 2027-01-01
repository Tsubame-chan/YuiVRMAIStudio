using UnityEngine;

namespace YuiPhysicalAI.Avatar
{
    // Follows only the current answer. A single synthesized clip can contain
    // several sentences, and synthesis may split a single sentence into clips.
    public sealed class YuiStageSpeech
    {
        readonly float[] samples = new float[384];
        readonly YuiSpeechPlan plan = new YuiSpeechPlan();
        AudioClip prepared;
        float pause, sinceAccent, tail, clipTime, clipDuration, fast, baseline, sinceDirection;
        YuiSpeechPlan.Intent lastDirection;
        public bool BowAhead => (plan.Next==YuiSpeechPlan.Intent.Thank ||
            plan.Next==YuiSpeechPlan.Intent.Apologize) && plan.NextTime-clipTime<3.4f ||
            plan.BowAtNextClipStart && clipDuration-clipTime<3.4f;
        public int Directions { get; private set; }
        public float Energy { get; private set; }
        public float Strength { get; private set; }
        public void Plan(string spoken, string original) => plan.Plan(spoken,original);
        public YuiSpeechPlan.Intent Intent { get; private set; }
        public float IntentAge { get; private set; }
        public bool InterruptionPending => plan.Next == YuiSpeechPlan.Intent.Catch &&
                                           plan.NextTime - clipTime < 3.2f;
        public void Prepare(string text, AudioClip clip)
        {
            clipTime=0;
            prepared=clip;
            clipDuration=clip ? clip.length : 0;
            if (Active) plan.Prepare(text,clip);
        }
        public bool Active { get; private set; }
        public bool Started { get; private set; }
        public float Elapsed { get; private set; }
        public int Accents { get; private set; }
        public float AccentAge => Accents == 0 ? 60 : sinceAccent;
        public float Presence => tail;

        public void Reset()
        {
            prepared=null;
            plan.Reset();
            clipTime=0;
            Intent=YuiSpeechPlan.Intent.None;
            IntentAge=sinceDirection=60;
            lastDirection=YuiSpeechPlan.Intent.None;
            Energy=fast=baseline=0;
            Strength=1;
            Active = Started = false;
            Accents = Directions = 0;
            Elapsed = pause = sinceAccent = tail = 0;
        }

        public void Begin() { Reset(); Active = true; }
        public void End()
        {
            Active=false;
            prepared=null;
            plan.Reset();
        }

        // Sample a small window of the output clip, even if the player is muted.
        // Never open an input device. Streaming clips fall back to playback timing.
        public void Step(AudioSource source, float dt)
        {
            bool playing = Active && source && prepared && source.clip==prepared && source.isPlaying;
            bool voiced = playing;
            float rms = 0;
            if (playing)
            {
                var clip = source.clip;
                clipTime=source.timeSamples/(float)clip.frequency;
                if (clip.loadType == AudioClipLoadType.DecompressOnLoad &&
                    clip.loadState == AudioDataLoadState.Loaded && clip.samples >= samples.Length &&
                    clip.GetData(samples, Mathf.Min(source.timeSamples,clip.samples-samples.Length)))
                {
                    float energy = 0;
                    foreach (float v in samples) energy += v*v;
                    rms = Mathf.Sqrt(energy/samples.Length);
                    voiced = rms > .004f;
                }
            }
            Advance(playing, voiced, dt, rms);
        }

        public void Advance(bool playing, bool voiced, float dt, float rms=0)
        {
            bool speaking = Active && playing && voiced;
            if (speaking && !Started) Started = true;
            if (!Started) return;
            Elapsed += dt;
            IntentAge += dt;
            sinceDirection += dt;
            sinceAccent += dt;
            pause += dt;
            // Follow the amplitude contour rather than a looping head bob.
            // The two time scales make a quiet voice as useful as a loud one.
            fast = Mathf.Lerp(fast,rms,1-Mathf.Exp(-dt*10));
            baseline = Mathf.Lerp(baseline,rms,1-Mathf.Exp(-dt*1.7f));
            float prominence = fast/Mathf.Max(.005f,baseline);
            float targetEnergy = playing ? Mathf.Clamp(prominence-.86f,-.52f,1) : 0;
            Energy = Mathf.Lerp(Energy,targetEnergy,1-Mathf.Exp(-dt*5));
            if (IntentAge > (Intent==YuiSpeechPlan.Intent.Tell ? 4.5f : 2.0f))
                Intent=YuiSpeechPlan.Intent.None;
            if (speaking)
            {
                var next=plan.Take(clipTime);
                if (next!=YuiSpeechPlan.Intent.None &&
                    (next==YuiSpeechPlan.Intent.Catch ||
                     (sinceDirection>=.75f && (next!=lastDirection || sinceDirection>=5))))
                {
                    Directions++;
                    Intent=lastDirection=next;
                    IntentAge=sinceAccent=sinceDirection=pause=0;
                    Debug.Log($"Yui stage phrase: {next} at {clipTime:F2}s");
                }
                // A pause is an opportunity, never a command to move. If
                // speech is continuous, use a strong syllable or a gentle beat.
                bool stress=sinceAccent>=4.25f && prominence>1.38f && baseline>.005f;
                if (sinceAccent>=3.25f && plan.NextTime-clipTime>1.45f &&
                    (pause-dt>=.14f || stress || sinceAccent>=6.2f))
                {
                    Strength=Mathf.Clamp(.68f+pause*.6f+Energy*.23f,.62f,1.08f);
                    Accents++;
                    sinceAccent = 0;
                }
                pause = 0;
            }
            float target = Active && (playing || pause < .7f) ? 1 : 0;
            tail = Mathf.MoveTowards(tail,target,dt*(target>0 ? 5 : 1.36f));
        }
    }

    // Visual memory belongs to the avatar, not to a TTS chunk or a single
    // producer of gestures. A greeting nod and a bow share the same silhouette.
    public sealed class YuiSpeechVariation
    {
        public enum Shape { None, Dip, Tilt, Lift }
        Shape last;
        float lastDip = -60f, lastSeen = -60f;
        public void Reset() { last=Shape.None; lastDip=lastSeen=-60f; }

        public Shape Choose(Shape requested, float now, bool reserveBow=false)
        {
            if (requested==Shape.None) return Shape.None;
            bool dipBlocked=reserveBow || now-lastDip<5f;
            Shape prior=now-lastSeen<12f ? last : Shape.None;
            if (requested==Shape.Dip && (dipBlocked || prior==Shape.Dip))
                requested=prior==Shape.Tilt ? Shape.Lift : Shape.Tilt;
            else if (requested==prior)
                requested=prior==Shape.Tilt ? Shape.Lift : dipBlocked ? Shape.Tilt : Shape.Dip;
            lastSeen=now;
            if (requested==Shape.Dip) lastDip=now;
            last=requested;
            return last;
        }
    }
}
