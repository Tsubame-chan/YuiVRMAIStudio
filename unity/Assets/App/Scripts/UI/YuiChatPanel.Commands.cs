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
        // Offer a new turn only after this chat reply is visible and committed.
        // History, preview, recording and Realtime own their own stop actions.
        private bool replyingWithSpeech;
        private Action afterReplySpeech;
        private bool CanInterruptReply => replyingWithSpeech && isSending && !isRecording && !deviceSyncBusy
            && !WorkActionDialogOpen && !IsRealtimeConversationMode() && !YuiLocalModelMenu.ImportBusy
            && !(runtimeVrmImporter != null && runtimeVrmImporter.IsImporting)
            && activeChatCancellation != null && !activeChatCancellation.IsCancellationRequested;
        private bool HasTypedDraft => inputField != null && !string.IsNullOrWhiteSpace(inputField.text);
        private bool CanSendNextDraft => CanInterruptReply && HasTypedDraft;

        private void InterruptReply(bool record)
        {
            if (!CanInterruptReply || inputField == null || (record ? HasTypedDraft : !HasTypedDraft)) return;
            var draft = inputField.text;
            var mode = conversationMode;
            var interaction = chatInteractionMode;
            var wasSecret = secretMode;
            var character = ChatCharacterId();
            // Leave the draft in place until the previous owner has released
            // audio, motion, and the composer. Never submit a later edit.
            afterReplySpeech = () =>
            {
                if (!this || !isActiveAndEnabled || !Application.isFocused || cancellationTokenSource.IsCancellationRequested
                    || inputField == null || inputField.text != draft || secretMode != wasSecret || conversationMode != mode
                    || chatInteractionMode != interaction || character != ChatCharacterId() || deviceSyncBusy || isSending || HasStoppableComposerOperation
                    || WorkActionDialogOpen) return;
                if (record) StartRecording();
                else SubmitDraft();
            };
            ReleaseCurrentPlaybackClip(collectMobileGarbage: false);
            activeChatCancellation.Cancel();
        }

        private void SendCurrentInput()
        {
            if (isRecording) { _ = StopRecordingAndSendAsync(); return; }
            if (afterReplySpeech != null || (startingRecording && !isSending)) return;
            if (CanSendNextDraft) { InterruptReply(record: false); return; }
            if (HasStoppableComposerOperation) { StopComposerOperation(); return; }
            SubmitDraft();
        }

        private void SubmitDraft()
        {
            if (ModelImportBlocksComposer()) return;
            if (inputField == null || isSending || deviceSyncBusy || WorkActionDialogOpen)
            {
                return;
            }

            var message = inputField.text.Trim();
            if (string.IsNullOrEmpty(message))
            {
                return;
            }

            inputField.text = string.Empty;
            _ = SendMessageAsync(message);
        }

        private void ToggleRecording()
        {
            if (CanInterruptReply && !HasTypedDraft) { InterruptReply(record: true); return; }
            if (isSending)
            {
                return;
            }

            if (isRecording)
            {
                StopComposerOperation();
                return;
            }

            StartRecording();
        }

        private void CaptureScreenAndAnalyze()
        {
            if (isSending)
            {
                return;
            }

            _ = CaptureScreenAndAnalyzeAsync();
        }

        private void ImportImageAndAnalyze()
        {
            if (isSending)
            {
                return;
            }

            _ = ImportImageAndAnalyzeFromPickerAsync();
        }


    }
}
