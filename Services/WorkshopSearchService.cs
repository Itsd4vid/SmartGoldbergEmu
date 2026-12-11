using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SmartGoldbergEmu.Abstractions;
using SmartGoldbergEmu.Constants;
using SmartGoldbergEmu.JsonKit;
using SmartGoldbergEmu.Models;

namespace SmartGoldbergEmu.Services
{
    public sealed class WorkshopSearchService : IDisposable
    {
        private const int PublishedFileDetailsBatchSize = 50;
        private const int MaxBrowseItemsPerPage = 30;
        private const string BrowserUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        private static readonly Regex DigitsOnlyRegex = new Regex(
            @"^\d+$",
            RegexOptions.Compiled);

        private static readonly Regex UrlIdQueryRegex = new Regex(
            @"[?&]id=(\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SteamCommunityFileUriRegex = new Regex(
            @"CommunityFilePage/(\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex WorkshopItemBlockRegex = new Regex(
            @"<div\s+class=[""'][^""']*\bworkshopItem\b[^""']*[""'][^>]*>(.*?)(?=<div\s+class=[""'][^""']*\bworkshopItem\b[^""']*[""']|<div\s+class=[""']workshopBrowsePaging|$)",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex PublishedFileIdAttrRegex = new Regex(
            @"data-publishedfileid=[""'](\d+)[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SharedFilesHrefIdRegex = new Regex(
            @"sharedfiles/filedetails/\?[^""'\s>]*\bid=(\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ItemTitleRegex = new Regex(
            @"<div\s+class=[""'][^""']*\bworkshopItemTitle\b[^""']*[""'][^>]*>(.*?)</div>",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex ItemAuthorRegex = new Regex(
            @"<div\s+class=[""'][^""']*\bworkshopItemAuthorName\b[^""']*[""'][^>]*>(.*?)</div>",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex ItemPreviewRegex = new Regex(
            @"<img[^>]*class=[""'][^""']*\bworkshopItemPreviewImage\b[^""']*[""'][^>]*src=[""']([^""']+)[""']",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex ItemPreviewSrcFirstRegex = new Regex(
            @"<img[^>]*src=[""']([^""']+)[""'][^>]*class=[""'][^""']*\bworkshopItemPreviewImage\b[^""']*[""']",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex NextPageLinkRegex = new Regex(
            @"<a[^>]*class=[""'][^""']*\bpagebtn\b[^""']*[""'][^>]*>\s*&gt;\s*</a>",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex TotalEntriesRegex = new Regex(
            @"Showing\s+[\d,]+\s*-\s*[\d,]+\s+of\s+([\d,]+)\s+entries",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex HtmlTagRegex = new Regex(
            @"<[^>]+>",
            RegexOptions.Compiled | RegexOptions.Singleline);

        private static readonly Regex ImgTagRegex = new Regex(
            @"<img\b[^>]*>",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex ImgSrcAttrRegex = new Regex(
            @"\bsrc\s*=\s*(?:""([^""]+)""|'([^']+)')",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private static readonly Regex ImgAltAttrRegex = new Regex(
            @"\balt\s*=\s*(?:""([^""]*)""|'([^']*)')",
            RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private readonly ILogService _logService;
        private bool _disposed;

        public WorkshopSearchService(ILogService logService = null)
        {
            _logService = logService;
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                BrowserUserAgent);
            _ownsHttpClient = true;
        }

        internal WorkshopSearchService(HttpMessageHandler messageHandler, ILogService logService = null)
        {
            if (messageHandler == null)
                throw new ArgumentNullException(nameof(messageHandler));

            _logService = logService;
            _httpClient = new HttpClient(messageHandler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                BrowserUserAgent);
            _ownsHttpClient = true;
        }

        public static bool TryExtractWorkshopId(string input, out string workshopId)
        {
            workshopId = string.Empty;
            if (string.IsNullOrWhiteSpace(input))
                return false;

            string trimmed = input.Trim();
            if (DigitsOnlyRegex.IsMatch(trimmed))
            {
                if (ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out ulong numericId) && numericId > 0)
                {
                    workshopId = trimmed;
                    return true;
                }
                return false;
            }

            Match queryMatch = UrlIdQueryRegex.Match(trimmed);
            if (queryMatch.Success)
            {
                string candidate = queryMatch.Groups[1].Value;
                if (ulong.TryParse(candidate, NumberStyles.None, CultureInfo.InvariantCulture, out ulong numericId) && numericId > 0)
                {
                    workshopId = candidate;
                    return true;
                }
            }

            Match steamUriMatch = SteamCommunityFileUriRegex.Match(trimmed);
            if (steamUriMatch.Success)
            {
                string candidate = steamUriMatch.Groups[1].Value;
                if (ulong.TryParse(candidate, NumberStyles.None, CultureInfo.InvariantCulture, out ulong numericId) && numericId > 0)
                {
                    workshopId = candidate;
                    return true;
                }
            }

            return false;
        }

        public async Task<WorkshopSearchPage> SearchAsync(
            ulong appId,
            string query,
            WorkshopSortOrder sort = WorkshopSortOrder.Trend,
            int page = 1,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (appId == 0)
                throw new ArgumentOutOfRangeException(nameof(appId), "AppId must be greater than zero.");

            int normalizedPage = page < 1 ? 1 : page;
            string normalizedQuery = query == null ? string.Empty : query.Trim();
            string url = BuildBrowseUrl(appId, normalizedQuery, sort, normalizedPage);

            string html;
            using (HttpResponseMessage response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                html = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }

            bool hasNextPage;
            int totalCount;
            List<WorkshopSearchItem> parsedItems = ParseBrowseHtml(
                appId,
                html,
                normalizedPage,
                out hasNextPage,
                out totalCount);

            if (parsedItems.Count > 0)
            {
                try
                {
                    List<WorkshopSearchItem> enriched = await GetPublishedFileDetailsAsync(
                        parsedItems.Select(i => i.WorkshopId),
                        cancellationToken).ConfigureAwait(false);

                    MergePublishedFileDetails(parsedItems, enriched);
                    if (enriched.Count > 0)
                    {
                        parsedItems = parsedItems
                            .Where(i => i.AppId == 0 || i.AppId == appId)
                            .ToList();
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logService?.LogWarning("Workshop metadata enrichment failed; using browse page results: " + ex.Message);
                }
            }

            return new WorkshopSearchPage
            {
                AppId = appId,
                Query = normalizedQuery,
                Sort = sort,
                Page = normalizedPage,
                HasNextPage = hasNextPage,
                TotalCount = totalCount > 0 ? totalCount : parsedItems.Count,
                Items = parsedItems
            };
        }

        public async Task<List<WorkshopSearchItem>> GetPublishedFileDetailsAsync(
            IEnumerable<string> workshopIds,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var result = new List<WorkshopSearchItem>();
            if (workshopIds == null)
                return result;

            var uniqueIds = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string rawId in workshopIds)
            {
                if (TryExtractWorkshopId(rawId, out string id) && seen.Add(id))
                    uniqueIds.Add(id);
            }

            if (uniqueIds.Count == 0)
                return result;

            for (int offset = 0; offset < uniqueIds.Count; offset += PublishedFileDetailsBatchSize)
            {
                int batchCount = Math.Min(PublishedFileDetailsBatchSize, uniqueIds.Count - offset);
                var formFields = new List<KeyValuePair<string, string>>(batchCount + 1)
                {
                    new KeyValuePair<string, string>("itemcount", batchCount.ToString(CultureInfo.InvariantCulture))
                };

                for (int i = 0; i < batchCount; i++)
                {
                    formFields.Add(new KeyValuePair<string, string>(
                        "publishedfileids[" + i.ToString(CultureInfo.InvariantCulture) + "]",
                        uniqueIds[offset + i]));
                }

                string json;
                using (var content = new FormUrlEncodedContent(formFields))
                using (HttpResponseMessage response = await _httpClient.PostAsync(
                    WorkshopConstants.SteamPublishedFileDetailsUrl,
                    content,
                    cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                }

                ParsePublishedFileDetailsJson(json, result);
            }

            return result;
        }

        public async Task<List<string>> GetCollectionChildIdsAsync(
            string collectionId,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            var childIds = new List<string>();
            if (!TryExtractWorkshopId(collectionId, out string normalizedId))
                return childIds;

            var formFields = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("collectioncount", "1"),
                new KeyValuePair<string, string>("publishedfileids[0]", normalizedId)
            };

            string json;
            using (var content = new FormUrlEncodedContent(formFields))
            using (HttpResponseMessage response = await _httpClient.PostAsync(
                WorkshopConstants.SteamCollectionDetailsUrl,
                content,
                cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }

            ParseCollectionChildIdsJson(json, childIds);
            return childIds;
        }

        public async Task<List<WorkshopSearchItem>> ResolveInputAsync(
            ulong expectedAppId,
            string urlOrId,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (!TryExtractWorkshopId(urlOrId, out string id))
                return new List<WorkshopSearchItem>();

            List<string> collectionChildIds = null;
            try
            {
                collectionChildIds = await GetCollectionChildIdsAsync(id, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logService?.LogDebug("GetCollectionDetails check skipped for " + id + ": " + ex.Message);
            }

            List<WorkshopSearchItem> items;
            if (collectionChildIds != null && collectionChildIds.Count > 0)
            {
                items = await GetPublishedFileDetailsAsync(collectionChildIds, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                items = await GetPublishedFileDetailsAsync(new[] { id }, cancellationToken).ConfigureAwait(false);
            }

            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].AppId == 0 && expectedAppId > 0)
                    items[i].AppId = expectedAppId;
            }

            return items;
        }

        public static List<WorkshopSearchItem> ParseBrowseHtml(ulong appId, string html, out bool hasNextPage)
        {
            int ignoredTotal;
            return ParseBrowseHtml(appId, html, 1, out hasNextPage, out ignoredTotal);
        }

        internal static List<WorkshopSearchItem> ParseBrowseHtml(
            ulong appId,
            string html,
            out bool hasNextPage,
            out int totalCount)
        {
            return ParseBrowseHtml(appId, html, 1, out hasNextPage, out totalCount);
        }

        internal static List<WorkshopSearchItem> ParseBrowseHtml(
            ulong appId,
            string html,
            int currentPage,
            out bool hasNextPage,
            out int totalCount)
        {
            hasNextPage = false;
            totalCount = 0;
            var items = new List<WorkshopSearchItem>();
            if (string.IsNullOrWhiteSpace(html))
                return items;

            int normalizedPage = currentPage < 1 ? 1 : currentPage;
            hasNextPage = NextPageLinkRegex.IsMatch(html);

            if (!hasNextPage)
            {
                int nextPage = normalizedPage + 1;
                string nextPagePattern = @"(?:[?&]|&amp;)p=" + nextPage.ToString(CultureInfo.InvariantCulture) + @"(?:[&""'\s>]|$)";
                hasNextPage = Regex.IsMatch(html, nextPagePattern, RegexOptions.IgnoreCase);
            }

            Match totalMatch = TotalEntriesRegex.Match(html);
            if (totalMatch.Success)
            {
                string digits = totalMatch.Groups[1].Value.Replace(",", string.Empty);
                int parsedTotal;
                if (int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedTotal))
                    totalCount = parsedTotal;
            }

            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            MatchCollection blocks = WorkshopItemBlockRegex.Matches(html);
            foreach (Match block in blocks)
            {
                string snippet = block.Groups[1].Value;
                string itemId = ExtractFirstMatchGroup(PublishedFileIdAttrRegex, snippet);
                if (string.IsNullOrEmpty(itemId))
                    itemId = ExtractFirstMatchGroup(SharedFilesHrefIdRegex, snippet);

                if (string.IsNullOrEmpty(itemId) || !seenIds.Add(itemId))
                    continue;

                string rawTitle = ExtractFirstMatchGroup(ItemTitleRegex, snippet);
                string rawAuthor = ExtractFirstMatchGroup(ItemAuthorRegex, snippet);
                string previewUrl = ExtractFirstMatchGroup(ItemPreviewRegex, snippet);
                if (string.IsNullOrEmpty(previewUrl))
                    previewUrl = ExtractFirstMatchGroup(ItemPreviewSrcFirstRegex, snippet);

                items.Add(new WorkshopSearchItem
                {
                    WorkshopId = itemId,
                    AppId = appId,
                    Title = CleanHtmlText(rawTitle),
                    Author = CleanAuthorText(rawAuthor),
                    PreviewUrl = WebUtility.HtmlDecode(previewUrl ?? string.Empty).Trim()
                });
            }

            // Fallback 1: legacy data-publishedfileid attributes if outer workshopItem markup changed.
            if (items.Count == 0)
            {
                foreach (Match idMatch in PublishedFileIdAttrRegex.Matches(html))
                {
                    string itemId = idMatch.Groups[1].Value;
                    ulong numericId;
                    if (!ulong.TryParse(itemId, NumberStyles.None, CultureInfo.InvariantCulture, out numericId) || numericId == 0)
                        continue;

                    if (seenIds.Add(itemId))
                    {
                        items.Add(new WorkshopSearchItem
                        {
                            WorkshopId = itemId,
                            AppId = appId
                        });
                        if (items.Count >= MaxBrowseItemsPerPage)
                            break;
                    }
                }
            }

            // Fallback 2: Steam 2026 React/SSR browse HTML (obfuscated CSS classes, sharedfiles/filedetails/?id=... links).
            if (items.Count == 0)
            {
                ParseReactBrowseHtmlFallback(appId, html, items);
            }

            if (!hasNextPage && items.Count >= MaxBrowseItemsPerPage)
                hasNextPage = true;

            return items;
        }

        private static void ParseReactBrowseHtmlFallback(
            ulong appId,
            string html,
            List<WorkshopSearchItem> target)
        {
            MatchCollection matches = SharedFilesHrefIdRegex.Matches(html);
            if (matches.Count == 0)
                return;

            var itemsById = new Dictionary<string, WorkshopSearchItem>(StringComparer.Ordinal);

            for (int i = 0; i < matches.Count; i++)
            {
                Match match = matches[i];
                string itemId = match.Groups[1].Value;
                ulong numericId;
                if (!ulong.TryParse(itemId, NumberStyles.None, CultureInfo.InvariantCulture, out numericId) || numericId == 0)
                    continue;

                int matchEnd = match.Index + match.Length;
                int nextMatchStart = i + 1 < matches.Count ? matches[i + 1].Index : html.Length;
                int windowLength = Math.Min(1500, Math.Max(0, nextMatchStart - matchEnd));
                string trailingSnippet = windowLength > 0 ? html.Substring(matchEnd, windowLength) : string.Empty;

                string fallbackTitle;
                string fallbackPreview;
                ExtractNearbyReactCardFallbackMetadata(trailingSnippet, out fallbackTitle, out fallbackPreview);

                WorkshopSearchItem existing;
                if (itemsById.TryGetValue(itemId, out existing))
                {
                    if (string.IsNullOrWhiteSpace(existing.Title) && !string.IsNullOrWhiteSpace(fallbackTitle))
                        existing.Title = fallbackTitle;
                    if (string.IsNullOrWhiteSpace(existing.PreviewUrl) && !string.IsNullOrWhiteSpace(fallbackPreview))
                        existing.PreviewUrl = fallbackPreview;
                    continue;
                }

                if (target.Count >= MaxBrowseItemsPerPage)
                    continue;

                var item = new WorkshopSearchItem
                {
                    WorkshopId = itemId,
                    AppId = appId,
                    Title = fallbackTitle,
                    PreviewUrl = fallbackPreview
                };
                itemsById[itemId] = item;
                target.Add(item);
            }
        }

        private static void ExtractNearbyReactCardFallbackMetadata(
            string trailingSnippet,
            out string title,
            out string previewUrl)
        {
            title = string.Empty;
            previewUrl = string.Empty;
            if (string.IsNullOrEmpty(trailingSnippet))
                return;

            Match imgMatch = ImgTagRegex.Match(trailingSnippet);
            if (imgMatch.Success)
            {
                string imgTag = imgMatch.Value;
                Match srcMatch = ImgSrcAttrRegex.Match(imgTag);
                if (srcMatch.Success)
                {
                    string rawSrc = srcMatch.Groups[1].Success ? srcMatch.Groups[1].Value : srcMatch.Groups[2].Value;
                    string decodedSrc = WebUtility.HtmlDecode(rawSrc ?? string.Empty).Trim();
                    if (decodedSrc.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        || decodedSrc.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        previewUrl = decodedSrc;
                    }
                }

                Match altMatch = ImgAltAttrRegex.Match(imgTag);
                if (altMatch.Success)
                {
                    string rawAlt = altMatch.Groups[1].Success ? altMatch.Groups[1].Value : altMatch.Groups[2].Value;
                    title = WebUtility.HtmlDecode(rawAlt ?? string.Empty).Trim();
                }
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                int closeTagIdx = trailingSnippet.IndexOf('>');
                if (closeTagIdx >= 0)
                {
                    int closeAnchorIdx = trailingSnippet.IndexOf("</a>", closeTagIdx + 1, StringComparison.OrdinalIgnoreCase);
                    if (closeAnchorIdx > closeTagIdx)
                    {
                        string inner = trailingSnippet.Substring(closeTagIdx + 1, closeAnchorIdx - closeTagIdx - 1);
                        if (inner.IndexOf("<a", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            string cleaned = CleanHtmlText(inner);
                            if (!string.IsNullOrWhiteSpace(cleaned))
                                title = cleaned;
                        }
                    }
                }
            }
        }

        internal static string BuildBrowseUrl(ulong appId, string query, WorkshopSortOrder sort, int page)
        {
            string trimmedQuery = query == null ? string.Empty : query.Trim();
            string sortToken;
            switch (sort)
            {
                case WorkshopSortOrder.MostSubscribed:
                    sortToken = "totaluniquesubscribers";
                    break;
                case WorkshopSortOrder.MostRecent:
                    sortToken = "mostrecent";
                    break;
                case WorkshopSortOrder.Trend:
                default:
                    sortToken = string.IsNullOrEmpty(trimmedQuery) ? "trend" : "textsearch";
                    break;
            }

            string encodedQuery = string.IsNullOrEmpty(trimmedQuery) ? string.Empty : Uri.EscapeDataString(trimmedQuery);
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}?appid={1}&searchtext={2}&browsesort={3}&section=readytouseitems&actualsort={3}&p={4}",
                WorkshopConstants.SteamWorkshopBrowseBaseUrl,
                appId,
                encodedQuery,
                sortToken,
                page < 1 ? 1 : page);
        }

        private static void ParsePublishedFileDetailsJson(string json, List<WorkshopSearchItem> target)
        {
            if (string.IsNullOrWhiteSpace(json))
                return;

            JsonObject root = JsonValue.Parse(json) as JsonObject;
            JsonObject response = root?["response"] as JsonObject;
            JsonArray details = response?["publishedfiledetails"] as JsonArray;
            if (details == null)
                return;

            foreach (JsonValue entryToken in details)
            {
                JsonObject obj = entryToken as JsonObject;
                if (obj == null)
                    continue;

                string id = obj["publishedfileid"]?.ToString();
                if (string.IsNullOrWhiteSpace(id) || !DigitsOnlyRegex.IsMatch(id))
                    continue;

                int resultCode = obj["result"] != null ? obj["result"].ToInt32() : 1;
                string title = obj["title"]?.ToString() ?? string.Empty;
                if (resultCode != 1 && string.IsNullOrWhiteSpace(title))
                    continue;

                long appIdLong = obj["consumer_app_id"] != null ? JsonValueExtensions.ToInt64(obj["consumer_app_id"]) : 0L;
                ulong itemAppId = appIdLong > 0 ? (ulong)appIdLong : 0UL;

                int fileType = obj["file_type"] != null ? obj["file_type"].ToInt32() : 0;

                target.Add(new WorkshopSearchItem
                {
                    WorkshopId = id,
                    AppId = itemAppId,
                    Title = title.Trim(),
                    Author = obj["creator"]?.ToString() ?? string.Empty,
                    Description = obj["description"]?.ToString() ?? string.Empty,
                    PreviewUrl = obj["preview_url"]?.ToString() ?? string.Empty,
                    FileSizeBytes = obj["file_size"] != null ? JsonValueExtensions.ToInt64(obj["file_size"]) : 0L,
                    Subscriptions = obj["subscriptions"] != null ? JsonValueExtensions.ToInt64(obj["subscriptions"]) : 0L,
                    TimeUpdatedUnix = obj["time_updated"] != null ? JsonValueExtensions.ToInt64(obj["time_updated"]) : 0L,
                    IsCollection = fileType == 2
                });
            }
        }

        private static void ParseCollectionChildIdsJson(string json, List<string> target)
        {
            if (string.IsNullOrWhiteSpace(json))
                return;

            JsonObject root = JsonValue.Parse(json) as JsonObject;
            JsonObject response = root?["response"] as JsonObject;
            JsonArray collections = response?["collectiondetails"] as JsonArray;
            if (collections == null)
                return;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonValue collToken in collections)
            {
                JsonObject collObj = collToken as JsonObject;
                JsonArray children = collObj?["children"] as JsonArray;
                if (children == null)
                    continue;

                foreach (JsonValue childToken in children)
                {
                    JsonObject childObj = childToken as JsonObject;
                    string childId = childObj?["publishedfileid"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(childId) && DigitsOnlyRegex.IsMatch(childId) && seen.Add(childId))
                        target.Add(childId);
                }
            }
        }

        private static void MergePublishedFileDetails(
            List<WorkshopSearchItem> browseItems,
            List<WorkshopSearchItem> enrichedItems)
        {
            if (browseItems == null || enrichedItems == null || enrichedItems.Count == 0)
                return;

            var byId = new Dictionary<string, WorkshopSearchItem>(StringComparer.Ordinal);
            for (int i = 0; i < enrichedItems.Count; i++)
            {
                WorkshopSearchItem item = enrichedItems[i];
                if (!string.IsNullOrEmpty(item.WorkshopId) && !byId.ContainsKey(item.WorkshopId))
                    byId[item.WorkshopId] = item;
            }

            for (int i = 0; i < browseItems.Count; i++)
            {
                WorkshopSearchItem target = browseItems[i];
                WorkshopSearchItem details;
                if (!byId.TryGetValue(target.WorkshopId, out details))
                    continue;

                if (!string.IsNullOrWhiteSpace(details.Title))
                    target.Title = details.Title;
                if (string.IsNullOrWhiteSpace(target.Author) && !string.IsNullOrWhiteSpace(details.Author))
                    target.Author = details.Author;
                if (!string.IsNullOrWhiteSpace(details.Description))
                    target.Description = details.Description;
                if (!string.IsNullOrWhiteSpace(details.PreviewUrl))
                    target.PreviewUrl = details.PreviewUrl;
                if (details.AppId > 0)
                    target.AppId = details.AppId;
                target.FileSizeBytes = details.FileSizeBytes;
                target.Subscriptions = details.Subscriptions;
                target.TimeUpdatedUnix = details.TimeUpdatedUnix;
                target.IsCollection = details.IsCollection;
            }
        }

        private static string ExtractFirstMatchGroup(Regex regex, string input)
        {
            if (string.IsNullOrEmpty(input))
                return string.Empty;

            Match match = regex.Match(input);
            return match.Success && match.Groups.Count > 1 ? match.Groups[1].Value : string.Empty;
        }

        private static string CleanHtmlText(string rawHtml)
        {
            if (string.IsNullOrWhiteSpace(rawHtml))
                return string.Empty;

            string stripped = HtmlTagRegex.Replace(rawHtml, string.Empty);
            return WebUtility.HtmlDecode(stripped).Trim();
        }

        private static string CleanAuthorText(string rawAuthorHtml)
        {
            string cleaned = CleanHtmlText(rawAuthorHtml);
            if (cleaned.StartsWith("by ", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned.Substring(3).Trim();
            return cleaned;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(WorkshopSearchService));
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                if (_ownsHttpClient)
                    _httpClient?.Dispose();
                _disposed = true;
            }
        }
    }
}
