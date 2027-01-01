using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace YuiPhysicalAI.LocalAI
{
    public static class YuiLocalAiModelPathResolver
    {
        private const string ModelDirectoryName = "YuiLocalAI/Models";
        private const string RuntimeCacheDirectoryName = "YuiLocalAI/RuntimeCache";

        public static string ModelFileName(YuiLocalAiModelPack pack)
        {
            var value = !string.IsNullOrWhiteSpace(pack?.RuntimeModelRef)
                ? pack.RuntimeModelRef
                : pack?.ModelId;
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            value = value.Trim().Replace('\\', '/');
            var slash = value.LastIndexOf('/');
            return slash >= 0 ? value.Substring(slash + 1) : value;
        }

        public static string PersistentModelPath(YuiLocalAiModelPack pack)
        {
            return Path.Combine(Application.persistentDataPath, ModelDirectoryName, ModelFileName(pack));
        }

        public static string StreamingAssetsModelPath(YuiLocalAiModelPack pack)
        {
            var hosted = YuiAppleHostedAssets.ResolvePath(ModelDirectoryName + "/" + ModelFileName(pack));
            if (!string.IsNullOrEmpty(hosted)) return hosted;
            return Path.Combine(Application.streamingAssetsPath, ModelDirectoryName, ModelFileName(pack));
        }

        // Cheap enough for the settings and runtime checks. Full verification runs
        // on a staged download, never on each chat turn.
        public static bool HasExpectedSize(YuiLocalAiModelPack pack, string path)
        {
            if (pack == null || string.IsNullOrEmpty(path) || path.Contains("://")) return false;
            try
            {
                var file = new FileInfo(path);
                return file.Exists && file.Length > 0 && (pack.FileBytes <= 0 || file.Length == pack.FileBytes);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static string InstalledPath(YuiLocalAiModelPack pack)
        {
            if (pack == null || string.IsNullOrEmpty(ModelFileName(pack))) return null;
            var persistent = PersistentModelPath(pack);
            if (HasExpectedSize(pack, persistent)) return persistent;
            var streaming = StreamingAssetsModelPath(pack);
            return HasExpectedSize(pack, streaming) ? streaming : null;
        }

        public static async Task InstallVerifiedDownloadAsync(YuiLocalAiModelPack pack, string stage, string destination, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!HasExpectedSize(pack, stage)) throw new InvalidDataException("Model size mismatch.");
            await Task.Run(() =>
            {
                using var file = File.OpenRead(stage);
                using var hash = SHA256.Create();
                var buffer = new byte[1024 * 1024];
                int count;
                while ((count = file.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    hash.TransformBlock(buffer, 0, count, null, 0);
                }
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                if (!string.Equals(BitConverter.ToString(hash.Hash).Replace("-", ""), pack.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Model checksum mismatch.");
            }, token);
            token.ThrowIfCancellationRequested();
            if (!File.Exists(destination)) File.Move(stage, destination);
            else File.Replace(stage, destination, null);
        }

        public static string RuntimeCacheDirectory(YuiLocalAiModelPack pack)
        {
            // Chat and image understanding can share one model. Keying by their
            // capability IDs caused mobile pruning to delete the other's caches.
            var model = ModelFileName(pack);
            var key = string.IsNullOrWhiteSpace(model) ? pack?.Id : model;
            var packId = string.IsNullOrWhiteSpace(key) ? "default" : SanitizePathPart(key);
            return Path.Combine(Application.persistentDataPath, RuntimeCacheDirectoryName, packId);
        }

        public static async Task<string> EnsureLocalFileAsync(
            YuiLocalAiModelPack pack,
            CancellationToken cancellationToken)
        {
            var fileName = ModelFileName(pack);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                throw new FileNotFoundException("Local AI model pack does not define a runtime model file name.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var persistentPath = PersistentModelPath(pack);
            if (HasExpectedSize(pack, persistentPath)) return persistentPath;
            var streamingPath = StreamingAssetsModelPath(pack);
            if (HasExpectedSize(pack, streamingPath)) return streamingPath;

            if (streamingPath.Contains("://", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(persistentPath));
                var stage = persistentPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using var request = UnityWebRequest.Get(streamingPath);
                    request.downloadHandler = new DownloadHandlerFile(stage) { removeFileOnAbort = true };
                    var operation = request.SendWebRequest();
                    while (!operation.isDone)
                    {
                        if (cancellationToken.IsCancellationRequested) request.Abort();
                        cancellationToken.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (request.result == UnityWebRequest.Result.Success)
                    {
                        if (!HasExpectedSize(pack, stage))
                            throw new InvalidDataException("Packaged model size mismatch.");
                        if (File.Exists(persistentPath)) File.Replace(stage, persistentPath, null);
                        else File.Move(stage, persistentPath);
                        return persistentPath;
                    }
                }
                finally { if (File.Exists(stage)) File.Delete(stage); }
            }

            throw new FileNotFoundException(
                $"Local AI model file is missing. Expected {persistentPath} or {streamingPath}.");
        }

        private static string SanitizePathPart(string value)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var chars = value.Trim().ToCharArray();
            for (var index = 0; index < chars.Length; index++)
            {
                if (Array.IndexOf(invalid, chars[index]) >= 0)
                {
                    chars[index] = '_';
                }
            }

            return new string(chars);
        }
    }
}
