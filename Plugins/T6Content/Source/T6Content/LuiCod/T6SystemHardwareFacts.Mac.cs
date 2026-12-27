using System.Runtime.InteropServices;
using System.Text;

namespace T6.Content.LuiCod;

internal sealed partial class T6SystemHardwareFacts
{
    const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    static string ReadMacString(string name)
    {
        nuint size = 0;
        if (sysctlbyname(name, null, ref size, IntPtr.Zero, 0) != 0 || size == 0 || size > 4096)
            return "";
        byte[] bytes = new byte[(int)size];
        return sysctlbyname(name, bytes, ref size, IntPtr.Zero, 0) == 0
            ? Encoding.UTF8.GetString(bytes, 0, (int)size).TrimEnd('\0').Trim() : "";
    }

    static ulong ReadMacUInt64(string name)
    {
        byte[] bytes = new byte[8];
        nuint size = 8;
        return sysctlbyname(name, bytes, ref size, IntPtr.Zero, 0) == 0 && size == 8
            ? BitConverter.ToUInt64(bytes) : 0;
    }

    static IReadOnlyList<IReadOnlyList<T6DisplayMode>>? ReadMacDisplayModes()
    {
        uint[] displays = new uint[8];
        if (CGGetActiveDisplayList((uint)displays.Length, displays, out uint count) != 0)
            return null;
        var outputs = new List<IReadOnlyList<T6DisplayMode>>();
        for (int display = 0; display < count; ++display)
        {
            IntPtr array = CGDisplayCopyAllDisplayModes(displays[display], IntPtr.Zero);
            if (array == IntPtr.Zero) continue;
            try
            {
                var modes = new List<T6DisplayMode>();
                nint length = CFArrayGetCount(array);
                for (nint index = 0; index < length; ++index)
                {
                    IntPtr mode = CFArrayGetValueAtIndex(array, index);
                    // Pixel sizes match the native host's framebuffer dimensions, including Retina.
                    modes.Add(new T6DisplayMode((uint)CGDisplayModeGetPixelWidth(mode),
                        (uint)CGDisplayModeGetPixelHeight(mode), (uint)CGDisplayModeGetRefreshRate(mode)));
                }
                outputs.Add(modes);
            }
            finally { CFRelease(array); }
        }
        return outputs.Count == 0 ? null : outputs;
    }

    [DllImport("/usr/lib/libSystem.B.dylib")]
    static extern int sysctlbyname([MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [Out] byte[]? oldValue, ref nuint oldLength, IntPtr newValue, nuint newLength);
    [DllImport(CoreGraphics)] static extern uint CGMainDisplayID();
    [DllImport(CoreGraphics)] static extern nuint CGDisplayPixelsWide(uint display);
    [DllImport(CoreGraphics)] static extern nuint CGDisplayPixelsHigh(uint display);
    [DllImport(CoreGraphics)] static extern int CGGetActiveDisplayList(uint maxDisplays,
        [Out] uint[] displays, out uint count);
    [DllImport(CoreGraphics)] static extern IntPtr CGDisplayCopyAllDisplayModes(uint display, IntPtr options);
    [DllImport(CoreGraphics)] static extern nuint CGDisplayModeGetPixelWidth(IntPtr mode);
    [DllImport(CoreGraphics)] static extern nuint CGDisplayModeGetPixelHeight(IntPtr mode);
    [DllImport(CoreGraphics)] static extern double CGDisplayModeGetRefreshRate(IntPtr mode);
    [DllImport(CoreFoundation)] static extern nint CFArrayGetCount(IntPtr array);
    [DllImport(CoreFoundation)] static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
    [DllImport(CoreFoundation)] static extern void CFRelease(IntPtr value);
}
