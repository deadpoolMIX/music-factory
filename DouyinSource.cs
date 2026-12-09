using System.Net;
using System.Text.Json;
using Microsoft.Playwright;

namespace MusicFactory;

internal static class DouyinSource
{
    private static readonly Uri DouyinHome = new("https://www.douyin.com/");
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    internal static async Task<(string Media, string Title)> DownloadAsync(
        Uri link, string work, IProgress<string> progress, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var (detail, userAgent) = await ReadDetailAsync(link, cancellation).ConfigureAwait(false);
        JsonElement video = Property(detail, "video");
        var audio = Items(Property(video, "bit_rate_audio"))
            .Select(item => Property(item, "audio_meta"))
            .OrderByDescending(item => Number(item, "bitrate"))
            .SelectMany(item => Urls(Property(item, "url_list")));
        var muxed = Items(Property(video, "bit_rate"))
            .OrderByDescending(item => Number(item, "bit_rate"))
            .SelectMany(item => Urls(Property(Property(item, "play_addr"), "url_list")))
            .Concat(Urls(Property(Property(video, "play_addr"), "url_list")));
        var candidates = audio.Select(url => (Url: url, AudioOnly: true))
            .Concat(muxed.Select(url => (Url: url, AudioOnly: false)))
            .DistinctBy(item => item.Url)
            .Take(12)
            .ToArray();
        if (candidates.Length == 0)
            throw new InvalidOperationException("这个抖音作品没有可下载的视频音轨。");

        string file = Path.Combine(work, "douyin-media");
        bool? lastAudioOnly = null;
        foreach (var candidate in candidates)
        {
            if (candidate.AudioOnly != lastAudioOnly)
            {
                progress.Report(candidate.AudioOnly ? "正在下载抖音提供的独立音轨…" : "正在下载抖音视频以提取音轨…");
                lastAudioOnly = candidate.AudioOnly;
            }

            try
            {
                if (await DownloadMediaAsync(candidate.Url, userAgent, file, cancellation).ConfigureAwait(false))
                {
                    string? title = Text(detail, "desc")?.Trim();
                    return (file, string.IsNullOrEmpty(title) ? $"抖音-{Text(detail, "aweme_id")}" : title);
                }
            }
            catch (Exception error) when (error is HttpRequestException or IOException) { }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
        }

        cancellation.ThrowIfCancellationRequested();
        throw new InvalidOperationException("抖音音轨下载失败，媒体服务器未返回完整的音频。请稍后重试。");
    }

    private static async Task<(JsonElement Detail, string UserAgent)> ReadDetailAsync(
        Uri link, CancellationToken cancellation)
    {
        using var playwright = await Playwright.CreateAsync().ConfigureAwait(false);
        await using var browser = await LaunchBrowserAsync(playwright, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var page = await browser.NewPageAsync(new() { Locale = "zh-CN" }).ConfigureAwait(false);
        var detail = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? inputId = VideoId(link);

        async void ObserveResponse(object? sender, IResponse response)
        {
            if (detail.Task.IsCompleted || !response.Ok
                || !Uri.TryCreate(response.Url, UriKind.Absolute, out Uri? uri) || !VideoLink.IsDomain(uri, "douyin.com")
                || !uri.AbsolutePath.TrimEnd('/').EndsWith("/aweme/detail", StringComparison.Ordinal))
                return;

            string? id = inputId ?? VideoId(new Uri(page.Url));
            if (id == null || id != QueryValue(uri, "aweme_id"))
                return;

            try
            {
                JsonElement body = await response.JsonAsync().ConfigureAwait(false) ?? default;
                JsonElement item = Property(body, "aweme_detail");
                if (Text(item, "aweme_id") == id)
                    detail.TrySetResult(item.Clone());
            }
            catch (PlaywrightException) { }
            catch (JsonException) { }
        }

        page.Response += ObserveResponse;
        try
        {
            var navigation = await page.GotoAsync(link.AbsoluteUri, new()
            {
                WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 20_000
            }).WaitAsync(cancellation).ConfigureAwait(false);
            if (navigation != null && !navigation.Ok)
                throw new InvalidOperationException($"抖音页面暂时无法访问（HTTP {navigation.Status}）。");

            JsonElement item = await detail.Task.WaitAsync(TimeSpan.FromSeconds(18), cancellation).ConfigureAwait(false);
            string userAgent = await page.EvaluateAsync<string>("() => navigator.userAgent")
                .WaitAsync(cancellation).ConfigureAwait(false);
            return (item, userAgent);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("没有读到抖音视频音轨。请确认该链接可在未登录的浏览器中播放。");
        }
        catch (PlaywrightException)
        {
            throw new InvalidOperationException("无法打开抖音视频页面。请检查网络及链接是否有效。");
        }
        finally
        {
            page.Response -= ObserveResponse;
        }
    }

    private static async Task<IBrowser> LaunchBrowserAsync(IPlaywright playwright, CancellationToken cancellation)
    {
        foreach (string channel in new[] { "msedge", "chrome" })
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                return await playwright.Chromium.LaunchAsync(new() { Channel = channel, Timeout = 15_000 })
                    .ConfigureAwait(false);
            }
            catch (PlaywrightException) { }
            catch (TimeoutException) { }
        }
        throw new InvalidOperationException("抖音下载需要可正常运行的 Microsoft Edge 或 Google Chrome。");
    }

    private static async Task<bool> DownloadMediaAsync(
        Uri source, string userAgent, string file, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        Uri url = source;
        for (int redirects = 0; redirects <= 3 && IsMediaUrl(url); redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Referrer = DouyinHome;
            request.Headers.UserAgent.ParseAdd(userAgent);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is Uri location)
            {
                url = new Uri(url, location);
                continue;
            }

            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!response.IsSuccessStatusCode || mediaType == null ||
                !(mediaType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)
                    || mediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                    || mediaType == "application/octet-stream"))
                return false;

            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (range?.From != 0 || range.To is null || range.Length != range.To + 1)
                    return false;
            }

            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true);
            await body.CopyToAsync(output, timeout.Token).ConfigureAwait(false);
            return output.Length > 0;
        }
        return false;
    }

    private static JsonElement Property(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;

    private static IEnumerable<JsonElement> Items(JsonElement item) =>
        item.ValueKind == JsonValueKind.Array ? item.EnumerateArray() : [];

    private static string? Text(JsonElement item, string name)
    {
        JsonElement value = Property(item, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static long Number(JsonElement item, string name)
    {
        JsonElement value = Property(item, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : 0;
    }

    private static IEnumerable<Uri> Urls(JsonElement item)
    {
        IEnumerable<JsonElement> values = item.ValueKind == JsonValueKind.Object
            ? new[] { Property(item, "main_url"), Property(item, "backup_url"), Property(item, "fallback_url") }
            : Items(item);
        foreach (var value in values)
        {
            if (value.ValueKind == JsonValueKind.String &&
                Uri.TryCreate(value.GetString(), UriKind.Absolute, out Uri? url) && IsMediaUrl(url))
                yield return url;
        }
    }

    private static bool IsMediaUrl(Uri url) =>
        url.Scheme == "https" && url.IsDefaultPort && url.UserInfo.Length == 0 &&
        (VideoLink.IsDomain(url, "douyin.com") || VideoLink.IsDomain(url, "douyinvod.com")
            || VideoLink.IsDomain(url, "douyinstatic.com") || VideoLink.IsDomain(url, "zjcdn.com"));

    private static string? VideoId(Uri url)
    {
        if (!VideoLink.IsDomain(url, "douyin.com") && !VideoLink.IsDomain(url, "iesdouyin.com"))
            return null;

        string[] segments = url.AbsolutePath.Trim('/').Split('/');
        string? id = segments.Length > 1 && segments[^2] == "video" ? segments[^1] : QueryValue(url, "modal_id");
        return id != null && id.Length > 0 && id.All(char.IsAsciiDigit) ? id : null;
    }

    private static string? QueryValue(Uri uri, string name)
    {
        string prefix = name + "=";
        return uri.Query.TrimStart('?').Split('&')
            .FirstOrDefault(part => part.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
    }
}
