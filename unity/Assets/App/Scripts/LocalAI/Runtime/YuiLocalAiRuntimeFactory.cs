using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace YuiPhysicalAI.LocalAI
{
    public static class YuiLocalAiRuntimeFactory
    {
        public static IYuiLocalAiRuntime Create(YuiLocalAiModelRegistry registry)
        {
            registry ??= new YuiLocalAiModelRegistry(Array.Empty<YuiLocalAiModelPack>());

            var runtimes = new List<IYuiLocalAiRuntime>();
            YuiLocalModelLifecycle.Ensure();
            var selected = registry.Packs.FirstOrDefault(p => p.Id == YuiLocalModelSelection.SelectedId);
            if (selected?.Format == "gguf") runtimes.Add(new YuiLlamaRuntime(registry));
            if (HasGoogleAiEdgePacks(registry))
            {
                runtimes.Add(new YuiGoogleAiEdgeLocalAiRuntime(registry));
            }

            if (YuiPlatformSpeechBridge.IsSupported)
            {
                runtimes.Add(new YuiPlatformSpeechLocalAiRuntime());
            }

            if (YuiPlatformVisionBridge.IsSupported)
            {
                runtimes.Add(new YuiPlatformVisionLocalAiRuntime());
            }

            if (ShouldIncludeLightweightVisionRuntime())
            {
                runtimes.Add(new YuiLightweightImageVisionRuntime());
            }

            if (runtimes.Count == 0)
            {
                return new YuiCompositeLocalAiRuntime(Array.Empty<IYuiLocalAiRuntime>());
            }

            return runtimes.Count == 1 ? runtimes[0] : new YuiCompositeLocalAiRuntime(runtimes);
        }

        // Readiness follows the selected chat engine, independently of speech
        // and the availability of the other model format's runtime.
        public static bool HasAvailableChat(YuiLocalAiModelRegistry registry,string selectedId,
            bool googleAvailable,bool ggufAvailable,Func<YuiLocalAiModelPack,bool> assetAvailable)
        {
            registry ??= new YuiLocalAiModelRegistry(Array.Empty<YuiLocalAiModelPack>());
            var selected=registry.Packs.FirstOrDefault(p=>p.Id==selectedId);
            if(selected?.Format=="gguf")
                return ggufAvailable && IsOnDeviceEmbeddedPack(selected)
                    && YuiLocalAiModelRegistry.HasCapability(selected,YuiLocalAiCapability.Chat)
                    && (assetAvailable?.Invoke(selected) ?? HasRuntimeAsset(selected));
            return googleAvailable && HasOnDeviceEmbeddedPack(registry,YuiLocalAiCapability.Chat,assetAvailable);
        }

        public static bool IsOnDeviceEmbeddedPack(YuiLocalAiModelPack pack)
        {
            return pack != null
                && pack.EnabledByDefault
                && pack.DeploymentKind == YuiLocalAiDeploymentKind.OnDeviceEmbedded
                && YuiLocalAiModelRegistry.SupportsCurrentPlatform(pack);
        }

        public static bool HasOnDeviceEmbeddedPack(
            YuiLocalAiModelRegistry registry,
            YuiLocalAiCapability capability)
        {
            return HasOnDeviceEmbeddedPack(registry, capability, HasRuntimeAsset);
        }

        public static bool HasOnDeviceEmbeddedPack(
            YuiLocalAiModelRegistry registry,
            YuiLocalAiCapability capability,
            Func<YuiLocalAiModelPack, bool> runtimeAssetAvailable)
        {
            registry ??= new YuiLocalAiModelRegistry(Array.Empty<YuiLocalAiModelPack>());
            runtimeAssetAvailable ??= (_ => true);
            return registry.Packs.Any(pack =>
                IsOnDeviceEmbeddedPack(pack)
                && YuiLocalAiModelRegistry.HasCapability(pack, capability)
                && runtimeAssetAvailable(pack));
        }

        private static bool HasRuntimeAsset(YuiLocalAiModelPack pack)
        {
            if (string.IsNullOrWhiteSpace(pack?.RuntimeModelRef))
            {
                return true;
            }

            var modelFileName = YuiLocalAiModelPathResolver.ModelFileName(pack);
            var persistentPath = YuiLocalAiModelPathResolver.PersistentModelPath(pack);
            if (!string.IsNullOrWhiteSpace(modelFileName) && YuiLocalAiModelPathResolver.HasExpectedSize(pack, persistentPath))
            {
                return true;
            }

            var runtimeRef = pack.RuntimeModelRef.Trim().Replace('\\', '/');
            var streamingPath = runtimeRef.Contains("/", StringComparison.Ordinal)
                ? Path.Combine(Application.streamingAssetsPath, "YuiLocalAI", runtimeRef)
                : YuiLocalAiModelPathResolver.StreamingAssetsModelPath(pack);
            if (streamingPath.Contains("://", StringComparison.Ordinal))
            {
                return true;
            }

            return YuiLocalAiModelPathResolver.HasExpectedSize(pack, streamingPath)
                || (pack.FileBytes <= 0 && Directory.Exists(streamingPath));
        }

        private static bool HasGoogleAiEdgePacks(YuiLocalAiModelRegistry registry)
        {
            return registry.Packs.Any(pack =>
                IsOnDeviceEmbeddedPack(pack)
                && (string.Equals(pack.Provider, "google", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pack.Provider, "google-litert-lm", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pack.Format, "mobile-transformers", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pack.Format, "litert", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(pack.Format, "litert-lm", StringComparison.OrdinalIgnoreCase)));
        }

        private static bool ShouldIncludeLightweightVisionRuntime()
        {
#if UNITY_IOS || UNITY_ANDROID || UNITY_STANDALONE_OSX || UNITY_STANDALONE_WIN || UNITY_EDITOR
            return true;
#else
            return false;
#endif
        }
    }
}
