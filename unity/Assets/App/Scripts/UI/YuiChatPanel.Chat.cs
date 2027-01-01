using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine.EventSystems;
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
        private CancellationTokenSource activeChatCancellation;
        private string retryChatMessage;
        private string ChatCharacterId()
        {
            if (YuiAvatarSlots.IsCustomVrm(avatarSlot) && runtimeVrmImporter != null)
            {
                return runtimeVrmImporter.GetCharacterId(avatarSlot);
            }
            return "builtin:" + avatarSlot;
        }
        private string ChatSessionId(string characterId)
        {
            var key = "Yui.ChatSession." + characterId + "." + chatInteractionMode + PlayerPrefs.GetString("Yui.ChatSession.Generation", "");
            var id = PlayerPrefs.GetString(key, string.Empty);
            if (string.IsNullOrEmpty(id)) { id = Guid.NewGuid().ToString("N"); PlayerPrefs.SetString(key, id); PlayerPrefs.Save(); }
            return id;
        }

        private async System.Threading.Tasks.Task SendMessageAsync(string message)
        {
            if (isSending || deviceSyncBusy) return;
            var totalTimer = System.Diagnostics.Stopwatch.StartNew();
            if (ModelImportBlocksComposer()) return;
            if (runtimeVrmImporter != null && runtimeVrmImporter.IsImporting)
            { SetStatus("アバターの読み込みが終わってから送信してください。"); return; }
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationTokenSource.Token);
            activeChatCancellation = operation;
            retryChatMessage = message;
            var responseReceived = false;
            var characterId = ChatCharacterId();
            var dialogueMode = chatInteractionMode;
            var retainDialogue = !secretMode;
            var sessionId = ChatSessionId(characterId);
            var taskId = chatInteractionMode == "work" ? Guid.NewGuid().ToString("N") : null;
            var chatRequestId = Guid.NewGuid().ToString("N");
            // Diagnostics must not create an undeletable second copy of a conversation.
            Debug.Log($"Yui chat request: mode={conversationMode}, input_chars={message?.Length ?? 0}");
            isSending = true;
            SetInteractable(false);
            var userArchiveId=AppendLog("You", message, Newtonsoft.Json.JsonConvert.SerializeObject(new { request_id=chatRequestId, session_id=sessionId, character_id=characterId, role="user" }));
            SetStatus("Thinking...");
            SetPendingLine(CharacterName, "考え中...");
            YuiMemoryDiagnostics.LogSnapshot("chat_before_request", $"user_chars={message?.Length ?? 0}");

            try
            {
                if (avatarController && avatarController.StageMotion) avatarController.StageMotion.Thinking = true;
                var dedicated = PlanDedicatedLookup(message);
                var endpoint = dedicated == null
                    ? await SelectAiEndpointAsync(YuiPhysicalAI.LocalAI.YuiLocalAiCapability.Chat, operation.Token)
                    : selectedChatEndpoint = ResolveAiEndpoint(YuiPhysicalAI.LocalAI.YuiLocalAiCapability.Chat);
                SetStatus("Generating...");
                SetPendingLine(CharacterName, "返答生成中...");
                if (pendingVisionImageAttachment.HasImage && !ShouldAttachImageForApiChat())
                {
                    var dataUrl = pendingVisionImageAttachment.ImageDataUrl;
                    var comma = dataUrl.IndexOf(',');
                    var mime = dataUrl.Substring(5, dataUrl.IndexOf(';') - 5);
                    latestVision = await AnalyzeImageViaRuntimeAsync(
                        Convert.FromBase64String(dataUrl.Substring(comma + 1)),
                        "attachment", "general", mime, operation.Token);
                    operation.Token.ThrowIfCancellationRequested();
                }
                var chatTimer = System.Diagnostics.Stopwatch.StartNew();
                var request = new ChatRequest
                    {
                        RequestId = chatRequestId,
                        LanguageCode = YuiUiLocalization.Language,
                        CharacterId = characterId,
                        SessionId = sessionId,
                        TaskId = taskId,
                        UserId = userId,
                        Message = message,
                        DedicatedLookup = dedicated,
                        Context = dedicated == null ? CreateChatContext(message) : new RequestContext(),
                        Mode = chatInteractionMode,
                        Secret = secretMode,
                        CustomInstruction = customInstruction,
                        ResponseInstruction = PlayerPrefs.GetString(YuiPrefsKeys.ResponseInstruction,""),
                        CharacterName = characterName
                    };
                var turn = await SendTurnAsync(request, endpoint, operation.Token);
                var chat = turn.Answer;
                operation.Token.ThrowIfCancellationRequested();
                responseReceived = true;
                if (retainDialogue)
                {
                    try { DialogueStore.Append(characterId, dialogueMode, message, LocalSearchDialogueText(chat.Text)); if (!chat.SharedCanonical && userArchiveId!=null) CharacterMemoryStore.Remember(characterId, message, !retainDialogue, userArchiveId); }
                    catch (Exception ex) { Debug.LogWarning("Recent character dialogue was not saved: " + ex.Message); }
                }
                retryChatMessage = null;
                RememberToolTurn(turn);
                pendingDocument = null;
                pendingVisionImageAttachment.MarkConsumedAfterSuccessfulChat();
                Debug.Log($"Yui chat latency: {chatTimer.ElapsedMilliseconds} ms");
                YuiMemoryDiagnostics.LogSnapshot(
                    "chat_after_response",
                    $"user_chars={message?.Length ?? 0},reply_chars={chat?.Text?.Length ?? 0},chat_ms={chatTimer.ElapsedMilliseconds}");

                ClearPendingLine();
                AppendLog(CharacterName, chat.Text, JsonConvert.SerializeObject(new {
                    schema_version = 1, character_id = characterId, session_id = sessionId,
                    task_id = taskId, request_id = chatRequestId, mode = chatInteractionMode,
                    created_at = DateTime.UtcNow.ToString("o")
                }));
                Debug.Log($"Yui reply visible latency: {totalTimer.ElapsedMilliseconds} ms");
                if (chat.ShowBeginning) chatLogView?.RevealLatestStart();
                if (turn.Png != null || turn.Files.Length > 0) ShowToolOutput(turn);
                Debug.Log($"Yui motion: face={chat.Face}, anim={chat.Animation}");
                if (avatarController != null)
                {
                    avatarController.ApplyResponse(chat);
                }
                if (chatdollKitController != null)
                {
                    chatdollKitController.ApplyResponse(chat);
                }

                // Scope motion to this answer. History replay and voice previews
                // share the AudioSource but must not replay a previous reaction.
                replyingWithSpeech = true;
                UpdateComposerState();
                await SpeakResponseAsync(chat, chatRequestId, operation.Token,
                    stage: avatarController ? avatarController.StageMotion : null, turnTimer: totalTimer);
                YuiMemoryDiagnostics.LogSnapshot(
                    "chat_after_tts",
                    $"user_chars={message?.Length ?? 0},reply_chars={chat?.Text?.Length ?? 0},total_ms={totalTimer.ElapsedMilliseconds}");
                Debug.Log($"Yui total response latency: {totalTimer.ElapsedMilliseconds} ms");
                SetStatus("Ready");
            }
            catch (OperationCanceledException)
            {
                ClearPendingLine();
                SetStatus("停止しました");
            }
            catch (YuiBackendException ex) when (ex.StatusCode == 0 && !responseReceived)
            {
                ClearPendingLine();
                SetStatus("Backend offline");
                AppendLog(
                    "System",
                    $"Backendに接続できません。PCでBackendを起動し、設定の接続先とVPN接続を確認してください。\n接続先: {ex.Url}");
                Debug.LogError(ex);
            }
            catch (Exception ex)
            {
                ClearPendingLine();
                SetStatus(responseReceived ? "Voice unavailable" : ex.Message.Contains("repetitive_response") ? YuiSimpleDialog.L("反復を検出して停止しました","Repetition detected · Stopped") : IsLocalAiConversationMode() ? "Local AI unavailable" : "Error");
                var errorMessage = ex is YuiBackendException backendException
                    ? backendException.UserMessage
                    : ex.Message;
                AppendLog("System", errorMessage);
                Debug.LogError(ex);
            }
            finally
            {
                if (avatarController && avatarController.StageMotion) avatarController.StageMotion.Thinking = false;
                var next = afterReplySpeech;
                afterReplySpeech = null;
                replyingWithSpeech = false;
                activeChatCancellation = null;
                if (!responseReceived && inputField != null && string.IsNullOrEmpty(inputField.text))
                    inputField.text = message;
                isSending = false;
                SetInteractable(true);
                if (inputField != null && next == null && !(inputField.isFocused && HasTypedDraft))
                {
                    inputField.DeactivateInputField();
                    if (EventSystem.current != null
                        && EventSystem.current.currentSelectedGameObject == inputField.gameObject)
                    {
                        EventSystem.current.SetSelectedGameObject(null);
                    }
                    FocusDesktopComposer();
                }
                next?.Invoke();
            }
        }

    }
}
