using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace YuiPhysicalAI.Avatar
{
    // The launcher supplies a local file, never settings, executable code or URLs.
    public static class YuiAvatarInstallRequest
    {
        public const string Argument = "--yui-import-avatar=";
        public static string Parse(IEnumerable<string> arguments)
        {
            var values = arguments.Where(a => a != null && a.StartsWith(Argument, StringComparison.Ordinal)).ToArray();
            if (values.Length == 0) return null;
            if (values.Length != 1) throw new ArgumentException("Choose one avatar per launch.");
            var path = values[0].Substring(Argument.Length);
            if (!Path.IsPathRooted(path) || !string.Equals(Path.GetExtension(path), ".vrm", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose an absolute local VRM file path.");
            path = Path.GetFullPath(path);
            if (!File.Exists(path)) throw new FileNotFoundException("The avatar file is missing.");
            return path;
        }

        public static string FindExistingCharacter(string path, IEnumerable<YuiAvatarLibrary.Entry> entries, CancellationToken token)
        {
            string hash;
            using (var sha = SHA256.Create())
            using (var input = File.OpenRead(path))
            {
                var buffer = new byte[1024 * 1024]; int count;
                while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, count, buffer, 0);
                }
                token.ThrowIfCancellationRequested();
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                hash = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant() + ".vrm";
            }
            var matches = entries.Where(e => e.file == hash || (e.appearances != null && e.appearances.Any(a => a.file == hash))).ToArray();
            if (matches.Length > 1) throw new InvalidDataException("This appearance belongs to multiple characters. Choose the character in My characters.");
            return matches.SingleOrDefault()?.id;
        }
    }
}
