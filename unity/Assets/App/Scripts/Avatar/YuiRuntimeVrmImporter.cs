using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UniGLTF;
using UniVRM10;
using UnityEngine;
using YuiPhysicalAI.Core;
using YuiPhysicalAI.Platform;

namespace YuiPhysicalAI.Avatar
{
    public sealed partial class YuiRuntimeVrmImporter : MonoBehaviour
    {
        // Personal bundle defaults are absent from the public source tree.
        static partial void ApplyOutfitDefaults(GameObject root, string libraryFile);

        private const string CustomVrmPathKey = YuiPrefsKeys.CustomVrmPath;
        private const string CustomVrmTransformKeyPrefix = "Yui.Settings.CustomVrmTransform.v4.";
        private const string CustomAvatarName = "Yui Custom Avatar";
        private const float TargetAvatarHeightMeters = 1.58f;
        private const float RuntimeVrmFacingYawDegrees = 180f;

        [SerializeField] private YuiAvatarSwitcher avatarSwitcher;
        [SerializeField] private Transform avatarParent;
        [SerializeField] private bool loadSavedCustomVrmOnStart = true;

        public string LastCustomVrmPath { get; private set; }
        public string LastImportMessage { get; private set; }
        public bool IsImporting { get; private set; }
        public bool LastImportCanceled { get; private set; }
        private CancellationTokenSource importCancellation;
        public void CancelImport() { importCancellation?.Cancel(); }
        private void OnDestroy() { importCancellation?.Cancel(); }
        public bool HasRestorableSavedCustomVrm
        {
            get
            {
                EnsureLastCustomVrmPathLoaded();
                return loadSavedCustomVrmOnStart
                    && TryGetSavedCustomVrmPath(out var path)
                    && File.Exists(path);
            }
        }

        private void Awake()
        {
            if (avatarSwitcher == null)
            {
                avatarSwitcher = GetComponent<YuiAvatarSwitcher>() ?? YuiSceneObjectFinder.FindFirst<YuiAvatarSwitcher>();
            }

            LastCustomVrmPath = GetCustomVrmPath(YuiAvatarSlots.CustomVrm1);
        }

        private void EnsureLastCustomVrmPathLoaded()
        {
            if (string.IsNullOrWhiteSpace(LastCustomVrmPath))
            {
                LastCustomVrmPath = GetCustomVrmPath(YuiAvatarSlots.CustomVrm1);
            }
        }

        private async void Start()
        {
            if (!HasRestorableSavedCustomVrm)
            {
                return;
            }

            var slot = GetSavedAvatarSlot();
            var path = GetCustomVrmPath(slot);
            var characterId = GetCharacterId(slot);
            await ImportFromPathAsync(path, true, slot, characterId.StartsWith("builtin:", StringComparison.Ordinal) ? null : characterId);
        }

        public async Task<bool> ImportFromFilePickerAsync(string slot = null, string replaceCharacterId = null)
        {
            LastImportCanceled = false;
            LogImport("Opening avatar file picker.");
            using var result = await YuiFilePicker.OpenAvatarFileAsync();
            LogImport($"File picker result: opened={result.Opened} path={result.Path} message={result.UserMessage}");
            if (!result.Opened)
            {
                LastImportCanceled = string.IsNullOrWhiteSpace(result.UserMessage);
                LastImportMessage = !string.IsNullOrWhiteSpace(result.UserMessage)
                    ? result.UserMessage
                    : "Avatar selection was canceled.";
                if (!string.IsNullOrWhiteSpace(result.UserMessage))
                {
                    Debug.LogWarning($"Yui custom VRM import: {result.UserMessage}");
                }

                return false;
            }

            return await ImportFromPathAsync(result.Path, true, slot, replaceCharacterId);
        }

        public async Task<bool> ImportFromPathAsync(string path, bool activateOnSuccess = true, string slot = null, string replaceCharacterId = null)
        {
            slot = YuiAvatarSlots.IsCustomVrm(slot) ? YuiAvatarSlots.Normalize(slot) : YuiAvatarSlots.CustomVrm1;
            if (IsImporting)
            {
                LastImportMessage = "Another avatar import is already running.";
                Debug.LogWarning("Yui custom avatar import: import is already running.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                LastImportMessage = "The selected avatar file was not found.";
                Debug.LogWarning($"Yui custom avatar import: file not found: {path}");
                LogImport($"File not found: {path}");
                return false;
            }

            var extension = Path.GetExtension(path);
            var isVrm = string.Equals(extension, ".vrm", StringComparison.OrdinalIgnoreCase);
            var isAvatarPackage = string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase);
            if (!isVrm && !isAvatarPackage)
            {
                LastImportMessage = "Please choose a .vrm file or Unity avatar package .zip.";
                Debug.LogWarning($"Yui custom VRM import: unsupported file extension: {path}");
                LogImport($"Unsupported extension: {path}");
                return false;
            }

            IsImporting = true;
            var loading = UI.YuiActivityBanner.Create(UI.YuiSimpleDialog.L("アバターを読み込み中…", "Loading avatar…"), true);
            LastImportMessage = string.Empty;
            GameObject root = null;
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            importCancellation = cancellation;
            var committed = false;
            var previousEntry = YuiAvatarLibrary.Read().Find(entry => entry.id == replaceCharacterId);
            YuiAvatarLibrary.Entry libraryEntry = null;
            try
            {
                await Task.Delay(20, cancellation.Token);
                LogImport($"Begin loading avatar: {path} size={new FileInfo(path).Length} bytes");
                if (isAvatarPackage)
                {
                    var package = await YuiAvatarPackageLoader.LoadAsync(path, ResolveAvatarParent(), cancellation.Token);
                    root = package.Root;
                    if (root == null)
                    {
                        LastImportMessage = "Avatar package returned no avatar instance.";
                        return false;
                    }
                }
                else
                {
                    LogImport("Runtime material shaders: " + YuiVrmMaterialDescriptorGenerator.Availability());
                    var instance = await YuiNativeVrmLoader.LoadPathAsync(
                        path,
                        canLoadVrm0X: true,
                        controlRigGenerationOption: ControlRigGenerationOption.None,
                        showMeshes: false,
                        immediate: false,
                        materialGenerator: new YuiVrmMaterialDescriptorGenerator(),
                        vrmMetaInformationCallback: (thumbnail, vrm10Meta, vrm0Meta) =>
                        {
                            var title = vrm10Meta != null ? vrm10Meta.Name : vrm0Meta?.title;
                            LogImport($"VRM metadata loaded: title={title} vrm10={vrm10Meta != null} vrm0={vrm0Meta != null}");
                        },
                        ct: cancellation.Token);
                    if (instance == null)
                    {
                        LastImportMessage = "UniVRM returned no avatar instance.";
                        Debug.LogWarning("Yui custom VRM import: UniVRM returned no instance.");
                        LogImport("UniVRM returned no instance.");
                        return false;
                    }
                    root = instance.gameObject;
                }

                cancellation.Token.ThrowIfCancellationRequested();
                root.SetActive(false);
                YuiAvatarExpressionDriver.BindTo(root);
                root.name = CustomAvatarName;
                var parent = ResolveAvatarParent();
                root.transform.SetParent(parent, false);
                root.transform.localPosition = Vector3.zero;
                // Both VRM and Bridge humanoids use the source avatar's +Z front.
                // Yui's stage camera is on -Z; saved user transforms still take precedence below.
                root.transform.localRotation = Quaternion.Euler(0f, RuntimeVrmFacingYawDegrees, 0f);
                root.transform.localScale = Vector3.one;
                ApplySavedOrAutoTransform(root, path);

                var runtimeGltf = root.GetComponent<RuntimeGltfInstance>();
                if (runtimeGltf != null)
                {
                    runtimeGltf.ShowMeshes();
                }

                libraryEntry = await YuiAvatarLibrary.RegisterAsync(path, replaceCharacterId, cancellation.Token);
                path = YuiAvatarLibrary.Resolve(libraryEntry);
                ApplyOutfitDefaults(root, libraryEntry.file);
                SaveTransform(path, root.transform);

                // Keep the current avatar visible during preparation. The new one
                // can animate/simulate, but cannot render until the switch commits.
                if (activateOnSuccess)
                {
                    var presentation = YuiAvatarSwitcher.PrepareCustomAvatarForDisplay(root);
                    while (!presentation.IsReady)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        await YuiNativeVrmLoader.NextFrameAsync();
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                }

                if (avatarSwitcher == null)
                {
                    avatarSwitcher = GetComponent<YuiAvatarSwitcher>() ?? YuiSceneObjectFinder.FindFirst<YuiAvatarSwitcher>();
                }

                if (avatarSwitcher != null)
                {
                    avatarSwitcher.SetCustomAvatar(root, slot, activateOnSuccess);
                    LogImport($"Custom avatar assigned. activeSlot={avatarSwitcher.ActiveSlot} activeAvatar={avatarSwitcher.ActiveAvatar?.name}");
                }
                else
                {
                    if (root.GetComponent<YuiCustomVrmIdlePose>() == null) root.AddComponent<YuiCustomVrmIdlePose>();
                    if (root.GetComponent<YuiAvatarPresentation>() == null) root.AddComponent<YuiAvatarPresentation>();
                    root.SetActive(true);
                    root.GetComponent<YuiSecondaryMotionRig>()?.Initialize();
                    if (root.GetComponent<YuiAvatarAmbientMotion>() == null) root.AddComponent<YuiAvatarAmbientMotion>();
                    root.GetComponent<YuiAvatarPresentation>()?.ReleaseForDisplay();
                    LogImport("Avatar switcher not found; custom avatar root activated directly.");
                }

                committed = true;
                PlayerPrefs.SetString("Yui.CharacterId." + slot, libraryEntry.id);
                LastCustomVrmPath = path;
                PlayerPrefs.SetString(CustomVrmPathPrefsKey(slot), path);
                if (slot == YuiAvatarSlots.CustomVrm1)
                {
                    PlayerPrefs.SetString(CustomVrmPathKey, path);
                }
                PlayerPrefs.Save();

                // The first animation pose is applied later in the frame. Capturing
                // immediately after activation stores the imported T-pose instead.
                if (activateOnSuccess) StartCoroutine(CaptureSettledThumbnail(libraryEntry, root));
                Debug.Log($"Yui custom avatar import: loaded {Path.GetFileName(path)}");
                LastImportMessage = $"読み込み完了: {libraryEntry.name}";
                LogImport(LastImportMessage);
                return true;
            }
            catch (OperationCanceledException)
            {
                if (root != null && !committed) { root.GetComponent<YuiAvatarBundleLease>()?.ReleaseOwner(); Destroy(root); }
                LastImportMessage = "アバター読込を中止しました。現在のアバターは保持されます。";
                return false;
            }
            catch (Exception ex)
            {
                if (root != null && !committed)
                {
                    root.GetComponent<YuiAvatarBundleLease>()?.ReleaseOwner();
                    Destroy(root);
                }

                if (committed) { LastImportMessage = "アバターは表示されましたが、保存に失敗しました: " + ex.Message; return true; }
                LastImportMessage = ex is UniGLTF.GlbParseException
                    ? "This file is not a valid VRM. Extract the downloaded ZIP and choose the .vrm file inside."
                    : $"Custom avatar import failed: {ex.Message}";
                Debug.LogError($"Yui custom avatar import failed: {ex.Message}");
                LogImport($"{LastImportMessage}\n{ex}");
                return false;
            }
            finally
            {
                if (!committed && libraryEntry != null)
                {
                    try {
                        var store = new YuiAvatarLibraryStore(YuiAvatarLibrary.DirectoryPath);
                        if (previousEntry != null) store.RestoreAppearance(previousEntry, libraryEntry.file);
                        else store.Remove(libraryEntry.id);
                    }
                    catch (Exception ex) { Debug.LogWarning("Avatar appearance index rollback: " + ex.Message); }
                }
                importCancellation = null;
                IsImporting = false;
                if (loading != null) loading.Close();
                if (!committed && avatarSwitcher != null && avatarSwitcher.ActiveAvatar == null)
                    avatarSwitcher.SetAvatarSlot(YuiBuildProfile.DefaultAvatarSlot);
            }
        }

        private System.Collections.IEnumerator CaptureSettledThumbnail(YuiAvatarLibrary.Entry entry, GameObject root)
        {
            var presentation = root != null ? root.GetComponent<YuiAvatarPresentation>() : null;
            do { yield return new WaitForEndOfFrame(); }
            while (root != null && root.activeInHierarchy && presentation != null && !presentation.IsReady);
            if (root == null || !root.activeInHierarchy) yield break;
            if (avatarSwitcher != null && avatarSwitcher.ActiveAvatar != root) yield break;
            YuiAvatarLibrary.CaptureThumbnail(entry);
        }

        public string GetCharacterId(string slot)
        {
            var path = GetCustomVrmPath(slot);
            var id = PlayerPrefs.GetString("Yui.CharacterId." + slot, "");
            foreach (var entry in YuiAvatarLibrary.Read())
                if (entry.id == id) return entry.id;
            foreach (var entry in YuiAvatarLibrary.Read())
                if (YuiAvatarLibrary.Resolve(entry) == path) return entry.id;
            return "builtin:" + slot;
        }

        public string GetCustomVrmPath(string slot)
        {
            return ReadSavedCustomVrmPath(slot);
        }

        private static string ReadSavedCustomVrmPath(string slot)
        {
            slot = YuiAvatarSlots.IsCustomVrm(slot) ? YuiAvatarSlots.Normalize(slot) : YuiAvatarSlots.CustomVrm1;
            var path = PlayerPrefs.GetString(CustomVrmPathPrefsKey(slot), string.Empty);
            if (slot == YuiAvatarSlots.CustomVrm1 && string.IsNullOrWhiteSpace(path))
            {
                path = PlayerPrefs.GetString(CustomVrmPathKey, string.Empty);
            }

            try {
                var resolved = new YuiAvatarLibraryStore(YuiAvatarLibrary.DirectoryPath).ResolveSavedPath(
                    path, PlayerPrefs.GetString("Yui.CharacterId." + slot, ""));
                if (resolved != path) {
                    var oldKey = TransformPrefsKey(path);
                    var newKey = TransformPrefsKey(resolved);
                    foreach (var suffix in new[] { ".OffsetX", ".OffsetY", ".OffsetZ", ".RotationX", ".RotationY", ".RotationZ", ".ScaleX", ".ScaleY", ".ScaleZ" })
                        if (PlayerPrefs.HasKey(oldKey + suffix) && !PlayerPrefs.HasKey(newKey + suffix))
                            PlayerPrefs.SetFloat(newKey + suffix, PlayerPrefs.GetFloat(oldKey + suffix));
                    PlayerPrefs.Save();
                }
                return resolved;
            } catch (Exception ex) {
                Debug.LogWarning("Saved avatar path: " + ex.Message);
                return path;
            }
        }

        public void ClearCustomVrmSlot(string slot)
        {
            slot = YuiAvatarSlots.IsCustomVrm(slot) ? YuiAvatarSlots.Normalize(slot) : YuiAvatarSlots.CustomVrm1;
            var previousPath = GetCustomVrmPath(slot);
            PlayerPrefs.DeleteKey(CustomVrmPathPrefsKey(slot));
            PlayerPrefs.DeleteKey($"{YuiPrefsKeys.CustomVrmNamePrefix}.{YuiAvatarSlots.CustomVrmIndex(slot)}");
            if (slot == YuiAvatarSlots.CustomVrm1)
            {
                PlayerPrefs.DeleteKey(CustomVrmPathKey);
            }

            PlayerPrefs.Save();

            if (avatarSwitcher == null)
            {
                avatarSwitcher = GetComponent<YuiAvatarSwitcher>() ?? YuiSceneObjectFinder.FindFirst<YuiAvatarSwitcher>();
            }

            if (avatarSwitcher != null && string.Equals(avatarSwitcher.ActiveSlot, slot, StringComparison.OrdinalIgnoreCase))
            {
                avatarSwitcher.ClearCustomAvatar();
            }

            if (string.Equals(LastCustomVrmPath, previousPath, StringComparison.OrdinalIgnoreCase))
            {
                LastCustomVrmPath = string.Empty;
            }
        }

        private static bool TryGetSavedCustomVrmPath(out string path)
        {
            var slot = GetSavedAvatarSlot();
            path = string.Empty;
            if (!YuiAvatarSlots.IsCustomVrm(slot))
            {
                return false;
            }

            path = ReadSavedCustomVrmPath(slot);
            return !string.IsNullOrWhiteSpace(path);
        }

        private static string GetSavedAvatarSlot()
        {
            return YuiAvatarSlots.Normalize(YuiAvatarSelectionPrefs.Read(YuiBuildProfile.DefaultAvatarSlot));
        }

        private static string CustomVrmPathPrefsKey(string slot)
        {
            var index = YuiAvatarSlots.CustomVrmIndex(slot);
            return $"{YuiPrefsKeys.CustomVrmPathPrefix}.{index}";
        }

        private Transform ResolveAvatarParent()
        {
            if (avatarParent != null)
            {
                return avatarParent;
            }

            if (avatarSwitcher == null)
            {
                avatarSwitcher = GetComponent<YuiAvatarSwitcher>() ?? YuiSceneObjectFinder.FindFirst<YuiAvatarSwitcher>();
            }

            avatarParent = avatarSwitcher != null ? avatarSwitcher.PreferredAvatarParent : null;
            if (avatarParent != null)
            {
                return avatarParent;
            }

            var container = new GameObject("Yui Runtime Avatars");
            avatarParent = container.transform;
            return avatarParent;
        }

        public void SaveCurrentCustomAvatarTransform()
        {
            if (avatarSwitcher == null || avatarSwitcher.CustomAvatar == null || string.IsNullOrWhiteSpace(LastCustomVrmPath))
            {
                return;
            }

            SaveTransform(LastCustomVrmPath, avatarSwitcher.CustomAvatar.transform);
        }

        private static void ApplySavedOrAutoTransform(GameObject root, string path)
        {
            if (root == null)
            {
                return;
            }

            if (TryLoadTransform(path, out var localPosition, out var localRotation, out var localScale))
            {
                root.transform.localPosition = localPosition;
                root.transform.localRotation = localRotation;
                root.transform.localScale = localScale;
                return;
            }

            NormalizeAvatarTransform(root);
            SaveTransform(path, root.transform);
        }

        private static void NormalizeAvatarTransform(GameObject root)
        {
            if (root == null)
            {
                return;
            }

            var bounds = CalculateRendererBounds(root);
            if (!bounds.HasValue || bounds.Value.size.y <= 0.001f)
            {
                return;
            }

            var height = bounds.Value.size.y;
            var scale = Mathf.Clamp(TargetAvatarHeightMeters / height, 0.01f, 100f);
            root.transform.localScale *= scale;

            bounds = CalculateRendererBounds(root);
            if (!bounds.HasValue)
            {
                return;
            }

            var center = bounds.Value.center;
            var min = bounds.Value.min;
            root.transform.position += new Vector3(-center.x, -min.y, -center.z);
        }

        private static bool TryLoadTransform(
            string path,
            out Vector3 localPosition,
            out Quaternion localRotation,
            out Vector3 localScale)
        {
            var key = TransformPrefsKey(path);
            localPosition = Vector3.zero;
            localRotation = Quaternion.Euler(0f, RuntimeVrmFacingYawDegrees, 0f);
            localScale = Vector3.one;
            if (!PlayerPrefs.HasKey(key + ".ScaleX"))
            {
                return false;
            }

            localPosition = new Vector3(
                PlayerPrefs.GetFloat(key + ".OffsetX", 0f),
                PlayerPrefs.GetFloat(key + ".OffsetY", 0f),
                PlayerPrefs.GetFloat(key + ".OffsetZ", 0f));
            localRotation = Quaternion.Euler(
                PlayerPrefs.GetFloat(key + ".RotationX", 0f),
                PlayerPrefs.GetFloat(key + ".RotationY", RuntimeVrmFacingYawDegrees),
                PlayerPrefs.GetFloat(key + ".RotationZ", 0f));
            localScale = new Vector3(
                PlayerPrefs.GetFloat(key + ".ScaleX", 1f),
                PlayerPrefs.GetFloat(key + ".ScaleY", 1f),
                PlayerPrefs.GetFloat(key + ".ScaleZ", 1f));
            return IsSaneSavedTransform(localPosition, localScale);
        }

        private static bool IsSaneSavedTransform(Vector3 localPosition, Vector3 localScale)
        {
            if (!IsFinite(localPosition.x) || !IsFinite(localPosition.y) || !IsFinite(localPosition.z)
                || !IsFinite(localScale.x) || !IsFinite(localScale.y) || !IsFinite(localScale.z))
            {
                return false;
            }

            if (Mathf.Abs(localPosition.x) > 5f || Mathf.Abs(localPosition.y) > 5f || Mathf.Abs(localPosition.z) > 5f)
            {
                return false;
            }

            return localScale.x > 0.001f && localScale.y > 0.001f && localScale.z > 0.001f
                && localScale.x < 100f && localScale.y < 100f && localScale.z < 100f;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static void SaveTransform(string path, Transform transform)
        {
            if (transform == null)
            {
                return;
            }

            var key = TransformPrefsKey(path);
            var position = transform.localPosition;
            var rotation = transform.localRotation.eulerAngles;
            var scale = transform.localScale;
            PlayerPrefs.SetFloat(key + ".OffsetX", position.x);
            PlayerPrefs.SetFloat(key + ".OffsetY", position.y);
            PlayerPrefs.SetFloat(key + ".OffsetZ", position.z);
            PlayerPrefs.SetFloat(key + ".RotationX", rotation.x);
            PlayerPrefs.SetFloat(key + ".RotationY", rotation.y);
            PlayerPrefs.SetFloat(key + ".RotationZ", rotation.z);
            PlayerPrefs.SetFloat(key + ".ScaleX", scale.x);
            PlayerPrefs.SetFloat(key + ".ScaleY", scale.y);
            PlayerPrefs.SetFloat(key + ".ScaleZ", scale.z);
            PlayerPrefs.Save();
        }

        private static string TransformPrefsKey(string path)
        {
            var normalized = Path.GetFullPath(path ?? string.Empty)
                .Trim()
                .ToLowerInvariant();
            return CustomVrmTransformKeyPrefix + StableHash(normalized);
        }

        private static string StableHash(string value)
        {
            unchecked
            {
                var hash = 2166136261u;
                for (var i = 0; i < value.Length; i++)
                {
                    hash ^= value[i];
                    hash *= 16777619u;
                }

                return hash.ToString("x8");
            }
        }

        private static Bounds? CalculateRendererBounds(GameObject root)
        {
            Bounds? bounds = null;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null)
                {
                    continue;
                }

                if (bounds.HasValue)
                {
                    var current = bounds.Value;
                    current.Encapsulate(renderer.bounds);
                    bounds = current;
                }
                else
                {
                    bounds = renderer.bounds;
                }
            }

            return bounds;
        }

        private static void LogImport(string message)
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
            Debug.Log($"Yui custom VRM import: {message}");
            try
            {
                var path = Path.Combine(Application.persistentDataPath, "yui-vrm-import.log");
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch
            {
                // Player.log still receives Debug.Log above.
            }
        }

    }
}
