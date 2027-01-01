using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Xml;

namespace YuiPhysicalAI.Api
{
    // Inspect a bounded OOXML snapshot in memory. Never unpack, execute or resolve links.
    internal static class YuiOfficePackage
    {
        private const int ExpandedLimit = 32 * 1024 * 1024;
        private const string MimePrefix = "application/vnd.openxmlformats-officedocument.";
        private const string MainName = "[Content_Types].xml";
        private const string RootRelations = "_rels/.rels";
        private const string Error = "Choose a valid, unencrypted Office document without macros, linked data or embedded files.";

        public static string Validate(string name, byte[] bytes)
        {
            string path, kind, root;
            switch (Path.GetExtension(name).ToLowerInvariant())
            {
                case ".xlsx": path = "xl/workbook.xml"; kind = "spreadsheetml.sheet"; root = "workbook"; break;
                case ".docx": path = "word/document.xml"; kind = "wordprocessingml.document"; root = "document"; break;
                case ".pptx": path = "ppt/presentation.xml"; kind = "presentationml.presentation"; root = "presentation"; break;
                default: throw new InvalidDataException(Error);
            }

            try
            {
                CheckPackage(bytes, path, MimePrefix + kind, root, kind.Split('.')[0]);
                return MimePrefix + kind;
            }
            catch (Exception e) when (e is XmlException || e is IOException || e is NotSupportedException ||
                                      e is ArgumentException || e is InvalidDataException || e is OverflowException)
            {
                // Never put archive paths or XML excerpts in a UI error.
                throw new InvalidDataException(Error);
            }
        }

        private static void Require(bool ok) { if (!ok) throw new InvalidDataException(Error); }

        private static void CheckPackage(byte[] bytes, string path, string mime, string root, string schema)
        {
            // Ordinary single-volume ZIP32. Reject excessive member counts before constructing entries.
            int end = bytes.Length - 22;
            Require(end > 0 && BitConverter.ToUInt32(bytes, 0) == 0x04034b50 &&
                    BitConverter.ToUInt32(bytes, end) == 0x06054b50 && BitConverter.ToUInt16(bytes, end + 20) == 0);
            int count = BitConverter.ToUInt16(bytes, end + 10);
            int directory = BitConverter.ToInt32(bytes, end + 16);
            Require(count >= 3 && count <= 2048 && directory >= 0 && directory <= end - 46 * count);
            using var zip = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
            Require(zip.Entries.Count == count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int remaining = ExpandedLimit;
            bool declared = false, linked = false, found = false;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = ExpandedLimit };
            byte[] buffer = Array.Empty<byte>();
            foreach (var part in zip.Entries)
            {
                string name = part.FullName;
                Require(name.Length > 0 && name.Length <= 512 && seen.Add(name) && name[0] != '/' &&
                        !name.Contains("..") && !name.Contains("\\") && !name.Contains(":") && !name.Contains("%") && !Active(name));
                Require(part.Length >= 0 && part.Length <= remaining);
                int length = (int)part.Length;
                remaining -= length;
                if (buffer.Length < length) buffer = new byte[Math.Min(ExpandedLimit, Math.Max(buffer.Length * 2, length))];
                using (var stream = part.Open())
                {
                    int offset = 0;
                    while (offset < length)
                    {
                        int read = stream.Read(buffer, offset, length - offset);
                        Require(read > 0);
                        offset += read;
                    }
                    Require(stream.ReadByte() == -1);
                }
                // Mono's ZipArchive does not verify member checksums. Read the matching central record.
                Require(directory <= end - 46 && BitConverter.ToUInt32(bytes, directory) == 0x02014b50 &&
                        (bytes[directory + 8] & 1) == 0 && BitConverter.ToUInt32(bytes, directory + 16) == Crc32(buffer, length));
                directory += 46 + BitConverter.ToUInt16(bytes, directory + 28) + BitConverter.ToUInt16(bytes, directory + 30) +
                    BitConverter.ToUInt16(bytes, directory + 32);

                bool relations = name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);
                if (!relations && !name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
                using var xml = XmlReader.Create(new MemoryStream(buffer, 0, length, false), settings);
                xml.MoveToContent();
                if (name == path)
                {
                    found = xml.LocalName == root && (xml.NamespaceURI == "http://schemas.openxmlformats.org/" + schema + "/2006/main" ||
                        xml.NamespaceURI == "http://purl.oclc.org/ooxml/" + schema + "/main");
                    Require(found);
                }
                if (name == MainName) Require(xml.LocalName == "Types" && xml.NamespaceURI == "http://schemas.openxmlformats.org/package/2006/content-types");
                if (relations) Require(xml.LocalName == "Relationships" && xml.NamespaceURI == "http://schemas.openxmlformats.org/package/2006/relationships");
                while (xml.Read())
                {
                    Require(xml.Depth < 128);
                    if (xml.NodeType != XmlNodeType.Element || xml.Depth != 1) continue;
                    if (name == MainName)
                    {
                        string type = xml.GetAttribute("ContentType") ?? "";
                        Require(!Active(type));
                        if (xml.LocalName == "Override" && xml.GetAttribute("PartName") == "/" + path)
                        {
                            Require(!declared && type == mime + ".main+xml");
                            declared = true;
                        }
                    }
                    if (!relations) continue;
                    var mode = xml.GetAttribute("TargetMode");
                    string relation = xml.GetAttribute("Type") ?? "";
                    string target = xml.GetAttribute("Target") ?? "";
                    Require((mode == null || mode == "Internal") && !Active(relation) && !target.Contains(":") && !target.StartsWith("//", StringComparison.Ordinal));
                    if (name == RootRelations && (relation == "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" ||
                        relation == "http://purl.oclc.org/ooxml/officeDocument/relationships/officeDocument"))
                    {
                        Require(!linked && (target == path || target == "/" + path));
                        linked = true;
                    }
                }
            }
            Require(directory == end && declared && linked && found);
        }

        private static bool Active(string s)
        {
            s = s.ToLowerInvariant();
            return s.Contains("macro") || s.Contains("vba") || s.Contains("activex") || s.Contains("oleobject") ||
                s.Contains("embeddings/") || s.Contains("externallink") || s.Contains("connections.xml") || s.Contains("querytables/");
        }

        private static readonly uint[] CrcTable = BuildCrcTable();
        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                uint x = i;
                for (int j = 0; j < 8; j++) x = (x >> 1) ^ ((x & 1) != 0 ? 0xedb88320U : 0);
                table[i] = x;
            }
            return table;
        }

        private static uint Crc32(byte[] data, int length)
        {
            uint crc = uint.MaxValue;
            for (int i = 0; i < length; i++) crc = CrcTable[(crc ^ data[i]) & 255] ^ (crc >> 8);
            return ~crc;
        }
    }
}
