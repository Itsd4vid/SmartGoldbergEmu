using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.Helpers;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;
using SmartGoldbergEmu.Tests.TestSupport;
using Xunit;

namespace SmartGoldbergEmu.Tests
{
    [Collection("StaticServiceHooks")]
    public sealed class LauncherUpdateSourceTests
    {
        private const string SampleSha256Hex =
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        [Theory]
        [InlineData("https://github.com/Itsd4vid/SmartGoldbergEmu/releases/download/v1.0.0/SmartGoldbergEmu-1.0.0.zip", null, true)]
        [InlineData("https://objects.githubusercontent.com/github-production-release-asset/1/SmartGoldbergEmu-1.0.0.zip", "", true)]
        [InlineData("http://10.147.20.1:8080/api/launcher/asset/SmartGoldbergEmu-1.0.0.zip", "http://10.147.20.1:8080", true)]
        [InlineData("http://10.147.20.1:8080/api/downloads/SmartGoldbergEmu-1.0.0.zip", "10.147.20.1:8080", true)]
        [InlineData("https://HUB.EXAMPLE.ORG/api/launcher/SmartGoldbergEmu-1.0.0.zip", "https://hub.example.org/subpath/", true)]
        [InlineData("http://hub.example.org:80/api/launcher/a.zip", "http://hub.example.org", true)]
        [InlineData("http://10.147.20.2:8080/api/launcher/SmartGoldbergEmu-1.0.0.zip", "http://10.147.20.1:8080", false)]
        [InlineData("http://10.147.20.1:9090/api/launcher/SmartGoldbergEmu-1.0.0.zip", "http://10.147.20.1:8080", false)]
        [InlineData("https://10.147.20.1:8080/api/launcher/SmartGoldbergEmu-1.0.0.zip", "http://10.147.20.1:8080", false)]
        [InlineData("http://10.147.20.1:8080/api/modpacks/SmartGoldbergEmu-1.0.0.zip", "http://10.147.20.1:8080", false)]
        [InlineData("http://10.147.20.1:8080/api/launcher/../secret.zip", "http://10.147.20.1:8080", false)]
        [InlineData("http://user@10.147.20.1:8080/api/launcher/a.zip", "http://10.147.20.1:8080", false)]
        [InlineData("http://10.147.20.1:8080/api/launcher/a.zip", "", false)]
        [InlineData("file:///C:/temp/SmartGoldbergEmu-1.0.0.zip", "http://10.147.20.1:8080", false)]
        public void IsTrustedLauncherDownloadUrl_validates_github_and_friend_hub_origins_and_paths(
            string url,
            string configuredHubUrl,
            bool expected)
        {
            Assert.Equal(expected, PathValidationHelper.IsTrustedLauncherDownloadUrl(url, configuredHubUrl));
        }

        [Fact]
        public void EnsureTrustedLauncherDownloadUrl_allows_matching_hub_and_throws_on_mismatch()
        {
            ReleaseAssetIntegrityHelper.EnsureTrustedLauncherDownloadUrl(
                "http://10.147.20.1:8080/api/launcher/asset/SmartGoldbergEmu-1.0.0.zip",
                "http://10.147.20.1:8080");

            Assert.Throws<InvalidOperationException>(() =>
                ReleaseAssetIntegrityHelper.EnsureTrustedLauncherDownloadUrl(
                    "http://10.147.20.99:8080/api/launcher/asset/SmartGoldbergEmu-1.0.0.zip",
                    "http://10.147.20.1:8080"));
        }

        [Fact]
        public void TryParseLatestReleaseJson_accepts_proxied_friend_hub_release_with_sha256_digest()
        {
            const string hubUrl = "http://10.147.20.1:8080";
            string json = BuildReleaseJson(
                "v99.0.0",
                "Proxied notes",
                "SmartGoldbergEmu-99.0.0.zip",
                hubUrl + "/api/launcher/asset/SmartGoldbergEmu-99.0.0.zip",
                "sha256:" + SampleSha256Hex);

            var result = new UpdateCheckResult();
            bool parsed = LauncherUpdateService.TryParseLatestReleaseJson(
                json,
                result,
                requireDownloadAsset: true,
                configuredFriendHubUrl: hubUrl);

            Assert.True(parsed);
            Assert.Equal("v99.0.0", result.LatestVersion);
            Assert.Equal(hubUrl + "/api/launcher/asset/SmartGoldbergEmu-99.0.0.zip", result.DownloadUrl);
            Assert.Equal(SampleSha256Hex, result.ExpectedSha256Hex);
        }

        [Fact]
        public void TryParseLatestReleaseJson_rejects_proxied_release_missing_sha256_digest()
        {
            const string hubUrl = "http://10.147.20.1:8080";
            string json = BuildReleaseJson(
                "v99.0.0",
                "Proxied notes",
                "SmartGoldbergEmu-99.0.0.zip",
                hubUrl + "/api/launcher/asset/SmartGoldbergEmu-99.0.0.zip",
                digest: null);

            var result = new UpdateCheckResult();
            bool parsed = LauncherUpdateService.TryParseLatestReleaseJson(
                json,
                result,
                requireDownloadAsset: true,
                configuredFriendHubUrl: hubUrl);

            Assert.False(parsed);
            Assert.Null(result.DownloadUrl);
            Assert.Null(result.ExpectedSha256Hex);
        }

        [Fact]
        public void TryParseLatestReleaseJson_rejects_proxied_release_with_untrusted_origin()
        {
            string json = BuildReleaseJson(
                "v99.0.0",
                "Proxied notes",
                "SmartGoldbergEmu-99.0.0.zip",
                "http://evil.example:8080/api/launcher/asset/SmartGoldbergEmu-99.0.0.zip",
                "sha256:" + SampleSha256Hex);

            var result = new UpdateCheckResult();
            bool parsed = LauncherUpdateService.TryParseLatestReleaseJson(
                json,
                result,
                requireDownloadAsset: true,
                configuredFriendHubUrl: "http://10.147.20.1:8080");

            Assert.False(parsed);
            Assert.Null(result.DownloadUrl);
        }

        [Fact]
        public async Task CheckForUpdatesAsync_prefers_friend_hub_when_configured_and_valid()
        {
            using (var scope = new ServiceLocatorTestScope("sge-upd-hub-"))
            using (var httpScope = new HttpServiceTestScope())
            {
                scope.WriteConfig(
                    "[application]\r\n" +
                    "friend_hub_url=http://10.147.20.1:8080/\r\n");

                string hubReleaseUrl = "http://10.147.20.1:8080/api/launcher/latest";
                string hubDownloadUrl = "http://10.147.20.1:8080/api/launcher/asset/SmartGoldbergEmu-99.1.0.zip";
                httpScope.HttpService.SetJsonResponse(
                    hubReleaseUrl,
                    BuildReleaseJson(
                        "v99.1.0",
                        "From hub",
                        "SmartGoldbergEmu-99.1.0.zip",
                        hubDownloadUrl,
                        "sha256:" + SampleSha256Hex));

                UpdateCheckResult result = await LauncherUpdateService.CheckForUpdatesAsync(isStartup: false);

                Assert.True(result.Success);
                Assert.True(result.UpdateAvailable);
                Assert.Equal("v99.1.0", result.LatestVersion);
                Assert.Equal(hubDownloadUrl, result.DownloadUrl);
                Assert.Equal(SampleSha256Hex, result.ExpectedSha256Hex);
            }
        }

        [Fact]
        public async Task CheckForUpdatesAsync_falls_back_to_github_when_friend_hub_returns_404()
        {
            using (var scope = new ServiceLocatorTestScope("sge-upd-fallback-404-"))
            using (var httpScope = new HttpServiceTestScope())
            {
                const string githubApiOverride = "https://api.github.com/repos/Itsd4vid/SmartGoldbergEmu/releases/latest";
                scope.WriteConfig(
                    "[application]\r\n" +
                    "friend_hub_url=http://10.147.20.1:8080\r\n" +
                    "launcher_update_api_url=" + githubApiOverride + "\r\n");

                httpScope.HttpService.SetJsonResponse(
                    "http://10.147.20.1:8080/api/launcher/latest",
                    "{\"error\":\"not found\"}",
                    HttpStatusCode.NotFound);

                const string githubDownloadUrl =
                    "https://github.com/Itsd4vid/SmartGoldbergEmu/releases/download/v99.2.0/SmartGoldbergEmu-99.2.0.zip";
                httpScope.HttpService.SetJsonResponse(
                    githubApiOverride,
                    BuildReleaseJson(
                        "v99.2.0",
                        "From GitHub fallback",
                        "SmartGoldbergEmu-99.2.0.zip",
                        githubDownloadUrl,
                        "sha256:" + SampleSha256Hex));

                UpdateCheckResult result = await LauncherUpdateService.CheckForUpdatesAsync(isStartup: false);

                Assert.True(result.Success);
                Assert.True(result.UpdateAvailable);
                Assert.Equal("v99.2.0", result.LatestVersion);
                Assert.Equal(githubDownloadUrl, result.DownloadUrl);
                Assert.Equal(SampleSha256Hex, result.ExpectedSha256Hex);
            }
        }

        [Fact]
        public async Task CheckForUpdatesAsync_falls_back_to_github_when_friend_hub_lacks_digest()
        {
            using (var scope = new ServiceLocatorTestScope("sge-upd-fallback-digest-"))
            using (var httpScope = new HttpServiceTestScope())
            {
                Assert.True(LauncherReleaseConstants.TryGetReleasesApiUrl(out string githubApiUrl));
                scope.WriteConfig(
                    "[application]\r\n" +
                    "friend_hub_url=http://10.147.20.1:8080\r\n");

                httpScope.HttpService.SetJsonResponse(
                    "http://10.147.20.1:8080/api/launcher/latest",
                    BuildReleaseJson(
                        "v99.9.0",
                        "Missing digest",
                        "SmartGoldbergEmu-99.9.0.zip",
                        "http://10.147.20.1:8080/api/launcher/asset/SmartGoldbergEmu-99.9.0.zip",
                        digest: null));

                const string githubDownloadUrl =
                    "https://objects.githubusercontent.com/assets/SmartGoldbergEmu-99.3.0.zip";
                httpScope.HttpService.SetJsonResponse(
                    githubApiUrl,
                    BuildReleaseJson(
                        "v99.3.0",
                        "GitHub verified",
                        "SmartGoldbergEmu-99.3.0.zip",
                        githubDownloadUrl,
                        "sha256:" + SampleSha256Hex));

                UpdateCheckResult result = await LauncherUpdateService.CheckForUpdatesAsync(isStartup: false);

                Assert.True(result.Success);
                Assert.Equal("v99.3.0", result.LatestVersion);
                Assert.Equal(githubDownloadUrl, result.DownloadUrl);
            }
        }

        [Fact]
        public async Task CheckForUpdatesAsync_skips_startup_check_when_auto_update_is_disabled()
        {
            using (var scope = new ServiceLocatorTestScope("sge-upd-disabled-"))
            using (var httpScope = new HttpServiceTestScope())
            {
                scope.WriteConfig(
                    "[application]\r\n" +
                    "auto_update=false\r\n" +
                    "friend_hub_url=http://10.147.20.1:8080\r\n");

                // No HTTP responses configured on FakeHttpService: any network call would throw.
                UpdateCheckResult startupResult = await LauncherUpdateService.CheckForUpdatesAsync(isStartup: true);

                Assert.False(startupResult.Success);
                Assert.False(startupResult.UpdateAvailable);
            }
        }

        [Fact]
        public void VerifyFileSha256OrThrow_validates_proxied_archive_bytes()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), "sge-proxy-sha-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                byte[] payload = Encoding.UTF8.GetBytes("proxied-launcher-zip-payload");
                File.WriteAllBytes(tempFile, payload);
                string actualSha = ReleaseAssetIntegrityHelper.TryComputeSha256Hex(tempFile);

                Assert.False(string.IsNullOrEmpty(actualSha));
                ReleaseAssetIntegrityHelper.VerifyFileSha256OrThrow(tempFile, actualSha);
                Assert.Throws<InvalidOperationException>(() =>
                    ReleaseAssetIntegrityHelper.VerifyFileSha256OrThrow(tempFile, SampleSha256Hex));
            }
            finally
            {
                try { File.Delete(tempFile); } catch { }
            }
        }

        private static string BuildReleaseJson(
            string tagName,
            string body,
            string assetName,
            string downloadUrl,
            string digest)
        {
            string digestProp = string.IsNullOrEmpty(digest)
                ? string.Empty
                : ",\"digest\":\"" + digest + "\"";

            return "{\"tag_name\":\"" + tagName + "\",\"body\":\"" + body + "\",\"assets\":[{" +
                   "\"name\":\"" + assetName + "\"," +
                   "\"browser_download_url\":\"" + downloadUrl + "\"" +
                   digestProp +
                   "}]}";
        }
    }
}
