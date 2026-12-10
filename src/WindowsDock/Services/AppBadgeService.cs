using System.IO;
using System.Windows.Threading;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace WindowsDock.Services;

/// <summary>
/// Selos dos apps da Store (BadgeNotification), como o número de mensagens não lidas do WhatsApp.
/// Esses apps não usam o SetOverlayIcon da taskbar: o selo vai para a plataforma de notificações do
/// Windows, que o guarda em %LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db. Não há
/// API pública para ler selos de outros apps, então a dock lê esse banco (só leitura, sem manter o
/// arquivo aberto) quando ele muda e, por garantia, a cada minuto.
/// </summary>
public sealed class AppBadgeService : IDisposable
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Notifications");
    private static readonly string DatabasePath = Path.Combine(Folder, "wpndatabase.db");

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounce;
    private readonly DispatcherTimer _poll;
    private readonly FileSystemWatcher? _watcher;
    private int _reading;
    private bool _loggedFailure;

    /// <summary>Selo atual por AUMID (sem diferenciar maiúsculas): número ou nome do glifo.</summary>
    public IReadOnlyDictionary<string, string> Badges { get; private set; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public event EventHandler? Changed;

    public AppBadgeService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _debounce = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(600) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Refresh();
        };
        _poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMinutes(1) };
        _poll.Tick += (_, _) => Refresh();

        try
        {
            if (Directory.Exists(Folder))
            {
                _watcher = new FileSystemWatcher(Folder, "wpndatabase.db*")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                };
                _watcher.Changed += (_, _) => _dispatcher.BeginInvoke(RestartDebounce);
                _watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Selos: não foi possível vigiar o banco de notificações", ex);
        }

        _poll.Start();
        Refresh();
    }

    private void RestartDebounce()
    {
        _debounce.Stop();
        _debounce.Start();
    }

    public void Refresh()
    {
        if (Interlocked.Exchange(ref _reading, 1) == 1)
            return;

        Task.Run(() =>
        {
            try
            {
                var badges = Read();
                _dispatcher.BeginInvoke(() => Apply(badges));
            }
            catch (Exception ex)
            {
                if (!_loggedFailure)
                {
                    _loggedFailure = true;
                    Log.Error("Selos: falha ao ler o banco de notificações", ex);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _reading, 0);
            }
        });
    }

    private void Apply(Dictionary<string, string> badges)
    {
        bool same = badges.Count == Badges.Count &&
                    badges.All(b => Badges.TryGetValue(b.Key, out var v) && v == b.Value);
        if (same)
            return;

        Badges = badges;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Dictionary<string, string> Read()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(DatabasePath))
            return result;

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false, // não segura o arquivo do Windows entre leituras
        };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT h.PrimaryId, n.Payload, n.ExpiryTime
            FROM Notification n JOIN NotificationHandler h ON h.RecordId = n.HandlerId
            WHERE n.Type = 'badge'
            ORDER BY n.ArrivalTime
            """;
        long now = DateTime.UtcNow.ToFileTimeUtc();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1))
                continue;
            long expiry = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
            if (expiry > 0 && expiry < now)
                continue;

            string aumid = reader.GetString(0);
            string? value = ParseValue(reader.GetFieldValue<byte[]>(1));
            if (value is null)
                result.Remove(aumid);
            else
                result[aumid] = value; // a mais recente vence (ORDER BY ArrivalTime)
        }
        return result;
    }

    /// <summary>Valor de &lt;badge value="..."/&gt;; null quando não há selo ("none", "0" ou vazio).</summary>
    private static string? ParseValue(byte[] payload)
    {
        try
        {
            string xml = System.Text.Encoding.UTF8.GetString(payload).TrimEnd('\0');
            string? value = XElement.Parse(xml).Attribute("value")?.Value?.Trim();
            return string.IsNullOrEmpty(value) || value is "0" || value.Equals("none", StringComparison.OrdinalIgnoreCase)
                ? null
                : value;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce.Stop();
        _poll.Stop();
    }
}
