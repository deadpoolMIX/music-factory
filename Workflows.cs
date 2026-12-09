using System.Text.Json;

namespace MusicFactory;

internal enum AudioFormat { Mp3, Flac }

internal static class Workflows
{
    internal static Task<string> DownloadVideoAsync(
        string link, string? cookies, string outputFolder, IProgress<string> progress, CancellationToken cancellation)
    {
        VideoLink video = VideoLink.Parse(link);
        return video.Platform == VideoPlatform.Douyin
            ? DownloadDouyinAsync(video.Url, outputFolder, progress, cancellation)
            : DownloadBilibiliAsync(video.Url.AbsoluteUri, cookies, outputFolder, progress, cancellation);
    }

    private static async Task<string> DownloadBilibiliAsync(
        string url, string? cookies, string outputFolder, IProgress<string> progress, CancellationToken cancellation)
    {
        using var work = new WorkFolder();
        var options = new List<string>
        {
            "--ignore-config", "--no-cache-dir", "--no-playlist", "--no-progress",
            "--socket-timeout", "25", "--retries", "2"
        };
        if (!string.IsNullOrWhiteSpace(cookies))
        {
            File.Copy(cookies, Path.Combine(work.Path, "cookies.txt"));
            options.AddRange(["--cookies", "cookies.txt"]);
        }

        progress.Report("正在下载所选分 P 的音轨和视频封面…");
        ToolResult download = await ToolRunner.RunAsync("yt-dlp", work.Path,
            [.. options, "-f", "ba/b", "--write-info-json", "--write-thumbnail", "-o", "source.%(ext)s",
                "--print-to-file", "after_move:%(filepath)s", "media-path.txt", "--", url], cancellation)
            .ConfigureAwait(false);
        download.EnsureSuccess("yt-dlp");

        string media = await ReadDownloadedPathAsync(work.Path, cancellation).ConfigureAwait(false);
        using var info = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(work.Path, "source.info.json"), cancellation).ConfigureAwait(false));
        string title = ReadString(info.RootElement, "title") ?? ReadString(info.RootElement, "id") ?? "B站音频";
        string? artist = ReadString(info.RootElement, "artist");
        CoverImage? cover = await ReadThumbnailAsync(work.Path, progress, cancellation).ConfigureAwait(false);

        progress.Report("正在生成 FLAC 并嵌入封面…");
        const string flac = "result.flac";
        await EncodeAsync(work.Path, media, flac, AudioFormat.Flac, cancellation).ConfigureAwait(false);
        string finished = Path.Combine(work.Path, flac);
        Tags.SetVideoTags(finished, title, artist, cover);

        progress.Report("正在检查并转换可用字幕…");
        ToolResult subtitles = await ToolRunner.RunAsync("yt-dlp", work.Path,
            [.. options, "--skip-download", "--write-subs", "--write-auto-subs", "--sub-langs", "all,-danmaku",
                "--sub-format", "srt", "-o", "captions.%(ext)s", "--", url], cancellation).ConfigureAwait(false);
        var lyrics = await Lyrics.ReadAsync(work.Path, cancellation).ConfigureAwait(false);

        string lyricStatus = lyrics != null ? $"已生成 LRC（{lyrics.Value.Language}）。"
            : subtitles.ExitCode != 0 ? "字幕读取失败，已保留 FLAC。"
            : subtitles.Error.Contains("only available when logged in", StringComparison.OrdinalIgnoreCase)
                ? "该视频的字幕需要登录。可选择 B 站 Cookie 文件后重试。"
                : "未取得可用字幕。";
        cancellation.ThrowIfCancellationRequested();
        string path = AudioFiles.Export(finished, outputFolder, title, lyrics?.Content);
        string coverStatus = cover == null ? "\r\n未取得可嵌入的视频封面。" : "";
        return $"已保存 {path}\r\n{lyricStatus}{coverStatus}";
    }

    private static async Task<string> DownloadDouyinAsync(
        Uri url, string outputFolder, IProgress<string> progress, CancellationToken cancellation)
    {
        using var work = new WorkFolder();
        progress.Report("正在读取抖音视频的可用音轨…");
        var (media, title) = await DouyinSource.DownloadAsync(url, work.Path, progress, cancellation)
            .ConfigureAwait(false);

        progress.Report("正在生成 MP3…");
        string codec = await ReadAudioCodecAsync(work.Path, media, cancellation).ConfigureAwait(false);
        string mp3 = Path.Combine(work.Path, "result.mp3");
        await EncodeAsync(work.Path, media, mp3, AudioFormat.Mp3, cancellation, copyAudio: codec == "mp3")
            .ConfigureAwait(false);
        Tags.SetVideoTags(mp3, title, null, null);
        cancellation.ThrowIfCancellationRequested();
        return $"已保存 {AudioFiles.Export(mp3, outputFolder, title)}";
    }

    internal static async Task<string> ConvertNcmAsync(
        string input, AudioFormat format, string outputFolder, IProgress<string> progress, CancellationToken cancellation)
    {
        if (!Path.GetExtension(input).Equals(".ncm", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请选择网易云 .ncm 文件。");

        using var work = new WorkFolder();
        const string stagedInput = "input.ncm";
        const string unpacked = "unpacked";
        File.Copy(input, Path.Combine(work.Path, stagedInput));
        Directory.CreateDirectory(Path.Combine(work.Path, unpacked));
        progress.Report("正在调用 ncmdump 还原音频…");
        ToolResult dump = await ToolRunner.RunAsync("ncmdump", work.Path,
            [stagedInput, "-o", unpacked], cancellation).ConfigureAwait(false);
        dump.EnsureSuccess("ncmdump");
        string[] decoded = Directory.GetFiles(Path.Combine(work.Path, unpacked));
        if (decoded.Length != 1)
            throw new InvalidOperationException($"ncmdump 未生成可用音频。\n{(dump.Error + "\n" + dump.Output).Trim()}");

        string audio = decoded[0];
        string codec = await ReadAudioCodecAsync(work.Path, audio, cancellation).ConfigureAwait(false);

        string extension = format == AudioFormat.Mp3 ? ".mp3" : ".flac";
        if (codec is "mp3" or "flac")
        {
            string normalized = Path.Combine(work.Path, "decoded." + codec);
            File.Move(audio, normalized);
            audio = normalized;
        }

        if (("." + codec) != extension)
        {
            progress.Report($"正在编码为 {extension[1..].ToUpperInvariant()}…");
            string converted = Path.Combine(work.Path, "result" + extension);
            await EncodeAsync(work.Path, audio, converted, format, cancellation).ConfigureAwait(false);
            if (codec is "mp3" or "flac")
                Tags.CopyPictures(audio, converted);
            audio = converted;
        }

        cancellation.ThrowIfCancellationRequested();
        string path = AudioFiles.Export(audio, outputFolder, Path.GetFileNameWithoutExtension(input));
        return $"已保存 {path}";
    }

    private static async Task<string> ReadAudioCodecAsync(string work, string input, CancellationToken cancellation)
    {
        ToolResult probe = await ToolRunner.RunAsync("ffprobe", work,
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=codec_name",
                "-of", "default=nw=1:nk=1", input], cancellation).ConfigureAwait(false);
        probe.EnsureSuccess("ffprobe");
        string codec = probe.Output.Trim();
        return codec.Length > 0 ? codec : throw new InvalidOperationException("源文件没有可用音轨。");
    }

    private static async Task EncodeAsync(
        string work, string input, string output, AudioFormat format, CancellationToken cancellation, bool copyAudio = false)
    {
        string[] codec = copyAudio ? ["-c:a", "copy"] : AudioEncoder(format);
        ToolResult result = await ToolRunner.RunAsync("ffmpeg", work,
            ["-nostdin", "-v", "error", "-i", input, "-map", "0:a:0", "-map_metadata", "0",
                .. codec, output], cancellation).ConfigureAwait(false);
        result.EnsureSuccess("FFmpeg");
    }

    internal static string[] AudioEncoder(AudioFormat format) =>
        format == AudioFormat.Mp3 ? ["-c:a", "libmp3lame", "-q:a", "0"] : ["-c:a", "flac"];

    private static async Task<CoverImage?> ReadThumbnailAsync(
        string work, IProgress<string> progress, CancellationToken cancellation)
    {
        string[] extensions = [".jpg", ".jpeg", ".png", ".webp", ".avif"];
        string? thumbnail = Directory.EnumerateFiles(work, "source.*").FirstOrDefault(file =>
            extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase));
        if (thumbnail == null)
            return null;

        try
        {
            if (Path.GetExtension(thumbnail).ToLowerInvariant() is ".jpeg" or ".jpg" or ".png")
                return CoverImage.FromFile(thumbnail);

            const string cover = "cover.jpg";
            ToolResult result = await ToolRunner.RunAsync("ffmpeg", work,
                ["-nostdin", "-v", "error", "-i", thumbnail, "-frames:v", "1", "-q:v", "2", "-update", "1", cover],
                cancellation).ConfigureAwait(false);
            result.EnsureSuccess("FFmpeg");
            return CoverImage.FromFile(Path.Combine(work, cover));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException)
        {
            progress.Report($"视频封面处理失败：{error.Message}");
            return null;
        }
    }

    private static async Task<string> ReadDownloadedPathAsync(string work, CancellationToken cancellation)
    {
        string[] paths = await File.ReadAllLinesAsync(Path.Combine(work, "media-path.txt"), cancellation)
            .ConfigureAwait(false);
        if (paths.Length != 1)
            throw new InvalidOperationException("该链接未返回单个可下载视频。");

        string media = Path.GetFullPath(paths[0], work);
        if (!string.Equals(Path.GetDirectoryName(media), work, StringComparison.OrdinalIgnoreCase) || !File.Exists(media))
            throw new InvalidOperationException("找不到已下载的音轨。");

        return media;
    }

    private static string? ReadString(JsonElement json, string name) =>
        json.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

}
