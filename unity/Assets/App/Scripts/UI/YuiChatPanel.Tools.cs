using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using YuiPhysicalAI.Api;
using YuiPhysicalAI.Core;
using YuiPhysicalAI.LocalAI;
using YuiPhysicalAI.Platform;
using static YuiPhysicalAI.UI.YuiSimpleDialog;

namespace YuiPhysicalAI.UI
{
    public sealed partial class YuiChatPanel
    {
        private YuiOpenAiDocument pendingDocument;
        // One immutable input and one result, only in the current normal conversation.
        // No file path, bytes or download credentials go to history or device sync.
        private YuiOpenAiDocument lastToolDocument;
        private YuiOpenAiResult lastToolOutput;
        private int toolScope;

        private void ForgetToolSession()
        {
            toolScope++;
            ClearLookupSession();
            lastToolDocument = null;
            lastToolOutput = null;
        }

        private void RememberToolTurn(YuiOpenAiResult turn)
        {
            if (secretMode || !IsDirectOpenAiConversationMode()) return;
            if (pendingDocument != null) lastToolDocument = pendingDocument;
            if (turn.Png != null || turn.Files.Length != 0)
                lastToolOutput = new YuiOpenAiResult { Png = turn.Png, Files = turn.Files };
        }

        private static string BriefFileName(string name) =>
            name.Length <= 22 ? name : name.Substring(0, 12) + "…" + name.Substring(name.Length - 8);

        private void ClearToolAttachment()
        {
            pendingDocument = null;
            pendingVisionImageAttachment.MarkConsumedAfterSuccessfulChat();
            latestVision = null;
            composerUiState = -1;
            UpdateComposerState();
        }

        // Commands stay visible in the composer. Opening the menu never starts a paid tool.
        private void OpenChatTools()
        {
            if (isSending || isRecording || WorkActionDialogOpen) return;
            bool sharedSearch = SupportsSharedSearch;
            var sheet = OpenWorkDialog(L("添付とツール", "Attachments & tools"), sharedSearch
                ? L("外部検索の設定で検索先を選べます。", "Choose a search provider in Search settings.")
                : L("OpenAIのツールは従量課金です。乗換・天気・日時の専用検索は無料です。", "OpenAI tools are metered. Dedicated rail, weather and clock lookups are free."));
            void Option(string label, Action action) => sheet.AddButton(label, () => { sheet.Close(); action(); });
            Option(L("画像を選ぶ", "Choose image"), () => ImportImageAndAnalyze());
            if (!Application.isMobilePlatform) Option(L("カメラを使う", "Use camera"), () => CaptureScreenAndAnalyze());
#if UNITY_STANDALONE_OSX || UNITY_STANDALONE_WIN || UNITY_EDITOR_OSX || UNITY_EDITOR_WIN
            if (!sharedSearch) Option(L("資料を選ぶ · Office / PDF / CSV ほか", "Choose Office, PDF, CSV or text"), () => _ = PickDocumentAsync());
#endif
            Option(L("Web検索", "Web search"), () => InsertToolCommand("/search"));
            Option(L("検索先と確認", "Search providers"), OpenDailySources);
            if (sharedSearch) Option(L("外部検索の設定", "Search settings"), OpenLocalSearchSettings);
            else
            {
                Option(L("画像を生成・編集", "Generate or edit an image"), () => InsertToolCommand("/image"));
                Option(L("分析・ファイル作成", "Analyze or create files"), () => InsertToolCommand("/analyze"));
                int scope = toolScope;
                bool Current() => scope == toolScope && IsDirectOpenAiConversationMode() && !secretMode && !isSending;
                if (Current() && lastToolDocument != null && pendingDocument == null && !pendingVisionImageAttachment.HasImage)
                    Option(L("前の資料をもう一度添付", "Reattach last document"), () => {
                        if (!Current()) return;
                        pendingDocument = lastToolDocument;
                        latestVision = null;
                        UpdateComposerState();
                        FocusDesktopComposer();
                    });
                if (Current() && lastToolOutput != null)
                    Option(L("前の結果を開く", "Reopen last result"), () => {
                        if (Current() && lastToolOutput != null) ShowToolOutput(lastToolOutput);
                    });
            }
            sheet.FitToContent(750);
        }

        private void InsertToolCommand(string command)
        {
            if (inputField == null) return;
            var draft = inputField.text;
            if (!YuiWebSearchPolicy.TryGetSearchQuery(draft, out var body))
                YuiDirectOpenAiClient.ActionFor(draft, out body);
            string next = command + " " + body;
            if (inputField.characterLimit > 0 && next.Length > inputField.characterLimit)
            {
                AppendLog("System", L("下書きが長いため、短くしてから選んでください。","Shorten the draft before adding a command."));
                return;
            }
            inputField.text = next;
            FocusDesktopComposer();
            inputField.caretPosition = next.Length;
        }

        private async Task PickDocumentAsync()
        {
            int scope = toolScope;
            try
            {
                using var picked = await YuiFilePicker.OpenDocumentFileAsync();
                if (!this || isSending || !IsDirectOpenAiConversationMode() || scope != toolScope) return;
                FocusDesktopComposer();
                if (!picked.Opened || string.IsNullOrEmpty(picked.Path))
                {
                    if (!string.IsNullOrEmpty(picked.UserMessage)) { ClearToolAttachment(); AppendLog("System", picked.UserMessage); }
                    return;
                }
                ClearToolAttachment();
                pendingDocument = YuiOpenAiDocument.Load(picked.Path);
                UpdateComposerState();
            }
            catch (Exception)
            {
                if (!this || scope != toolScope || isSending) return;
                ClearToolAttachment();
                AppendLog("System", L("資料を開けません。PDF・DOCX・XLSX・PPTXは8 MiBまで。マクロ・外部リンク・暗号化のない資料を選んでください。UTF-8のテキスト・CSVは256 KiB・64,000文字までです。",
                    "Choose PDF, DOCX, XLSX or PPTX up to 8 MiB without macros, external links or encryption, or UTF-8 text/CSV up to 256 KiB and 64,000 characters."));
            }
        }

        private async Task<YuiOpenAiResult> SendTurnAsync(ChatRequest request, YuiAiEndpoint endpoint, CancellationToken token)
        {
            if (request.DedicatedLookup != null)
                return new YuiOpenAiResult { Answer = await SendDailyOrChatAsync(request, endpoint, token) };
            var action = YuiDirectOpenAiClient.ActionFor(request.Message, out var prompt);
            var doc = pendingDocument;
            var original = request.Message;
            if (action == YuiOpenAiAction.Chat && endpoint == YuiAiEndpoint.DirectOpenAi && IsDirectOpenAiConversationMode())
                action = YuiToolIntent.Suggest(original, doc?.FileName, pendingVisionImageAttachment.HasImage);
            if (doc == null && action == YuiOpenAiAction.Chat)
            {
                var answer = await SendDailyOrChatAsync(request, endpoint, token);
                return new YuiOpenAiResult { Answer = answer };
            }

            ClearDailyContext();
            if (endpoint != YuiAiEndpoint.DirectOpenAi || !IsDirectOpenAiConversationMode())
                throw new InvalidOperationException(L("資料・画像生成・データ分析にはOpenAI直接接続を選んでください。",
                    "Select OpenAI Direct for documents, image generation or data analysis."));
            if (prompt.Length == 0) throw new InvalidOperationException(L("依頼内容を入力してください。","Enter a request."));
            if (action == YuiOpenAiAction.Image && doc != null)
                throw new InvalidOperationException(L("画像生成の前に資料を外してください。","Remove the document before creating an image."));
            string title = action == YuiOpenAiAction.Image ? L("画像を生成・編集","Generate or edit image")
                : action == YuiOpenAiAction.Analyze ? L("分析・ファイル作成","Analyze or create files") : L("資料を送信","Send document");
            string detail = doc != null ? doc.FileName + "\n\n" : "";
            detail += L("入力内容と添付をOpenAIに送信します。従量料金がかかります。", "Send input and attachments to OpenAI. API charges apply.");
            if (doc != null && YuiPickedFilePolicy.IsOfficeDocument(doc.FileName))
                detail += L("\n非表示のシートやコメントも送信されます。", "\nThe whole file, including hidden sheets and comments, is sent.");
            if (action == YuiOpenAiAction.Analyze)
                detail += L("\n一時環境を使います。結果画面でファイルを保存してください。","\nUses a temporary container. Save files from the result screen.");
            if (YuiWebSearchPolicy.TryGetSearchQuery(request.Message, out _))
                detail += L("\n資料の情報が検索語に含まれる可能性があります。","\nFile details may be used as search terms.");
            int scope = toolScope;
            await ConfirmToolAsync(title, detail, token);
            token.ThrowIfCancellationRequested();
            if (scope != toolScope || !IsDirectOpenAiConversationMode() || pendingDocument != doc || secretMode != request.Secret)
                throw new OperationCanceledException();
            // Promote a suggestion to a command only after this turn was confirmed.
            // The user's text stays unchanged in history, retry and character memory.
            try
            {
                if (action == YuiOpenAiAction.Image) request.Message = "/image " + prompt;
                if (action == YuiOpenAiAction.Analyze) request.Message = "/analyze " + prompt;
                return await SendWithPermissionAsync(YuiExternalDataConsent.OpenAiDestination, true,
                    () => DirectOpenAiClient().SendExtrasAsync(request, doc, token), token);
            }
            finally { request.Message = original; }
        }

        private async Task ConfirmToolAsync(string title, string detail, CancellationToken token)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sheet = OpenWorkDialog(title, detail);
            sheet.Body.supportRichText = false;
            sheet.gameObject.AddComponent<YuiConsentDialogLifetime>().Completion = completion;
            sheet.AddFooterButton(L("OpenAI に送信","Send to OpenAI"), () => completion.TrySetResult(true), true);
            sheet.FitToContent(520);
            using var cancel = token.Register(() => completion.TrySetCanceled());
            try { await completion.Task; }
            finally { if (sheet) sheet.Close(); }
        }

        private static string ToolOutputFolder()
        {
            var documents = Application.isMobilePlatform ? "" : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return Path.Combine(string.IsNullOrEmpty(documents) ? Application.persistentDataPath : documents, "Yui Exports");
        }

        private void ShowToolOutput(YuiOpenAiResult turn)
        {
            var image = turn.Png;
            var sheet = OpenWorkDialog(image != null ? L("画像ができました","Image ready") : L("分析ファイル","Analysis files"),
                (image == null ? L("期限内に保存してください。\n","Temporary files. Save them now.\n") : "") +
                L("保存先  ","Save to  ") + ToolOutputFolder());
            sheet.Body.supportRichText = false;
            if (image != null)
            {
                var block = new GameObject("GeneratedImage", typeof(RectTransform), typeof(LayoutElement), typeof(YuiOwnedPreviewTexture));
                block.transform.SetParent(sheet.Body.transform.parent, false);
                block.transform.SetSiblingIndex(sheet.Body.transform.GetSiblingIndex() + 1);
                block.GetComponent<LayoutElement>().preferredHeight = 270;
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                block.GetComponent<YuiOwnedPreviewTexture>().Texture = tex;
                if (tex.LoadImage(image, true))
                {
                    var preview = new GameObject("Preview", typeof(RectTransform), typeof(RawImage), typeof(AspectRatioFitter));
                    preview.transform.SetParent(block.transform, false);
                    var aspect = preview.GetComponent<AspectRatioFitter>();
                    aspect.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
                    aspect.aspectRatio = (float)tex.width / tex.height;
                    preview.GetComponent<RawImage>().texture = tex;
                    preview.GetComponent<RawImage>().raycastTarget = false;
                }
                else
                {
                    block.SetActive(false);
                    sheet.Heading.text = L("画像を開けません","Unable to open image");
                    sheet.Body.text = L("取得した画像を表示できませんでした。","The returned image could not be decoded.");
                    sheet.FitToContent(360);
                    return;
                }
                sheet.AddButton(L("画像を保存","Save image"), () => {
                    try
                    {
                        string folder = Directory.CreateDirectory(ToolOutputFolder()).FullName;
                        string path = Path.Combine(folder, "Yui-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" +
                            Guid.NewGuid().ToString("N").Substring(0, 6) + ".png");
                        using (var f = File.Open(path, FileMode.CreateNew, FileAccess.Write)) f.Write(image, 0, image.Length);
                        sheet.Body.text = L("保存しました\n","Saved\n") + path;
                    }
                    catch (Exception) { sheet.Body.text = L("画像を保存できません。保存先を確認してください。","Could not save. Check the destination."); }
                });
                if (pendingDocument == null && !pendingVisionImageAttachment.HasImage)
                sheet.AddButton(L("この画像を編集","Edit this image"), () => {
                    if (!IsDirectOpenAiConversationMode()) return;
                    sheet.Close();
                    pendingDocument = null;
                    latestVision = null;
                    pendingVisionImageAttachment.SetImageDataUrl("data:image/png;base64," + Convert.ToBase64String(image));
                    UpdateComposerState();
                    InsertToolCommand("/image");
                });
            }
            foreach (var file in turn.Files)
            {
                Button save = null;
                save = sheet.AddButton(L("保存  ", "Save  ") + BriefFileName(file.FileName),
                    () => _ = SaveToolOutputAsync(sheet, save, file));
                save.GetComponentInChildren<Text>().supportRichText = false;
            }
            sheet.FitToContent(690);
        }

        private async Task SaveToolOutputAsync(YuiSimpleDialog sheet, Button save, YuiOpenAiArtifact file)
        {
            save.interactable = false;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationTokenSource.Token, sheet.destroyCancellationToken);
                var token = cts.Token;
                var bytes = await SendWithPermissionAsync(YuiExternalDataConsent.OpenAiDestination, true,
                    () => DirectOpenAiClient().DownloadAsync(file, token), token);
                token.ThrowIfCancellationRequested();
                if (sheet && sheet.isActiveAndEnabled) sheet.Body.text = L("保存しました\n","Saved\n") + file.Save(ToolOutputFolder(), bytes);
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (sheet) sheet.Body.text = L("保存できません。期限切れ、サイズ上限（16 MiB）、接続を確認してください。",
                    "Unable to save. Check expiry, size (16 MiB limit) and connectivity.");
            }
            finally { if (save) save.interactable = true; }
        }
    }
}
