using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace MusicFactory;

internal static partial class Lyrics
{
    [GeneratedRegex(@"\r?\n[ \t]*\r?\n")]
    private static partial Regex SubtitleBlocks();

    [GeneratedRegex(@"(?m)^(?<h>\d{2,}):(?<m>\d{2}):(?<s>\d{2})[,.](?<ms>\d{3})[ \t]+-->[^\r\n]*\r?\n")]
    private static partial Regex CueTiming();

    [GeneratedRegex(@"</?[a-zA-Z][^>]*>|\{\\an\d\}")]
    private static partial Regex SubtitleMarkup();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    internal static async Task<(string Language, string Content)?> ReadAsync(
        string folder, CancellationToken cancellation)
    {
        IEnumerable<string> files = Directory.EnumerateFiles(folder, "captions.*.srt")
            .OrderBy(file => LanguagePriority(LanguageOf(file)))
            .ThenBy(file => LanguageOf(file), StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            string source = await File.ReadAllTextAsync(file, cancellation).ConfigureAwait(false);
            string lyrics = ToLrc(source);
            if (lyrics.Length != 0)
                return (LanguageOf(file), lyrics);
        }

        return null;
    }

    internal static string ToLrc(string source)
    {
        var cues = new List<(long Time, string Text)>();
        foreach (string block in SubtitleBlocks().Split(source.TrimStart('\ufeff')))
        {
            Match timing = CueTiming().Match(block);
            if (!timing.Success || !int.TryParse(timing.Groups["h"].Value, out int hours))
                continue;

            int minutes = int.Parse(timing.Groups["m"].Value, CultureInfo.InvariantCulture);
            int seconds = int.Parse(timing.Groups["s"].Value, CultureInfo.InvariantCulture);
            int milliseconds = int.Parse(timing.Groups["ms"].Value, CultureInfo.InvariantCulture);
            long time = ((hours * 60L + minutes) * 60 + seconds) * 100 + milliseconds / 10;
            string body = block[(timing.Index + timing.Length)..];
            string words = WebUtility.HtmlDecode(SubtitleMarkup().Replace(body, ""));
            words = Whitespace().Replace(words, " ").Trim();
            if (words.Length > 0)
                cues.Add((time, words));
        }

        IEnumerable<string> lines = cues.OrderBy(cue => cue.Time).Select(cue =>
            FormattableString.Invariant($"[{cue.Time / 6000:00}:{cue.Time / 100 % 60:00}.{cue.Time % 100:00}]{cue.Text}"));
        return cues.Count == 0 ? "" : string.Join("\r\n", lines) + "\r\n";
    }

    private static string LanguageOf(string file) => Path.GetFileNameWithoutExtension(file)["captions.".Length..];

    private static int LanguagePriority(string language)
    {
        bool automatic = language.StartsWith("ai-", StringComparison.OrdinalIgnoreCase);
        string code = automatic ? language[3..] : language;
        bool chinese = code.Equals("zh", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("zh-", StringComparison.OrdinalIgnoreCase)
            || code.Equals("yue", StringComparison.OrdinalIgnoreCase);
        return (chinese ? 0 : 2) + (automatic ? 1 : 0);
    }
}
