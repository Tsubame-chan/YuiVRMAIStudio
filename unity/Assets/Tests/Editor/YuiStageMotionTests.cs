using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using YuiPhysicalAI.Api;
using YuiPhysicalAI.Avatar;
using YuiPhysicalAI.Core;
using YuiPhysicalAI.LocalAI;

namespace YuiPhysicalAI.Tests.Editor
{
    public sealed class YuiStageMotionTests
    {
        [Test]
        public void DirectSchemaAndLocalVocabularyMatchShippedCatalog()
        {
            var catalog = JObject.Parse(Resources.Load<TextAsset>("yui_animation_catalog").text);
            var payload = YuiDirectOpenAiClient.BuildResponsesPayload(new ChatRequest { Message = "こんにちは" }, "gpt-test");
            var fields = payload["text"]["format"]["schema"]["properties"];
            CollectionAssert.AreEqual(catalog["faces"].ToObject<string[]>(), YuiAnimationCatalog.FaceNames);
            CollectionAssert.AreEqual(catalog["animations"].ToObject<string[]>(), YuiAnimationCatalog.AnimationNames);
            CollectionAssert.AreEqual(YuiAnimationCatalog.FaceNames, fields["face"]["enum"].ToObject<string[]>());
            CollectionAssert.AreEqual(YuiAnimationCatalog.AnimationNames, fields["animation"]["enum"].ToObject<string[]>());
        }

        [TestCase("standard")]
        [TestCase("work")]
        public void LocalDirectionsAreOptInAndStayOutOfUserInput(string mode)
        {
            var request = new YuiLocalAiChatRequest { Message = "こんにちは", Mode = mode };
            var plain = YuiLocalAiPromptBuilder.PrepareChatRequest(request, true);
            request.RequestAvatarCues = true;
            var stage = YuiLocalAiPromptBuilder.PrepareChatRequest(request, true);
            StringAssert.DoesNotContain(YuiAnimationCatalog.TextDirection, plain.SystemInstruction);
            StringAssert.Contains(YuiAnimationCatalog.TextDirection, stage.SystemInstruction);
            Assert.AreEqual(plain.Input, stage.Input);
            Assert.AreEqual(plain.Prompt, stage.Prompt);
        }

        [TestCase("ja", "ナギ", "ナギ")]
        [TestCase("en", "Kite", "Kite")]
        [TestCase("ja", "  ", "Yui")]
        public void StageIntroductionsUseTheConfiguredNameOnlyInTalkInstructions(string language, string name, string expected)
        {
            var request = new YuiLocalAiChatRequest {Message="自己紹介してみてください。", Mode="talk",
                LanguageCode=language, CharacterName=name, RequestAvatarCues=true};
            var prepared = YuiLocalAiPromptBuilder.PrepareChatRequest(request,true);
            string cue = YuiAnimationCatalog.TextDirection;
            StringAssert.Contains(cue,prepared.SystemInstruction);
            var ending = prepared.SystemInstruction.Substring(prepared.SystemInstruction.IndexOf(cue,System.StringComparison.Ordinal)+cue.Length);
            StringAssert.Contains(expected,ending);
            StringAssert.DoesNotContain(expected,prepared.Input);
            request.Mode="work";
            StringAssert.EndsWith(cue,YuiLocalAiPromptBuilder.PrepareChatRequest(request,true).SystemInstruction);
        }

        private static YuiLocalAiChatResponse Parse(string text, bool work = false, bool enabled = true)
            => YuiLocalAiResponseNormalizer.NormalizeChat(new YuiLocalAiChatResponse { Text = text }, work, enabled);

        [TestCase(false)]
        [TestCase(true)]
        public void ReadOnlyLeadingDirectionsAndRespectBypass(bool work)
        {
            const string body = "おはよう。引用例 [anim:thinking]";
            const string raw = "[face:joy][anim:wave_small]\n" + body;
            var result = Parse("<think>hidden</think>" + raw, work);
            Assert.AreEqual("Joy", result.Face);
            Assert.AreEqual("wave_small", result.Animation);
            Assert.AreEqual(body, result.Text);
            var plain = Parse(raw, work, false);
            Assert.AreEqual(raw, plain.Text);
            Assert.AreEqual("idle_normal", plain.Animation);
        }

        [Test]
        public void TalkReadsStructuredReplyWhileWorkPreservesJsonDocument()
        {
            const string json = "{\"text\":\"うん\",\"face\":\"Fun\",\"animation\":\"nod_big\",\"should_tts\":false}";
            var talk = Parse(json);
            Assert.AreEqual("うん", talk.Text);
            Assert.AreEqual("Fun", talk.Face);
            Assert.AreEqual("nod_big", talk.Animation);
            Assert.IsFalse(talk.ShouldTts);
            Assert.AreEqual(json, Parse(json, true).Text);
        }

        [TestCase("[face:Joy](https://example.org)")]
        [TestCase("[anim:wave_big](url)")]
        [TestCase("```text\n[face:Joy][anim:wave_big]\n```")]
        [TestCase("`[face:Joy]`")]
        public void WorkNeverConsumesMarkdownAsControlData(string document)
        {
            var result = Parse(document, true);
            Assert.AreEqual(document, result.Text);
            Assert.AreEqual("Neutral", result.Face);
            Assert.AreEqual("idle_normal", result.Animation);
        }

        [Test]
        public void LocalEchoDoesNotReachSpeech()
        {
            var reply = Parse("[face:Joy][anim:wave_small]おはよう！ [wave_small]");
            Assert.AreEqual("おはよう！", reply.Text);
            Assert.AreEqual("wave_small", reply.Animation);
            var separate = Parse("[face:Joy][anim:idle_normal]\nwave_small\nおはよう！");
            Assert.AreEqual("おはよう！", separate.Text);
            Assert.AreEqual("wave_small", separate.Animation);
            Assert.AreEqual("例 [wave_small]", Parse("例 [wave_small]", true).Text);
        }

        [TestCase("[face:Neutral]idle_normal\nOK", "OK")]
        [TestCase("[face:Neutral]Welcome\nOK", "Welcome\nOK")]
        [TestCase("[face:unknown][anim:bad_id]\nOK", "OK")]
        public void MalformedCueFallsBackWithoutSwallowingProse(string raw, string expected)
        {
            var result = Parse(raw);
            Assert.AreEqual(expected, result.Text);
            Assert.AreEqual("Neutral", result.Face);
            Assert.AreEqual("idle_normal", result.Animation);
        }

        [Test]
        public void StageOnlyPairsExactEyesAndBrowsAndRestoresTheOriginalFace()
        {
            var root = new GameObject();
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] { Vector3.zero };
                foreach (var name in new[]{"eye_喜", "eyebrow_喜", "mouth_笑い", "vrc.Blink", "eye_怒_L", "eyebrow_怒"})
                    mesh.AddBlendShapeFrame(name,100,new[]{Vector3.up},new Vector3[1],new Vector3[1]);
                var skin = root.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                for (int i=0;i<6;i++) skin.SetBlendShapeWeight(i,10+i);
                var stage = new YuiStageFace(null,skin);
                Assert.IsTrue(stage.HandlesFace);
                stage.Step("joy",1,.05f);
                Assert.That(skin.GetBlendShapeWeight(0),Is.InRange(11f,43f));
                for (int i=0;i<6;i++) stage.Step("joy",1,.05f);
                Assert.AreEqual(44f,skin.GetBlendShapeWeight(0));
                Assert.AreEqual(38f,skin.GetBlendShapeWeight(1));
                Assert.AreEqual(12f,skin.GetBlendShapeWeight(2));
                Assert.AreEqual(13f,skin.GetBlendShapeWeight(3));
                for (int i=0;i<10;i++) stage.Step("angry",1,.05f);
                for (int i=0;i<6;i++) Assert.AreEqual(10+i,skin.GetBlendShapeWeight(i));
                stage.Clear();
                stage.Step("joy",1,.1f);
                skin.SetBlendShapeWeight(0,64f); // external animation takes ownership
                stage.Clear();
                Assert.AreEqual(64f,skin.GetBlendShapeWeight(0));
                for (int i=1;i<6;i++) Assert.AreEqual(10+i,skin.GetBlendShapeWeight(i));
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void JoyUsesSmileAndCurvedEyesWithoutTakingOverVowelsOrBlink()
        {
            var root = new GameObject();
            var mesh = new Mesh();
            try
            {
                mesh.vertices = new[] {Vector3.zero};
                foreach (var name in new[]{"eye_喜","eyebrow_喜","eye_笑い","mouth_笑い","vrc.Blink","vrc.v_aa"})
                    mesh.AddBlendShapeFrame(name,100,new[]{Vector3.up},new Vector3[1],new Vector3[1]);
                var skin = root.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh = mesh;
                skin.SetBlendShapeWeight(3,7);
                skin.SetBlendShapeWeight(5,52);
                var face = new YuiStageFace(null,skin);
                for (int i=0;i<10;i++) face.Step("joy",1,.05f,1,1);
                Assert.Greater(skin.GetBlendShapeWeight(2),90);
                Assert.That(skin.GetBlendShapeWeight(3),Is.InRange(65f,85f));
                Assert.AreEqual(52,skin.GetBlendShapeWeight(5));
                skin.SetBlendShapeWeight(4,100);
                face.Step("joy",1,.05f,1,1);
                Assert.AreEqual(0,skin.GetBlendShapeWeight(2));
                Assert.AreEqual(100,skin.GetBlendShapeWeight(4));
                face.Clear();
                Assert.AreEqual(7,skin.GetBlendShapeWeight(3));
                face.Step("joy",1,.05f,1,0);
                skin.SetBlendShapeWeight(3,31);
                face.Clear();
                Assert.AreEqual(31,skin.GetBlendShapeWeight(3));
                Assert.AreEqual(52,skin.GetBlendShapeWeight(5));
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        [TestCase("Joy","あはは！ もう一回やろう！","Fun")]
        [TestCase("Joy","こんな楽しさは初めて。","Fun")]
        [TestCase("Joy","ふふっ、面白いね！","Fun")]
        [TestCase("Joy","I am having so much fun!","Fun")]
        [TestCase("Joy","わあ、うれしい！ こんな楽しい日になるなんて。","Joy")]
        [TestCase("Joy","試験に受かって本当によかったね！","Joy")]
        [TestCase("Joy","「楽しい」と言っていたよ。","Joy")]
        [TestCase("Joy","面白いとは思わない。","Joy")]
        [TestCase("Joy","楽しさを感じますか？","Joy")]
        [TestCase("Sorrow","ふふっ、楽しかったね。","Sorrow")]
        [TestCase("Neutral","面白いです。","Neutral")]
        public void DeliveryOnlyRefinesUnambiguousPlayfulReplies(string face,string text,string expected)
            => Assert.AreEqual(expected,YuiSpeechPlan.Delivery(face,text));

        [Test]
        public void StoppingBeforeVoiceOnsetCannotPlayAQueuedWave()
        {
            var root=new GameObject();
            try
            {
                var stage=root.AddComponent<YuiStageMotion>();
                stage.Bind(null,false);
                var flags=BindingFlags.NonPublic|BindingFlags.Instance;
                object Field(string name)=>typeof(YuiStageMotion).GetField(name,flags).GetValue(stage);
                typeof(YuiStageMotion).GetField("library",flags).SetValue(stage,new YuiGestureLibrary {
                    tracks=new[]{new YuiGestureLibrary.Track { cue="wave_small" }}});
                stage.React("wave_small","Joy");
                stage.BeginReplySpeech();
                for(int i=0;i<100;i++) { Run(stage,"UpdateGesture",.03f); Run(stage,"Step",.03f); }
                Assert.AreEqual(true,Field("startGesture"));
                stage.CancelReplySpeech();
                stage.EndReplySpeech();
                Run(stage,"UpdateGesture",.03f);
                Run(stage,"Step",.03f);
                Assert.AreEqual(false,Field("startGesture"));
                Assert.IsNull(Field("gesture"));
                Assert.AreEqual(0,(float)Field("wave"));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void RepeatedBigNodCannotBypassTheSharedBowBudget()
        {
            var root=new GameObject();
            try
            {
                var stage=root.AddComponent<YuiStageMotion>();
                stage.Bind(null,false);
                var flags=BindingFlags.NonPublic|BindingFlags.Instance;
                stage.React("nod_small","Neutral");
                Run(stage,"Step",.04f);
                typeof(YuiStageMotion).GetField("library",flags).SetValue(stage,new YuiGestureLibrary {
                    tracks=new[]{new YuiGestureLibrary.Track { cue="nod_big" }}});
                stage.React("nod_big","Neutral");
                Run(stage,"UpdateGesture",.03f);
                Run(stage,"Step",.03f);
                Run(stage,"UpdateGesture",.03f);
                Assert.IsFalse((bool)typeof(YuiStageMotion).GetField("startGesture",flags).GetValue(stage));
                Assert.IsNull(typeof(YuiStageMotion).GetField("gesture",flags).GetValue(stage));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase("Joy","happy_body","buoyancy")]
        [TestCase("Angry","idle_normal","protest")]
        [TestCase("Sorrow","thinking","bow")]
        [TestCase("Fun","happy_body","amusement")]
        public void ASharedAnimationCanHaveDistinctUpperBodyDelivery(string face,string motion,string active)
        {
            var root=new GameObject();
            try
            {
                var stage=root.AddComponent<YuiStageMotion>();
                stage.Bind(null,false);
                stage.React(motion,face);
                for(int i=0;i<16;i++) Run(stage,"Step",.04f);
                foreach(var name in new[]{"buoyancy","protest","bow","amusement"})
                {
                    float amount=(float)typeof(YuiStageMotion).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(stage);
                    if(name==active) Assert.Greater(amount,.22f);
                    else Assert.AreEqual(0,amount);
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase("angry",4,5)]
        [TestCase("sorrow",5,4)]
        public void NegativeExpressionsReleaseTheCornersAndLeaveLipSyncAlone(string face,int changed,int untouched)
        {
            var root=new GameObject();
            var mesh=new Mesh();
            try
            {
                mesh.vertices=new[]{Vector3.zero};
                foreach(string key in new[]{"eye_怒","eyebrow_怒","eye_哀","eyebrow_哀","mouth_不機嫌","mouth_真面目","vrc.v_aa"})
                    mesh.AddBlendShapeFrame(key,100,new[]{Vector3.up},new Vector3[1],new Vector3[1]);
                var skin=root.AddComponent<SkinnedMeshRenderer>();
                skin.sharedMesh=mesh;
                skin.SetBlendShapeWeight(changed,3);
                skin.SetBlendShapeWeight(6,41);
                var actor=new YuiStageFace(null,skin);
                for(int i=0;i<15;i++) actor.Step(face,1,.03f,0,1);
                Assert.Greater(skin.GetBlendShapeWeight(changed),25);
                Assert.AreEqual(0,skin.GetBlendShapeWeight(untouched));
                Assert.AreEqual(41,skin.GetBlendShapeWeight(6));
                actor.Clear();
                Assert.AreEqual(3,skin.GetBlendShapeWeight(changed));
                Assert.AreEqual(41,skin.GetBlendShapeWeight(6));
            }
            finally { Object.DestroyImmediate(root); Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void GratitudeAtStartOfFollowingClipReservesTheOnlyBow()
        {
            var clip=AudioClip.Create("start",17200,1,8000,false);
            try
            {
                var s=new YuiStageSpeech();
                s.Begin();
                const string line="一緒だと助かるよ。ありがとうございます。";
                s.Plan(line,line);
                s.Prepare("一緒だと助かるよ。",clip);
                Assert.IsTrue(s.BowAhead);
                s.Prepare("ありがとうございます。",clip);
                s.Advance(true,true,.016f);
                Assert.AreEqual(YuiSpeechPlan.Intent.Thank,s.Intent);
                Assert.IsFalse(s.BowAhead);
            }
            finally { Object.DestroyImmediate(clip); }
        }

        [Test]
        public void GreetingAndFirstPauseCannotBothBeBows()
        {
            var v=new YuiSpeechVariation();
            var dip=YuiSpeechVariation.Shape.Dip;
            Assert.AreEqual(dip,v.Choose(dip,0));
            Assert.AreEqual(YuiSpeechVariation.Shape.Tilt,v.Choose(dip,3.72f));
            Assert.AreEqual(YuiSpeechVariation.Shape.Lift,v.Choose(dip,4));
            v.Reset();
            Assert.AreNotEqual(dip,v.Choose(dip,0,true));
            Assert.AreEqual(dip,v.Choose(dip,2.45f));
            Assert.AreNotEqual(dip,v.Choose(dip,6));
        }

        [Test]
        public void PosesDoNotRepeatAcrossDifferentProducers()
        {
            var v=new YuiSpeechVariation();
            var last=YuiSpeechVariation.Shape.None;
            float previousDip=-10;
            for(int i=0;i<100;i++)
            {
                float now=.93f*i;
                var next=v.Choose((YuiSpeechVariation.Shape)(1+i*i%3),now,i%11==0);
                Assert.AreNotEqual(last,next);
                if(next==YuiSpeechVariation.Shape.Dip)
                {
                    Assert.GreaterOrEqual(now-previousDip,5);
                    Assert.AreNotEqual(0,i%11);
                    previousDip=now;
                }
                last=next;
            }
        }

        [TestCase("あっ、そうなんだ！")]
        [TestCase("あっ、こんにちは！")]
        [TestCase("彼は『ありがとうございます。』と答えた。")]
        [TestCase("「ごめんなさい！」と叫ぶ。")]
        [TestCase("ありがとうと言いたいくらいです。")]
        [TestCase("She said “Thank you!” today.")]
        [TestCase("No thanks.")]
        public void QuotedAndReportedSpeechDoNotEmitStrongCues(string raw)
        {
            var clip=AudioClip.Create("quote",32000,1,8000,false);
            try
            {
                var plan=new YuiSpeechPlan();
                var spoken=YuiPhysicalAI.UI.YuiSpeechTextUtility.CleanSpeechText(raw);
                plan.Plan(spoken,raw);
                plan.Prepare(spoken,clip);
                Assert.AreEqual(YuiSpeechPlan.Intent.None,plan.Next);
            }
            finally { Object.DestroyImmediate(clip); }
        }

        [Test]
        public void TheWholeTextSurvivesEverySplitInsideTheFinalWord()
        {
            string raw="ねえ、聞いてくれる？ さっき庭で、あ、まだ内緒だった。確認してくれてありがとうございます。";
            var spoken=YuiPhysicalAI.UI.YuiSpeechTextUtility.CleanSpeechText(raw);
            var clip=AudioClip.Create("split",96000,1,8000,false);
            try
            {
                for(int cut=spoken.IndexOf("ありがとう",System.StringComparison.Ordinal);cut<spoken.Length;cut++)
                {
                    var plan=new YuiSpeechPlan();
                    plan.Plan(spoken,raw);
                    var seen=new System.Collections.Generic.List<YuiSpeechPlan.Intent>();
                    foreach (var part in new[]{spoken.Substring(0,cut),spoken.Substring(cut)})
                    {
                        plan.Prepare(part.Trim(),clip);
                        while(plan.Next!=YuiSpeechPlan.Intent.None) seen.Add(plan.Take(plan.NextTime));
                    }
                    CollectionAssert.AreEqual(new[]{YuiSpeechPlan.Intent.Invite,YuiSpeechPlan.Intent.Tell,
                        YuiSpeechPlan.Intent.Catch,YuiSpeechPlan.Intent.Thank},seen);
                }
            }
            finally { Object.DestroyImmediate(clip); }
        }

        [TestCase(30)]
        [TestCase(60)]
        public void LeadingSilenceAndStaleDirectionsDoNotOwnANewUtterance(int fps)
        {
            var clip=AudioClip.Create("delayed",32000,1,8000,false);
            try
            {
                var s=new YuiStageSpeech();
                s.Begin();
                s.Prepare("楽しみですか？",clip);
                for(int i=0;i<fps;i++) s.Advance(true,false,1f/fps);
                Assert.IsFalse(s.Started);
                Assert.AreEqual(0,s.Directions);
                s.Advance(true,true,1f/fps,.02f);
                Assert.AreEqual(YuiSpeechPlan.Intent.Ask,s.Intent);
                for(int i=0;i<fps*3;i++) s.Advance(true,true,1f/fps,.02f);
                Assert.AreEqual(YuiSpeechPlan.Intent.None,s.Intent);
                s.Reset();
                Assert.AreEqual(0,s.Energy);
                Assert.IsFalse(s.Active);
            }
            finally { Object.DestroyImmediate(clip); }
        }

        [TestCase(30,.012f)]
        [TestCase(60,.048f)]
        public void UnpunctuatedSpeechRespondsToNewEmphasisWithoutAnyWords(int fps,float level)
        {
            var s=new YuiStageSpeech();
            s.Begin();
            for(int i=0;i<fps*5;i++) s.Advance(true,true,1f/fps,level);
            Assert.AreEqual(0,s.Accents);
            for(int i=0;i<fps/3;i++) s.Advance(true,true,1f/fps,level*4);
            Assert.AreEqual(1,s.Accents);
            Assert.Greater(s.Energy,0);
            s.End();
            for(int i=0;i<fps*2;i++) s.Advance(false,false,1f/fps);
            Assert.AreEqual(0,s.Presence);
        }

        [TestCase("会えて嬉しいです。")]
        [TestCase("今日は晴れです。風も穏やかです。いい天気ですね。")]
        [TestCase("『ありがとうございます』と先輩に言われたよ。")]
        public void AStatementOrReportedSpeechDoesNotQueueExtraPoses(string words)
        {
            var clip = AudioClip.Create("plain",24000,1,8000,false);
            try
            {
                var plan=new YuiSpeechPlan();
                plan.Prepare(words,clip);
                Assert.AreEqual(YuiSpeechPlan.Intent.None,plan.Next);
            }
            finally { Object.DestroyImmediate(clip); }
        }

        [Test]
        public void GratitudeFollowsTheRealPauseAndIsNotRepeatedAcrossClips()
        {
            var clip = AudioClip.Create("pause",32000,1,8000,false);
            try
            {
                var pcm=new float[32000];
                for(int i=0;i<pcm.Length;i++) pcm[i] = i>=14400 && i<17600 ? 0 : .12f;
                clip.SetData(pcm,0);
                var plan=new YuiSpeechPlan();
                plan.Prepare("助かりました。ありがとうございます。",clip);
                Assert.AreEqual(YuiSpeechPlan.Intent.None,plan.Take(1.7f));
                Assert.That(plan.NextTime,Is.InRange(2.08f,2.18f));
                Assert.AreEqual(YuiSpeechPlan.Intent.Thank,plan.Take(2.2f));
                Assert.AreEqual(YuiSpeechPlan.Intent.None,plan.Take(3.9f));
                plan.Prepare("本当にありがとう。",clip);
                Assert.AreEqual(YuiSpeechPlan.Intent.None,plan.Next);
                plan.Reset();
                plan.Prepare("よかった。",clip);
                plan.Prepare("ありがとうございます。",clip);
                Assert.AreEqual(YuiSpeechPlan.Intent.Thank,plan.Take(0));
            }
            finally { Object.DestroyImmediate(clip); }
        }

        [Test]
        public void InterruptionCanCutOffTheStoryWithinTheSameSentence()
        {
            var clip = AudioClip.Create("story",56000,1,8000,false);
            try
            {
                var plan=new YuiSpeechPlan();
                plan.Prepare("ねえ、聞いてください！昨日、公園で見つけたのは、あっ、まだ秘密でした！",clip);
                foreach(var expected in new[]{YuiSpeechPlan.Intent.Invite,YuiSpeechPlan.Intent.Tell,YuiSpeechPlan.Intent.Catch})
                    Assert.AreEqual(expected,plan.Take(plan.NextTime));
                Assert.AreEqual(YuiSpeechPlan.Intent.None,plan.Next);
                plan.Prepare("気になりますか？",clip);
                Assert.AreEqual(YuiSpeechPlan.Intent.Ask,plan.Take(0));
                plan.Prepare("すみません。",clip);
                Assert.AreEqual(YuiSpeechPlan.Intent.Apologize,plan.Take(0));
                plan.Reset();
                Assert.IsTrue(float.IsPositiveInfinity(plan.NextTime));
            }
            finally { Object.DestroyImmediate(clip); }
        }

        [TestCase(30)]
        [TestCase(60)]
        public void FivePhrasesLeaveRoomBetweenAccentsAndReleaseAtTheEnd(int fps)
        {
            var speech = new YuiStageSpeech();
            void Seconds(float duration, bool playing, bool voiced)
            {
                for (int f=0;f<Mathf.RoundToInt(fps*duration);f++)
                    speech.Advance(playing,voiced,1f/fps);
            }
            Seconds(8,true,true); // e.g. voice preview
            Assert.IsFalse(speech.Started);
            speech.Begin();
            Seconds(4,false,false);
            Assert.AreEqual(0,speech.Elapsed);
            for (int i=0;i<5;i++)
            {
                Seconds(1.55f,true,true);
                Assert.AreEqual(1,speech.Presence);
                Seconds(.25f,i%2==0,false); // in-clip pauses and between clips
                Assert.AreEqual(1,speech.Presence);
            }
            Assert.AreEqual(2,speech.Accents);
            speech.End();
            Seconds(2,true,true);
            Assert.AreEqual(0,speech.Presence);
            Assert.AreEqual(2,speech.Accents);
            speech.Reset();
            Assert.IsFalse(speech.Started);
            Assert.AreEqual(0,speech.Accents);
        }

        [Test]
        public void ShortChunksDoNotRestartReactionAndLongUnbrokenAudioStillHasAnAccent()
        {
            var speech = new YuiStageSpeech();
            speech.Begin();
            for(int i=0;i<50;i++)
            {
                speech.Advance(true,true,.05f);
                speech.Advance(false,false,.05f);
            }
            Assert.AreEqual(0,speech.Accents);
            for(int i=0;i<32;i++) speech.Advance(true,true,.05f);
            Assert.AreEqual(1,speech.Accents);
            speech.End();
            speech.Begin();
            Assert.AreEqual(0,speech.Presence);
            Assert.IsFalse(speech.Started);
        }

        [TestCase("Neutral","joy")]
        [TestCase("","joy")]
        [TestCase("Angry","angry")]
        public void HappyCueCanSupplyAMissingSmileButDoesNotOverrideAnExplicitDifferentEmotion(string face,string expected)
        {
            var root=new GameObject();
            try
            {
                var stage=root.AddComponent<YuiStageMotion>();
                stage.Bind(null,false);
                stage.React("happy_body",face);
                var flags=BindingFlags.NonPublic|BindingFlags.Instance;
                object Field(string name)=>typeof(YuiStageMotion).GetField(name,flags).GetValue(stage);
                Assert.AreEqual(expected,Field("expression"));
                for (int i=0;i<12;i++) Run(stage,"Step",.05f);
                if (expected=="joy") Assert.Greater((float)Field("grin"),.9f);
                else Assert.AreEqual(0,(float)Field("grin"));
                stage.Thinking=true;
                Run(stage,"Step",.05f);
                Assert.AreEqual(0,(float)Field("faceAmount"));
                Assert.AreEqual(0,(float)Field("grin"));
            }
            finally {Object.DestroyImmediate(root);}
        }

        [Test]
        public void StageSkipsEmptyBinaryOverridingAndOverlappingVrmExpressions()
        {
            var face = ScriptableObject.CreateInstance<UniVRM10.VRM10Expression>();
            var mouth = ScriptableObject.CreateInstance<UniVRM10.VRM10Expression>();
            try
            {
                var channels = new UniVRM10.VRM10ObjectExpression { Happy=face, Aa=mouth };
                Assert.IsFalse(YuiStageFace.CanBlend(face,channels));
                face.MorphTargetBindings = new[]{new UniVRM10.MorphTargetBinding("Body",4,1f)};
                Assert.IsTrue(YuiStageFace.CanBlend(face,channels));
                face.IsBinary = true;
                Assert.IsFalse(YuiStageFace.CanBlend(face,channels));
                face.IsBinary = false;
                face.OverrideBlink = UniGLTF.Extensions.VRMC_vrm.ExpressionOverrideType.block;
                Assert.IsFalse(YuiStageFace.CanBlend(face,channels));
                face.OverrideBlink = 0;
                mouth.MorphTargetBindings = new[]{new UniVRM10.MorphTargetBinding("Body",4,.75f)};
                Assert.IsFalse(YuiStageFace.CanBlend(face,channels));
                mouth.MorphTargetBindings = new[]{new UniVRM10.MorphTargetBinding("Body",5,1f)};
                Assert.IsTrue(YuiStageFace.CanBlend(face,channels));
            }
            finally { Object.DestroyImmediate(face); Object.DestroyImmediate(mouth); }
        }

        [Test]
        public void RestOpeningIsScaleIndependentAndNeverClosesWideSleeves()
        {
            Assert.AreEqual(0f, YuiStageMotion.OpenRestDegrees(0, 0));
            Assert.AreEqual(0f, YuiStageMotion.OpenRestDegrees(.5f, .22f));
            Assert.AreEqual(5f, YuiStageMotion.OpenRestDegrees(.5f, 0));
            var adjustment = YuiStageMotion.OpenRestDegrees(.5f, .1f);
            Assert.That(adjustment, Is.InRange(.1f, 4.9f));
            Assert.AreEqual(adjustment, YuiStageMotion.OpenRestDegrees(1, .2f), .001f);
        }

        // Step the same Update -> idle fitting -> LateUpdate sequence without relying
        // on EditMode frame time, including the previous frame's restoration pass.
        private static void Run(YuiStageMotion stage, string method, params object[] arguments)
            => typeof(YuiStageMotion).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(stage, arguments);

        [Test]
        public void IdleStaysQuietAndThinkingReturnsToFrontAfterLookingAway()
        {
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/UnityChan/Prefabs/unitychan.prefab"));
            try
            {
                var rig = root.GetComponent<Animator>();
                var stage = root.AddComponent<YuiStageMotion>();
                stage.Bind(rig, true);
                var head = rig.GetBoneTransform(HumanBodyBones.Head);
                var rest = head.rotation;
                var origin = head.position;
                var height = origin.y - rig.GetBoneTransform(HumanBodyBones.LeftFoot).position.y;
                float Tick()
                {
                    Run(stage, "Update");
                    Run(stage, "Animate", .05f);
                    return Quaternion.Angle(rest, head.rotation);
                }

                float peak = 0;
                for (int i = 0; i < 400; i++) // 20 seconds
                {
                    peak = Mathf.Max(peak, Tick());
                    Assert.Less(Mathf.Abs(Vector3.Dot(head.position - origin, root.transform.right)), .003f * height);
                }
                Assert.That(peak, Is.InRange(.08f, .7f));
                stage.React("look_away", "Neutral");
                for (int i = 0; i < 19; i++) Tick();
                Assert.Greater(Tick(), 4f);
                stage.Thinking = true;
                for (int i = 0; i < 8; i++) Tick(); // allow the previous turn to ease out
                for (int i = 0; i < 60; i++) Assert.Less(Tick(), .7f);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(30, .65f)]
        [TestCase(60, 1.6f)]
        public void BreathingRaisesTheShouldersTogetherWithoutDraggingHandsOrFeet(int fps, float size)
        {
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/UnityChan/Prefabs/unitychan.prefab"));
            try
            {
                root.transform.SetPositionAndRotation(new Vector3(1,2,-3),Quaternion.Euler(0,118,0));
                root.transform.localScale = Vector3.one*size;
                var rig = root.GetComponent<Animator>();
                rig.runtimeAnimatorController = null;
                rig.Rebind();
                rig.Update(0);
                var stage = root.AddComponent<YuiStageMotion>();
                var idle = root.AddComponent<YuiCustomVrmIdlePose>();
                idle.ApplyNow();
                stage.Bind(rig,false);
                var left = rig.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                var right = rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
                var hand = rig.GetBoneTransform(HumanBodyBones.RightHand);
                var foot = rig.GetBoneTransform(HumanBodyBones.LeftFoot);
                var initial = right.position;
                var sole = foot.position;
                float span = (left.position-right.position).magnitude;
                float lo = float.MaxValue, hi = float.MinValue;
                float left0 = left.position.y, right0 = right.position.y;
                Vector3 rest = Vector3.zero;
                int rising = 0;
                bool above = false;
                for (int i=0;i<fps*16;i++)
                {
                    idle.ApplyNow();
                    Run(stage,"Animate",1f/fps);
                    Assert.Less(Vector3.Distance(sole,foot.position),span*.0001f);
                    if (i==fps) rest = hand.position;
                    if (i>=fps)
                    {
                        float y = ((left.position.y-left0)+(right.position.y-right0))*.5f/span;
                        lo = Mathf.Min(lo,y);
                        hi = Mathf.Max(hi,y);
                        if (!above && y>.002f) { above=true; rising++; }
                        if (y<-.002f) above=false;
                        Assert.Less(Vector3.Distance(rest,hand.position),span*.16f);
                    }
                    Run(stage,"Update");
                    Assert.Less(Vector3.Distance(initial,right.position),span*.0001f);
                }
                Assert.That(hi-lo, Is.InRange(.008f,.055f));
                Assert.That(rising, Is.InRange(3,4));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void OpenPalmPlaysOnceAndRequiresBothElapsedTimeAndTwoQuietTurns()
        {
            var root = new GameObject();
            try
            {
                var stage = root.AddComponent<YuiStageMotion>();
                stage.Bind(null, false);
                var talk = typeof(YuiStageMotion).GetField("talk", BindingFlags.NonPublic | BindingFlags.Instance);
                int Offers(int frames)
                {
                    stage.React("talk_gesture_small", "Neutral");
                    int rises = 0;
                    bool raised = false;
                    for (int i = 0; i < frames; i++)
                    {
                        Run(stage, "Step", .05f);
                        bool active = (float)talk.GetValue(stage) > .4f;
                        if (active && !raised) rises++;
                        raised = active;
                    }
                    Assert.IsFalse(raised);
                    return rises;
                }

                Assert.AreEqual(1, Offers(400)); // 20 seconds without another reply
                Assert.AreEqual(0, Offers(60));
                Assert.AreEqual(0, Offers(60));
                Assert.AreEqual(1, Offers(60));
                stage.React("idle_normal", "Neutral");
                stage.React("nod_small", "Neutral");
                for (int i = 0; i < 290; i++) Run(stage, "Step", .05f);
                Assert.AreEqual(0, Offers(60)); // 17.5 seconds since the last accepted cue
                Assert.AreEqual(1, Offers(60));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void GestureRotationCoversEachTakeOnceAcrossInterleavedCuesAndNeverRepeatsAtBoundary()
        {
            var a = new YuiGestureLibrary.Track {cue="happy_body"};
            var b = new YuiGestureLibrary.Track {cue="happy_body"};
            var c = new YuiGestureLibrary.Track {cue="happy_body"};
            var single = new YuiGestureLibrary.Track {cue="nod_big"};
            var library = new YuiGestureLibrary { tracks=new[] {a,null,single,b,c} };
            var performer = new YuiGestureLibrary.Sequence();
            Assert.IsNull(performer.Next(library,"missing"));
            YuiGestureLibrary.Track previous = null;
            for (int cycle=0;cycle<50;cycle++)
            {
                var seen = new System.Collections.Generic.HashSet<YuiGestureLibrary.Track>();
                for (int i=0;i<3;i++)
                {
                    var current = performer.Next(library,"happy_body");
                    if (cycle == 0 && i == 0) Assert.AreSame(a,current);
                    Assert.AreNotSame(previous,current);
                    Assert.IsTrue(seen.Add(current));
                    Assert.AreSame(single,performer.Next(library,"nod_big"));
                    previous = current;
                }
                CollectionAssert.AreEquivalent(new[]{a,b,c},seen);
            }
            Assert.AreSame(a,new YuiGestureLibrary.Sequence().Next(library,"happy_body"));
        }

        [Test]
        public void GestureCacheUsesTheTakeAndSupersededCuesDoNotConsumeATake()
        {
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/UnityChan/Prefabs/unitychan.prefab"));
            try
            {
                var rig = root.GetComponent<Animator>();
                rig.runtimeAnimatorController = null;
                rig.Rebind();
                rig.Update(0);
                var stage = root.AddComponent<YuiStageMotion>();
                stage.Bind(rig,true);
                YuiGestureLibrary.Track Take(string arm) => new YuiGestureLibrary.Track {
                    cue="wave_small", duration=2f, weight=1f, frames=2,
                    muscles=new[]{System.Array.IndexOf(HumanTrait.MuscleName,arm+" Arm Down-Up")},
                    samples=new[]{.3f,.2f}
                };
                var first = Take("Right");
                var second = Take("Left");
                var library = new YuiGestureLibrary {tracks=new[]{first,second}};
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                typeof(YuiStageMotion).GetField("library",flags).SetValue(stage,library);
                var cache = (System.Collections.IDictionary)typeof(YuiStageMotion).GetField("solved",flags).GetValue(stage);
                var active = typeof(YuiStageMotion).GetField("gesture",flags);
                stage.React("wave_small","Joy");
                stage.React("idle_normal","Neutral");
                Run(stage,"Animate",1f/30);
                Run(stage,"Update");
                Assert.AreEqual(0,cache.Count);
                for (int k=0;k<4;k++)
                {
                    stage.React("wave_small","Joy");
                    for (int frame=0;frame<80;frame++)
                    {
                        Run(stage,"Animate",1f/30);
                        if (frame==14)
                        {
                            var take = cache[k%2==0 ? first : second];
                            Assert.IsNotNull(take);
                            Assert.AreSame(take,active.GetValue(stage));
                        }
                        Run(stage,"Update");
                    }
                }
                Assert.AreEqual(2,cache.Count);
                stage.Bind(rig,true);
                Assert.AreEqual(0,cache.Count);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase("idle_normal", "Neutral")]
        [TestCase("idle_normal", "Joy")]
        [TestCase("idle_relaxed", "Fun")]
        [TestCase("happy_body", "Joy")]
        [TestCase(" HAPPY_BODY ", "Joy")]
        public void FriendlyRepliesKeepHandsAtRestEvenWithAnOlderPoseLibrary(string cue, string face)
        {
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/UnityChan/Prefabs/unitychan.prefab"));
            try
            {
                var rig = root.GetComponent<Animator>();
                rig.runtimeAnimatorController = null;
                rig.Rebind();
                rig.Update(0);
                var idle = root.AddComponent<YuiCustomVrmIdlePose>();
                idle.ApplyNow();
                var stage = root.AddComponent<YuiStageMotion>();
                stage.Bind(rig,false);
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                typeof(YuiStageMotion).GetField("library",flags).SetValue(stage,new YuiGestureLibrary {
                    tracks = new[]{new YuiGestureLibrary.Track {cue="happy_body",variant="celebrate"}}
                });
                var left = rig.GetBoneTransform(HumanBodyBones.LeftHand);
                var right = rig.GetBoneTransform(HumanBodyBones.RightHand);
                var elbow = rig.GetBoneTransform(HumanBodyBones.RightLowerArm);
                var shoulder = rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
                float length = Vector3.Distance(shoulder.position, elbow.position) + Vector3.Distance(elbow.position,right.position);
                var takes = new System.Collections.Generic.HashSet<string>();
                for (int i=0;i<60;i++)
                {
                    idle.ApplyNow();
                    Run(stage,"Animate",1f/30);
                    Run(stage,"Update");
                }
                idle.ApplyNow();
                Run(stage,"Animate",1f/30);
                var startL = left.position;
                var startR = right.position;
                Run(stage,"Update");
                for (int turn=0;turn<3;turn++)
                {
                    stage.React(cue,face);
                    Assert.IsFalse((bool)typeof(YuiStageMotion).GetField("startGesture",flags).GetValue(stage));
                    takes.Add(typeof(YuiStageMotion).GetField("warmth",flags).GetValue(stage).ToString());
                    for(int f=0;f<88;f++)
                    {
                        idle.ApplyNow();
                        Run(stage,"Animate",1f/30);
                        Assert.Less(Vector3.Distance(startL,left.position),length*.045f);
                        Assert.Less(Vector3.Distance(startR,right.position),length*.045f);
                        Run(stage,"Update");
                    }
                }
                if (cue.Trim().ToLowerInvariant()=="happy_body")
                    CollectionAssert.AreEquivalent(new[]{"Nod","Smile","Tilt"},takes);
                else CollectionAssert.AreEquivalent(new[]{"None"},takes);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void MuscleTrackOnRotatedRigMovesOnlyTheSelectedArmThenRestoresIt()
        {
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/UnityChan/Prefabs/unitychan.prefab"));
            try
            {
                root.transform.SetPositionAndRotation(new Vector3(1, 2, -3), Quaternion.Euler(0, 117, 0));
                root.transform.localScale = Vector3.one * .65f;
                var rig = root.GetComponent<Animator>();
                rig.runtimeAnimatorController = null;
                rig.Rebind();
                rig.Update(0);
                var idle = root.AddComponent<YuiCustomVrmIdlePose>();
                idle.ApplyNow();
                var stage = root.AddComponent<YuiStageMotion>();
                stage.Bind(rig, false);
                var library = new YuiGestureLibrary { tracks = new[] {
                    new YuiGestureLibrary.Track {
                        cue="proud_pose", duration=1.8f, weight=1f, frames=2,
                        muscles=new[]{ System.Array.IndexOf(HumanTrait.MuscleName, "Right Arm Down-Up") },
                        samples=new[]{ .35f,.18f }
                    }
                }};
                typeof(YuiStageMotion).GetField("library",BindingFlags.NonPublic | BindingFlags.Instance)
                    .SetValue(stage,library);
                var hand = rig.GetBoneTransform(HumanBodyBones.RightHand);
                var other = rig.GetBoneTransform(HumanBodyBones.LeftHand);
                var foot = rig.GetBoneTransform(HumanBodyBones.RightFoot);
                Vector3 start = hand.position, rest = other.position, sole = foot.position;
                float rise = 0;
                for (int cycle=0;cycle<2;cycle++)
                {
                    stage.React("proud_pose","Joy");
                    for (int i=0;i<100;i++)
                    {
                        idle.ApplyNow();
                        Run(stage,"Animate",1f/30);
                        rise = Mathf.Max(rise,hand.position.y-start.y);
                        Assert.Less(Vector3.Distance(foot.position,sole),.0001f);
                        Assert.Less(Vector3.Distance(other.position,rest),.15f);
                        if (i==26 && cycle==0) stage.Thinking=true;
                        if (i>75) Assert.Less(Vector3.Distance(hand.position,start),.12f);
                        Run(stage,"Update");
                        Assert.Less(Vector3.Distance(start,hand.position),.0001f);
                    }
                }
                Assert.Greater(rise,.18f);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void ImportedRigWithAuthoredControllerKeepsItsOwnPose()
        {
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/UnityChan/Prefabs/unitychan.prefab"));
            try
            {
                var rig = root.GetComponent<Animator>();
                var owner = rig.runtimeAnimatorController;
                Assert.NotNull(owner);
                var idle = root.AddComponent<YuiCustomVrmIdlePose>();
                var stage = root.AddComponent<YuiStageMotion>();
                stage.Bind(rig, false);
                var hand = rig.GetBoneTransform(HumanBodyBones.RightHand);
                var before = hand.position;
                stage.React("wave_big", "Joy");
                for (int i = 0; i < 20; i++)
                {
                    Run(stage, "Update");
                    idle.ApplyNow();
                    Run(stage, "Animate", .05f);
                    Assert.Less(Vector3.Distance(before, hand.position), .0001f);
                }
                Assert.AreSame(owner, rig.runtimeAnimatorController);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void WaveRestoresFittedArmsAndNeverAccumulatesRotationOrMovesFeet()
        {
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/UnityChan/Prefabs/unitychan.prefab"));
            try
            {
                root.transform.SetPositionAndRotation(new Vector3(1, 2, -3), Quaternion.Euler(0, 117, 0));
                root.transform.localScale = Vector3.one * .65f;
                var rig = root.GetComponent<Animator>();
                rig.runtimeAnimatorController = null;
                rig.Rebind();
                rig.Update(0);
                var idle = root.AddComponent<YuiCustomVrmIdlePose>();
                idle.ApplyNow();
                var stage = root.AddComponent<YuiStageMotion>();
                stage.Bind(rig, false);
                var head = rig.GetBoneTransform(HumanBodyBones.Head);
                var arm = rig.GetBoneTransform(HumanBodyBones.RightUpperArm);
                var wrist = rig.GetBoneTransform(HumanBodyBones.RightHand);
                var foot = rig.GetBoneTransform(HumanBodyBones.LeftFoot);
                var footAtRest = foot.position;
                var wristAtRest = wrist.position;
                var headAtRest = head.localRotation;
                var armAtRest = arm.localRotation;
                stage.React("wave_big", "Joy");
                float raised = 0;
                for (int i = 0; i < 240; i++)
                {
                    idle.ApplyNow();
                    Run(stage, "Animate", 1f / 60f);
                    raised = Mathf.Max(raised, wrist.position.y - wristAtRest.y);
                    Assert.Less(Vector3.Distance(footAtRest, foot.position), .0001f);
                    Run(stage, "Update");
                    Assert.Less(Quaternion.Angle(headAtRest, head.localRotation), .1f);
                    Assert.Less(Quaternion.Angle(armAtRest, arm.localRotation), .1f);
                    Assert.Less(Vector3.Distance(wristAtRest, wrist.position), .0001f);
                }
                Assert.Greater(raised, .1f);
                Run(stage, "Animate", .02f);
                var external = Quaternion.Euler(15, 12, 8);
                arm.localRotation = external;
                Run(stage, "OnDisable");
                Assert.Less(Quaternion.Angle(headAtRest, head.localRotation), .1f);
                Assert.Less(Quaternion.Angle(external, arm.localRotation), .1f);
                idle.SetExternalAnimationActive(true);
                stage.React("wave_big", "Joy");
                for (int i = 0; i < 20; i++) { idle.ApplyNow(); Run(stage, "Animate", .05f); }
                Assert.Less(Quaternion.Angle(external, arm.localRotation), .1f);
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
