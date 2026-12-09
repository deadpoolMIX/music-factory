using System.Diagnostics;
using System.Text;

namespace MusicFactory;

internal sealed record ToolResult(int ExitCode, string Output, string Error)
{
    internal void EnsureSuccess(string tool)
    {
        if (ExitCode == 0)
            return;

        string details = string.IsNullOrWhiteSpace(Error) ? Output : Error;
        throw new InvalidOperationException($"{tool} 执行失败（退出码 {ExitCode}）。\n{details.Trim()}");
    }
}

internal static class ToolRunner
{
    internal static async Task<ToolResult> RunAsync(
        string tool, string workingDirectory, IEnumerable<string> arguments, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo
        {
            FileName = Find(tool),
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"无法启动 {tool}。");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited) { }

            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(output, error).ConfigureAwait(false);
            throw;
        }

        return new ToolResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }

    private static string Find(string tool)
    {
        string fileName = tool + ".exe";
        string toolFolder = tool == "ffprobe" ? "ffmpeg" : tool;
        string bundled = Path.Combine(AppContext.BaseDirectory, "tools", toolFolder, fileName);
        if (File.Exists(bundled))
            return bundled;

        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string folder = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(folder))
                continue;

            string candidate = Path.Combine(folder, fileName);
            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException($"找不到 {fileName}。请检查软件目录中的 tools 文件夹。");
    }
}
