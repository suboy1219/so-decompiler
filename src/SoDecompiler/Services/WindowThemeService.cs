using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SoDecompiler.Services;

public static class WindowThemeService
{
    public static void ApplyTitleBar(Window window)
    {
        try
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            int darkMode = ThemeManager.Current == AppTheme.Dark ? 1 : 0;
            _ = DwmSetWindowAttribute(handle, 20, ref darkMode, sizeof(int));
            _ = DwmSetWindowAttribute(handle, 19, ref darkMode, sizeof(int));
            _ = SetWindowPos(
                handle,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
        }
        catch
        {
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr windowHandle,
        int attribute,
        ref int attributeValue,
        int attributeSize);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);
}
