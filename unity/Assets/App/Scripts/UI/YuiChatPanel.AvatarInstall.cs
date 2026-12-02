using System;
using System.Threading.Tasks;
using YuiPhysicalAI.Avatar;
using YuiPhysicalAI.Core;

namespace YuiPhysicalAI.UI
{
    public sealed partial class YuiChatPanel
    {
        private async Task ImportStartupAvatarAsync()
        {
#if UNITY_STANDALONE && !UNITY_EDITOR
            try
            {
                var path = YuiAvatarInstallRequest.Parse(Environment.GetCommandLineArgs());
                if (path == null) return;
                runtimeVrmImporter = runtimeVrmImporter ?? GetComponent<YuiRuntimeVrmImporter>()
                    ?? YuiSceneObjectFinder.FindFirst<YuiRuntimeVrmImporter>();
                if (runtimeVrmImporter == null) throw new InvalidOperationException("Custom avatar importer is not configured.");
                UnityEngine.Debug.Log("Yui avatar install: request received.");
                // Let a previously selected avatar finish restoring first.
                for (var i = 0; runtimeVrmImporter != null && runtimeVrmImporter.IsImporting && i < 300; i++)
                    await Task.Delay(100, cancellationTokenSource.Token);
                if (!CanChangeCharacter()) return;
                var entries = new YuiAvatarLibraryStore(YuiAvatarLibrary.DirectoryPath).Read();
                var characterId = await Task.Run(() => YuiAvatarInstallRequest.FindExistingCharacter(path, entries, cancellationTokenSource.Token), cancellationTokenSource.Token);
                if (!CanChangeCharacter()) return;
                if (!await runtimeVrmImporter.ImportFromPathAsync(path, true, YuiAvatarSlots.CustomVrm1, characterId))
                {
                    if (!runtimeVrmImporter.LastImportCanceled)
                        ShowAvatarError(runtimeVrmImporter.LastImportMessage, ShowAvatarLibrary);
                    return;
                }
                await SetAvatarSlotAsync(YuiAvatarSlots.CustomVrm1);
                RefreshCharacterSettings();
                UnityEngine.Debug.Log("Yui avatar install: completed.");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (this != null && isActiveAndEnabled) ShowAvatarError(ex.Message, ShowAvatarLibrary); }
#endif
        }
    }
}
