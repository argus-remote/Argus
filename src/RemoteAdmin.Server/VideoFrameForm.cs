namespace RemoteAdmin.Server;

/// <summary>
/// Frame-by-frame viewer for MJPEG AVI files (including the sessions recorded by Argus):
/// reads the index, shows one JPEG frame at a time and lets the operator step through it.
/// </summary>
internal sealed class VideoFrameForm : Form
{
    private readonly string _path;
    private readonly List<(long Offset, int Size)> _frames = new();
    private readonly PictureBox _view = new();
    private readonly TrackBar _slider = new();
    private readonly Label _status = new();
    private long _moviDataStart;
    private int _index;
    private bool _updatingSlider;

    public VideoFrameForm(string title, string path)
    {
        _path = path;
        Text = $"Video frames - {title}";
        Size = new Size(960, 680);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        _view.Dock = DockStyle.Fill;
        _view.SizeMode = PictureBoxSizeMode.Zoom;
        _view.BackColor = Color.Black;

        _slider.Dock = DockStyle.Bottom;
        _slider.Height = 30;
        _slider.TickStyle = TickStyle.None;
        _slider.Scroll += (_, _) =>
        {
            if (!_updatingSlider)
            {
                ShowFrame(_slider.Value);
            }
        };

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36 };
        var first = new Button { Text = "⏮ First", Width = 70 };
        first.Click += (_, _) => ShowFrame(0);
        var previous = new Button { Text = "◀ Prev", Width = 70 };
        previous.Click += (_, _) => ShowFrame(_index - 1);
        var next = new Button { Text = "Next ▶", Width = 70 };
        next.Click += (_, _) => ShowFrame(_index + 1);
        var last = new Button { Text = "Last ⏭", Width = 70 };
        last.Click += (_, _) => ShowFrame(_frames.Count - 1);
        var save = new Button { Text = "Save frame…", Width = 100 };
        save.Click += (_, _) => SaveFrame();
        _status.AutoSize = true;
        _status.Padding = new Padding(8, 8, 0, 0);
        toolbar.Controls.AddRange(new Control[] { first, previous, next, last, save, _status });

        Controls.Add(_view);
        Controls.Add(_slider);
        Controls.Add(toolbar);

        try
        {
            LoadFrameIndex();
        }
        catch (Exception exception)
        {
            _status.Text = exception.Message;
        }

        if (_frames.Count > 0)
        {
            _slider.Maximum = _frames.Count - 1;
            ShowFrame(0);
        }
        else
        {
            _status.Text = "No MJPEG video frames found in this file.";
        }

        Theme.Apply(this);
    }

    private static int FourCc(string value) =>
        value[0] | (value[1] << 8) | (value[2] << 16) | (value[3] << 24);

    /// <summary>Walks the RIFF chunks: locates the movi data and reads the idx1 index when present.</summary>
    private void LoadFrameIndex()
    {
        using var stream = File.OpenRead(_path);
        using var reader = new BinaryReader(stream);
        if (stream.Length < 12 || reader.ReadInt32() != FourCc("RIFF"))
        {
            throw new InvalidDataException("Not a RIFF file.");
        }

        reader.ReadUInt32();
        if (reader.ReadInt32() != FourCc("AVI "))
        {
            throw new InvalidDataException("Not an AVI file.");
        }

        long moviListEnd = -1;
        while (stream.Position + 8 <= stream.Length)
        {
            var id = reader.ReadInt32();
            var size = reader.ReadUInt32();
            if (id == FourCc("LIST"))
            {
                var type = reader.ReadInt32();
                if (type == FourCc("movi"))
                {
                    _moviDataStart = stream.Position;
                    moviListEnd = stream.Position + size - 4;
                }

                stream.Position += size - 4;
            }
            else if (id == FourCc("idx1"))
            {
                var end = stream.Position + size;
                while (stream.Position + 16 <= end)
                {
                    var chunkId = reader.ReadInt32();
                    reader.ReadUInt32(); // flags
                    var offset = reader.ReadUInt32();
                    var chunkSize = reader.ReadUInt32();
                    if (chunkId == FourCc("00dc"))
                    {
                        _frames.Add((offset, (int)chunkSize));
                    }
                }
            }
            else
            {
                stream.Position += size + (size & 1);
            }
        }

        if (_frames.Count == 0 && _moviDataStart > 0 && moviListEnd > _moviDataStart)
        {
            // No index: scan the movi chunks sequentially.
            stream.Position = _moviDataStart;
            while (stream.Position + 8 <= moviListEnd)
            {
                var offset = stream.Position - _moviDataStart;
                var id = reader.ReadInt32();
                var size = reader.ReadUInt32();
                stream.Position += size + (size & 1);
                if (id == FourCc("00dc") && size > 0)
                {
                    _frames.Add((offset, (int)size));
                }
            }
        }
    }

    private void ShowFrame(int index)
    {
        if (index < 0 || index >= _frames.Count)
        {
            return;
        }

        _index = index;
        var (offset, size) = _frames[index];
        var bytes = ReadFrame(offset, size);
        if (bytes is null)
        {
            _status.Text = $"Frame {index + 1}: unreadable.";
            return;
        }

        try
        {
            using var memory = new MemoryStream(bytes);
            var image = Image.FromStream(memory);
            var previous = _view.Image;
            _view.Image = image;
            previous?.Dispose();
        }
        catch
        {
            _status.Text = $"Frame {index + 1}: not a decodable image.";
            return;
        }

        _updatingSlider = true;
        try
        {
            _slider.Value = index;
        }
        finally
        {
            _updatingSlider = false;
        }

        _status.Text = $"Frame {index + 1} / {_frames.Count} ({size / 1024} KB)";
    }

    /// <summary>Reads one frame; tries both common meanings of the index offsets.</summary>
    private byte[]? ReadFrame(long offset, int size)
    {
        using var stream = File.OpenRead(_path);
        foreach (var start in new[] { _moviDataStart + offset, _moviDataStart - 4 + offset })
        {
            if (start < 0 || start + 8 + size > stream.Length)
            {
                continue;
            }

            stream.Position = start;
            var header = new byte[8];
            stream.ReadExactly(header);
            if (BitConverter.ToInt32(header, 0) != FourCc("00dc"))
            {
                continue;
            }

            var bytes = new byte[size];
            stream.ReadExactly(bytes);
            return bytes;
        }

        return null;
    }

    private void SaveFrame()
    {
        if (_frames.Count == 0)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "JPEG image|*.jpg",
            FileName = $"frame-{_index + 1:00000}.jpg"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var (offset, size) = _frames[_index];
        if (ReadFrame(offset, size) is { } bytes)
        {
            File.WriteAllBytes(dialog.FileName, bytes);
            _status.Text = $"Saved {Path.GetFileName(dialog.FileName)}";
        }
    }
}
