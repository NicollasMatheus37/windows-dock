using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using WindowsDock.Services;

namespace WindowsDock.Flyouts;

/// <summary>CPU, RAM, GPU, disco, rede e apps mais pesados.</summary>
public partial class PerformanceFlyout : Flyout
{
    private readonly IDisposable _details;

    public PerformanceFlyout(PerformanceService performance)
    {
        InitializeComponent();
        DataContext = performance;
        _details = performance.BeginDetails();
        Closed += (_, _) => _details.Dispose();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseSafely();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    private void TaskManager_Click(object sender, RoutedEventArgs e)
    {
        CloseSafely();
        try
        {
            Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao abrir o Gerenciador de Tarefas", ex);
        }
    }
}
