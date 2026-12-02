using System;
using System.IO;

namespace YuiPhysicalAI.Avatar
{
    public static class YuiAvatarLibraryPath
    {
        public static string Resolve(string current, string remembered, string savedAvatar)
        {
            if (IsLibrary(remembered)) return Path.GetFullPath(remembered);
            if (!string.IsNullOrEmpty(savedAvatar) && Path.IsPathRooted(savedAvatar))
            {
                var previous = Path.GetDirectoryName(savedAvatar);
                if (IsLibrary(previous) && File.Exists(Path.Combine(previous, "index.json"))) return previous;
            }
            return current;
        }
        private static bool IsLibrary(string path) => !string.IsNullOrWhiteSpace(path)
            && Path.IsPathRooted(path) && Directory.Exists(path)
            && string.Equals(Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), "AvatarLibrary", StringComparison.Ordinal);
    }
}
