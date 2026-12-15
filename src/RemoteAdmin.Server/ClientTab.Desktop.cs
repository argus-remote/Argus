using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Concentus;
using NAudio.Wave;
using RemoteAdmin.Shared;
using RemoteAdmin.Shared.MediaFoundation;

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
    private readonly TrackBar _desktopQuality = new();
    private readonly ComboBox _desktopWidth = new();
    private readonly ComboBox _desktopMode = new();
    private readonly ComboBox _desktopLimit = new();
    private readonly ComboBox _codecCombo = new();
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
    private readonly CheckBox _captureArea = new();
    private readonly CheckBox _followCursor = new();
    private readonly Button _freeze = new();
    private Image? _frozenImage;
    private Form? _fullscreenForm;
    private Control? _desktopHome;
    private readonly System.Windows.Forms.Timer _followTimer = new() { Interval = 2000 };
    private bool _followBusy;
    private Point? _areaStart;
    private Point? _areaCurrent;
    private readonly NumericUpDown _annotationWidth = new();
    private Color _annotationColor = Color.Red;
    private readonly Button _recordPause = new();
    private readonly Button _autoCapture = new();
    private readonly System.Windows.Forms.Timer _recordBlink = new() { Interval = 500 };
    private readonly NumericUpDown _segmentMinutes = new();
    private string _recordingPath = "";
    private long _segmentStart;
    private int _segmentIndex;
    private readonly System.Windows.Forms.Timer _autoCaptureTimer = new() { Interval = 5000 };
    private string _autoCaptureFolder = "";
    private readonly CheckBox _normalize = new();
    private int _systemDeviceIndex = -1;
    private int _micDeviceIndex = -1;
    private readonly Button _audioRecord = new();
    private readonly List<(Point From, Point To, string Tool)> _strokes = new();
    private readonly ComboBox _annotationTool = new();
    private readonly List<(Point From, Point To, long Timestamp)> _laserStrokes = new();
    private readonly System.Windows.Forms.Timer _laserTimer = new() { Interval = 200 };

    private sealed record StoredStroke(int X1, int Y1, int X2, int Y2, string Tool);

    private string AnnotationOwner => _connection.Hello?.Name ?? "";

    private void LoadAnnotation()
    {
        try
        {
            var meta = ClientMetaStore.Get(AnnotationOwner);
            if (string.IsNullOrEmpty(meta.Annotation))
            {
                return;
            }

            var stored = System.Text.Json.JsonSerializer.Deserialize<List<StoredStroke>>(meta.Annotation);
            if (stored is null)
            {
                return;
            }

            foreach (var stroke in stored)
            {
                _strokes.Add((new Point(stroke.X1, stroke.Y1), new Point(stroke.X2, stroke.Y2), stroke.Tool));
            }
        }
        catch
        {
            // A malformed annotation is ignored.
        }
    }

    private void SaveAnnotation()
    {
        try
        {
            var meta = ClientMetaStore.Get(AnnotationOwner);
            meta.Annotation = _strokes.Count == 0
                ? ""
                : System.Text.Json.JsonSerializer.Serialize(
                    _strokes.Select(stroke => new StoredStroke(stroke.From.X, stroke.From.Y, stroke.To.X, stroke.To.Y, stroke.Tool)));
            ClientMetaStore.Set(AnnotationOwner, meta);
        }
        catch
        {
            // Best effort.
        }
    }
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
    private sealed record StreamOptions(int Monitor, int MaxWidth, int Quality, int Fps, int MaxKbps, int X = 0, int Y = 0, int Width = 0, int Height = 0, string Codec = "auto");

    private StreamOptions? _lastScreenOptions;
    private DateTime _lastMouseSend;

    // H.264 decoding runs on the receive thread; the UI thread renders the latest frame.
    private H264Decoder? _h264Decoder;
    private readonly object _h264Lock = new();
    private byte[]? _h264Pending;
    private int _h264PendingWidth;
    private int _h264PendingHeight;
    private bool _h264RenderQueued;
    private long _lastKeyframeRequest;

    /// <summary>PictureBox that receives arrow keys and Tab instead of using them for navigation.</summary>
    private sealed class DesktopView : PictureBox
    {
        protected override bool IsInputKey(Keys keyData) => true;
    }

    private TabPage CreateDesktopTab()
    {
        var page = new TabPage("Desktop");
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true };

        _desktopStart.Text = "Start";
        _desktopStart.Width = 64;
        _desktopStart.Click += DesktopStart;

        _desktopStop.Text = "Stop";
        _desktopStop.Width = 64;
        _desktopStop.Enabled = false;
        _desktopStop.Click += DesktopStop;

        _desktopPause.Text = "Pause";
        _followTimer.Stop();
        _desktopPause.Width = 64;
        _desktopPause.Enabled = false;
        _desktopPause.Click += DesktopPause;

        _desktopMonitor.DropDownStyle = ComboBoxStyle.DropDownList;
        _desktopMonitor.Width = 150;

        _desktopQuality.Minimum = 20;
        _desktopQuality.Maximum = 90;
        _desktopQuality.Value = 55;
        _desktopQuality.TickFrequency = 10;
        _desktopQuality.Width = 120;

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

        _codecCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _codecCombo.Items.AddRange(new object[] { "Auto", "JPEG", "H.264" });
        _codecCombo.SelectedIndex = 0;
        _codecCombo.Width = 80;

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

        _recordPause.Text = "⏸ Pause";
        _recordPause.Width = 80;
        _recordPause.Enabled = false;
        _recordPause.Click += (_, _) =>
        {
            if (_recordTimer.Enabled)
            {
                _recordTimer.Stop();
                _recordPause.Text = "▶ Resume";
            }
            else
            {
                _recordTimer.Start();
                _recordPause.Text = "⏸ Pause";
            }
        };

        _segmentMinutes.Minimum = 0;
        _segmentMinutes.Maximum = 120;
        _segmentMinutes.Value = 0;
        _segmentMinutes.Increment = 5;
        _segmentMinutes.Width = 45;
        _segmentMinutes.Margin = new Padding(8, 3, 0, 0);

        _autoCapture.Text = "Auto capture";
        _autoCapture.Width = 100;
        _autoCapture.Click += (_, _) =>
        {
            if (_autoCaptureTimer.Enabled)
            {
                _autoCaptureTimer.Stop();
                _autoCapture.Text = "Auto capture";
                _desktopStatus.Text = "Automatic capture stopped.";
                return;
            }

            using var dialog = new FolderBrowserDialog { Description = "Folder for the periodic screenshots" };
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
            {
                return;
            }

            _autoCaptureFolder = dialog.SelectedPath;
            _autoCaptureTimer.Start();
            _autoCapture.Text = "Stop capture";
            _desktopStatus.Text = $"Capturing every 5 s into {_autoCaptureFolder}";
        };
        _autoCaptureTimer.Tick += (_, _) =>
        {
            if (_canvas is null || _autoCaptureFolder.Length == 0)
            {
                return;
            }

            try
            {
                var path = Path.Combine(_autoCaptureFolder, $"capture-{DateTime.Now:yyyyMMdd-HHmmss}.png");
                _canvas.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
            catch
            {
                // A missed capture is not worth interrupting the session.
            }
        };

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

        _captureArea.Text = "Area";
        _captureArea.AutoSize = true;
        _captureArea.Padding = new Padding(8, 7, 0, 0);
        _captureArea.CheckedChanged += (_, _) =>
        {
            _areaStart = null;
            _areaCurrent = null;
            _desktop.Invalidate();
        };

        _followCursor.Text = "Follow cursor";
        _followCursor.AutoSize = true;
        _followCursor.Padding = new Padding(8, 7, 0, 0);
        _followCursor.CheckedChanged += (_, _) =>
        {
            if (_followCursor.Checked)
            {
                _followTimer.Start();
            }
            else
            {
                _followTimer.Stop();
            }
        };
        _followTimer.Tick += async (_, _) => await FollowCursorTickAsync();

        _freeze.Text = "Freeze";
        _freeze.Width = 70;
        _freeze.Click += (_, _) =>
        {
            if (_frozenImage is not null)
            {
                _frozenImage.Dispose();
                _frozenImage = null;
                _desktop.Image = _canvas;
                _desktop.Invalidate();
                _freeze.Text = "Freeze";
                _desktopStatus.Text = "Live view.";
                return;
            }

            if (_canvas is null)
            {
                return;
            }

            _frozenImage = new Bitmap(_canvas);
            _desktop.Image = _frozenImage;
            _desktop.Invalidate();
            _freeze.Text = "Unfreeze";
            _desktopStatus.Text = "Frozen image - the session keeps running underneath.";
        };

        var annotationColor = new Button { Text = "Color", Width = 55, BackColor = Color.Red };
        annotationColor.Click += (_, _) =>
        {
            using var dialog = new ColorDialog { Color = _annotationColor, FullOpen = true };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
            {
                _annotationColor = dialog.Color;
                annotationColor.BackColor = dialog.Color;
            }
        };

        _annotationWidth.Minimum = 1;
        _annotationWidth.Maximum = 10;
        _annotationWidth.Value = 2;
        _annotationWidth.Width = 45;

        _annotationTool.DropDownStyle = ComboBoxStyle.DropDownList;
        _annotationTool.Items.AddRange(new object[] { "Line", "Rectangle", "Arrow", "Laser" });
        _annotationTool.SelectedIndex = 0;
        _annotationTool.Width = 85;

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
            new Label { Text = "Quality", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopQuality, _codecCombo,
            new Label { Text = "FPS", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopFps,
            new Label { Text = "Width", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopWidth,
            new Label { Text = "View", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopMode,
            new Label { Text = "Limit", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopLimit,
            _desktopControl, _keyCombo, _desktopSendKeys, _desktopSave, _desktopRecord, _recordPause, _segmentMinutes, _autoCapture,
            _audioSystem, _audioMicrophone, audioDevices, audioTest, _systemVolume, _systemGain, _micVolume, _micGain, _audioBuffer, _bassBoost, _gate, _desktopClipboard, _desktopPtt, _pttKey, _desktopTouch, _annotate, _captureArea, _followCursor, _freeze, annotationColor, _annotationWidth, _annotationTool, _normalize, _audioRecord, _vuMeter, _streamQuality, _desktopStatus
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
        _laserTimer.Tick += (_, _) =>
        {
            var removed = _laserStrokes.RemoveAll(stroke => Environment.TickCount64 - stroke.Timestamp > 2000);
            if (removed > 0)
            {
                _desktop.Invalidate();
            }
        };
        _laserTimer.Start();
        _recordBlink.Tick += (_, _) =>
        {
            _desktopRecord.ForeColor = _desktopRecord.ForeColor == Color.Red ? Theme.TextColor : Color.Red;
        };

        LoadAnnotation();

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
        ResetH264Stream();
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
            var options = new StreamOptions(
                _desktopMonitor.SelectedIndex <= 0 ? -1 : _desktopMonitor.SelectedIndex - 1,
                int.TryParse(_desktopWidth.SelectedItem?.ToString(), out var width) ? width : 1600,
                _desktopQuality.Value,
                (int)_desktopFps.Value,
                _desktopLimit.SelectedIndex switch { 1 => 512, 2 => 1024, 3 => 2048, 4 => 5120, _ => 0 },
                0,
                0,
                0,
                0,
                _codecCombo.SelectedIndex switch { 1 => "jpeg", 2 => "h264", _ => "auto" });
            _lastScreenOptions = options;
            await StartStreamAsync(options);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private async Task StartStreamAsync(StreamOptions options)
    {
        ResetH264Stream();

        // Never ask for H.264 when the dashboard itself cannot decode it.
        var codec = string.Equals(options.Codec, "auto", StringComparison.OrdinalIgnoreCase) && !H264Decoder.IsAvailable
            ? "jpeg"
            : options.Codec;
        var response = await RequestAsync(Commands.ScreenStart, new
        {
            monitor = options.Monitor,
            maxWidth = options.MaxWidth,
            quality = options.Quality,
            fps = options.Fps,
            maxKbps = options.MaxKbps,
            x = options.X,
            y = options.Y,
            width = options.Width,
            height = options.Height,
            codec
        });
        var info = response.As<ScreenInfoDto>() ?? throw new InvalidDataException("Invalid screen info");
        _remoteScreen = new Size(info.Width, info.Height);
        _streaming = true;
        _paused = false;
        _controlActive = false;
        _desktopStart.Enabled = false;
        _desktopStop.Enabled = true;
        _desktopPause.Enabled = true;
        _desktopPause.Text = "Pause";
        _followTimer.Stop();
        _desktopSave.Enabled = true;
        _desktopRecord.Enabled = true;
        _desktopControl.Enabled = true;
        _desktopControl.Text = "Take control";
        _desktopControl.BackColor = Theme.SurfaceAlt;
        _desktopControl.ForeColor = Theme.TextColor;
        _audioSystem.Enabled = true;
        _audioMicrophone.Enabled = true;
        var codecLabel = string.Equals(info.Codec, "h264", StringComparison.OrdinalIgnoreCase) ? "H.264" : "JPEG";
        _desktopStatus.Text = $"Streaming {info.Width}×{info.Height} @ {_desktopFps.Value} fps - {codecLabel} - view only";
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
        ResetH264Stream();
        _desktopStart.Enabled = true;
        _desktopStop.Enabled = false;
        _desktopPause.Enabled = false;
        _desktopPause.Text = "Pause";
        _followTimer.Stop();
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

    /// <summary>Switches the captured monitor to the one under the target's cursor.</summary>
    private async Task FollowCursorTickAsync()
    {
        if (_followBusy
            || !_streaming
            || _paused
            || _desktopMonitor.SelectedIndex <= 0 // not in "All monitors" mode
            || _lastScreenOptions is not { } options
            || _monitors.Length == 0)
        {
            return;
        }

        _followBusy = true;
        try
        {
            var response = await _connection.RequestAsync(Commands.SystemCursor, null, TimeSpan.FromSeconds(5));
            var cursor = response.As<CursorDto>();
            if (cursor is null)
            {
                return;
            }

            var index = Array.FindIndex(_monitors, monitor =>
                new Rectangle(monitor.X, monitor.Y, monitor.Width, monitor.Height).Contains(cursor.X, cursor.Y));
            if (index < 0 || index == options.Monitor)
            {
                return;
            }

            var updated = options with { Monitor = index, X = 0, Y = 0, Width = 0, Height = 0 };
            _lastScreenOptions = updated;
            await RequestAsync(Commands.ScreenStop);
            await StartStreamAsync(updated);
            _desktopStatus.Text = $"Following the cursor to monitor {index}.";
        }
        catch
        {
            // Following is best effort.
        }
        finally
        {
            _followBusy = false;
        }
    }

    private async Task RestartWithRegionAsync(StreamOptions region)
    {
        try
        {
            await RequestAsync(Commands.ScreenStop);
            await StartStreamAsync(region);
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void DesktopPaint(object? sender, PaintEventArgs e)
    {
        if (_areaStart is { } areaFrom && _areaCurrent is { } areaTo)
        {
            using var areaPen = new Pen(Color.Yellow, 1f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            e.Graphics.DrawRectangle(
                areaPen,
                Rectangle.FromLTRB(
                    Math.Min(areaFrom.X, areaTo.X),
                    Math.Min(areaFrom.Y, areaTo.Y),
                    Math.Max(areaFrom.X, areaTo.X),
                    Math.Max(areaFrom.Y, areaTo.Y)));
        }

        foreach (var (from, to, timestamp) in _laserStrokes)
        {
            var age = Environment.TickCount64 - timestamp;
            var alpha = (int)Math.Clamp(255 * (1 - age / 2000.0), 0, 255);
            using var laserPen = new Pen(Color.FromArgb(alpha, Color.Red), 4f);
            e.Graphics.DrawLine(laserPen, from, to);
        }

        if (_strokes.Count == 0)
        {
            return;
        }

        using var pen = new Pen(_annotationColor, (float)_annotationWidth.Value);
        foreach (var (from, to, tool) in _strokes)
        {
            switch (tool)
            {
                case "Rectangle":
                    e.Graphics.DrawRectangle(
                        pen,
                        Rectangle.FromLTRB(
                            Math.Min(from.X, to.X),
                            Math.Min(from.Y, to.Y),
                            Math.Max(from.X, to.X),
                            Math.Max(from.Y, to.Y)));
                    break;

                case "Arrow":
                    e.Graphics.DrawLine(pen, from, to);
                    DrawArrowHead(e.Graphics, pen, from, to);
                    break;

                default:
                    e.Graphics.DrawLine(pen, from, to);
                    break;
            }
        }
    }

    private static void DrawArrowHead(Graphics graphics, Pen pen, Point from, Point to)
    {
        var angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
        const double spread = Math.PI / 7;
        const int length = 14;
        graphics.DrawLine(pen, to, new Point(
            to.X - (int)(length * Math.Cos(angle - spread)),
            to.Y - (int)(length * Math.Sin(angle - spread))));
        graphics.DrawLine(pen, to, new Point(
            to.X - (int)(length * Math.Cos(angle + spread)),
            to.Y - (int)(length * Math.Sin(angle + spread))));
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

        // Split into segments of N minutes when configured.
        if (_segmentMinutes.Value > 0
            && Environment.TickCount64 - _segmentStart > (long)_segmentMinutes.Value * 60_000)
        {
            try
            {
                _recorder.Dispose();
                _segmentIndex++;
                _recordingPath = Path.Combine(
                    Path.GetDirectoryName(_recordingPath) ?? ".",
                    $"{Path.GetFileNameWithoutExtension(_recordingPath)}-{_segmentIndex:000}{Path.GetExtension(_recordingPath)}");
                _recorder = new AviRecorder(_recordingPath, (int)_desktopFps.Value, _remoteScreen.Width, _remoteScreen.Height);
                _segmentStart = Environment.TickCount64;
                _desktopStatus.Text = $"Recording segment {_segmentIndex} - {Path.GetFileName(_recordingPath)}";
            }
            catch
            {
                // Keep the old file if the new segment cannot be opened.
            }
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

    private void ToggleRecording()    {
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
            _recordingPath = dialog.FileName;
            _segmentStart = Environment.TickCount64;
            _segmentIndex = 0;
            _recordTimer.Start();
            _recordPause.Enabled = true;
            _recordPause.Text = "⏸ Pause";
            _recordBlink.Start();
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
        _recordPause.Enabled = false;
        _recordBlink.Stop();
        _desktopRecord.ForeColor = Theme.TextColor;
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
    private static int AddAudioSamples(BufferedWaveProvider? buffer, IOpusDecoder? decoder, byte[] data, float gain = 1f, WaveFileWriter? recorder = null, bool normalize = false, EqState? equalizer = null, float bassGain = 0f, AviRecorder? aviRecorder = null, int aviChannels = 1)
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

        aviRecorder?.WriteAudio(pcm, aviChannels);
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
            UpdateVu(AddAudioSamples(_systemBuffer, _systemDecoder, data, (float)_systemGain.Value / 100f, _audioRecorder, _normalize.Checked, _systemEq, (float)_bassBoost.Value / 100f, _recorder, _systemBuffer?.WaveFormat.Channels ?? 1));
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

        if (data[0] == 2)
        {
            HandleH264Frame(data);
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
                if (_frozenImage is null)
                {
                    _desktop.Image = _canvas;
                }
            }

            if (_frozenImage is null)
            {
                _desktop.Invalidate();
            }
            if (_desktopMode.SelectedIndex == 1 && _desktop.Image is { } displayed && _desktop.Size != displayed.Size)
            {
                _desktop.Size = displayed.Size;
            }
        });
    }

    // ---------------------------------------------------------------- H.264

    /// <summary>Decodes an H.264 frame on the receive thread and hands the pixels to the UI.</summary>
    private void HandleH264Frame(byte[] data)
    {
        var result = DecodeResult.Failed;
        lock (_h264Lock)
        {
            try
            {
                _h264Decoder ??= new H264Decoder();
                result = _h264Decoder.Decode(data, 1, out var width, out var height, out var pixels);
                if (result == DecodeResult.Frame)
                {
                    var size = width * height * 4;
                    if (_h264Pending is null || _h264Pending.Length != size)
                    {
                        _h264Pending = new byte[size];
                    }

                    pixels.CopyTo(_h264Pending);
                    _h264PendingWidth = width;
                    _h264PendingHeight = height;
                    if (!_h264RenderQueued)
                    {
                        _h264RenderQueued = true;
                        BeginInvoke(RenderH264Frame);
                    }
                }
            }
            catch
            {
                ResetH264DecoderLocked();
                result = DecodeResult.Failed;
            }
        }

        if (result == DecodeResult.Failed)
        {
            _ = RequestKeyframeAsync();
        }
    }

    /// <summary>Copies the newest decoded frame into the canvas (UI thread).</summary>
    private void RenderH264Frame()
    {
        lock (_h264Lock)
        {
            _h264RenderQueued = false;
            if (_h264Pending is null || IsDisposed)
            {
                return;
            }

            var width = _h264PendingWidth;
            var height = _h264PendingHeight;
            if (_canvas is null || _canvas.Width != width || _canvas.Height != height)
            {
                if (_frozenImage is null)
                {
                    _desktop.Image = null;
                }

                _canvas?.Dispose();
                _canvas = new Bitmap(width, height, PixelFormat.Format32bppRgb);
                if (_frozenImage is null)
                {
                    _desktop.Image = _canvas;
                }
            }

            var bits = _canvas.LockBits(
                new Rectangle(0, 0, width, height),
                ImageLockMode.WriteOnly,
                PixelFormat.Format32bppRgb);
            try
            {
                Marshal.Copy(_h264Pending, 0, bits.Scan0, _h264Pending.Length);
            }
            finally
            {
                _canvas.UnlockBits(bits);
            }

            Interlocked.Increment(ref _framesThisSecond);
        }

        if (_frozenImage is null)
        {
            _desktop.Invalidate();
            if (_desktopMode.SelectedIndex == 1 && _desktop.Image is { } displayed && _desktop.Size != displayed.Size)
            {
                _desktop.Size = displayed.Size;
            }
        }
    }

    /// <summary>Asks the agent for an I-frame after a decode error (throttled).</summary>
    private async Task RequestKeyframeAsync()
    {
        if (!_streaming || _paused || _connection.IsClosed)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastKeyframeRequest) < 1000)
        {
            return;
        }

        Interlocked.Exchange(ref _lastKeyframeRequest, now);
        try
        {
            await _connection.RequestAsync(Commands.ScreenKeyframe, null, TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Best effort: the encoder sends a keyframe every GOP anyway.
        }
    }

    private void ResetH264Stream()
    {
        lock (_h264Lock)
        {
            ResetH264DecoderLocked();
            _h264Pending = null;
            _h264PendingWidth = 0;
            _h264PendingHeight = 0;
        }
    }

    private void ResetH264DecoderLocked()
    {
        _h264Decoder?.Dispose();
        _h264Decoder = null;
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

    /// <summary>Moves the desktop view into a borderless full-screen window (F11 / Esc to leave).</summary>
    private void ToggleFullscreen()
    {
        if (_fullscreenForm is not null)
        {
            _fullscreenForm.Close();
            return;
        }

        _desktopHome = _desktopHost.Parent;
        _desktopHost.Parent?.Controls.Remove(_desktopHost);
        var form = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            WindowState = FormWindowState.Maximized,
            TopMost = true,
            BackColor = Color.Black,
            Text = "Remote desktop"
        };
        form.KeyPreview = true;
        form.KeyDown += (_, eventArgs) =>
        {
            if (eventArgs.KeyCode is Keys.F11 or Keys.Escape)
            {
                eventArgs.SuppressKeyPress = true;
                ToggleFullscreen();
            }
        };
        form.FormClosed += (_, _) =>
        {
            form.Controls.Remove(_desktopHost);
            _desktopHome?.Controls.Add(_desktopHost);
            _desktopHost.Dock = DockStyle.Fill;
            _fullscreenForm = null;
        };
        _desktopHost.Dock = DockStyle.Fill;
        form.Controls.Add(_desktopHost);
        _fullscreenForm = form;
        form.Show();
        _desktop.Focus();
    }

    private void DesktopMouseDown(object? sender, MouseEventArgs e)
    {
        if (_captureArea.Checked)
        {
            _areaStart = e.Location;
            _areaCurrent = e.Location;
            return;
        }

        if (_annotate.Checked)
        {
            if (e.Button == MouseButtons.Right)
            {
                _strokes.Clear();
                SaveAnnotation();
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
        if (_captureArea.Checked)
        {
            var start = _areaStart;
            var end = e.Location;
            _areaStart = null;
            _areaCurrent = null;
            _captureArea.Checked = false;
            _desktop.Invalidate();
            if (start is { } from && _lastScreenOptions is { } options)
            {
                var first = MapPoint(new Point(Math.Min(from.X, end.X), Math.Min(from.Y, end.Y)));
                var second = MapPoint(new Point(Math.Max(from.X, end.X), Math.Max(from.Y, end.Y)));
                if (first is not null && second is not null)
                {
                    var x = (int)(first.Value.X * _remoteScreen.Width);
                    var y = (int)(first.Value.Y * _remoteScreen.Height);
                    var width = (int)((second.Value.X - first.Value.X) * _remoteScreen.Width);
                    var height = (int)((second.Value.Y - first.Value.Y) * _remoteScreen.Height);
                    if (width >= 32 && height >= 32)
                    {
                        var region = options with { Monitor = 0, X = x, Y = y, Width = width, Height = height };
                        _lastScreenOptions = region;
                        _ = RestartWithRegionAsync(region);
                    }
                }
            }

            return;
        }

        if (_annotate.Checked)
        {
            if (_strokeStart is { } start && _annotationTool.SelectedIndex > 0)
            {
                _strokes.Add((start, e.Location, _annotationTool.SelectedItem?.ToString() ?? "Line"));
            }

            _strokeStart = null;
            SaveAnnotation();
            _desktop.Invalidate();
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
        if (_captureArea.Checked)
        {
            if (_areaStart is not null)
            {
                _areaCurrent = e.Location;
                _desktop.Invalidate();
            }

            return;
        }

        if (_annotate.Checked)
        {
            if (_strokeStart is { } from)
            {
                if (_annotationTool.SelectedItem?.ToString() == "Laser")
                {
                    _laserStrokes.Add((from, e.Location, Environment.TickCount64));
                    _strokeStart = e.Location;
                    _desktop.Invalidate();
                    return;
                }

                _strokes.Add((from, e.Location, "Line"));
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
        if (e.KeyCode == Keys.F11)
        {
            e.SuppressKeyPress = true;
            ToggleFullscreen();
            return;
        }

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
        ResetH264Stream();
        StopRecording();
        _recordTimer.Stop();
        _audioRecorder?.Dispose();
        _audioRecorder = null;
        _desktop.Image = null;
        _canvas?.Dispose();
        _canvas = null;
        _frozenImage?.Dispose();
        _frozenImage = null;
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
