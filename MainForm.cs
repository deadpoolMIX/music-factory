namespace MusicFactory;

internal sealed class MainForm : Form
{
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly TextBox status = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window
    };
    private readonly Button cancel = new() { Text = "取消任务", AutoSize = true, Enabled = false };
    private readonly Button saveTags = new() { Text = "保存并按歌名-歌手命名", AutoSize = true, Enabled = false };
    private readonly TextBox songTitle = new() { Dock = DockStyle.Fill };
    private readonly TextBox songAlbum = new() { Dock = DockStyle.Fill };
    private readonly TextBox songArtist = new() { Dock = DockStyle.Fill };
    private readonly TextBox songPath = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly TextBox lyricsPath = new() { Dock = DockStyle.Fill, ReadOnly = true, PlaceholderText = "可选，只同步文件名" };
    private readonly TextBox cookies = new() { Dock = DockStyle.Fill, PlaceholderText = "留空使用游客模式" };
    private readonly string settingsDirectory;
    private readonly List<(TextBox Field, string File, string InitialValue)> rememberedPaths = [];
    private readonly CoverEditor trackCover = new("歌曲封面");
    private readonly CoverEditor albumCover = new("专辑封面");
    private SongInfo? currentSong;
    private CancellationTokenSource? operation;
    private bool closeWhenFinished;

    internal MainForm(string? settingsDirectory = null)
    {
        this.settingsDirectory = settingsDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicFactory");
        RememberPath(cookies, "cookie-path.txt", "");

        Text = "音乐工厂";
        ClientSize = new Size(770, 590);
        MinimumSize = new Size(690, 560);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9F);
        AutoScaleMode = AutoScaleMode.Font;

        tabs.TabPages.Add(BuildVideoTab());
        tabs.TabPages.Add(BuildNcmTab());
        tabs.TabPages.Add(BuildSongTab());
        var volumePage = new VolumePage(RunAsync);
        tabs.TabPages.Add(volumePage);
        tabs.SelectedIndexChanged += (_, _) =>
        {
            if (tabs.SelectedTab != volumePage)
                volumePage.StopPreview();
        };
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(status, 0, 0);
        footer.Controls.Add(cancel, 1, 0);
        cancel.Click += (_, _) => CancelOperation();

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        layout.Controls.Add(tabs, 0, 0);
        layout.Controls.Add(footer, 0, 1);
        Controls.Add(layout);
        status.Text = "就绪";
    }

    private TabPage BuildVideoTab()
    {
        var url = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "粘贴 B 站或抖音的视频链接，也支持分享文案" };
        var output = new TextBox { Dock = DockStyle.Fill };
        RememberPath(output, "bilibili-output.txt", DefaultOutputFolder());
        var page = new TabPage("视频音频下载");
        TableLayoutPanel form = CreateFields();
        AddRow(form, "视频链接", url);
        AddRow(form, "B 站 Cookie", cookies, MakeButton("选择文件…", () =>
            ChooseFile(cookies, "Netscape Cookie 文件 (*.txt)|*.txt|所有文件 (*.*)|*.*")));
        AddRow(form, "输出目录", output, MakeButton("浏览…", () => ChooseFolder(output)));
        var detail = new Label
        {
            Text = "B 站导出带封面的 FLAC，有字幕时生成 LRC，默认下载第 1 P。\r\n抖音导出高质量 MP3，使用独立的游客会话。",
            AutoSize = true,
            Margin = new Padding(3, 12, 3, 8)
        };
        AddRow(form, "", detail);
        var start = new Button { Text = "下载音频", AutoSize = true };
        start.Click += async (_, _) =>
        {
            string videoUrl = url.Text;
            string cookieFile = cookies.Text.Trim();
            string folder = output.Text.Trim();
            await RunAsync(async (progress, ct) => await Workflows.DownloadVideoAsync(
                videoUrl, cookieFile, OutputPath(folder), progress, ct));
        };
        AddRow(form, "", start);
        page.Controls.Add(form);
        return page;
    }

    private TabPage BuildNcmTab()
    {
        var input = new TextBox { Dock = DockStyle.Fill, PlaceholderText = "选择网易云下载的 .ncm 文件" };
        var output = new TextBox { Dock = DockStyle.Fill };
        RememberPath(output, "ncm-output.txt", DefaultOutputFolder());
        var format = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
        format.Items.AddRange(["MP3", "FLAC"]);
        format.SelectedIndex = 0;
        var page = new TabPage("网易云 NCM 转换");
        TableLayoutPanel form = CreateFields();
        AddRow(form, "NCM 文件", input, MakeButton("选择文件…", () =>
            ChooseFile(input, "网易云音频 (*.ncm)|*.ncm")));
        AddRow(form, "输出格式", format);
        AddRow(form, "输出目录", output, MakeButton("浏览…", () => ChooseFolder(output)));
        var convert = new Button { Text = "转换音频", AutoSize = true };
        convert.Click += async (_, _) =>
        {
            string file = input.Text.Trim();
            string folder = output.Text.Trim();
            AudioFormat target = format.SelectedIndex == 0 ? AudioFormat.Mp3 : AudioFormat.Flac;
            await RunAsync((progress, ct) => Task.Run(
                () => Workflows.ConvertNcmAsync(file, target, OutputPath(folder), progress, ct), ct));
        };
        AddRow(form, "", convert);
        page.Controls.Add(form);
        return page;
    }

    private TabPage BuildSongTab()
    {
        var page = new TabPage("歌曲信息编辑") { AutoScroll = true };
        TableLayoutPanel form = CreateFields();
        var open = new Button { Text = "添加文件…", AutoSize = true };
        open.Click += async (_, _) =>
        {
            using var dialog = FileDialog("音频与歌词 (*.mp3;*.flac;*.lrc)|*.mp3;*.flac;*.lrc");
            dialog.Multiselect = true;
            dialog.Title = "选择音频和歌词，可同时各选一个";
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            await OpenSongFilesAsync(dialog.FileNames);
        };
        AddRow(form, "音频文件", songPath, open);
        AddRow(form, "歌词文件", lyricsPath, MakeButton("清除关联", () => lyricsPath.Clear()));
        AddRow(form, "歌曲名称", songTitle);
        AddRow(form, "专辑名称", songAlbum);
        AddRow(form, "歌手名称", songArtist);

        var covers = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        covers.Controls.Add(trackCover);
        covers.Controls.Add(albumCover);
        AddRow(form, "", covers);
        form.SetColumnSpan(covers, 2);

        saveTags.Click += async (_, _) =>
        {
            SongInfo? original = currentSong;
            if (original == null)
                return;

            var changes = new SongTags(songTitle.Text, songAlbum.Text, songArtist.Text);
            bool picturesChanged = trackCover.Changed || albumCover.Changed;
            CoverImage? track = trackCover.Cover;
            CoverImage? album = albumCover.Cover;
            string previousLyrics = lyricsPath.Text;
            var edited = original with { LyricsPath = SelectedLyrics() };
            await RunAsync(async (_, ct) =>
            {
                var saved = await Task.Run(() => Tags.Save(edited, changes, picturesChanged, track, album, ct), ct);
                PopulateSong(saved);
                string result = $"已保存 {saved.Path}";
                if (saved.LyricsPath != null && saved.LyricsPath != previousLyrics)
                    result += $"\r\n歌词已改名为 {saved.LyricsPath}";
                return result;
            });
        };
        AddRow(form, "", saveTags);
        EnableSongFields(false);
        page.Controls.Add(form);
        return page;
    }

    private Task OpenSongFilesAsync(string[] files)
    {
        string[] audio = files.Where(path => Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".flac").ToArray();
        string[] lyrics = files.Where(path => Path.GetExtension(path).Equals(".lrc", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (audio.Length > 1 || lyrics.Length > 1 || audio.Length + lyrics.Length != files.Length)
        {
            AppendStatus("每次最多选择一首 MP3 或 FLAC 音频和一个 LRC 歌词文件。");
            return Task.CompletedTask;
        }

        string? selected = lyrics.SingleOrDefault();
        if (audio.Length == 0)
        {
            lyricsPath.Text = selected ?? "";
            return Task.CompletedTask;
        }

        selected ??= currentSong == null ? SelectedLyrics() : null;
        return RunAsync(async (_, ct) =>
        {
            var song = await Task.Run(() => Tags.Read(audio[0]), ct);
            PopulateSong(song with { LyricsPath = selected ?? song.LyricsPath });
            return $"已打开 {song.Path}";
        });
    }

    private string? SelectedLyrics() => string.IsNullOrEmpty(lyricsPath.Text) ? null : lyricsPath.Text;

    private void PopulateSong(SongInfo song)
    {
        currentSong = song;
        songPath.Text = song.Path;
        lyricsPath.Text = song.LyricsPath ?? "";
        songTitle.Text = song.Tags.Title;
        songAlbum.Text = song.Tags.Album;
        songArtist.Text = song.Tags.Artist;
        trackCover.LoadCover(song.TrackCover);
        albumCover.LoadCover(song.AlbumCover);
        EnableSongFields(true);
    }

    private void EnableSongFields(bool enabled)
    {
        songTitle.Enabled = enabled;
        songAlbum.Enabled = enabled;
        songArtist.Enabled = enabled;
        trackCover.Enabled = enabled;
        albumCover.Enabled = enabled;
        saveTags.Enabled = enabled;
    }

    private async Task RunAsync(Func<IProgress<string>, CancellationToken, Task<string>> action)
    {
        if (operation != null)
            return;

        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        tabs.Enabled = false;
        cancel.Enabled = true;
        status.Text = "正在处理…";
        var progress = new Progress<string>(message => AppendStatus(message));
        try
        {
            AppendStatus(await action(progress, cancellation.Token));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            AppendStatus("已取消。");
        }
        catch (Exception error)
        {
            AppendStatus($"处理失败。{error.Message}");
        }
        finally
        {
            operation = null;
            tabs.Enabled = true;
            cancel.Enabled = false;
            if (closeWhenFinished)
                Close();
        }
    }

    private void CancelOperation()
    {
        if (operation == null || operation.IsCancellationRequested)
            return;

        cancel.Enabled = false;
        AppendStatus("正在取消…");
        operation.Cancel();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (operation != null && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            closeWhenFinished = true;
            CancelOperation();
        }
        base.OnFormClosing(e);
        if (!e.Cancel)
            SaveRememberedPaths(e.CloseReason);
    }

    private void RememberPath(TextBox field, string fileName, string defaultValue)
    {
        string file = Path.Combine(settingsDirectory, fileName);
        string value = defaultValue;
        try { value = File.ReadAllText(file).Trim(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        field.Text = value;
        rememberedPaths.Add((field, file, value));
    }

    private void SaveRememberedPaths(CloseReason reason)
    {
        var failures = new List<string>();
        foreach (var (field, file, initialValue) in rememberedPaths)
        {
            string path = field.Text.Trim();
            if (path == initialValue)
                continue;

            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(settingsDirectory);
                File.WriteAllText(temporary, path);
                File.Move(temporary, file, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failures.Add(error.Message);
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        if (failures.Count > 0 && reason == CloseReason.UserClosing)
            MessageBox.Show(this, "部分路径未能保存。\r\n" + string.Join("\r\n", failures), "保存设置失败",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void AppendStatus(string message)
    {
        status.AppendText("\r\n" + message);
        status.ScrollToCaret();
    }

    private static string OutputPath(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("请选择输出目录。");
        return Path.GetFullPath(value);
    }

    private static string DefaultOutputFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music", "音乐工厂");

    internal static TableLayoutPanel CreateFields()
    {
        var form = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(14), ColumnCount = 3, RowCount = 0
        };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        return form;
    }

    internal static void AddRow(TableLayoutPanel form, string label, Control field, Control? button = null)
    {
        int row = form.RowCount++;
        form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        if (label.Length > 0)
        {
            form.Controls.Add(new Label
            {
                Text = label, AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(3, 5, 3, 5)
            }, 0, row);
        }
        field.Margin = new Padding(3, 5, 3, 5);
        form.Controls.Add(field, 1, row);
        if (button != null)
            form.Controls.Add(button, 2, row);
    }

    private static Button MakeButton(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) => action();
        return button;
    }

    internal static OpenFileDialog FileDialog(string filter) => new()
    {
        Filter = filter, CheckFileExists = true, RestoreDirectory = true
    };

    private void ChooseFile(TextBox target, string filter)
    {
        using var dialog = FileDialog(filter);
        if (dialog.ShowDialog(this) == DialogResult.OK)
            target.Text = dialog.FileName;
    }

    private void ChooseFolder(TextBox target)
    {
        using var dialog = new FolderBrowserDialog { Description = "选择输出目录", UseDescriptionForTitle = true };
        if (Directory.Exists(target.Text))
            dialog.SelectedPath = target.Text;
        if (dialog.ShowDialog(this) == DialogResult.OK)
            target.Text = dialog.SelectedPath;
    }
}

internal sealed class CoverEditor : GroupBox
{
    private readonly PictureBox preview = new()
    {
        Size = new Size(183, 90), SizeMode = PictureBoxSizeMode.Zoom, BackColor = SystemColors.ControlLight
    };
    private readonly Button remove = new() { Text = "移除", AutoSize = true, Enabled = false };
    internal CoverImage? Cover { get; private set; }
    internal bool Changed { get; private set; }

    internal CoverEditor(string label)
    {
        Text = label;
        Size = new Size(197, 149);
        var contents = new FlowLayoutPanel { Dock = DockStyle.Fill };
        var select = new Button { Text = "选图…", AutoSize = true };
        select.Click += (_, _) => ChooseCover();
        remove.Click += (_, _) =>
        {
            LoadCover(null);
            Changed = true;
        };
        contents.Controls.Add(preview);
        contents.SetFlowBreak(preview, true);
        contents.Controls.Add(select);
        contents.Controls.Add(remove);
        Controls.Add(contents);
    }

    internal void LoadCover(CoverImage? cover)
    {
        Cover = cover;
        Changed = false;
        remove.Enabled = cover != null;
        Image? previous = preview.Image;
        preview.Image = null;
        previous?.Dispose();
        if (cover == null)
            return;

        try
        {
            using var stream = new MemoryStream(cover.Data);
            using var image = Image.FromStream(stream);
            preview.Image = new Bitmap(image);
        }
        catch (ArgumentException) { }
        catch (OutOfMemoryException) { }
    }

    private void ChooseCover()
    {
        using var dialog = MainForm.FileDialog("图片 (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png");
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            LoadCover(CoverImage.FromFile(dialog.FileName));
            Changed = true;
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException
            or UnauthorizedAccessException or OutOfMemoryException)
        {
            MessageBox.Show(this, $"无法使用这张封面。{error.Message}", "图片读取失败",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            preview.Image?.Dispose();
        base.Dispose(disposing);
    }
}
