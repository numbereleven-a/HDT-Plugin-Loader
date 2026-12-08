using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace HdtPluginLoader.Core
{
    public sealed class HdtUpdateCheckInfo
    {
        public bool UpdateAvailable { get; set; }
        public Version InstalledVersion { get; set; }
        public string InstalledVersionText { get; set; } = string.Empty;
        public Version LatestVersion { get; set; }
        public string LatestVersionText { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public string ExpectedSha256 { get; set; } = string.Empty;
        public long ExpectedSize { get; set; }
        public string HdtRootDir { get; set; } = string.Empty;
        public string PackagesDir { get; set; } = string.Empty;
        public string UpdateExePath { get; set; } = string.Empty;
        public string LocalPackagePath { get; set; } = string.Empty;
        public bool AlreadyDownloaded { get; set; }
    }

    public sealed class HdtUpdateProgress
    {
        public bool IsApplying { get; set; }
        public long BytesDownloaded { get; set; }
        public long TotalBytes { get; set; }
        public double? Percent => TotalBytes > 0 ? Math.Min(100.0, BytesDownloaded * 100.0 / TotalBytes) : (double?)null;
    }

    public sealed class HdtApplyUpdateResult
    {
        public bool Success { get; set; }
        public bool Cancelled { get; set; }
        public string Error { get; set; } = string.Empty;
    }

    public static class HdtUpdateService
    {
        public const string DefaultFeedUrl = "https://github.com/HearthSim/HDT-Releases/releases/latest/download/releases.win.json";
        private const string DownloadBaseUrl = "https://github.com/HearthSim/HDT-Releases/releases/download/v";
        private const string PackageId = "HearthstoneDeckTracker";
        private static readonly TimeSpan DefaultCheckTimeout = TimeSpan.FromMilliseconds(2500);
        private static readonly Regex FullPackageFileRegex = new Regex(
            @"^HearthstoneDeckTracker-(\d+(?:\.\d+){1,3})-full\.nupkg$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        [DataContract]
        private sealed class VelopackFeedDto
        {
            [DataMember(Name = "Assets")]
            public List<VelopackAssetDto> Assets { get; set; }
        }

        [DataContract]
        internal sealed class VelopackAssetDto
        {
            [DataMember(Name = "PackageId")]
            public string PackageId { get; set; }

            [DataMember(Name = "Version")]
            public string Version { get; set; }

            [DataMember(Name = "Type")]
            public string Type { get; set; }

            [DataMember(Name = "FileName")]
            public string FileName { get; set; }

            [DataMember(Name = "SHA256")]
            public string Sha256 { get; set; }

            [DataMember(Name = "Size")]
            public long Size { get; set; }
        }

        public static bool TryGetVelopackLayout(string hdtExePath, out string hdtRootDir, out string updateExePath, out string packagesDir)
        {
            hdtRootDir = string.Empty;
            updateExePath = string.Empty;
            packagesDir = string.Empty;

            if (string.IsNullOrWhiteSpace(hdtExePath))
                return false;

            try
            {
                var exeDir = Path.GetDirectoryName(Path.GetFullPath(hdtExePath.Trim()));
                if (string.IsNullOrEmpty(exeDir))
                    return false;

                var parentDir = Path.GetDirectoryName(exeDir);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    var parentUpdater = Path.Combine(parentDir, "Update.exe");
                    if (File.Exists(parentUpdater))
                    {
                        hdtRootDir = parentDir;
                        updateExePath = parentUpdater;
                        packagesDir = Path.Combine(parentDir, "packages");
                        return true;
                    }
                }

                var siblingUpdater = Path.Combine(exeDir, "Update.exe");
                if (File.Exists(siblingUpdater))
                {
                    hdtRootDir = exeDir;
                    updateExePath = siblingUpdater;
                    packagesDir = Path.Combine(exeDir, "packages");
                    return true;
                }
            }
            catch
            {
                // Ignore invalid path syntax.
            }

            return false;
        }

        public static bool TryReadInstalledVersion(string hdtExePath, out Version version, out string rawVersion)
        {
            version = null;
            rawVersion = string.Empty;

            if (string.IsNullOrWhiteSpace(hdtExePath))
                return false;

            try
            {
                var exeDir = Path.GetDirectoryName(Path.GetFullPath(hdtExePath.Trim()));
                if (!string.IsNullOrEmpty(exeDir))
                {
                    var sqVersionPath = Path.Combine(exeDir, "sq.version");
                    if (File.Exists(sqVersionPath))
                    {
                        var doc = XDocument.Load(sqVersionPath);
                        var verEl = doc.Descendants().FirstOrDefault(e =>
                            string.Equals(e.Name.LocalName, "version", StringComparison.OrdinalIgnoreCase));
                        var text = verEl?.Value?.Trim();
                        if (!string.IsNullOrEmpty(text) && UpdateChecker.TryParseVersion(text, out var sqVer))
                        {
                            version = sqVer;
                            rawVersion = text;
                            return true;
                        }
                    }
                }

                if (File.Exists(hdtExePath))
                {
                    var vi = FileVersionInfo.GetVersionInfo(hdtExePath);
                    var candidate = !string.IsNullOrWhiteSpace(vi.ProductVersion)
                        ? vi.ProductVersion.Trim()
                        : (vi.FileVersion ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(candidate) && UpdateChecker.TryParseVersion(candidate, out var exeVer))
                    {
                        version = exeVer;
                        rawVersion = candidate;
                        return true;
                    }
                }
            }
            catch
            {
                // Fall back to unknown installed version.
            }

            return false;
        }

        public static async Task<HdtUpdateCheckInfo> CheckForUpdateAsync(
            string hdtExePath,
            string feedUrl = DefaultFeedUrl,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            var info = new HdtUpdateCheckInfo();
            if (!TryGetVelopackLayout(hdtExePath, out var hdtRootDir, out var updateExePath, out var packagesDir))
                return info;

            if (!TryReadInstalledVersion(hdtExePath, out var installedVer, out var installedText))
                return info;

            info.InstalledVersion = installedVer;
            info.InstalledVersionText = installedText;
            info.HdtRootDir = hdtRootDir;
            info.UpdateExePath = updateExePath;
            info.PackagesDir = packagesDir;

            // 1. Check local packages\ for any already-downloaded full package newer than installed.
            var localBest = FindLatestLocalFullPackage(packagesDir);

            // 2. Check remote Velopack releases.win.json (best-effort with short timeout).
            VelopackAssetDto remoteBest = null;
            Version remoteVer = null;
            if (!string.IsNullOrWhiteSpace(feedUrl))
            {
                try
                {
                    using (var client = new HttpClient { Timeout = timeout ?? DefaultCheckTimeout })
                    {
                        client.DefaultRequestHeaders.UserAgent.ParseAdd("HDT-Plugin-Loader");
                        using (var resp = await client.GetAsync(feedUrl, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false))
                        {
                            if (resp.IsSuccessStatusCode)
                            {
                                var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                remoteBest = ParseLatestFullAssetFromFeed(json, out remoteVer);
                            }
                        }
                    }
                }
                catch
                {
                    // Offline or slow network: fall back silently to local package check (or normal launch).
                }
            }

            // Pick the newest candidate strictly greater than InstalledVersion.
            var useRemote = remoteBest != null && remoteVer != null && remoteVer > installedVer
                && (localBest == null || remoteVer >= localBest.Version);

            if (useRemote)
            {
                info.UpdateAvailable = true;
                info.LatestVersion = remoteVer;
                info.LatestVersionText = remoteBest.Version.Trim();
                info.FileName = Path.GetFileName(remoteBest.FileName.Trim());
                info.ExpectedSha256 = (remoteBest.Sha256 ?? string.Empty).Trim();
                info.ExpectedSize = remoteBest.Size;
                info.DownloadUrl = BuildAssetDownloadUrl(info.LatestVersionText, info.FileName);
                info.LocalPackagePath = Path.Combine(packagesDir, info.FileName);
                info.AlreadyDownloaded = IsLocalPackageValid(info.LocalPackagePath, info.ExpectedSha256, info.ExpectedSize);
                return info;
            }

            if (localBest != null && localBest.Version > installedVer)
            {
                info.UpdateAvailable = true;
                info.LatestVersion = localBest.Version;
                info.LatestVersionText = localBest.VersionText;
                info.FileName = Path.GetFileName(localBest.Path);
                info.ExpectedSize = localBest.Size;
                info.LocalPackagePath = localBest.Path;
                info.AlreadyDownloaded = true;
            }

            return info;
        }

        public static async Task<HdtApplyUpdateResult> DownloadAndApplyUpdateAsync(
            HdtUpdateCheckInfo update,
            Action<HdtUpdateProgress> onProgress,
            CancellationToken downloadCancellationToken)
        {
            if (update == null || !update.UpdateAvailable)
                return new HdtApplyUpdateResult { Success = false, Error = "No HDT update is available." };

            if (string.IsNullOrWhiteSpace(update.UpdateExePath) || !File.Exists(update.UpdateExePath))
                return new HdtApplyUpdateResult { Success = false, Error = "HDT Update.exe was not found." };

            var targetPackagePath = !string.IsNullOrWhiteSpace(update.LocalPackagePath)
                ? update.LocalPackagePath
                : Path.Combine(update.PackagesDir, update.FileName);

            try
            {
                Directory.CreateDirectory(update.PackagesDir);

                if (!IsLocalPackageValid(targetPackagePath, update.ExpectedSha256, update.ExpectedSize))
                {
                    if (string.IsNullOrWhiteSpace(update.DownloadUrl) || !UpdateChecker.IsSafeReleaseUrl(update.DownloadUrl))
                        return new HdtApplyUpdateResult { Success = false, Error = "Invalid HDT update download URL." };

                    await DownloadPackageAsync(
                        update.DownloadUrl,
                        targetPackagePath,
                        update.ExpectedSha256,
                        update.ExpectedSize,
                        onProgress,
                        downloadCancellationToken).ConfigureAwait(false);
                }

                downloadCancellationToken.ThrowIfCancellationRequested();

                // Notify UI that Update.exe apply is starting (non-cancellable to avoid corrupting current\).
                ReportProgress(onProgress, new HdtUpdateProgress
                {
                    IsApplying = true,
                    BytesDownloaded = update.ExpectedSize,
                    TotalBytes = update.ExpectedSize
                });

                var applyExitCode = await RunVelopackApplyAsync(update.UpdateExePath, update.HdtRootDir, update.PackagesDir, targetPackagePath)
                    .ConfigureAwait(false);

                if (applyExitCode != 0)
                {
                    return new HdtApplyUpdateResult
                    {
                        Success = false,
                        Error = "HDT Update.exe exited with code " + applyExitCode + "."
                    };
                }

                return new HdtApplyUpdateResult { Success = true };
            }
            catch (OperationCanceledException)
            {
                return new HdtApplyUpdateResult { Success = false, Cancelled = true };
            }
            catch (Exception ex)
            {
                return new HdtApplyUpdateResult { Success = false, Error = ex.Message };
            }
        }

        internal static VelopackAssetDto ParseLatestFullAssetFromFeed(string json, out Version bestVersion)
        {
            bestVersion = null;
            if (string.IsNullOrWhiteSpace(json))
                return null;

            VelopackFeedDto feed;
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                var ser = new DataContractJsonSerializer(typeof(VelopackFeedDto));
                feed = ser.ReadObject(ms) as VelopackFeedDto;
            }

            if (feed?.Assets == null || feed.Assets.Count == 0)
                return null;

            VelopackAssetDto best = null;
            for (var i = 0; i < feed.Assets.Count; i++)
            {
                var asset = feed.Assets[i];
                if (asset == null)
                    continue;
                if (!string.Equals(asset.PackageId, PackageId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.Equals(asset.Type, "Full", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.IsNullOrWhiteSpace(asset.FileName) || string.IsNullOrWhiteSpace(asset.Version))
                    continue;
                if (!UpdateChecker.TryParseVersion(asset.Version, out var parsedVer))
                    continue;

                if (bestVersion == null || parsedVer > bestVersion)
                {
                    bestVersion = parsedVer;
                    best = asset;
                }
            }

            return best;
        }

        internal static string BuildAssetDownloadUrl(string rawVersion, string fileName)
        {
            var cleanVer = (rawVersion ?? string.Empty).Trim().TrimStart('v', 'V');
            var cleanFile = Path.GetFileName((fileName ?? string.Empty).Trim());
            return DownloadBaseUrl + cleanVer + "/" + cleanFile;
        }

        private sealed class LocalPackageCandidate
        {
            public string Path;
            public Version Version;
            public string VersionText;
            public long Size;
        }

        private static LocalPackageCandidate FindLatestLocalFullPackage(string packagesDir)
        {
            if (string.IsNullOrWhiteSpace(packagesDir) || !Directory.Exists(packagesDir))
                return null;

            LocalPackageCandidate best = null;
            try
            {
                foreach (var file in Directory.GetFiles(packagesDir, "HearthstoneDeckTracker-*-full.nupkg", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(file);
                    var match = FullPackageFileRegex.Match(name);
                    if (!match.Success)
                        continue;

                    var verText = match.Groups[1].Value;
                    if (!UpdateChecker.TryParseVersion(verText, out var ver))
                        continue;

                    var fi = new FileInfo(file);
                    if (fi.Length <= 0)
                        continue;

                    if (best == null || ver > best.Version)
                    {
                        best = new LocalPackageCandidate
                        {
                            Path = file,
                            Version = ver,
                            VersionText = verText,
                            Size = fi.Length
                        };
                    }
                }
            }
            catch
            {
                // Ignore directory scan errors.
            }

            return best;
        }

        private static async Task DownloadPackageAsync(
            string url,
            string targetPath,
            string expectedSha256,
            long expectedSize,
            Action<HdtUpdateProgress> onProgress,
            CancellationToken cancellationToken)
        {
            var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".downloading";
            try
            {
                using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("HDT-Plugin-Loader");
                    using (var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        var totalBytes = resp.Content.Headers.ContentLength ?? expectedSize;

                        using (var netStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                        using (var sha = SHA256.Create())
                        {
                            var buffer = new byte[81920];
                            long downloaded = 0;
                            var lastReport = DateTime.MinValue;

                            while (true)
                            {
                                var read = await netStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                                if (read <= 0)
                                    break;

                                await fs.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
                                sha.TransformBlock(buffer, 0, read, null, 0);
                                downloaded += read;

                                var now = DateTime.UtcNow;
                                if ((now - lastReport).TotalMilliseconds >= 80 || downloaded == totalBytes)
                                {
                                    lastReport = now;
                                    ReportProgress(onProgress, new HdtUpdateProgress
                                    {
                                        IsApplying = false,
                                        BytesDownloaded = downloaded,
                                        TotalBytes = totalBytes
                                    });
                                }
                            }

                            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

                            if (expectedSize > 0 && downloaded != expectedSize)
                                throw new InvalidDataException("Downloaded HDT update package size mismatch.");

                            if (!string.IsNullOrWhiteSpace(expectedSha256))
                            {
                                var actualHash = BytesToHex(sha.Hash);
                                if (!string.Equals(actualHash, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidDataException("Downloaded HDT update package failed SHA-256 verification.");
                            }
                        }
                    }
                }

                if (File.Exists(targetPath))
                    File.Replace(tempPath, targetPath, null);
                else
                    File.Move(tempPath, targetPath);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }

        private static Task<int> RunVelopackApplyAsync(string updateExePath, string hdtRootDir, string packagesDir, string packagePath)
        {
            return Task.Run(() =>
            {
                var args = string.Format(
                    "apply --silent --norestart --package \"{0}\" --rootDir \"{1}\" --packageDir \"{2}\"",
                    packagePath,
                    hdtRootDir,
                    packagesDir);

                var psi = new ProcessStartInfo
                {
                    FileName = updateExePath,
                    Arguments = args,
                    WorkingDirectory = hdtRootDir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using (var proc = Process.Start(psi))
                {
                    if (proc == null)
                        throw new InvalidOperationException("Failed to start HDT Update.exe.");

                    if (!proc.WaitForExit((int)TimeSpan.FromMinutes(3).TotalMilliseconds))
                        throw new TimeoutException("HDT Update.exe did not finish within 3 minutes.");

                    return proc.ExitCode;
                }
            });
        }

        internal static bool IsLocalPackageValid(string path, string expectedSha256, long expectedSize)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return false;

            try
            {
                var fi = new FileInfo(path);
                if (fi.Length <= 0)
                    return false;

                if (expectedSize > 0 && fi.Length != expectedSize)
                    return false;

                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    using (var sha = SHA256.Create())
                    using (var fs = File.OpenRead(path))
                    {
                        var actual = BytesToHex(sha.ComputeHash(fs));
                        return string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string BytesToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            for (var i = 0; i < bytes.Length; i++)
                sb.Append(bytes[i].ToString("X2"));
            return sb.ToString();
        }

        private static void ReportProgress(Action<HdtUpdateProgress> callback, HdtUpdateProgress progress)
        {
            try
            {
                callback?.Invoke(progress);
            }
            catch
            {
                // UI callback errors must not break update pipeline.
            }
        }
    }
}
