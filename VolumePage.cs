namespace MusicFactory;

internal sealed class VolumePage : TabPage
{
    private readonly TextBox filePath = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, PlaceholderText = "选择要调整的 MP3 或 FLAC"
    };
    private readonly TrackBar gain = new()
    {
        Dock = DockStyle.Fill, Minimum = -60, Maximum = 48, TickFrequency = 12, LargeChange = 6,
        AutoSize = false, Height = 36, AccessibleName = "音量增益，每格半分贝"
    };
    private readonly Label gainText = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private const int TimelineStepsPerSecond = 10;
    private readonly TrackBar timeline = new()
    {
        Dock = DockStyle.Fill, TickStyle = TickStyle.None, SmallChange = 10, LargeChange = 100,
        AutoSize = false, Height = 28, AccessibleName = "试听播放进度"
    };
    private readonly Label timeText = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Button reset = new() { Text = "恢复 0 dB", AutoSize = true };
    private readonly Button original = new() { Text = "试听原音", AutoSize = true };
    private readonly Button adjusted = new() { Text = "试听调整后", AutoSize = true };
    private readonly Button pause = new() { Text = "暂停", AutoSize = true, Enabled = false };
    private readonly Button stop = new() { Text = "停止", AutoSize = true, Enabled = false };
    private readonly Button save = new() { Text = "保存到原文件…", AutoSize = true };
    private readonly System.Windows.Forms.Timer previewTimer = new() { Interval = 80 };
    private readonly Func<Func<IProgress<string>, CancellationToken, Task<string>>, Task> runAsync;
    private VolumeSource? source;
    private VolumePreview? preview;
    private bool playing;
    private bool seekPending;
    private bool resumeAfterDrag;

    internal VolumePage(Func<Func<IProgress<string>, CancellationToken, Task<string>>, Task> runAsync)
        : base("音量调整")
    {
        this.runAsync = runAsync;
        AutoScroll = true;
        TableLayoutPanel fields = MainForm.CreateFields();
        var open = new Button { Text = "选择文件…", AutoSize = true };
        MainForm.AddRow(fields, "音频文件", filePath, open);
        MainForm.AddRow(fields, "音量增益", gain, gainText);
        var gainOptions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        gainOptions.Controls.Add(reset);
        gainOptions.Controls.Add(new Label
        {
            Text = "正值调大，负值调小。调大时会自动限制峰值。",
            AutoSize = true, Margin = new Padding(8, 8, 3, 3)
        });
        MainForm.AddRow(fields, "", gainOptions);
        fields.SetColumnSpan(gainOptions, 2);
        MainForm.AddRow(fields, "试听进度", timeline, timeText);

        var playback = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        playback.Controls.AddRange([original, adjusted, pause, stop]);
        MainForm.AddRow(fields, "播放", playback);
        MainForm.AddRow(fields, "", save);
        Controls.Add(fields);

        open.Click += async (_, _) => await OpenAsync();
        gain.ValueChanged += (_, _) => StopPreview();
        timeline.ValueChanged += (_, _) => UpdateTimeText();
        timeline.Scroll += (_, _) =>
        {
            // Let the current audio play while the thumb is held, then seek once on release.
            if (timeline.Capture)
                seekPending = true;
            else
                SeekPreview();
        };
        timeline.MouseCaptureChanged += (_, _) =>
        {
            if (timeline.Capture || !seekPending)
                return;

            seekPending = false;
            SeekPreview();
        };
        reset.Click += (_, _) => gain.Value = 0;
        original.Click += async (_, _) => await PreviewAsync(useGain: false);
        adjusted.Click += async (_, _) => await PreviewAsync(useGain: true);
        pause.Click += (_, _) => TogglePause();
        stop.Click += (_, _) => ResetPlayback();
        save.Click += async (_, _) => await SaveAsync();
        previewTimer.Tick += (_, _) => FollowPlayback();
        UpdateControls();
    }

    private decimal Gain => gain.Value / 2m;

    private async Task OpenAsync()
    {
        StopPreview();
        using var dialog = MainForm.FileDialog("音频文件 (*.mp3;*.flac)|*.mp3;*.flac");
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        await runAsync(async (_, ct) =>
        {
            source = await AudioVolume.OpenAsync(dialog.FileName, ct);
            filePath.Text = source.Path;
            gain.Value = 0;
            timeline.Value = 0;
            UpdateControls();
            return $"已打开 {source.Path}";
        });
    }

    private async Task PreviewAsync(bool useGain)
    {
        if (source is not { } selected)
            return;

        decimal volume = useGain ? Gain : 0;
        if (preview?.Gain == volume)
        {
            if (!playing)
                StartPlayback();
            return;
        }

        StopPreview();
        await runAsync(async (_, ct) =>
        {
            preview = await VolumePreview.OpenAsync(selected, volume, ct);
            try
            {
                preview.Ended += PreviewEnded;
                preview.Failed += PreviewFailed;
                UpdateControls();
                SeekPreview();
                StartPlayback();
            }
            catch
            {
                StopPreview();
                throw;
            }

            return useGain ? $"正在试听调整后音频（{gainText.Text}）。" : "正在试听原音。";
        });
    }

    private async Task SaveAsync()
    {
        if (source is not { } selected || Gain == 0)
            return;

        StopPreview();
        decimal volume = Gain;
        string message = $"将 {gainText.Text} 的音量调整写入这个文件？\r\n\r\n{selected.Path}";
        if (selected.Format == AudioFormat.Mp3)
            message += "\r\n\r\nMP3 保存时会重新编码。";
        if (MessageBox.Show(this, message, "保存音量调整", MessageBoxButtons.OKCancel,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;

        await runAsync(async (progress, ct) =>
        {
            progress.Report("正在将音量调整应用到整首歌曲…");
            source = await AudioVolume.SaveAsync(selected, volume, ct);
            gain.Value = 0;
            UpdateControls();
            return $"已保存音量调整到 {source.Path}";
        });
    }

    private void UpdateControls()
    {
        bool hasFile = source != null;
        gain.Enabled = original.Enabled = adjusted.Enabled = hasFile;
        reset.Enabled = save.Enabled = hasFile && Gain != 0;
        gainText.Text = $"{Gain:+0.0;-0.0;0} dB";
        timeline.Maximum = (int)Math.Min(int.MaxValue, Math.Ceiling(Duration.TotalSeconds * TimelineStepsPerSecond));
        timeline.Enabled = timeline.Maximum > 0;
        pause.Enabled = stop.Enabled = preview != null;
        pause.Text = playing || preview == null ? "暂停" : "继续";
        UpdateTimeText();
    }

    private TimeSpan Duration => preview?.Duration ?? TimeSpan.FromSeconds(source?.DurationSeconds ?? 0);

    private void UpdateTimeText()
    {
        TimeSpan duration = Duration;
        TimeSpan position = timeline.Value == timeline.Maximum
            ? duration : TimeSpan.FromSeconds((double)timeline.Value / TimelineStepsPerSecond);
        string format = duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss";
        timeText.Text = source == null ? "—" : $"{position.ToString(format)} / {duration.ToString(format)}";
    }

    private void SeekPreview()
    {
        if (preview == null)
            return;

        preview.Position = TimeSpan.FromSeconds((double)timeline.Value / TimelineStepsPerSecond);
        if (resumeAfterDrag)
        {
            resumeAfterDrag = false;
            StartPlayback();
        }
    }

    private void StartPlayback()
    {
        if (preview == null)
            return;

        if (timeline.Value == timeline.Maximum)
        {
            timeline.Value = 0;
            SeekPreview();
        }
        preview.Play();
        playing = true;
        pause.Text = "暂停";
        previewTimer.Start();
    }

    private void TogglePause()
    {
        if (preview == null)
            return;
        if (!playing)
        {
            StartPlayback();
            return;
        }

        preview.Pause();
        playing = false;
        pause.Text = "继续";
        previewTimer.Stop();
        FollowPlayback();
    }

    private void FollowPlayback()
    {
        if (preview != null && !timeline.Capture)
        {
            double step = Math.Floor(preview.Position.TotalSeconds * TimelineStepsPerSecond);
            timeline.Value = (int)Math.Clamp(step, 0, timeline.Maximum);
        }
    }

    private void ResetPlayback()
    {
        preview?.Stop();
        playing = false;
        seekPending = resumeAfterDrag = false;
        previewTimer.Stop();
        timeline.Value = 0;
        UpdateControls();
    }

    private void PreviewEnded(object? sender, EventArgs e)
    {
        previewTimer.Stop();
        playing = false;
        pause.Text = "继续";
        resumeAfterDrag = seekPending;
        if (!seekPending)
            timeline.Value = timeline.Maximum;
    }

    private void PreviewFailed(object? sender, System.Windows.Media.ExceptionEventArgs e)
    {
        StopPreview();
        MessageBox.Show(this, e.ErrorException.Message, "试听播放失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    internal void StopPreview()
    {
        FollowPlayback();
        previewTimer.Stop();
        if (preview != null)
        {
            preview.Ended -= PreviewEnded;
            preview.Failed -= PreviewFailed;
            preview.Dispose();
            preview = null;
        }
        playing = false;
        seekPending = resumeAfterDrag = false;
        UpdateControls();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopPreview();
            previewTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
