using System;
using System.IO;

namespace YuiPhysicalAI.Platform
{
    public enum YuiFilePurpose { Image, Vrm, Avatar, Model, Document }

    // Dialog filters are hints: Android/iOS cloud providers may show other files.
    // Validate again at the common boundary before any decoder or importer runs.
    public static class YuiPickedFilePolicy
    {
        public const long MaxModelBytes = 32L * 1024 * 1024 * 1024;
        public const long MaxImageBytes = 64L * 1024 * 1024;
        public const long MaxAvatarBytes = 512L * 1024 * 1024;
        public const int MaxBinaryDocumentBytes = 8 * 1024 * 1024;
        public const int MaxPdfBytes = MaxBinaryDocumentBytes;
        public const int MaxTextBytes = 256 * 1024;
        public static bool IsPdf(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);
        public static bool IsOfficeDocument(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".xlsx" || ext == ".docx" || ext == ".pptx";
        }
        public static string Extensions(YuiFilePurpose purpose) => purpose == YuiFilePurpose.Document
            ? "txt,md,csv,json,log,tsv,pdf,xlsx,docx,pptx" : purpose == YuiFilePurpose.Model ? "gguf,litertlm" : purpose == YuiFilePurpose.Image
            ? "png,jpg,jpeg,webp,heic,heif" : purpose == YuiFilePurpose.Vrm ? "vrm" : "vrm,zip";
        public static string Validate(string path, YuiFilePurpose purpose)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return "The selected file is no longer available. Please select it again.";
            var ext=Path.GetExtension(path).TrimStart('.');
            if (Array.FindIndex(Extensions(purpose).Split(','),e=>string.Equals(e,ext,StringComparison.OrdinalIgnoreCase))<0)
            {
                if (purpose == YuiFilePurpose.Document) return "Choose a PDF, XLSX, DOCX, PPTX or UTF-8 TXT, MD, CSV, JSON, LOG or TSV file.";
                return purpose == YuiFilePurpose.Model ? "Choose a GGUF or LiteRT-LM model file." : purpose == YuiFilePurpose.Image ? "Choose a PNG, JPEG, WebP or HEIF image." : "Choose a VRM or a ZIP exported by Yui Avatar Bridge.";
            }
            var bytes=new FileInfo(path).Length;
            if(bytes==0) return "The selected file is empty.";
            if (purpose == YuiFilePurpose.Document)
                return ValidateDocumentSize(bytes, IsPdf(path) || IsOfficeDocument(path));
            if(bytes>(purpose==YuiFilePurpose.Model?MaxModelBytes:purpose==YuiFilePurpose.Image?MaxImageBytes:MaxAvatarBytes))
                return purpose==YuiFilePurpose.Model ? "Choose a model smaller than 32 GiB." : purpose==YuiFilePurpose.Image ? "Choose an image smaller than 64 MB." : "Choose an avatar file smaller than 512 MB.";
            return null;
        }

        // Check again on the actual file handle. The selection may have changed since the dialog closed.
        public static string ValidateDocumentSize(long bytes, bool binary)
        {
            if (bytes <= 0) return "The selected file is empty.";
            if (bytes <= (binary ? MaxBinaryDocumentBytes : MaxTextBytes)) return null;
            return binary ? "Choose a PDF or Office document of up to 8 MiB." : "Choose a UTF-8 text file of up to 256 KiB.";
        }
    }
}
