using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using ModBridge.Studio.Rpc;
using ModBridge.Studio.Settings;

namespace ModBridge.Studio;

/// <summary>
/// A moldura da janela: sem a barra de título do Windows (a página desenha a dela, no tema escolhido), mas com tudo que é
/// dele — sombra, cantos, encaixe nas bordas, animações e o menu da janela. O topo da área da página é arrastável por
/// <c>app-region: drag</c>; os últimos pixels acima dela redimensionam.
/// </summary>
public partial class MainWindow
{
    /// <summary>Faixa acima da página que redimensiona a janela pelo topo (px independentes de DPI).</summary>
    private const double TopGrip = 4;

    private HwndSource? _source;
    private string _theme = "dark";

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _source = (HwndSource)PresentationSource.FromVisual(this)!;
        _source.AddHook(WindowHook);
        RefreshFrame();
        ApplyTheme(_theme);
        SystemEvents.UserPreferenceChanged += OnWindowsPreferenceChanged;
        StateChanged += (_, _) => OnWindowStateChanged();
        Activated += (_, _) => NotifyWindowState();
        Deactivated += (_, _) => NotifyWindowState();
        OnWindowStateChanged();
    }

    /// <summary>Com a página à vista, a moldura é nossa; com o aviso de erro, volta a do Windows (senão não dá para fechar).</summary>
    private bool OwnFrame => ErrorPanel.Visibility != Visibility.Visible;

    private nint WindowHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int NcCalcSize = 0x0083, NcHitTest = 0x0084;
        if (!OwnFrame)
        {
            return 0;
        }

        if (message == NcCalcSize && wParam != 0)
        {
            // As bordas dos lados e de baixo ficam como o Windows calcula; só o topo (onde estaria a barra) passa para nós.
            var top = Marshal.PtrToStructure<Rect32>(lParam).Top;
            DefWindowProc(hwnd, message, wParam, lParam);
            var client = Marshal.PtrToStructure<Rect32>(lParam);
            client.Top = IsZoomed(hwnd) ? top + FrameThickness(hwnd) : top;
            Marshal.StructureToPtr(client, lParam, fDeleteOld: false);
            handled = true;
            return 0;
        }

        if (message == NcHitTest)
        {
            var hit = DefWindowProc(hwnd, message, wParam, lParam);
            if (hit == 1 && !IsZoomed(hwnd)) // HTCLIENT fora da página: a faixa do topo
            {
                hit = 12; // HTTOP
            }

            handled = true;
            return hit;
        }

        return 0;
    }

    private void RefreshFrame()
    {
        if (_source is { } source)
        {
            // SWP_FRAMECHANGED | NOMOVE | NOSIZE | NOZORDER | NOACTIVATE
            SetWindowPos(source.Handle, 0, 0, 0, 0, 0, 0x0020 | 0x0002 | 0x0001 | 0x0004 | 0x0010);
        }
    }

    private void OnWindowStateChanged()
    {
        WebHost.Padding = new Thickness(0, WindowState == WindowState.Maximized ? 0 : TopGrip, 0, 0);
        NotifyWindowState();
    }

    private void NotifyWindowState()
    {
        if (_pageReady)
        {
            _rpc.Notify("app/windowState", new WindowStateDto(WindowState == WindowState.Maximized, IsActive));
        }
    }

    public void WindowAction(string action)
    {
        switch (action)
        {
            case "minimize":
                WindowState = WindowState.Minimized;
                break;
            case "maximize":
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                break;
            case "close":
                Close();
                break;
        }
    }

    // ------------------------------------------------------------------ tema

    private void OnWindowsPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_theme == "system")
        {
            Dispatcher.InvokeAsync(() => ApplyTheme(_theme));
        }
    }

    private static bool WindowsUsesLight() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is 1;

    public void ApplyTheme(string theme)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.InvokeAsync(() => ApplyTheme(theme));
            return;
        }

        _theme = theme;
        var light = theme == "light" || (theme == "system" && WindowsUsesLight());
        // As mesmas cores de css/themes.css: --toolbar-bg (a faixa do topo) e --bg (enquanto a página carrega).
        var bar = light ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x11, 0x11, 0x16);
        Background = new SolidColorBrush(bar);
        ErrorPanel.Background = Background;
        var text = new SolidColorBrush(light ? Color.FromRgb(0x15, 0x17, 0x1C) : Color.FromRgb(0xF4, 0xF4, 0xF6));
        ErrorTitle.Foreground = text;
        ErrorText.Foreground = text;
        if (_web is { } web)
        {
            web.DefaultBackgroundColor = PageBackground(light);
        }

        if (_source is { } source)
        {
            const int ImmersiveDarkMode = 20, BorderColor = 34, CaptionColor = 35;
            Set(ImmersiveDarkMode, light ? 0 : 1);
            Set(BorderColor, light ? 0x00E0DAD7 : 0x00332B2B);
            Set(CaptionColor, bar.R | (bar.G << 8) | (bar.B << 16));
            void Set(int attribute, int value) => _ = DwmSetWindowAttribute(source.Handle, attribute, ref value, sizeof(int));
        }
    }

    private static System.Drawing.Color PageBackground(bool light) =>
        light ? System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6) : System.Drawing.Color.FromArgb(0x0E, 0x0E, 0x12);

    public void ApplyTextScale(int percent)
    {
        if (_web is { } web)
        {
            web.ZoomFactor = percent / 100.0;
        }
    }

    // ------------------------------------------------------------------ Windows

    private static int FrameThickness(nint hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        return GetSystemMetricsForDpi(33, dpi) + GetSystemMetricsForDpi(92, dpi); // SM_CYSIZEFRAME + SM_CXPADDEDBORDER
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern nint DefWindowProc(nint hwnd, int message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
