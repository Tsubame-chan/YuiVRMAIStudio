using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using YuiPhysicalAI.Api;
using YuiPhysicalAI.Core;
using YuiPhysicalAI.LocalAI;

namespace YuiPhysicalAI.UI
{
    public sealed partial class YuiChatPanel
    {
        private sealed class MuseConnection
        {
            public string ConnectionId;
            public string CharacterId;
            public string Receipt = "依頼を受け付けました。返事が届いたら知らせます。";
        }
        private sealed class MusePending
        {
            public string RequestId;
            public string Packet;
        }
        private sealed class MuseSpeech
        {
            public YuiCompanionActivityDetails Activity;
            public YuiCompanionActivityReport Report;
        }
        private string MuseScope => YuiSyncCredentialStore.ServerKey(client.BaseUrl + "\n" + ChatCharacterId());
        private string MuseDirectory => Path.Combine(Application.persistentDataPath, "Muse", MuseScope);
        private static bool MuseTrialAvailable => false;
        public bool MuseEnabled => MuseTrialAvailable && client != null && PlayerPrefs.GetInt("Yui.Muse." + MuseScope, 0) == 1;
        private YuiSimpleDialog workActionDialog;
        private bool WorkActionDialogOpen => workActionDialog != null && workActionDialog.isActiveAndEnabled;
        private int workDialogClosedFrame = -1;
        private readonly Queue<(string Scope, string Id, string Text)> museReceipts = new();
        private readonly Dictionary<string, YuiCompanionActivityDetails> museJobs = new();
        private string museJobScope;
        private string museUnreadScope;
        private bool museRefreshing;

        public bool HandleWorkDialogKeys()
        {
            if (workDialogClosedFrame == Time.frameCount) return true;
            if (!WorkActionDialogOpen) return false;
            var dialog = workActionDialog;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                workDialogClosedFrame = Time.frameCount;
                dialog.RequestClose();
            }
            else if (Input.GetKeyDown(KeyCode.Tab))
            {
                var choices = dialog.GetComponentsInChildren<UnityEngine.UI.Selectable>()
                    .Where(control => control.IsInteractable()).ToArray();
                if (choices.Length == 0) return true;
                var current = UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject;
                var at = Array.FindIndex(choices, control => control.gameObject == current);
                var reverse = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                var index = at < 0 ? (reverse ? choices.Length - 1 : 0)
                    : (at + (reverse ? -1 : 1) + choices.Length) % choices.Length;
                choices[index].Select();
            }
            return true;
        }

        private YuiSimpleDialog OpenWorkDialog(string title, string body)
        {
            if (WorkActionDialogOpen) workActionDialog.Close();
            UnityEngine.EventSystems.EventSystem.current?.SetSelectedGameObject(null);
            var dialog = workActionDialog = YuiSimpleDialog.Create(title, body);
            dialog.AddCloseButton(dialog.Close);
            dialog.Compact(680);
            return dialog;
        }

        private void OpenWorkActions()
        {
            if ((!MuseTrialAvailable && !HasCompanionWorkTrialConfig()) ||
                !YuiChatRequestModes.IsWork(chatInteractionMode) || secretMode || isSending ||
                isRecording || deviceSyncBusy || ModelImportBlocksComposer()) return;
            var dialog = OpenWorkDialog(YuiSimpleDialog.L("Workの操作", "Work actions"), "");
            museUnreadScope = null;
            UpdateChatInteractionModeUi();
            if (MuseEnabled) {
                dialog.AddButton(YuiSimpleDialog.L("Museに依頼", "Send task to Muse"), () => {
                    if (inputField == null || string.IsNullOrWhiteSpace(inputField.text)) {
                        dialog.Body.text = YuiSimpleDialog.L("先に依頼の内容を書いてください。", "Write your request first.");
                        return;
                    }
                    if (!File.Exists(Path.Combine(MuseDirectory, "connection.json")) ||
                        string.IsNullOrWhiteSpace(YuiSyncCredentialStore.Read(client.BaseUrl))) {
                        OpenMuseSettings();
                        return;
                    }
                    _ = SendMuseAsync(inputField.text.Trim());
                    dialog.Close();
                });
            }
            else if (MuseTrialAvailable) dialog.AddButton(YuiSimpleDialog.L("Museの接続設定", "Set up Muse"), OpenMuseSettings);
            if (HasCompanionWorkTrialConfig())
                dialog.AddButton(YuiSimpleDialog.L("dotへ依頼・回答", "Send a task or answer to dot"), () => {
                    var message = inputField?.text.Trim();
                    if (string.IsNullOrEmpty(message) || isSending || deviceSyncBusy || secretMode) return;
                    inputField.text = "";
                    dialog.Close();
                    _ = ChooseCompanionWorkDestinationAsync(message);
                });
            if (MuseTrialAvailable && museJobScope == MuseScope)
                foreach (var job in museJobs.Values.Reverse()) {
                    if (!YuiMuseRequest.TryRead(job.Request, out var packet)) continue;
                    var title = ((string)packet["user_message"]).Replace('\n', ' ');
                    if (title.Length > 56) title = title.Substring(0, 56) + "…";
                    dialog.AddButton(MuseJobStatus(job.State) + " · " + title, () => OpenMuseJob(job));
                }
            FocusModal(dialog.transform);
        }

        private void OpenMuseJob(YuiCompanionActivityDetails job)
        {
            if (secretMode || museJobScope != MuseScope ||
                !YuiMuseRequest.TryRead(job.Request, out var packet)) return;
            var scope = MuseScope;
            var report = job.LatestPresentableReport();
            var body = (string)packet["user_message"];
            if (report != null) body += "\n\n" + MuseResponse(report, (string)packet["mode"]).Text;
            var dialog = OpenWorkDialog("Muse · " + MuseJobStatus(job.State), body);
            if (job.State == "waiting_user" && report?.Kind == "question") {
                var answer = "";
                dialog.AddInput(YuiSimpleDialog.L("この質問への回答", "Answer this question"), "",
                    value => answer = value).characterLimit = 8000;
                dialog.AddButton(YuiSimpleDialog.L("回答を送信", "Send answer"), () => {
                    if (!string.IsNullOrWhiteSpace(answer))
                        _ = SendMuseJobCommandAsync(dialog, scope, job, report.OpId, answer.Trim());
                });
            }
            if (job.State == "queued" || job.State == "accepted" || job.State == "running" ||
                job.State == "waiting_user")
                dialog.AddButton(YuiSimpleDialog.L("取消を依頼", "Request cancellation"), () =>
                    _ = SendMuseJobCommandAsync(dialog, scope, job, null, null));
        }

        private bool museCommandSending;

        private async Task SendMuseJobCommandAsync(YuiSimpleDialog dialog, string scope,
            YuiCompanionActivityDetails job, string question, string answer)
        {
            if (museCommandSending || scope != MuseScope || secretMode) return;
            museCommandSending = true;
            try {
                var cfg = ReadMuseConnection();
                var token = YuiSyncCredentialStore.Read(client.BaseUrl);
                var command = new YuiCompanionActivityCommand {
                    OpId = YuiCompanionWorkClient.StableId(job.ActivityId,
                        $"{job.Revision}:{question}:{WorkTrialTextHash(answer ?? "")}"),
                    ExpectedRevision = job.Revision,
                    RequestRevision = job.RequestRevision,
                    Command = question == null ? "cancel" : "answer_question",
                    Text = answer,
                    QuestionOpId = question
                };
                var receipt = await client.CompanionActivityCommandAsync(cfg.CharacterId,
                    job.ActivityId, command, token, cancellationTokenSource.Token);
                if (receipt?.ActivityId != job.ActivityId) throw new InvalidDataException();
                if (scope == MuseScope) {
                    job.State = receipt.State;
                    job.Revision = receipt.Revision;
                    SetStatus("Muse · " + MuseJobStatus(receipt.State));
                }
                if (dialog != null) dialog.Close();
            } catch (Exception ex) {
                if (dialog != null)
                    dialog.Progress.text = YuiSimpleDialog.L("受理を確認できません。再送するか、Workの作業状態を確認してください。",
                        "Could not confirm receipt. Retry or check the task in Work.");
                Debug.LogWarning("Muse command: " + ex.GetType().Name);
            } finally { museCommandSending = false; museNextPoll = 0; }
        }

        private static string MuseJobStatus(string state) => state switch {
            "queued" => YuiSimpleDialog.L("受付済み", "Queued"),
            "accepted" => YuiSimpleDialog.L("Muse受信済み", "Received by Muse"),
            "running" => YuiSimpleDialog.L("作業中", "In progress"),
            "waiting_user" => YuiSimpleDialog.L("回答待ち", "Awaiting answer"),
            "completed" => YuiSimpleDialog.L("完了", "Completed"),
            "cancel_requested" => YuiSimpleDialog.L("停止確認待ち", "Waiting for cancellation"),
            "cancelled" => YuiSimpleDialog.L("取消済み", "Cancelled"),
            "failed" => YuiSimpleDialog.L("失敗", "Failed"),
            _ => state
        };

        private float museNextPoll;
        private float museNextFullScan;
        private string museLoadedScope;
        private HashSet<string> museSeen;
        private readonly HashSet<string> museQueuedSpeech = new HashSet<string>();
        private readonly Queue<MuseSpeech> museSpeech = new Queue<MuseSpeech>();
        private CancellationTokenSource museSpeechCancellation;
        private string museSpeakingScope;

        public void SetMuseEnabled(bool value)
        {
            if (!MuseTrialAvailable) return;
            PlayerPrefs.SetInt("Yui.Muse." + MuseScope, value ? 1 : 0);
            PlayerPrefs.Save();
            museNextPoll = 0;
            if (!value) museSpeechCancellation?.Cancel();
            if (!value) museReceipts.Clear();
            SetStatus(YuiSimpleDialog.L(value ? "Museモード · 接続設定を確認してください。" : "Museモードをオフにしました。",
                value ? "Muse mode · Check connection settings." : "Muse mode is off."));
        }

        private MuseConnection ReadMuseConnection()
        {
            var path = Path.Combine(MuseDirectory, "connection.json");
            if (!File.Exists(path)) throw new InvalidOperationException(YuiSimpleDialog.L(
                "AI設定からMuseの接続を設定してください。", "Set up the Muse connection in AI settings."));
            var value = JsonConvert.DeserializeObject<MuseConnection>(File.ReadAllText(path));
            foreach (var id in new[] { value?.ConnectionId, value?.CharacterId })
                if (id == null || id.Length != 32 || id.Any(c => !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')))
                    throw new InvalidDataException("Invalid Muse connection. Re-enter the connection code.");
            return value;
        }

        public void OpenMuseSettings()
        {
            if (!MuseTrialAvailable) return;
            MuseConnection config = null;
            try { config = ReadMuseConnection(); } catch (Exception) { }
            var code = config == null ? "" : new JObject {
                ["connection_id"] = config.ConnectionId, ["character_id"] = config.CharacterId
            }.ToString(Formatting.None);
            var receipt = config?.Receipt ?? new MuseConnection().Receipt;
            var origin = MuseScope;
            var dialog = OpenWorkDialog(YuiSimpleDialog.L("Museの接続（試験）", "Muse connection (trial)"),
                YuiSimpleDialog.L("接続先: ", "Backend: ") + client.BaseUrl + "\n\n" +
                YuiSimpleDialog.L("端末を登録し、接続コードを入力します。\nMuse側で接続と新着フックを設定します。\n依頼時に口調と会話の文脈を共有します。",
                    "Register this device and enter the connection code.\nSet up the connector and wake hook in Muse.\nTasks include your character’s style and conversation context."));
            dialog.AddButton(YuiSimpleDialog.L("端末をBackendに登録", "Pair this device"), () => { dialog.Close(); OpenSyncPairing(); });
            var codeField = dialog.AddInput(YuiSimpleDialog.L("接続コード", "Connection code"), code, v => code = v);
            codeField.characterLimit = 2000;
            var ackField = dialog.AddInput(YuiSimpleDialog.L("受け付けたときの一言", "Immediate acknowledgement"), receipt, v => receipt = v);
            ackField.characterLimit = 240;
            dialog.AddButton(YuiSimpleDialog.L("接続を保存", "Save connection"), () => {
                try {
                    if (MuseScope != origin) throw new InvalidOperationException("Connection context changed.");
                    var data = JObject.Parse(code);
                    if (data.Properties().Any(p => p.Name != "connection_id" && p.Name != "character_id"))
                        throw new InvalidDataException("Use the connection code, not an API key.");
                    var next = new MuseConnection { ConnectionId = (string)data["connection_id"],
                        CharacterId = (string)data["character_id"], Receipt = receipt.Trim() };
                    foreach (var id in new[] { next.ConnectionId, next.CharacterId })
                        if (id == null || id.Length != 32 || id.Any(c => !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')))
                            throw new InvalidDataException("Invalid connection code.");
                    YuiSyncFileTransaction.Write(Path.Combine(MuseDirectory, "connection.json"),
                        Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(next)));
                    museLoadedScope = null; museNextPoll = 0;
                    dialog.Close(); SetStatus(YuiSimpleDialog.L("Museの接続を保存しました。", "Muse connection saved."));
                } catch (Exception) { dialog.Body.text = YuiSimpleDialog.L(
                    "接続コードを確認してください。APIキーはこの欄に入力しません。", "Check the connection code. Do not enter an API key here."); }
            });
            dialog.AddButton(YuiSimpleDialog.L("接続を確認", "Check connection"), async () => {
                try {
                    var cfg = ReadMuseConnection();
                    var worker = new YuiCompanionWorkClient(client, cfg.CharacterId, cfg.ConnectionId,
                        YuiSyncCredentialStore.Read(client.BaseUrl));
                    await worker.ListAsync(cancellationTokenSource.Token);
                    dialog.Body.text = YuiSimpleDialog.L("Backendへの接続を確認しました。Museからの自動受信は、実際の依頼と返答で確認してください。",
                        "Backend connection verified. Send a real request to verify Muse's automatic pickup.");
                } catch (Exception) { dialog.Body.text = YuiSimpleDialog.L("接続できません。接続先・端末登録・接続コードを確認してください。",
                    "Unable to connect. Check the backend URL, pairing and connection code."); }
            });
            if (!MuseEnabled)
                dialog.AddButton(YuiSimpleDialog.L("WorkでMuseを有効にする", "Enable Muse in Work"), () => {
                    SetMuseEnabled(true);
                    dialog.Close();
                });
        }

        private static void SaveMuseFile(string directory, string name, object value)
            => YuiSyncFileTransaction.Write(Path.Combine(directory, name), Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value)));

        private static HashSet<string> ReadMuseSeen(string directory)
        {
            var path = Path.Combine(directory, "seen.json");
            return File.Exists(path) ? new HashSet<string>(JsonConvert.DeserializeObject<List<string>>(File.ReadAllText(path))
                ?? throw new InvalidDataException("Muse receipt state is damaged.")) : new HashSet<string>();
        }

        private void ArchiveMuseUser(string character, string requestId, string activityId, JObject packet, string directory)
        {
            var seen = ReadMuseSeen(directory);
            var id = YuiCompanionWorkClient.StableId(requestId, "user-entry");
            if (seen.Contains(id)) return;
            var mode = (string)packet["mode"];
            var message = (string)packet["user_message"];
            var metadata = JsonConvert.SerializeObject(new { request_id = requestId, activity_id = activityId, external_muse = true });
            ConversationArchive(character).Append(new YuiTextArchive.Entry { Id = id, CreatedUtc = DateTime.UtcNow.ToString("o"),
                Speaker = "You", Text = message, Mode = mode, Metadata = metadata });
            seen.Add(id); SaveMuseFile(directory, "seen.json", seen);
            if (directory == MuseDirectory) museSeen = seen;
            historyGeneration++;
            if (ChatCharacterId() == character && chatInteractionMode == mode)
                chatLogView?.AppendLog("You", message, metadata, mode);
        }

        private async Task SendMuseAsync(string message)
        {
            if (!MuseEnabled || !YuiChatRequestModes.IsWork(chatInteractionMode) ||
                isSending || isRecording || deviceSyncBusy || secretMode) return;
            isSending = true; SetInteractable(false);
            var accepted = false;
            try {
                if (secretMode) throw new InvalidOperationException(YuiSimpleDialog.L("Secret ModeではMuseへ送信しません。",
                    "Muse is unavailable in Secret Mode."));
                if (pendingVisionImageAttachment.HasImage || pendingDocument != null) throw new InvalidOperationException(YuiSimpleDialog.L(
                    "Muse接続は文字入力のみです。画像を外してから送信してください。", "This Muse connection supports text. Remove the image before sending."));
                var local = ChatCharacterId(); var server = client.BaseUrl; var directory = MuseDirectory;
                var cfg = ReadMuseConnection(); var paired = YuiSyncCredentialStore.Read(server);
                var worker = new YuiCompanionWorkClient(client, cfg.CharacterId, cfg.ConnectionId, paired);
                var pendingPath = Path.Combine(directory, "pending.json");
                var pending = File.Exists(pendingPath) ? JsonConvert.DeserializeObject<MusePending>(File.ReadAllText(pendingPath)) : null;
                if (File.Exists(pendingPath) && pending == null) throw new InvalidDataException("Muse pending state is damaged.");
                if (pending != null && (!YuiMuseRequest.TryRead(pending.Packet, out var old) || (string)old["user_message"] != message))
                    throw new InvalidOperationException(YuiSimpleDialog.L("前回の依頼を確認できていません。同じ入力で再送してください。",
                        "The previous request is unconfirmed. Retry with the same text."));
                if (pending == null) {
                    var context = new JObject {
                        ["recent_dialogue"] = DialogueStore.Context(local, chatInteractionMode)
                    }.ToString(Formatting.None);
                    pending = new MusePending { RequestId = Guid.NewGuid().ToString("N"),
                        Packet = YuiMuseRequest.Build(message, CharacterName, customInstruction,
                            PlayerPrefs.GetString(YuiPrefsKeys.ResponseInstruction, ""), YuiUiLocalization.Language,
                            chatInteractionMode, context, YuiSyncCredentialStore.ServerKey(local)) };
                    SaveMuseFile(directory, "pending.json", pending);
                }
                SetStatus(YuiSimpleDialog.L("Museへの依頼を保存中…", "Saving the Muse request…"));
                var receipt = await worker.DispatchAsync(pending.RequestId, pending.Packet, cancellationTokenSource.Token);
                if (receipt?.ActivityId != YuiCompanionWorkClient.StableId(pending.RequestId, "activity"))
                    throw new InvalidDataException("Muse receipt mismatch.");
                accepted = true;
                if (client.BaseUrl == server && ChatCharacterId() == local &&
                    inputField != null && inputField.text.Trim() == message)
                    inputField.text = "";
                YuiMuseRequest.TryRead(pending.Packet, out var packet);
                ArchiveMuseUser(local, pending.RequestId, receipt.ActivityId, packet, directory);
                if (directory == MuseDirectory) {
                    var scope = MuseScope;
                    if (museJobScope != scope) { museJobs.Clear(); museJobScope = scope; }
                    if (!museJobs.ContainsKey(receipt.ActivityId))
                        museJobs[receipt.ActivityId] = new YuiCompanionActivityDetails {
                            ActivityId = receipt.ActivityId, CharacterId = cfg.CharacterId,
                            Request = pending.Packet, State = receipt.State, Revision = receipt.Revision,
                            RequestRevision = receipt.RequestRevision
                        };
                }
                File.Delete(pendingPath);
                if (client.BaseUrl == server && ChatCharacterId() == local && !secretMode) {
                    SetStatus(YuiSimpleDialog.L("Museの返答待ち · 続けて入力できます。", "Waiting for Muse · You can keep chatting."));
                    if (!string.IsNullOrWhiteSpace(cfg.Receipt)) {
                        AppendLog(CharacterName, cfg.Receipt);
                        museReceipts.Enqueue((MuseScope, pending.RequestId + "-ack", cfg.Receipt));
                    }
                }
            } catch (Exception ex) {
                if (!accepted && inputField != null && string.IsNullOrEmpty(inputField.text)) inputField.text = message;
                SetStatus(accepted ? YuiSimpleDialog.L("依頼は保存済みです。履歴・音声の処理を確認してください。",
                    "Request saved. Check history and voice output.") :
                    ex is InvalidOperationException || ex is InvalidDataException ? ex.Message :
                    YuiSimpleDialog.L("Museへ送信できません。入力を保持しました。接続設定を確認してください。",
                        "Unable to send to Muse. Input kept; check connection settings."));
                Debug.LogWarning("Muse send: " + ex.GetType().Name);
            } finally { isSending = false; SetInteractable(true); museNextPoll = 0; }
        }

        private void PollMuse()
        {
            if (!MuseTrialAvailable) return;
            if (client == null || cancellationTokenSource == null) return;
            if (museSpeechCancellation != null && (museSpeakingScope != MuseScope || !MuseEnabled || secretMode || isRecording))
                museSpeechCancellation.Cancel();
            if (!isSending && !isRecording && !secretMode && MuseEnabled &&
                !realtimeStreamActive && !realtimeWaitingForResponse &&
                museSpeechCancellation == null && audioSource != null && !audioSource.isPlaying &&
                museReceipts.Count > 0)
                _ = SpeakMuseReceiptAsync(museReceipts.Dequeue());
            if (Time.realtimeSinceStartup < museNextPoll || museRefreshing || secretMode) return;
            museNextPoll = Time.realtimeSinceStartup + 3;
            if (File.Exists(Path.Combine(MuseDirectory, "connection.json")))
                _ = RefreshMuseAsync(cancellationTokenSource.Token);
        }

        private async Task RefreshMuseAsync(CancellationToken cancellation)
        {
            if (museRefreshing) return;
            museRefreshing = true;
            var scope = MuseScope;
            var local = ChatCharacterId(); var server = client.BaseUrl; var directory = MuseDirectory;
            try {
                if (museLoadedScope != scope) {
                    museSeen = null; museLoadedScope = scope; museNextFullScan = 0;
                    museJobs.Clear(); museJobScope = scope;
                    museSpeech.Clear(); museQueuedSpeech.Clear();
                    museSpeech.Clear(); museQueuedSpeech.Clear();
                }
                museSeen ??= ReadMuseSeen(directory);
                var cfg = ReadMuseConnection(); var paired = YuiSyncCredentialStore.Read(server);
                var worker = new YuiCompanionWorkClient(client, cfg.CharacterId, cfg.ConnectionId, paired);
                var full = Time.realtimeSinceStartup >= museNextFullScan;
                var list = await worker.ListAsync(cancellation, full);
                if (MuseScope != scope || secretMode) return;
                if (full) museNextFullScan = Time.realtimeSinceStartup + 60;
                var pendingPath = Path.Combine(directory, "pending.json");
                if (!isSending && File.Exists(pendingPath)) {
                    var pending = JsonConvert.DeserializeObject<MusePending>(File.ReadAllText(pendingPath));
                    var recovered = list?.Items?.FirstOrDefault(x => x.ActivityId == YuiCompanionWorkClient.StableId(pending.RequestId, "activity"));
                    if (recovered != null && recovered.Request == pending.Packet && YuiMuseRequest.TryRead(pending.Packet, out var original)) {
                        ArchiveMuseUser(local, pending.RequestId, recovered.ActivityId, original, directory);
                        File.Delete(pendingPath); museSeen = ReadMuseSeen(directory);
                    }
                }
                foreach (var item in (list?.Items ?? new List<YuiCompanionActivityDetails>()).AsEnumerable().Reverse()) {
                    if (!YuiMuseRequest.TryRead(item.Request, out var packet)) continue;
                    if ((string)packet["character_key"] != YuiSyncCredentialStore.ServerKey(local)) continue;
                    var detail = await client.CompanionActivityDetailsAsync(cfg.CharacterId, item.ActivityId, paired, cancellation);
                    if (MuseScope != scope || secretMode) return;
                    if (detail == null) continue;
                    if (museJobScope != scope) { museJobs.Clear(); museJobScope = scope; }
                    museJobs[detail.ActivityId] = detail;
                    var mode = (string)packet["mode"];
                    foreach (var report in detail.Reports ?? new List<YuiCompanionActivityReport>()) {
                        if (!report.Applied || report.RequestRevision != detail.RequestRevision ||
                            string.IsNullOrWhiteSpace(report.OpId) || string.IsNullOrWhiteSpace(report.Text) ||
                            detail.State == "cancel_requested" || detail.State == "cancelled") continue;
                        if (!museSeen.Contains(report.OpId)) {
                            var response = MuseResponse(report, mode);
                            var metadata = JsonConvert.SerializeObject(new { activity_id = detail.ActivityId,
                                report_op_id = report.OpId, kind = report.Kind, external_muse = true });
                            ConversationArchive(local).Append(new YuiTextArchive.Entry { Id = report.OpId,
                                CreatedUtc = DateTime.UtcNow.ToString("o"), Speaker = CharacterName,
                                Text = response.Text, Mode = mode, Metadata = metadata });
                            if (report.Kind == "result" && YuiChatRequestModes.IsWork(mode))
                                DialogueStore.Append(local, mode, (string)packet["user_message"], response.Text);
                            museSeen.Add(report.OpId); SaveMuseFile(directory, "seen.json", museSeen); historyGeneration++;
                            if (report.Kind == "result" || report.Kind == "question") {
                                museUnreadScope = scope;
                                UpdateChatInteractionModeUi();
                            }
                            if (chatInteractionMode == mode) chatLogView?.AppendLog(CharacterName, response.Text, metadata, mode);
                            if (!isSending && !isRecording && YuiChatRequestModes.IsWork(chatInteractionMode))
                                SetStatus(YuiSimpleDialog.L("Muse · ", "Muse · ") + (report.Kind == "result" ?
                                YuiSimpleDialog.L("結果が届きました", "Result received") : YuiSimpleDialog.L("返答が届きました", "Update received")));
                        }
                        if (MuseEnabled && (report.Kind == "progress" || report.Kind == "question" || report.Kind == "result") &&
                            !museSeen.Contains("speech:" + report.OpId) && museQueuedSpeech.Add(report.OpId))
                            museSpeech.Enqueue(new MuseSpeech { Activity = detail, Report = report });
                    }
                }
                if (MuseScope == scope && MuseEnabled && !isSending && !isRecording &&
                    !realtimeStreamActive && !realtimeWaitingForResponse && museSpeechCancellation == null && audioSource != null &&
                    !audioSource.isPlaying && !IsTtsMode("silent") && museSpeech.Count > 0) {
                    var next = museSpeech.Dequeue(); museQueuedSpeech.Remove(next.Report.OpId);
                    if (!museJobs.TryGetValue(next.Activity.ActivityId, out var fresh) ||
                        fresh.RequestRevision != next.Report.RequestRevision ||
                        fresh.State == "cancel_requested" || fresh.State == "cancelled" || fresh.State == "failed") return;
                    var claim = await client.CompanionClaimSpeechAsync(cfg.CharacterId, next.Activity.ActivityId,
                        next.Report.OpId, paired, cancellation);
                    if (claim?.Claimed != true || MuseScope != scope || secretMode || !MuseEnabled ||
                        isSending || isRecording || realtimeStreamActive || museSpeechCancellation != null) return;
                    using var speech = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    museSpeechCancellation = speech; museSpeakingScope = scope;
                    try {
                        await client.CompanionSpeechReceiptAsync(cfg.CharacterId, next.Activity.ActivityId,
                            next.Report.OpId, "started", claim.ClaimToken, paired, speech.Token);
                        // Once started, never automatically replay on a crash or synthesis failure.
                        museSeen.Add("speech:" + next.Report.OpId); SaveMuseFile(directory, "seen.json", museSeen);
                        var mode = YuiMuseRequest.TryRead(next.Activity.Request, out var p) ? (string)p["mode"] : "talk";
                        var response = MuseResponse(next.Report, mode);
                        avatarController?.ApplyResponse(response); chatdollKitController?.ApplyResponse(response);
                        await SpeakResponseAsync(response, next.Report.OpId, speech.Token);
                        await client.CompanionSpeechReceiptAsync(cfg.CharacterId, next.Activity.ActivityId,
                            next.Report.OpId, "completed", claim.ClaimToken, paired, speech.Token);
                    } finally { museSpeechCancellation = null; museSpeakingScope = null; }
                }
            } catch (OperationCanceledException) { }
            catch (Exception ex) {
                Debug.LogWarning("Muse receive: " + ex.GetType().Name);
                if (MuseScope == scope && MuseEnabled && !isSending && YuiChatRequestModes.IsWork(chatInteractionMode))
                    SetStatus(YuiSimpleDialog.L("Museの受信を確認できません。接続設定を確認してください。", "Unable to check Muse updates. Check connection settings."));
                museNextPoll = Time.realtimeSinceStartup + 10;
            } finally { museRefreshing = false; }
        }

        private async Task SpeakMuseReceiptAsync((string Scope, string Id, string Text) receipt)
        {
            if (receipt.Scope != MuseScope) return;
            using var speech = CancellationTokenSource.CreateLinkedTokenSource(cancellationTokenSource.Token);
            museSpeechCancellation = speech;
            museSpeakingScope = receipt.Scope;
            try {
                await SpeakResponseAsync(new ChatResponse { Text = receipt.Text, SpokenText = receipt.Text,
                    ShouldTts = true, VoiceStyle = "normal" }, receipt.Id, speech.Token);
            } catch (OperationCanceledException) { }
            catch (Exception ex) { Debug.LogWarning("Muse receipt speech: " + ex.GetType().Name); }
            finally { museSpeechCancellation = null; museSpeakingScope = null; }
        }

        private static ChatResponse MuseResponse(YuiCompanionActivityReport report, string mode)
        {
            var normalized = YuiLocalAiResponseNormalizer.NormalizeChat(new YuiLocalAiChatResponse {
                Text = report.Text, ShouldTts = true, VoiceStyle = "normal"
            }, mode == "work");
            return new ChatResponse { Text = normalized.Text, SpokenText = string.IsNullOrWhiteSpace(report.SpokenText)
                ? normalized.Text : YuiLocalAiResponseNormalizer.CleanSpokenText(report.SpokenText),
                Face = normalized.Face, Animation = normalized.Animation, VoiceStyle = normalized.VoiceStyle, ShouldTts = true };
        }
    }
}
