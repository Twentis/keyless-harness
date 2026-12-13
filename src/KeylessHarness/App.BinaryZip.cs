using System.IO.Compression;
using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>
/// P-42: Chunked binary file I/O (read_file_base64, write_file_base64) and safe archive tools
/// (make_zip, extract_zip with Zip-Slip path traversal, Zip-Bomb caps, secret-file guards, claims &amp; undo snapshots).
/// </summary>
public partial class App
{
    const int MAX_BASE64_READ_CHUNK = 512 * 1024;       // 512 KB per read call
    const int MAX_BASE64_WRITE_CHUNK = 2 * 1024 * 1024; // 2 MB decoded per write call

    Task<ToolResult> ToolReadFileBase64(JsonObject a, ToolCtx ctx)
    {
        var abs = ResolveSafe(Need(a, "path"));
        if (IsSecretPath(abs)) throw GuardBlock($"reading {abs}", "this file stores the secret token that gives access to the PC");
        if (!File.Exists(abs)) throw new Exception($"Not found: {abs}");
        var fi = new FileInfo(abs);
        var offset = (long)Math.Max(0, Js.NumOr(a["offset"], 0));
        var maxBytes = (int)Math.Clamp(Js.NumOr(a["max_bytes"], 65536), 1, MAX_BASE64_READ_CHUNK);
        if (offset > fi.Length) offset = fi.Length;

        var toRead = (int)Math.Min(maxBytes, fi.Length - offset);
        var buf = new byte[toRead];
        int read = 0;
        if (toRead > 0)
        {
            using var fs = new FileStream(abs, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(offset, SeekOrigin.Begin);
            while (read < toRead)
            {
                int n = fs.Read(buf, read, toRead - read);
                if (n == 0) break;
                read += n;
            }
        }
        var nextOffset = offset + read;
        var eof = nextOffset >= fi.Length;
        var res = new JsonObject
        {
            ["path"] = Rel(abs),
            ["total_bytes"] = fi.Length,
            ["offset"] = offset,
            ["bytes_read"] = read,
            ["next_offset"] = nextOffset,
            ["eof"] = eof,
            ["base64"] = Convert.ToBase64String(buf, 0, read),
        };
        return Task.FromResult(new ToolResult(Js.Stringify(res)));
    }

    async Task<ToolResult> ToolWriteFileBase64(JsonObject a, ToolCtx ctx)
    {
        var abs = ResolveSafe(Need(a, "path"));
        if (IsProtectedPath(abs)) throw GuardBlock($"writing to {abs}", "these are files of the keyless program itself or its settings");
        if (Directory.Exists(abs)) throw new Exception("path is a directory — give a file path");
        var mode = Arg(a, "mode", "overwrite").Trim().ToLowerInvariant();
        if (mode is not ("overwrite" or "append" or "create"))
            throw new Exception("mode must be 'overwrite', 'append', or 'create'");

        var b64 = Arg(a, "base64", "");
        byte[] bytes;
        try { bytes = b64.Length == 0 ? Array.Empty<byte>() : Convert.FromBase64String(b64); }
        catch (FormatException) { throw new Exception("Invalid base64 payload"); }
        if (bytes.Length > MAX_BASE64_WRITE_CHUNK)
            throw new Exception($"Chunk exceeds {MAX_BASE64_WRITE_CHUNK} byte limit; split into multiple calls with mode: 'append'.");

        var exists = File.Exists(abs);
        if (mode == "create" && exists) throw new Exception($"Already exists: {abs} (mode is 'create')");
        CheckClaim(abs);
        await Approve($"{(mode == "append" ? "Append binary to" : exists ? "Overwrite binary" : "Create binary")} {abs}", $"{FmtSize(bytes.Length)} ({mode})", "write");

        Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
        // Review #3: snapshot existing files even on append so undo_change can restore them
        var chgId = RecordFileSnapshot(abs, mode == "append" ? (exists ? "append" : "create") : (exists ? "write" : "create"));
        try
        {
            using var fs = new FileStream(abs, mode == "append" ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None);
            if (bytes.Length > 0) await fs.WriteAsync(bytes, ctx?.Signal ?? CancellationToken.None);
        }
        catch
        {
            if (chgId != null) DiscardFileSnapshot(chgId);
            throw;
        }
        AutoClaim(abs);
        var total = new FileInfo(abs).Length;
        Emit("file", new JsonObject { ["action"] = "write", ["verb"] = mode == "append" ? "appended" : exists ? "updated" : "created", ["path"] = Rel(abs), ["info"] = FmtSize(total) });
        return new ToolResult(Js.Stringify(new JsonObject
        {
            ["ok"] = true,
            ["path"] = Rel(abs),
            ["mode"] = mode,
            ["bytes_written"] = bytes.Length,
            ["total_bytes"] = total,
        }));
    }

    async Task<ToolResult> ToolMakeZip(JsonObject a, ToolCtx ctx)
    {
        var outAbs = ResolveSafe(Need(a, "output_path"));
        if (IsProtectedPath(outAbs)) throw GuardBlock($"writing to {outAbs}", "these are files of the keyless program itself or its settings");
        if (Directory.Exists(outAbs)) throw new Exception("output_path is a directory — give a .zip file path");
        var overwrite = Js.Truthy(a["overwrite"]);
        if (File.Exists(outAbs) && !overwrite) throw new Exception($"Already exists: {outAbs}. Set overwrite: true to replace it.");

        var srcList = a["sources"] is JsonArray arr
            ? arr.Select(x => Js.Str(x).Trim()).Where(x => x.Length > 0).ToList()
            : new List<string>();
        if (srcList.Count == 0 && Arg(a, "source").Length > 0) srcList.Add(Arg(a, "source"));
        if (srcList.Count == 0) throw new Exception("sources must contain at least one file or directory path");

        var resolvedSources = new List<string>();
        foreach (var s in srcList)
        {
            var abs = ResolveSafe(s);
            if (IsSecretPath(abs)) throw GuardBlock($"archiving {abs}", "this file stores the secret token that gives access to the PC");
            if (!File.Exists(abs) && !Directory.Exists(abs)) throw new Exception($"Not found: {abs}");
            resolvedSources.Add(abs);
        }

        CheckClaim(outAbs);
        await Approve($"Create zip archive {outAbs}", $"{resolvedSources.Count} source(s)", "write");
        Directory.CreateDirectory(Path.GetDirectoryName(outAbs)!);

        var outNorm = Path.GetFullPath(outAbs);
        int entryCount = 0;
        int skippedSecrets = 0;
        long totalSrcBytes = 0;
        var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Review #5: never follow Windows junctions / symlinks out of ROOT
        var enumOpts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

        using (var fs = new FileStream(outAbs, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            foreach (var src in resolvedSources)
            {
                if (File.Exists(src))
                {
                    if (string.Equals(Path.GetFullPath(src), outNorm, StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsSecretPath(src)) { skippedSecrets++; continue; }
                    var entryName = Path.GetFileName(src);
                    if (!seenEntries.Add(entryName)) continue;
                    zip.CreateEntryFromFile(src, entryName, CompressionLevel.Optimal);
                    entryCount++;
                    totalSrcBytes += new FileInfo(src).Length;
                }
                else if (Directory.Exists(src))
                {
                    var baseParent = resolvedSources.Count > 1 ? Path.GetDirectoryName(TrimSep(src)) ?? src : TrimSep(src);
                    foreach (var f in Directory.EnumerateFiles(src, "*", enumOpts))
                    {
                        if (string.Equals(Path.GetFullPath(f), outNorm, StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsSecretPath(f)) { skippedSecrets++; continue; }
                        var relEntry = Path.GetRelativePath(baseParent, f).Replace('\\', '/');
                        if (!seenEntries.Add(relEntry)) continue;
                        zip.CreateEntryFromFile(f, relEntry, CompressionLevel.Optimal);
                        entryCount++;
                        totalSrcBytes += new FileInfo(f).Length;
                    }
                }
            }
        }

        AutoClaim(outAbs);
        var zipSize = new FileInfo(outAbs).Length;
        Emit("file", new JsonObject { ["action"] = "write", ["verb"] = "zipped", ["path"] = Rel(outAbs), ["info"] = $"{entryCount} files · {FmtSize(zipSize)}" });
        var outObj = new JsonObject
        {
            ["ok"] = true,
            ["output"] = Rel(outAbs),
            ["entries"] = entryCount,
            ["source_bytes"] = totalSrcBytes,
            ["zip_bytes"] = zipSize,
        };
        if (skippedSecrets > 0) outObj["skipped_secret_files"] = skippedSecrets;
        return new ToolResult(Js.Stringify(outObj));
    }

    /// <summary>Validates that an archive entry resolves strictly inside destDir (blocks Zip-Slip traversal).</summary>
    public static string SafeZipEntryDestination(string destDir, string entryFullName)
    {
        if (string.IsNullOrWhiteSpace(entryFullName)) throw new Exception("Empty zip entry path");
        var normEntry = entryFullName.Replace('\\', '/');
        if (normEntry.StartsWith("/", StringComparison.Ordinal) || Path.IsPathRooted(entryFullName))
            throw new Exception($"Blocked rooted zip entry: {entryFullName}");
        var destFull = TrimSep(Path.GetFullPath(destDir)) + Path.DirectorySeparatorChar;
        var combined = Path.GetFullPath(Path.Combine(destFull, normEntry));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!combined.StartsWith(destFull, cmp))
            throw new Exception($"Blocked zip-slip traversal entry: {entryFullName}");
        return combined;
    }

    async Task<ToolResult> ToolExtractZip(JsonObject a, ToolCtx ctx)
    {
        var zipAbs = ResolveSafe(Need(a, "zip_path"));
        if (!File.Exists(zipAbs)) throw new Exception($"Not found: {zipAbs}");
        var destAbs = ResolveSafe(Arg(a, "dest_dir", "."));
        if (IsProtectedPath(destAbs)) throw GuardBlock($"extracting to {destAbs}", "these are files of the keyless program itself or its settings");
        var overwrite = Js.Truthy(a["overwrite"]);
        var maxFiles = (int)Math.Clamp(Js.NumOr(a["max_files"], 5000), 1, 20000);
        var maxBytes = (long)Math.Clamp(Js.NumOr(a["max_bytes"], 256L * 1024 * 1024), 1024, 1024L * 1024 * 1024);

        await Approve($"Extract zip {zipAbs}", $"to {destAbs}", "write");

        using var zip = ZipFile.OpenRead(zipAbs);

        // Review #2 & #4: validate EVERY entry before writing a single byte (zip-slip, protected paths, claims, overwrite, file count, header size)
        var dirs = new List<string>();
        var files = new List<(ZipArchiveEntry entry, string target)>();
        long declaredTotal = 0;
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\")))
            {
                var dirTarget = SafeZipEntryDestination(destAbs, entry.FullName.TrimEnd('/', '\\'));
                if (IsProtectedPath(dirTarget)) throw GuardBlock($"extracting to {dirTarget}", "protected keyless file");
                dirs.Add(dirTarget);
                continue;
            }
            var targetPath = SafeZipEntryDestination(destAbs, entry.FullName);
            if (IsProtectedPath(targetPath)) throw GuardBlock($"extracting to {targetPath}", "protected keyless file");
            CheckClaim(targetPath);
            if (File.Exists(targetPath) && !overwrite)
                throw new Exception($"Already exists: {targetPath}. Set overwrite: true to replace existing files.");
            if (files.Count + 1 > maxFiles)
                throw new Exception($"Zip archive exceeds max_files limit ({maxFiles})");
            if (entry.Length > 0)
            {
                declaredTotal += entry.Length;
                if (declaredTotal > maxBytes)
                    throw new Exception($"Zip extraction exceeded max_bytes limit ({maxBytes} bytes — possible zip bomb)");
            }
            files.Add((entry, targetPath));
        }

        Directory.CreateDirectory(destAbs);
        foreach (var d in dirs) Directory.CreateDirectory(d);

        int extractedFiles = 0;
        long extractedBytes = 0;

        foreach (var (entry, targetPath) in files)
        {
            var existed = File.Exists(targetPath);
            // Review #3: record undo snapshot before overwriting or creating
            var chgId = RecordFileSnapshot(targetPath, existed ? "write" : "create");
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            try
            {
                await using var srcStream = entry.Open();
                await using var dstStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
                var buf = new byte[65536];
                int n;
                while ((n = await srcStream.ReadAsync(buf, ctx?.Signal ?? CancellationToken.None)) > 0)
                {
                    extractedBytes += n;
                    if (extractedBytes > maxBytes)
                        throw new Exception($"Zip extraction exceeded max_bytes limit ({maxBytes} bytes — possible zip bomb)");
                    await dstStream.WriteAsync(buf.AsMemory(0, n), ctx?.Signal ?? CancellationToken.None);
                }
            }
            catch
            {
                // Review #4: delete any half-written file when bomb cap or cancellation trips
                if (!existed) { try { if (File.Exists(targetPath)) File.Delete(targetPath); } catch { } }
                if (chgId != null) DiscardFileSnapshot(chgId);
                throw;
            }
            AutoClaim(targetPath);
            extractedFiles++;
        }

        Emit("file", new JsonObject { ["action"] = "write", ["verb"] = "extracted", ["path"] = Rel(destAbs), ["info"] = $"{extractedFiles} files · {FmtSize(extractedBytes)}" });
        return new ToolResult(Js.Stringify(new JsonObject
        {
            ["ok"] = true,
            ["dest"] = Rel(destAbs),
            ["files_extracted"] = extractedFiles,
            ["bytes_extracted"] = extractedBytes,
        }));
    }
}
