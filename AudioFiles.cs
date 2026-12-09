using System.Text;
using System.Text.RegularExpressions;

namespace MusicFactory;

internal sealed class WorkFolder : IDisposable
{
    internal WorkFolder()
    {
        Path = Directory.CreateTempSubdirectory("MusicFactory-").FullName;
    }

    internal string Path { get; }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal static partial class AudioFiles
{
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedFileName();

    internal static string Export(string source, string folder, string name, string? lyrics = null)
    {
        Directory.CreateDirectory(folder);
        string stem = SafeName(name);
        string extension = Path.GetExtension(source).ToLowerInvariant();
        string stagingName = $".musicfactory-{Guid.NewGuid():N}";
        string stagedAudio = Path.Combine(folder, stagingName + extension);
        string stagedLyrics = Path.Combine(folder, stagingName + ".lrc");
        try
        {
            File.Copy(source, stagedAudio);
            if (lyrics != null)
                File.WriteAllText(stagedLyrics, lyrics, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            for (int number = 1; ; number++)
            {
                string candidate = number == 1 ? stem : $"{stem} ({number})";
                string audioPath = Path.Combine(folder, candidate + extension);
                string lyricsPath = Path.Combine(folder, candidate + ".lrc");
                if (Path.Exists(audioPath) || Path.Exists(lyricsPath))
                    continue;

                try { File.Move(stagedAudio, audioPath); }
                catch (IOException) when (Path.Exists(audioPath)) { continue; }

                if (lyrics == null)
                    return audioPath;

                try
                {
                    File.Move(stagedLyrics, lyricsPath);
                    return audioPath;
                }
                catch (IOException) when (Path.Exists(lyricsPath))
                {
                    File.Move(audioPath, stagedAudio);
                }
                catch
                {
                    File.Delete(audioPath);
                    throw;
                }
            }
        }
        finally
        {
            File.Delete(stagedAudio);
            File.Delete(stagedLyrics);
        }
    }

    internal static string SafeName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string stem = new(name.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
        stem = stem.Trim().TrimEnd('.', ' ');
        if (stem.Length > 120)
        {
            int length = char.IsHighSurrogate(stem[119]) ? 119 : 120;
            stem = stem[..length].TrimEnd('.', ' ');
        }
        if (stem.Length == 0)
            return "未命名";

        return ReservedFileName().IsMatch(stem) ? "_" + stem : stem;
    }
}
