using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using WindowsDock.Shell;

namespace WindowsDock.Theming;

/// <summary>
/// Vidro fosco (acrílico) para uma <see cref="Border"/>: liga o desfoque acrílico do DWM na
/// janela que contém a borda e recorta a janela no retângulo arredondado da borda, para o
/// desfoque não vazar para margens e cantos.
///
/// Uso em XAML: <c>theming:Glass.IsEnabled="True"</c> numa Border com CornerRadius. A janela
/// precisa ser transparente (AllowsTransparency=True), como a dock e os pop-ups.
/// </summary>
public static class Glass
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(Glass), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static readonly List<WeakReference<Border>> Tracked = new();

    static Glass()
    {
        ThemeManager.Changed += (_, _) =>
        {
            Tracked.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var weak in Tracked)
            {
                if (weak.TryGetTarget(out var border))
                    Apply(border);
            }
        };
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border || e.NewValue is not true)
            return;

        Tracked.Add(new WeakReference<Border>(border));
        border.SizeChanged += (_, _) => Apply(border);
        border.Loaded += (_, _) => Apply(border);
        // Pop-ups e menus ganham uma janela nova a cada abertura.
        PresentationSource.AddSourceChangedHandler(border, (_, _) =>
            border.Dispatcher.BeginInvoke(() => Apply(border)));
    }

    private static void Apply(Border border)
    {
        if (!border.IsLoaded || border.ActualWidth <= 0 ||
            PresentationSource.FromVisual(border) is not HwndSource source ||
            source.RootVisual is not Visual root || source.CompositionTarget is null)
        {
            return;
        }

        try
        {
            Matrix toDevice = source.CompositionTarget.TransformToDevice;
            Rect bounds = border.TransformToAncestor(root)
                .TransformBounds(new Rect(0, 0, border.ActualWidth, border.ActualHeight));

            int left = (int)Math.Round(bounds.Left * toDevice.M11);
            int top = (int)Math.Round(bounds.Top * toDevice.M22);
            int right = (int)Math.Round(bounds.Right * toDevice.M11);
            int bottom = (int)Math.Round(bounds.Bottom * toDevice.M22);
            int diameter = (int)Math.Round(border.CornerRadius.TopLeft * 2 * toDevice.M11);

            EnableAcrylic(source.Handle, ThemeManager.GlassTint);

            // Após SetWindowRgn com sucesso, a região pertence ao sistema.
            IntPtr region = Native.CreateRoundRectRgn(left, top, right + 1, bottom + 1, diameter, diameter);
            if (Native.SetWindowRgn(source.Handle, region, true) == 0)
                Native.DeleteObject(region);
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao aplicar o vidro fosco", ex);
        }
    }

    private static void EnableAcrylic(IntPtr hwnd, Color tint)
    {
        var accent = new Native.AccentPolicy
        {
            AccentState = Native.AccentState.EnableAcrylicBlurBehind,
            GradientColor = (uint)(tint.A << 24 | tint.B << 16 | tint.G << 8 | tint.R),
        };

        int size = Marshal.SizeOf<Native.AccentPolicy>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new Native.WindowCompositionAttributeData
            {
                Attribute = Native.WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size,
            };
            Native.SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }
}
