# Windows Dock

Dock personalizada que substitui a barra de tarefas do Windows no monitor principal: Iniciar, janelas abertas, bandeja do sistema e (nas próximas etapas) widgets de mídia, clima, desempenho, agenda e uso do Claude, tudo numa barra de vidro fosco.

Feita em C# + WPF (.NET 8) sobre o [ManagedShell](https://github.com/cairoshell/ManagedShell). A especificação completa está em [docs/SPEC.md](docs/SPEC.md).

## Status

| Etapa | Conteúdo | Status |
| --- | --- | --- |
| 1 | Esqueleto: barra na base, taskbar oculta, Iniciar, janelas abertas e bandeja | ✅ |
| 2 | Visual: vidro fosco, tema claro/escuro, relógio | ✅ |
| 3 | Apps fixados, separadores e pastas | — |
| 4 | Configurações rápidas e mídia | — |
| 5 | Clima e desempenho | — |
| 6 | Google Calendar | — |
| 7 | Uso do Claude | — |
| 8 | Painel de configurações e início com o Windows | — |

## Requisitos

- Windows 10 (19041+) ou Windows 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) para compilar

## Compilar e rodar

```powershell
dotnet build
.\src\WindowsDock\bin\Debug\net8.0-windows10.0.19041.0\WindowsDock.exe
```

Para sair, clique direito na barra → **Sair da dock**. A taskbar do Windows volta na hora.

## Visual

- **Vidro fosco**: desfoque acrílico do DWM (`SetWindowCompositionAttribute`) recortado no formato arredondado da barra e dos pop-ups ([Theming/Glass.cs](src/WindowsDock/Theming/Glass.cs)). Pop-ups e menus usam o mesmo vidro via o estilo `PopupCardStyle` ou o attached property `theming:Glass.IsEnabled`.
- **Tema**: segue o tema claro/escuro do sistema (o mesmo da barra de tarefas) e a cor de destaque do Windows, trocando ao vivo quando você muda nas Configurações ([Theming/ThemeManager.cs](src/WindowsDock/Theming/ThemeManager.cs)). Os pincéis ficam em [Themes/Dock.xaml](src/WindowsDock/Themes/Dock.xaml) e devem ser usados com `DynamicResource`.
- **Relógio**: hora em 24 h e data no formato regional; clique abre a central de notificações do Windows (o pop-up da agenda vem na etapa 6).

Para testar o outro tema sem mudar o Windows:

```powershell
$env:WINDOWSDOCK_THEME = 'light'   # ou 'dark'
.\src\WindowsDock\bin\Debug\net8.0-windows10.0.19041.0\WindowsDock.exe
```

Nesse modo forçado, os ícones de sistema da bandeja (volume, bateria) continuam na cor do tema real do Windows, porque quem os desenha é o próprio Windows.

## Como a taskbar do Windows é ocultada e restaurada

Para a área de trabalho não continuar reservada pela taskbar oculta, a dock liga o "ocultar automaticamente" da taskbar, que é uma configuração persistente do Explorer. Por isso há várias camadas para garantir que ela sempre volte ao estado original:

| Situação | O que acontece |
| --- | --- |
| Saída normal (menu, logoff, desligamento) | A dock restaura a taskbar antes de fechar |
| Exceção não tratada | Registrada no log; a dock restaura e fecha |
| Crash ou "Finalizar tarefa" | Um processo **watchdog** (`WindowsDock.exe --watchdog`) percebe a saída e restaura |
| Dock travada (10 s sem responder) | O watchdog encerra a dock e restaura |
| Dock e watchdog mortos juntos | O estado original fica salvo; a próxima execução da dock ou o comando de emergência abaixo o usam |

**Comando de emergência** — encerra qualquer instância da dock (mesmo travada) e devolve a taskbar:

```powershell
.\src\WindowsDock\bin\Debug\net8.0-windows10.0.19041.0\WindowsDock.exe --restore-taskbar
```

Sem estado salvo, ele deixa a taskbar sempre visível (desliga o "ocultar automaticamente").

Arquivos em `%LOCALAPPDATA%\WindowsDock`:

- `dock.log`: log da dock e do watchdog
- `taskbar-state.txt`: estado original da taskbar; só existe enquanto ela está oculta pela dock

## Limitações conhecidas

- "Ocultar automaticamente" é global no Windows: com vários monitores, as taskbars dos monitores secundários ficam em modo de ocultar automaticamente enquanto a dock roda.
- Por enquanto há um botão por janela; o agrupamento por app vem com os apps fixados (etapa 3).
- O recorte arredondado do vidro é feito por região de janela, que não tem antisserrilhamento: em telas com pouca escala os cantos podem ficar levemente serrilhados.

## Estrutura

```
src/WindowsDock/
  Program.cs              ponto de entrada: dock, --watchdog, --restore-taskbar
  App.xaml(.cs)           ciclo de vida, ManagedShell, tratamento de erros
  DockWindow.xaml(.cs)    a barra (AppBar do ManagedShell)
  Shell/
    TaskbarController.cs  oculta/restaura a taskbar do Explorer
    Watchdog.cs           processo vigia
    Native.cs             P/Invoke
  Theming/
    ThemeManager.cs       tema claro/escuro e cor de destaque do Windows
    Glass.cs              vidro fosco (acrílico) recortado em cantos arredondados
  Themes/Dock.xaml        pincéis e estilos (botões, menus, tooltips, pop-ups)
docs/SPEC.md              especificação
```
