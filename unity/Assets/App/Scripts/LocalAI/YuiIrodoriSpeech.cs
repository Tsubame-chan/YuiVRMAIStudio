using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace YuiPhysicalAI.LocalAI
{
    public static class YuiIrodoriSpeech
    {
#if UNITY_IOS && !UNITY_EDITOR
        private const string Library = "__Internal";
#else
        private const string Library = "YuiIrodoriBridge";
#endif
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr YuiIrodori_Synthesize(string root,string text,string caption,string reference,string output);
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern void YuiIrodori_Cancel();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern void YuiIrodori_Reset();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern void YuiIrodori_Free(IntPtr error);
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern void YuiIrodori_Release();
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr YuiIrodori_Prepare(string root,string reference);
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1,1);
        public static string Root(string persistent) => Path.Combine(persistent,"YuiLocalAI","Irodori");
        public static bool IsInstalled(string persistent) => File.Exists(Path.Combine(Root(persistent),".verified"));
        public const int DefaultSpeakerId = 10005;
        public static readonly string[] Voices = {"bright_natural","gentle_friend","calm_natural"};
        public static int CompatibleSpeaker(int id) => id == 10002 || id == 10003 ? id : DefaultSpeakerId;
        public static string VoiceForSpeaker(int id) => id == 10002 ? "gentle_friend" : id == 10003 ? "calm_natural" : "bright_natural";
        public static string Caption(string voice)
        {
            switch (voice)
            {
                case "gentle_friend": return "若い女性の、親しみやすく優しい声で、落ち着いたテンポで話してください。";
                case "calm_natural": return "落ち着いた女性の声。自然な会話調で、はっきり話してください。";
                case "bright_natural": return "明るく元気な女性の声。親しみやすく、楽しそうに自然に話してください。";
                default: throw new ArgumentException("Unknown Irodori voice.", nameof(voice));
            }
        }
        // Tiny synthetic reference clips are included; the 1.96 GB model remains optional.
        private static string EnsureReference(string voice, string persistent)
        {
            if (Array.IndexOf(Voices, voice) < 0) throw new ArgumentException("Unknown Irodori voice.", nameof(voice));
            var asset = UnityEngine.Resources.Load<UnityEngine.TextAsset>("YuiVoicePacks/IrodoriReferences/" + voice);
            if (asset == null) throw new FileNotFoundException("Irodori reference audio is missing.");
            var directory = Path.Combine(Root(persistent), "yui-references-v41-fp16");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, voice + ".wav");
            var bytes = asset.bytes;
            // Refresh bundled references across application updates without trusting an old same-size file.
            if (!File.Exists(path) || !System.Linq.Enumerable.SequenceEqual(File.ReadAllBytes(path), bytes))
                File.WriteAllBytes(path, bytes);
            return path;
        }
        [UnityEngine.RuntimeInitializeOnLoadMethod]
        private static void RegisterMemoryPressure() { UnityEngine.Application.lowMemory -= OnLowMemory; UnityEngine.Application.lowMemory += OnLowMemory; }
        private static async void OnLowMemory()
        {
            try { await ReleaseAsync(); } catch (Exception e) { UnityEngine.Debug.LogWarning("Irodori release: " + e.Message); }
        }
        private static bool loaded;
        public static async Task ReleaseAsync()
        {
            await Gate.WaitAsync();
            try { if (loaded) { await Task.Run(YuiIrodori_Release); loaded = false; } }
            finally { Gate.Release(); }
        }
        private static string Manifest()
        {
            var asset = UnityEngine.Resources.Load<UnityEngine.TextAsset>("YuiVoicePacks/irodori_files");
            if (asset == null) throw new FileNotFoundException("Irodori model catalog is missing.");
            return asset.text;
        }
        private static async Task<T> WithModelAsync<T>(string voice, string persistent, CancellationToken token, Func<string,T> run)
        {
            await Gate.WaitAsync(token);
            try {
                if (!IsInstalled(persistent)) throw new InvalidOperationException("Download the Irodori voice pack first.");
                var reference = EnsureReference(voice, persistent);
                // Read Unity resources on the main thread. File checks run on the worker.
                var catalog = loaded ? null : Manifest();
                try {
                    return await Task.Run(() => {
                        token.ThrowIfCancellationRequested();
                        if (catalog != null && !YuiVoicePackInstaller.VerifyInstalledIrodori(catalog,persistent,false,token))
                            throw new InvalidDataException("Irodori model verification failed.");
                        YuiIrodori_Reset();
                        using var registration = token.Register(YuiIrodori_Cancel);
                        loaded = true;
                        return run(reference);
                    }, token);
                } catch (InvalidOperationException) {
                    await Task.Run(YuiIrodori_Release);
                    loaded = false;
                    token.ThrowIfCancellationRequested();
                    catalog ??= Manifest();
                    await Task.Run(() => YuiVoicePackInstaller.VerifyInstalledIrodori(catalog,persistent,true,token),token);
                    throw;
                }
            } finally { Gate.Release(); }
        }
        private static void CheckNativeError(IntPtr error,CancellationToken token)
        {
            try { token.ThrowIfCancellationRequested(); if (error != IntPtr.Zero) throw new InvalidOperationException(Marshal.PtrToStringAnsi(error)); }
            finally { if (error != IntPtr.Zero) YuiIrodori_Free(error); }
        }
        public static Task PrepareAsync(string voice, string persistent, CancellationToken token)
            => WithModelAsync(voice,persistent,token,reference => {
                CheckNativeError(YuiIrodori_Prepare(Root(persistent),reference),token);
                return true;
            });
        public static Task<byte[]> SynthesizeAsync(string text,string voice,string persistent,CancellationToken token)
            => WithModelAsync(voice,persistent,token,reference => {
                var output=Path.Combine(Path.GetTempPath(),"yui-irodori-"+Guid.NewGuid().ToString("N")+".wav");
                try {
                    CheckNativeError(YuiIrodori_Synthesize(Root(persistent),text,Caption(voice),reference,output),token);
                    return File.ReadAllBytes(output);
                } finally { if(File.Exists(output))File.Delete(output); }
            });
    }
}
