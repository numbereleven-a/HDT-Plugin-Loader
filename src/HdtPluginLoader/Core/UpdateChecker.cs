using System;
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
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

        [DataContract]
        private sealed class GitHubLatestReleaseDto
        {
            [DataMember(Name = "tag_name")]
            public string TagName { get; set; }

            [DataMember(Name = "html_url")]
            public string HtmlUrl { get; set; }
        }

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

                    return ParseLatestReleaseJson(json, currentVersion, repo);
                }
            }
            catch
            {
                // Update checks are strictly best-effort and silent when offline.
            }

            return result;
        }

        internal static UpdateCheckResult ParseLatestReleaseJson(string json, Version currentVersion, string repo = DefaultRepo)
        {
            var result = new UpdateCheckResult();
            if (string.IsNullOrWhiteSpace(json) || currentVersion == null)
                return result;

            GitHubLatestReleaseDto dto;
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            {
                var ser = new DataContractJsonSerializer(typeof(GitHubLatestReleaseDto));
                dto = ser.ReadObject(ms) as GitHubLatestReleaseDto;
            }

            var tag = dto?.TagName?.Trim();
            if (string.IsNullOrEmpty(tag) || !TryParseVersion(tag, out var latest))
                return result;

            if (latest > NormalizeVersion(currentVersion))
            {
                var fallbackUrl = "https://github.com/" + repo + "/releases/latest";
                result.UpdateAvailable = true;
                result.LatestVersion = tag;
                result.ReleaseUrl = IsSafeReleaseUrl(dto.HtmlUrl) ? dto.HtmlUrl.Trim() : fallbackUrl;
            }

            return result;
        }

        public static bool IsSafeReleaseUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return false;

            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
                return false;

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;

            return string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase);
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
