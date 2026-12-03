using System.Windows.Controls.Primitives;

namespace WindowsDock.Controls;

/// <summary>
/// Interruptor que não muda sozinho ao ser clicado: o estado vem do sistema (binding
/// OneWay) e o clique só pede a mudança. Assim o binding não é sobrescrito.
/// </summary>
public sealed class SwitchButton : ToggleButton
{
    protected override void OnToggle()
    {
    }
}
