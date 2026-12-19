using System.Text;

namespace RemoteAdmin.Server;

/// <summary>
/// Line-by-line diff with a visual merge: every block of changed lines is a hunk that can
/// be taken from the left or the right file, and the merged result is rebuilt live.
/// </summary>
internal sealed class DiffForm : Form
{
    private enum OpKind
    {
        Equal,
        Left,
        Right
    }

    private sealed record Op(OpKind Kind, string Text);

    private readonly string _leftName;
    private readonly string _rightName;
    private readonly List<Op> _ops = new();
    private readonly List<(int Start, int End)> _hunks = new();
    private readonly List<bool> _takeRightFlags = new();
    private int _hunkIndex;

    private readonly RichTextBox _diff = new();
    private readonly RichTextBox _merged = new();
    private readonly Label _status = new();
    private readonly Button _takeLeft = new();
    private readonly Button _takeRight = new();
    private readonly Button _previous = new();
    private readonly Button _next = new();
    private readonly Button _save = new();

    public DiffForm(string title, string leftName, string rightName, string[] left, string[] right)
    {
        _leftName = leftName;
        _rightName = rightName;
        Text = title;
        Size = new Size(1100, 760);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        ShowInTaskbar = false;

        ComputeOps(left, right);
        for (var index = 0; index < _ops.Count; index++)
        {
            var op = _ops[index];
            if (op.Kind == OpKind.Equal)
            {
                if (_hunks.Count > 0 && _hunks[^1].End == -1)
                {
                    _hunks[^1] = (_hunks[^1].Start, index - 1);
                }

                continue;
            }

            if (_hunks.Count == 0 || _hunks[^1].End != -1)
            {
                _hunks.Add((index, -1));
            }
        }

        if (_hunks.Count > 0 && _hunks[^1].End == -1)
        {
            _hunks[^1] = (_hunks[^1].Start, _ops.Count - 1);
        }

        _takeRightFlags.AddRange(Enumerable.Repeat(true, _hunks.Count));

        var header = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            Padding = new Padding(8, 4, 0, 0),
            Text = $"{_leftName}  ↔  {_rightName}   (- only left, + only right)"
        };

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = false };
        _previous.Text = "◀ Previous";
        _previous.Width = 90;
        _previous.Click += (_, _) => MoveHunk(-1);
        _next.Text = "Next ▶";
        _next.Width = 80;
        _next.Click += (_, _) => MoveHunk(1);
        _takeLeft.Text = "Take left ◀";
        _takeLeft.Width = 100;
        _takeLeft.Click += (_, _) => Take(false);
        _takeRight.Text = "▶ Take right";
        _takeRight.Width = 100;
        _takeRight.Click += (_, _) => Take(true);
        _save.Text = "Save merged…";
        _save.Width = 110;
        _save.Click += (_, _) => SaveMerged();
        _status.AutoSize = true;
        _status.Padding = new Padding(8, 8, 0, 0);
        toolbar.Controls.AddRange(new Control[] { _previous, _next, _takeLeft, _takeRight, _save, _status });

        _diff.Dock = DockStyle.Fill;
        _diff.ReadOnly = true;
        _diff.Font = new Font("Consolas", 9.5f);
        _diff.WordWrap = false;
        _diff.BackColor = Color.Black;
        _diff.ForeColor = Color.Gainsboro;

        _merged.Dock = DockStyle.Fill;
        _merged.ReadOnly = true;
        _merged.Font = new Font("Consolas", 9.5f);
        _merged.WordWrap = false;
        _merged.BackColor = Color.FromArgb(20, 20, 24);
        _merged.ForeColor = Color.Gainsboro;

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterDistance = 430
        };
        split.Panel1.Controls.Add(_diff);
        split.Panel2.Controls.Add(_merged);
        var mergedHeader = new Label
        {
            Dock = DockStyle.Top,
            Height = 22,
            Padding = new Padding(8, 3, 0, 0),
            Text = "Merged result"
        };
        split.Panel2.Controls.Add(mergedHeader);

        Controls.Add(split);
        Controls.Add(toolbar);
        Controls.Add(header);
        Theme.Apply(this);

        RenderDiff();
        RenderMerged();
        ShowHunk(0);
    }

    private void ComputeOps(string[] left, string[] right)
    {
        var table = new int[left.Length + 1, right.Length + 1];
        for (var i = left.Length - 1; i >= 0; i--)
        {
            for (var j = right.Length - 1; j >= 0; j--)
            {
                table[i, j] = left[i] == right[j]
                    ? table[i + 1, j + 1] + 1
                    : Math.Max(table[i + 1, j], table[i, j + 1]);
            }
        }

        int x = 0, y = 0;
        while (x < left.Length && y < right.Length)
        {
            if (left[x] == right[y])
            {
                _ops.Add(new Op(OpKind.Equal, left[x]));
                x++;
                y++;
            }
            else if (table[x + 1, y] >= table[x, y + 1])
            {
                _ops.Add(new Op(OpKind.Left, left[x]));
                x++;
            }
            else
            {
                _ops.Add(new Op(OpKind.Right, right[y]));
                y++;
            }
        }

        while (x < left.Length)
        {
            _ops.Add(new Op(OpKind.Left, left[x++]));
        }

        while (y < right.Length)
        {
            _ops.Add(new Op(OpKind.Right, right[y++]));
        }
    }

    private void RenderDiff()
    {
        _diff.Clear();
        foreach (var op in _ops)
        {
            var (prefix, color) = op.Kind switch
            {
                OpKind.Left => ("- ", Color.IndianRed),
                OpKind.Right => ("+ ", Color.LightGreen),
                _ => ("  ", Color.Gainsboro)
            };
            _diff.SelectionStart = _diff.TextLength;
            _diff.SelectionLength = 0;
            _diff.SelectionColor = color;
            _diff.AppendText(prefix + op.Text + Environment.NewLine);
        }
    }

    private void RenderMerged()
    {
        var builder = new StringBuilder();
        var hunk = 0;
        for (var index = 0; index < _ops.Count; index++)
        {
            if (_ops[index].Kind == OpKind.Equal)
            {
                builder.AppendLine(_ops[index].Text);
                continue;
            }

            // One hunk: keep the lines of the chosen side, in their original order.
            var (start, end) = _hunks[hunk];
            var right = _takeRightFlags[hunk];
            for (var i = start; i <= end; i++)
            {
                if (_ops[i].Kind != OpKind.Equal && (_ops[i].Kind == OpKind.Right) == right)
                {
                    builder.AppendLine(_ops[i].Text);
                }
            }

            hunk++;
            index = end;
        }

        _merged.Text = builder.ToString();
    }

    private void MoveHunk(int delta)
    {
        if (_hunks.Count == 0)
        {
            return;
        }

        _hunkIndex = (_hunkIndex + delta + _hunks.Count) % _hunks.Count;
        ShowHunk(_hunkIndex);
    }

    private void Take(bool right)
    {
        if (_hunkIndex < 0 || _hunkIndex >= _hunks.Count)
        {
            return;
        }

        _takeRightFlags[_hunkIndex] = right;
        RenderMerged();
        if (_hunkIndex < _hunks.Count - 1)
        {
            MoveHunk(1);
        }
        else
        {
            ShowHunk(_hunkIndex);
        }
    }

    /// <summary>Highlights the current hunk in the diff view and updates the counter.</summary>
    private void ShowHunk(int index)
    {
        _hunkIndex = index;
        if (_hunks.Count == 0)
        {
            _status.Text = "Files are identical.";
            return;
        }

        var (start, end) = _hunks[index];
        var offset = 0;
        for (var i = 0; i < start; i++)
        {
            offset += 2 + _ops[i].Text.Length + Environment.NewLine.Length;
        }

        var length = 0;
        for (var i = start; i <= end; i++)
        {
            length += 2 + _ops[i].Text.Length + Environment.NewLine.Length;
        }

        _diff.Select(offset, length);
        _diff.ScrollToCaret();
        _status.Text = $"Hunk {index + 1}/{_hunks.Count} - taking {(_takeRightFlags[index] ? _rightName : _leftName)}";
    }

    private void SaveMerged()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "All files (*.*)|*.*",
            FileName = $"merged-{_leftName}"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        File.WriteAllText(dialog.FileName, _merged.Text);
        _status.Text = $"Merged file saved: {Path.GetFileName(dialog.FileName)}";
    }
}
