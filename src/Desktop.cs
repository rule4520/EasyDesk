using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace EasyDesk;

internal record Display(int Id, int Width, int Height, bool Primary);
internal record Command(string Kind, int Screen = 0, double X = 0, double Y = 0,
    int Button = 0, int Key = 0, int Delta = 0, string? Text = null);
internal sealed class InputState
{
    public readonly HashSet<int> Keys = [];
    public readonly HashSet<int> Buttons = [];
}
internal interface IDesktop
{
    Display[] Displays();
    bool Available { get; }
    Bitmap Capture(int screen, int maximum);
    bool Apply(InputState state, Command[] commands);
    void Release(InputState state);
}

internal sealed class WindowsDesktop : IDesktop
{
    private static Screen[] Screens() => Screen.AllScreens.OrderByDescending(s => s.Primary).ToArray();
    public Display[] Displays() => Screens().Select((s,i) =>
        new Display(i, s.Bounds.Width, s.Bounds.Height, s.Primary)).ToArray();

    public bool Available
    {
        get
        {
            IntPtr desk = OpenInputDesktop(0, false, 1);
            if (desk == IntPtr.Zero) return false;
            try
            {
                var name = new StringBuilder(256);
                return GetUserObjectInformation(desk, 2, name, name.Capacity * 2, out _)
                    && name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseDesktop(desk); }
        }
    }

    public Bitmap Capture(int screen, int maximum)
    {
        var list = Screens();
        if (!Available || screen < 0 || screen >= list.Length) throw new InvalidOperationException();
        var r = list[screen].Bounds;
        double scale = Math.Min(1, (double)maximum / Math.Max(r.Width, r.Height));
        int w = Math.Max(1, (int)Math.Round(r.Width * scale)), h = Math.Max(1, (int)Math.Round(r.Height * scale));
        var image = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        try
        {
            using var g = Graphics.FromImage(image);
            var dest = g.GetHdc();
            var source = GetDC(IntPtr.Zero);
            try
            {
                if (source == IntPtr.Zero) throw new InvalidOperationException();
                SetStretchBltMode(dest, 4);
                SetBrushOrgEx(dest, 0, 0, IntPtr.Zero);
                if (!StretchBlt(dest, 0, 0, w, h, source, r.X, r.Y, r.Width, r.Height, 0x00CC0020))
                    throw new InvalidOperationException();
                var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
                if (GetCursorInfo(ref info) && info.Flags == 1 && r.Contains(info.Position))
                {
                    int size = Math.Max(16, (int)Math.Round(32 * scale));
                    DrawIconEx(dest, (int)((info.Position.X - r.Left) * scale),
                        (int)((info.Position.Y - r.Top) * scale), info.Cursor, size, size, 0, IntPtr.Zero, 3);
                }
            }
            finally { if (source != IntPtr.Zero) ReleaseDC(IntPtr.Zero, source); g.ReleaseHdc(dest); }
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    public bool Apply(InputState state, Command[] commands)
    {
        if (!Available) { Release(state); return false; }
        var list = Screens();
        foreach (var c in commands)
        {
            if (c is null || c.Screen < 0 || c.Screen >= list.Length) continue;
            switch (c.Kind)
            {
                case "move": case "down": case "up": case "wheel":
                    if (c.X is < 0 or > 1 || c.Y is < 0 or > 1) continue;
                    var r = list[c.Screen].Bounds;
                    SetCursorPos(r.Left + (int)Math.Round(c.X * (r.Width - 1)),
                                 r.Top + (int)Math.Round(c.Y * (r.Height - 1)));
                    if (c.Kind == "wheel") Mouse(0x0800, Math.Clamp(c.Delta, -1200, 1200));
                    if (c.Button is < 0 or > 2) break;
                    if (c.Kind == "down" && state.Buttons.Add(c.Button)) Mouse(ButtonFlag(c.Button, false));
                    if (c.Kind == "up" && state.Buttons.Remove(c.Button)) Mouse(ButtonFlag(c.Button, true));
                    break;
                case "kd": case "ku":
                    if (c.Key is < 8 or > 254) break;
                    if (c.Kind == "kd") { state.Keys.Add(c.Key); Key(c.Key, false); }
                    else if (state.Keys.Remove(c.Key)) Key(c.Key, true);
                    break;
                case "text":
                    if (c.Text is not { Length: > 0 and <= 2048 }) break;
                    var inputs = new List<NativeInput>();
                    foreach (char ch in c.Text.Replace("\r\n", "\n"))
                    {
                        if (ch is '\n' or '\r' or '\t')
                        {
                            ushort key = (ushort)(ch == '\t' ? 9 : 13);
                            inputs.Add(new NativeInput { Type = 1, Vk = key });
                            inputs.Add(new NativeInput { Type = 1, Vk = key, KeyFlags = 2 });
                        }
                        else if (!char.IsControl(ch))
                        {
                            inputs.Add(new NativeInput { Type = 1, Scan = ch, KeyFlags = 4 });
                            inputs.Add(new NativeInput { Type = 1, Scan = ch, KeyFlags = 6 });
                        }
                    }
                    if (inputs.Count > 0) SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<NativeInput>());
                    break;
                case "release": Release(state); break;
            }
        }
        return true;
    }

    public void Release(InputState state)
    {
        foreach (int key in state.Keys) Key(key, true);
        foreach (int b in state.Buttons) Mouse(ButtonFlag(b, true));
        state.Keys.Clear();
        state.Buttons.Clear();
    }

    private static uint ButtonFlag(int b, bool up) =>
        (b == 2 ? 8u : b == 1 ? 32u : 2u) << (up ? 1 : 0);
    private static void Mouse(uint flags, int data = 0) =>
        SendInput(1, [new NativeInput { MouseFlags = flags, MouseData = data }], Marshal.SizeOf<NativeInput>());
    private static void Key(int key, bool up)
    {
        uint flags = key is >= 33 and <= 40 or 45 or 46 or 91 or 92 or 93 or 111 or 144 or 163 or 165 ? 1u : 0u;
        SendInput(1, [new NativeInput { Type = 1, Vk = (ushort)key, KeyFlags = flags | (up ? 2u : 0u) }],
            Marshal.SizeOf<NativeInput>());
    }

    // INPUT on Win64 contains a DWORD, four bytes of padding, and a 32-byte union.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct NativeInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Vk;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint KeyFlags;
        [FieldOffset(16)] public int MouseData;
        [FieldOffset(20)] public uint MouseFlags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public Point Position; }
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, NativeInput[] array, int size);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint op);
    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desk);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr handle, int n, StringBuilder text, int bytes, out int needed);
}

internal sealed record FrameOptions(int Screen, int Quality, int Since);
internal sealed record Frame(int Id, int Width, int Height, int X, int Y, byte[] Data);
internal sealed class FrameBuffer
{
    private static readonly ImageCodecInfo Jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
    private int[] previous = [];
    private int sequence, width, height, screen, quality;
    public long NextCapture;
    public Frame? Read(IDesktop desktop, FrameOptions options)
    {
        var (maxSize, level) = options.Quality switch
        {
            0 => (960, 49L), 2 => (1920, 82L), 3 => (3840, 89L), _ => (1440, 68L)
        };
        using var bmp = desktop.Capture(options.Screen, maxSize);
        int w = bmp.Width, h = bmp.Height;
        bool full = options.Since != sequence || sequence == 0 || w != width || h != height
            || screen != options.Screen || quality != options.Quality;
        if (previous.Length != w * h) previous = new int[w * h];
        var area = Difference(bmp, full);
        if (area.IsEmpty) return null;
        width = w; height = h; screen = options.Screen; quality = options.Quality;
        ++sequence;
        using var encoded = new MemoryStream();
        using var args = new EncoderParameters(1);
        args.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, level);
        if (area.Width == w && area.Height == h) bmp.Save(encoded, Jpeg, args);
        else
        {
            using var tile = bmp.Clone(area, PixelFormat.Format32bppRgb);
            tile.Save(encoded, Jpeg, args);
        }
        return new Frame(sequence, w, h, area.Left, area.Top, encoded.ToArray());
    }

    // A missing acknowledgment, a display switch, or a resize forces a complete frame.
    private unsafe Rectangle Difference(Bitmap bmp, bool full)
    {
        int w = bmp.Width, h = bmp.Height, left = w, right = 0, top = h, bottom = 0;
        var all = new Rectangle(0, 0, w, h);
        var bits = bmp.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < h; y++)
            {
                var row = new ReadOnlySpan<int>((byte*)bits.Scan0 + y * bits.Stride, w);
                var old = previous.AsSpan(y * w, w);
                if (!full)
                {
                    if (row.SequenceEqual(old)) continue;
                    top = Math.Min(y, top); bottom = y + 1;
                    int x = 0;
                    while (x < left && row[x] == old[x]) x++;
                    left = x;
                    x = w;
                    while (x > right && row[x - 1] == old[x - 1]) x--;
                    right = x;
                }
                row.CopyTo(old);
            }
        }
        finally { bmp.UnlockBits(bits); }
        if (full) return all;
        if (top == h) return Rectangle.Empty;
        return Rectangle.FromLTRB(left & ~15, top & ~15, Math.Min(w, (right + 15) & ~15), Math.Min(h, (bottom + 15) & ~15));
    }
}
