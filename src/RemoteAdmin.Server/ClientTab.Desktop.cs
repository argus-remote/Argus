using System.Drawing.Imaging;
using Concentus;
using NAudio.Wave;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Remote desktop: streams screen frames from the agent and forwards mouse/keyboard input.
public sealed partial class ClientTab
{
    private static readonly Dictionary<string, int[]> DefaultKeyCombos = new()
    {
        ["Ctrl+Shift+Esc (Task Manager)"] = new[] { 0x11, 0x10, 0x1B },
        ["Alt+F4"] = new[] { 0x12, 0x73 },
        ["Alt+Tab"] = new[] { 0x12, 0x09 },
        ["Alt+Shift+Tab"] = new[] { 0x12, 0x10, 0x09 },
        ["Ctrl+Esc (Start)"] = new[] { 0x11, 0x1B },
        ["Win+D (Show desktop)"] = new[] { 0x5B, 0x44 },
        ["Win+R (Run)"] = new[] { 0x5B, 0x52 }
    };

    private readonly Dictionary<string, int[]> _keyCombos = LoadKeyCombos();

    private static string KeyCombosPath => Path.Combine(AppContext.BaseDirectory, "key-combos.json");

    private static Dictionary<string, int[]> LoadKeyCombos()
    {
        try
        {
            if (File.Exists(KeyCombosPath))
            {
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(KeyCombosPath))
                       ?? new Dictionary<string, int[]>(DefaultKeyCombos);
            }
        }
        catch
        {
            // Fall back to the defaults.
        }

        return new Dictionary<string, int[]>(DefaultKeyCombos);
    }

    private void SaveKeyCombos()
    {
        try
        {
            File.WriteAllText(
                KeyCombosPath,
                System.Text.Json.JsonSerializer.Serialize(
                    _keyCombos,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Best effort.
        }
    }

    private readonly DesktopView _desktop = new();
    private readonly Panel _desktopHost = new();
    private readonly Button _desktopStart = new();
    private readonly Button _desktopStop = new();
    private readonly Button _desktopPause = new();
    private readonly Button _desktopRecord = new();
    private readonly Button _desktopSave = new();    private readonly Button _desktopSendKeys = new();
    private readonly Label _desktopStatus = new();
    private readonly ComboBox _desktopMonitor = new();
    private readonly ComboBox _desktopQuality = new();
    private readonly ComboBox _desktopWidth = new();
    private readonly ComboBox _desktopMode = new();
    private readonly ComboBox _desktopLimit = new();
    private readonly ComboBox _keyCombo = new();
    private readonly Button _desktopControl = new();
    private readonly NumericUpDown _desktopFps = new();
    private readonly CheckBox _audioSystem = new();
    private readonly CheckBox _audioMicrophone = new();
    private readonly NumericUpDown _systemVolume = new();
    private readonly NumericUpDown _audioBuffer = new();
    private readonly NumericUpDown _bassBoost = new();
    private readonly NumericUpDown _gate = new();
    private readonly EqState _systemEq = new();
    private readonly EqState _micEq = new();

    /// <summary>One-pole low-shelf state (per audio stream).</summary>
    private sealed class EqState
    {
        public float Low;
    }
    private readonly NumericUpDown _systemGain = new();
    private readonly NumericUpDown _micVolume = new();
    private readonly NumericUpDown _micGain = new();
    private readonly CheckBox _desktopClipboard = new();
    private readonly CheckBox _desktopPtt = new();
    private readonly ComboBox _pttKey = new();
    private readonly CheckBox _desktopTouch = new();
    private readonly CheckBox _annotate = new();
    private readonly CheckBox _normalize = new();
    private int _systemDeviceIndex = -1;
    private int _micDeviceIndex = -1;
    private readonly Button _audioRecord = new();
    private readonly List<(Point From, Point To)> _strokes = new();
    private Point? _strokeStart;
    private WaveFileWriter? _audioRecorder;
    private string? _audioRecordingPath;
    private readonly Label _watermark = new();
    private readonly Label _streamQuality = new();
    private readonly System.Windows.Forms.Timer _fpsTimer = new() { Interval = 1000 };
    private int _framesThisSecond;
    private bool _pttHeld;
    private bool _touchDown;
    private readonly HashSet<Keys> _sentKeys = new();
    private WaveOutEvent? _systemPlayer;
    private WaveOutEvent? _microPlayer;
    private BufferedWaveProvider? _systemBuffer;
    private BufferedWaveProvider? _microBuffer;
    private IOpusDecoder? _systemDecoder;
    private IOpusDecoder? _microDecoder;
    private bool _audioUpdating;
    private MonitorDto[] _monitors = Array.Empty<MonitorDto>();
    private AviRecorder? _recorder;
    private Bitmap? _canvas;
    private readonly System.Windows.Forms.Timer _recordTimer = new() { Interval = 200 };
    private static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);
    private Size _remoteScreen;
    private bool _streaming;
    private bool _paused;
    private bool _controlActive;
    private bool _autoPaused;
    private float _zoom = 1f;
    private object? _lastScreenOptions;
    private DateTime _lastMouseSend;

    /// <summary>PictureBox that receives arrow keys and Tab instead of using them for navigation.</summary>
    private sealed class DesktopView : PictureBox
    {
        protected override bool IsInputKey(Keys keyData) => true;
    }

    private TabPage CreateDesktopTab()
    {
        var page = new TabPage("Desktop");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 64, WrapContents = true };

        _desktopStart.Text = "Start";
        _desktopStart.Width = 64;
        _desktopStart.Click += DesktopStart;

        _desktopStop.Text = "Stop";
        _desktopStop.Width = 64;
        _desktopStop.Enabled = false;
        _desktopStop.Click += DesktopStop;

        _desktopPause.Text = "Pause";
        _desktopPause.Width = 64;
        _desktopPause.Enabled = false;
        _desktopPause.Click += DesktopPause;

        _desktopMonitor.DropDownStyle = ComboBoxStyle.DropDownList;
        _desktopMonitor.Width = 150;

        _desktopQuality.DropDownStyle = ComboBoxStyle.DropDownList;
        _desktopQuality.Items.AddRange(new object[] { "Low (35)", "Medium (55)", "High (75)" });
        _desktopQuality.SelectedIndex = 1;
        _desktopQuality.Width = 100;

        _desktopFps.Minimum = 1;
        _desktopFps.Maximum = 30;
        _desktopFps.Value = 10;
        _desktopFps.Width = 50;

        _desktopWidth.DropDownStyle = ComboBoxStyle.DropDownList;
        _desktopWidth.Items.AddRange(new object[] { "1024", "1280", "1600", "1920", "2560" });
        _desktopWidth.SelectedIndex = 2;
        _desktopWidth.Width = 70;

        _desktopMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _desktopMode.Items.AddRange(new object[] { "Fit", "100 %", "Stretch" });
        _desktopMode.SelectedIndex = 0;
        _desktopMode.Width = 70;
        _desktopMode.SelectedIndexChanged += (_, _) => ApplyDisplayMode();

        _desktopLimit.DropDownStyle = ComboBoxStyle.DropDownList;
        _desktopLimit.Items.AddRange(new object[] { "No limit", "512 KB/s", "1 MB/s", "2 MB/s", "5 MB/s" });
        _desktopLimit.SelectedIndex = 0;
        _desktopLimit.Width = 90;

        _desktopControl.Text = "Take control";
        _desktopControl.Width = 105;
        _desktopControl.Enabled = false;
        _desktopControl.Click += (_, _) => ToggleControl();

        _keyCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _keyCombo.Width = 170;
        foreach (var combo in _keyCombos.Keys)
        {
            _keyCombo.Items.Add(combo);
        }

        _keyCombo.SelectedIndex = 0;

        var keyComboMenu = new ContextMenuStrip();
        keyComboMenu.Items.Add("Edit combos…", null, (_, _) =>
        {
            using var dialog = new KeyCombosForm(_keyCombos);
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
            {
                return;
            }

            _keyCombos.Clear();
            foreach (var (name, keys) in dialog.Result)
            {
                _keyCombos[name] = keys;
            }

            SaveKeyCombos();
            var selected = _keyCombo.SelectedItem?.ToString() ?? "";
            _keyCombo.Items.Clear();
            foreach (var combo in _keyCombos.Keys)
            {
                _keyCombo.Items.Add(combo);
            }

            if (_keyCombo.Items.Count > 0)
            {
                var index = _keyCombo.Items.IndexOf(selected);
                _keyCombo.SelectedIndex = index >= 0 ? index : 0;
            }
        });
        _keyCombo.ContextMenuStrip = keyComboMenu;

        _desktopSendKeys.Text = "Send keys";
        _desktopSendKeys.Width = 80;
        _desktopSendKeys.Click += SendKeyCombo;

        _desktopSave.Text = "Save screenshot";
        _desktopSave.Width = 110;
        _desktopSave.Enabled = false;
        _desktopSave.Click += SaveScreenshot;

        _desktopRecord.Text = "● Record";
        _desktopRecord.Width = 80;
        _desktopRecord.Enabled = false;
        _desktopRecord.Click += (_, _) => ToggleRecording();

        _desktopStatus.Text = "Not streaming";
        _desktopStatus.AutoSize = true;
        _desktopStatus.Padding = new Padding(8, 7, 0, 0);

        _streamQuality.AutoSize = true;
        _streamQuality.Padding = new Padding(8, 7, 0, 0);
        _streamQuality.Text = "";
        _fpsTimer.Tick += (_, _) =>
        {
            var count = Interlocked.Exchange(ref _framesThisSecond, 0);
            if (!_streaming)
            {
                return;
            }

            var target = Math.Max(1, (int)_desktopFps.Value);
            _streamQuality.Text = $"{count} i/s";
            _streamQuality.ForeColor = count >= target * 0.8
                ? Color.ForestGreen
                : count >= target * 0.4
                    ? Color.Orange
                    : Color.OrangeRed;
        };
        _fpsTimer.Start();

        _audioSystem.Text = "🔊 PC sound";
        _audioSystem.AutoSize = true;
        _audioSystem.Padding = new Padding(8, 7, 0, 0);
        _audioSystem.Enabled = false;
        _audioSystem.CheckedChanged += (_, _) => UpdateAudioStreams();

        _audioMicrophone.Text = "🎤 Microphone";
        _audioMicrophone.AutoSize = true;
        _audioMicrophone.Padding = new Padding(0, 7, 0, 0);
        _audioMicrophone.Enabled = false;
        _audioMicrophone.CheckedChanged += (_, _) => UpdateAudioStreams();

        var audioDevices = new Button { Text = "Audio devices…", Width = 105 };
        audioDevices.Click += (_, _) => _ = ChooseAudioDevicesAsync();

        var audioTest = new Button { Text = "Audio test", Width = 80 };
        audioTest.Click += (_, _) => _ = RunAudioTestAsync();

        ConfigureVolumeControl(_systemVolume, 80, value =>
        {
            if (_systemPlayer is not null)
            {
                _systemPlayer.Volume = value;
            }
        });
        ConfigureVolumeControl(_micVolume, 80, value =>
        {
            if (_microPlayer is not null)
            {
                _microPlayer.Volume = value;
            }
        });

        _micGain.Minimum = 0;
        _micGain.Maximum = 300;
        _micGain.Value = 100;
        _micGain.Increment = 10;
        _micGain.Width = 50;
        _micGain.Margin = new Padding(8, 3, 0, 0);

        _audioBuffer.Minimum = 100;
        _audioBuffer.Maximum = 5000;
        _audioBuffer.Value = 1000;
        _audioBuffer.Increment = 100;
        _audioBuffer.Width = 55;
        _audioBuffer.Margin = new Padding(8, 3, 0, 0);

        _bassBoost.Minimum = 0;
        _bassBoost.Maximum = 200;
        _bassBoost.Value = 0;
        _bassBoost.Increment = 10;
        _bassBoost.Width = 50;
        _bassBoost.Margin = new Padding(8, 3, 0, 0);

        _gate.Minimum = 0;
        _gate.Maximum = 5000;
        _gate.Value = 300;
        _gate.Increment = 50;
        _gate.Width = 55;
        _gate.Margin = new Padding(8, 3, 0, 0);

        _systemGain.Minimum = 0;
        _systemGain.Maximum = 300;
        _systemGain.Value = 100;
        _systemGain.Increment = 10;
        _systemGain.Width = 50;
        _systemGain.Margin = new Padding(8, 3, 0, 0);

        _desktopClipboard.Text = "Sync clipboard";
        _desktopClipboard.AutoSize = true;
        _desktopClipboard.Padding = new Padding(8, 7, 0, 0);

        _desktopPtt.Text = "PTT (hold Space)";
        _desktopPtt.AutoSize = true;
        _desktopPtt.Padding = new Padding(8, 7, 0, 0);

        _pttKey.DropDownStyle = ComboBoxStyle.DropDownList;
        _pttKey.Items.AddRange(new object[] { "Space", "Ctrl", "Alt", "Shift", "`", "F2" });
        _pttKey.SelectedIndex = 0;
        _pttKey.Width = 70;
        _pttKey.SelectedIndexChanged += (_, _) =>
        {
            _desktopPtt.Text = $"PTT (hold {_pttKey.SelectedItem})";
            _desktop.Focus();
        };

        _desktopTouch.Text = "Touch mode";
        _desktopTouch.AutoSize = true;
        _desktopTouch.Padding = new Padding(8, 7, 0, 0);

        _annotate.Text = "Annotate";
        _annotate.AutoSize = true;
        _annotate.Padding = new Padding(8, 7, 0, 0);

        _normalize.Text = "Normalize";
        _normalize.AutoSize = true;
        _normalize.Padding = new Padding(8, 7, 0, 0);

        _audioRecord.Text = "Rec audio";
        _audioRecord.Width = 80;
        _audioRecord.Click += (_, _) => ToggleAudioRecording();

        toolbar.Controls.AddRange(new Control[]
        {
            _desktopStart, _desktopStop, _desktopPause,
            new Label { Text = "Monitor", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopMonitor,
            new Label { Text = "Quality", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopQuality,
            new Label { Text = "FPS", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopFps,
            new Label { Text = "Width", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopWidth,
            new Label { Text = "View", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopMode,
            new Label { Text = "Limit", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopLimit,
            _desktopControl, _keyCombo, _desktopSendKeys, _desktopSave, _desktopRecord,
            _audioSystem, _audioMicrophone, audioDevices, audioTest, _systemVolume, _systemGain, _micVolume, _micGain, _audioBuffer, _bassBoost, _gate, _desktopClipboard, _desktopPtt, _pttKey, _desktopTouch, _annotate, _normalize, _audioRecord, _vuMeter, _streamQuality, _desktopStatus
        });

        _desktopHost.Dock = DockStyle.Fill;
        _desktopHost.AutoScroll = false;

        _desktop.Dock = DockStyle.Fill;
        _desktop.BackColor = Color.Black;
        _desktop.SizeMode = PictureBoxSizeMode.Zoom;
        _desktop.TabStop = true;
        _desktop.MouseDown += DesktopMouseDown;
        _desktop.MouseUp += DesktopMouseUp;
        _desktop.MouseMove += DesktopMouseMove;
        _desktop.MouseWheel += DesktopMouseWheel;
        _desktop.AllowDrop = true;
        _desktop.DragEnter += (_, eventArgs) =>
        {
            if (eventArgs.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            {
                eventArgs.Effect = DragDropEffects.Copy;
            }
        };
        _desktop.DragDrop += DesktopDragDrop;
        _desktop.KeyDown += DesktopKeyDown;
        _desktop.KeyUp += DesktopKeyUp;
        _desktop.KeyPress += DesktopKeyPress;
        _desktop.Leave += DesktopLeave;
        _desktop.Paint += DesktopPaint;
        _desktopHost.Controls.Add(_desktop);

        _watermark.Dock = DockStyle.Bottom;
        _watermark.Height = 22;
        _watermark.TextAlign = ContentAlignment.MiddleRight;
        _watermark.ForeColor = Color.White;
        _watermark.BackColor = Color.FromArgb(150, 0, 0, 0);
        _watermark.Padding = new Padding(0, 0, 6, 0);
        _watermark.Text = "";
        _desktopHost.Controls.Add(_watermark);
        _watermark.BringToFront();
        _recordTimer.Tick += (_, _) => CaptureRecordingFrame();

        // A checkbox that keeps the focus would swallow the PTT key (Space toggles it):
        // give the focus back to the desktop view after every toggle.
        foreach (var checkBox in new[] { _audioSystem, _audioMicrophone, _desktopPtt, _desktopClipboard, _desktopTouch })
        {
            checkBox.CheckedChanged += (_, _) => _desktop.Focus();
        }

        page.Controls.Add(_desktopHost);
        page.Controls.Add(toolbar);
        page.Enter += (_, _) =>
        {
            if (_monitors.Length == 0 && !_connection.IsClosed)
            {
                _ = LoadMonitorsAsync();
            }
        };
        page.Enter += async (_, _) =>
        {
            if (_autoPaused)
            {
                _autoPaused = false;
                if (_lastScreenOptions is not null)
                {
                    await StartStreamAsync(_lastScreenOptions);
                }
            }
        };
        page.Leave += async (_, _) => await PauseForVisibilityAsync();
        return page;
    }

    /// <summary>Stops the stream when the tab is hidden (bandwidth and privacy), resumable on return.</summary>
    private async Task PauseForVisibilityAsync()
    {
        if (!_streaming || _paused)
        {
            return;
        }

        try
        {
            await RequestAsync(Commands.ScreenStop);
        }
        catch
        {
            // Connection may be gone.
        }

        _paused = true;
        _autoPaused = true;
        _desktopPause.Text = "Resume";
        _desktopStatus.Text = "Paused (tab hidden)";
        _desktopControl.Enabled = false;
        _desktopControl.Text = "Take control";
        _controlActive = false;
        ReleaseHeldKeys();
        SetAudioChecks(false, false);
        StopAudioPlayback();
        _audioSystem.Enabled = false;
        _audioMicrophone.Enabled = false;
        await StopAudioQuietlyAsync();
    }

    private async Task LoadMonitorsAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.MonitorsList);
            var list = response.As<MonitorListDto>();
            if (list is null)
            {
                return;
            }

            _monitors = list.Monitors;
            _desktopMonitor.Items.Clear();
            _desktopMonitor.Items.Add("All monitors");
            foreach (var monitor in _monitors)
            {
                _desktopMonitor.Items.Add($"{monitor.Index}: {monitor.Width}×{monitor.Height}{(monitor.Primary ? " (primary)" : "")}");
            }

            var primary = Array.FindIndex(_monitors, monitor => monitor.Primary);
            var active = list.ActiveIndex >= 0 && list.ActiveIndex < _monitors.Length ? list.ActiveIndex : primary;
            _desktopMonitor.SelectedIndex = active >= 0 ? active + 1 : 0;
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void ApplyDisplayMode()
    {
        switch (_desktopMode.SelectedIndex)
        {
            case 1: // 100 %
                _desktop.Dock = DockStyle.None;
                _desktop.Location = Point.Empty;
                _desktop.SizeMode = PictureBoxSizeMode.Normal;
                if (_desktop.Image is { } image)
                {
                    _desktop.Size = image.Size;
                }

                _desktopHost.AutoScroll = true;
                break;

            case 2: // Stretch
                _desktopHost.AutoScroll = false;
                _desktop.Dock = DockStyle.Fill;
                _desktop.SizeMode = PictureBoxSizeMode.StretchImage;
                break;

            default: // Fit
                _desktopHost.AutoScroll = false;
                _desktop.Dock = DockStyle.Fill;
                _desktop.SizeMode = PictureBoxSizeMode.Zoom;
                break;
        }
    }

    private async void DesktopStart(object? sender, EventArgs e)
    {
        try
        {
            var options = new
            {
                monitor = _desktopMonitor.SelectedIndex <= 0 ? -1 : _desktopMonitor.SelectedIndex - 1,
                maxWidth = int.TryParse(_desktopWidth.SelectedItem?.ToString(), out var width) ? width : 1600,
                quality = _desktopQuality.SelectedIndex switch { 0 => 35, 2 => 75, _ => 55 },
                fps = (int)_desktopFps.Value,
                maxKbps = _desktopLimit.SelectedIndex switch { 1 => 512, 2 => 1024, 3 => 2048, 4 => 5120, _ => 0 }
            };
            _lastScreenOptions = options;
            await StartStreamAsync(options);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task StartStreamAsync(object options)
    {
        var response = await RequestAsync(Commands.ScreenStart, options);
        var info = response.As<ScreenInfoDto>() ?? throw new InvalidDataException("Invalid screen info");
        _remoteScreen = new Size(info.Width, info.Height);
        _streaming = true;
        _paused = false;
        _controlActive = false;
        _desktopStart.Enabled = false;
        _desktopStop.Enabled = true;
        _desktopPause.Enabled = true;
        _desktopPause.Text = "Pause";
        _desktopSave.Enabled = true;
        _desktopRecord.Enabled = true;
        _desktopControl.Enabled = true;
        _desktopControl.Text = "Take control";
        _desktopControl.BackColor = Theme.SurfaceAlt;
        _desktopControl.ForeColor = Theme.TextColor;
        _audioSystem.Enabled = true;
        _audioMicrophone.Enabled = true;
        _desktopStatus.Text = $"Streaming {info.Width}×{info.Height} @ {_desktopFps.Value} fps - view only";
        _watermark.Text =
            $"Operator: {Environment.UserName} on {Environment.MachineName} · {DateTime.Now:yyyy-MM-dd HH:mm} · {_connection.Hello?.Name}";
        _desktop.Focus();
    }

    private void ToggleControl()
    {
        _controlActive = !_controlActive;
        _desktopControl.Text = _controlActive ? "Release control" : "Take control";
        _desktopControl.BackColor = _controlActive ? Theme.Accent : Theme.SurfaceAlt;
        _desktopControl.ForeColor = _controlActive ? Color.White : Theme.TextColor;

        if (_controlActive)
        {
            _desktop.Focus();
            _desktopStatus.Text = "Control active - keyboard and mouse are forwarded";
        }
        else
        {
            ReleaseHeldKeys();
            _desktopStatus.Text = "View only - click Take control to send input";
        }
    }

    private void ReleaseHeldKeys()
    {
        foreach (var key in _sentKeys)
        {
            SendInput(Commands.InputKey, new { vk = (int)key, down = false });
        }

        _sentKeys.Clear();
    }

    private async void DesktopStop(object? sender, EventArgs e)
    {
        _streaming = false;
        _paused = false;
        _controlActive = false;
        _lastScreenOptions = null;
        _desktopStart.Enabled = true;
        _desktopStop.Enabled = false;
        _desktopPause.Enabled = false;
        _desktopPause.Text = "Pause";
        _desktopSave.Enabled = false;
        _desktopRecord.Enabled = false;
        StopRecording();
        _desktopControl.Enabled = false;
        _desktopControl.Text = "Take control";
        ReleaseHeldKeys();
        _desktopStatus.Text = "Not streaming";
        _watermark.Text = "";
        SetAudioChecks(false, false);
        StopAudioPlayback();
        _audioSystem.Enabled = false;
        _audioMicrophone.Enabled = false;
        try
        {
            await RequestAsync(Commands.ScreenStop);
        }
        catch
        {
            // Connection may be gone.
        }

        await StopAudioQuietlyAsync();
    }

    private async void DesktopPause(object? sender, EventArgs e)
    {
        if (!_streaming)
        {
            return;
        }

        try
        {
            if (!_paused)
            {
                await RequestAsync(Commands.ScreenStop);
                _paused = true;
                _controlActive = false;
                _desktopControl.Enabled = false;
                _desktopControl.Text = "Take control";
                ReleaseHeldKeys();
                _desktopPause.Text = "Resume";
                _desktopStatus.Text = "Paused";
                SetAudioChecks(false, false);
                StopAudioPlayback();
                _audioSystem.Enabled = false;
                _audioMicrophone.Enabled = false;
                await StopAudioQuietlyAsync();
            }
            else if (_lastScreenOptions is not null)
            {
                await StartStreamAsync(_lastScreenOptions);
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void DesktopPaint(object? sender, PaintEventArgs e)
    {
        if (_strokes.Count == 0)
        {
            return;
        }

        using var pen = new Pen(Color.Red, 2f);
        foreach (var (from, to) in _strokes)
        {
            e.Graphics.DrawLine(pen, from, to);
        }
    }

    private void ToggleAudioRecording()
    {
        if (_audioRecorder is not null)
        {
            _audioRecorder.Dispose();
            _audioRecorder = null;
            _audioRecord.Text = "Rec audio";
            _desktopStatus.Text = $"Audio saved to {Path.GetFileName(_audioRecordingPath)}";
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "WAV audio|*.wav",
            FileName = $"audio-{DateTime.Now:yyyyMMdd-HHmmss}.wav"
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        _audioRecordingPath = dialog.FileName;
        _audioRecorder = new WaveFileWriter(dialog.FileName, new WaveFormat(16000, 16, 1));
        _audioRecord.Text = "Stop audio";
    }

    private void CaptureRecordingFrame()
    {
        if (_recorder is null || _canvas is null)
        {
            return;
        }

        try
        {
            using var stream = new MemoryStream();
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, 45L);
            _canvas.Save(stream, JpegCodec, parameters);
            _recorder.WriteFrame(stream.ToArray());
        }
        catch
        {
            // Skip a frame that cannot be encoded.
        }
    }

    private async Task ChooseAudioDevicesAsync()
    {
        try
        {
            var response = await RequestAsync(Commands.AudioDevices, null, 30);
            var devices = response.As<AudioDeviceListDto>() ?? new AudioDeviceListDto(Array.Empty<AudioDeviceDto>(), Array.Empty<AudioDeviceDto>());
            using var dialog = new AudioDevicesForm(devices, _systemDeviceIndex, _micDeviceIndex);
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
            {
                return;
            }

            _systemDeviceIndex = dialog.RenderIndex;
            _micDeviceIndex = dialog.CaptureIndex;
            _desktopStatus.Text = "Audio devices selected - applies on the next audio start.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Generates a tone, sends it to the target and plays it there (loop test).</summary>
    private async Task RunAudioTestAsync()
    {
        var wavPath = Path.Combine(Path.GetTempPath(), $"argus-audio-test-{Guid.NewGuid():N}.wav");
        try
        {
            using (var writer = new WaveFileWriter(wavPath, new WaveFormat(44100, 16, 1)))
            {
                var samples = new short[44100 * 2];
                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = (short)(Math.Sin(2 * Math.PI * 440 * i / 44100.0) * 8000);
                }

                var bytes = new byte[samples.Length * 2];
                Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
                writer.Write(bytes, 0, bytes.Length);
            }

            var environmentResponse = await _connection.RequestAsync(Commands.SystemEnvironment, null, TimeSpan.FromSeconds(15));
            var targetTemp = environmentResponse.As<EnvironmentDto>()?.Variables
                                 .FirstOrDefault(variable => variable.Name.Equals("TEMP", StringComparison.OrdinalIgnoreCase))?.Value
                             ?? @"C:\Windows\Temp";
            var remotePath = Path.Combine(targetTemp, "argus-audio-test.wav");

            var channel = _connection.AllocateChannel();
            await _connection.RequestAsync(
                Commands.FileUpload,
                new { path = remotePath, channel, size = new FileInfo(wavPath).Length, offset = 0L },
                TimeSpan.FromSeconds(30));
            await using (var stream = File.OpenRead(wavPath))
            {
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer)) > 0)
                {
                    await _connection.SendBinaryAsync(channel, buffer.AsMemory(0, read));
                }
            }

            await _connection.SendBinaryAsync(channel, ReadOnlyMemory<byte>.Empty);
            await _connection.RequestAsync(Commands.MediaPlay, new { path = remotePath }, TimeSpan.FromSeconds(30));
            _desktopStatus.Text = $"Audio test playing on the target ({remotePath}).";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
        finally
        {
            try
            {
                File.Delete(wavPath);
            }
            catch
            {
                // Temp cleanup is best effort.
            }
        }
    }

    private void ToggleRecording()
    {
        if (_recorder is not null)
        {
            StopRecording();
            return;
        }

        if (_remoteScreen.Width <= 0 || _remoteScreen.Height <= 0)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "AVI video|*.avi",
            FileName = $"session-{DateTime.Now:yyyyMMdd-HHmmss}.avi"
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        try
        {
            _recorder = new AviRecorder(dialog.FileName, (int)_desktopFps.Value, _remoteScreen.Width, _remoteScreen.Height);
            _recordTimer.Start();
            _desktopRecord.Text = "■ Stop";
            _desktopStatus.Text = $"Recording to {Path.GetFileName(dialog.FileName)}…";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void StopRecording()
    {
        if (_recorder is null)
        {
            return;
        }

        var frames = _recorder.FrameCount;
        _recordTimer.Stop();
        _audioRecorder?.Dispose();
        _audioRecorder = null;
        _recorder.Dispose();
        _recorder = null;
        _desktopRecord.Text = "● Record";
        _desktopStatus.Text = $"Recording stopped ({frames} frames).";
    }

    private void SaveScreenshot(object? sender, EventArgs e)
    {
        if (_desktop.Image is null)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "PNG image|*.png",
            FileName = $"screenshot-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        _desktop.Image.Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);
        _desktopStatus.Text = $"Saved {Path.GetFileName(dialog.FileName)}";
    }

    /// <summary>Feeds a received audio frame to the playback buffer, decoding it when needed.</summary>
    private static int AddAudioSamples(BufferedWaveProvider? buffer, IOpusDecoder? decoder, byte[] data, float gain = 1f, WaveFileWriter? recorder = null, bool normalize = false, EqState? equalizer = null, float bassGain = 0f)
    {
        if (buffer is null)
        {
            return 0;
        }

        byte[] pcm;
        if (decoder is null)
        {
            pcm = data;
        }
        else
        {
            try
            {
                var samples = new short[5760];
                var count = decoder.Decode(data.AsSpan(), samples.AsSpan(), samples.Length, false);
                if (count <= 0)
                {
                    return 0;
                }

                pcm = new byte[count * 2];
                Buffer.BlockCopy(samples, 0, pcm, 0, pcm.Length);
            }
            catch
            {
                return 0; // Skip an undecodable frame.
            }
        }

        if (gain != 1f)
        {
            for (var i = 0; i + 1 < pcm.Length; i += 2)
            {
                var value = (short)Math.Clamp(BitConverter.ToInt16(pcm, i) * gain, short.MinValue, short.MaxValue);
                pcm[i] = (byte)(value & 0xFF);
                pcm[i + 1] = (byte)((value >> 8) & 0xFF);
            }
        }

        if (normalize)
        {
            var peak = 0;
            for (var i = 0; i + 1 < pcm.Length; i += 2)
            {
                peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(pcm, i)));
            }

            if (peak > 26_000)
            {
                var factor = 26_000f / peak;
                for (var i = 0; i + 1 < pcm.Length; i += 2)
                {
                    var value = (short)(BitConverter.ToInt16(pcm, i) * factor);
                    pcm[i] = (byte)(value & 0xFF);
                    pcm[i + 1] = (byte)((value >> 8) & 0xFF);
                }
            }
        }

        if (equalizer is not null && Math.Abs(bassGain) > 0.01f)
        {
            // Simple one-pole low shelf: low-passed part boosted by bassGain.
            const float alpha = 0.05f;
            for (var i = 0; i + 1 < pcm.Length; i += 2)
            {
                var sample = BitConverter.ToInt16(pcm, i) / 32768f;
                equalizer.Low += alpha * (sample - equalizer.Low);
                var boosted = sample + bassGain * equalizer.Low;
                var value = (short)Math.Clamp(boosted * 32768f, short.MinValue, short.MaxValue);
                pcm[i] = (byte)(value & 0xFF);
                pcm[i + 1] = (byte)((value >> 8) & 0xFF);
            }
        }

        recorder?.Write(pcm, 0, pcm.Length);
        buffer.AddSamples(pcm, 0, pcm.Length);

        var level = 0;
        for (var i = 0; i + 1 < pcm.Length; i += 2)
        {
            level = Math.Max(level, Math.Abs((int)BitConverter.ToInt16(pcm, i)));
        }

        return level;
    }

    private readonly ProgressBar _vuMeter = new() { Minimum = 0, Maximum = 100, Width = 100, Margin = new Padding(8, 8, 0, 0) };
    private long _lastVuUpdate;

    private void UpdateVu(int peak)
    {
        var now = Environment.TickCount64;
        if (now - _lastVuUpdate < 100 || !_vuMeter.IsHandleCreated || IsDisposed)
        {
            return;
        }

        _lastVuUpdate = now;
        var value = Math.Min(100, peak * 100L / 32768);
        BeginInvoke(() =>
        {
            if (!IsDisposed)
            {
                _vuMeter.Value = (int)value;
            }
        });
    }

    private void OnBinaryReceived(int channel, byte[] data)
    {
        if (channel == Commands.AudioSystemChannel)
        {
            UpdateVu(AddAudioSamples(_systemBuffer, _systemDecoder, data, (float)_systemGain.Value / 100f, _audioRecorder, _normalize.Checked, _systemEq, (float)_bassBoost.Value / 100f));
            return;
        }

        if (channel == Commands.AudioMicrophoneChannel)
        {
            if (!_desktopPtt.Checked || _pttHeld)
            {
                UpdateVu(AddAudioSamples(_microBuffer, _microDecoder, data, (float)_micGain.Value / 100f, null, _normalize.Checked, _micEq, (float)_bassBoost.Value / 100f));
            }

            return;
        }

        if (channel != Commands.ScreenChannel || data.Length < 2)
        {
            return;
        }

        var delta = (data[0] & 1) == 1;
        var header = delta ? 17 : 1;
        if (data.Length <= header)
        {
            return;
        }

        var x = 0;
        var y = 0;
        Image image;
        try
        {
            if (delta)
            {
                x = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(1));
                y = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(5));
            }

            using var stream = new MemoryStream(data, header, data.Length - header);
            image = Image.FromStream(stream);
        }
        catch
        {
            return;
        }

        if (IsDisposed)
        {
            image.Dispose();
            return;
        }

        BeginInvoke(() =>
        {
            if (IsDisposed)
            {
                image.Dispose();
                return;
            }

            if (delta && _canvas is not null)
            {
                Interlocked.Increment(ref _framesThisSecond);
                using (var graphics = Graphics.FromImage(_canvas))
                {
                    graphics.DrawImage(image, x, y);
                }

                image.Dispose();
            }
            else
            {
                Interlocked.Increment(ref _framesThisSecond);
                var previous = _canvas;
                _canvas = new Bitmap(image);
                image.Dispose();
                previous?.Dispose();
                _desktop.Image = _canvas;
            }

            _desktop.Invalidate();
            if (_desktopMode.SelectedIndex == 1 && _desktop.Image is { } displayed && _desktop.Size != displayed.Size)
            {
                _desktop.Size = displayed.Size;
            }
        });
    }

    private (double X, double Y)? MapPoint(Point location)
    {
        if (_remoteScreen.Width <= 0 || _remoteScreen.Height <= 0 || _desktop.Image is null || _desktop.Width <= 0 || _desktop.Height <= 0)
        {
            return null;
        }

        double x;
        double y;
        if (_desktop.SizeMode == PictureBoxSizeMode.Zoom)
        {
            var scale = Math.Min(
                (double)_desktop.Width / _remoteScreen.Width,
                (double)_desktop.Height / _remoteScreen.Height);
            var width = _remoteScreen.Width * scale;
            var height = _remoteScreen.Height * scale;
            var offsetX = (_desktop.Width - width) / 2;
            var offsetY = (_desktop.Height - height) / 2;
            x = (location.X - offsetX) / scale;
            y = (location.Y - offsetY) / scale;
        }
        else
        {
            x = location.X * (double)_remoteScreen.Width / _desktop.Width;
            y = location.Y * (double)_remoteScreen.Height / _desktop.Height;
        }

        if (x < 0 || y < 0 || x > _remoteScreen.Width || y > _remoteScreen.Height)
        {
            return null;
        }

        return (x / _remoteScreen.Width, y / _remoteScreen.Height);
    }

    private void SendInput(string command, object payload)
    {
        _ = SendInputAsync(command, payload);
    }

    private async Task SendInputAsync(string command, object payload)
    {
        try
        {
            await _connection.RequestAsync(command, payload, TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Input events are best effort; a lost one is not worth interrupting the operator.
        }
    }

    private static string ButtonName(MouseButtons button) => button switch
    {
        MouseButtons.Right => "right",
        MouseButtons.Middle => "middle",
        _ => "left"
    };

    private void DesktopMouseDown(object? sender, MouseEventArgs e)
    {
        if (_annotate.Checked)
        {
            if (e.Button == MouseButtons.Right)
            {
                _strokes.Clear();
                _desktop.Invalidate();
            }
            else
            {
                _strokeStart = e.Location;
            }

            return;
        }        _desktop.Focus();
        if (!_streaming || !_controlActive)
        {
            return;
        }

        var point = MapPoint(e.Location);
        if (point is null)
        {
            return;
        }

        if (_desktopTouch.Checked)
        {
            _touchDown = true;
            SendInput(Commands.InputTouch, new { x = point.Value.X, y = point.Value.Y, action = "down" });
            return;
        }

        SendInput(Commands.InputMouse, new
        {
            action = "down",
            x = point.Value.X,
            y = point.Value.Y,
            button = ButtonName(e.Button),
            delta = 0
        });
    }

    private void DesktopMouseUp(object? sender, MouseEventArgs e)
    {
        if (_annotate.Checked)
        {
            _strokeStart = null;
            return;
        }        if (!_streaming || !_controlActive)
        {
            return;
        }

        var point = MapPoint(e.Location);
        if (point is null)
        {
            return;
        }

        if (_desktopTouch.Checked)
        {
            _touchDown = false;
            SendInput(Commands.InputTouch, new { x = point.Value.X, y = point.Value.Y, action = "up" });
            return;
        }

        SendInput(Commands.InputMouse, new
        {
            action = "up",
            x = point.Value.X,
            y = point.Value.Y,
            button = ButtonName(e.Button),
            delta = 0
        });
    }

    private void DesktopMouseMove(object? sender, MouseEventArgs e)
    {
        if (_annotate.Checked)
        {
            if (_strokeStart is { } from)
            {
                _strokes.Add((from, e.Location));
                _strokeStart = e.Location;
                _desktop.Invalidate();
            }

            return;
        }        if (!_streaming || !_controlActive)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if ((now - _lastMouseSend).TotalMilliseconds < 40)
        {
            return;
        }

        var point = MapPoint(e.Location);
        if (point is null)
        {
            return;
        }

        _lastMouseSend = now;
        if (_desktopTouch.Checked)
        {
            if (_touchDown)
            {
                SendInput(Commands.InputTouch, new { x = point.Value.X, y = point.Value.Y, action = "move" });
            }

            return;
        }

        SendInput(Commands.InputMouse, new
        {
            action = "move",
            x = point.Value.X,
            y = point.Value.Y,
            button = "",
            delta = 0
        });
    }

    private void DesktopMouseWheel(object? sender, MouseEventArgs e)
    {
        // Ctrl + wheel zooms the local view instead of scrolling the target.
        if (ModifierKeys.HasFlag(Keys.Control))
        {
            _zoom = Math.Clamp(_zoom + (e.Delta > 0 ? 0.25f : -0.25f), 0.5f, 4f);
            ApplyZoom();
            return;
        }

        if (!_streaming || !_controlActive)
        {
            return;
        }

        SendInput(Commands.InputMouse, new { action = "wheel", x = 0.0, y = 0.0, button = "", delta = e.Delta });
    }

    /// <summary>Zooms the displayed image (Ctrl+wheel); 100 % restores the normal view mode.</summary>
    private void ApplyZoom()
    {
        if (_desktop.Image is null)
        {
            return;
        }

        if (_zoom <= 1.01f)
        {
            ApplyDisplayMode();
            _desktopStatus.Text = $"Zoom {_zoom:P0}";
            return;
        }

        _desktopHost.AutoScroll = true;
        _desktop.Dock = DockStyle.None;
        _desktop.Location = Point.Empty;
        _desktop.SizeMode = PictureBoxSizeMode.StretchImage;
        _desktop.Size = new Size(
            Math.Max(1, (int)(_desktop.Image.Width * _zoom)),
            Math.Max(1, (int)(_desktop.Image.Height * _zoom)));
        _desktopStatus.Text = $"Zoom {_zoom:P0} (Ctrl+wheel)";
    }

    /// <summary>Dropping local files sends them to the target's temporary folder.</summary>
    private async void DesktopDragDrop(object? sender, DragEventArgs eventArgs)
    {
        if (eventArgs.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
        {
            return;
        }

        try
        {
            _desktopStatus.Text = "Resolving target temp folder…";
            var environmentResponse = await _connection.RequestAsync(Commands.SystemEnvironment, null, TimeSpan.FromSeconds(15));
            var environment = environmentResponse.As<EnvironmentDto>();
            var targetTemp = environment?.Variables
                .FirstOrDefault(variable => variable.Name.Equals("TEMP", StringComparison.OrdinalIgnoreCase))?.Value;
            if (string.IsNullOrWhiteSpace(targetTemp))
            {
                targetTemp = @"C:\Windows\Temp";
            }

            var remoteFolder = Path.Combine(targetTemp, "Argus-Drop");
            await _connection.RequestAsync(Commands.FileMkdir, new { path = remoteFolder }, TimeSpan.FromSeconds(15));

            foreach (var file in files)
            {
                _desktopStatus.Text = $"Sending {Path.GetFileName(file)}…";
                await UploadSingleFileAsync(file, Path.Combine(remoteFolder, Path.GetFileName(file)));
            }

            _desktopStatus.Text = $"{files.Length} file(s) sent to {remoteFolder}";
        }
        catch (Exception exception)
        {
            _desktopStatus.Text = "Drop failed: " + exception.Message;
        }
    }

    private void DesktopKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_streaming || !_controlActive)
        {
            return;
        }

        // Ctrl+C / Ctrl+V: exchange the clipboard with the target instead of a plain key.
        if (_desktopClipboard.Checked && e.Control && (e.KeyCode == Keys.C || e.KeyCode == Keys.V))
        {
            _ = SyncClipboardAsync(e.KeyCode == Keys.C);
            return;
        }

        // Push-to-talk: the configured key unmutes the microphone instead of being typed.
        if (_desktopPtt.Checked && _audioMicrophone.Checked && e.KeyCode == PttKey)
        {
            _pttHeld = true;
            return;
        }

        if (ShouldSendVirtualKey(e.KeyCode, e.Modifiers))
        {
            SendInput(Commands.InputKey, new { vk = (int)e.KeyCode, down = true });
            _sentKeys.Add(e.KeyCode);
        }
    }

    private void DesktopKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == PttKey)
        {
            _pttHeld = false;
            if (_desktopPtt.Checked && _audioMicrophone.Checked)
            {
                return;
            }
        }

        if (!_streaming || !_controlActive)
        {
            return;
        }

        if (_sentKeys.Remove(e.KeyCode))
        {
            SendInput(Commands.InputKey, new { vk = (int)e.KeyCode, down = false });
        }
    }

    private void DesktopKeyPress(object? sender, KeyPressEventArgs e)
    {
        if (!_streaming || !_controlActive || char.IsControl(e.KeyChar))
        {
            return;
        }

        SendInput(Commands.InputText, new { text = e.KeyChar.ToString() });
    }

    private Keys PttKey => _pttKey.SelectedItem?.ToString() switch
    {
        "Ctrl" => Keys.ControlKey,
        "Alt" => Keys.Menu,
        "Shift" => Keys.ShiftKey,
        "`" => Keys.Oemtilde,
        "F2" => Keys.F2,
        _ => Keys.Space
    };

    private void DesktopLeave(object? sender, EventArgs e)
    {
        _pttHeld = false;
        ReleaseHeldKeys();
    }

    /// <summary>Ctrl+C copies the target clipboard locally, Ctrl+V pushes ours to the target.</summary>
    private async Task SyncClipboardAsync(bool copyFromTarget)
    {
        try
        {
            if (copyFromTarget)
            {
                await SendKeyAsync((int)Keys.C);
                await Task.Delay(200);
                var response = await _connection.RequestAsync(Commands.ClipboardGet, null, TimeSpan.FromSeconds(5));
                var clipboard = response.As<ClipboardDto>();
                if (!string.IsNullOrEmpty(clipboard?.Text))
                {
                    Clipboard.SetText(clipboard.Text);
                }
            }
            else
            {
                var text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                if (text.Length > 0)
                {
                    await _connection.RequestAsync(Commands.ClipboardSet, new { text }, TimeSpan.FromSeconds(5));
                }

                await SendKeyAsync((int)Keys.V);
            }
        }
        catch
        {
            // Clipboard sync is best effort.
        }
    }

    private async Task SendKeyAsync(int virtualKey)
    {
        await _connection.RequestAsync(Commands.InputKey, new { vk = virtualKey, down = true }, TimeSpan.FromSeconds(5));
        await _connection.RequestAsync(Commands.InputKey, new { vk = virtualKey, down = false }, TimeSpan.FromSeconds(5));
    }

    private async void SendKeyCombo(object? sender, EventArgs e)
    {
        if (!_streaming
            || _keyCombo.SelectedItem is not string combo
            || !_keyCombos.TryGetValue(combo, out var keys))
        {
            return;
        }

        try
        {
            foreach (var key in keys)
            {
                await _connection.RequestAsync(Commands.InputKey, new { vk = key, down = true }, TimeSpan.FromSeconds(5));
            }

            foreach (var key in keys.Reverse())
            {
                await _connection.RequestAsync(Commands.InputKey, new { vk = key, down = false }, TimeSpan.FromSeconds(5));
            }

            _desktopStatus.Text = $"Sent keys: {combo}";
        }
        catch
        {
            // Best effort.
        }
    }

    private static bool ShouldSendVirtualKey(Keys key, Keys modifiers)
    {
        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu
            or Keys.LControlKey or Keys.RControlKey
            or Keys.LShiftKey or Keys.RShiftKey
            or Keys.LMenu or Keys.RMenu)
        {
            return true;
        }

        if ((modifiers & (Keys.Control | Keys.Alt)) != 0)
        {
            return true;
        }

        return key is Keys.Back or Keys.Tab or Keys.Enter or Keys.Escape
            or Keys.Up or Keys.Down or Keys.Left or Keys.Right
            or Keys.Insert or Keys.Delete or Keys.Home or Keys.End
            or Keys.PageUp or Keys.PageDown
            || (key >= Keys.F1 && key <= Keys.F24);
    }

    // ---------------------------------------------------------------- audio

    private async void UpdateAudioStreams()
    {
        if (_audioUpdating)
        {
            return;
        }

        var system = _audioSystem.Checked;
        var microphone = _audioMicrophone.Checked;
        try
        {
            if (!system && !microphone)
            {
                StopAudioPlayback();
                await RequestAsync(Commands.AudioStop);
                return;
            }

            var response = await RequestAsync(Commands.AudioStart, new { system, microphone, systemDevice = _systemDeviceIndex, microphoneDevice = _micDeviceIndex, gateThreshold = (int)_gate.Value });
            var format = response.As<AudioFormatDto>();
            StartAudioPlayback(format, system, microphone);
        }
        catch (Exception exception)
        {
            SetAudioChecks(false, false);
            StopAudioPlayback();
            ShowError(exception);
        }
    }

    private void SetAudioChecks(bool system, bool microphone)
    {
        _audioUpdating = true;
        try
        {
            _audioSystem.Checked = system;
            _audioMicrophone.Checked = microphone;
        }
        finally
        {
            _audioUpdating = false;
        }
    }

    private void StartAudioPlayback(AudioFormatDto? format, bool system, bool microphone)
    {
        StopAudioPlayback();
        if (format is null)
        {
            return;
        }

        var opus = string.Equals(format.Codec, "opus", StringComparison.OrdinalIgnoreCase);
        if (system && format.System)
        {
            var waveFormat = new WaveFormat(format.SampleRate, format.BitsPerSample, format.Channels);
            _systemBuffer = CreateAudioBuffer(waveFormat);
            _systemDecoder = opus ? OpusCodecFactory.CreateDecoder(format.SampleRate, format.Channels, null!) : null;
            _systemPlayer = CreateAudioPlayer(_systemBuffer, _systemVolume);
        }

        if (microphone && format.Microphone)
        {
            var micChannels = Math.Max(1, format.MicChannels);
            var waveFormat = new WaveFormat(format.SampleRate, format.BitsPerSample, micChannels);
            _microBuffer = CreateAudioBuffer(waveFormat);
            _microDecoder = opus ? OpusCodecFactory.CreateDecoder(format.SampleRate, micChannels, null!) : null;
            _microPlayer = CreateAudioPlayer(_microBuffer, _micVolume);
        }
    }

    private BufferedWaveProvider CreateAudioBuffer(WaveFormat waveFormat) => new(waveFormat)
    {
        DiscardOnBufferOverflow = true,
        BufferDuration = TimeSpan.FromMilliseconds((double)_audioBuffer.Value)
    };

    private static void ConfigureVolumeControl(NumericUpDown control, int value, Action<float> apply)
    {
        control.Minimum = 0;
        control.Maximum = 100;
        control.Value = value;
        control.Increment = 10;
        control.Width = 50;
        control.Margin = new Padding(8, 3, 0, 0);
        control.ValueChanged += (_, _) => apply((float)control.Value / 100);
    }

    private WaveOutEvent CreateAudioPlayer(BufferedWaveProvider buffer, NumericUpDown volume)
    {
        var player = new WaveOutEvent { DesiredLatency = 200, Volume = (float)volume.Value / 100 };
        player.Init(buffer);
        player.Play();
        return player;
    }

    private void StopAudioPlayback()
    {
        if (_systemPlayer is not null)
        {
            _systemPlayer.Stop();
            _systemPlayer.Dispose();
            _systemPlayer = null;
        }

        _systemBuffer = null;
        _systemDecoder = null;

        if (_microPlayer is not null)
        {
            _microPlayer.Stop();
            _microPlayer.Dispose();
            _microPlayer = null;
        }

        _microBuffer = null;
        _microDecoder = null;
    }

    private async Task StopAudioQuietlyAsync()
    {
        try
        {
            await _connection.RequestAsync(Commands.AudioStop, null, TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Connection already gone.
        }
    }

    private void CleanupDesktop()
    {
        _streaming = false;
        StopRecording();
        _recordTimer.Stop();
        _audioRecorder?.Dispose();
        _audioRecorder = null;
        _desktop.Image = null;
        _canvas?.Dispose();
        _canvas = null;
        SetAudioChecks(false, false);
        StopAudioPlayback();

        if (!_connection.IsClosed)
        {
            _ = StopScreenQuietlyAsync();
            _ = StopAudioQuietlyAsync();
        }
    }

    private async Task StopScreenQuietlyAsync()
    {
        try
        {
            await _connection.RequestAsync(Commands.ScreenStop, null, TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Connection already gone.
        }
    }
}
