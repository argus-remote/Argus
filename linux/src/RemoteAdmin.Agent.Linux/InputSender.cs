using System.Runtime.InteropServices;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Client;

/// <summary>Injects mouse, keyboard and touch input through xdotool (X11), ydotool/wtype (Wayland) or the Windows SendInput API (dev builds).</summary>
internal static class InputSender
{
    private static bool UseWayland => Platform.IsWayland && Platform.HasTool("ydotool");

    private static bool UseWindowsInput => OperatingSystem.IsWindows();

    // ---------------------------------------------------------------- Windows input (dev builds)

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseEventMove = 0x0001;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventRightDown = 0x0008;
    private const uint MouseEventRightUp = 0x0010;
    private const uint MouseEventMiddleDown = 0x0020;
    private const uint MouseEventMiddleUp = 0x0040;
    private const uint MouseEventWheel = 0x0800;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventUnicode = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    private static Input MouseInputOf(uint flags, int dx = 0, int dy = 0, uint data = 0) => new()
    {
        Type = InputMouse,
        Data = new InputUnion { Mouse = new MouseInput { Dx = dx, Dy = dy, MouseData = data, Flags = flags } }
    };

    private static Input KeyInputOf(ushort code, uint flags) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion { Keyboard = new KeyboardInput { VirtualKey = code, Scan = 0, Flags = flags } }
    };

    /// <summary>Unicode character injection: wVk must be 0 and the character goes into wScan.</summary>
    private static Input UnicodeInputOf(char character, bool up) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                VirtualKey = 0,
                Scan = character,
                Flags = KeyEventUnicode | (up ? KeyEventKeyUp : 0)
            }
        }
    };

    private static void Send(params Input[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());


    public static CursorDto Cursor()
    {
        if (UseWindowsInput)
        {
            return GetCursorPos(out var point) ? new CursorDto(point.X, point.Y) : new CursorDto(0, 0);
        }

        try
        {
            if (!UseWayland && Platform.HasTool("xdotool"))
            {
                var (_, output) = Platform.Exec("xdotool", new[] { "getmouselocation", "--shell" }, timeoutMs: 5000);
                var x = 0;
                var y = 0;
                foreach (var line in output.Split('\n'))
                {
                    if (line.StartsWith("X=", StringComparison.Ordinal))
                    {
                        int.TryParse(line[2..], out x);
                    }
                    else if (line.StartsWith("Y=", StringComparison.Ordinal))
                    {
                        int.TryParse(line[2..], out y);
                    }
                }

                return new CursorDto(x, y);
            }
        }
        catch
        {
            // No pointer available (headless server).
        }

        return new CursorDto(0, 0);
    }

    public static void MoveMouse(double x, double y, MonitorDto? monitor)
    {
        var targetX = (int)Math.Round(x) + (monitor?.X ?? 0);
        var targetY = (int)Math.Round(y) + (monitor?.Y ?? 0);
        if (UseWindowsInput)
        {
            SetCursorPos(targetX, targetY);
            return;
        }

        if (UseWayland)
        {
            Platform.Exec("ydotool", new[] { "mousemove", "--absolute", "-x", targetX.ToString(), "-y", targetY.ToString() }, timeoutMs: 5000);
        }
        else if (Platform.HasTool("xdotool"))
        {
            Platform.Exec("xdotool", new[] { "mousemove", targetX.ToString(), targetY.ToString() }, timeoutMs: 5000);
        }
    }

    public static void MouseButton(string button, bool down)
    {
        var code = button.ToLowerInvariant() switch
        {
            "right" => 3,
            "middle" => 2,
            _ => 1
        };

        if (UseWindowsInput)
        {
            var flags = (code, down) switch
            {
                (1, true) => MouseEventLeftDown,
                (1, false) => MouseEventLeftUp,
                (3, true) => MouseEventRightDown,
                (3, false) => MouseEventRightUp,
                (2, true) => MouseEventMiddleDown,
                _ => MouseEventMiddleUp
            };
            Send(MouseInputOf(flags));
            return;
        }

        if (UseWayland)
        {
            var ydotoolCode = (down ? 0x40 : 0x80) | code;
            Platform.Exec("ydotool", new[] { "click", ydotoolCode.ToString("X") }, timeoutMs: 5000);
        }
        else if (Platform.HasTool("xdotool"))
        {
            Platform.Exec("xdotool", new[] { down ? "mousedown" : "mouseup", code.ToString() }, timeoutMs: 5000);
        }
    }

    public static void Wheel(int delta)
    {
        if (delta == 0)
        {
            return;
        }

        // Up = button 4, down = button 5; one notch per 120 units (Windows wheel delta).
        var button = delta > 0 ? 4 : 5;
        var notches = Math.Clamp(Math.Abs(delta) / 120, 1, 10);
        if (UseWindowsInput)
        {
            Send(MouseInputOf(MouseEventWheel, data: (uint)delta));
            return;
        }

        if (UseWayland)
        {
            for (var i = 0; i < notches; i++)
            {
                Platform.Exec("ydotool", new[] { "click", (delta > 0 ? "0x40" : "0x41") }, timeoutMs: 5000);
            }
        }
        else if (Platform.HasTool("xdotool"))
        {
            Platform.Exec("xdotool", new[] { "click", "--repeat", notches.ToString(), button.ToString() }, timeoutMs: 5000);
        }
    }

    public static void Touch(int x, int y, string action)
    {
        // Map the touch gesture on the Windows-style actions onto a click.
        if (action is "down" or "move")
        {
            MoveMouse(x, y, null);
        }
        else if (action is "up")
        {
            MouseButton("left", true);
            MouseButton("left", false);
        }
    }

    public static void Key(int vk, bool down)
    {
        if (UseWindowsInput)
        {
            Send(KeyInputOf((ushort)vk, down ? 0 : KeyEventKeyUp));
            return;
        }

        var name = KeyName(vk);
        if (name is null)
        {
            return;
        }

        if (UseWayland)
        {
            var code = EvdevCode(vk);
            if (code > 0)
            {
                Platform.Exec("ydotool", new[] { "key", $"{code}:{(down ? 1 : 0)}" }, timeoutMs: 5000);
            }
        }
        else if (Platform.HasTool("xdotool"))
        {
            Platform.Exec("xdotool", new[] { down ? "keydown" : "keyup", name }, timeoutMs: 5000);
        }
    }

    public static void Text(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (UseWindowsInput)
        {
            // Unicode injection: works for any layout and any character.
            var inputs = new List<Input>(text.Length * 2);
            foreach (var character in text)
            {
                inputs.Add(UnicodeInputOf(character, false));
                inputs.Add(UnicodeInputOf(character, true));
            }

            Send(inputs.ToArray());
            return;
        }

        if (UseWayland && Platform.HasTool("wtype"))
        {
            Platform.Exec("wtype", new[] { "--", text }, timeoutMs: 15000);
        }
        else if (Platform.HasTool("xdotool"))
        {
            Platform.Exec("xdotool", new[] { "type", "--delay", "8", "--", text }, timeoutMs: 30000);
        }
    }

    /// <summary>Windows virtual key code → xdotool keysym name.</summary>
    private static string? KeyName(int vk)
    {
        if (vk is >= 0x41 and <= 0x5A)
        {
            return ((char)('a' + (vk - 0x41))).ToString();
        }

        if (vk is >= 0x30 and <= 0x39)
        {
            return ((char)vk).ToString();
        }

        return vk switch
        {
            0x08 => "BackSpace",
            0x09 => "Tab",
            0x0D => "Return",
            0x1B => "Escape",
            0x20 => "space",
            0x10 => "shift",
            0x11 => "ctrl",
            0x12 => "alt",
            0x14 => "Caps_Lock",
            0x21 => "Prior",
            0x22 => "Next",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2D => "Insert",
            0x2E => "Delete",
            0x5B => "super",
            0x5C => "super",
            0x2C => "Print",
            0xBA => "semicolon",
            0xBB => "equal",
            0xBC => "comma",
            0xBD => "minus",
            0xBE => "period",
            0xBF => "slash",
            0xC0 => "grave",
            0xDB => "bracketleft",
            0xDC => "backslash",
            0xDD => "bracketright",
            0xDE => "apostrophe",
            >= 0x70 and <= 0x7B => "F" + (vk - 0x6F),
            _ => null
        };
    }

    /// <summary>Windows virtual key code → Linux evdev key code (for ydotool).</summary>
    private static int EvdevCode(int vk)
    {
        if (vk is >= 0x41 and <= 0x5A)
        {
            return 30 + (vk - 0x41); // KEY_A = 30 on qwerty
        }

        if (vk is >= 0x30 and <= 0x39)
        {
            return vk == 0x30 ? 11 : 2 + (vk - 0x31);
        }

        return vk switch
        {
            0x1B => 1,
            0x08 => 14,
            0x09 => 15,
            0x0D => 28,
            0x11 => 29,
            0x10 => 42,
            0x12 => 56,
            0x20 => 57,
            0x25 => 105,
            0x26 => 103,
            0x27 => 106,
            0x28 => 108,
            0x23 => 107,
            0x24 => 102,
            0x2E => 111,
            _ => 0
        };
    }
}
