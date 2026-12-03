using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace WindowsDock.Dock;

/// <summary>Uma área onde itens podem ser soltos (a barra ou a grade de uma pasta).</summary>
public interface IDropSurface
{
    /// <summary>Onde o item cairia se fosse solto neste ponto (pixels de tela), ou null.</summary>
    DropTarget? HitTest(Point screenPoint, DockItem dragged);
}

/// <param name="Item">Item de referência (null = no fim).</param>
/// <param name="Folder">Pasta de destino quando se solta dentro da grade de uma pasta.</param>
public sealed record DropTarget(DockItem? Item, DropHint Hint, FolderItem? Folder = null);

/// <summary>
/// Clique e arraste dos itens da dock, feito à mão (captura do mouse) para funcionar entre a
/// barra e o pop-up da pasta e mostrar onde o item vai cair.
/// </summary>
public sealed class DragController
{
    private const double DragThresholdPx = 6;

    private readonly DockModel _model;
    private readonly List<IDropSurface> _surfaces = new();
    private readonly Popup _ghost;
    private readonly Image _ghostImage;

    private FrameworkElement? _element;
    private DockItem? _item;
    private FolderItem? _sourceFolder;
    private Point _start;
    private bool _dragging;
    private DropTarget? _target;

    /// <summary>Clique esquerdo sem arrastar.</summary>
    public event Action<DockItem, FrameworkElement, FolderItem?>? Clicked;

    /// <summary>Um arraste terminou (com ou sem mudança).</summary>
    public event Action<DockItem>? DragEnded;

    public bool IsDragging => _dragging;

    public DragController(DockModel model)
    {
        _model = model;
        _ghostImage = new Image { Width = 28, Height = 28 };
        RenderOptions.SetBitmapScalingMode(_ghostImage, BitmapScalingMode.HighQuality);
        _ghost = new Popup
        {
            AllowsTransparency = true,
            Placement = PlacementMode.Absolute,
            IsHitTestVisible = false,
            Child = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(8),
                Opacity = 0.9,
                Child = _ghostImage,
            },
        };
        ((Border)_ghost.Child).SetResourceReference(Border.BackgroundProperty, "PopupBackground");
    }

    public void AddSurface(IDropSurface surface) => _surfaces.Add(surface);

    public void RemoveSurface(IDropSurface surface) => _surfaces.Remove(surface);

    public void Press(FrameworkElement element, DockItem item, FolderItem? sourceFolder, MouseButtonEventArgs e)
    {
        _element = element;
        _item = item;
        _sourceFolder = sourceFolder;
        _start = element.PointToScreen(e.GetPosition(element));
        _dragging = false;
        element.CaptureMouse();
        e.Handled = true;
    }

    public void Move(FrameworkElement element, MouseEventArgs e)
    {
        if (_item is null || !ReferenceEquals(element, _element))
            return;

        Point point = element.PointToScreen(e.GetPosition(element));
        if (!_dragging)
        {
            if (Math.Abs(point.X - _start.X) < DragThresholdPx && Math.Abs(point.Y - _start.Y) < DragThresholdPx)
                return;
            Begin();
        }

        UpdateTarget(point);
        MoveGhost(element, point);
    }

    public void Release(FrameworkElement element, MouseButtonEventArgs e)
    {
        if (_item is null || !ReferenceEquals(element, _element))
            return;

        var item = _item;
        var source = _sourceFolder;
        bool wasDragging = _dragging;
        var target = _target;

        End();
        e.Handled = true;

        if (!wasDragging)
        {
            Clicked?.Invoke(item, element, source);
            return;
        }

        try
        {
            Apply(item, target);
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao soltar o item", ex);
        }
        DragEnded?.Invoke(item);
    }

    public void LostCapture(FrameworkElement element)
    {
        if (_item is not null && ReferenceEquals(element, _element))
        {
            var item = _item;
            bool wasDragging = _dragging;
            End();
            if (wasDragging)
                DragEnded?.Invoke(item);
        }
    }

    private void Begin()
    {
        _dragging = true;
        _item!.IsDragging = true;
        _ghostImage.Source = _item switch
        {
            AppItem app => app.Icon,
            FolderItem folder => folder.PreviewIcons.FirstOrDefault(),
            _ => null,
        };
        _ghost.Child.Visibility = _ghostImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
        _ghost.IsOpen = true;
    }

    private void End()
    {
        var element = _element;
        if (_item is not null)
            _item.IsDragging = false;
        SetTarget(null);
        _ghost.IsOpen = false;
        _item = null;
        _element = null;
        _sourceFolder = null;
        _dragging = false;
        if (element is not null && element.IsMouseCaptured)
            element.ReleaseMouseCapture();
    }

    private void UpdateTarget(Point screenPoint)
    {
        DropTarget? found = null;
        // A última superfície adicionada (o pop-up da pasta) fica por cima da barra.
        for (int i = _surfaces.Count - 1; i >= 0 && found is null; i--)
            found = _surfaces[i].HitTest(screenPoint, _item!);
        SetTarget(found);
    }

    private void SetTarget(DropTarget? target)
    {
        if (_target?.Item is { } previous)
            previous.DropHint = DropHint.None;
        _target = target;
        if (target?.Item is { } current && !ReferenceEquals(current, _item))
            current.DropHint = target.Hint;
    }

    private void MoveGhost(FrameworkElement element, Point screenPoint)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(element);
        _ghost.HorizontalOffset = screenPoint.X / dpi.DpiScaleX - 20;
        _ghost.VerticalOffset = screenPoint.Y / dpi.DpiScaleY - 44;
    }

    private void Apply(DockItem item, DropTarget? target)
    {
        if (target is null || ReferenceEquals(target.Item, item))
            return;

        if (target.Folder is not null)
        {
            if (item is AppItem app)
                _model.MoveIntoFolder(app, target.Folder, target.Item as AppItem, target.Hint);
        }
        else if (target.Hint == DropHint.Into)
        {
            if (item is AppItem app && target.Item is not null)
                _model.DropInto(app, target.Item);
        }
        else
        {
            _model.MoveToBar(item, target.Item, target.Hint);
        }
    }
}
