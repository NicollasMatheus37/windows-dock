using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using WindowsDock.Shell;

namespace WindowsDock.Flyouts;

/// <summary>
/// Base dos pop-ups da dock: janela de vidro que abre acima de um botão da barra e fecha
/// ao clicar fora (quando perde o foco). É uma janela de verdade — não um Popup do WPF —
/// para aceitar teclado (renomear, campos, sliders).
/// </summary>
public class Flyout : Window
{
    private const double GapAboveBar = 8;
    private static Flyout? _current;

    public static Flyout? Current => _current;

    /// <summary>Botão que abriu o pop-up.</summary>
    public FrameworkElement? Anchor { get; private set; }

    private FrameworkElement? _bar;

    /// <summary>Enquanto verdadeiro, perder o foco não fecha (arrastando para fora, por exemplo).</summary>
    public bool KeepOpen { get; set; }

    public Flyout()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowActivated = true;
        Opacity = 0; // até ser posicionado
        SetResourceReference(ForegroundProperty, "DockForeground");
        SetResourceReference(FontFamilyProperty, "TextFont");
        FontSize = 12;
    }

    /// <summary>Abre acima do botão, centralizado nele. Fecha o pop-up anterior.</summary>
    public void ShowAbove(FrameworkElement anchor, FrameworkElement bar)
    {
        CloseCurrent();
        _current = this;
        Anchor = anchor;
        _bar = bar;

        // Posição inicial aproximada no mesmo monitor (evita troca de DPI ao reposicionar).
        Point anchorTopLeft = anchor.PointToScreen(new Point(0, 0));
        DpiScale dpi = VisualTreeHelper.GetDpi(anchor);
        Left = anchorTopLeft.X / dpi.DpiScaleX;
        Top = anchorTopLeft.Y / dpi.DpiScaleY - 200;

        Show();
        Activate();
    }

    public static void CloseCurrent()
    {
        var current = _current;
        _current = null;
        current?.CloseSafely();
    }

    private bool _closing;

    /// <summary>Fecha, ignorando se já está fechando (Close() de novo lança exceção).</summary>
    public void CloseSafely()
    {
        if (_closing)
            return;
        _closing = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        // Fora do Alt+Tab.
        IntPtr ex = Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(handle, Native.GWL_EXSTYLE, new IntPtr(ex.ToInt64() | Native.WS_EX_TOOLWINDOW));
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Reposition();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        Reposition();
        Opacity = 1;
    }

    /// <summary>Acima da barra, centralizado no botão, sem sair da tela.</summary>
    private void Reposition()
    {
        if (Anchor is null || _bar is null || PresentationSource.FromVisual(this) is not HwndSource source ||
            PresentationSource.FromVisual(Anchor) is null || PresentationSource.FromVisual(_bar) is null)
        {
            return;
        }

        Matrix toDevice = source.CompositionTarget.TransformToDevice;
        double width = ActualWidth * toDevice.M11;
        double height = ActualHeight * toDevice.M22;

        Point anchorLeft = Anchor.PointToScreen(new Point(0, 0));
        Point anchorRight = Anchor.PointToScreen(new Point(Anchor.ActualWidth, 0));
        Point barLeft = _bar.PointToScreen(new Point(0, 0));
        Point barRight = _bar.PointToScreen(new Point(_bar.ActualWidth, 0));
        double gap = GapAboveBar * toDevice.M22;

        double x = (anchorLeft.X + anchorRight.X) / 2 - width / 2;
        x = Math.Max(barLeft.X, Math.Min(x, barRight.X - width));
        double y = barLeft.Y - gap - height;

        Native.SetWindowPos(source.Handle, IntPtr.Zero, (int)Math.Round(x), (int)Math.Round(y), 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!KeepOpen && IsLoaded)
            CloseSafely();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (ReferenceEquals(_current, this))
            _current = null;
        base.OnClosed(e);
    }
}
