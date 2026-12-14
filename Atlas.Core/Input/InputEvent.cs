namespace Atlas.Core.Input;

/// <summary>Primitive input events produced by the translator.</summary>
public enum InputEventKind
{
    KeyDown,
    KeyUp,
    MouseMoveAbsolute,
    MouseLeftDown,
    MouseLeftUp,
    MouseRightDown,
    MouseRightUp,
}

/// <summary>
/// One primitive event. For keys, <see cref="VirtualKey"/> is a Win32 VK code.
/// For mouse moves, <see cref="NormalizedX"/>/<see cref="NormalizedY"/> are in
/// the SendInput absolute range 0..65535.
/// </summary>
public sealed record InputEvent(
    InputEventKind Kind,
    ushort VirtualKey = 0,
    int NormalizedX = 0,
    int NormalizedY = 0)
{
    public static InputEvent KeyDown(ushort vk) => new(InputEventKind.KeyDown, VirtualKey: vk);
    public static InputEvent KeyUp(ushort vk) => new(InputEventKind.KeyUp, VirtualKey: vk);
    public static InputEvent MouseMove(int nx, int ny) => new(InputEventKind.MouseMoveAbsolute, NormalizedX: nx, NormalizedY: ny);
    public static InputEvent LeftDown() => new(InputEventKind.MouseLeftDown);
    public static InputEvent LeftUp() => new(InputEventKind.MouseLeftUp);
    public static InputEvent RightDown() => new(InputEventKind.MouseRightDown);
    public static InputEvent RightUp() => new(InputEventKind.MouseRightUp);
}

/// <summary>Screen size used to normalise pixel coordinates for absolute mouse moves.</summary>
public sealed record ScreenSize(int Width, int Height)
{
    public (int Nx, int Ny) Normalize(int pixelX, int pixelY)
    {
        int nx = Width <= 1 ? 0 : pixelX * 65535 / (Width - 1);
        int ny = Height <= 1 ? 0 : pixelY * 65535 / (Height - 1);
        return (Math.Clamp(nx, 0, 65535), Math.Clamp(ny, 0, 65535));
    }
}
