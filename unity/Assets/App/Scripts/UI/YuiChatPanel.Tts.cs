using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using YuiPhysicalAI.Audio;
using YuiPhysicalAI.Api;
using YuiPhysicalAI.Avatar;
using YuiPhysicalAI.Core;
using YuiPhysicalAI.Platform;

namespace YuiPhysicalAI.UI
{
    public sealed partial class YuiChatPanel
    {
        public async void PreviewVoice()
        {
            await PreviewVoiceAsync(null);
        }

        public async void PreviewVoice(Action onFinished)
        {
            await PreviewVoiceAsync(onFinished);
        }

        public async Task PreviewVoiceAsync(Action onFinished = null)
        {
            if (isSending || isRecording || !responseSpeechGate.Wait(0))
            {
                onFinished?.Invoke();
                return;
            }
            try
            {
                await PlayVoicePreviewAsync();
            }
            finally
            {
                responseSpeechGate.Release();
                onFinished?.Invoke();
            }
        }

        private async Task PlayVoicePreviewAsync()
        {
            if (audioSource == null)
            {
                SetStatus("Voice unavailable");
                return;
            }

            if (IsTtsMode("silent"))
            {
                SetStatus("TTS is silent");
                return;
            }

            try
            {
                using var languageOperation = CancellationTokenSource.CreateLinkedTokenSource(cancellationTokenSource.Token, speechLanguageCancellation.Token);
                var previewToken = languageOperation.Token;
                SetStatus("Previewing voice...");
                var previewText = YuiPhysicalAI.LocalAI.YuiSpeechLanguage.IsEnglish(YuiUiLocalization.Language)
                    ? "Hello, I am Yui. It is lovely to talk with you!"
                    : IsHttpTtsMode()
                    ? "こんにちは、ユイです。"
                    : "こんにちは、ユイです。声の設定はこんな感じです。";
                var clip = await SynthesizeSpeechClipAsync(
                    previewText,
                    "normal",
                    "voice-preview-" + Guid.NewGuid().ToString("N"),
                    previewToken);
                if (clip == null)
                {
                    SetStatus("Preview failed");
                    return;
                }

                var previousClip = audioSource.clip;
                audioSource.Stop();
                audioSource.clip = clip;
                DestroyOwnedAudioClip(previousClip, clip);
                audioSource.Play();
                SetStatus("Voice preview");
                while (audioSource != null && audioSource.isPlaying && !previewToken.IsCancellationRequested)
                {
                    await Task.Delay(30, previewToken);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                SetStatus("Preview failed");
                var errorMessage = ex is YuiBackendException backendException
                    ? backendException.UserMessage
                    : ex.Message;
                AppendLog("System", errorMessage);
                Debug.LogError(ex);
            }
            finally { ReleaseCurrentPlaybackClip(); }
        }

        private readonly SemaphoreSlim responseSpeechGate = new(1, 1);

        private async Task SpeakResponseAsync(ChatResponse chat, string chatRequestId,
            CancellationToken cancellationToken, bool allowChunking = true, YuiStageMotion stage = null,
            System.Diagnostics.Stopwatch turnTimer = null)
        {
            // While another playback owns the speaker, reserve the reaction
            // but advance it only from this reply's prepared clip.
            if (stage) stage.BeginReplySpeech();
            try
            {
                await responseSpeechGate.WaitAsync(cancellationToken);
                try { await SpeakResponseCoreAsync(chat, chatRequestId, cancellationToken, allowChunking, stage, turnTimer); }
                finally { responseSpeechGate.Release(); }
            }
            catch (OperationCanceledException)
            {
                if (stage) stage.CancelReplySpeech();
                throw;
            }
            finally { if (stage) stage.EndReplySpeech(); }
        }

        private async Task SpeakResponseCoreAsync(ChatResponse chat, string chatRequestId,
            CancellationToken cancellationToken, bool allowChunking, YuiStageMotion stage, System.Diagnostics.Stopwatch turnTimer)
        {
            using var languageOperation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, speechLanguageCancellation.Token);
            cancellationToken = languageOperation.Token;
            if (audioSource == null)
            {
                return;
            }

            if (IsTtsMode("silent"))
            {
                Debug.Log("Yui TTS skipped: silent mode");
                return;
            }

            var speechSource = ResolveSpeechText(chat);
            // The optional English pack can be deferred or still downloading.
            // Text conversations remain usable without per-reply synthesis failures.
            if (YuiPhysicalAI.LocalAI.YuiSpeechLanguage.UsesKokoro(YuiUiLocalization.Language, ttsMode)
                && !EnglishVoiceInstalled) return;
            var shouldSpeak = chat.ShouldTts
                || (forceTtsForNonEmptyReplies && !string.IsNullOrWhiteSpace(speechSource));
            Debug.Log(
                $"Yui TTS decision: should_tts={chat.ShouldTts}, force_non_empty={forceTtsForNonEmptyReplies}, should_speak={shouldSpeak}, display_length={(chat.Text ?? string.Empty).Length}, speech_length={speechSource.Length}");

            if (!shouldSpeak)
            {
                return;
            }

            string ForVoice(string value) => IsTtsMode("irodori-native") && !YuiPhysicalAI.LocalAI.YuiSpeechLanguage.IsEnglish(YuiUiLocalization.Language)
                ? YuiSpeechTextUtility.IrodoriClockReading(value) : value;
            var speechText = ForVoice(YuiSpeechTextUtility.PrepareForSynthesis(speechSource, YuiUiLocalization.Language));
            if (string.IsNullOrWhiteSpace(speechText))
            {
                return;
            }

            if (IsLikelyBrokenSpeechText(speechText))
            {
                Debug.LogWarning("Yui TTS skipped broken speech text.");
                SetStatus("Ready");
                return;
            }

            SetStatus("Speaking...");
            audioSource.Stop();

            var chunks = allowChunking
                ? SplitSpeechTextForCurrentTts(speechText)
                : new[] { speechText };
            if (stage) stage.PlanReplySpeech(speechText, ForVoice(YuiSpeechTextUtility.NormalizeForSpeech(speechSource, YuiUiLocalization.Language)));
            Debug.Log($"Yui TTS chunks: {chunks.Length}");

            if (IsHttpTtsMode() && chunks.Length > 1)
            {
                await SpeakResponseWithPrefetchAsync(chunks, chat.VoiceStyle, chatRequestId, cancellationToken, stage, turnTimer);
                return;
            }

            try
            {
                for (var index = 0; index < chunks.Length; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var synthesis = SynthesizeSpeechClipAsync(chunks[index], chat.VoiceStyle,
                        $"{chatRequestId}-tts-{index}", cancellationToken);
                    var clip = await AwaitSpeechClipAsync(synthesis, cancellationToken);
                    await PlayPreparedSpeechClipAsync(clip, cancellationToken, stage, chunks[index], index == 0 ? turnTimer : null);
                }
                await WaitForCurrentPlaybackToFinishAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                SetStatus("Connected");
            }
            finally { ReleaseCurrentPlaybackClip(); }
        }

        // Cancellation must not wait for a native engine or network request to
        // drain. A late result belongs to this cancelled turn, never to the player.
        private static async Task<AudioClip> AwaitSpeechClipAsync(Task<AudioClip> synthesis, CancellationToken token)
        {
            if (!synthesis.IsCompleted && token.CanBeCanceled)
            {
                var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = token.Register(() => stop.TrySetResult(true));
                if (await Task.WhenAny(synthesis, stop.Task) != synthesis)
                {
                    _ = DiscardSpeechClipAsync(synthesis);
                    throw new OperationCanceledException(token);
                }
            }
            return await synthesis;
        }

        private static async Task DiscardSpeechClipAsync(Task<AudioClip> synthesis)
        {
            try { DestroyOwnedAudioClip(await synthesis, null); }
            catch (Exception) { /* The cancelled turn no longer owns the status or speaker. */ }
        }

        private async Task PlayPreparedSpeechClipAsync(AudioClip clip, CancellationToken cancellationToken,
            YuiStageMotion stage, string spoken, System.Diagnostics.Stopwatch firstClipTimer)
        {
            if (clip == null) throw new InvalidOperationException("Speech synthesis returned no audio.");
            var ownedByPlayer = false;
            try
            {
                await WaitForCurrentPlaybackToFinishAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var previous = audioSource.clip;
                audioSource.Stop();
                audioSource.clip = clip;
                ownedByPlayer = true;
                DestroyOwnedAudioClip(previous, clip);
                if (stage) stage.PrepareSpeechClip(spoken, clip);
                audioSource.Play();
                if (firstClipTimer != null)
                    Debug.Log($"Yui first playback latency: {firstClipTimer.ElapsedMilliseconds} ms");
            }
            finally { if (!ownedByPlayer) DestroyOwnedAudioClip(clip, null); }
        }

        private string ResolveSpeechText(ChatResponse chat)
        {
            if (chat == null)
            {
                return string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(chat.SpokenText))
            {
                return chat.SpokenText;
            }

            if (!YuiChatRequestModes.IsWork(chatInteractionMode))
            {
                return chat.Text ?? string.Empty;
            }

            var compact = string.Join(
                " ",
                (chat.Text ?? string.Empty).Split(
                    new[] { ' ', '\r', '\n', '\t' },
                    StringSplitOptions.RemoveEmptyEntries));
            if (string.IsNullOrWhiteSpace(compact))
            {
                return "作業結果を画面にまとめたよ。";
            }

            var end = compact.IndexOfAny(new[] { '。', '！', '？', '!', '?' });
            if (end >= 0)
            {
                compact = compact.Substring(0, end + 1);
            }

            return compact.Length > 160 ? compact.Substring(0, 157).TrimEnd() + "..." : compact;
        }

        private async Task SpeakResponseWithPrefetchAsync(
            string[] chunks,
            string voiceStyle,
            string chatRequestId,
            CancellationToken cancellationToken, YuiStageMotion stage, System.Diagnostics.Stopwatch turnTimer)
        {
            using var prefetch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var tasks = new Task<AudioClip>[chunks.Length];
            try
            {
                // Keep only two chunks in flight instead of synthesizing the
                // whole answer while the user is still hearing its first sentence.
                for (var index = 0; index < chunks.Length; index++)
                {
                    prefetch.Token.ThrowIfCancellationRequested();
                    tasks[index] ??= SynthesizeSpeechClipAsync(chunks[index], voiceStyle,
                        $"{chatRequestId}-tts-{index}", prefetch.Token);
                    if (index + 1 < chunks.Length)
                        tasks[index + 1] ??= SynthesizeSpeechClipAsync(chunks[index + 1], voiceStyle,
                            $"{chatRequestId}-tts-{index + 1}", prefetch.Token);
                    var synthesis = tasks[index];
                    tasks[index] = null;
                    var clip = await AwaitSpeechClipAsync(synthesis, prefetch.Token);
                    await PlayPreparedSpeechClipAsync(clip, prefetch.Token, stage, chunks[index], index == 0 ? turnTimer : null);
                }
                await WaitForCurrentPlaybackToFinishAsync(prefetch.Token);
                prefetch.Token.ThrowIfCancellationRequested();
                SetStatus("Connected");
            }
            finally
            {
                prefetch.Cancel();
                ReleaseCurrentPlaybackClip();
                foreach (var pending in tasks)
                {
                    if (pending == null) continue;
                    _ = DiscardSpeechClipAsync(pending);
                }
            }
        }

        private string[] SplitSpeechTextForCurrentTts(string speechText)
        {
            if (IsTtsMode("aivis-native") || ShouldSynthesizeWithLocalAiRuntime())
            {
                var localMaxCharacters = Mathf.Max(speechChunkMaxCharacters, 180);
                if (speechText.Length <= 90) return new[] { speechText };
                // Start a long reply at its first natural break and synthesize
                // the next part during playback. No extra HTTP requests.
                return YuiSpeechTextUtility.SplitSpeechText(speechText, localMaxCharacters, 32, 100);
            }

            if (IsHttpTtsMode())
            {
                var httpMaxCharacters = Mathf.Max(speechChunkMaxCharacters, 220);
                if (speechText.Length <= httpMaxCharacters)
                {
                    return new[] { speechText };
                }

                return YuiSpeechTextUtility.SplitSpeechText(
                    speechText,
                    httpMaxCharacters,
                    httpMaxCharacters,
                    httpMaxCharacters);
            }

            return YuiSpeechTextUtility.SplitSpeechText(speechText, speechChunkMaxCharacters);
        }

        private static void DestroyOwnedAudioClip(AudioClip previousClip, AudioClip nextClip)
        {
            if (previousClip == null || previousClip == nextClip)
            {
                return;
            }

#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                DestroyImmediate(previousClip);
                return;
            }
#endif
            Destroy(previousClip);
        }

        private async Task WaitForCurrentPlaybackToFinishAsync(CancellationToken cancellationToken)
        {
            while (audioSource != null && audioSource.isPlaying && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(30, cancellationToken);
            }
        }

        private void ReleaseCurrentPlaybackClip(bool collectMobileGarbage = true)
        {
            if (audioSource == null)
            {
                return;
            }

            var previousClip = audioSource.clip;
            audioSource.Stop();
            audioSource.clip = null;
            DestroyOwnedAudioClip(previousClip, null);
            if (collectMobileGarbage && previousClip != null) CollectAivisMobileGarbage();
        }

        private async Task<AudioClip> SynthesizeSpeechClipAsync(
            string text,
            string voiceStyle,
            string requestId,
            CancellationToken cancellationToken)
        {
            if(IsTtsMode("backend-profile"))
            {
                if(string.IsNullOrEmpty(backendVoiceProfileId))throw new InvalidOperationException("Backendの声を選択してください。");
                if(!string.Equals(backendVoiceServer.TrimEnd('/'),backendUrl.TrimEnd('/'),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("接続先が変更されています。このBackendの声を選び直してください。");
                await EnsureExternalDataPermissionAsync(backendUrl,false,cancellationToken);
                return await client.SynthesizeSpeechClipAsync(new TtsRequest {RequestId=requestId,Text=text,VoiceProfileId=backendVoiceProfileId}, cancellationToken);
            }

            if (YuiPhysicalAI.LocalAI.YuiSpeechLanguage.UsesKokoro(YuiUiLocalization.Language, ttsMode))
            {
                // E4B remains cached after chat on mobile. Release its idle engine before
                // loading the additional voice session, rather than keeping both large models resident.
                if (Application.isMobilePlatform && localAiService != null
                    && YuiPhysicalAI.LocalAI.YuiLocalModelSelection.SelectedId == YuiPhysicalAI.LocalAI.YuiLocalModelSelection.QualityId)
                    await localAiService.ReleaseAsync(YuiPhysicalAI.LocalAI.YuiLocalAiCapability.Chat, cancellationToken);
                var data = await YuiPhysicalAI.LocalAI.YuiKokoroSpeech.SynthesizeAsync(
                    text, EnglishVoice, Application.persistentDataPath, Application.dataPath, EnglishSpeed, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var clip = AudioClip.Create(requestId, data.Length, 1, 24000, false);
                clip.SetData(data, 0);
                return clip;
            }

            if (IsTtsMode("irodori-native"))
            {
                if (!IrodoriSupported || !IrodoriInstalled)
                    throw new InvalidOperationException(YuiSimpleDialog.L("設定の音声エンジンからIrodoriのデータを取得してください。", "Download Irodori from Voice engine in Settings."));
                if (localAiService != null)
                    await localAiService.ReleaseAsync(YuiPhysicalAI.LocalAI.YuiLocalAiCapability.Chat, cancellationToken);
                var bytes = await YuiPhysicalAI.LocalAI.YuiIrodoriSpeech.SynthesizeAsync(text, IrodoriVoice, Application.persistentDataPath, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return WavUtility.ToAudioClip(bytes, requestId);
            }

            if (IsTtsMode("aivis-native"))
            {
                return await SynthesizeAivisNativeSpeechClipAsync(text, requestId, cancellationToken);
            }

            if (YuiTtsRuntimeRouting.IsVoicevoxIntent(ttsMode))
            {
                var explicitlyNative = IsTtsMode("voicevox-native");
                if (explicitlyNative && !NativeVoicevoxAvailable())
                    throw new InvalidOperationException("端末内の音声データが未準備です。設定からデータを取得してください。");
                var route = explicitlyNative ? YuiTtsExecutionRoute.NativeVoicevox : YuiTtsRuntimeRouting.ResolveVoicevoxRoute(
                    BackendVoicevoxAvailable(),
                    NativeVoicevoxAvailable(),
                    IsRemoteBackend(),
                    preferNative: IsLocalAiConversationMode() || IsDirectOpenAiConversationMode()
                        || (YuiPhysicalAI.Core.YuiConversationModes.Normalize(conversationMode) == YuiPhysicalAI.Core.YuiConversationModes.Stable
                            && selectedChatEndpoint != YuiPhysicalAI.LocalAI.YuiAiEndpoint.Backend));
                // Route by the installed voice model, independently of LLM mode.
                if (speakerId > 0 && !YuiPhysicalAI.LocalAI.YuiVoicevoxModelCatalog.IsAvailable(speakerId))
                {
                    if (explicitlyNative || !BackendVoicevoxAvailable())
                        throw new InvalidOperationException("This voice requires Backend. Choose the available voice in Settings → Voice.");
                    route = YuiTtsExecutionRoute.Backend;
                }
                if (route == YuiTtsExecutionRoute.NativeVoicevox)
                {
                    try
                    {
                        return await SynthesizeVoicevoxCoreSpeechClipAsync(text, requestId, cancellationToken);
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        localVoicevoxUnavailable = true;
                        if (explicitlyNative || IsLocalAiConversationMode() || IsDirectOpenAiConversationMode() || !BackendVoicevoxAvailable())
                        {
                            throw;
                        }

                        Debug.LogWarning($"VOICEVOX Core failed; falling back to backend VOICEVOX: {ex.Message}");
                    }
                }
            }

            if (ShouldSynthesizeWithLocalAiRuntime())
            {
                if (localAiService == null)
                {
                    ConfigureAiRuntimeRouter();
                }

                if (localAiService != null)
                {
                    var localSpeech = await localAiService.SynthesizeSpeechAsync(
                        new YuiPhysicalAI.LocalAI.YuiLocalAiSpeechRequest
                        {
                            Text = text,
                            VoiceStyle = voiceStyle,
                            LanguageCode = YuiUiLocalization.Language,
                            SpeedScale = speedScale,
                            PitchScale = pitchScale
                        },
                        cancellationToken);

                    if (localSpeech != null && localSpeech.Success && localSpeech.AudioBytes != null && localSpeech.AudioBytes.Length > 44)
                    {
                        Debug.Log($"Yui TTS source: Local AI ({localSpeech.ModelId ?? "local runtime"}), latency={localSpeech.LatencyMs} ms");
                        return WavUtility.ToAudioClip(localSpeech.AudioBytes, requestId);
                    }

                    var error = localSpeech == null
                        ? "Local AI TTS returned no response."
                        : $"{localSpeech.ErrorCode} {localSpeech.ErrorMessage}".Trim();
                    Debug.LogWarning($"Local AI TTS failed: {error}");
                }

                return null;
            }

            try
            {
                var canTryLocalVoicevox = !localVoicevoxUnavailable
                    && YuiTtsRuntimeRouting.ShouldTryChatdollKitVoicevoxFallback(ttsMode)
                    && !IsRemoteBackend()
                    && preferChatdollKitVoicevoxTts
                    && chatdollKitVoicevoxTts != null;
                if (canTryLocalVoicevox)
                {
                    var clip = await chatdollKitVoicevoxTts.SynthesizeAsync(
                        text,
                        voiceStyle,
                        cancellationToken);
                    if (clip != null)
                    {
                        Debug.Log("Yui TTS source: ChatdollKit VoicevoxSpeechSynthesizer");
                        return clip;
                    }

                    Debug.LogWarning("Local VOICEVOX TTS returned no audio clip; falling back to backend TTS.");
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                cancellationToken.ThrowIfCancellationRequested();
                localVoicevoxUnavailable = true;
                Debug.LogWarning($"ChatdollKit VOICEVOX TTS failed; falling back to backend TTS: {ex.Message}");
            }

            cancellationToken.ThrowIfCancellationRequested();
            await EnsureExternalDataPermissionAsync(backendUrl, false, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Debug.Log("Yui TTS source: FastAPI backend direct audio");
            var backendTtsProvider = BackendTtsProviderForMode();
            var safeSpeed = YuiTtsTuning.SafeSpeedForMode(ttsMode, speedScale);
            var safePitch = YuiTtsTuning.SafePitchForMode(ttsMode, pitchScale);
            Debug.Log($"Yui TTS request: provider={backendTtsProvider}, speaker={speakerId}, speed={safeSpeed:0.###}, pitch={safePitch:0.###}, intonation={intonationScale:0.###}");
            return await client.SynthesizeSpeechClipAsync(
                new TtsRequest
                {
                    RequestId = requestId,
                    Provider = backendTtsProvider,
                    Text = text,
                    SpeakerId = speakerId,
                    SpeedScale = safeSpeed,
                    PitchScale = safePitch,
                    IntonationScale = intonationScale,
                    VolumeScale = synthesisVolumeScale,
                    PrePhonemeLength = prePhonemeLength,
                    PostPhonemeLength = postPhonemeLength,
                    VoiceInstruct = IsHttpTtsMode() ? irodoriVoiceInstruct : null,
                    VoiceGender = IsHttpTtsMode() ? irodoriVoiceGender : null,
                    VoiceLangCode = IsHttpTtsMode() ? "ja" : null
                },
                cancellationToken);
        }

        private async Task<AudioClip> SynthesizeAivisNativeSpeechClipAsync(
            string text,
            string requestId,
            CancellationToken cancellationToken)
        {
            await aivisNativeSynthesisLock.WaitAsync(cancellationToken);
            try
            {
                CollectAivisMobileGarbage();
                YuiMemoryDiagnostics.LogSnapshot("aivis_before_native", $"tts_chars={text?.Length ?? 0}");
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var safeSpeed = YuiTtsTuning.SafeSpeedForMode(ttsMode, speedScale);
                var safePitch = YuiTtsTuning.SafePitchForMode(ttsMode, pitchScale);
                var result = await YuiPhysicalAI.LocalAI.YuiAivisNativeBridge.SynthesizeAsync(
                    text, speakerId > 0 ? speakerId : 1431611904, safeSpeed, safePitch,
                    intonationScale, synthesisVolumeScale, prePhonemeLength, postPhonemeLength, cancellationToken);
                if (result == null || !result.Ok)
                    throw new InvalidOperationException(result == null ? "Aivis native bridge returned no response." :
                        $"{result.ErrorCode} {result.ErrorMessage} {FormatMissingComponents(result.MissingComponents)}".Trim());
                var audioBytes = result.AudioBytes();
                if (audioBytes == null || audioBytes.Length <= 44)
                    throw new InvalidOperationException("Aivis native bridge returned empty audio.");

                timer.Stop();
                Debug.Log($"Yui TTS source: Aivis Native, latency={timer.ElapsedMilliseconds} ms, bytes={audioBytes.Length}");
                YuiMemoryDiagnostics.LogSnapshot(
                    "aivis_after_native",
                    $"tts_chars={text?.Length ?? 0},tts_ms={timer.ElapsedMilliseconds},wav_bytes={audioBytes.Length}");
                var clip = WavUtility.ToAudioClip(audioBytes, requestId);
                audioBytes = null;
                CollectAivisMobileGarbage();
                YuiMemoryDiagnostics.LogSnapshot("aivis_after_clip", $"tts_chars={text?.Length ?? 0}");
                return clip;
            }
            finally
            {
                aivisNativeSynthesisLock.Release();
            }
        }

        private static void CollectAivisMobileGarbage()
        {
#if (UNITY_IOS || UNITY_ANDROID) && !UNITY_EDITOR
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
#endif
        }

        private async Task<AudioClip> SynthesizeVoicevoxCoreSpeechClipAsync(
            string text, string requestId, CancellationToken cancellationToken)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var result = await YuiPhysicalAI.LocalAI.YuiVoicevoxCoreBridge.SynthesizeAsync(
                text, speakerId > 0 ? speakerId : 14,
                YuiTtsTuning.SafeSpeedForMode(ttsMode, speedScale),
                YuiTtsTuning.SafePitchForMode(ttsMode, pitchScale),
                intonationScale, synthesisVolumeScale, prePhonemeLength, postPhonemeLength, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (result == null || !result.Ok)
                throw new InvalidOperationException(result == null ? "VOICEVOX Core returned no response." : (result.ErrorCode + " " + result.ErrorMessage));
            var audioBytes = result.AudioBytes();
            if (audioBytes == null || audioBytes.Length <= 44) throw new InvalidOperationException("VOICEVOX Core returned empty audio.");
            Debug.Log($"Yui TTS source: VOICEVOX Core, latency={timer.ElapsedMilliseconds} ms, bytes={audioBytes.Length}");
            // AudioClip is a Unity object and must be created on the main thread after the worker completes.
            return WavUtility.ToAudioClip(audioBytes, requestId);
        }


        private static string FormatMissingComponents(string[] missingComponents)
        {
            return missingComponents == null || missingComponents.Length == 0
                ? string.Empty
                : $"missing=[{string.Join(",", missingComponents)}]";
        }

        private string BackendTtsProviderForMode()
        {
            return YuiTtsRuntimeRouting.BackendProviderForMode(ttsMode) ?? "voicevox";
        }

        private bool ShouldSynthesizeWithLocalAiRuntime()
        {
            return IsLocalAiTtsMode() || ShouldUseOnDeviceSpeechForCurrentPlatform();
        }

        private bool IsHttpTtsMode()
        {
            return IsTtsMode("server-http");
        }

        private bool NativeVoicevoxAvailable()
        {
            if (localVoicevoxUnavailable || !YuiPhysicalAI.LocalAI.YuiVoicevoxCoreBridge.IsSupported) return false;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Android's bundled files are extracted from the APK on first synthesis.
            return true;
#else
            var root = YuiPhysicalAI.LocalAI.YuiLocalAiPathResolver.VoicevoxRootPath();
            return System.IO.File.Exists(System.IO.Path.Combine(root, "Models", "meimei_himari_1.vvm"))
                && System.IO.File.Exists(System.IO.Path.Combine(root, "open_jtalk_dic_utf_8-1.11", "sys.dic"));
#endif
        }

        public bool HasBackendVoicevox => BackendVoicevoxAvailable();

        private bool BackendVoicevoxAvailable()
        {
            if (!IsBackendRecentlyReachable() || !backendConfigLoaded || ttsProviderOptions == null)
            {
                return false;
            }

            foreach (var provider in ttsProviderOptions)
            {
                if (string.Equals(provider, "voicevox", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsLikelyBrokenSpeechText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return true;
            }

            var meaningful = 0;
            var broken = 0;
            foreach (var ch in text)
            {
                if (char.IsWhiteSpace(ch))
                {
                    continue;
                }

                meaningful++;
                if (ch == '?' || ch == '？' || ch == '\uFFFD')
                {
                    broken++;
                }
            }

            return meaningful >= 6 && broken >= meaningful * 0.45f;
        }

        private bool IsRemoteBackend()
        {
            if (client == null || string.IsNullOrWhiteSpace(client.BaseUrl))
            {
                return false;
            }

            return !client.BaseUrl.Contains("127.0.0.1")
                && !client.BaseUrl.Contains("localhost");
        }

        private void ConfigureChatdollKitVoicevoxTts()
        {
            if (chatdollKitVoicevoxTts == null || !IsTtsMode("server"))
            {
                return;
            }

            chatdollKitVoicevoxTts.Configure(
                "http://127.0.0.1:50021",
                speakerId,
                YuiTtsTuning.SafeSpeedForMode(ttsMode, speedScale),
                YuiTtsTuning.SafePitchForMode(ttsMode, pitchScale),
                intonationScale,
                synthesisVolumeScale,
                prePhonemeLength,
                postPhonemeLength);
        }

    }
}
