using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using AppLock.Models.Vault;
using AppLock.Services.Vault.Crypto;

namespace AppLock.Services.Vault;

public enum PreviewCategory
{
    Image,
    Text,
    Markdown,
    Csv,
    Pdf,
    Media,
    Unsupported
}

public static class PreviewService
{
    private static readonly System.Collections.Generic.HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".bmp", ".gif", ".webp", ".ico",
        ".tif", ".tiff", ".avif", ".heic", ".heif"
    };

    private static readonly System.Collections.Generic.HashSet<string> TextExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".jsonc", ".jsonl", ".ndjson",
        ".xml", ".xaml", ".svg", ".csv", ".tsv", ".log", ".yaml", ".yml", ".toml",
        ".ini", ".cfg", ".conf", ".env", ".properties", ".editorconfig", ".gitignore",
        ".cs", ".csproj", ".vbproj", ".fsproj", ".sln", ".props", ".targets", ".resx",
        ".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx", ".vue", ".svelte",
        ".html", ".htm", ".css", ".scss", ".sass", ".less",
        ".py", ".pyw", ".java", ".kt", ".kts", ".scala", ".go", ".rs", ".rb", ".php",
        ".swift", ".dart", ".lua", ".r", ".c", ".cpp", ".cc", ".cxx", ".h", ".hpp",
        ".sql", ".graphql", ".gql", ".proto", ".sh", ".bash", ".zsh", ".fish",
        ".ps1", ".psm1", ".bat", ".cmd", ".gradle", ".tf", ".hcl",
        ".srt", ".vtt", ".tex", ".rst", ".adoc", ".diff", ".patch"
    };

    private static readonly System.Collections.Generic.HashSet<string> TextFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dockerfile", "makefile", "license", "readme", "changelog", "procfile",
        ".gitignore", ".gitattributes", ".env", ".editorconfig", ".dockerignore"
    };

    private static readonly System.Collections.Generic.HashSet<string> MediaExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".m4a", ".flac", ".aac", ".wma", ".ogg", ".opus", ".oga", ".mp2", ".aiff", ".aif",
        ".mp4", ".m4v", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".ogv", ".3gp", ".asf"
    };

    public static PreviewCategory GetCategory(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return PreviewCategory.Unsupported;

        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext))
        {
            return TextFileNames.Contains(Path.GetFileName(fileName))
                ? PreviewCategory.Text
                : PreviewCategory.Unsupported;
        }

        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
            return PreviewCategory.Pdf;

        if (string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".tsv", StringComparison.OrdinalIgnoreCase))
            return PreviewCategory.Csv;

        if (string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".markdown", StringComparison.OrdinalIgnoreCase))
            return PreviewCategory.Markdown;

        if (ImageExts.Contains(ext))
            return PreviewCategory.Image;

        if (TextExts.Contains(ext))
            return PreviewCategory.Text;

        if (MediaExts.Contains(ext))
            return PreviewCategory.Media;

        return PreviewCategory.Unsupported;
    }

    public static bool CanPreview(string fileName) =>
        GetCategory(fileName) != PreviewCategory.Unsupported;

    /// <summary>
    /// Opens a seekable ChunkedCryptoStream over the encrypted object file.
    /// Does NOT write any plaintext to disk.
    /// Caller must dispose the stream.
    /// </summary>
    public static ChunkedCryptoStream OpenStream(VaultSession session, IndexItem item)
    {
        if (string.IsNullOrEmpty(item.ObjectId))
            throw new ArgumentException("Item has no encrypted object ID.", nameof(item));

        var objPath = VaultStorage.GetObjectPath(session.VaultPath, item.ObjectId, item.IsTrash);
        if (!File.Exists(objPath))
            throw new FileNotFoundException($"Encrypted object file for '{item.Name}' is missing on disk.", objPath);

        var fileStream = new FileStream(objPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.RandomAccess);
        return new ChunkedCryptoStream(fileStream, session.FekWrapKey, item.Size, leaveOpen: false);
    }

    /// <summary>
    /// Reads text contents in memory up to maxBytes.
    /// </summary>
    public static async Task<(string Text, bool IsTruncated)> ReadTextAsync(
        VaultSession session,
        IndexItem item,
        int maxBytes = 4 * 1024 * 1024,
        CancellationToken ct = default)
    {
        using var stream = OpenStream(session, item);
        int bytesToRead = (int)Math.Min(stream.Length, maxBytes);
        bool isTruncated = stream.Length > maxBytes;

        var buffer = new byte[bytesToRead];
        int read = 0;
        while (read < bytesToRead)
        {
            ct.ThrowIfCancellationRequested();
            int r = await stream.ReadAsync(buffer.AsMemory(read, bytesToRead - read), ct);
            if (r == 0) break;
            read += r;
        }

        // Detect BOM or default UTF-8
        var text = Encoding.UTF8.GetString(buffer, 0, read);
        return (text, isTruncated);
    }

    /// <summary>
    /// Reads decrypted object into an InMemoryRandomAccessStream for WinUI controls (zero disk writes).
    /// </summary>
    public static async Task<InMemoryRandomAccessStream> LoadToMemoryStreamAsync(
        VaultSession session,
        IndexItem item,
        CancellationToken ct = default)
    {
        using var cryptoStream = OpenStream(session, item);
        var inMemory = new InMemoryRandomAccessStream();

        // Do not dispose AsStreamForWrite() — disposing that WinRT stream wrapper
        // also disposes the underlying InMemoryRandomAccessStream.
        using (var writer = new DataWriter(inMemory.GetOutputStreamAt(0)))
        {
            var buffer = new byte[65536];
            int read;
            while ((read = await cryptoStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
            {
                if (read == buffer.Length)
                {
                    writer.WriteBytes(buffer);
                }
                else
                {
                    var tail = new byte[read];
                    System.Buffer.BlockCopy(buffer, 0, tail, 0, read);
                    writer.WriteBytes(tail);
                }
            }
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }

        inMemory.Seek(0);
        return inMemory;
    }
}
