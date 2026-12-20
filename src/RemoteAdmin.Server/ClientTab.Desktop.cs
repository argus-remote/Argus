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
    private readonly Button _snapshotButton = new();
    private readonly Button _compareToggle = new();
    private Bitmap? _snapshot;
    private bool _compareDragging;
    private RemoteCursorDto? _remoteCursor;
    private Image? _remoteCursorShape;
    private string _remoteCursorShapeData = "";
    private OperatorPresence.Entry? _presence;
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
    private readonly List<string> _recordingFiles = new();
    private long _segmentStart;
    private int _segmentIndex;
    private readonly System.Windows.Forms.Timer _autoCaptureTimer = new() { Interval = 5000 };
    private string _autoCaptureFolder = "";
    private readonly CheckBox _normalize = new();
    private readonly CheckBox _sharpen = new();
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

            _lastHistoryStrokeCount = _strokes.Count;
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
            var json = _strokes.Count == 0
                ? ""
                : System.Text.Json.JsonSerializer.Serialize(
                    _strokes.Select(stroke => new StoredStroke(stroke.From.X, stroke.From.Y, stroke.To.X, stroke.To.Y, stroke.Tool)));
            if (json.Length > 0
                && _strokes.Count != _lastHistoryStrokeCount
                && (meta.AnnotationHistory.Count == 0 || meta.AnnotationHistory[^1] != json))
            {
                meta.AnnotationHistory.Add(json);
                if (meta.AnnotationHistory.Count > 20)
                {
                    meta.AnnotationHistory.RemoveAt(0);
                }
            }

            _lastHistoryStrokeCount = _strokes.Count;
            meta.Annotation = json;
            ClientMetaStore.Set(AnnotationOwner, meta);
        }
        catch
        {
            // Best effort.
        }
    }

    private int _lastHistoryStrokeCount;
    private ChatForm? _chatForm;
    private readonly List<ChatLineDto> _chatBacklog = new();

    /// <summary>Restores an earlier annotation snapshot by index.</summary>
    private void ShowAnnotationHistory()
    {
        var meta = ClientMetaStore.Get(AnnotationOwner);
        if (meta.AnnotationHistory.Count == 0)
        {
            _desktopStatus.Text = "No annotation history for this client yet.";
            return;
        }

        var rows = meta.AnnotationHistory
            .Select((json, index) => new[]
            {
                index.ToString(),
                CountStrokes(json).ToString(),
                string.Join(", ", Tools(json)),
                json.Length > 90 ? json[..90] + "…" : json
            })
            .ToArray();

        using var dialog = new TextListForm(
            $"Annotation history - {AnnotationOwner}",
            new[] { "Index", "Strokes", "Tools", "Preview" },
            rows,
            row =>
            {
                // Double-click a row to restore that snapshot.
                if (int.TryParse(row[0], out var index))
                {
                    RestoreAnnotationHistory(index);
                }
            });
        dialog.ShowDialog(FindForm());
    }

    private static List<StoredStroke> ParseStrokes(string json)
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<StoredStroke>>(json) ?? new List<StoredStroke>();
        }
        catch
        {
            return new List<StoredStroke>();
        }
    }

    private static int CountStrokes(string json) => ParseStrokes(json).Count;

    private static string[] Tools(string json) =>
        ParseStrokes(json).Select(stroke => stroke.Tool).Distinct().ToArray();

    private void RestoreAnnotationHistory(int index)
    {
        var meta = ClientMetaStore.Get(AnnotationOwner);
        if (index < 0 || index >= meta.AnnotationHistory.Count)
        {
            return;
        }

        var stored = ParseStrokes(meta.AnnotationHistory[index]);
        _strokes.Clear();
        foreach (var stroke in stored)
        {
            _strokes.Add((new Point(stroke.X1, stroke.Y1), new Point(stroke.X2, stroke.Y2), stroke.Tool));
        }

        _lastHistoryStrokeCount = _strokes.Count;
        SaveAnnotation();
        _desktop.Invalidate();
        _desktopStatus.Text = $"Annotation history entry {index} restored.";
    }
    private Point? _strokeStart;
    private WaveFileWriter? _audioRecorder;
    private string? _audioRecordingPath;
    private readonly Label _watermark = new();
    private readonly Label _streamQuality = new();
    private readonly System.Windows.Forms.Timer _fpsTimer = new() { Interval = 1000 };
    private int _framesThisSecond;
    private volatile bool _pttHeld;
    private IntPtr _keyboardHook;
    private LowLevelKeyboardProc? _keyboardHookProc;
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
    private bool _panning;
    private Point _panStart;
    private Point _panScroll;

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
        /// <summary>View-only rotation in degrees (0, 90, 180, 270); input is disabled while rotated.</summary>
        public int Rotation { get; set; }

        /// <summary>View-only crop in image coordinates (Empty = whole image); input is disabled while set.</summary>
        public Rectangle SourceRect { get; set; }

        /// <summary>Snapshot shown on the left side of the divider in before/after mode.</summary>
        public Image? BeforeImage { get; set; }

        public bool CompareMode { get; set; }

        /// <summary>Position of the before/after divider, 0..1 of the displayed image width.</summary>
        public float CompareSplit { get; set; } = 0.5f;

        /// <summary>Latest cursor sample streamed by the agent, drawn over the picture.</summary>
        public RemoteCursorDto? RemoteCursor { get; set; }

        /// <summary>Icon of the remote cursor (decoded from the agent's PNG).</summary>
        public Image? RemoteCursorShape { get; set; }

        protected override bool IsInputKey(Keys keyData) => true;

        /// <summary>Rectangle where the image is actually displayed, for the current size mode.</summary>
        public Rectangle ImageRectangle()
        {
            if (Image is null)
            {
                return Rectangle.Empty;
            }

            switch (SizeMode)
            {
                case PictureBoxSizeMode.Zoom:
                    var scale = Math.Min((float)ClientSize.Width / Image.Width, (float)ClientSize.Height / Image.Height);
                    var width = (int)(Image.Width * scale);
                    var height = (int)(Image.Height * scale);
                    return new Rectangle((ClientSize.Width - width) / 2, (ClientSize.Height - height) / 2, width, height);

                case PictureBoxSizeMode.StretchImage:
                    return ClientRectangle;

                default:
                    return new Rectangle(0, 0, Image.Width, Image.Height);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintContent(e);
            PaintRemoteCursor(e.Graphics);
            PaintPeerCursors(e.Graphics);
        }

        /// <summary>Operator entry of this view (multi-operator presence).</summary>
        public OperatorPresence.Entry? Presence { get; set; }

        /// <summary>Draws the cursors of the other operators working on the same machine.</summary>
        private void PaintPeerCursors(Graphics graphics)
        {
            if (Presence is null || Image is null || CompareMode || Rotation != 0 || !SourceRect.IsEmpty)
            {
                return;
            }

            var rectangle = ImageRectangle();
            if (rectangle.Width <= 0 || rectangle.Height <= 0)
            {
                return;
            }

            foreach (var peer in OperatorPresence.Others(Presence))
            {
                var x = rectangle.Left + (float)(peer.X * rectangle.Width);
                var y = rectangle.Top + (float)(peer.Y * rectangle.Height);
                using var brush = new SolidBrush(peer.Color);
                using var pen = new Pen(Color.White, 1f);
                var arrow = new[]
                {
                    new PointF(x, y),
                    new PointF(x + 10, y + 10),
                    new PointF(x + 4, y + 11),
                    new PointF(x, y + 16)
                };
                graphics.FillPolygon(brush, arrow);
                graphics.DrawPolygon(pen, arrow);
                graphics.DrawString(peer.Operator, Font, brush, x + 12, y + 4);
            }
        }

        private void PaintContent(PaintEventArgs e)
        {
            if (CompareMode && BeforeImage is not null && Image is not null && Rotation == 0 && SourceRect.IsEmpty)
            {
                PaintCompare(e.Graphics);
                return;
            }

            if ((Rotation == 0 && SourceRect.IsEmpty) || Image is null)
            {
                base.OnPaint(e);
                return;
            }

            var graphics = e.Graphics;
            if (Rotation == 0)
            {
                var scale = Math.Min((float)ClientSize.Width / SourceRect.Width, (float)ClientSize.Height / SourceRect.Height);
                var width = SourceRect.Width * scale;
                var height = SourceRect.Height * scale;
                graphics.DrawImage(
                    Image,
                    new RectangleF((ClientSize.Width - width) / 2f, (ClientSize.Height - height) / 2f, width, height),
                    SourceRect,
                    GraphicsUnit.Pixel);
                return;
            }

            graphics.TranslateTransform(ClientSize.Width / 2f, ClientSize.Height / 2f);
            graphics.RotateTransform(Rotation);
            var available = Rotation is 90 or 270
                ? new Size(ClientSize.Height, ClientSize.Width)
                : ClientSize;
            var zoom = Math.Min((float)available.Width / Image.Width, (float)available.Height / Image.Height);
            var rotatedWidth = Image.Width * zoom;
            var rotatedHeight = Image.Height * zoom;
            graphics.DrawImage(Image, -rotatedWidth / 2f, -rotatedHeight / 2f, rotatedWidth, rotatedHeight);
        }

        /// <summary>Draws the remote cursor (streamed at high frequency) over the picture.</summary>
        private void PaintRemoteCursor(Graphics graphics)
        {
            if (RemoteCursor is not { } cursor
                || Image is null
                || CompareMode
                || Rotation != 0
                || !SourceRect.IsEmpty)
            {
                return;
            }

            var rectangle = ImageRectangle();
            if (rectangle.Width <= 0 || rectangle.Height <= 0)
            {
                return;
            }

            var scaleX = rectangle.Width / (float)Image.Width;
            var scaleY = rectangle.Height / (float)Image.Height;
            var x = rectangle.Left + (float)(cursor.X * rectangle.Width);
            var y = rectangle.Top + (float)(cursor.Y * rectangle.Height);
            if (RemoteCursorShape is { } shape)
            {
                graphics.DrawImage(
                    shape,
                    x - cursor.HotspotX * scaleX,
                    y - cursor.HotspotY * scaleY,
                    shape.Width * scaleX,
                    shape.Height * scaleY);
            }
            else
            {
                using var pen = new Pen(Color.Orange, 1.5f);
                graphics.DrawEllipse(pen, x - 4, y - 4, 8, 8);
            }
        }

        /// <summary>Draws the snapshot on the left of the divider and the live picture on the right.</summary>
        private void PaintCompare(Graphics graphics)
        {
            var rectangle = ImageRectangle();
            if (rectangle.Width <= 0 || rectangle.Height <= 0 || BeforeImage is null || Image is null)
            {
                return;
            }

            var splitX = rectangle.Left + Math.Clamp((int)(rectangle.Width * CompareSplit), 1, rectangle.Width - 1);
            graphics.SetClip(new Rectangle(rectangle.Left, rectangle.Top, splitX - rectangle.Left, rectangle.Height));
            graphics.DrawImage(BeforeImage, rectangle);
            graphics.ResetClip();
            graphics.SetClip(new Rectangle(splitX, rectangle.Top, rectangle.Right - splitX, rectangle.Height));
            graphics.DrawImage(Image, rectangle);
            graphics.ResetClip();

            using var divider = new Pen(Color.Orange, 2f);
            graphics.DrawLine(divider, splitX, rectangle.Top, splitX, rectangle.Bottom);

            using var badge = new SolidBrush(Color.FromArgb(170, 0, 0, 0));
            graphics.FillRectangle(badge, rectangle.Left + 4, rectangle.Top + 4, 62, 20);
            graphics.FillRectangle(badge, splitX + 4, rectangle.Top + 4, 40, 20);
            TextRenderer.DrawText(graphics, "Before", Font, new Point(rectangle.Left + 8, rectangle.Top + 6), Color.White);
            TextRenderer.DrawText(graphics, "Live", Font, new Point(splitX + 8, rectangle.Top + 6), Color.White);
        }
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
        _desktopQuality.Maximum = 95;
        _desktopQuality.Value = 75;
        _desktopQuality.TickFrequency = 10;
        _desktopQuality.Width = 120;

        _desktopFps.Minimum = 1;
        _desktopFps.Maximum = 60;
        _desktopFps.Value = 15;
        _desktopFps.Width = 50;

        _desktopWidth.DropDownStyle = ComboBoxStyle.DropDownList;
        _desktopWidth.Items.AddRange(new object[] { "640", "800", "1024", "1280", "1600", "1920", "2560", "3840" });
        _desktopWidth.SelectedIndex = 4;
        _desktopWidth.Width = 70;

        _desktopMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _desktopMode.Items.AddRange(new object[] { "Fit", "100 %", "Stretch", "Exact" });
        _desktopMode.SelectedIndex = 0;
        _desktopMode.Width = 70;
        _desktopMode.SelectedIndexChanged += (_, _) => ApplyDisplayMode();

        _desktopLimit.DropDownStyle = ComboBoxStyle.DropDownList;
        _desktopLimit.Items.AddRange(new object[] { "No limit", "128 KB/s", "256 KB/s", "512 KB/s", "1 MB/s", "2 MB/s", "5 MB/s" });
        _desktopLimit.SelectedIndex = 0;
        _desktopLimit.Width = 90;
        _desktopLimit.SelectedIndexChanged += (_, _) =>
        {
            // Heuristic recommendation for the selected bandwidth cap.
            var (width, quality, fps) = _desktopLimit.SelectedIndex switch
            {
                1 => ("640", 25, 2),
                2 => ("800", 30, 4),
                3 => ("1024", 40, 10),
                4 => ("1280", 50, 10),
                5 => ("1600", 60, 15),
                6 => ("1920", 70, 20),
                _ => ("", 0, 0)
            };
            if (width.Length > 0)
            {
                _desktopStatus.Text = $"For {_desktopLimit.SelectedItem}: {width} px, quality {quality}, {fps} fps suggested.";
            }
        };

        _codecCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _codecCombo.Items.AddRange(new object[] { "Auto", "JPEG", "H.264" });
        _codecCombo.SelectedIndex = 0;
        _codecCombo.Width = 80;

        _desktopControl.Text = "Take control";
        _desktopControl.Width = 105;
        _desktopControl.Enabled = false;
        _desktopControl.Click += (_, _) => _ = RequestControlAsync();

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

        var chat = new Button { Text = "Chat…", Width = 70 };
        chat.Click += (_, _) => OpenChat();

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
                SaveCanvasWithCursor(path);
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

        var latency = new Button { Text = "Latency", Width = 70 };
        latency.Click += (_, _) => _ = MeasureLatencyAsync();

        var visualLatency = new Button { Text = "Visual latency", Width = 100 };
        visualLatency.Click += (_, _) => _ = ShowVisualLatencyAsync();

        var rotate = new Button { Text = "Rotate", Width = 70 };
        rotate.Click += (_, _) =>
        {
            _desktop.Rotation = (_desktop.Rotation + 90) % 360;
            _desktop.Invalidate();
            _desktopStatus.Text = _desktop.Rotation == 0
                ? "Rotation reset - input enabled."
                : $"View rotated {_desktop.Rotation}° - input is disabled while rotated.";
        };

        var autoCrop = new Button { Text = "Auto-crop", Width = 80 };
        autoCrop.Click += (_, _) =>
        {
            if (!_desktop.SourceRect.IsEmpty)
            {
                _desktop.SourceRect = Rectangle.Empty;
                _desktop.Invalidate();
                _desktopStatus.Text = "Crop reset - input enabled.";
                return;
            }

            if (_canvas is null)
            {
                return;
            }

            var bounds = DetectContentBounds(_canvas);
            if (bounds.Width < 16 || bounds.Height < 16 || bounds == new Rectangle(0, 0, _canvas.Width, _canvas.Height))
            {
                _desktopStatus.Text = "No uniform border detected.";
                return;
            }

            _desktop.SourceRect = bounds;
            _desktop.Invalidate();
            _desktopStatus.Text = $"Cropped to {bounds.Width}×{bounds.Height} - input is disabled while cropped.";
        };

        _freeze.Text = "Freeze";
        _freeze.Width = 70;        _freeze.Click += (_, _) =>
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

        _snapshotButton.Text = "Snapshot";
        _snapshotButton.Width = 80;
        _snapshotButton.Click += (_, _) => TakeSnapshot();

        _compareToggle.Text = "A/B compare";
        _compareToggle.Width = 90;
        _compareToggle.Enabled = false;
        _compareToggle.Click += (_, _) => ToggleCompare();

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

        var annotationHistory = new Button { Text = "History…", Width = 80 };
        annotationHistory.Click += (_, _) => ShowAnnotationHistory();

        _annotationTool.DropDownStyle = ComboBoxStyle.DropDownList;
        _annotationTool.Items.AddRange(new object[] { "Line", "Rectangle", "Arrow", "Laser" });
        _annotationTool.SelectedIndex = 0;
        _annotationTool.Width = 85;

        _normalize.Text = "Normalize";
        _normalize.AutoSize = true;
        _normalize.Padding = new Padding(8, 7, 0, 0);

        _sharpen.Text = "Sharpen";
        _sharpen.AutoSize = true;
        _sharpen.Padding = new Padding(8, 7, 0, 0);

        var lowBandwidth = new Button { Text = "Low bandwidth", Width = 110 };
        lowBandwidth.Click += (_, _) =>
        {
            _desktopWidth.SelectedItem = "1024";
            _desktopQuality.Value = 30;
            _desktopFps.Value = 5;
            _desktopLimit.SelectedIndex = 3; // 512 KB/s
            _desktopStatus.Text = "Low bandwidth preset set - (re)start the stream to apply.";
        };

        var mobile2G = new Button { Text = "2G mode", Width = 80 };
        mobile2G.Click += (_, _) =>
        {
            _desktopWidth.SelectedItem = "640";
            _desktopQuality.Value = 20;
            _desktopFps.Value = 2;
            _desktopLimit.SelectedIndex = 1; // 128 KB/s
            _desktopStatus.Text = "2G preset set (640 px, quality 20, 2 fps, 128 KB/s) - (re)start the stream to apply.";
        };

        var highQuality = new Button { Text = "High quality", Width = 95 };
        highQuality.Click += (_, _) =>
        {
            _desktopWidth.SelectedItem = "1920";
            _desktopQuality.Value = 90;
            _desktopFps.Value = 20;
            _desktopLimit.SelectedIndex = 0; // No limit
            _codecCombo.SelectedIndex = 0;   // Auto (H.264 when available)
            _desktopStatus.Text = "High quality preset set (1920 px, quality 90, 20 fps, no limit) - (re)start the stream to apply.";
        };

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
            _desktopControl, _keyCombo, _desktopSendKeys, chat, _desktopSave, _desktopRecord, _recordPause, _segmentMinutes, _autoCapture,
            _audioSystem, _audioMicrophone, audioDevices, audioTest, _systemVolume, _systemGain, _micVolume, _micGain, _audioBuffer, _bassBoost, _gate, _desktopClipboard, _desktopPtt, _pttKey, _desktopTouch, _annotate, _captureArea, _followCursor, _freeze, _snapshotButton, _compareToggle, latency, visualLatency, rotate, autoCrop, annotationColor, annotationHistory, _annotationWidth, _annotationTool, _normalize, _sharpen, _audioRecord, lowBandwidth, mobile2G, highQuality, _vuMeter, _streamQuality, _desktopStatus
        });

        _desktopHost.Dock = DockStyle.Fill;
        _desktopHost.AutoScroll = false;
        _desktopHost.Resize += (_, _) => LayoutExactView();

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
        _connection.EventReceived += OnDesktopAgentEvent;

        // Multi-operator presence: other tabs of this machine see this operator's cursor.
        _presence ??= OperatorPresence.Register(_connection.Hello?.Name ?? "");
        _desktop.Presence = _presence;
        OperatorPresence.Changed += OnPresenceChanged;

        // A checkbox that keeps the focus would swallow the PTT key (Space toggles it):
        // give the focus back to the desktop view after every toggle.
        foreach (var checkBox in new[] { _audioSystem, _audioMicrophone, _desktopPtt, _desktopClipboard, _desktopTouch })
        {
            checkBox.CheckedChanged += (_, _) => _desktop.Focus();
        }

        // Push-to-talk is meaningless without the microphone: turn it on automatically.
        _desktopPtt.CheckedChanged += (_, _) =>
        {
            if (!_desktopPtt.Checked)
            {
                return;
            }

            if (!_streaming)
            {
                _desktopStatus.Text = "PTT: start the desktop stream first.";
                return;
            }

            if (!_audioMicrophone.Checked)
            {
                _audioMicrophone.Checked = true;
            }
        };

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
        page.Enter += (_, _) => AttachPttCapture();
        page.Leave += (_, _) => DetachPttCapture();
        page.Disposed += (_, _) => DetachPttCapture();
        return page;
    }

    // ---------------------------------------------------------------- push-to-talk

    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    /// <summary>
    /// Installs a low-level keyboard hook while the Desktop page is active so push-to-talk
    /// works whatever the focus is (even from another application), like a real PTT.
    /// </summary>
    private void AttachPttCapture()
    {
        if (_keyboardHook != IntPtr.Zero)
        {
            return;
        }

        _keyboardHookProc = KeyboardHookProc;
        _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardHookProc, GetModuleHandle(null), 0);
    }

    private void DetachPttCapture()
    {
        EndPtt();
        if (_keyboardHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }

        _keyboardHookProc = null;
    }

    private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _streaming && _desktopPtt.Checked)
        {
            var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            if ((Keys)info.VkCode == PttKey)
            {
                var message = (int)wParam;
                if (message is WmKeyDown or WmSysKeyDown)
                {
                    BeginPtt();
                }
                else if (message is WmKeyUp or WmSysKeyUp)
                {
                    EndPtt();
                }

                // Only swallow the key while Argus is in front: elsewhere it is a normal key.
                if (IsArgusForeground())
                {
                    return 1;
                }
            }
        }

        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    private bool IsArgusForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        return (FindForm() is { } form && form.Handle == foreground)
               || (_fullscreenForm is { } fullscreen && fullscreen.Handle == foreground);
    }

    private void BeginPtt()
    {
        if (!_audioMicrophone.Checked)
        {
            _desktopStatus.Text = "PTT: enable the microphone first (or it failed to start).";
            return;
        }

        if (_pttHeld)
        {
            return;
        }

        _pttHeld = true;
        _desktopStatus.Text = $"PTT: transmitting the microphone (hold {_pttKey.SelectedItem}).";
    }

    private void EndPtt()
    {
        if (!_pttHeld)
        {
            return;
        }

        _pttHeld = false;
        _desktopStatus.Text = "PTT: microphone muted.";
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

            case 3: // Exact: the view wraps the image aspect ratio, no dead zones around it
                _desktopHost.AutoScroll = false;
                _desktop.Dock = DockStyle.None;
                _desktop.SizeMode = PictureBoxSizeMode.Zoom;
                LayoutExactView();
                break;

            default: // Fit
                _desktopHost.AutoScroll = false;
                _desktop.Dock = DockStyle.Fill;
                _desktop.SizeMode = PictureBoxSizeMode.Zoom;
                break;
        }
    }

    /// <summary>
    /// "Exact" mode: sizes the view to the largest rectangle with the stream's aspect ratio,
    /// centered in the host, so the pointer maps 1:1 with no dead zones around the image.
    /// </summary>
    private void LayoutExactView()
    {
        if (_desktopMode.SelectedIndex != 3 || _desktop.Image is null || _desktopHost.ClientSize.Width <= 0)
        {
            return;
        }

        var available = new Size(
            _desktopHost.ClientSize.Width,
            Math.Max(1, _desktopHost.ClientSize.Height - _watermark.Height));
        var image = _desktop.Image.Size;
        var scale = Math.Min((float)available.Width / image.Width, (float)available.Height / image.Height);
        var width = Math.Max(1, (int)(image.Width * scale));
        var height = Math.Max(1, (int)(image.Height * scale));
        _desktop.Size = new Size(width, height);
        _desktop.Location = new Point((available.Width - width) / 2, (available.Height - height) / 2);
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
                _desktopLimit.SelectedIndex switch { 1 => 128, 2 => 256, 3 => 512, 4 => 1024, 5 => 2048, 6 => 5120, _ => 0 },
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

    /// <summary>Asks the remote user before enabling control; releasing never asks.</summary>
    private async Task RequestControlAsync()
    {
        if (!_controlActive)
        {
            try
            {
                var response = await RequestAsync(Commands.InputConsent, null, 120);
                if (response.As<ConsentResultDto>() is not { Accepted: true })
                {
                    _desktopStatus.Text = "The remote user declined remote control.";
                    return;
                }
            }
            catch (Exception exception)
            {
                ShowError(exception);
                return;
            }
        }

        ToggleControl();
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

        // Tell the target so its consent banner shows whether it is controlled.
        SendInput(Commands.InputControl, new { active = _controlActive });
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
        ResetRemoteCursor();
        _desktop.CompareMode = false;
        _compareDragging = false;
        _compareToggle.Text = "A/B compare";
        _compareToggle.BackColor = Theme.SurfaceAlt;
        _compareToggle.ForeColor = Theme.TextColor;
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
                _recordingFiles.Add(_recordingPath);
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
            using var annotated = new Bitmap(_canvas);
            using (var graphics = Graphics.FromImage(annotated))
            {
                DrawAnnotationsOnRecording(graphics, annotated.Size);
                DrawRemoteCursorOnRecording(graphics, annotated.Size);
            }

            using var stream = new MemoryStream();
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.Quality, 45L);
            annotated.Save(stream, JpegCodec, parameters);
            _recorder.WriteFrame(stream.ToArray());
        }
        catch
        {
            // Skip a frame that cannot be encoded.
        }
    }

    /// <summary>Burns the streamed cursor into the recorded frame (frames no longer contain it).</summary>
    private void DrawRemoteCursorOnRecording(Graphics graphics, Size size)
    {
        if (_remoteCursor is not { } cursor || _remoteCursorShape is null || _remoteScreen.Width <= 0)
        {
            return;
        }

        var scale = size.Width / (float)_remoteScreen.Width;
        graphics.DrawImage(
            _remoteCursorShape,
            (float)(cursor.X * size.Width) - cursor.HotspotX * scale,
            (float)(cursor.Y * size.Height) - cursor.HotspotY * scale,
            _remoteCursorShape.Width * scale,
            _remoteCursorShape.Height * scale);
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

    /// <summary>Draws the whiteboard strokes onto the recorded frame, mapped from the view to the image.</summary>
    private void DrawAnnotationsOnRecording(Graphics graphics, Size size)
    {
        if (_strokes.Count == 0 || _desktop.Width <= 0)
        {
            return;
        }

        var scale = (float)size.Width / _desktop.Width;
        using var pen = new Pen(_annotationColor, Math.Max(1f, (float)_annotationWidth.Value * scale));
        foreach (var (from, to, tool) in _strokes)
        {
            var mappedFrom = MapPoint(from);
            var mappedTo = MapPoint(to);
            if (mappedFrom is null || mappedTo is null)
            {
                continue;
            }

            var start = new PointF((float)(mappedFrom.Value.X * size.Width), (float)(mappedFrom.Value.Y * size.Height));
            var end = new PointF((float)(mappedTo.Value.X * size.Width), (float)(mappedTo.Value.Y * size.Height));
            switch (tool)
            {
                case "Rectangle":
                    graphics.DrawRectangle(
                        pen,
                        Rectangle.FromLTRB(
                            (int)Math.Min(start.X, end.X),
                            (int)Math.Min(start.Y, end.Y),
                            (int)Math.Max(start.X, end.X),
                            (int)Math.Max(start.Y, end.Y)));
                    break;

                case "Arrow":
                    graphics.DrawLine(pen, start, end);
                    DrawArrowHead(graphics, pen, Point.Round(start), Point.Round(end));
                    break;

                default:
                    graphics.DrawLine(pen, start, end);
                    break;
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
            _recordingFiles.Clear();
            _recordingFiles.Add(dialog.FileName);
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
        if (S3Uploader.IsConfigured)
        {
            // Every segment of the session, not only the last one.
            foreach (var file in _recordingFiles.Where(File.Exists).ToArray())
            {
                _ = UploadCaptureToS3Async(file);
            }
        }

        _recordingFiles.Clear();
    }

    /// <summary>Pushes a finished capture to S3 when object storage is configured.</summary>
    private async Task UploadCaptureToS3Async(string path)
    {
        try
        {
            var key = $"captures/{_connection.Hello?.Name ?? "agent"}/{Path.GetFileName(path)}";
            await S3Uploader.UploadAsync(path, key);
            _desktopStatus.Text = $"Capture uploaded to S3: {key}";
        }
        catch (Exception exception)
        {
            _desktopStatus.Text = "S3 upload failed: " + exception.Message;
        }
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

        SaveCanvasWithCursor(dialog.FileName, _desktop.Image);
        _desktopStatus.Text = $"Saved {Path.GetFileName(dialog.FileName)}";
    }

    /// <summary>
    /// Saves the current picture to a PNG with the remote cursor burned in: frames no longer
    /// carry it, so screenshots and recordings draw the latest streamed position.
    /// </summary>
    private void SaveCanvasWithCursor(string path, Image? image = null)
    {
        var source = image ?? _canvas;
        if (source is null)
        {
            return;
        }

        using var copy = new Bitmap(source);
        using (var graphics = Graphics.FromImage(copy))
        {
            DrawRemoteCursorOnRecording(graphics, copy.Size);
        }

        copy.Save(path, System.Drawing.Imaging.ImageFormat.Png);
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

            SharpenCanvas();
            if (_frozenImage is null)
            {
                _desktop.Invalidate();
            }
            if (_desktopMode.SelectedIndex == 1 && _desktop.Image is { } displayed && _desktop.Size != displayed.Size)
            {
                _desktop.Size = displayed.Size;
            }
            else if (_desktopMode.SelectedIndex == 3)
            {
                LayoutExactView();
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

            SharpenCanvas();
            Interlocked.Increment(ref _framesThisSecond);
        }

        if (_frozenImage is null)
        {
            _desktop.Invalidate();
            if (_desktopMode.SelectedIndex == 1 && _desktop.Image is { } displayed && _desktop.Size != displayed.Size)
            {
                _desktop.Size = displayed.Size;
            }
            else if (_desktopMode.SelectedIndex == 3)
            {
                LayoutExactView();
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

    /// <summary>Opens the animated clock on both machines to compare the visual delay.</summary>
    private async Task ShowVisualLatencyAsync()
    {
        try
        {
            await RequestAsync(Commands.ScreenClock, null, 10);
            var form = new LatencyClockForm(_connection);
            form.Show(FindForm());
            _desktopStatus.Text = "Compare the two clocks - a clock window opened on the target.";
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    /// <summary>Ten round trips to the agent: min / average / max, shown in the status line.</summary>
    private async Task MeasureLatencyAsync()
    {
        var samples = new List<double>();
        try
        {
            for (var index = 0; index < 10; index++)
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                await _connection.RequestAsync(Commands.SystemPing, null, TimeSpan.FromSeconds(5));
                samples.Add((System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }

        if (samples.Count == 0)
        {
            return;
        }

        _desktopStatus.Text =
            $"Latency ({samples.Count} pings): min {samples.Min():0} ms, avg {samples.Average():0} ms, max {samples.Max():0} ms";
    }

    /// <summary>Bounding box of the pixels that differ from the top-left corner color (uniform borders).</summary>
    private static Rectangle DetectContentBounds(Bitmap bitmap)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            var stride = data.Stride;
            var bytesPerPixel = Math.Max(1, Image.GetPixelFormatSize(bitmap.PixelFormat) / 8);
            var buffer = new byte[stride * bitmap.Height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            var referenceB = buffer[0];
            var referenceG = buffer[1];
            var referenceR = buffer[2];
            bool Differs(int x, int y)
            {
                var offset = y * stride + x * bytesPerPixel;
                return Math.Abs(buffer[offset] - referenceB) > 12
                       || Math.Abs(buffer[offset + 1] - referenceG) > 12
                       || Math.Abs(buffer[offset + 2] - referenceR) > 12;
            }

            int left = 0, top = 0, right = bitmap.Width, bottom = bitmap.Height;
            bool AnyInColumn(int x)
            {
                for (var y = top; y < bottom; y++)
                {
                    if (Differs(x, y))
                    {
                        return true;
                    }
                }

                return false;
            }

            bool AnyInRow(int y)
            {
                for (var x = left; x < right; x++)
                {
                    if (Differs(x, y))
                    {
                        return true;
                    }
                }

                return false;
            }

            while (left < right && !AnyInColumn(left))
            {
                left++;
            }

            while (right > left && !AnyInColumn(right - 1))
            {
                right--;
            }

            while (top < bottom && !AnyInRow(top))
            {
                top++;
            }

            while (bottom > top && !AnyInRow(bottom - 1))
            {
                bottom--;
            }

            return Rectangle.FromLTRB(left, top, right, bottom);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    /// <summary>Optional unsharp mask on the canvas (opt-in: it costs CPU on every frame).</summary>
    private void SharpenCanvas()
    {
        if (!_sharpen.Checked || _canvas is null || _canvas.Width < 3 || _canvas.Height < 3)
        {
            return;
        }

        var width = _canvas.Width;
        var height = _canvas.Height;
        var data = _canvas.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.ReadWrite,
            _canvas.PixelFormat);
        try
        {
            var bytesPerPixel = Math.Max(1, Image.GetPixelFormatSize(_canvas.PixelFormat) / 8);
            var channels = Math.Min(3, bytesPerPixel);
            var stride = data.Stride;
            var previous = new byte[stride];
            var current = new byte[stride];
            var next = new byte[stride];
            var original = new byte[stride];
            Marshal.Copy(data.Scan0, previous, 0, stride);
            Marshal.Copy(IntPtr.Add(data.Scan0, stride), current, 0, stride);
            for (var y = 1; y < height - 1; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, (y + 1) * stride), next, 0, stride);
                Buffer.BlockCopy(current, 0, original, 0, stride);
                for (var x = 1; x < width - 1; x++)
                {
                    for (var channel = 0; channel < channels; channel++)
                    {
                        var offset = x * bytesPerPixel + channel;
                        int center = original[offset];
                        var average = (original[offset - bytesPerPixel]
                                       + original[offset + bytesPerPixel]
                                       + previous[offset]
                                       + next[offset]) / 4;
                        current[offset] = (byte)Math.Clamp(center + (center - average), 0, 255);
                    }
                }

                Marshal.Copy(current, 0, IntPtr.Add(data.Scan0, y * stride), stride);
                (previous, current, next) = (original, next, previous);
            }
        }
        finally
        {
            _canvas.UnlockBits(data);
        }
    }

    private (double X, double Y)? MapPoint(Point location)
    {
        if (_desktop.Rotation != 0 || !_desktop.SourceRect.IsEmpty)
        {
            // The displayed image is rotated/cropped: local coordinates no longer map to the remote screen.
            return null;
        }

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
        if (_desktop.CompareMode)
        {
            if (e.Button == MouseButtons.Left)
            {
                _compareDragging = true;
                UpdateCompareSplit(e.Location);
            }

            return;
        }

        if (e.Button == MouseButtons.Middle && _desktopHost.AutoScroll)
        {
            // Middle-drag pans the view when it is larger than the window (100 % / zoomed).
            _panning = true;
            _panStart = e.Location;
            _panScroll = new Point(-_desktopHost.AutoScrollPosition.X, -_desktopHost.AutoScrollPosition.Y);
            _desktop.Cursor = Cursors.SizeAll;
            return;
        }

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
        if (_desktop.CompareMode)
        {
            _compareDragging = false;
            return;
        }

        if (_panning && e.Button == MouseButtons.Middle)
        {
            _panning = false;
            _desktop.Cursor = Cursors.Default;
            return;
        }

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
        if (_presence is not null && MapPoint(e.Location) is { } presencePoint)
        {
            OperatorPresence.Update(_presence, presencePoint.X, presencePoint.Y);
        }

        if (_desktop.CompareMode)
        {
            if (_compareDragging)
            {
                UpdateCompareSplit(e.Location);
            }

            return;
        }

        if (_panning)
        {
            _desktopHost.AutoScrollPosition = new Point(
                Math.Max(0, _panScroll.X - (e.X - _panStart.X)),
                Math.Max(0, _panScroll.Y - (e.Y - _panStart.Y)));
            return;
        }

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

        if (_desktop.CompareMode)
        {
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

        if (_desktop.CompareMode && e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            ToggleCompare();
            return;
        }

        // Push-to-talk only needs the microphone stream (view-only mode included):
        // it must be handled before the control check. The global hook normally
        // swallows this key first; this is the fallback when the hook is unavailable.
        if (_streaming && _desktopPtt.Checked && e.KeyCode == PttKey)
        {
            BeginPtt();
            e.SuppressKeyPress = true;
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
            EndPtt();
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
        if (_pttHeld)
        {
            // The PTT key is held: do not type it on the remote machine.
            e.Handled = true;
            return;
        }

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
        EndPtt();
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
                if (clipboard is not null && clipboard.Image.Length > 0)
                {
                    using var memory = new MemoryStream(Convert.FromBase64String(clipboard.Image));
                    using var image = Image.FromStream(memory);
                    Clipboard.SetImage(image);
                }
                else if (!string.IsNullOrEmpty(clipboard?.Text))
                {
                    ClipboardHelper.SetText(clipboard.Text);
                }
            }
            else
            {
                var text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                var image = "";
                if (Clipboard.ContainsImage())
                {
                    using var bitmap = Clipboard.GetImage();
                    if (bitmap is not null)
                    {
                        using var memory = new MemoryStream();
                        bitmap.Save(memory, System.Drawing.Imaging.ImageFormat.Png);
                        image = Convert.ToBase64String(memory.ToArray());
                    }
                }

                if (text.Length > 0 || image.Length > 0)
                {
                    await _connection.RequestAsync(Commands.ClipboardSet, new { text, image }, TimeSpan.FromSeconds(10));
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

    // ---------------------------------------------------------------- before/after

    /// <summary>Captures the current frame as the "before" reference for the A/B compare mode.</summary>
    private void TakeSnapshot()
    {
        if (_canvas is null)
        {
            _desktopStatus.Text = "Nothing to capture yet - start the stream first.";
            return;
        }

        _snapshot?.Dispose();
        _snapshot = new Bitmap(_canvas);
        _desktop.BeforeImage = _snapshot;
        _compareToggle.Enabled = true;
        _desktopStatus.Text = $"Snapshot taken at {DateTime.Now:HH:mm:ss} - A/B compare is available.";
        _desktop.Invalidate();
    }

    /// <summary>Toggles the split view: snapshot on the left, live picture on the right.</summary>
    private void ToggleCompare()
    {
        if (_snapshot is null)
        {
            return;
        }

        var active = !_desktop.CompareMode;
        _desktop.CompareMode = active;
        _desktop.BeforeImage = _snapshot;
        _compareDragging = false;
        _compareToggle.Text = active ? "A/B: on" : "A/B compare";
        _compareToggle.BackColor = active ? Theme.Accent : Theme.SurfaceAlt;
        _compareToggle.ForeColor = active ? Color.White : Theme.TextColor;
        _desktopStatus.Text = active
            ? "Before/after mode - drag the orange divider; no input is forwarded."
            : "Live view.";
        _desktop.Invalidate();
    }

    private void UpdateCompareSplit(Point location)
    {
        var rectangle = _desktop.ImageRectangle();
        if (rectangle.Width <= 0)
        {
            return;
        }

        _desktop.CompareSplit = Math.Clamp((location.X - rectangle.Left) / (float)rectangle.Width, 0.02f, 0.98f);
        _desktop.Invalidate();
    }

    // ---------------------------------------------------------------- chat

    /// <summary>Events sent by the agent: chat replies and chat closed.</summary>
    private void OnDesktopAgentEvent(Message message)
    {
        switch (message.Command)
        {
            case Commands.ScreenCursor:
                if (message.As<RemoteCursorDto>() is { } cursor)
                {
                    UpdateRemoteCursor(cursor);
                }

                break;

            case Commands.ChatReply:
                if (message.As<ChatLineDto>() is { } line)
                {
                    HandleChatLine(line);
                }

                break;

            case Commands.ChatClosed:
                if (_chatForm is { IsDisposed: false } closedForm)
                {
                    closedForm.TargetClosed();
                }

                break;
        }
    }

    /// <summary>
    /// Applies a cursor sample on the UI thread: decodes the icon when it changed and
    /// repaints the desktop view. Frames no longer contain the cursor.
    /// </summary>
    private void UpdateRemoteCursor(RemoteCursorDto cursor)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        BeginInvoke(() =>
        {
            if (IsDisposed)
            {
                return;
            }

            if (cursor.Shape is { Length: > 0 } shape && shape != _remoteCursorShapeData)
            {
                try
                {
                    using var stream = new MemoryStream(Convert.FromBase64String(shape));
                    using var decoded = Image.FromStream(stream);
                    _remoteCursorShape?.Dispose();
                    _remoteCursorShape = new Bitmap(decoded);
                    _remoteCursorShapeData = shape;
                }
                catch
                {
                    // Keep the previous icon when the shape cannot be decoded.
                }
            }

            _remoteCursor = cursor;
            _desktop.RemoteCursor = cursor;
            _desktop.RemoteCursorShape = _remoteCursorShape;
            _desktop.Invalidate();
        });
    }

    private void ResetRemoteCursor()
    {
        _remoteCursor = null;
        _remoteCursorShapeData = "";
        _remoteCursorShape?.Dispose();
        _remoteCursorShape = null;
        _desktop.RemoteCursor = null;
        _desktop.RemoteCursorShape = null;
    }

    private void HandleChatLine(ChatLineDto line)
    {
        if (_chatForm is { IsDisposed: false } form)
        {
            form.Append(line);
        }
        else
        {
            _chatBacklog.Add(line);
            _desktopStatus.Text = $"Chat reply from {line.From} - open Chat… to read it.";
        }
    }

    private void OpenChat()
    {
        if (_chatForm is { IsDisposed: false } existing)
        {
            existing.Activate();
            return;
        }

        _chatForm = new ChatForm(_connection.Hello?.Name ?? "target", SendChatLineAsync, () => _ = CloseChatAsync());
        _chatForm.Show(FindForm());
        foreach (var line in _chatBacklog)
        {
            _chatForm.Append(line);
        }

        _chatBacklog.Clear();
    }

    private async Task SendChatLineAsync(string text)
    {
        await RequestAsync(
            Commands.ChatMessage,
            new ChatLineDto(Environment.UserName, text, DateTime.Now.ToString("HH:mm:ss")),
            15);
    }

    private async Task CloseChatAsync()
    {
        try
        {
            await RequestAsync(Commands.ChatClose, null, 5);
        }
        catch
        {
            // The connection may be gone.
        }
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
        else if (microphone)
        {
            _desktopStatus.Text = "The target has no microphone (or it could not be opened) - check its privacy settings.";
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

    private void OnPresenceChanged()
    {
        if (!IsDisposed)
        {
            _desktop.Invalidate();
        }
    }

    private void CleanupDesktop()
    {
        _streaming = false;
        _connection.EventReceived -= OnDesktopAgentEvent;
        OperatorPresence.Changed -= OnPresenceChanged;
        if (_presence is not null)
        {
            OperatorPresence.Unregister(_presence);
            _presence = null;
        }
        _chatForm?.Dispose();
        _chatForm = null;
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
        _snapshot?.Dispose();
        _snapshot = null;
        ResetRemoteCursor();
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

