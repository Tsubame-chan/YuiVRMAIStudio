using System.Collections.Generic;
using UnityEngine;
using Shape = YuiPhysicalAI.Avatar.YuiSpeechVariation.Shape;

namespace YuiPhysicalAI.Avatar
{
    /// <summary>Temporary additive performance on top of the selected avatar's own base pose.</summary>
    [DefaultExecutionOrder(10030)]
    public sealed class YuiStageMotion : MonoBehaviour
    {
        internal static bool PreviewEnabled => Core.YuiAnimationCatalog.StagePreviewEnabled;
        // The author owns the rest pose. Keep both ends of our write, so that a later
        // controller, a VRMA track or a new bind can take over without a stale reset.
        private struct Joint
        {
            public Transform bone;
            Quaternion before, written;
            bool dirty;
            public void Save()
            {
                if (!bone) return;
                before = bone.localRotation;
                dirty = true;
            }
            public void Seal() { if (dirty && bone) written = bone.localRotation; }
            public void Restore()
            {
                // Spring/constraint jobs round-trip local quaternions. Bitwise
                // equality would skip restoration on some VRMs and accumulate turns.
                if (dirty && bone && bone.localRotation == written)
                    bone.localRotation = before;
                dirty = false;
            }
        }

        private readonly Joint[] joints = new Joint[(int)HumanBodyBones.LastBone];
        private Transform Bone(HumanBodyBones id) => joints[(int)id].bone;
        private Animator rig;
        private UnityEngine.Avatar bound;
        private YuiCustomVrmIdlePose fitted;
        private YuiAvatarPresentation presentation;
        private bool bundled;
        private Transform frame;
        private float time, age, breath, shoulderBreath, lean, thinking, listen, voice;
        private float wave, wavePhase, talk, flinch, nod, bow, turn, tilt, lift;
        private float nextOffer;
        private int quietTurns;
        private readonly YuiSpeechVariation variation = new YuiSpeechVariation();
        private Shape opening, accentShape, directed;
        private bool opened;
        private int seenAccents, seenDirections;
        private readonly YuiStageSpeech phrasing = new YuiStageSpeech();
        private float faceAmount, grin, buoyancy, emphasis;
        private float inclination, invitation, startled;
        private float shoulderAccent, protest, amusement;
        private bool alternateStern, alternateFun;
        public void PlanReplySpeech(string spoken, string original)
        {
            try { phrasing.Plan(spoken,original); }
            catch (System.Exception ex)
            {
                Debug.LogWarning("Speech cues unavailable: " + ex.GetType().Name);
            }
        }

        public void PrepareSpeechClip(string spoken, AudioClip clip)
        {
            try { phrasing.Prepare(spoken,clip); }
            catch (System.Exception ex)
            {
                // An optional motion must never prevent the clip from playing.
                Debug.LogWarning("Speech gesture unavailable: " + ex.GetType().Name);
            }
        }
        private int friendlyTurn;
        private bool conversational;
        public void BeginReplySpeech() => phrasing.Begin();
        public void EndReplySpeech() => phrasing.End();
        public void CancelReplySpeech()
        {
            startGesture=false;
            ReleaseGesture();
            phrasing.Reset();
            seenAccents=seenDirections=0;
            conversational=false;
            warmth=WarmReaction.None;
            motion=expression="";
            age=60;
            opened=true;
        }
        private YuiGestureLibrary library;
        private readonly Dictionary<YuiGestureLibrary.Track, YuiHumanoidGesture> solved = new Dictionary<YuiGestureLibrary.Track, YuiHumanoidGesture>();
        private YuiGestureLibrary.Sequence sequence;
        private bool waveLeft;
        private enum WarmReaction { None, Nod, Smile, Tilt }
        private WarmReaction warmth, previousWarmth;
        private YuiHumanoidGesture gesture;
        private float gestureTime, release;
        private bool releasing, clipSelected;
        private bool startGesture;
        private bool waiting;
        private YuiStageFace faceCues;
        internal bool HandlesFace => faceCues != null;

        internal void BindFace(SkinnedMeshRenderer renderer)
        {
            faceCues?.Clear();
            var cues = new YuiStageFace(GetComponentInChildren<UniVRM10.Vrm10Instance>(true),renderer);
            faceCues = cues.HandlesFace ? cues : null;
        }

        internal float StageLight => .26f*thinking + .24f*listen + .52f*wave + .28f*voice + .36f*lift;
        private string motion, expression;
        public bool Thinking
        {
            get => waiting;
            set
            {
                waiting = value;
                if (!value) return;
                phrasing.Reset();
                seenAccents=seenDirections=0;
                // A new user turn must not continue a previous look-away.
                if (motion == "look_away") motion = "";
                startGesture = false;
                ReleaseGesture();
            }
        }
        public bool Listening { get; set; }
        public AudioSource Speech { get; set; }

        public void Bind(Animator animator, bool isBundled)
        {
            Restore();
            faceCues?.Clear();
            faceCues = null;
            solved.Clear();
            sequence = new YuiGestureLibrary.Sequence();
            waveLeft = false;
            library = PreviewEnabled ? YuiGestureLibrary.Load() : null;
            rig = animator;
            bundled = isBundled;
            bound = rig ? rig.avatar : null;
            presentation = GetComponent<YuiAvatarPresentation>();
            fitted = GetComponent<YuiCustomVrmIdlePose>();
            frame = rig ? rig.transform : null;
            ResetPerformance();
            for (int i=0; i<joints.Length; i++)
            {
                var b = (HumanBodyBones)i;
                bool needed = YuiHumanoidGesture.IsUpperBody(b);
                joints[i].bone = needed && rig && rig.isHuman && bound ? rig.GetBoneTransform(b) : null;
            }
        }

        public void React(string animation, string face)
        {
            phrasing.Reset();
            age = 0;
            opened = false;
            opening = directed = accentShape = Shape.None;
            seenDirections = seenAccents = 0;
            motion = (animation ?? "").Trim().ToLowerInvariant();
            expression = (face ?? "").Trim().ToLowerInvariant();
            if (expression=="angry") alternateStern=!alternateStern;
            if (expression=="fun") alternateFun=!alternateFun;
            Thinking = false;
            clipSelected = false;
            conversational = (motion == "" || motion == "thinking" || motion == "idle_normal" || motion == "idle_relaxed") &&
                (expression == "joy" || expression == "fun" || expression == "neutral" || expression == "");
            // Small models also send happy_body for polite greetings and
            // introductions. Vary the head response without lifting either arm.
            warmth = WarmReaction.None;
            if (motion == "happy_body")
            {
                if (expression == "" || expression == "neutral") expression = "joy";
                warmth = previousWarmth == WarmReaction.Nod ? WarmReaction.Smile :
                    previousWarmth == WarmReaction.Smile ? WarmReaction.Tilt : WarmReaction.Nod;
                previousWarmth = warmth;
                Debug.Log($"Yui stage: happy_body/{warmth}");
            }
            else if (conversational)
                friendlyTurn = friendlyTurn%3 + 1;
            // Space out open-palm emphasis even when a model requests it
            // on consecutive turns. A silence or a TTS chunk is not a turn.
            if (motion == "talk_gesture_small" && (time < nextOffer || quietTurns < 2))
            {
                motion = "idle_normal";
                conversational = true;
                friendlyTurn = friendlyTurn%3 + 1;
            }
            if (motion == "talk_gesture_small")
            {
                nextOffer = time + 18f;
                quietTurns = 0;
            }
            else quietTurns = Mathf.Min(2,quietTurns+1);
            ReleaseGesture();
            // Also keep old gesture libraries from replaying retired happy poses.
            startGesture = warmth == WarmReaction.None && library?.Find(motion) != null;
        }

        private void ReleaseGesture()
        {
            releasing = gesture != null;
        }

        private void UpdateGesture(float dt)
        {
            if (gesture != null)
            {
                gestureTime += dt;
                if (releasing) release = Mathf.Max(0,release - dt/.72f);
                if (gestureTime >= gesture.Duration || release <= 0) gesture = null;
            }
            if (!startGesture || gesture != null || (phrasing.Active && !phrasing.Started)) return;
            startGesture = false;
            if (motion=="nod_big")
            {
                if (!opened) return;
                if (opening!=Shape.Dip || seenDirections>0) { startGesture=false; return; }
            }
            // Draw once when the new movement actually starts, never on a
            // speech chunk or a reaction superseded during the release.
            var track = sequence.Next(library, motion);
            if (track == null) return;
            Debug.Log($"Yui stage: {motion}/{track.variant}");
            if (!solved.TryGetValue(track, out gesture))
            {
                try { gesture = new YuiHumanoidGesture(rig, track); }
                catch (System.Exception ex) { Debug.LogWarning("Gesture retarget failed: " + ex.Message); }
                solved[track] = gesture;
            }
            gestureTime = 0;
            release = 1;
            releasing = false;
            clipSelected = gesture != null;
            waveLeft = clipSelected && track.variant == "wave_left";
        }

        private void ResetPerformance()
        {
            Thinking = Listening = false;
            variation.Reset();
            opened=true;
            time = thinking = listen = voice = 0;
            nod = tilt = turn = lift = bow = wave = wavePhase = talk = flinch = 0;
            warmth = previousWarmth = WarmReaction.None;
            phrasing.Reset();
            faceAmount = grin = buoyancy = emphasis = 0;
            inclination = invitation = startled = 0;
            shoulderAccent=protest=amusement=0;
            alternateStern=alternateFun=false;
            friendlyTurn = 0;
            conversational = false;
            nextOffer = 0;
            quietTurns = 2;
            gesture = null;
            clipSelected = releasing = startGesture = false;
            age = 60;
            motion = expression = "";
        }

        private void Restore() { for (int i=0; i<joints.Length; i++) joints[i].Restore(); }
        private void OnDisable() { Restore(); faceCues?.Clear(); ResetPerformance(); }
        private void Update() => Restore();

        private void LateUpdate() => Animate(Time.deltaTime);

        private void Animate(float deltaTime)
        {
            if (!rig || !rig.isActiveAndEnabled || !bound || bound != rig.avatar || !rig.isHuman ||
                (presentation && !presentation.IsReady) ||
                (!bundled && (!fitted || !fitted.isActiveAndEnabled || !fitted.AppliedThisFrame)))
            {
                faceCues?.Clear();
                return;
            }

            float dt = Mathf.Clamp(deltaTime, 0, .08f);
            if (!(dt > 0)) return;
            UpdateGesture(dt);
            Step(dt);
            faceCues?.Step(startled>.18f ? "surprised" : expression,faceAmount,dt,grin,voice);
            for (int i=0; i<joints.Length; i++) joints[i].Save();
            Perform();
            gesture?.Apply(gestureTime,Mathf.SmoothStep(0,1,release));
            for (int i=0; i<joints.Length; i++) joints[i].Seal();
        }

        private static float Ease(float a, float b, float t) => Mathf.SmoothStep(0, 1, Mathf.InverseLerp(a,b,t));
        private static float Phrase(float t, float attack, float hold, float end)
            => Ease(0,attack,t) * (1 - Ease(hold,end,t));

        private void Step(float dt)
        {
            time += dt; age += dt;
            float smooth = 1 - Mathf.Exp(-dt*14);
            bool sound = Speech && Speech.isPlaying;
            voice = Mathf.Lerp(voice, sound ? 1 : 0, 1 - Mathf.Exp(-dt*7));
            listen = Mathf.Lerp(listen, Listening && !sound ? 1 : 0, dt*5);
            bool looksAside = motion == "thinking" || motion == "look_away";
            thinking = Mathf.Lerp(thinking, Thinking ? 1 : looksAside ? Phrase(age,.36f,1.5f,2.45f) : 0, dt*4);
            phrasing.Step(Speech,dt);
            // A light response to the text, then one full reaction at voice onset.
            // Silent replies follow the text clock instead. No new draw per clip.
            bool pending = phrasing.Active && !phrasing.Started;
            float beat = pending ? 0 : phrasing.Started ? phrasing.Elapsed : age;
            float envelope = Phrase(beat,.61f,1.32f,2.52f);
            bool positive = expression == "joy" || expression == "fun";
            bool playful = expression=="fun" && !Thinking;
            bool stern = expression=="angry" && !Thinking;
            bool sad = expression=="sorrow" && !Thinking;
            bool delighted = warmth != WarmReaction.None && expression=="joy" && !Thinking;
            bool friendly = conversational && !Thinking && !playful;
            var intent = phrasing.Intent;
            float t = phrasing.IntentAge;
            bool hasDirection = intent != YuiSpeechPlan.Intent.None || t < 2.55f;
            bool thanking = intent == YuiSpeechPlan.Intent.Thank;
            bool apologizing = intent == YuiSpeechPlan.Intent.Apologize;
            bool catchSelf = intent == YuiSpeechPlan.Intent.Catch;
            // Choose once at the first voiced beat, after the plan is known.
            // A bow shortly ahead takes priority over a greeting dip.
            if (!opened && !pending && !Thinking)
            {
                opened=true;
                bool dipFirst = delighted && warmth==WarmReaction.Nod || friendly && friendlyTurn==1 ||
                                motion=="nod_small" || motion=="nod_big";
                Shape initial = hasDirection ? Shape.None : playful ? Shape.Tilt : sad ? Shape.Dip : dipFirst ? Shape.Dip :
                    delighted || friendly ? Shape.Tilt : Shape.None;
                opening=variation.Choose(initial,time,phrasing.BowAhead);
            }
            if (phrasing.Directions != seenDirections)
            {
                seenDirections=phrasing.Directions;
                directed=variation.Choose(thanking || apologizing ? Shape.Dip :
                    intent==YuiSpeechPlan.Intent.Ask ? Shape.Tilt : Shape.None,time);
            }
            if (phrasing.Accents != seenAccents)
            {
                seenAccents=phrasing.Accents;
                accentShape=variation.Choose(seenAccents%2==1 ? Shape.Dip : Shape.Tilt,time,phrasing.BowAhead);
            }
            float blend = 1-Mathf.Exp(-dt*8);
            // Fade through the current pose so an interruption need not wait for
            // a preceding gesture to complete or snap the avatar back to rest.
            inclination = Mathf.Lerp(inclination, (thanking || apologizing) && directed==Shape.Dip ?
                (apologizing ? 17 : 13)*Phrase(t,.50f,.75f,1.52f) : 0,blend);
            invitation = Mathf.Lerp(invitation,intent==YuiSpeechPlan.Intent.Invite ?
                Phrase(t,.45f,.86f,1.66f) : 0,blend);
            startled = Mathf.Lerp(startled,catchSelf ? Phrase(t,.20f,.49f,1.18f) : 0,smooth);
            if (hasDirection) { delighted=false; friendly=false; }
            float accent = Phrase(phrasing.AccentAge,.36f,.48f,1.2f) * phrasing.Presence * phrasing.Strength;
            float entry = Phrase(beat,.47f,1.27f,2.48f);
            bool free = !hasDirection && gesture==null && !Thinking;
            // Torso and collarbones anticipate the face. Each accent borrows
            // one short contour, never the original arm contact or root motion.
            float shrug=0, laugh=0, aside=0, settle=0;
#if YUI_STAGE_PREVIEW && (UNITY_STANDALONE_OSX || UNITY_IOS)
            if (free)
            {
                if (stern || playful) shrug=YuiGestureDetail.Shrug(beat/1.65f);
                if (playful) laugh=YuiGestureDetail.Amused(beat/1.9f);
                if (opening==Shape.Tilt || sad) aside=YuiGestureDetail.Tilt(beat/2.12f);
                if (opening==Shape.Dip || stern) settle=YuiGestureDetail.Nod(beat/1.63f);
            }
#endif
            protest = Mathf.Lerp(protest,free && stern ? Phrase(beat,.32f,.74f,1.82f) : 0,blend);
            amusement = Mathf.Lerp(amusement,free && playful ? .45f*entry+.55f*laugh : 0,smooth);
            float shoulders = stern ? 1.54f*shrug : playful ? .5f*shrug+1.72f*laugh :
                sad ? -1.4f*Phrase(beat,.75f,1.58f,2.9f) : 0;
            shoulderAccent=Mathf.Lerp(shoulderAccent,free ? shoulders : 0,blend);
            float rest = positive ? (delighted ? .82f : .67f) : stern || sad ? .78f : .50f;
            float amount = Mathf.Max(Mathf.Max(.76f*Phrase(age,.32f,1.4f,2.75f),entry),
                phrasing.Presence * (rest + .16f*accent));
            faceAmount = Thinking ? 0 : Mathf.Min(1,Mathf.Max(amount,startled));
            if (hasDirection && t<1.7f) accent=0;
            grin = delighted ? Phrase(beat,.38f,.91f,1.38f) :
                thanking && positive ? .96f*Phrase(t,.43f,.82f,1.28f) :
                friendly && positive ? .40f*Phrase(beat,.44f,.75f,1.25f) : 0;
            if (free && playful) grin=.78f*Phrase(beat,.31f,.63f,1.25f)+.19f*laugh;
            buoyancy = Mathf.Lerp(buoyancy,delighted ? entry : 0,smooth);
            emphasis = Mathf.Lerp(emphasis,Thinking ? 0 : accent,smooth);
            bool proud = motion == "proud_pose";
            bool subdued = expression == "sorrow" || motion == "troubled_body";
            bool surprised = motion == "surprised_body" || expression == "surprised";
            bool greeting = motion == "wave_big" || motion == "wave_small";
            bool explaining = !Thinking && motion == "talk_gesture_small";
            float dip = Thinking || gesture != null || surprised || looksAside ? 0 :
                motion=="nod_big" ? 12 : motion=="nod_small" ? 6 : motion=="tsukkomi_point" ? 8 : proud ? 3 : 0;
            bool requestedNod = motion=="nod_small" || motion=="nod_big";
            float nodTarget = requestedNod ? (opening==Shape.Dip ? dip*Phrase(beat,.36f,.47f,1.04f) : 0)
                                          : dip*Phrase(beat,.27f,.38f,.77f);
            if (hasDirection || gesture!=null) nodTarget=0;
            if (delighted)
                nodTarget = (opening==Shape.Dip ? 8f : warmth==WarmReaction.Smile ? 3f : 1f)
                    * Phrase(beat,.46f,.56f,1.19f) - 3f*Phrase(beat-.83f,.43f,.62f,1.45f);
            if (friendly && opening==Shape.Dip) nodTarget = 5.6f*Phrase(beat,.41f,.52f,1.12f);
            if (!hasDirection && opening==Shape.Lift) nodTarget -= 3.8f*entry;
            if (free && (friendly || requestedNod) && opening==Shape.Dip)
                nodTarget = .80f*nodTarget+1.25f*settle;
            if (free && stern) nodTarget += 1.5f*settle;
            // The model's "thinking" tag can introduce a long explanation.
            // Do not mute the entire answer after a brief initial reaction.
            bool smallAccent = !Thinking && gesture == null && age>1.55f;
            if (smallAccent && accentShape==Shape.Dip) nodTarget += 4.4f*emphasis;
            if (smallAccent && accentShape==Shape.Lift) nodTarget -= 3.4f*emphasis;
            if (hasDirection && directed==Shape.Lift && (thanking || apologizing || intent==YuiSpeechPlan.Intent.Ask))
                nodTarget -= 3f*Phrase(t,.40f,.68f,1.45f);
            nod = Mathf.Lerp(nod, nodTarget, smooth);
            lift = Mathf.Lerp(lift, proud ? envelope : 0, smooth);
            flinch = Mathf.Lerp(flinch, surprised ? Phrase(beat,.31f,.51f,1.40f) : 0, smooth);
            float headTilt = (subdued ? 6 : proud ? -5 : 0)*envelope;
            if (free && stern) headTilt=(alternateStern ? -3.4f : 2.9f)*protest;
            if (free && playful) headTilt=(alternateFun ? 9 : -8)*amusement;
            if (free && sad) headTilt=6*Phrase(beat,.75f,1.63f,2.92f)+2*aside;
            if (delighted) headTilt = (opening==Shape.Lift ? 2f :
                warmth == WarmReaction.Tilt ? 9 : warmth == WarmReaction.Nod ? -6 : -9)*entry;
            if (!hasDirection && (friendly || requestedNod) && opening==Shape.Tilt)
                headTilt = (friendlyTurn==3 ? -1 : 1)*(4.8f*entry+1.55f*aside);
            if (smallAccent && accentShape==Shape.Tilt) headTilt -= 5.4f*emphasis;
            if (directed==Shape.Tilt && (intent==YuiSpeechPlan.Intent.Ask || thanking || apologizing))
                headTilt += (thanking || apologizing ? 4.5f : 7f)*Phrase(t,.45f,.84f,1.65f);
            tilt = Mathf.Lerp(tilt, headTilt, blend);
            float lower = sad ? (opening==Shape.Dip ? 11 : 6)*Phrase(beat,.91f,1.58f,3.12f) :
                subdued && !stern ? 8*envelope : 0;
            bow = Mathf.Lerp(bow,free ? lower : 0,blend);
            turn = Mathf.Lerp(turn, !Thinking && motion=="look_away" ? -9 * envelope : 0, smooth);
            float targetWave = greeting && !Thinking && (!clipSelected || gesture != null) ? Phrase(beat,.81f,2.16f,3.22f) : 0;
            wave = Mathf.MoveTowards(wave, Mathf.Lerp(wave,targetWave,smooth),dt*2.1f);
            if (clipSelected && greeting && gesture == null) wave = Mathf.MoveTowards(wave,0,dt*2.1f);
            if (wave > .003f) wavePhase += dt; else wavePhase = 0;
            float targetTalk = explaining ? .83f*Phrase(beat,.63f,.95f,1.81f) : 0;
            if (intent==YuiSpeechPlan.Intent.Tell && gesture==null)
            {
                // Let the interruption draw the hand back. Avoid holding a pose
                // through an unusually long hesitation or synthesis delay.
                targetTalk = phrasing.InterruptionPending ?
                    (.87f-.11f*Ease(.9f,2.65f,t))*Phrase(t,.59f,3.25f,4.25f) :
                    .83f*Phrase(t,.56f,1.15f,2.25f);
            }
            if (catchSelf || thanking || apologizing) targetTalk=0;
            talk = Mathf.MoveTowards(talk,Mathf.Lerp(talk,targetTalk,smooth),dt*2.2f);
            // A short intake, a longer release, then a little stillness.
            // Continuous across speech chunks and turns. No sensor input.
            float phase = time*.218f + .026f*Mathf.Sin(time*.39f) + .012f*Mathf.Sin(time*.77f);
            float depth = .91f + .09f*Mathf.Sin(time*.54f) - .27f*voice;
            breath = depth * BreathCycle(phase);
            shoulderBreath = depth * BreathCycle(phase - .028f);
            lean = .23f*Mathf.Sin(time*.32f) + .05f*Mathf.Sin(time*.53f);
        }

        private static float BreathCycle(float phase)
        {
            float t = Mathf.Repeat(phase,1f);
            return 2f*Phrase(t,.39f,.395f,.95f)-1f;
        }

        // Anatomical axes are those of the humanoid, even when the viewer rotates it.
        private void Rotate(Transform joint, float pitch, float yaw, float roll)
        {
            if (!joint) return;
            joint.rotation = Quaternion.AngleAxis(yaw, frame.up) * Quaternion.AngleAxis(pitch, frame.right) *
                Quaternion.AngleAxis(roll, frame.forward) * joint.rotation;
        }

        private void Perform()
        {
            float w = Ease(0,.85f,time);
            var chest = Bone(HumanBodyBones.Chest);
            var spine = Bone(HumanBodyBones.Spine);
            // One anticipatory weight shift and a small counter-turn. These
            // follow the greeting, never the audio chunks or the idle loop.
            float lead = wave*Phrase(wavePhase,.44f,.68f,1.52f);
            float direction = waveLeft ? -1f : 1f;
            float shift = .82f*lean + .8f*listen + direction*(-1.22f*wave + .72f*lead);
            float accent = .97f*phrasing.Energy*phrasing.Presence;
            float pitch = -.97f*breath + listen*2.35f - lift*1.9f - flinch*5 + bow*.44f + nod*.22f + 2.15f*lead;
            pitch += 2.5f*buoyancy + .85f*emphasis + inclination + 6.2f*invitation - 6.5f*startled;
            pitch += 4.8f*protest - 2.7f*amusement;
            float yaw = .95f*lean - direction*(3.5f*wave + 1.15f*lead) + 2*talk;
            Rotate(spine, w*pitch*(chest ? .55f : 1), w*yaw*.42f, w*shift);
            Rotate(chest, w*pitch*.45f, w*yaw*.58f, w*tilt*.16f);
            // Keep the face directed at the conversation while waiting.
            // Thinking still drives the stage light, with no gaze target shift.
            float gaze = turn + .20f*Mathf.Sin(time*.61f) - yaw;
            float down = .74f*breath + .78f*nod + accent + .56f*bow - 2.5f*flinch + .85f*wave*Phrase(wavePhase-.35f,.44f,.63f,1.29f);
            down -= 3.8f*protest+.8f*amusement;
            down += .48f*inclination - 2.4f*invitation - 1.9f*startled;
            float roll = .38f*lean + tilt*.66f + 2.1f*listen + 4.6f*invitation - 3.5f*startled;
            var neck = Bone(HumanBodyBones.Neck);
            Rotate(neck, down*.34f*w, gaze*.34f*w, roll*.34f*w);
            float h = neck ? .66f*w : w;
            Rotate(Bone(HumanBodyBones.Head),down*h,gaze*h,roll*h);
            Arm(true, w, pitch, shift);
            Arm(false, w, pitch, shift);
        }

        // Correct only pinched silhouettes. A wide skirt may have required a much
        // wider fit and must never be squeezed back into a fixed reference pose.
        public static float OpenRestDegrees(float reach, float lateral)
        {
            if (reach <= .0001f) return 0;
            return Mathf.Clamp((.25f - lateral / reach)*Mathf.Rad2Deg, 0, 5);
        }

        private void Arm(bool right, float w, float pitch, float shift)
        {
            var upper = Bone(right ? HumanBodyBones.RightUpperArm : HumanBodyBones.LeftUpperArm);
            var lower = Bone(right ? HumanBodyBones.RightLowerArm : HumanBodyBones.LeftLowerArm);
            var hand = Bone(right ? HumanBodyBones.RightHand : HumanBodyBones.LeftHand);
            if (!upper || !lower || !hand) return;
            float side = right ? 1 : -1;
            Vector3 outwards = side * frame.right;
            float reach = Vector3.Distance(upper.position,lower.position) + Vector3.Distance(lower.position,hand.position);
            float lateral = Vector3.Dot(hand.position-upper.position,outwards);
            if (reach < .0001f) return;
            float open = bundled ? 0 : OpenRestDegrees(reach,lateral);
            // Lift the clavicle, not the whole avatar. Measure its lateral
            // lever so long and short shoulders travel a similar fraction of
            // arm length. Counter-rotate the upper arm to preserve its hang.
            var shoulder = Bone(right ? HumanBodyBones.RightShoulder : HumanBodyBones.LeftShoulder);
            if (shoulder && upper.IsChildOf(shoulder))
            {
                float lever = Vector3.Dot(upper.position - shoulder.position, outwards);
                if (lever > reach*.025f)
                {
                    float degrees = Mathf.Min(3.2f,.0075f*reach/lever*Mathf.Rad2Deg);
                    float accentuation = phrasing.Energy*phrasing.Presence;
                    float rise = w*side*degrees*(shoulderBreath + 1.95f*buoyancy + 2.0f*startled + .38f*accentuation + shoulderAccent);
                    Rotate(shoulder, 0, 0, rise);
                    Rotate(upper, 0, 0, -.91f*rise);
                }
            }
            Rotate(upper, w*(-.78f*pitch + 2.4f + side*.55f), 0,
                w*(side*(open + .6f + 2*lift + 5*flinch) - .85f*shift));
            Rotate(lower, w*(-5.7f-side*1.4f-.35f*breath-18*flinch-7*lift),0,0);

            float hello = right && !clipSelected && gesture == null && !startGesture ? wave*w : 0;
            float offer = right || gesture != null ? 0 : talk*w*(1-wave);
            float amount = Mathf.Max(hello,offer);
            if (amount < .001f) return;
            var up = frame.up;
            var forward = frame.forward;
            float swing = Mathf.Sin((wavePhase-.66f)*4.45f)*(motion=="wave_small" ? .55f : 1);
            var elbow = outwards*(right ? .52f : .36f) - up*(right ? .72f : .81f) + forward*(right ? .55f : .42f);
            Aim(upper, lower, elbow, amount);

            // Lead with the elbow and lift the forearm through the space in front
            // of the shoulder. The through-point prevents a near-180 degree flip.
            var through = forward + outwards*.27f + up*.1f;
            var target = right
                ? up + forward*.19f + outwards*(-.083f + swing*.089f)
                : forward + up*.56f + outwards*.065f;
            var start = (hand.position - lower.position).normalized;
            var arc = Vector3.Slerp(Vector3.Slerp(start, through.normalized, amount),
                Vector3.Slerp(through.normalized, target.normalized, amount), amount);
            Aim(lower,hand,arc,1);

            var middle = Bone(right ? HumanBodyBones.RightMiddleProximal : HumanBodyBones.LeftMiddleProximal);
            var index = Bone(right ? HumanBodyBones.RightIndexProximal : HumanBodyBones.LeftIndexProximal);
            var little = Bone(right ? HumanBodyBones.RightLittleProximal : HumanBodyBones.LeftLittleProximal);
            if (!middle || !index || !little) return;
            float spread = Ease(.42f,1,amount);
            var direction = right
                ? (up + forward*.09f + outwards*(.06f + .24f*swing)).normalized
                : (forward + outwards*.52f + up*.23f).normalized;
            Aim(hand, middle, direction, spread);
            var axis = (middle.position-hand.position).normalized;
            var palm = side * Vector3.Cross(middle.position-hand.position,index.position-little.position);
            var wanted = Vector3.ProjectOnPlane(right ? forward : up - outwards*.45f, axis);
            if (palm.sqrMagnitude > 1e-12f && wanted.sqrMagnitude > .01f)
            {
                var twist = Mathf.Clamp(Vector3.SignedAngle(palm,wanted,axis),-88,88)*spread;
                var handRotation = Quaternion.AngleAxis(twist,axis)*hand.rotation;
                lower.rotation = Quaternion.AngleAxis(twist*.6f,hand.position-lower.position)*lower.rotation;
                hand.rotation = handRotation;
            }
        }

        private static void Aim(Transform bone, Transform end, Vector3 direction, float amount)
        {
            var from = end.position - bone.position;
            if (from.sqrMagnitude < 1e-10f) return;
            var change = Quaternion.FromToRotation(from,direction);
            bone.rotation = Quaternion.Slerp(Quaternion.identity,change,amount)*bone.rotation;
        }
    }
}
