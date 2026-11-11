using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DFHarmonica.Core;
using DFHarmonica.Interop;

namespace DFHarmonica.Overlay;

/// <summary>透明、置頂、滑鼠可穿透的懸浮窗。版面調整模式下才可拖曳與縮放。</summary>
public sealed class OverlayWindow : Window
{
    private readonly AppSettings _settings;
    private IntPtr _hwnd;
    private bool _layoutMode;

    public WaterfallView View { get; } = new();

    public OverlayWindow(AppSettings settings)
    {
        _settings = settings;
        SetResourceReference(TitleProperty, "L.overlay.title");
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        MinWidth = 200;
        MinHeight = 120;
        Left = settings.OverlayLeft;
        Top = settings.OverlayTop;
        Width = settings.OverlayWidth;
        Height = settings.OverlayHeight;
        Opacity = settings.OverlayOpacity;
        Content = View;

        // 上次的位置已經不在任何螢幕上（例如螢幕拔掉了）時，改回遊戲面板上方，否則會找不到懸浮窗
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var visible = Rect.Intersect(screen, new Rect(Left, Top, Width, Height));
        if (visible.IsEmpty || visible.Width < 100 || visible.Height < 60) AlignToGamePanel(resetHeight: false);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyExStyle();
        };
    }

    public bool LayoutMode
    {
        get => _layoutMode;
        set
        {
            if (_layoutMode == value) return;
            _layoutMode = value;
            View.LayoutMode = value;
            View.InvalidateVisual();
            ResizeMode = value ? ResizeMode.CanResizeWithGrip : ResizeMode.NoResize;
            ApplyExStyle();
            if (!value) SaveBounds();
        }
    }

    public void SaveBounds()
    {
        _settings.OverlayLeft = Left;
        _settings.OverlayTop = Top;
        _settings.OverlayWidth = ActualWidth > 0 ? ActualWidth : Width;
        _settings.OverlayHeight = ActualHeight > 0 ? ActualHeight : Height;
    }

    /// <summary>把懸浮窗貼到主螢幕上遊戲口琴面板的正上方，寬度與面板相同。</summary>
    /// <param name="resetHeight">true 時高度改回預設比例，否則保留目前高度</param>
    public void AlignToGamePanel(bool resetHeight)
    {
        double sw = SystemParameters.PrimaryScreenWidth, sh = SystemParameters.PrimaryScreenHeight;
        double height = resetHeight ? sh * GamePanel.DefaultHeightRatio : (ActualHeight > 0 ? ActualHeight : Height);
        var r = GamePanel.AlignedBounds(sw, sh, height);
        Left = r.Left;
        Top = r.Top;
        Width = r.Width;
        Height = r.Height;
        _settings.OverlayLeft = r.Left;
        _settings.OverlayTop = r.Top;
        _settings.OverlayWidth = r.Width;
        _settings.OverlayHeight = r.Height;
    }

    /// <summary>無邊框全螢幕的遊戲可能把置頂搶走，定期重新設為最上層。</summary>
    public void EnsureTopmost()
    {
        if (_hwnd != IntPtr.Zero && IsVisible)
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_layoutMode && e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void ApplyExStyle()
    {
        if (_hwnd == IntPtr.Zero) return;
        long style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        style |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        if (_layoutMode) style &= ~Native.WS_EX_TRANSPARENT;
        else style |= Native.WS_EX_TRANSPARENT;
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(style));
    }
}
