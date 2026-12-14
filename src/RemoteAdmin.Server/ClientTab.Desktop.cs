using NAudio.Wave;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

// Remote desktop: streams screen frames from the agent and forwards mouse/keyboard input.
public sealed partial class ClientTab
{
    private static readonly Dictionary<string, int[]> KeyCombos = new()
    {
        ["Ctrl+Shift+Esc (Task Manager)"] = new[] { 0x11, 0x10, 0x1B },
        ["Alt+F4"] = new[] { 0x12, 0x73 },
        ["Alt+Tab"] = new[] { 0x12, 0x09 },
        ["Alt+Shift+Tab"] = new[] { 0x12, 0x10, 0x09 },
        ["Ctrl+Esc (Start)"] = new[] { 0x11, 0x1B },
        ["Win+D (Show desktop)"] = new[] { 0x5B, 0x44 },
        ["Win+R (Run)"] = new[] { 0x5B, 0x52 }
    };

    private readonly DesktopView _desktop = new();
    private readonly Panel _desktopHost = new();
    private readonly Button _desktopStart = new();
    private readonly Button _desktopStop = new();
    private readonly Button _desktopPause = new();
    private readonly Button _desktopSave = new();
    private readonly Button _desktopSendKeys = new();
    private readonly Label _desktopStatus = new();
    private readonly ComboBox _desktopMonitor = new();
    private readonly ComboBox _desktopQuality = new();
    private readonly ComboBox _desktopWidth = new();
    private readonly ComboBox _desktopMode = new();
    private readonly ComboBox _keyCombo = new();
    private readonly Button _desktopControl = new();
    private readonly NumericUpDown _desktopFps = new();
    private readonly CheckBox _audioSystem = new();
    private readonly CheckBox _audioMicrophone = new();
    private readonly HashSet<Keys> _sentKeys = new();
    private WaveOutEvent? _systemPlayer;
    private WaveOutEvent? _microPlayer;
    private BufferedWaveProvider? _systemBuffer;
    private BufferedWaveProvider? _microBuffer;
    private bool _audioUpdating;
    private MonitorDto[] _monitors = Array.Empty<MonitorDto>();
    private Size _remoteScreen;
    private bool _streaming;
    private bool _paused;
    private bool _controlActive;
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

        _desktopControl.Text = "Take control";
        _desktopControl.Width = 105;
        _desktopControl.Enabled = false;
        _desktopControl.Click += (_, _) => ToggleControl();

        _keyCombo.DropDownStyle = ComboBoxStyle.DropDownList;
        _keyCombo.Width = 170;
        foreach (var combo in KeyCombos.Keys)
        {
            _keyCombo.Items.Add(combo);
        }

        _keyCombo.SelectedIndex = 0;

        _desktopSendKeys.Text = "Send keys";
        _desktopSendKeys.Width = 80;
        _desktopSendKeys.Click += SendKeyCombo;

        _desktopSave.Text = "Save screenshot";
        _desktopSave.Width = 110;
        _desktopSave.Enabled = false;
        _desktopSave.Click += SaveScreenshot;

        _desktopStatus.Text = "Not streaming";
        _desktopStatus.AutoSize = true;
        _desktopStatus.Padding = new Padding(8, 7, 0, 0);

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

        toolbar.Controls.AddRange(new Control[]
        {
            _desktopStart, _desktopStop, _desktopPause,
            new Label { Text = "Monitor", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopMonitor,
            new Label { Text = "Quality", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopQuality,
            new Label { Text = "FPS", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopFps,
            new Label { Text = "Width", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopWidth,
            new Label { Text = "View", AutoSize = true, Padding = new Padding(8, 7, 2, 0) }, _desktopMode,
            _desktopControl, _keyCombo, _desktopSendKeys, _desktopSave,
            _audioSystem, _audioMicrophone, _desktopStatus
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
        _desktop.KeyDown += DesktopKeyDown;
        _desktop.KeyUp += DesktopKeyUp;
        _desktop.KeyPress += DesktopKeyPress;
        _desktop.Leave += DesktopLeave;
        _desktopHost.Controls.Add(_desktop);

        page.Controls.Add(_desktopHost);
        page.Controls.Add(toolbar);
        page.Enter += (_, _) =>
        {
            if (_monitors.Length == 0 && !_connection.IsClosed)
            {
                _ = LoadMonitorsAsync();
            }
        };
        return page;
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
            _desktopMonitor.SelectedIndex = primary >= 0 ? primary + 1 : 0;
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
                fps = (int)_desktopFps.Value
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
        _desktopControl.Enabled = true;
        _desktopControl.Text = "Take control";
        _desktopControl.BackColor = Theme.SurfaceAlt;
        _desktopControl.ForeColor = Theme.TextColor;
        _audioSystem.Enabled = true;
        _audioMicrophone.Enabled = true;
        _desktopStatus.Text = $"Streaming {info.Width}×{info.Height} @ {_desktopFps.Value} fps - view only";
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
        _desktopControl.Enabled = false;
        _desktopControl.Text = "Take control";
        ReleaseHeldKeys();
        _desktopStatus.Text = "Not streaming";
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

    private void OnBinaryReceived(int channel, byte[] data)
    {
        if (channel == Commands.AudioSystemChannel)
        {
            _systemBuffer?.AddSamples(data, 0, data.Length);
            return;
        }

        if (channel == Commands.AudioMicrophoneChannel)
        {
            _microBuffer?.AddSamples(data, 0, data.Length);
            return;
        }

        if (channel != Commands.ScreenChannel || data.Length == 0)
        {
            return;
        }

        Image image;
        try
        {
            using var stream = new MemoryStream(data);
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

            var previous = _desktop.Image;
            _desktop.Image = image;
            previous?.Dispose();

            if (_desktopMode.SelectedIndex == 1 && _desktop.Size != image.Size)
            {
                _desktop.Size = image.Size;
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
        _desktop.Focus();
        if (!_streaming || !_controlActive)
        {
            return;
        }

        var point = MapPoint(e.Location);
        if (point is null)
        {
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
        if (!_streaming || !_controlActive)
        {
            return;
        }

        var point = MapPoint(e.Location);
        if (point is null)
        {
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
        if (!_streaming || !_controlActive)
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
        if (!_streaming || !_controlActive)
        {
            return;
        }

        SendInput(Commands.InputMouse, new { action = "wheel", x = 0.0, y = 0.0, button = "", delta = e.Delta });
    }

    private void DesktopKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_streaming || !_controlActive)
        {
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

    private void DesktopLeave(object? sender, EventArgs e) => ReleaseHeldKeys();

    private async void SendKeyCombo(object? sender, EventArgs e)
    {
        if (!_streaming
            || _keyCombo.SelectedItem is not string combo
            || !KeyCombos.TryGetValue(combo, out var keys))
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

            var response = await RequestAsync(Commands.AudioStart, new { system, microphone });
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

        var waveFormat = new WaveFormat(format.SampleRate, format.BitsPerSample, format.Channels);
        if (system && format.System)
        {
            _systemBuffer = CreateAudioBuffer(waveFormat);
            _systemPlayer = CreateAudioPlayer(_systemBuffer);
        }

        if (microphone && format.Microphone)
        {
            _microBuffer = CreateAudioBuffer(waveFormat);
            _microPlayer = CreateAudioPlayer(_microBuffer);
        }
    }

    private static BufferedWaveProvider CreateAudioBuffer(WaveFormat waveFormat) => new(waveFormat)
    {
        DiscardOnBufferOverflow = true,
        BufferDuration = TimeSpan.FromSeconds(1)
    };

    private static WaveOutEvent CreateAudioPlayer(BufferedWaveProvider buffer)
    {
        var player = new WaveOutEvent { DesiredLatency = 200 };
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

        if (_microPlayer is not null)
        {
            _microPlayer.Stop();
            _microPlayer.Dispose();
            _microPlayer = null;
        }

        _microBuffer = null;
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
        _desktop.Image?.Dispose();
        _desktop.Image = null;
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
