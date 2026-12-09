using System.Globalization;
using System.Text.Json;

namespace MusicFactory;

internal sealed record VolumeSource(
    string Path, AudioFormat Format, double DurationSeconds, long Length, DateTime LastWriteTimeUtc)
{
    internal void ConfirmUnchanged()
    {
        var current = new FileInfo(Path);
        if (!current.Exists || current.Length != Length || current.LastWriteTimeUtc != LastWriteTimeUtc)
            throw new IOException("音频文件已变化。请重新选择文件后再调整音量。");
    }
}

internal static class AudioVolume
{
    internal static async Task<VolumeSource> OpenAsync(string path, CancellationToken cancellation)
    {
        path = Path.GetFullPath(path);
        AudioFormat format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp3" => AudioFormat.Mp3,
            ".flac" => AudioFormat.Flac,
            _ => throw new InvalidOperationException("请选择 MP3 或 FLAC 音频。")
        };
        var file = new FileInfo(path);
        long length = file.Length;
        DateTime lastWrite = file.LastWriteTimeUtc;
        ToolResult probe = await ToolRunner.RunAsync("ffprobe", file.DirectoryName!,
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "format=duration:stream=codec_name",
                "-of", "json", path], cancellation).ConfigureAwait(false);
        probe.EnsureSuccess("ffprobe");
        using var information = JsonDocument.Parse(probe.Output);
        JsonElement root = information.RootElement;
        string codec = format == AudioFormat.Mp3 ? "mp3" : "flac";
        if (!root.TryGetProperty("streams", out JsonElement streams) || streams.GetArrayLength() == 0
            || streams[0].GetProperty("codec_name").GetString() != codec
            || !root.TryGetProperty("format", out JsonElement container)
            || !container.TryGetProperty("duration", out JsonElement durationValue)
            || !double.TryParse(durationValue.GetString(), CultureInfo.InvariantCulture, out double duration)
            || !double.IsFinite(duration) || duration <= 0 || duration > int.MaxValue)
            throw new InvalidOperationException("无法读取与文件扩展名匹配的音轨和时长。");

        var source = new VolumeSource(path, format, duration, length, lastWrite);
        source.ConfirmUnchanged();
        return source;
    }

    internal static async Task RenderPreviewAsync(
        VolumeSource source, decimal gain, string output, CancellationToken cancellation)
    {
        source.ConfirmUnchanged();
        ToolResult result = await ToolRunner.RunAsync("ffmpeg", Path.GetDirectoryName(output)!,
            ["-nostdin", "-v", "error", "-n", "-i", source.Path, "-map", "0:a:0", .. GainFilter(gain),
                "-ac", "2", "-ar", "48000", "-c:a", "pcm_s16le", "-map_metadata", "-1", output],
            cancellation).ConfigureAwait(false);
        result.EnsureSuccess("FFmpeg");
        source.ConfirmUnchanged();
    }

    internal static async Task<VolumeSource> SaveAsync(
        VolumeSource source, decimal gain, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        source.ConfirmUnchanged();
        if (gain == 0)
            return source;

        string directory = Path.GetDirectoryName(source.Path)!;
        string staging = Path.Combine(directory, $".musicfactory-{Guid.NewGuid():N}{Path.GetExtension(source.Path)}");
        try
        {
            ToolResult result = await ToolRunner.RunAsync("ffmpeg", directory,
                ["-nostdin", "-v", "error", "-n", "-i", source.Path, "-map", "0:a:0", "-map", "0:v?",
                    "-map_metadata", "0", .. GainFilter(gain), .. Workflows.AudioEncoder(source.Format),
                    "-c:v", "copy", staging], cancellation).ConfigureAwait(false);
            result.EnsureSuccess("FFmpeg");
            VolumeSource encoded = await OpenAsync(staging, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            source.ConfirmUnchanged();
            File.Replace(staging, source.Path, null);
            return encoded with { Path = source.Path };
        }
        finally
        {
            File.Delete(staging);
        }
    }

    private static string[] GainFilter(decimal gain)
    {
        if (gain == 0)
            return [];

        string volume = FormattableString.Invariant($"volume={gain}dB");
        if (gain > 0)
            volume += ",alimiter=limit=0.89125:level=0:latency=1";
        return ["-af", volume];
    }
}
