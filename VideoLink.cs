using System.Text.RegularExpressions;

namespace MusicFactory;

internal enum VideoPlatform { Bilibili, Douyin }

internal sealed partial record VideoLink(Uri Url, VideoPlatform Platform)
{
    [GeneratedRegex("""https?://[^\s<>"'，。；！？、（）【】「」《》]+""", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    internal static VideoLink Parse(string text)
    {
        foreach (Match match in UrlPattern().Matches(text))
        {
            string candidate = match.Value.TrimEnd(')', ']', '}', '.', ',', ';', '!');
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri)
                || uri.UserInfo.Length != 0 || !uri.IsDefaultPort)
                continue;

            if (IsDomain(uri, "bilibili.com") || IsDomain(uri, "b23.tv"))
                return new VideoLink(uri, VideoPlatform.Bilibili);
            if (IsDomain(uri, "douyin.com") || IsDomain(uri, "iesdouyin.com"))
                return new VideoLink(uri, VideoPlatform.Douyin);
        }

        throw new InvalidOperationException("请输入 B 站或抖音的视频链接，也可以粘贴含链接的分享文案。");
    }

    internal static bool IsDomain(Uri uri, string domain) =>
        uri.IdnHost.Equals(domain, StringComparison.OrdinalIgnoreCase)
        || uri.IdnHost.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}
