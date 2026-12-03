using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.Common.Helpers;
using ManagedShell.WindowsTasks;
using WindowsDock.Shell;
using NotifyIcon = ManagedShell.WindowsTray.NotifyIcon;

namespace WindowsDock;

public partial class DockWindow : AppBarWindow
{
    /// <summary>Altura da barra (56) + margem inferior (8): espaço reservado na base da tela.</summary>
    public const double ReservedHeight = 56 + 8;

    private readonly ShellManager _shell;

    public event EventHandler? ExitRequested;

    public DockWindow(ShellManager shell)
        : base(shell.AppBarManager, shell.ExplorerHelper, shell.FullScreenHelper,
               AppBarScreen.FromPrimaryScreen(), AppBarEdge.Bottom, AppBarMode.Normal, ReservedHeight)
    {
        _shell = shell;
        InitializeComponent();

        TaskList.ItemsSource = shell.Tasks.GroupedWindows;
        PinnedTrayList.ItemsSource = shell.NotificationArea.PinnedIcons;
        HiddenTrayList.ItemsSource = shell.NotificationArea.UnpinnedIcons;
    }

    protected override void OnSourceInitialized(object sender, EventArgs e)
    {
        base.OnSourceInitialized(sender, e);

        // Clicar na dock não deve roubar o foco da janela ativa: senão o botão da
        // janela em foco não saberia que deve minimizá-la.
        IntPtr exStyle = Native.GetWindowLongPtr(Handle, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, new IntPtr(exStyle.ToInt64() | Native.WS_EX_NOACTIVATE));
    }

    // ── Iniciar ─────────────────────────────────────────────────────────────

    private void StartButton_Click(object sender, RoutedEventArgs e) => ShellHelper.ShowStartMenu();

    // ── Janelas abertas ─────────────────────────────────────────────────────

    private void TaskButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ApplicationWindow window)
            return;

        if (window.State == ApplicationWindow.WindowState.Active && window.CanMinimize)
            window.Minimize();
        else
            window.BringToFront();
    }

    private void TaskButton_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not ApplicationWindow window)
            return;

        e.Handled = true; // não abrir o menu da barra

        var close = new MenuItem { Header = "Fechar janela" };
        close.Click += (_, _) => window.Close();

        var menu = new ContextMenu { PlacementTarget = element, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        menu.Items.Add(new MenuItem { Header = window.Title, IsEnabled = false });
        menu.Items.Add(new Separator());
        menu.Items.Add(close);
        menu.IsOpen = true;
    }

    // ── Bandeja do sistema ──────────────────────────────────────────────────

    private static NotifyIcon? TrayIconOf(object sender, out FrameworkElement? element)
    {
        element = sender as FrameworkElement;
        return element?.DataContext as NotifyIcon;
    }

    private static int DoubleClickTime => (int)Native.GetDoubleClickTime();

    /// <summary>Informa ao app a posição do ícone (usada para posicionar flyouts).</summary>
    private static void UpdatePlacement(NotifyIcon icon, FrameworkElement element)
    {
        if (PresentationSource.FromVisual(element) is null)
            return;

        Point topLeft = element.PointToScreen(new Point(0, 0));
        Point bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        icon.Placement = new ManagedShell.Interop.NativeMethods.Rect
        {
            Left = (int)topLeft.X,
            Top = (int)topLeft.Y,
            Right = (int)bottomRight.X,
            Bottom = (int)bottomRight.Y,
        };
    }

    private void TrayIcon_MouseEnter(object sender, MouseEventArgs e)
    {
        if (TrayIconOf(sender, out var element) is not { } icon || element is null)
            return;

        UpdatePlacement(icon, element);
        icon.IconMouseEnter(MouseHelper.GetCursorPositionParam());
    }

    private void TrayIcon_MouseLeave(object sender, MouseEventArgs e) =>
        TrayIconOf(sender, out _)?.IconMouseLeave(MouseHelper.GetCursorPositionParam());

    private void TrayIcon_MouseMove(object sender, MouseEventArgs e) =>
        TrayIconOf(sender, out _)?.IconMouseMove(MouseHelper.GetCursorPositionParam());

    private void TrayIcon_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TrayIconOf(sender, out var element) is not { } icon || element is null)
            return;

        UpdatePlacement(icon, element);
        icon.IconMouseDown(e.ChangedButton, MouseHelper.GetCursorPositionParam(), DoubleClickTime);
        e.Handled = true;
    }

    private void TrayIcon_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (TrayIconOf(sender, out _) is not { } icon)
            return;

        icon.IconMouseUp(e.ChangedButton, MouseHelper.GetCursorPositionParam(), DoubleClickTime);
        e.Handled = true; // não abrir o menu da barra no clique direito
    }

    private void TrayOverflowPopup_Closed(object? sender, EventArgs e) => TrayOverflowButton.IsChecked = false;

    // ── Menu da barra ───────────────────────────────────────────────────────

    private void ExitMenuItem_Click(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);
}
