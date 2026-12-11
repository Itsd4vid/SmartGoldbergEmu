using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.Models;
using SmartGoldbergEmu.Services;
using SmartGoldbergEmu.Tests.TestSupport;
using Xunit;

namespace SmartGoldbergEmu.Tests
{
    public sealed class WorkshopSearchServiceTests
    {
        private sealed class FakeWorkshopHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _responder;

            public FakeWorkshopHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
            {
                _responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return _responder(request);
            }
        }

        [Theory]
        [InlineData("1623423360", true, "1623423360")]
        [InlineData("  281990123  ", true, "281990123")]
        [InlineData("https://steamcommunity.com/sharedfiles/filedetails/?id=1623423360", true, "1623423360")]
        [InlineData("https://steamcommunity.com/workshop/filedetails/?id=1121692237&searchtext=giga", true, "1121692237")]
        [InlineData("steam://url/CommunityFilePage/2475302050", true, "2475302050")]
        [InlineData("0", false, "")]
        [InlineData("not-a-workshop-link", false, "")]
        [InlineData("", false, "")]
        public void TryExtractWorkshopId_parses_urls_and_numeric_ids(string input, bool expectedSuccess, string expectedId)
        {
            string id;
            bool ok = WorkshopSearchService.TryExtractWorkshopId(input, out id);

            Assert.Equal(expectedSuccess, ok);
            Assert.Equal(expectedId, id);
        }

        [Fact]
        public void ParseBrowseHtml_extracts_items_authors_and_pagination()
        {
            const string sampleHtml =
                "<div class=\"workshopBrowsePagingInfo\">Showing 1-2 of 1,250 entries</div>"
                + "<div class=\"workshopItem\">"
                + "  <a href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=1623423360\" data-publishedfileid=\"1623423360\">"
                + "    <img class=\"workshopItemPreviewImage aspectratio\" src=\"https://steamuserimages.example/ui.jpg\" />"
                + "  </a>"
                + "  <div class=\"workshopItemTitle ellipsis\">UI Overhaul &amp; Dynamic</div>"
                + "  <div class=\"workshopItemAuthorName ellipsis\">by <a href=\"#\">Orrie</a></div>"
                + "</div>"
                + "<div class=\"workshopItem\">"
                + "  <a href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=1121692237\" data-publishedfileid=\"1121692237\">"
                + "    <img src=\"https://steamuserimages.example/giga.jpg\" class=\"workshopItemPreviewImage\" />"
                + "  </a>"
                + "  <div class=\"workshopItemTitle ellipsis\">Gigastructural Engineering</div>"
                + "  <div class=\"workshopItemAuthorName ellipsis\">by <a href=\"#\">Elowiny</a></div>"
                + "</div>"
                + "<div class=\"workshopBrowsePaging\"><a class='pagebtn' href=\"?p=2\">&gt;</a></div>";

            bool hasNextPage;
            int totalCount;
            List<WorkshopSearchItem> items = WorkshopSearchService.ParseBrowseHtml(
                WorkshopConstants.StellarisAppId,
                sampleHtml,
                out hasNextPage,
                out totalCount);

            Assert.True(hasNextPage);
            Assert.Equal(1250, totalCount);
            Assert.Equal(2, items.Count);

            Assert.Equal("1623423360", items[0].WorkshopId);
            Assert.Equal("UI Overhaul & Dynamic", items[0].Title);
            Assert.Equal("Orrie", items[0].Author);
            Assert.Equal("https://steamuserimages.example/ui.jpg", items[0].PreviewUrl);

            Assert.Equal("1121692237", items[1].WorkshopId);
            Assert.Equal("Gigastructural Engineering", items[1].Title);
            Assert.Equal("Elowiny", items[1].Author);
            Assert.Equal("https://steamuserimages.example/giga.jpg", items[1].PreviewUrl);
        }

        [Fact]
        public async Task SearchAsync_enriches_browse_results_with_published_file_details()
        {
            var handler = new FakeWorkshopHttpHandler(async request =>
            {
                string url = request.RequestUri.ToString();
                if (url.StartsWith(WorkshopConstants.SteamWorkshopBrowseBaseUrl, StringComparison.OrdinalIgnoreCase))
                {
                    const string html =
                        "<div class=\"workshopItem\">"
                        + "<a data-publishedfileid=\"1623423360\" href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=1623423360\"></a>"
                        + "<div class=\"workshopItemTitle ellipsis\">UI Overhaul</div>"
                        + "<div class=\"workshopItemAuthorName ellipsis\">by <a href=\"#\">Orrie</a></div>"
                        + "</div>";
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(html, Encoding.UTF8, "text/html")
                    };
                }

                if (url.Equals(WorkshopConstants.SteamPublishedFileDetailsUrl, StringComparison.OrdinalIgnoreCase))
                {
                    string body = await request.Content.ReadAsStringAsync().ConfigureAwait(false);
                    Assert.Contains("publishedfileids%5B0%5D=1623423360", body);

                    const string json =
                        "{\"response\":{\"result\":1,\"publishedfiledetails\":[{"
                        + "\"publishedfileid\":\"1623423360\","
                        + "\"result\":1,"
                        + "\"creator\":\"76561198000000001\","
                        + "\"consumer_app_id\":281990,"
                        + "\"file_size\":\"52428800\","
                        + "\"subscriptions\":912345,"
                        + "\"time_updated\":1733900000,"
                        + "\"title\":\"UI Overhaul Dynamic\","
                        + "\"description\":\"Full UI rework for Stellaris.\","
                        + "\"preview_url\":\"https://cdn.example/preview.jpg\""
                        + "}]}}";
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(json, Encoding.UTF8, "application/json")
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using (var service = new WorkshopSearchService(handler))
            {
                WorkshopSearchPage page = await service.SearchAsync(
                    WorkshopConstants.StellarisAppId,
                    "UI Overhaul",
                    WorkshopSortOrder.MostSubscribed,
                    page: 1);

                Assert.Equal(WorkshopConstants.StellarisAppId, page.AppId);
                Assert.Equal(WorkshopSortOrder.MostSubscribed, page.Sort);
                Assert.False(page.HasNextPage);
                Assert.Single(page.Items);

                WorkshopSearchItem item = page.Items[0];
                Assert.Equal("1623423360", item.WorkshopId);
                Assert.Equal("UI Overhaul Dynamic", item.Title);
                Assert.Equal("Orrie", item.Author);
                Assert.Equal(52428800L, item.FileSizeBytes);
                Assert.Equal(912345L, item.Subscriptions);
                Assert.Equal(1733900000L, item.TimeUpdatedUnix);
                Assert.Equal("https://cdn.example/preview.jpg", item.PreviewUrl);
            }
        }

        [Fact]
        public async Task ResolveInputAsync_expands_collection_url_into_child_items()
        {
            var handler = new FakeWorkshopHttpHandler(request =>
            {
                string url = request.RequestUri.ToString();
                if (url.Equals(WorkshopConstants.SteamCollectionDetailsUrl, StringComparison.OrdinalIgnoreCase))
                {
                    const string collJson =
                        "{\"response\":{\"result\":1,\"collectiondetails\":[{"
                        + "\"publishedfileid\":\"9000001\","
                        + "\"result\":1,"
                        + "\"children\":["
                        + "{\"publishedfileid\":\"1001\",\"filetype\":0},"
                        + "{\"publishedfileid\":\"1002\",\"filetype\":0}"
                        + "]}]}}";
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(collJson, Encoding.UTF8, "application/json")
                    });
                }

                if (url.Equals(WorkshopConstants.SteamPublishedFileDetailsUrl, StringComparison.OrdinalIgnoreCase))
                {
                    const string detailsJson =
                        "{\"response\":{\"result\":1,\"publishedfiledetails\":["
                        + "{\"publishedfileid\":\"1001\",\"result\":1,\"consumer_app_id\":281990,\"title\":\"Mod One\",\"file_size\":1024,\"subscriptions\":100},"
                        + "{\"publishedfileid\":\"1002\",\"result\":1,\"consumer_app_id\":281990,\"title\":\"Mod Two\",\"file_size\":2048,\"subscriptions\":200}"
                        + "]}}";
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(detailsJson, Encoding.UTF8, "application/json")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using (var service = new WorkshopSearchService(handler))
            {
                List<WorkshopSearchItem> items = await service.ResolveInputAsync(
                    WorkshopConstants.StellarisAppId,
                    "https://steamcommunity.com/sharedfiles/filedetails/?id=9000001");

                Assert.Equal(2, items.Count);
                Assert.Equal("1001", items[0].WorkshopId);
                Assert.Equal("Mod One", items[0].Title);
                Assert.Equal("1002", items[1].WorkshopId);
                Assert.Equal("Mod Two", items[1].Title);
            }
        }

        [Fact]
        public void SteamCmdService_helpers_classify_anonymous_rejection_and_parse_paths()
        {
            string parsedPath;
            bool matched = SteamCmdService.TryParseDownloadedPath(
                "Success. Downloaded item 1623423360 to \"C:\\SGE\\workshop\\steamcmd\\steamapps\\workshop\\content\\281990\\1623423360\"",
                "1623423360",
                out parsedPath);

            Assert.True(matched);
            Assert.Equal("C:\\SGE\\workshop\\steamcmd\\steamapps\\workshop\\content\\281990\\1623423360", parsedPath);

            Assert.True(SteamCmdService.IsSteamGuardPrompt("Two-factor code:"));
            Assert.True(SteamCmdService.IsSteamGuardPrompt("Steam Guard code:"));
            Assert.False(SteamCmdService.IsSteamGuardPrompt("Loading Steam API...OK"));

            bool requiresAccount;
            string message = SteamCmdService.ClassifyDownloadFailure(
                "No License",
                WorkshopConstants.StellarisAppId,
                SteamCmdLoginMode.Anonymous,
                out requiresAccount);

            Assert.True(requiresAccount);
            Assert.Contains("Steam Account", message);

            // Generic failures for Stellaris must NOT falsely claim Stellaris requires a Steam Account.
            bool requiresAccountForGenericFailure;
            string genericFailureMsg = SteamCmdService.ClassifyDownloadFailure(
                "Failure",
                WorkshopConstants.StellarisAppId,
                SteamCmdLoginMode.Anonymous,
                out requiresAccountForGenericFailure);

            Assert.False(requiresAccountForGenericFailure);
            Assert.DoesNotContain("Steam Account", genericFailureMsg);

            string batchArgs = SteamCmdService.BuildAnonymousBatchArguments(
                WorkshopConstants.StellarisAppId,
                new[] { "1623423360", "1121692237" });
            Assert.Equal(
                "+login anonymous +workshop_download_item 281990 1623423360 validate +workshop_download_item 281990 1121692237 validate +quit",
                batchArgs);
            Assert.DoesNotContain("app_update", batchArgs);

            string tempRoot = TestFileHelper.CreateTempDirectory("sge_steamcmd_copy_");
            try
            {
                string src = Path.Combine(tempRoot, "src");
                string dst = Path.Combine(tempRoot, "dst");
                Directory.CreateDirectory(Path.Combine(src, "common"));
                File.WriteAllText(Path.Combine(src, "descriptor.mod"), "name=\"Test\"\n");
                File.WriteAllText(Path.Combine(src, "common", "a.txt"), "hello");

                SteamCmdService.CopyDirectorySafe(src, dst);

                Assert.True(File.Exists(Path.Combine(dst, "descriptor.mod")));
                Assert.Equal("hello", File.ReadAllText(Path.Combine(dst, "common", "a.txt")));
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
        }

        [Fact]
        public void BuildBrowseUrl_uses_textsearch_when_query_provided_with_default_trend_sort()
        {
            string searchUrl = WorkshopSearchService.BuildBrowseUrl(
                WorkshopConstants.StellarisAppId,
                "UI Overhaul",
                WorkshopSortOrder.Trend,
                page: 1);

            Assert.Contains("appid=281990", searchUrl);
            Assert.Contains("searchtext=UI%20Overhaul", searchUrl);
            Assert.Contains("browsesort=textsearch", searchUrl);
            Assert.Contains("actualsort=textsearch", searchUrl);

            string emptyQueryTrendUrl = WorkshopSearchService.BuildBrowseUrl(
                WorkshopConstants.StellarisAppId,
                "",
                WorkshopSortOrder.Trend,
                page: 1);

            Assert.Contains("browsesort=trend", emptyQueryTrendUrl);
            Assert.Contains("actualsort=trend", emptyQueryTrendUrl);

            string mostSubscribedUrl = WorkshopSearchService.BuildBrowseUrl(
                WorkshopConstants.StellarisAppId,
                "giga",
                WorkshopSortOrder.MostSubscribed,
                page: 2);

            Assert.Contains("searchtext=giga", mostSubscribedUrl);
            Assert.Contains("browsesort=totaluniquesubscribers", mostSubscribedUrl);
            Assert.Contains("actualsort=totaluniquesubscribers", mostSubscribedUrl);
            Assert.Contains("p=2", mostSubscribedUrl);

            string mostRecentUrl = WorkshopSearchService.BuildBrowseUrl(
                WorkshopConstants.StellarisAppId,
                "giga",
                WorkshopSortOrder.MostRecent,
                page: 1);

            Assert.Contains("searchtext=giga", mostRecentUrl);
            Assert.Contains("browsesort=mostrecent", mostRecentUrl);
            Assert.Contains("actualsort=mostrecent", mostRecentUrl);
        }

        [Fact]
        public void ParseBrowseHtml_parses_2026_react_ssr_markup_with_hashed_classes_and_pagination()
        {
            const string reactSsrHtml =
                "<div class=\"JnRpQcV2qgY-\">"
                + "  <a class=\"SxMdVrGe9aY-\" href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=0\">Invalid</a>"
                + "  <div class=\"AbCdEf123-\">"
                + "    <a class=\"SxMdVrGe9aY-\" href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=1623423360&amp;searchtext=ui\">"
                + "      <img class=\"ImgHash1-\" src=\"https://images.steamusercontent.com/ugc/111/ui.jpg\" alt=\"UI Overhaul Dynamic\" />"
                + "    </a>"
                + "    <a class=\"TitleHash1-\" href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=1623423360&amp;searchtext=ui\">UI Overhaul Dynamic</a>"
                + "  </div>"
                + "  <div class=\"AbCdEf123-\">"
                + "    <a class=\"SxMdVrGe9aY-\" href=\"https://steamcommunity.com/sharedfiles/filedetails/?searchtext=ui&amp;id=1121692237\">"
                + "      <img class=\"ImgHash1-\" src=\"https://images.steamusercontent.com/ugc/222/giga.jpg\" alt=\"\" />"
                + "    </a>"
                + "    <a class=\"TitleHash1-\" href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=1121692237\">Gigastructural Engineering</a>"
                + "  </div>"
                + "</div>"
                + "<nav class=\"PagerHash-\"><a href=\"/workshop/browse/?appid=281990&amp;p=2\">2</a></nav>";

            bool hasNextPage;
            int totalCount;
            List<WorkshopSearchItem> items = WorkshopSearchService.ParseBrowseHtml(
                WorkshopConstants.StellarisAppId,
                reactSsrHtml,
                currentPage: 1,
                out hasNextPage,
                out totalCount);

            Assert.True(hasNextPage);
            Assert.Equal(2, items.Count);

            Assert.Equal("1623423360", items[0].WorkshopId);
            Assert.Equal("UI Overhaul Dynamic", items[0].Title);
            Assert.Equal("https://images.steamusercontent.com/ugc/111/ui.jpg", items[0].PreviewUrl);

            Assert.Equal("1121692237", items[1].WorkshopId);
            Assert.Equal("Gigastructural Engineering", items[1].Title);
            Assert.Equal("https://images.steamusercontent.com/ugc/222/giga.jpg", items[1].PreviewUrl);

            // On page 2 with no p=3 link and fewer than 30 items, hasNextPage must be false.
            bool hasNextPageOnPage2;
            WorkshopSearchService.ParseBrowseHtml(
                WorkshopConstants.StellarisAppId,
                reactSsrHtml,
                currentPage: 2,
                out hasNextPageOnPage2,
                out totalCount);
            Assert.False(hasNextPageOnPage2);
        }

        [Fact]
        public void ParseBrowseHtml_react_fallback_caps_at_30_items_and_sets_hasNextPage()
        {
            var sb = new StringBuilder("<div class=\"JnRpQcV2qgY-\">");
            for (int i = 1; i <= 35; i++)
            {
                sb.Append("<a class=\"SxMdVrGe9aY-\" href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=");
                sb.Append(2000000 + i);
                sb.Append("\">Mod ");
                sb.Append(i);
                sb.Append("</a>");
            }
            sb.Append("</div>");

            bool hasNextPage;
            int totalCount;
            List<WorkshopSearchItem> items = WorkshopSearchService.ParseBrowseHtml(
                WorkshopConstants.StellarisAppId,
                sb.ToString(),
                currentPage: 1,
                out hasNextPage,
                out totalCount);

            Assert.Equal(30, items.Count);
            Assert.True(hasNextPage);
            Assert.Equal("2000001", items[0].WorkshopId);
            Assert.Equal("2000030", items[29].WorkshopId);
        }

        [Fact]
        public async Task SearchAsync_react_ssr_sends_chrome_user_agent_and_filters_mismatched_app_ids()
        {
            string capturedUserAgent = null;
            string capturedBrowseUrl = null;

            var handler = new FakeWorkshopHttpHandler(request =>
            {
                string url = request.RequestUri.ToString();
                if (url.StartsWith(WorkshopConstants.SteamWorkshopBrowseBaseUrl, StringComparison.OrdinalIgnoreCase))
                {
                    capturedBrowseUrl = url;
                    capturedUserAgent = request.Headers.UserAgent.ToString();

                    const string reactHtml =
                        "<div class=\"JnRpQcV2qgY-\">"
                        + "<a class=\"SxMdVrGe9aY-\" href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=1623423360\"></a>"
                        + "<a class=\"SxMdVrGe9aY-\" href=\"https://steamcommunity.com/sharedfiles/filedetails/?id=999999999\"></a>"
                        + "</div>";
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(reactHtml, Encoding.UTF8, "text/html")
                    });
                }

                if (url.Equals(WorkshopConstants.SteamPublishedFileDetailsUrl, StringComparison.OrdinalIgnoreCase))
                {
                    const string json =
                        "{\"response\":{\"result\":1,\"publishedfiledetails\":["
                        + "{\"publishedfileid\":\"1623423360\",\"result\":1,\"consumer_app_id\":281990,\"title\":\"UI Overhaul Dynamic\",\"file_size\":1024,\"subscriptions\":50000,\"preview_url\":\"https://cdn.example/ui.jpg\"},"
                        + "{\"publishedfileid\":\"999999999\",\"result\":1,\"consumer_app_id\":730,\"title\":\"Other Game Sidebar Item\",\"file_size\":512,\"subscriptions\":10}"
                        + "]}}";
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(json, Encoding.UTF8, "application/json")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using (var service = new WorkshopSearchService(handler))
            {
                WorkshopSearchPage page = await service.SearchAsync(
                    WorkshopConstants.StellarisAppId,
                    "UI Overhaul",
                    WorkshopSortOrder.Trend,
                    page: 1);

                Assert.Contains("Chrome/131.0.0.0", capturedUserAgent);
                Assert.Contains("browsesort=textsearch", capturedBrowseUrl);
                Assert.Contains("actualsort=textsearch", capturedBrowseUrl);
                Assert.Single(page.Items);
                Assert.Equal("1623423360", page.Items[0].WorkshopId);
                Assert.Equal("UI Overhaul Dynamic", page.Items[0].Title);
                Assert.Equal(WorkshopConstants.StellarisAppId, page.Items[0].AppId);
            }
        }
    }
}
