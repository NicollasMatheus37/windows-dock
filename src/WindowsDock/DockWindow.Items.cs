using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ManagedShell.WindowsTasks;
using WindowsDock.Dock;
using WindowsDock.Flyouts;

namespace WindowsDock;

/// <summary>Apps fixados/abertos, separadores e pastas: cliques, menus e arrastar.</summary>
public partial class DockWindow
{
    /// <summary>Botão cujo pop-up acabou de ser fechado por este mesmo clique (não reabrir).</summary>
    private FrameworkElement? _flyoutClosedByClickOn;

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        // A dock não ganha foco ao ser clicada, então o pop-up aberto não "perde o foco":
        // fecha aqui. Se o clique foi no próprio botão do pop-up, ele não reabre.
        _flyoutClosedByClickOn = null;
        if (Flyout.Current is { } flyout)
        {
            if (flyout.Anchor is { } anchor && e.OriginalSource is DependencyObject source && IsWithin(source, anchor))
                _flyoutClosedByClickOn = anchor;
            Flyout.CloseCurrent();
        }
        base.OnPreviewMouseDown(e);
    }

    private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }
        return false;
    }

    /// <summary>Salva o layout pendente (chamado ao sair).</summary>
    public void FlushSettings() => Model.SaveNow();

    // ── Eventos dos itens da barra ──────────────────────────────────────────

    private static DockItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as DockItem;

    private void Tile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemOf(sender) is { } item)
            Drag.Press((FrameworkElement)sender, item, null, e);
    }

    private void Tile_MouseMove(object sender, MouseEventArgs e) => Drag.Move((FrameworkElement)sender, e);

    private void Tile_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => Drag.Release((FrameworkElement)sender, e);

    private void Tile_LostMouseCapture(object sender, MouseEventArgs e) => Drag.LostCapture((FrameworkElement)sender);

    private void Tile_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // Botão do meio: nova instância, como na taskbar.
        if (e.ChangedButton == MouseButton.Middle && ItemOf(sender) is AppItem app)
        {
            app.Launch();
            e.Handled = true;
        }
    }

    private void Drag_Clicked(DockItem item, FrameworkElement element, FolderItem? source)
    {
        if (source is not null)
            return; // clique dentro de uma pasta: o pop-up dela cuida

        switch (item)
        {
            case AppItem app when app.Windows.Count > 1:
                ShowWindowPicker(app, element);
                break;
            case AppItem app:
                app.Activate();
                break;
            case FolderItem folder:
                if (!ReferenceEquals(_flyoutClosedByClickOn, element))
                    OpenFolder(folder, element);
                break;
        }
        _flyoutClosedByClickOn = null;
    }

    private FolderFlyout OpenFolder(FolderItem folder, FrameworkElement anchor)
    {
        var flyout = new FolderFlyout(folder, Model, Drag, (app, element) => ShowAppMenu(app, element, folder));
        flyout.ShowAbove(anchor, Bar);
        return flyout;
    }

    private void Tile_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || ItemOf(sender) is not { } item)
            return;
        e.Handled = true; // não abrir o menu da barra

        switch (item)
        {
            case AppItem app:
                ShowAppMenu(app, element, null);
                break;
            case FolderItem folder:
                ShowMenu(element,
                    Header(folder.Name),
                    null,
                    Item("Abrir", () => OpenFolder(folder, element)),
                    Item("Renomear", () => OpenFolder(folder, element).StartRename()),
                    Item("Desfazer pasta", () => Model.DissolveFolder(folder)),
                    Item("Adicionar separador depois", () => Model.AddSeparatorAfter(folder)));
                break;
            case SeparatorItem separator:
                ShowMenu(element, Item("Remover separador", () => Model.RemoveSeparator(separator)));
                break;
        }
    }

    // ── Menus ───────────────────────────────────────────────────────────────

    private void ShowAppMenu(AppItem app, FrameworkElement element, FolderItem? folder)
    {
        var items = new List<Control?> { Header(app.Name), null };

        items.Add(app.IsRunning
            ? Item("Abrir nova janela", app.Launch, app.CanLaunch)
            : Item("Abrir", app.Launch, app.CanLaunch));

        if (app.IsPinned)
            items.Add(Item("Desafixar da dock", () => Model.Unpin(app)));
        else
            items.Add(Item("Fixar na dock", () => Model.Pin(app), DockModel.CanPin(app)));

        if (folder is not null)
        {
            items.Add(Item("Tirar da pasta", () =>
            {
                Flyout.CloseCurrent();
                Model.MoveToBar(app, folder, DropHint.After);
            }));
        }
        else
        {
            items.Add(Item("Adicionar separador depois", () => Model.AddSeparatorAfter(app)));
        }

        if (app.Windows.Count > 0)
        {
            items.Add(null);
            var windows = app.Windows.ToList();
            items.Add(windows.Count == 1
                ? Item("Fechar janela", () => windows[0].Close())
                : Item($"Fechar todas as janelas ({windows.Count})", () => windows.ForEach(w => w.Close())));
        }

        ShowMenu(element, items.ToArray());
    }

    /// <summary>App com várias janelas: escolher qual trazer para frente.</summary>
    private void ShowWindowPicker(AppItem app, FrameworkElement element)
    {
        var items = new List<Control?>();
        foreach (var window in app.Windows)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new Image { Source = window.Icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) });
            header.Children.Add(new TextBlock { Text = window.Title, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis });
            var target = window;
            var menuItem = new MenuItem { Header = header };
            menuItem.Click += (_, _) => target.BringToFront();
            if (window.State == ApplicationWindow.WindowState.Active)
                menuItem.FontWeight = FontWeights.SemiBold;
            items.Add(menuItem);
        }
        items.Add(null);
        items.Add(Item("Abrir nova janela", app.Launch, app.CanLaunch));
        ShowMenu(element, items.ToArray());
    }

    private static MenuItem Header(string text) => new() { Header = text, IsEnabled = false };

    private static MenuItem Item(string text, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = text, IsEnabled = enabled };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Menu acima do elemento; null vira uma linha separadora.</summary>
    private static void ShowMenu(FrameworkElement element, params Control?[] items)
    {
        var menu = new ContextMenu { PlacementTarget = element, Placement = PlacementMode.Top };
        foreach (var item in items)
            menu.Items.Add(item ?? new Separator());
        menu.IsOpen = true;
    }

    // ── Soltar na barra ─────────────────────────────────────────────────────

    public DropTarget? HitTest(Point screenPoint, DockItem dragged)
    {
        if (!IsLoaded || PresentationSource.FromVisual(Bar) is null)
            return null;

        Point inBar = Bar.PointFromScreen(screenPoint);
        if (inBar.X < 0 || inBar.X > Bar.ActualWidth || inBar.Y < -24 || inBar.Y > Bar.ActualHeight + 8)
            return null;

        Point p = TaskList.PointFromScreen(screenPoint);
        var items = Model.Items;
        DockItem? last = null;

        for (int i = 0; i < items.Count; i++)
        {
            if (TaskList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container)
                continue;

            var target = items[i];
            Rect bounds = container.TransformToAncestor(TaskList).TransformBounds(new Rect(container.RenderSize));
            if (p.X < bounds.Left)
                return new DropTarget(target, DropHint.Before);

            if (p.X <= bounds.Right)
            {
                double relative = (p.X - bounds.Left) / Math.Max(1, bounds.Width);
                bool canGoInto = dragged is AppItem && target is AppItem or FolderItem && !ReferenceEquals(target, dragged);
                if (!canGoInto)
                    return new DropTarget(target, relative < 0.5 ? DropHint.Before : DropHint.After);

                return relative switch
                {
                    < 0.25 => new DropTarget(target, DropHint.Before),
                    > 0.75 => new DropTarget(target, DropHint.After),
                    _ => new DropTarget(target, DropHint.Into),
                };
            }

            last = target;
        }

        return new DropTarget(last, DropHint.After);
    }
}
