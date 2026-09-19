using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace MTUpdater;

/// <summary>
/// Stand-alone updater — never modifies the running POS process files directly.
/// Commands: launch | download | apply | status
/// </summary>
internal static class Program
{
    private const string ExeName = "mt_softs.exe";
    private const string ActiveVersionFile = "active_version.json";
    private const string PendingUpdateFile = "pending_update.json";
    private const string ProgressFile = "download_progress.json";
    private const string ResultFile = "download_result.json";
    private const string MutexName = @"Local\MTSofts-MTUpdater-download";
    private const int StallSeconds = 90;
    private const int MaxAttempts = 80;

    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                PrintUsage();
                return 1;
            }

            var installDir = ResolveInstallDir(args);
            var command = args[0].ToLowerInvariant();

            return command switch
            {
                "launch" => Launch(installDir),
                "download" => Download(installDir, args),
                "apply" => Apply(installDir),
                "status" => Status(installDir),
                _ => Unknown(command),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"MTUpdater error: {ex.Message}");
            return 1;
        }
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("MTUpdater — safe side-by-side desktop updates");
        Console.WriteLine("  MTUpdater launch   [--install-dir path]");
        Console.WriteLine("  MTUpdater download --version 1.0.11 --build 101 --url <zip> --sha256 <hex> [--install-dir path]");
        Console.WriteLine("  MTUpdater apply    [--install-dir path]");
        Console.WriteLine("  MTUpdater status   [--install-dir path]");
    }

    private static string ResolveInstallDir(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--install-dir", StringComparison.OrdinalIgnoreCase))
                return Path.GetFullPath(args[i + 1]);
        }
        return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string VersionsDir(string installDir) => Path.Combine(installDir, "Versions");

    private static string FolderName(string version, int build) => $"{version}_{build}";

    private static string VersionPath(string installDir, string folderName) =>
        Path.Combine(VersionsDir(installDir), folderName);

    private static ActiveVersionState LoadActive(string installDir)
    {
        var path = Path.Combine(installDir, ActiveVersionFile);
        if (!File.Exists(path))
        {
            return new ActiveVersionState { Active = ".", Previous = null };
        }
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<ActiveVersionState>(json) ?? new ActiveVersionState { Active = "." };
    }

    private static void SaveActive(string installDir, ActiveVersionState state)
    {
        var path = Path.Combine(installDir, ActiveVersionFile);
        var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    private static string ResolveExePath(string installDir, string activeFolder)
    {
        if (activeFolder == "." || string.IsNullOrWhiteSpace(activeFolder))
            return Path.Combine(installDir, ExeName);
        return Path.Combine(VersionPath(installDir, activeFolder), ExeName);
    }

    private static int Launch(string installDir)
    {
        PromoteUpdaterFromActive(installDir);

        // Apply any downloaded side-by-side package before starting POS.
        // Cashiers often close/reopen — without this, Ready stays stuck on the old exe.
        var applyResult = Apply(installDir);
        if (applyResult != 0) return applyResult;

        var active = LoadActive(installDir);
        var exe = ResolveExePath(installDir, active.Active);
        if (!File.Exists(exe))
        {
            // Fallback: root exe (legacy install before side-by-side).
            exe = Path.Combine(installDir, ExeName);
        }
        if (!File.Exists(exe))
        {
            Console.Error.WriteLine($"POS executable not found: {exe}");
            return 1;
        }

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = true,
        };
        System.Diagnostics.Process.Start(psi);
        return 0;
    }

    private static int Download(string installDir, string[] args)
    {
        string? version = null, url = null, sha256 = null;
        var build = 0;
        long expectedSize = 0;
        for (var i = 1; i < args.Length - 1; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--version": version = args[++i]; break;
                case "--build": build = int.Parse(args[++i]); break;
                case "--url": url = args[++i]; break;
                case "--sha256": sha256 = args[++i]; break;
                case "--size": long.TryParse(args[++i], out expectedSize); break;
            }
        }

        if (string.IsNullOrWhiteSpace(version) || build <= 0 ||
            string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(sha256))
        {
            Console.Error.WriteLine("download requires --version --build --url --sha256");
            return 1;
        }

        using var mutex = new Mutex(false, MutexName);
        var owned = false;
        try
        {
            owned = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            owned = true;
        }

        if (!owned)
        {
            Console.WriteLine("Another download is already running.");
            WriteResult(installDir, ok: true, error: null, alreadyRunning: true);
            return 2;
        }

        try
        {
            return DownloadCore(installDir, version, build, url, sha256, expectedSize);
        }
        finally
        {
            try { mutex.ReleaseMutex(); } catch { }
        }
    }

    private static int DownloadCore(
        string installDir,
        string version,
        int build,
        string url,
        string sha256,
        long expectedSize)
    {
        var folder = FolderName(version, build);
        var targetDir = VersionPath(installDir, folder);
        var versionsRoot = VersionsDir(installDir);
        Directory.CreateDirectory(versionsRoot);

        if (Directory.Exists(targetDir) && File.Exists(Path.Combine(targetDir, ExeName)))
        {
            Console.WriteLine($"Version already present: {folder}");
            WritePending(installDir, folder, version, build, sha256);
            ClearProgress(installDir);
            WriteResult(installDir, ok: true, error: null);
            return 0;
        }

        // Persistent partial so a dropped connection resumes instead of starting over.
        var partialZip = Path.Combine(versionsRoot, $".incoming-{folder}.zip");
        var tempExtract = Path.Combine(Path.GetTempPath(), $"mtsofts-extract-{Guid.NewGuid():N}");

        WriteProgress(installDir, version, build, 0, expectedSize > 0 ? expectedSize : null, "Starting");

        try
        {
            Console.WriteLine($"Downloading {url}");
            DownloadFileResumable(
                url,
                partialZip,
                expectedSize,
                (received, total) =>
                {
                    WriteProgress(installDir, version, build, received, total, "Downloading");
                    if (total is > 0)
                    {
                        var pct = received * 100.0 / total.Value;
                        Console.Write($"\r  {received / 1048576.0:0.0} / {total.Value / 1048576.0:0.0} MB ({pct:0.0}%)   ");
                    }
                    else
                    {
                        Console.Write($"\r  {received / 1048576.0:0.0} MB   ");
                    }
                });
            Console.WriteLine();

            if (!File.Exists(partialZip) || new FileInfo(partialZip).Length < 1024)
            {
                throw new InvalidOperationException(
                    "Download produced an empty or tiny file. The URL may be wrong or the release zip is missing on the web server.");
            }

            using (var probe = File.OpenRead(partialZip))
            {
                var b = probe.ReadByte();
                if (b == '<' || b == '{')
                {
                    throw new InvalidOperationException(
                        "Server returned a web page instead of the zip. Confirm the release file exists at the download URL.");
                }
            }

            Console.WriteLine("Verifying SHA-256...");
            var hash = ComputeSha256(partialZip);
            if (!hash.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(partialZip); } catch { }
                throw new InvalidOperationException($"SHA-256 mismatch. Expected {sha256}, got {hash}");
            }

            Console.WriteLine("SHA-256 verified.");

            if (Directory.Exists(targetDir))
                Directory.Delete(targetDir, true);
            Directory.CreateDirectory(tempExtract);
            System.IO.Compression.ZipFile.ExtractToDirectory(partialZip, tempExtract);

            var sourceDir = tempExtract;
            var children = Directory.GetDirectories(tempExtract);
            if (children.Length == 1 && !File.Exists(Path.Combine(tempExtract, ExeName)))
                sourceDir = children[0];

            Directory.CreateDirectory(targetDir);
            CopyDirectory(sourceDir, targetDir);

            if (!File.Exists(Path.Combine(targetDir, ExeName)))
            {
                throw new InvalidOperationException("Downloaded package does not contain mt_softs.exe");
            }

            WritePending(installDir, folder, version, build, sha256);
            try { File.Delete(partialZip); } catch { }
            ClearProgress(installDir);
            WriteResult(installDir, ok: true, error: null);
            Console.WriteLine($"Ready for restart: {folder}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            WriteProgress(installDir, version, build, File.Exists(partialZip) ? new FileInfo(partialZip).Length : 0, expectedSize > 0 ? expectedSize : null, "Failed");
            WriteResult(installDir, ok: false, error: ex.Message);
            return 1;
        }
        finally
        {
            try { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, true); } catch { }
        }
    }

    private static void DownloadFileResumable(
        string url,
        string destPath,
        long expectedSize,
        Action<long, long?> progress)
    {
        var uri = AddCacheBust(url);

        using var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.None,
        };
        using var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MTUpdater/1.1");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/zip,application/octet-stream,*/*");

        Exception? last = null;
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var existing = File.Exists(destPath) ? new FileInfo(destPath).Length : 0;
            if (expectedSize > 0 && existing > expectedSize)
            {
                try { File.Delete(destPath); } catch { }
                existing = 0;
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                if (existing > 0)
                    req.Headers.Range = new RangeHeaderValue(existing, null);

                using var cts = new CancellationTokenSource();
                using var resp = client.Send(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);

                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    if (expectedSize > 0 && existing >= expectedSize) return;
                    try { File.Delete(destPath); } catch { }
                    continue;
                }

                if ((int)resp.StatusCode >= 400)
                {
                    throw new InvalidOperationException(
                        $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase} from {uri}");
                }

                var media = resp.Content.Headers.ContentType?.MediaType ?? "";
                if (media.Contains("html", StringComparison.OrdinalIgnoreCase) ||
                    media.Contains("json", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Server returned {media} instead of a zip. Check that the release file is on the web server.");
                }

                var isPartial = resp.StatusCode == HttpStatusCode.PartialContent;
                if (!isPartial && existing > 0)
                {
                    Console.WriteLine("Server does not support resume; restarting download.");
                    existing = 0;
                }

                var contentLength = resp.Content.Headers.ContentLength;
                long? fullSize = isPartial
                    ? resp.Content.Headers.ContentRange?.Length ??
                      (contentLength.HasValue ? existing + contentLength.Value : null)
                    : contentLength;
                if (fullSize is null && expectedSize > 0) fullSize = expectedSize;

                using var input = resp.Content.ReadAsStream(cts.Token);
                using var output = new FileStream(
                    destPath,
                    existing > 0 && isPartial ? FileMode.Append : FileMode.Create,
                    FileAccess.Write,
                    FileShare.Read);

                var buffer = new byte[64 * 1024];
                long received = existing > 0 && isPartial ? existing : 0;
                var lastReadAt = DateTime.UtcNow;
                using var watchdog = new Timer(
                    _ =>
                    {
                        if ((DateTime.UtcNow - lastReadAt).TotalSeconds > StallSeconds)
                        {
                            try { cts.Cancel(); } catch { }
                        }
                    },
                    null,
                    TimeSpan.FromSeconds(5),
                    TimeSpan.FromSeconds(5));

                progress(received, fullSize);

                while (true)
                {
                    var n = input.Read(buffer, 0, buffer.Length);
                    if (n <= 0) break;
                    output.Write(buffer, 0, n);
                    received += n;
                    lastReadAt = DateTime.UtcNow;
                    progress(received, fullSize);
                }

                output.Flush();

                if (fullSize is > 0 && received < fullSize.Value)
                {
                    throw new IOException($"Incomplete download ({received}/{fullSize.Value} bytes).");
                }

                return;
            }
            catch (Exception ex) when (attempt < MaxAttempts)
            {
                last = ex;
                var delay = Math.Min(60, 3 * attempt);
                Console.WriteLine();
                Console.WriteLine($"Attempt {attempt}/{MaxAttempts} failed: {ex.Message}");
                Console.WriteLine($"Resuming in {delay}s...");
                Thread.Sleep(TimeSpan.FromSeconds(delay));
            }
        }

        throw last ?? new InvalidOperationException("Download failed after many retries.");
    }

    private static string AddCacheBust(string url)
    {
        var sep = url.Contains('?') ? '&' : '?';
        return $"{url}{sep}mt={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
    }

    private static void WritePending(string installDir, string folder, string version, int build, string sha256)
    {
        var pending = new PendingUpdateState
        {
            FolderName = folder,
            AppVersion = version,
            BuildNumber = build,
            Sha256 = sha256,
            DownloadedAt = DateTime.UtcNow,
        };
        var path = Path.Combine(installDir, PendingUpdateFile);
        WriteJsonAtomic(path, pending);
    }

    private static void WriteProgress(
        string installDir,
        string version,
        int build,
        long bytesReceived,
        long? totalBytes,
        string status)
    {
        try
        {
            WriteJsonAtomic(Path.Combine(installDir, ProgressFile), new
            {
                status,
                appVersion = version,
                buildNumber = build,
                bytesReceived,
                totalBytes,
                updatedAt = DateTime.UtcNow,
            });
        }
        catch { }
    }

    private static void ClearProgress(string installDir)
    {
        try { File.Delete(Path.Combine(installDir, ProgressFile)); } catch { }
    }

    private static void WriteResult(string installDir, bool ok, string? error, bool alreadyRunning = false)
    {
        try
        {
            WriteJsonAtomic(Path.Combine(installDir, ResultFile), new
            {
                ok,
                error,
                alreadyRunning,
                finishedAt = DateTime.UtcNow,
            });
        }
        catch { }
    }

    private static void WriteJsonAtomic(string path, object obj)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(obj, new JsonSerializerOptions { WriteIndented = true }));
        File.Copy(tmp, path, true);
        try { File.Delete(tmp); } catch { }
    }

    private static int Apply(string installDir)
    {
        var pendingPath = Path.Combine(installDir, PendingUpdateFile);
        if (!File.Exists(pendingPath))
        {
            Console.WriteLine("No pending update.");
            return 0;
        }

        var pending = JsonSerializer.Deserialize<PendingUpdateState>(File.ReadAllText(pendingPath));
        if (pending == null || string.IsNullOrWhiteSpace(pending.FolderName))
        {
            Console.Error.WriteLine("Invalid pending_update.json");
            return 1;
        }

        var newDir = VersionPath(installDir, pending.FolderName);
        var newExe = Path.Combine(newDir, ExeName);
        if (!File.Exists(newExe))
        {
            Console.Error.WriteLine($"Target version missing: {newDir}");
            return 1;
        }

        var active = LoadActive(installDir);
        var previous = active.Active;
        if (previous == pending.FolderName)
        {
            File.Delete(pendingPath);
            return 0;
        }

        active.Previous = previous;
        active.Active = pending.FolderName;
        active.AppVersion = pending.AppVersion;
        active.BuildNumber = pending.BuildNumber;
        active.SwitchedAt = DateTime.UtcNow;
        SaveActive(installDir, active);
        File.Delete(pendingPath);
        PromoteUpdaterFromFolder(installDir, newDir);

        Console.WriteLine($"Switched active version to {pending.FolderName} (previous: {previous ?? "none"})");
        return 0;
    }

    /// <summary>
    /// Copy the updater next to the new POS build up to the install root so the
    /// next download uses the improved downloader (root MTUpdater.exe is otherwise stale).
    /// </summary>
    private static void PromoteUpdaterFromActive(string installDir)
    {
        var active = LoadActive(installDir);
        if (string.IsNullOrWhiteSpace(active.Active) || active.Active == ".") return;
        PromoteUpdaterFromFolder(installDir, VersionPath(installDir, active.Active));
    }

    private static void PromoteUpdaterFromFolder(string installDir, string versionDir)
    {
        var src = Path.Combine(versionDir, "MTUpdater.exe");
        var dest = Path.Combine(installDir, "MTUpdater.exe");
        if (!File.Exists(src)) return;
        if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            File.Copy(src, dest, true);
        }
        catch
        {
            // Root updater is in use (this process). Stage for next launch via a sibling name.
            try { File.Copy(src, dest + ".new", true); } catch { }
        }
    }

    private static int Status(string installDir)
    {
        var active = LoadActive(installDir);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            active.Active,
            active.Previous,
            active.AppVersion,
            active.BuildNumber,
            pending = File.Exists(Path.Combine(installDir, PendingUpdateFile)),
        }, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    private static string ComputeSha256(string filePath)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        var hash = sha.ComputeHash(stream);
        return Convert.ToHexString(hash);
    }

    private static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(source))
        {
            var name = Path.GetFileName(file);
            File.Copy(file, Path.Combine(dest, name), true);
        }
        foreach (var dir in Directory.GetDirectories(source))
        {
            CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
        }
    }
}

internal sealed class ActiveVersionState
{
    public string Active { get; set; } = ".";
    public string? Previous { get; set; }
    public string? AppVersion { get; set; }
    public int? BuildNumber { get; set; }
    public DateTime? SwitchedAt { get; set; }
}

internal sealed class PendingUpdateState
{
    public string FolderName { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public int BuildNumber { get; set; }
    public string Sha256 { get; set; } = "";
    public DateTime DownloadedAt { get; set; }
}
