using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using EddaMarkdown.Files;
using Microsoft.Win32;

namespace EddaMarkdown.Ui;

/// <summary>Applies light or dark mode to the app and follows the system when asked to.</summary>
internal sealed class Theme
{
    private const int SettingChanged = 0x001A;
    private const uint UseDarkTitleBar = 20;

    private readonly ResourceDictionary resources;
    private ThemeChoice choice;

    public Theme(ResourceDictionary resources)
    {
        this.resources = resources;
        resources.MergedDictionaries.Add(Palette);
    }

    public event Action? Changed;

    public Palette Palette { get; private set; } = Palette.Light;

    public ThemeChoice Choice
    {
        get => choice;
        set
        {
            choice = value;
            Update();
        }
    }

    /// <summary>Colors the title bar of a window, now and after changes.</summary>
    public void Follow(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            ColorTitleBar(window);
            HwndSource.FromHwnd(new WindowInteropHelper(window).Handle).AddHook(OnMessage);
        };
        Action update = () => ColorTitleBar(window);
        Changed += update;
        window.Closed += (_, _) => Changed -= update;
    }

    private void Update()
    {
        var palette = Choice == ThemeChoice.Dark || (Choice == ThemeChoice.System && IsSystemDark())
            ? Palette.Dark
            : Palette.Light;
        if (palette != Palette)
        {
            resources.MergedDictionaries[resources.MergedDictionaries.IndexOf(Palette)] = palette;
            Palette = palette;
        }
        Changed?.Invoke();
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == SettingChanged && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
        {
            Update();
        }
        return IntPtr.Zero;
    }

    private static bool IsSystemDark() =>
        Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    private void ColorTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
        {
            var isDark = Palette.IsDark ? 1 : 0;
            // Windows versions without dark title bars refuse this, and nothing else is needed there.
            _ = DwmSetWindowAttribute(handle, UseDarkTitleBar, ref isDark, sizeof(int));
        }
    }

    [DllImport("dwmapi", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, uint attribute, ref int value, int size);
}
