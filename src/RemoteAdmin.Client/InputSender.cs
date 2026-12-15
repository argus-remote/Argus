using System.Runtime.InteropServices;

namespace RemoteAdmin.Client;

/// <summary>Injects mouse and keyboard events into the interactive desktop.</summary>
internal static class InputSender
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private const uint MouseMove = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint MouseMiddleDown = 0x0020;
    private const uint MouseMiddleUp = 0x0040;
    private const uint MouseWheel = 0x0800;
    private const uint MouseAbsolute = 0x8000;
    private const uint MouseVirtualDesk = 0x4000;

    private const uint KeyUp = 0x0002;
    private const uint KeyUnicode = 0x0004;
    private const uint KeyExtended = 0x0001;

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
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    public static void MoveMouse(double x, double y, Rectangle monitor, Rectangle virtualScreen)
    {
        var absoluteX = (monitor.X + Math.Clamp(x, 0, 1) * monitor.Width - virtualScreen.X) / virtualScreen.Width;
        var absoluteY = (monitor.Y + Math.Clamp(y, 0, 1) * monitor.Height - virtualScreen.Y) / virtualScreen.Height;

        var input = new Input
        {
            Type = InputMouse,
            Data = new InputUnion
            {
                Mouse = new MouseInput
                {
                    Dx = (int)Math.Round(Math.Clamp(absoluteX, 0, 1) * 65535),
                    Dy = (int)Math.Round(Math.Clamp(absoluteY, 0, 1) * 65535),
                    Flags = MouseMove | MouseAbsolute | MouseVirtualDesk
                }
            }
        };

        SendInput(1, new[] { input }, Marshal.SizeOf<Input>());
    }

    public static void MouseButton(string button, bool down)
    {
        var flag = (button, down) switch
        {
            ("left", true) => MouseLeftDown,
            ("left", false) => MouseLeftUp,
            ("right", true) => MouseRightDown,
            ("right", false) => MouseRightUp,
            ("middle", true) => MouseMiddleDown,
            ("middle", false) => MouseMiddleUp,
            _ => 0u
        };

        if (flag == 0)
        {
            return;
        }

        var input = new Input
        {
            Type = InputMouse,
            Data = new InputUnion { Mouse = new MouseInput { Flags = flag } }
        };

        SendInput(1, new[] { input }, Marshal.SizeOf<Input>());
    }

    public static void Wheel(int delta)
    {
        var input = new Input
        {
            Type = InputMouse,
            Data = new InputUnion { Mouse = new MouseInput { MouseData = (uint)delta, Flags = MouseWheel } }
        };

        SendInput(1, new[] { input }, Marshal.SizeOf<Input>());
    }

    public static void Key(int virtualKey, bool down)
    {
        var flags = down ? 0u : KeyUp;
        if (IsExtended(virtualKey))
        {
            flags |= KeyExtended;
        }

        var input = new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = (ushort)virtualKey,
                    ScanCode = (ushort)MapVirtualKey((uint)virtualKey, 0),
                    Flags = flags
                }
            }
        };

        SendInput(1, new[] { input }, Marshal.SizeOf<Input>());
    }

    public static void Text(string text)
    {
        foreach (var character in text)
        {
            var down = new Input
            {
                Type = InputKeyboard,
                Data = new InputUnion
                {
                    Keyboard = new KeyboardInput { ScanCode = character, Flags = KeyUnicode }
                }
            };

            var up = new Input
            {
                Type = InputKeyboard,
                Data = new InputUnion
                {
                    Keyboard = new KeyboardInput { ScanCode = character, Flags = KeyUnicode | KeyUp }
                }
            };

            SendInput(2, new[] { down, up }, Marshal.SizeOf<Input>());
        }
    }

    private static bool IsExtended(int virtualKey) => virtualKey is
        0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or // page/home/end/arrows
        0x2C or 0x2D or 0x2E or // print screen / insert / delete
        0x5B or 0x5C or // windows keys
        0x6F or // numpad divide
        0x90 or 0x91 or // num lock / scroll lock
        0xA3 or 0xA5;   // right control / right alt

    // ---------------------------------------------------------------- touch

    private const uint PointerFlagInRange = 0x00000002;
    private const uint PointerFlagInContact = 0x00000004;
    private const uint PointerFlagFirstButton = 0x00000010;
    private const uint PointerFlagDown = 0x00010000;
    private const uint PointerFlagUpdate = 0x00020000;
    private const uint PointerFlagUp = 0x00040000;
    private const uint TouchMaskContactArea = 0x00000001;
    private const int PointerTypeTouch = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerInfo
    {
        public int PointerType;
        public uint PointerId;
        public uint FrameId;
        public uint PointerFlags;
        public IntPtr SourceDevice;
        public IntPtr TargetWindow;
        public Point PixelLocation;
        public Point HimetricLocation;
        public Point PixelLocationRaw;
        public Point HimetricLocationRaw;
        public uint Time;
        public uint HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public int ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerTouchInfo
    {
        public PointerInfo PointerInfo;
        public uint TouchFlags;
        public uint TouchMask;
        public Rectangle Contact;
        public Rectangle ContactRaw;
        public uint Orientation;
        public uint Pressure;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool InitializeTouchInjection(uint maxCount, uint mode);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool InjectTouchInput(uint count, PointerTouchInfo[] contacts);

    private static readonly object TouchLock = new();
    private static bool _touchInitialized;

    /// <summary>Injects a touch contact (down, move or up) at the given screen pixels.</summary>
    public static void Touch(int x, int y, string action)
    {
        lock (TouchLock)
        {
            if (!_touchInitialized)
            {
                _touchInitialized = InitializeTouchInjection(10, 1); // TOUCH_FEEDBACK_DEFAULT
                if (!_touchInitialized)
                {
                    throw new InvalidOperationException("Touch injection is not available on this machine.");
                }
            }

            var info = new PointerTouchInfo
            {
                PointerInfo = new PointerInfo
                {
                    PointerType = PointerTypeTouch,
                    PointerId = 1,
                    PixelLocation = new Point(x, y),
                    PixelLocationRaw = new Point(x, y),
                    HimetricLocation = new Point(x, y),
                    HimetricLocationRaw = new Point(x, y),
                    PointerFlags = action switch
                    {
                        "down" => PointerFlagDown | PointerFlagInRange | PointerFlagInContact | PointerFlagFirstButton,
                        "up" => PointerFlagUp | PointerFlagInRange,
                        _ => PointerFlagUpdate | PointerFlagInRange | PointerFlagInContact | PointerFlagFirstButton
                    }
                },
                TouchMask = TouchMaskContactArea,
                Contact = new Rectangle(x - 2, y - 2, 4, 4),
                ContactRaw = new Rectangle(x - 2, y - 2, 4, 4)
            };

            if (!InjectTouchInput(1, new[] { info }))
            {
                throw new InvalidOperationException("Touch injection failed: " + Marshal.GetLastWin32Error());
            }
        }
    }
}
