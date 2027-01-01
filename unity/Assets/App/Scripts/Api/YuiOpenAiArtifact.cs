using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace YuiPhysicalAI.Api
{
    // A model-written URL or sandbox path is never a download capability.
    // Only a citation from the assistant's answer tied to a completed tool call is eligible.
    public sealed class YuiOpenAiArtifact
    {
        public const int MaxBytes = 16 * 1024 * 1024;
        private static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".md", ".csv", ".tsv", ".json", ".pdf", ".xlsx", ".docx", ".pptx",
            ".png", ".jpg", ".jpeg", ".webp"
        };

        public string FileName { get; }
        public string DownloadUrl { get; }

        private YuiOpenAiArtifact(string container, string file, string name)
        {
            FileName = name;
            DownloadUrl = $"https://api.openai.com/v1/containers/{container}/files/{file}/content";
        }

        public static YuiOpenAiArtifact[] FromResponse(JObject root)
        {
            if (!(root?["output"] is JArray items) || root["error"] is JObject ||
                (root["status"] != null && Field(root, "status") != "completed"))
                return Array.Empty<YuiOpenAiArtifact>();

            var containers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var call in items.OfType<JObject>())
            {
                if (Field(call, "type") != "code_interpreter_call" || Field(call, "status") != "completed") continue;
                var id = Field(call, "container_id");
                if (Regex.IsMatch(id, @"\A(?:cntr|container)_[A-Za-z0-9]{1,96}\z")) containers.Add(id);
            }
            if (containers.Count == 0) return Array.Empty<YuiOpenAiArtifact>();

            var files = new List<YuiOpenAiArtifact>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var message in items.OfType<JObject>())
            {
                if (Field(message, "type") != "message" || Field(message, "role") != "assistant" ||
                    (message["status"] != null && Field(message, "status") != "completed") ||
                    (Field(message, "phase") != "" && Field(message, "phase") != "final_answer")) continue;
                foreach (var part in message.SelectTokens("content[*]").OfType<JObject>())
                {
                    if (Field(part, "type") != "output_text") continue;
                    foreach (var item in part.SelectTokens("annotations[*]").OfType<JObject>())
                    {
                        if (Field(item, "type") != "container_file_citation") continue;
                        var container = Field(item, "container_id");
                        var file = Field(item, "file_id");
                        if (!containers.Contains(container) || !Regex.IsMatch(file, @"\Acfile_[A-Za-z0-9]{1,96}\z")) continue;
                        var name = SafeName(Field(item, "filename"));
                        if (name == null || !seen.Add(container + "/" + file)) continue;
                        files.Add(new YuiOpenAiArtifact(container, file, name));
                        if (files.Count == 4) return files.ToArray();
                    }
                }
            }
            return files.ToArray();
        }

        private static string Field(JObject item, string key) =>
            item[key]?.Type == JTokenType.String ? (string)item[key] : string.Empty;

        private static string SafeName(string name)
        {
            if (name.Length > 256 || name.StartsWith(".", StringComparison.Ordinal) ||
                name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name.Any(char.IsControl)) return null;
            var dot = name.LastIndexOf('.');
            if (dot <= 0 || !Extensions.Contains(name.Substring(dot))) return null;
            var stem = new StringBuilder();
            for (int i = 0; i < dot && i < 60; i++)
            {
                char c = name[i];
                stem.Append(char.IsLetterOrDigit(c) || c == '-' || c == ' ' ? c : '_');
            }
            var safe = stem.ToString().Trim(' ', '_');
            if (safe.Length == 0) safe = "Yui";
            if (Regex.IsMatch(safe, @"\A(?:CON|AUX|PRN|NUL|COM[0-9]|LPT[0-9])\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) safe = "Yui-" + safe;
            return safe + name.Substring(dot).ToLowerInvariant();
        }

        // The directory is chosen locally. CreateNew protects existing files even
        // when multiple exports of the same name are saved concurrently.
        public string Save(string directory, byte[] content)
        {
            if (content == null || content.Length == 0 || content.Length > MaxBytes)
                throw new InvalidDataException("Expected a nonempty file of at most 16 MiB.");
            if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException(nameof(directory));
            var folder = Directory.CreateDirectory(directory).FullName;
            for (int i = 1; i <= 100; i++)
            {
                string name = i == 1 ? FileName :
                    Path.GetFileNameWithoutExtension(FileName) + " (" + i + ")" + Path.GetExtension(FileName);
                var path = Path.Combine(folder, name);
                FileStream stream;
                try { stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { continue; }
                try
                {
                    using (stream) stream.Write(content, 0, content.Length);
                    return path;
                }
                catch
                {
                    try { File.Delete(path); } catch (IOException) { }
                    throw;
                }
            }
            throw new IOException("No unused filename is available.");
        }

        public static string CleanLinks(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            // Keep useful labels and ordinary source URLs. Never expose a
            // clickable link pointing at the temporary remote filesystem.
            var cleaned = Regex.Replace(text,
                @"!?\[([^\]\r\n]*)\]\(\s*<?(?:sandbox:/+|/mnt/data/)[^\r\n)]*\)", "$1", options);
            return Regex.Replace(cleaned,
                @"(?<![A-Za-z0-9:/])[`<]?(?:sandbox:/+|/mnt/data/)[^\s\]>\x60。！？、，）]+[>`]?", "", options).Trim();
        }
    }
}
