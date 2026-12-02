using System;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace HdtPluginLoader.Core
{
    public sealed class UpdateCheckResult
    {
        public bool UpdateAvailable { get; set; }
        public string LatestVersion { get; set; } = string.Empty;
        public string ReleaseUrl { get; set; } = string.Empty;
    }

    public static class UpdateChecker
    {
        private const string DefaultRepo = "numbereleven-a/HDT-Plugin-Loader";

        public static async Task<UpdateCheckResult> CheckLatestAsync(Version currentVersion, string repo = DefaultRepo)
        {
            var result = new UpdateCheckResult();
            if (currentVersion == null || string.IsNullOrWhiteSpace(repo))
                return result;

            try
            {
                using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("HDT-Plugin-Loader/" + currentVersion);
                    var json = await client.GetStringAsync("https://api.github.com/repos/" + repo + "/releases/latest")
                        .ConfigureAwait(false);

                    var tagMatch = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"");
                    if (!tagMatch.Success)
                        return result;

                    var tag = tagMatch.Groups[1].Value.Trim();
                    if (!TryParseVersion(tag, out var latest))
                        return result;

                    if (latest > NormalizeVersion(currentVersion))
                    {
                        var urlMatch = Regex.Match(json, "\"html_url\"\\s*:\\s*\"([^\"]+)\"");
                        result.UpdateAvailable = true;
                        result.LatestVersion = tag;
                        result.ReleaseUrl = urlMatch.Success
                            ? urlMatch.Groups[1].Value
                            : "https://github.com/" + repo + "/releases/latest";
                    }
                }
            }
            catch
            {
                // Update checks are strictly best-effort and silent when offline.
            }

            return result;
        }

        public static bool TryParseVersion(string raw, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            var match = Regex.Match(raw.Trim(), @"(\d+(?:\.\d+){1,3})");
            if (!match.Success)
                return false;

            if (!Version.TryParse(match.Groups[1].Value, out var parsed))
                return false;

            version = NormalizeVersion(parsed);
            return true;
        }

        private static Version NormalizeVersion(Version v)
        {
            return new Version(
                Math.Max(0, v.Major),
                Math.Max(0, v.Minor),
                Math.Max(0, v.Build),
                Math.Max(0, v.Revision));
        }
    }
}
