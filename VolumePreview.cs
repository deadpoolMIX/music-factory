using System.Windows.Media;

namespace MusicFactory;

internal sealed class VolumePreview : IDisposable
{
    private readonly MediaPlayer player = new();
    private readonly WorkFolder work = new();

    private VolumePreview(decimal gain) => Gain = gain;

    internal decimal Gain { get; }
    internal TimeSpan Duration { get; private set; }
    internal TimeSpan Position
    {
        get => player.Position;
        set => player.Position = value < Duration ? value : Duration;
    }

    internal event EventHandler Ended
    {
        add => player.MediaEnded += value;
        remove => player.MediaEnded -= value;
    }

    internal event EventHandler<ExceptionEventArgs> Failed
    {
        add => player.MediaFailed += value;
        remove => player.MediaFailed -= value;
    }

    internal static async Task<VolumePreview> OpenAsync(
        VolumeSource source, decimal gain, CancellationToken cancellation)
    {
        var preview = new VolumePreview(gain);
        try
        {
            string path = Path.Combine(preview.work.Path, "preview.wav");
            await AudioVolume.RenderPreviewAsync(source, gain, path, cancellation);
            await preview.OpenFileAsync(path, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return preview;
        }
        catch
        {
            preview.Dispose();
            throw;
        }
    }

    private async Task OpenFileAsync(string path, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Opened(object? sender, EventArgs e) => ready.TrySetResult();
        void Failed(object? sender, ExceptionEventArgs e) => ready.TrySetException(e.ErrorException);

        player.MediaOpened += Opened;
        player.MediaFailed += Failed;
        try
        {
            player.Open(new Uri(path));
            await ready.Task.WaitAsync(cancellation);
            if (!player.HasAudio || !player.NaturalDuration.HasTimeSpan)
                throw new InvalidOperationException("无法播放试听音频。");
            Duration = player.NaturalDuration.TimeSpan;
        }
        finally
        {
            player.MediaOpened -= Opened;
            player.MediaFailed -= Failed;
        }
    }

    internal void Play() => player.Play();
    internal void Pause() => player.Pause();
    internal void Stop() => player.Stop();

    public void Dispose()
    {
        player.Close();
        work.Dispose();
    }
}
