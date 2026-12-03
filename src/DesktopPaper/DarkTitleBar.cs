using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace DesktopPaper;

/// <summary>把系统标题栏刷成深色，和界面统一。</summary>
internal static class DarkTitleBar
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;

    [DllImport("dwmapi.dll", SetLastError = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            int on = 1;
            if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeLegacy, ref on, sizeof(int));

            // Windows 11：顺带把标题栏底色和边框改成主题色
            int caption = ToColorRef(0x15, 0x19, 0x20);
            DwmSetWindowAttribute(handle, DwmwaCaptionColor, ref caption, sizeof(int));
            int border = ToColorRef(0x23, 0x2A, 0x34);
            DwmSetWindowAttribute(handle, DwmwaBorderColor, ref border, sizeof(int));
        }
        catch
        {
            // 老系统上不支持就算了
        }
    }

    private static int ToColorRef(byte r, byte g, byte b) => b << 16 | g << 8 | r;
}
