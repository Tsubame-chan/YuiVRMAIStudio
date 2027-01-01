using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace YuiPhysicalAI.Api
{
    public static class YuiDevicePlace
    {
#if (UNITY_IOS || UNITY_STANDALONE_OSX) && !UNITY_EDITOR
#if UNITY_IOS
        const string Library = "__Internal";
#else
        const string Library = "YuiDevicePlace";
#endif
        [DllImport(Library)] static extern void YuiPlace_Begin();
        [DllImport(Library)] static extern int YuiPlace_Poll([Out] byte[] buffer, int capacity);
        [DllImport(Library)] static extern void YuiPlace_End();
        static int busy;

        public static async Task<string> GetAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref busy, 1) != 0) return null;
            try
            {
                var output = new byte[256];
                YuiPlace_Begin();
                try
                {
                    var elapsed = System.Diagnostics.Stopwatch.StartNew();
#if UNITY_IOS
                    // The system prompt can suspend Unity. Check the native result before timing out.
                    bool awaitingAuthorization = true;
                    while (true)
#else
                    while (elapsed.Elapsed < TimeSpan.FromSeconds(45))
#endif
                    {
                        token.ThrowIfCancellationRequested();
                        var size = YuiPlace_Poll(output, output.Length);
#if UNITY_IOS
                        if (size == -2)
                        {
                            if (elapsed.Elapsed >= TimeSpan.FromMinutes(3)) return null;
                            await Task.Delay(120, token).ConfigureAwait(false);
                            continue;
                        }
                        if (awaitingAuthorization)
                        {
                            awaitingAuthorization = false;
                            elapsed.Restart();
                        }
                        if (size == 0 && elapsed.Elapsed >= TimeSpan.FromSeconds(45)) return null;
#endif
                        if (size < 0 || size >= output.Length) return null;
                        if (size > 0)
                        {
                            var label = Encoding.UTF8.GetString(output, 0, size);
                            return Regex.IsMatch(label, @"\A[一-龯々ヶ]{1,4}[都道府県][一-龯々ヶヵぁ-ゖァ-ヺー]{1,24}[市区町村]\z") ? label : null;
                        }
                        await Task.Delay(120, token).ConfigureAwait(false);
                    }
#if !UNITY_IOS
                    return null;
#endif
                }
                finally { YuiPlace_End(); }
            }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
            finally { Interlocked.Exchange(ref busy, 0); }
        }
#else
        public static Task<string> GetAsync(CancellationToken token)
            => token.IsCancellationRequested ? Task.FromCanceled<string>(token) : Task.FromResult<string>(null);
#endif
    }
}
