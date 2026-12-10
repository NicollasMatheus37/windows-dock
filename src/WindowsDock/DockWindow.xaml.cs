using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.Common.Helpers;
using ManagedShell.WindowsTasks;
using WindowsDock.Dock;
using WindowsDock.Flyouts;
using WindowsDock.QuickSettings;
using WindowsDock.Services;
using WindowsDock.Shell;
using WindowsDock.Theming;
using NotifyIcon = ManagedShell.WindowsTray.NotifyIcon;

namespace WindowsDock;

public partial class DockWindow : AppBarWindow, IDropSurface
{
    /// <summary>Altura da barra: espaço reservado na base da tela (encostada na borda).</summary>
    public const double ReservedHeight = 56;

    private readonly ShellManager _shell;

    public DockModel Model { get; }
    public DragController Drag { get; }
    public QuickSettingsModel QuickSettings { get; }
    public MediaService Media { get; }
    public WeatherService Weather { get; }
    public PerformanceService Performance { get; }
    public CalendarService Calendar { get; }
    public ClaudeUsageService ClaudeUsage { get; }
    public AppBadgeService Badges { get; }

    public event EventHandler? ExitRequested;

    public DockWindow(ShellManager shell)
        : base(shell.AppBarManager, shell.ExplorerHelper, shell.FullScreenHelper,
               AppBarScreen.FromPrimaryScreen(), AppBarEdge.Bottom, AppBarMode.Normal, ReservedHeight)
    {
        _shell = shell;
        InitializeComponent();

        Model = new DockModel(shell.Tasks.GroupedWindows);
        Drag = new DragController(Model);
        Drag.AddSurface(this);
        Drag.Clicked += Drag_Clicked;
        TaskList.ItemsSource = Model.Items;
        PinnedTrayList.ItemsSource = shell.NotificationArea.PinnedIcons;
        HiddenTrayList.ItemsSource = shell.NotificationArea.UnpinnedIcons;

        QuickSettings = new QuickSettingsModel(Dispatcher);
        QuickSettingsButton.DataContext = QuickSettings;
        UpdateButton.DataContext = QuickSettings.Updates;
        Media = new MediaService(Dispatcher);
        MediaWidget.DataContext = Media;
        Weather = new WeatherService(Dispatcher);
        WeatherButton.DataContext = Weather;
        Performance = new PerformanceService(Dispatcher);
        PerformanceButton.DataContext = Performance;
        Calendar = new CalendarService(Dispatcher);
        NextEventPanel.DataContext = Calendar;
        ClaudeUsage = new ClaudeUsageService(Dispatcher, () => new System.Windows.Interop.WindowInteropHelper(this).Handle);
        ClaudeButton.DataContext = ClaudeUsage;
        Badges = new AppBadgeService(Dispatcher);
        Badges.Changed += (_, _) => ApplyBadges();
        Model.Items.CollectionChanged += (_, _) => ApplyBadges();
        ApplyBadges();
        ApplyWidgetSettings();
        Closed += (_, _) =>
        {
            QuickSettings.Dispose();
            Performance.Dispose();
            Badges.Dispose();
        };

        _clockTimer = new DispatcherTimer(DispatcherPriority.Normal);
        _clockTimer.Tick += (_, _) => UpdateClock();
        UpdateClock();
    }

    /// <summary>Passa os selos da plataforma de notificações para os apps da barra (pelo AUMID).</summary>
    private void ApplyBadges()
    {
        foreach (var app in Model.AllApps())
            app.Badge = app.Aumid is not null && Badges.Badges.TryGetValue(app.Aumid, out var value) ? value : null;
    }

    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_SETTINGCHANGE when lParam != IntPtr.Zero &&
                                              Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet":
            case Native.WM_DWMCOLORIZATIONCOLORCHANGED:
                // Vem em rajadas; atualiza uma vez só, depois que elas passarem.
                if (!_themeRefreshPending)
                {
                    _themeRefreshPending = true;
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                    {
                        _themeRefreshPending = false;
                        ThemeManager.Refresh();
                    });
                }
                break;

            case Native.WM_SETTINGCHANGE:
            case Native.WM_TIMECHANGE:
                // Mudança de fuso, de formato regional ou de hora do sistema.
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    CultureInfo.CurrentCulture.ClearCachedData();
                    UpdateClock();
                });
                break;
        }

        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    // ── Relógio ─────────────────────────────────────────────────────────────

    private readonly DispatcherTimer _clockTimer;
    private bool _themeRefreshPending;

    private void UpdateClock()
    {
        DateTime now = DateTime.Now;
        ClockTime.Text = now.ToString("HH:mm", CultureInfo.CurrentCulture); // sempre 24 h
        ClockDate.Text = now.ToString("d", CultureInfo.CurrentCulture);
        ClockButton.ToolTip = now.ToString("D", CultureInfo.CurrentCulture);
        Calendar.Tick();

        // Agenda o próximo tique para a virada do minuto.
        _clockTimer.Stop();
        _clockTimer.Interval = TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond)
                               + TimeSpan.FromMilliseconds(50);
        _clockTimer.Start();
    }

    protected override void OnSourceInitialized(object sender, EventArgs e)
    {
        base.OnSourceInitialized(sender, e);

        // Clicar na dock não deve roubar o foco da janela ativa: senão o botão da
        // janela em foco não saberia que deve minimizá-la.
        IntPtr exStyle = Native.GetWindowLongPtr(Handle, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(Handle, Native.GWL_EXSTYLE, new IntPtr(exStyle.ToInt64() | Native.WS_EX_NOACTIVATE));
        StartBoundsGuard();
    }

    // ── Posição da barra ────────────────────────────────────────────────────

    private DispatcherTimer? _boundsGuard;

    /// <summary>
    /// Se a dock abre enquanto o Explorer ainda acomoda a taskbar (logon, troca de versão),
    /// a negociação da AppBar pode deixar a barra estreita num canto. Confere a largura a
    /// cada 5 s e, se estiver errada, pede ao ManagedShell para recalcular a posição.
    /// </summary>
    private void StartBoundsGuard()
    {
        _boundsGuard = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _boundsGuard.Tick += (_, _) => EnsureFullWidth();
        _boundsGuard.Start();
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, EnsureFullWidth);
    }

    private void EnsureFullWidth()
    {
        if (!IsVisible || Handle == IntPtr.Zero || !Native.GetWindowRect(Handle, out var rect))
            return;
        int screenWidth = Native.GetSystemMetrics(Native.SM_CXSCREEN);
        int width = rect.Right - rect.Left;
        if (screenWidth <= 0 || width >= screenWidth * 0.9)
            return;

        Log.Info($"Barra com tamanho errado ({width} de {screenWidth} px); recalculando a posição");
        SetScreenProperties(ManagedShell.AppBar.ScreenSetupReason.DisplayChange);
    }

    // ── Iniciar ─────────────────────────────────────────────────────────────

    private void StartButton_Click(object sender, RoutedEventArgs e) => ShellHelper.ShowStartMenu();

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

    private void TrayOverflowPopup_Opened(object? sender, EventArgs e) => PositionTrayOverflow();

    private void TrayOverflowCard_SizeChanged(object sender, SizeChangedEventArgs e) => PositionTrayOverflow();

    /// <summary>
    /// Ícones ocultos: o cartão fica acima da barra (com o mesmo vão dos outros pop-ups) e
    /// centralizado no botão ^. A posição é relativa ao canto superior esquerdo da barra.
    /// </summary>
    private void PositionTrayOverflow()
    {
        if (!TrayOverflowPopup.IsOpen || PresentationSource.FromVisual(TrayOverflowButton) is null)
            return;

        Size card = TrayOverflowCard.RenderSize.Width > 0 ? TrayOverflowCard.RenderSize : TrayOverflowCard.DesiredSize;
        Point button = TrayOverflowButton.TranslatePoint(new Point(TrayOverflowButton.ActualWidth / 2, 0), Bar);
        TrayOverflowPopup.HorizontalOffset = Math.Round(button.X - card.Width / 2);
        TrayOverflowPopup.VerticalOffset = -Math.Round(card.Height + Flyout.GapAboveBar);
    }

    // ── Menu da barra ───────────────────────────────────────────────────────

    private void ExitMenuItem_Click(object sender, RoutedEventArgs e) => ExitRequested?.Invoke(this, EventArgs.Empty);
}
