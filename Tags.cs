using System.Drawing.Imaging;
using TagLib;
using File = System.IO.File;
using MediaFile = TagLib.File;

namespace MusicFactory;

internal sealed record CoverImage(byte[] Data, string MimeType)
{
    internal static CoverImage FromFile(string path)
    {
        if (new FileInfo(path).Length > 15 * 1024 * 1024)
            throw new InvalidOperationException("封面图片须小于或等于 15 MB。");

        byte[] bytes = File.ReadAllBytes(path);
        using var stream = new MemoryStream(bytes);
        using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
        if (image.RawFormat.Equals(ImageFormat.Jpeg))
            return new CoverImage(bytes, "image/jpeg");
        if (image.RawFormat.Equals(ImageFormat.Png))
            return new CoverImage(bytes, "image/png");

        throw new InvalidOperationException("请选择 JPEG 或 PNG 图片。");
    }

    internal static CoverImage? FromPicture(IPicture? picture) =>
        picture == null ? null : new CoverImage(picture.Data.Data, picture.MimeType);

    internal Picture ToPicture(PictureType type, string description) => new()
    {
        Data = new ByteVector(Data),
        MimeType = MimeType,
        Type = type,
        Description = description
    };
}

internal sealed record SongTags(string Title, string Album, string Artist);

internal sealed record SongInfo(
    string Path, SongTags Tags, CoverImage? TrackCover, CoverImage? AlbumCover,
    long Length, DateTime LastWriteTime, string? LyricsPath);

internal static class Tags
{
    private const string TrackCoverDescription = "MusicFactory Track Cover";
    private const string AlbumCoverDescription = "MusicFactory Album Cover";

    internal static SongInfo Read(string path)
    {
        ValidateFormat(path);
        using var media = MediaFile.Create(path, ReadStyle.None);
        var (track, album) = FindCovers(media.Tag.Pictures);
        var fileInfo = new FileInfo(path);
        string sidecar = Path.ChangeExtension(path, ".lrc");
        return new SongInfo(
            path, new SongTags(media.Tag.Title ?? "", media.Tag.Album ?? "", media.Tag.JoinedPerformers ?? ""),
            CoverImage.FromPicture(track), CoverImage.FromPicture(album),
            fileInfo.Length, fileInfo.LastWriteTimeUtc, File.Exists(sidecar) ? sidecar : null);
    }

    internal static SongInfo Save(
        SongInfo original, SongTags changes, bool coversChanged, CoverImage? track, CoverImage? album,
        CancellationToken cancellation)
    {
        ConfirmUnchanged(original);
        string directory = Path.GetDirectoryName(original.Path)!;
        string extension = Path.GetExtension(original.Path);
        string destination = original.Path;
        if (!string.IsNullOrWhiteSpace(changes.Title) && !string.IsNullOrWhiteSpace(changes.Artist))
        {
            string name = AudioFiles.SafeName($"{changes.Title.Trim()}-{changes.Artist.Trim()}");
            destination = Path.Combine(directory, name + extension);
        }

        bool rename = !string.Equals(destination, original.Path, StringComparison.Ordinal);
        if (rename)
            CheckDestination(original.Path, destination);

        string? sourceLyrics = original.LyricsPath;
        string? destinationLyrics = null;
        if (sourceLyrics != null)
        {
            if (!File.Exists(sourceLyrics))
                throw new FileNotFoundException("找不到关联的歌词文件，请重新添加或清除关联。", sourceLyrics);

            destinationLyrics = Path.Combine(Path.GetDirectoryName(sourceLyrics)!,
                Path.GetFileNameWithoutExtension(destination) + Path.GetExtension(sourceLyrics));
            CheckDestination(sourceLyrics, destinationLyrics);
        }
        else if (rename)
            CheckDestination(Path.ChangeExtension(original.Path, ".lrc"), Path.ChangeExtension(destination, ".lrc"));
        bool renameLyrics = !string.Equals(sourceLyrics, destinationLyrics, StringComparison.Ordinal);

        string temp = Path.Combine(directory, $".musicfactory-{Guid.NewGuid():N}{extension}");
        try
        {
            File.Copy(original.Path, temp);
            using (var media = MediaFile.Create(temp, ReadStyle.None))
            {
                if (changes.Title != original.Tags.Title)
                    media.Tag.Title = changes.Title;
                if (changes.Album != original.Tags.Album)
                    media.Tag.Album = changes.Album;
                if (changes.Artist != original.Tags.Artist)
                    media.Tag.Performers = string.IsNullOrWhiteSpace(changes.Artist) ? [] : [changes.Artist];
                if (coversChanged)
                    WriteCovers(media.Tag, track, album);
                media.Save();
            }
            SongInfo saved = Read(temp);
            cancellation.ThrowIfCancellationRequested();
            ConfirmUnchanged(original);
            if (renameLyrics)
                File.Move(sourceLyrics!, destinationLyrics!);
            try
            {
                if (rename)
                    PublishRenamedSong(original.Path, destination, temp);
                else
                    File.Replace(temp, original.Path, null);
            }
            catch
            {
                if (renameLyrics)
                    File.Move(destinationLyrics!, sourceLyrics!);
                throw;
            }
            return saved with { Path = destination, LyricsPath = destinationLyrics };
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static void CheckDestination(string original, string destination)
    {
        if (!string.Equals(original, destination, StringComparison.OrdinalIgnoreCase) && Path.Exists(destination))
            throw new IOException($"目标名称已存在，请修改歌名或歌手名。\r\n{destination}");
    }

    private static void PublishRenamedSong(string original, string destination, string edited)
    {
        string backup = edited + ".original";
        File.Move(original, backup);
        try
        {
            File.Move(edited, destination);
        }
        catch
        {
            File.Move(backup, original);
            throw;
        }
        try { File.Delete(backup); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static void SetVideoTags(string path, string title, string? artist, CoverImage? cover)
    {
        using var media = MediaFile.Create(path, ReadStyle.None);
        media.Tag.Title = title;
        if (!string.IsNullOrWhiteSpace(artist))
            media.Tag.Performers = [artist];
        if (cover != null)
            WriteCovers(media.Tag, cover, null);
        media.Save();
    }

    internal static void CopyPictures(string input, string output)
    {
        using var source = MediaFile.Create(input, ReadStyle.None);
        if (source.Tag.Pictures.Length == 0)
            return;

        using var target = MediaFile.Create(output, ReadStyle.None);
        target.Tag.Pictures = source.Tag.Pictures;
        target.Save();
    }

    private static void ValidateFormat(string path)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".mp3" or ".flac"))
            throw new InvalidOperationException("请选择 MP3 或 FLAC 音频。");
    }

    private static void ConfirmUnchanged(SongInfo original)
    {
        var info = new FileInfo(original.Path);
        if (!info.Exists || info.Length != original.Length || info.LastWriteTimeUtc != original.LastWriteTime)
            throw new IOException("音频已被其他程序更改。请重新打开文件后再编辑。");
    }

    private static (IPicture? Track, IPicture? Album) FindCovers(IPicture[] pictures)
    {
        IPicture? track = pictures.FirstOrDefault(picture => picture.Description == TrackCoverDescription);
        IPicture? album = pictures.FirstOrDefault(picture => picture.Description == AlbumCoverDescription)
            ?? pictures.FirstOrDefault(picture =>
                picture.Type == PictureType.FrontCover && !ReferenceEquals(picture, track))
            ?? pictures.FirstOrDefault(picture =>
                picture.Type == PictureType.Other && !ReferenceEquals(picture, track));
        return (track, album);
    }

    private static void WriteCovers(Tag tag, CoverImage? track, CoverImage? album)
    {
        IPicture[] original = tag.Pictures;
        var (oldTrack, oldAlbum) = FindCovers(original);
        var pictures = new List<IPicture>();
        if (album != null)
            pictures.Add(album.ToPicture(PictureType.FrontCover, AlbumCoverDescription));
        if (track != null)
            pictures.Add(track.ToPicture(
                album == null ? PictureType.FrontCover : PictureType.Other, TrackCoverDescription));

        foreach (IPicture picture in original)
        {
            if (!ReferenceEquals(picture, oldTrack) && !ReferenceEquals(picture, oldAlbum))
                pictures.Add(picture);
        }
        tag.Pictures = pictures.ToArray();
    }
}
