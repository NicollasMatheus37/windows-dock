using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Media;
using ManagedShell.ShellFolders;
using ManagedShell.WindowsTasks;

namespace WindowsDock.Dock;

/// <summary>Onde um item arrastado vai cair em relação a este item.</summary>
public enum DropHint
{
    None,
    Before,
    After,
    Into,
}

public abstract class DockItem : ObservableObject
{
    private DropHint _dropHint;
    private bool _isDragging;

    public DropHint DropHint
    {
        get => _dropHint;
        set => Set(ref _dropHint, value);
    }

    /// <summary>Item sendo arrastado (fica meio transparente).</summary>
    public bool IsDragging
    {
        get => _isDragging;
        set => Set(ref _isDragging, value);
    }
}

/// <summary>Linha fina entre grupos de apps.</summary>
public sealed class SeparatorItem : DockItem
{
}

/// <summary>Um app: fixado (sempre visível) ou só aberto. Agrupa as janelas dele.</summary>
public sealed class AppItem : DockItem, IDisposable
{
    private readonly ObservableCollection<ApplicationWindow> _windows = new();
    private string _name;
    private bool _isPinned;
    private ShellItem? _shellItem;
    private bool _shellItemTried;

    public AppItem(string name, string? aumid, string? exePath, string? launchPath, bool isPinned)
    {
        _name = name;
        Aumid = string.IsNullOrWhiteSpace(aumid) ? null : aumid;
        ExePath = string.IsNullOrWhiteSpace(exePath) ? null : exePath;
        LaunchPath = string.IsNullOrWhiteSpace(launchPath) ? null : launchPath;
        _isPinned = isPinned;
        Windows = new ReadOnlyObservableCollection<ApplicationWindow>(_windows);
    }

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value))
                OnPropertyChanged(nameof(ToolTip));
        }
    }

    public string? Aumid { get; }
    public string? ExePath { get; }

    /// <summary>O que abrir: atalho .lnk, executável ou shell:AppsFolder\AUMID.</summary>
    public string? LaunchPath { get; set; }

    public bool IsPinned
    {
        get => _isPinned;
        set => Set(ref _isPinned, value);
    }

    /// <summary>Chave de agrupamento (para apps não fixados).</summary>
    public string GroupKey => new AppIdentity(Aumid, ExePath).Key;

    public ReadOnlyObservableCollection<ApplicationWindow> Windows { get; }

    public bool IsRunning => _windows.Count > 0;
    public bool IsActive => _windows.Any(w => w.State == ApplicationWindow.WindowState.Active);
    public bool IsFlashing => _windows.Any(w => w.State == ApplicationWindow.WindowState.Flashing);

    /// <summary>
    /// Selo que o app pôs no botão da taskbar (ITaskbarList3::SetOverlayIcon), como o número de
    /// mensagens não lidas do WhatsApp ou o status do Teams.
    /// </summary>
    public ImageSource? OverlayIcon => _windows.Select(w => w.OverlayIcon).FirstOrDefault(i => i is not null);

    /// <summary>Texto do selo para leitores de tela (ex.: "3 mensagens não lidas").</summary>
    public string? OverlayDescription => _windows
        .Where(w => w.OverlayIcon is not null)
        .Select(w => w.OverlayIconDescription)
        .FirstOrDefault(d => !string.IsNullOrWhiteSpace(d));

    public bool HasOverlay => OverlayIcon is not null;

    private string? _badge;

    /// <summary>
    /// Selo da plataforma de notificações (apps da Store, como o WhatsApp): número de não lidas
    /// ou nome de um glifo de status. Vem do <see cref="Services.AppBadgeService"/>.
    /// </summary>
    public string? Badge
    {
        get => _badge;
        set
        {
            if (!Set(ref _badge, value))
                return;
            OnPropertyChanged(nameof(BadgeText));
            OnPropertyChanged(nameof(HasBadgeCount));
            OnPropertyChanged(nameof(HasBadgeGlyph));
            OnPropertyChanged(nameof(HasAnyBadge));
            OnPropertyChanged(nameof(ToolTip));
        }
    }

    public bool HasBadgeCount => int.TryParse(_badge, out int n) && n > 0;
    public bool HasBadgeGlyph => _badge is not null && !HasBadgeCount;
    public string? BadgeText => int.TryParse(_badge, out int n) && n > 0 ? (n > 99 ? "99+" : n.ToString()) : null;

    /// <summary>Selo de qualquer tipo (sobreposição da taskbar ou da plataforma de notificações).</summary>
    public bool HasAnyBadge => HasOverlay || _badge is not null;

    public string ToolTip
    {
        get
        {
            string text = _windows.Count == 1 && !string.IsNullOrWhiteSpace(_windows[0].Title)
                ? _windows[0].Title
                : _windows.Count > 1 ? $"{Name} — {_windows.Count} janelas" : Name;
            if (OverlayDescription is { } overlay)
                text += "\n" + overlay;
            if (HasBadgeCount)
                text += $"\nNotificações: {_badge}";
            return text;
        }
    }

    /// <summary>Ícone do app (do atalho/executável); enquanto carrega, o da janela.</summary>
    public ImageSource? Icon
    {
        get
        {
            EnsureShellItem();
            return (_shellItem is { Loaded: true } ? _shellItem.LargeIcon : null)
                   ?? _windows.FirstOrDefault(w => w.Icon is not null)?.Icon;
        }
    }

    public bool CanLaunch => LaunchPath is not null || Aumid is not null || ExePath is not null;

    public int MatchScore(AppIdentity window) => AppIdentity.Match(Aumid, ExePath, window);

    public void Launch()
    {
        string? target = LaunchPath
                         ?? (Aumid is not null ? @"shell:AppsFolder\" + Aumid : null)
                         ?? ExePath;
        if (target is null)
            return;

        try
        {
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao abrir {Name} ({target})", ex);
        }
    }

    /// <summary>Clique: abre, traz para frente ou minimiza (como a taskbar).</summary>
    public void Activate()
    {
        if (_windows.Count == 0)
        {
            Launch();
            return;
        }

        var window = _windows.FirstOrDefault(w => w.State == ApplicationWindow.WindowState.Active) ?? _windows[0];
        if (window.State == ApplicationWindow.WindowState.Active && window.CanMinimize)
            window.Minimize();
        else
            window.BringToFront();
    }

    /// <summary>Traz a janela para a frente (sem minimizar se já estiver em foco); abre o app se não houver.</summary>
    public void Show()
    {
        if (_windows.Count == 0)
            Launch();
        else
            (_windows.FirstOrDefault(w => w.State == ApplicationWindow.WindowState.Active) ?? _windows[0]).BringToFront();
    }

    internal void SetWindows(IReadOnlyList<ApplicationWindow> windows)
    {
        bool hadIconFromWindow = _shellItem is not { Loaded: true };

        for (int i = _windows.Count - 1; i >= 0; i--)
        {
            if (!windows.Contains(_windows[i]))
            {
                _windows[i].PropertyChanged -= Window_PropertyChanged;
                _windows.RemoveAt(i);
            }
        }

        foreach (var window in windows)
        {
            if (!_windows.Contains(window))
            {
                window.PropertyChanged += Window_PropertyChanged;
                _windows.Add(window);
            }
        }

        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsFlashing));
        RaiseOverlay();
        OnPropertyChanged(nameof(ToolTip));
        if (hadIconFromWindow)
            OnPropertyChanged(nameof(Icon));
    }

    private void Window_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ApplicationWindow.State):
                OnPropertyChanged(nameof(IsActive));
                OnPropertyChanged(nameof(IsFlashing));
                break;
            case nameof(ApplicationWindow.Title):
                OnPropertyChanged(nameof(ToolTip));
                break;
            case nameof(ApplicationWindow.Icon):
                OnPropertyChanged(nameof(Icon));
                break;
            case nameof(ApplicationWindow.OverlayIcon):
            case nameof(ApplicationWindow.OverlayIconDescription):
                RaiseOverlay();
                break;
        }
    }

    private void RaiseOverlay()
    {
        OnPropertyChanged(nameof(OverlayIcon));
        OnPropertyChanged(nameof(OverlayDescription));
        OnPropertyChanged(nameof(HasOverlay));
        OnPropertyChanged(nameof(HasAnyBadge));
        OnPropertyChanged(nameof(ToolTip));
    }

    private void EnsureShellItem()
    {
        if (_shellItemTried)
            return;
        _shellItemTried = true;

        string? parsingName = LaunchPath ?? (Aumid is not null && !IsPlainExe(ExePath) ? @"shell:AppsFolder\" + Aumid : ExePath);
        if (parsingName is null || IsFrameHost(parsingName))
            return;

        try
        {
            _shellItem = new ShellItem(parsingName);
            _shellItem.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ShellItem.LargeIcon))
                    OnPropertyChanged(nameof(Icon));
            };
        }
        catch (Exception ex)
        {
            Log.Error($"Sem ícone para {parsingName}", ex);
            _shellItem = null;
        }
    }

    /// <summary>Recarrega o ícone (por exemplo, depois de fixar e ganhar um LaunchPath).</summary>
    internal void ResetIcon()
    {
        _shellItem?.Dispose();
        _shellItem = null;
        _shellItemTried = false;
        OnPropertyChanged(nameof(Icon));
    }

    private static bool IsFrameHost(string path) =>
        path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Executável comum (não de app empacotado nem o host de apps UWP).</summary>
    internal static bool IsPlainExe(string? path) =>
        path is not null && !IsFrameHost(path) &&
        !path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        foreach (var window in _windows)
            window.PropertyChanged -= Window_PropertyChanged;
        _windows.Clear();
        _shellItem?.Dispose();
        _shellItem = null;
    }
}

/// <summary>Pasta de apps: mostra miniaturas de até 4 e abre uma grade ao clicar.</summary>
public sealed class FolderItem : DockItem
{
    private string _name;

    public FolderItem(string name, IEnumerable<AppItem> apps)
    {
        _name = name;
        Apps = new ObservableCollection<AppItem>(apps);
        Apps.CollectionChanged += Apps_CollectionChanged;
        foreach (var app in Apps)
            app.PropertyChanged += App_PropertyChanged;
    }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public ObservableCollection<AppItem> Apps { get; }

    public IReadOnlyList<ImageSource?> PreviewIcons => Apps.Take(4).Select(a => a.Icon).ToList();

    public bool IsRunning => Apps.Any(a => a.IsRunning);
    public bool IsActive => Apps.Any(a => a.IsActive);
    public bool IsFlashing => Apps.Any(a => a.IsFlashing);

    /// <summary>Algum app da pasta tem selo (mensagens não lidas etc.).</summary>
    public bool HasOverlay => Apps.Any(a => a.HasAnyBadge);

    private void Apps_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (AppItem app in e.OldItems)
                app.PropertyChanged -= App_PropertyChanged;
        if (e.NewItems is not null)
            foreach (AppItem app in e.NewItems)
                app.PropertyChanged += App_PropertyChanged;
        RaiseAll();
    }

    private void App_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppItem.Icon) or nameof(AppItem.IsRunning)
            or nameof(AppItem.IsActive) or nameof(AppItem.IsFlashing) or nameof(AppItem.HasAnyBadge))
        {
            RaiseAll();
        }
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(PreviewIcons));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsFlashing));
        OnPropertyChanged(nameof(HasOverlay));
    }
}
