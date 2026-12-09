<p align="center">
  <img src="assets/music-factory.png" alt="音乐工厂图标" width="48" height="48">
</p>

<h1 align="center">音乐工厂 · Music Factory</h1>

<p align="center">Windows 音频工具箱，支持提取视频音频、转换 NCM、整理歌曲信息和调整音量。</p>

<p align="center">
  <a href="https://github.com/deadpoolMIX/music-factory/releases/latest/download/MusicFactory-win-x64.zip"><strong>⬇️ 下载 Windows x64 便携版</strong></a>
  · <a href="https://github.com/deadpoolMIX/music-factory/releases/latest">版本说明</a>
  · <a href="https://mixall.top/works/music-factory/">界面截图</a>
</p>

## 🎵 功能

| 功能 | 能做什么 |
| --- | --- |
| 📥 视频音频下载 | 粘贴 B 站或抖音的视频链接、短链或分享文案。B 站导出带封面的 FLAC，有可用字幕时生成 LRC，支持选择分 P。抖音导出 MP3，支持游客可播放的视频。 |
| 🔄 网易云 NCM 转换 | 将 `.ncm` 转成 MP3 或 FLAC，保留源文件。源音轨已是目标格式时直接保留。 |
| 🏷️ 歌曲信息编辑 | 修改 MP3 或 FLAC 的歌名、歌手、专辑及封面。可分别设置歌曲和专辑封面，按「歌名-歌手」保存并同步改名关联的 LRC。 |
| 🔊 音量调整 | 用滑杆调整 MP3 或 FLAC 的音量，试听整首原音或调整后的效果，再保存到原文件。调大音量时自动限制峰值。 |

## 🚀 开始使用

下载 ZIP，完整解压后双击里面的 `MusicFactory.exe`。便携版内置 .NET 运行时，请将程序和同目录的 `tools` 等文件一起保留。抖音下载使用本机 Edge 或 Chrome 的临时游客会话。

<details>
<summary>使用细节</summary>

- B 站链接默认下载第 1 P，带 `?p=N` 时下载指定分 P。字幕优先选择人工中文字幕，其次是 AI 中文字幕。登录后才可用的字幕支持手动选择 Netscape 格式的 B 站 Cookie 文件。 [Cookie 文件说明](https://github.com/yt-dlp/yt-dlp/wiki/FAQ#how-do-i-pass-cookies-to-yt-dlp)
- 歌曲信息编辑会自动关联同目录的同名 LRC，也可以手动选歌词。保存标签时保留歌词内容和音频编码。两张封面都存在时，播放器优先读取专辑封面。
- 下载和转换各自记住上次的输出目录，输出同名时自动编号。音量调整保存回源文件，MP3 保存时会重新编码。

</details>

## 🛠️ 从源码构建

在 Windows x64 环境安装 .NET 10 SDK 和 PowerShell 7，在项目目录运行以下命令。脚本会下载并校验随包工具，输出位于 `dist/MusicFactory`。

```powershell
pwsh -File .\Build-Portable.ps1
```

<details>
<summary>随包组件与对应源码</summary>


- yt-dlp 2026.10.26。此 Windows 发行可执行文件含 PyInstaller 和上游打包的依赖，整包采用 GPL-3.0-or-later。 [对应源代码及打包说明](https://github.com/yt-dlp/yt-dlp/tree/2026.10.26#licensing)
- FFmpeg 和 ffprobe。使用 8.1 分支的 Windows x64 LGPL 动态链接构建，版本为 `n8.1.4-6-gb017be31ff`。构建脚本优先从本项目的 Release 获取固定版本，避免上游清理每日构建后无法重建。 [对应 FFmpeg 源码](https://github.com/FFmpeg/FFmpeg/tree/b017be31ff) · [固定版本归档](https://github.com/deadpoolMIX/music-factory/releases/download/v1.0.0/ffmpeg-n8.1.4-6-gb017be31ff-win64-lgpl-shared-8.1.zip) · [构建脚本](https://github.com/FFmpeg-Builds/FFmpeg-Builds)
- ncmdump 1.5.1。程序调用上游 Windows CLI。 [对应源代码与依赖清单](https://github.com/taurusxin/ncmdump/tree/1.5.1) · [二进制发布](https://github.com/taurusxin/ncmdump/releases/tag/1.5.1)
- TagLibSharp 2.3.0。作为独立 DLL 随包分发，许可证为 LGPL-2.1-or-later。 [对应源代码](https://github.com/mono/taglib-sharp/tree/TaglibSharp-2.3.0.0)
- Playwright for .NET 1.65.1。用于在本机 Edge 或 Chrome 中开启临时抖音游客会话。 [对应源码](https://github.com/microsoft/playwright-dotnet/tree/v1.65.1)
- .NET 10 Windows Desktop 自包含运行时。 [运行时](https://github.com/dotnet/runtime) · [Windows Forms](https://github.com/dotnet/winforms)

随包的 `licenses` 目录包含组件许可文本及可用的第三方声明。

</details>
