using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.Wave;

namespace TestApp
{
    /// <summary>
    /// Opens an MP3, reports what is in it, and plays it or converts it to WAV with a chosen
    /// decoder. Built in code rather than with the designer so the layout is easy to read and diff.
    /// </summary>
    internal sealed class MainForm : Form
    {
        private const string AppTitle = "NLayer Test App";

        private readonly Button openButton;
        private readonly ComboBox decoderBox;
        private readonly Button convertButton;
        private readonly TextBox infoBox;
        private readonly TrackBar positionBar;
        private readonly Label timeLabel;
        private readonly Button playButton;
        private readonly Button stopButton;
        private readonly TrackBar volumeBar;
        private readonly Label volumeLabel;
        private readonly Label levelLabel;
        private readonly ToolStripStatusLabel statusLabel;
        private readonly System.Windows.Forms.Timer timer;
        private readonly string initialPath;

        private string path;
        private WasapiPlayer player;
        private PlaybackSource source;
        private CancellationTokenSource analysisCancel;
        private bool fileScanned;
        private bool converting;
        private bool seeking;
        private float shownLevel;
        private string fileReport = "";
        private string playbackReport = "";
        private string decodeReport = "";

        public MainForm(string initialPath)
        {
            this.initialPath = initialPath;

            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = AppTitle;
            ClientSize = new Size(900, 620);
            MinimumSize = new Size(640, 420);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;

            openButton = MakeButton("&Open...", OnOpenClick);
            var decoderLabel = MakeLabel("&Decoder:");
            decoderBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420, Margin = new Padding(3, 5, 3, 3) };
            foreach (var kind in Decoders.All) decoderBox.Items.Add(Decoders.DisplayName(kind));
            decoderBox.SelectedIndex = 0;
            decoderBox.SelectedIndexChanged += OnDecoderChanged;
            convertButton = MakeButton("&Convert to WAV...", OnConvertClick);

            var fileRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
            fileRow.Controls.AddRange(new Control[] { openButton, decoderLabel, decoderBox, convertButton });

            infoBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                BackColor = SystemColors.Window,
                Font = new Font(FontFamily.GenericMonospace, 9.5f),
                Text = "Open an MP3 file, or drop one on this window.",
            };

            positionBar = new TrackBar
            {
                Dock = DockStyle.Fill,
                TickStyle = TickStyle.None,
                Minimum = 0,
                Maximum = 1,
                SmallChange = 1000,
                LargeChange = 5000,
                AutoSize = false,
                Height = 32,
            };
            positionBar.MouseDown += (s, e) => seeking = true;
            positionBar.MouseUp += (s, e) =>
            {
                seeking = false;
                Seek(positionBar.Value);
            };
            positionBar.Scroll += OnPositionScroll;
            timeLabel = MakeLabel("--:-- / --:--");
            timeLabel.Margin = new Padding(6, 8, 3, 3);

            var positionRow = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            positionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            positionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            positionRow.Controls.Add(positionBar, 0, 0);
            positionRow.Controls.Add(timeLabel, 1, 0);

            playButton = MakeButton("&Play", OnPlayPauseClick);
            stopButton = MakeButton("&Stop", OnStopClick);
            var volumeCaption = MakeLabel("&Volume:");
            volumeCaption.Margin = new Padding(18, 8, 3, 3);
            volumeBar = new TrackBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = 80,
                TickFrequency = 10,
                SmallChange = 5,
                LargeChange = 10,
                TickStyle = TickStyle.None,
                AutoSize = false,
                Width = 180,
                Height = 32,
            };
            volumeBar.ValueChanged += OnVolumeChanged;
            volumeLabel = MakeLabel("");
            levelLabel = MakeLabel("");
            levelLabel.Margin = new Padding(18, 8, 3, 3);

            var transportRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
            transportRow.Controls.AddRange(new Control[] { playButton, stopButton, volumeCaption, volumeBar, volumeLabel, levelLabel });

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(6) };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(fileRow, 0, 0);
            root.Controls.Add(infoBox, 0, 1);
            root.Controls.Add(positionRow, 0, 2);
            root.Controls.Add(transportRow, 0, 3);

            statusLabel = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            var statusStrip = new StatusStrip();
            statusStrip.Items.Add(statusLabel);

            Controls.Add(root);
            Controls.Add(statusStrip);
            ResumeLayout(true);

            timer = new System.Windows.Forms.Timer { Interval = 100 };
            timer.Tick += (s, e) => UpdatePosition();
            timer.Start();

            OnVolumeChanged(this, EventArgs.Empty);
            UpdateControls();
        }

        private DecoderKind SelectedDecoder => Decoders.All[decoderBox.SelectedIndex];

        private float SelectedVolume => volumeBar.Value / 100f;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!string.IsNullOrEmpty(initialPath)) OpenFile(initialPath);
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) OpenFile(files[0]);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            timer.Stop();
            analysisCancel?.Cancel();
            ClosePlayback();
        }

        private void OnOpenClick(object sender, EventArgs e)
        {
            using var dialog = new OpenFileDialog
            {
                Filter = "MPEG audio files|*.mp3;*.mp2;*.mp1;*.mpga|All files|*.*",
            };
            if (path != null) dialog.InitialDirectory = Path.GetDirectoryName(path);
            if (dialog.ShowDialog(this) == DialogResult.OK) OpenFile(dialog.FileName);
        }

        private void OpenFile(string newPath)
        {
            ClosePlayback();
            path = newPath;
            fileScanned = false;
            Text = $"{Path.GetFileName(path)} - {AppTitle}";
            SetStatus("");
            CreatePlayback(TimeSpan.Zero, play: false);
            RunAnalysis();
            UpdateControls();
            UpdatePosition();
        }

        private void OnDecoderChanged(object sender, EventArgs e)
        {
            if (path == null) return;
            var position = source?.Position ?? TimeSpan.Zero;
            var wasPlaying = player?.PlaybackState == PlaybackState.Playing;
            ClosePlayback();
            CreatePlayback(position, wasPlaying);
            RunAnalysis();
            UpdateControls();
        }

        /// <summary>Opens <see cref="path"/> with the selected decoder and gets a player ready for it.</summary>
        private void CreatePlayback(TimeSpan startAt, bool play)
        {
            var kind = SelectedDecoder;
            try
            {
                source = new PlaybackSource(Decoders.Open(kind, path)) { Volume = SelectedVolume };
                if (startAt > TimeSpan.Zero) source.Seek(startAt);
            }
            catch (Exception ex)
            {
                ClosePlayback();
                playbackReport = $"Playback:        {Decoders.DisplayName(kind)} could not open the file: {ex.GetType().Name}: {ex.Message}";
                RenderInfo();
                return;
            }

            var length = source.TotalTime is TimeSpan total ? Decoders.Format(total) : "unknown";
            playbackReport = $"Decoder output:  {Decoders.Describe(source.DecoderFormat)}, length {length}";

            try
            {
                // Built on the UI thread, so PlaybackStopped is raised back on it.
                player = new WasapiPlayerBuilder().Build();
                player.PlaybackStopped += OnPlaybackStopped;
                player.Init(source);
                playbackReport += Environment.NewLine +
                    $"Audio output:    {player.DeviceFriendlyName ?? "default device"}, {Decoders.Describe(player.OutputWaveFormat)}, {player.LatencyMilliseconds} ms latency";
                if (play) player.Play();
            }
            catch (Exception ex)
            {
                DisposePlayer();
                playbackReport += Environment.NewLine + $"Audio output:    unavailable ({ex.GetType().Name}: {ex.Message})";
            }
            RenderInfo();
        }

        private void ClosePlayback()
        {
            DisposePlayer();
            source?.Dispose();
            source = null;
        }

        private void DisposePlayer()
        {
            if (player == null) return;
            player.PlaybackStopped -= OnPlaybackStopped;
            player.Stop();
            player.Dispose();
            player = null;
        }

        private void OnPlaybackStopped(object sender, StoppedEventArgs e)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => OnPlaybackStopped(sender, e)));
                return;
            }
            if (sender != player) return; // a player we have already replaced
            if (e.Exception != null) SetStatus($"Playback stopped: {e.Exception.GetType().Name}: {e.Exception.Message}");
            UpdateControls();
        }

        private void OnPlayPauseClick(object sender, EventArgs e)
        {
            if (player == null) return;
            if (player.PlaybackState == PlaybackState.Playing)
            {
                player.Pause();
            }
            else
            {
                if (source.EndReached) source.Seek(TimeSpan.Zero);
                player.Play();
            }
            UpdateControls();
        }

        private void OnStopClick(object sender, EventArgs e)
        {
            player?.Stop();
            source?.Seek(TimeSpan.Zero);
            UpdateControls();
            UpdatePosition();
        }

        private void OnPositionScroll(object sender, EventArgs e)
        {
            if (seeking)
            {
                // Dragging: preview the time, and seek when the mouse is released.
                timeLabel.Text = $"{Decoders.Format(TimeSpan.FromMilliseconds(positionBar.Value))} / {TotalTimeText()}";
            }
            else
            {
                Seek(positionBar.Value); // keyboard
            }
        }

        private void Seek(int milliseconds)
        {
            if (source == null) return;
            try
            {
                source.Seek(TimeSpan.FromMilliseconds(milliseconds));
            }
            catch (Exception ex)
            {
                SetStatus($"Seek failed: {ex.GetType().Name}: {ex.Message}");
            }
            UpdatePosition();
        }

        private void OnVolumeChanged(object sender, EventArgs e)
        {
            var volume = SelectedVolume;
            if (source != null) source.Volume = volume;
            volumeLabel.Text = volume <= 0 ? "muted" : $"{volumeBar.Value}% ({20 * Math.Log10(volume):F1} dB)";
        }

        private async void OnConvertClick(object sender, EventArgs e)
        {
            if (path == null) return;
            var kind = SelectedDecoder;
            using var dialog = new SaveFileDialog
            {
                Filter = "WAV files|*.wav",
                FileName = Path.GetFileNameWithoutExtension(path) + ".wav",
                InitialDirectory = Path.GetDirectoryName(path),
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            var input = path;
            var output = dialog.FileName;
            converting = true;
            UpdateControls();
            SetStatus($"Converting with {Decoders.DisplayName(kind)}...");
            try
            {
                // The decoder's own output format is written as is (32-bit float for NLayer), so the
                // WAV holds exactly what the decoder produced.
                var format = await Task.Run(() =>
                {
                    using var stream = Decoders.Open(kind, input);
                    WaveFileWriter.CreateWaveFile(output, stream);
                    return stream.WaveFormat;
                });
                SetStatus($"Wrote {output} ({Decoders.Describe(format)}) with {Decoders.DisplayName(kind)}");
            }
            catch (Exception ex)
            {
                SetStatus($"Conversion failed: {ex.GetType().Name}: {ex.Message}");
                MessageBox.Show(this, ex.ToString(), "Conversion failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                converting = false;
                UpdateControls();
            }
        }

        /// <summary>
        /// Scans the frames (once per file) and decodes the whole file with the selected decoder,
        /// in the background, updating the report as each part finishes.
        /// </summary>
        private async void RunAnalysis()
        {
            analysisCancel?.Cancel();
            var cancel = analysisCancel = new CancellationTokenSource();
            var token = cancel.Token;
            var file = path;
            var kind = SelectedDecoder;

            if (!fileScanned) fileReport = "Scanning frames...";
            decodeReport = $"Full decode, {Decoders.DisplayName(kind)}: running...";
            RenderInfo();

            if (!fileScanned)
            {
                string report;
                try
                {
                    report = await Task.Run(() => Mp3FileScanner.Scan(file, token), token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    report = $"Could not scan the file: {ex.GetType().Name}: {ex.Message}";
                }
                if (token.IsCancellationRequested) return;
                fileReport = report;
                fileScanned = true;
                RenderInfo();
            }

            string decode;
            try
            {
                decode = await Task.Run(() => DecodeCheck.Run(kind, file, token), token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                decode = $"Full decode failed: {ex.GetType().Name}: {ex.Message}";
            }
            if (token.IsCancellationRequested) return;
            decodeReport = decode;
            RenderInfo();
        }

        private void RenderInfo()
        {
            var sections = new[] { fileReport, playbackReport, decodeReport }.Where(s => !string.IsNullOrEmpty(s));
            infoBox.Text = string.Join(Environment.NewLine + Environment.NewLine, sections).Replace("\r\n", "\n").Replace("\n", "\r\n");
        }

        private void UpdateControls()
        {
            var playing = player?.PlaybackState == PlaybackState.Playing;
            playButton.Text = playing ? "&Pause" : "&Play";
            playButton.Enabled = player != null;
            stopButton.Enabled = player != null;
            positionBar.Enabled = source != null;
            convertButton.Enabled = path != null && !converting;
        }

        private void UpdatePosition()
        {
            if (source == null)
            {
                positionBar.Value = 0;
                timeLabel.Text = "--:-- / --:--";
                levelLabel.Text = "";
                shownLevel = 0;
                return;
            }

            var total = source.TotalTime;
            var position = source.Position;
            var maximum = total.HasValue ? Math.Max(1, (int)total.Value.TotalMilliseconds) : Math.Max(positionBar.Maximum, (int)position.TotalMilliseconds);
            if (positionBar.Maximum != maximum) positionBar.Maximum = maximum;
            if (!seeking)
            {
                positionBar.Value = Math.Clamp((int)position.TotalMilliseconds, 0, positionBar.Maximum);
                timeLabel.Text = $"{Decoders.Format(position)} / {TotalTimeText()}";
            }

            // Peak hold with a quick decay, so the number is readable.
            var peak = source.TakePeak();
            shownLevel = player?.PlaybackState == PlaybackState.Playing ? Math.Max(peak, shownLevel * 0.7f) : 0;
            var over = source.OverFullScale;
            levelLabel.Text = (shownLevel > 0 ? $"Decoder level: {20 * Math.Log10(shownLevel):F1} dBFS" : "Decoder level: --")
                + (over > 0 ? $"   samples over ±1.0: {over:N0}" : "");

            // The player stops by itself at the end of the file.
            if (player != null && player.PlaybackState != PlaybackState.Playing && playButton.Text != "&Play") UpdateControls();
        }

        private string TotalTimeText() =>
            source?.TotalTime is TimeSpan total ? Decoders.Format(total) : "--:--";

        private void SetStatus(string text) => statusLabel.Text = text;

        private static Button MakeButton(string text, EventHandler onClick)
        {
            var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 2, 6, 2) };
            button.Click += onClick;
            return button;
        }

        private static Label MakeLabel(string text) =>
            new Label { Text = text, AutoSize = true, Margin = new Padding(12, 8, 3, 3) };
    }
}
