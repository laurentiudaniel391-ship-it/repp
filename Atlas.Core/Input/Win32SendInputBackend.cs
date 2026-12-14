using System.Runtime.InteropServices;
using System.Text;
using Atlas.Core.Settings;

namespace Atlas.Core.Input;

/// <summary>
/// Live input delivery via user32 SendInput, with hard safety gates:
///  1. <see cref="AppSettings.LiveInputEnabled"/> must be true (default false).
///  2. <see cref="AppSettings.InputTargetWindowTitle"/> must be configured.
///  3. Before every batch, the foreground window title must contain the
///     configured target (fail-closed otherwise).
///  4. Holding Escape aborts delivery immediately.
/// Events go to whichever window is foreground — by design there is no
/// per-window injection; callers must focus the intended target first.
/// </summary>
public sealed class Win32SendInputBackend : IInputBackend
{
    private readonly AppSettings _settings;

    public Win32SendInputBackend(AppSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        if (!_settings.LiveInputEnabled)
            throw new InvalidOperationException("Live input is disabled (LiveInputEnabled=false). Refusing to construct SendInput backend.");
        if (string.IsNullOrWhiteSpace(_settings.InputTargetWindowTitle))
            throw new InvalidOperationException("InputTargetWindowTitle is not configured. Refusing to construct SendInput backend.");
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Win32 SendInput backend requires Windows.");
    }

    /// <summary>Number of batches actually delivered (diagnostics/tests).</summary>
    public int BatchesSent { get; private set; }

    public void Send(IReadOnlyList<InputEvent> events)
    {
        if (events.Count == 0)
            return;

        EnsureForegroundIsTarget();
        EnsureNotAborted();

        int startIdx = 0;
        if (events[0].Kind == InputEventKind.MouseMoveAbsolute && events.Count > 1)
        {
            SendRaw(events, 0, 1);
            startIdx = 1;
            Thread.Sleep(14);
            EnsureForegroundIsTarget();
            EnsureNotAborted();
        }

        int splitIdx = FindPressReleaseSplit(events, startIdx);
        if (splitIdx > startIdx && splitIdx < events.Count)
        {
            SendRaw(events, startIdx, splitIdx - startIdx);
            try
            {
                Thread.Sleep(14);
                EnsureForegroundIsTarget();
                EnsureNotAborted();
            }
            finally
            {
                // Always release pressed mouse/modifier keys even if focus shifts or Esc aborts.
                SendRaw(events, splitIdx, events.Count - splitIdx);
            }
        }
        else if (startIdx < events.Count)
        {
            SendRaw(events, startIdx, events.Count - startIdx);
        }

        BatchesSent++;
    }

    private static int FindPressReleaseSplit(IReadOnlyList<InputEvent> events, int startIdx)
    {
        for (int i = startIdx; i < events.Count - 1; i++)
        {
            if (events[i].Kind is InputEventKind.MouseLeftDown or InputEventKind.MouseRightDown or InputEventKind.KeyDown &&
                events[i + 1].Kind is InputEventKind.MouseLeftUp or InputEventKind.MouseRightUp or InputEventKind.KeyUp)
            {
                return i + 1;
            }
        }
        return -1;
    }

    private static void SendRaw(IReadOnlyList<InputEvent> events, int offset, int count)
    {
        var inputs = new INPUT[count];
        for (int i = 0; i < count; i++)
            inputs[i] = ToInput(events[offset + i]);

        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
            throw new InvalidOperationException($"SendInput delivered {sent}/{inputs.Length} events (last error {Marshal.GetLastWin32Error()}).");
    }

    private void EnsureForegroundIsTarget()
    {
        string title = GetForegroundWindowTitle();
        if (!title.Contains(_settings.InputTargetWindowTitle, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Foreground window '{title}' does not match configured target '{_settings.InputTargetWindowTitle}'. Refusing to send input.");
        }
    }

    private static void EnsureNotAborted()
    {
        if (GetAsyncKeyState(VirtualKeyEscape) < 0)
            throw new OperationCanceledException("Escape held — input aborted by user.");
    }

    private static string GetForegroundWindowTitle()
    {
        nint hwnd = GetForegroundWindow();
        if (hwnd == nint.Zero)
            return "";
        int len = GetWindowTextLengthW(hwnd);
        if (len <= 0)
            return "";
        var sb = new StringBuilder(len + 1);
        _ = GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static INPUT ToInput(InputEvent e) => e.Kind switch
    {
        InputEventKind.KeyDown => Keyboard(e.VirtualKey, flags: 0),
        InputEventKind.KeyUp => Keyboard(e.VirtualKey, flags: KeyEventKeyUp),
        InputEventKind.MouseMoveAbsolute => new INPUT
        {
            Type = InputMouse,
            Data = new InputUnion
            {
                Mouse = new MOUSEINPUT
                {
                    Dx = e.NormalizedX,
                    Dy = e.NormalizedY,
                    MouseData = 0,
                    Flags = MouseEventAbsolute | MouseEventMove,
                    Time = 0,
                    ExtraInfo = nint.Zero,
                },
            },
        },
        InputEventKind.MouseLeftDown => MouseButton(MouseEventLeftDown),
        InputEventKind.MouseLeftUp => MouseButton(MouseEventLeftUp),
        InputEventKind.MouseRightDown => MouseButton(MouseEventRightDown),
        InputEventKind.MouseRightUp => MouseButton(MouseEventRightUp),
        _ => throw new ArgumentOutOfRangeException(nameof(e), e.Kind, "Unsupported input event kind."),
    };

    private static INPUT Keyboard(ushort vk, uint flags) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KEYBDINPUT
            {
                VirtualKey = vk,
                ScanCode = 0,
                Flags = flags,
                Time = 0,
                ExtraInfo = nint.Zero,
            },
        },
    };

    private static INPUT MouseButton(uint flags) => new()
    {
        Type = InputMouse,
        Data = new InputUnion
        {
            Mouse = new MOUSEINPUT
            {
                Dx = 0,
                Dy = 0,
                MouseData = 0,
                Flags = flags,
                Time = 0,
                ExtraInfo = nint.Zero,
            },
        },
    };

    // ---- Win32 interop ----

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const int VirtualKeyEscape = 0x1B;

    private const uint KeyEventKeyUp = 0x0002;
    private const uint MouseEventMove = 0x0001;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventRightDown = 0x0008;
    private const uint MouseEventRightUp = 0x0010;
    private const uint MouseEventAbsolute = 0x8000;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse;
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public InputUnion Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint numInputs, INPUT[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
