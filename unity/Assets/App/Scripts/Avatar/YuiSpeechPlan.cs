using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace YuiPhysicalAI.Avatar
{
    // A phrase can continue across clips, or change direction within a clip.
    // Store only relative cue positions, never dialogue or audio.
    public sealed class YuiSpeechPlan
    {
        public enum Intent { None, Invite, Tell, Catch, Thank, Apologize, Ask }
        readonly struct Marker
        {
            public readonly Intent kind;
            public readonly float seconds;
            public Marker(Intent kind, float seconds) { this.kind=kind; this.seconds=seconds; }
        }
        readonly struct Cue
        {
            public readonly int position;
            public readonly Intent kind;
            public Cue(int position, Intent kind) { this.position=position; this.kind=kind; }
        }
        static readonly Regex Parts = new Regex(@"[^。！？!?\n.]+(?:[。！？!?\n.]+|$)");
        static readonly Regex Quoted = new Regex(@"「([^」]+)」|『([^』]+)』|“([^”]+)”|""([^""]+)""");
        static readonly Regex Aside = new Regex(
            @"(?:^|[、,，…]\s*)(?<start>あっ?|おっと|しまった|いけない|待って|oops|oh wait)[、,，…！!]",RegexOptions.IgnoreCase);
        static readonly Regex Thanks = new Regex(
            @"(?:ありがと(?:う(?:ございました|ございます|ね|な)?|ね)|感謝し(?:ます|ています)|\bthank you(?: so much)?|\bthanks)$",RegexOptions.IgnoreCase);
        static readonly Regex Sorry = new Regex(
            @"(?:ごめん(?:なさい|ね)?|すみません(?:でした)?|申し訳(?:ないです|ありません(?:でした)?)|\bsorry|\bi apologize)$",RegexOptions.IgnoreCase);
        static readonly Regex Attention = new Regex(
            @"(?:聞いて(?:ください|ほしい|ほしいんです|くれる|よ|ね)?|聞いてくれませんか|ねえねえ|ちょっといいですか|guess what|listen to this)$",RegexOptions.IgnoreCase);
        static readonly Regex Reconsider = new Regex(
            @"ダメ|だめ|秘密|内緒|言え|いけな|しまった|違った|間違え|忘れて|^おっと|^oops|^oh wait",RegexOptions.IgnoreCase);
        static readonly Regex Question = new Regex(@"(?:ですか|ますか|かな|だろうか|ませんか|でしょうか|みるかい)$");

        // Some small models collapse all positive replies to Joy. Refine only
        // an already-positive delivery. Never infer an emotion from user input,
        // quotations, mixed feelings, or a question about someone else's mood.
        static readonly Regex Amusement = new Regex(
            @"(?:[あア]はは|あはっ|ははは|ふふっ|笑いが止まらない|おかしすぎ|楽し(?:い|さ|かった)|たのし(?:い|かった)|面白(?:い|かった)|おもしろ(?:い|かった)|\b(?:haha|hahaha|hilarious|so much fun|so funny)\b)",
            RegexOptions.IgnoreCase);
        static readonly Regex Mixed = new Regex(
            @"[？?「」『』“”""]|嬉し|うれし|ありがと|おめでと|[良よ]かった|喜[びん]|[悲寂辛]し|残念|(?<!止まら)ない|なく|なかっ|ません|では|じゃ|と言|って言|そうだね|らしい|ふり|\b(?:not|isn't|never|glad|congrats|thanks)\b",
            RegexOptions.IgnoreCase);
        public static string Delivery(string face,string reply)
        {
            if (!string.Equals(face,"Joy",StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(reply) || reply.Length>180) return face;
            return Amusement.IsMatch(reply) && !Mixed.IsMatch(reply) ? "Fun" : face;
        }

        readonly List<Cue> cues = new List<Cue>();
        readonly List<Marker> markers = new List<Marker>();
        readonly float[] pcm = new float[4096];
        int cursor, consumed, cueIndex;
        Intent previous;
        bool planned;
        public float NextTime => cursor<markers.Count ? markers[cursor].seconds : float.PositiveInfinity;
        public bool BowAtNextClipStart => cueIndex<cues.Count && cues[cueIndex].position==consumed &&
            (cues[cueIndex].kind==Intent.Thank || cues[cueIndex].kind==Intent.Apologize);
        public Intent Next => cursor<markers.Count ? markers[cursor].kind : Intent.None;
        public void Reset()
        {
            previous=Intent.None;
            markers.Clear();
            cues.Clear();
            consumed=cueIndex=cursor=0;
            planned=false;
        }
        public Intent Take(float seconds)
        {
            Intent result = Intent.None;
            while (cursor<markers.Count && seconds>=markers[cursor].seconds)
                result=markers[cursor++].kind;
            return result;
        }

        // The TTS splitter may cut a word or trim spaces. Analyse the whole
        // answer once, retaining only cues indexed by non-whitespace characters.
        public void Plan(string spoken, string original)
        {
            Reset();
            if (string.IsNullOrWhiteSpace(spoken)) return;
            planned=true;
            if (!string.IsNullOrEmpty(original))
            {
                int search=0;
                foreach (Match quote in Quoted.Matches(original))
                {
                    string inner=quote.Value.Substring(1,quote.Length-2).Trim();
                    if (inner.Length==0) continue;
                    int start=spoken.IndexOf(inner,search,StringComparison.Ordinal);
                    if (start<0) continue;
                    // A quotation is not a speech act of this character.
                    spoken=spoken.Substring(0,start)+Regex.Replace(inner,@"\S","#")+spoken.Substring(start+inner.Length);
                    search=start+inner.Length;
                }
            }
            Read(spoken);
        }

        void Read(string text)
        {
            int index=0, count=0;
            void Mark(Intent kind, int at)
            {
                while (index<at) if (!char.IsWhiteSpace(text[index++])) count++;
                cues.Add(new Cue(count,kind));
            }
            foreach (Match match in Parts.Matches(text))
            {
                string sentence=match.Value.Trim();
                string body=sentence.TrimEnd('。','！','？','!','?','.',(char)10).Trim();
                if (body.Length==0) continue;
                int start=match.Index+match.Value.Length-match.Value.TrimStart().Length;
                var aside=Aside.Match(sentence);
                bool asking=sentence.EndsWith("?") || sentence.EndsWith("？") || Question.IsMatch(body);
                bool turn=aside.Success && Reconsider.IsMatch(body);
                var thanks=Thanks.Match(body);
                var sorry=Sorry.Match(body);
                bool attention=Attention.IsMatch(body);
                Intent kind = attention ? Intent.Invite :
                    asking ? Intent.Ask :
                    thanks.Success && !body.EndsWith("no thanks",StringComparison.OrdinalIgnoreCase) ? Intent.Thank :
                    sorry.Success ? Intent.Apologize :
                    previous==Intent.Invite ? Intent.Tell : Intent.None;
                int offset=0;
                if (kind==Intent.Thank || kind==Intent.Apologize)
                {
                    int phrase=(kind==Intent.Thank ? thanks : sorry).Index;
                    if (phrase>6) offset=phrase;
                    turn=false;
                }
                if (kind!=Intent.None && kind!=previous && !(turn && aside.Groups["start"].Index==0))
                    Mark(kind,start+offset);
                if (turn)
                {
                    Mark(Intent.Catch,start+aside.Groups["start"].Index);
                    kind=Intent.Catch;
                }
                previous=kind;
            }
        }

        public void Prepare(string text, AudioClip clip)
        {
            markers.Clear(); cursor=0;
            if (string.IsNullOrWhiteSpace(text)) return;
            if (!planned)
            {
                cues.Clear();
                consumed=cueIndex=0;
                Read(text);
            }
            int limit=consumed;
            foreach (char c in text) if (!char.IsWhiteSpace(c)) limit++;
            while (cueIndex<cues.Count && cues[cueIndex].position<limit)
            {
                var cue=cues[cueIndex++];
                if (clip) Add(cue.kind,cue.position-consumed,limit-consumed,clip);
            }
            consumed=limit;
        }

        void Add(Intent kind,int position,int length,AudioClip clip)
        {
            float estimate = clip.length*position/length;
            float t=position==0 ? 0 : NearestPause(clip,estimate);
            if (markers.Count>0 && t-markers[markers.Count-1].seconds<.6f)
            {
                if (kind!=Intent.Catch) return;
                markers.RemoveAt(markers.Count-1);
            }
            markers.Add(new Marker(kind, t));
        }

        // Prefer an actual pause near the estimated text position. Inspect at most
        // 2.6 seconds of PCM per transition, outside the per-frame animation path.
        float NearestPause(AudioClip clip,float expected)
        {
            int channels=clip.channels, rate=clip.frequency;
            if (channels<1 || channels>2 || clip.loadState!=AudioDataLoadState.Loaded ||
                clip.loadType!=AudioClipLoadType.DecompressOnLoad || clip.samples<pcm.Length) return expected;
            int frames=pcm.Length/channels;
            int start=Mathf.Max(0,(int)((expected-1.3f)*rate));
            int end=Mathf.Min(clip.samples,(int)((expected+1.3f)*rate));
            int silent=0;
            float best=expected, score=float.PositiveInfinity;
            for (int pos=start;pos<end;pos+=frames)
            {
                int offset=Mathf.Min(pos,clip.samples-frames);
                if (!clip.GetData(pcm,offset)) return expected;
                for (int i=pos-offset;i<frames && offset+i<end;i+=8)
                {
                    float peak=Mathf.Abs(pcm[i*channels]);
                    if (channels==2) peak=Mathf.Max(peak,Mathf.Abs(pcm[i*2+1]));
                    if (peak<.006f) {silent+=8;continue;}
                    float gap=(float)silent/rate;
                    float onset=(offset+i)/(float)rate;
                    silent=0;
                    if (gap<.11f || onset<.45f || onset>clip.length-.25f) continue;
                    float distance=Mathf.Abs(onset-expected)-Mathf.Min(gap,.45f)*.85f;
                    if (distance<score) {best=onset;score=distance;}
                }
            }
            return Mathf.Max(.1f,best-.07f);
        }
    }
}
