using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using ManagedShell.WindowsTasks;

namespace WindowsDock.Dock;

/// <summary>
/// Os itens da dock: o layout fixado (apps, separadores, pastas — na ordem escolhida)
/// seguido dos apps abertos que não estão fixados. Junta cada janela aberta ao app dela.
/// </summary>
public sealed class DockModel
{
    private readonly ICollectionView _windowsView;
    private readonly List<DockItem> _pinned = new();
    private readonly List<AppItem> _unpinned = new();
    private readonly HashSet<IntPtr> _knownWindows = new();
    private readonly DispatcherTimer _saveTimer;

    /// <summary>O que a barra mostra.</summary>
    public ObservableCollection<DockItem> Items { get; } = new();

    /// <summary>Todos os apps da barra, inclusive os de dentro das pastas.</summary>
    public IEnumerable<AppItem> AllApps() => Items.SelectMany(item => item switch
    {
        AppItem app => new[] { app },
        FolderItem folder => folder.Apps.ToArray(),
        _ => Array.Empty<AppItem>(),
    });

    /// <summary>Uma pasta deixou de existir (esvaziada ou desfeita).</summary>
    public event EventHandler<FolderItem>? FolderRemoved;

    public DockModel(ICollectionView windowsView)
    {
        _windowsView = windowsView;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveNow();
        };

        LoadLayout();
        _windowsView.CollectionChanged += (_, _) => SyncWindows();
        Rebuild();
        SyncWindows();
    }

    public IEnumerable<FolderItem> Folders => _pinned.OfType<FolderItem>();

    public bool IsPinnedTopLevel(DockItem item) => _pinned.Contains(item);

    // ── Layout ──────────────────────────────────────────────────────────────

    private void LoadLayout()
    {
        var config = DockConfig.Load();
        if (config is null)
        {
            _pinned.AddRange(Shortcuts.ImportTaskbarPins());
            SaveNow();
            return;
        }

        foreach (var item in config.Items.Select(i => i.ToItem()).OfType<DockItem>())
            _pinned.Add(item);
        Log.Info($"Layout carregado: {_pinned.Count} itens");
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveNow()
    {
        try
        {
            new DockConfig { Items = _pinned.Select(ItemConfig.From).ToList() }.Save();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao salvar dock.json", ex);
        }
    }

    /// <summary>Depois de qualquer mudança no layout.</summary>
    private void Commit()
    {
        CleanupFolders();
        Rebuild();
        SyncWindows();
        ScheduleSave();
    }

    private void Rebuild()
    {
        var desired = new List<DockItem>(_pinned.Count + _unpinned.Count);
        desired.AddRange(_pinned);
        desired.AddRange(_unpinned);
        SyncCollection(Items, desired);
    }

    /// <summary>Pastas vazias somem; pastas com um app só viram o próprio app.</summary>
    private void CleanupFolders()
    {
        for (int i = _pinned.Count - 1; i >= 0; i--)
        {
            if (_pinned[i] is not FolderItem folder || folder.Apps.Count > 1)
                continue;

            if (folder.Apps.Count == 1)
            {
                var app = folder.Apps[0];
                folder.Apps.Clear();
                _pinned[i] = app;
            }
            else
            {
                _pinned.RemoveAt(i);
            }
            FolderRemoved?.Invoke(this, folder);
        }
    }

    // ── Janelas abertas ─────────────────────────────────────────────────────

    private IEnumerable<AppItem> AllPinnedApps() =>
        _pinned.SelectMany(i => i switch
        {
            AppItem app => new[] { app },
            FolderItem folder => folder.Apps.ToArray(),
            _ => Array.Empty<AppItem>(),
        });

    private List<ApplicationWindow> VisibleWindows()
    {
        var result = new List<ApplicationWindow>();
        foreach (var entry in _windowsView)
        {
            if (entry is ApplicationWindow window)
                result.Add(window);
            else if (entry is CollectionViewGroup group)
                result.AddRange(group.Items.OfType<ApplicationWindow>());
        }
        return result;
    }

    public void SyncWindows()
    {
        var windows = VisibleWindows();
        var pinnedApps = AllPinnedApps().ToList();
        var assigned = pinnedApps.ToDictionary(a => a, _ => new List<ApplicationWindow>());
        var groups = new Dictionary<string, List<ApplicationWindow>>();

        foreach (var window in windows)
        {
            var identity = AppIdentity.For(window);

            AppItem? best = null;
            int bestScore = 0;
            foreach (var app in pinnedApps)
            {
                int score = app.MatchScore(identity);
                if (score > bestScore)
                {
                    best = app;
                    bestScore = score;
                }
            }

            if (best is not null)
                assigned[best].Add(window);
            else
                (groups.TryGetValue(identity.Key, out var list) ? list : groups[identity.Key] = new()).Add(window);
        }

        foreach (var (app, list) in assigned)
            app.SetWindows(list);

        // Apps abertos não fixados: mantém a ordem de chegada.
        for (int i = _unpinned.Count - 1; i >= 0; i--)
        {
            var app = _unpinned[i];
            if (groups.Remove(app.GroupKey, out var list))
            {
                app.SetWindows(list);
            }
            else
            {
                _unpinned.RemoveAt(i);
                app.Dispose();
            }
        }

        foreach (var list in groups.Values)
        {
            var first = list[0];
            var identity = AppIdentity.For(first);
            string name = !string.IsNullOrWhiteSpace(first.WinFileDescription) ? first.WinFileDescription : first.Title;
            var app = new AppItem(name, identity.Aumid, identity.ExePath, launchPath: null, isPinned: false);
            app.SetWindows(list);
            _unpinned.Add(app);
        }

        // Esquece o cache de identidade de janelas que fecharam.
        var current = windows.Select(w => w.Handle).ToHashSet();
        foreach (var handle in _knownWindows.Where(h => !current.Contains(h)).ToList())
        {
            AppIdentity.Forget(handle);
            _knownWindows.Remove(handle);
        }
        _knownWindows.UnionWith(current);

        Rebuild();
    }

    // ── Operações ───────────────────────────────────────────────────────────

    public static bool CanPin(AppItem app) =>
        app.LaunchPath is not null || app.Aumid is not null || AppItem.IsPlainExe(app.ExePath);

    public void Pin(AppItem app)
    {
        if (app.IsPinned || !CanPin(app))
            return;
        Remove(app);
        MakePinned(app);
        _pinned.Add(app);
        Commit();
    }

    public void Unpin(AppItem app)
    {
        Remove(app);
        app.IsPinned = false;
        app.Dispose();
        Commit();
    }

    public void AddSeparatorAfter(DockItem item)
    {
        int index = _pinned.IndexOf(item);
        _pinned.Insert(index < 0 ? _pinned.Count : index + 1, new SeparatorItem());
        Commit();
    }

    public void RemoveSeparator(SeparatorItem separator)
    {
        _pinned.Remove(separator);
        Commit();
    }

    public void RenameFolder(FolderItem folder, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == folder.Name)
            return;
        folder.Name = name;
        ScheduleSave();
    }

    /// <summary>Desfaz a pasta: os apps voltam para a barra no lugar dela.</summary>
    public void DissolveFolder(FolderItem folder)
    {
        int index = _pinned.IndexOf(folder);
        if (index < 0)
            return;
        var apps = folder.Apps.ToList();
        folder.Apps.Clear();
        _pinned.RemoveAt(index);
        _pinned.InsertRange(index, apps);
        FolderRemoved?.Invoke(this, folder);
        Commit();
    }

    /// <summary>Solta um item na barra, antes ou depois de outro (fixando-o, se preciso).</summary>
    public void MoveToBar(DockItem dragged, DockItem? anchor, DropHint hint)
    {
        if (ReferenceEquals(dragged, anchor))
            return;
        if (dragged is AppItem app && !app.IsPinned && !CanPin(app))
            return;

        Remove(dragged);
        if (dragged is AppItem pinnedApp)
            MakePinned(pinnedApp);

        int index = anchor is not null && _pinned.IndexOf(anchor) is int i and >= 0
            ? i + (hint == DropHint.After ? 1 : 0)
            : _pinned.Count;
        _pinned.Insert(index, dragged);
        Commit();
    }

    /// <summary>Solta um app sobre outro (cria pasta) ou sobre uma pasta (entra nela).</summary>
    public void DropInto(AppItem dragged, DockItem target)
    {
        if (ReferenceEquals(dragged, target) || (!dragged.IsPinned && !CanPin(dragged)))
            return;

        switch (target)
        {
            case FolderItem folder when !folder.Apps.Contains(dragged):
                Remove(dragged);
                MakePinned(dragged);
                folder.Apps.Add(dragged);
                break;

            case AppItem other:
                if (!other.IsPinned)
                {
                    if (!CanPin(other))
                        return;
                    Remove(other);
                    MakePinned(other);
                    _pinned.Add(other);
                }

                int index = _pinned.IndexOf(other);
                if (index < 0)
                    return; // o alvo está dentro de uma pasta: não cria pasta dentro de pasta

                Remove(dragged);
                MakePinned(dragged);
                index = _pinned.IndexOf(other);
                _pinned[index] = new FolderItem("Nova pasta", new[] { other, dragged });
                break;

            default:
                return;
        }

        Commit();
    }

    /// <summary>Move um app para dentro de uma pasta, numa posição.</summary>
    public void MoveIntoFolder(AppItem dragged, FolderItem folder, AppItem? anchor, DropHint hint)
    {
        if (ReferenceEquals(dragged, anchor) || (!dragged.IsPinned && !CanPin(dragged)))
            return;

        Remove(dragged);
        MakePinned(dragged);
        int index = anchor is not null && folder.Apps.IndexOf(anchor) is int i and >= 0
            ? i + (hint == DropHint.After ? 1 : 0)
            : folder.Apps.Count;
        folder.Apps.Insert(index, dragged);
        Commit();
    }

    private void Remove(DockItem item)
    {
        if (_pinned.Remove(item))
            return;
        if (item is AppItem app)
        {
            if (_unpinned.Remove(app))
                return;
            foreach (var folder in Folders)
            {
                if (folder.Apps.Remove(app))
                    return;
            }
        }
    }

    private static void MakePinned(AppItem app)
    {
        if (app.IsPinned)
            return;
        app.IsPinned = true;
        app.LaunchPath ??= Shortcuts.AppsFolderPath(app.Aumid)
                           ?? (AppItem.IsPlainExe(app.ExePath) ? app.ExePath : null);
        app.ResetIcon();
    }

    // ── Utilitário ──────────────────────────────────────────────────────────

    /// <summary>Faz a coleção virar a lista desejada com o mínimo de mudanças.</summary>
    private static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> desired) where T : class
    {
        var wanted = new HashSet<T>(desired, ReferenceEqualityComparer.Instance as IEqualityComparer<T>);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(target[i]))
                target.RemoveAt(i);
        }

        for (int i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i]))
                continue;

            int current = -1;
            for (int j = i + 1; j < target.Count; j++)
            {
                if (ReferenceEquals(target[j], desired[i]))
                {
                    current = j;
                    break;
                }
            }

            if (current >= 0)
                target.Move(current, i);
            else
                target.Insert(i, desired[i]);
        }
    }
}
