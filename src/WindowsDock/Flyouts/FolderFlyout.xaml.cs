using System.Windows;
using System.Windows.Input;
using WindowsDock.Dock;

namespace WindowsDock.Flyouts;

/// <summary>Grade de apps de uma pasta, com Renomear e arrastar para dentro/fora.</summary>
public partial class FolderFlyout : Flyout, IDropSurface
{
    private readonly DockModel _model;
    private readonly DragController _drag;
    private readonly Action<AppItem, FrameworkElement> _showAppMenu;

    public FolderItem Folder { get; }

    public FolderFlyout(FolderItem folder, DockModel model, DragController drag, Action<AppItem, FrameworkElement> showAppMenu)
    {
        Folder = folder;
        _model = model;
        _drag = drag;
        _showAppMenu = showAppMenu;
        InitializeComponent();
        DataContext = folder;

        _drag.AddSurface(this);
        _drag.Clicked += Drag_Clicked;
        _drag.DragEnded += Drag_DragEnded;
        _model.FolderRemoved += Model_FolderRemoved;
        Closed += (_, _) =>
        {
            _drag.RemoveSurface(this);
            _drag.Clicked -= Drag_Clicked;
            _drag.DragEnded -= Drag_DragEnded;
            _model.FolderRemoved -= Model_FolderRemoved;
        };
    }

    // ── Renomear ────────────────────────────────────────────────────────────

    private void RenameButton_Click(object sender, RoutedEventArgs e)
    {
        if (NameBox.Visibility == Visibility.Visible)
            CommitRename();
        else
            StartRename();
    }

    /// <summary>Troca o título por uma caixa de texto (Enter salva, Esc cancela).</summary>
    public void StartRename()
    {
        if (!IsLoaded)
        {
            ContentRendered += (_, _) => StartRename();
            return;
        }

        NameBox.Text = Folder.Name;
        NameText.Visibility = Visibility.Collapsed;
        NameBox.Visibility = Visibility.Visible;
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitRename();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndRename();
            e.Handled = true;
        }
    }

    private void NameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitRename();

    private void CommitRename()
    {
        if (NameBox.Visibility != Visibility.Visible)
            return;
        _model.RenameFolder(Folder, NameBox.Text);
        EndRename();
    }

    private void EndRename()
    {
        NameBox.Visibility = Visibility.Collapsed;
        NameText.Visibility = Visibility.Visible;
    }

    // ── Apps ────────────────────────────────────────────────────────────────

    private static AppItem? AppOf(object sender) => (sender as FrameworkElement)?.DataContext as AppItem;

    private void Tile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (AppOf(sender) is { } app)
        {
            KeepOpen = true; // arrastar para fora não pode fechar o pop-up no meio
            _drag.Press((FrameworkElement)sender, app, Folder, e);
        }
    }

    private void Tile_MouseMove(object sender, MouseEventArgs e) => _drag.Move((FrameworkElement)sender, e);

    private void Tile_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _drag.Release((FrameworkElement)sender, e);
        KeepOpen = false;
    }

    private void Tile_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _drag.LostCapture((FrameworkElement)sender);
        KeepOpen = false;
    }

    private void Tile_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (AppOf(sender) is { } app)
        {
            e.Handled = true;
            _showAppMenu(app, (FrameworkElement)sender);
        }
    }

    private void Tile_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && AppOf(sender) is { } app)
        {
            app.Launch();
            e.Handled = true;
        }
    }

    private void Drag_Clicked(DockItem item, FrameworkElement element, FolderItem? source)
    {
        if (!ReferenceEquals(source, Folder) || item is not AppItem app)
            return;
        CloseSafely();
        app.Activate();
    }

    private void Drag_DragEnded(DockItem item)
    {
        // Um app saiu da pasta (foi para a barra): o pop-up já cumpriu seu papel.
        if (item is AppItem app && !Folder.Apps.Contains(app) && IsLoaded)
            CloseSafely();
    }

    private void Model_FolderRemoved(object? sender, FolderItem folder)
    {
        if (ReferenceEquals(folder, Folder))
            CloseSafely();
    }

    // ── Soltar dentro da pasta ──────────────────────────────────────────────

    public DropTarget? HitTest(Point screenPoint, DockItem dragged)
    {
        if (dragged is not AppItem || !IsLoaded || PresentationSource.FromVisual(AppsGrid) is null)
            return null;

        Point local = PointFromScreen(screenPoint);
        if (local.X < 0 || local.Y < 0 || local.X > ActualWidth || local.Y > ActualHeight)
            return null;

        Point inGrid = AppsGrid.PointFromScreen(screenPoint);
        AppItem? best = null;
        double bestDistance = double.MaxValue;
        Rect bestBounds = Rect.Empty;

        for (int i = 0; i < Folder.Apps.Count; i++)
        {
            if (AppsGrid.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
                continue;
            Rect bounds = container.TransformToAncestor(AppsGrid).TransformBounds(new Rect(container.RenderSize));
            Point center = new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            double distance = (center - inGrid).LengthSquared;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = Folder.Apps[i];
                bestBounds = bounds;
            }
        }

        if (best is null)
            return new DropTarget(null, DropHint.After, Folder);

        var hint = inGrid.X < bestBounds.Left + bestBounds.Width / 2 ? DropHint.Before : DropHint.After;
        return new DropTarget(best, hint, Folder);
    }
}
