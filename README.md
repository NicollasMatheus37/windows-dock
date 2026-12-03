# Windows Dock

Dock personalizada que substitui a barra de tarefas do Windows no monitor principal: Iniciar, janelas abertas, bandeja do sistema e (nas próximas etapas) widgets de mídia, clima, desempenho, agenda e uso do Claude, tudo numa barra de vidro fosco.

Feita em C# + WPF (.NET 8) sobre o [ManagedShell](https://github.com/cairoshell/ManagedShell). A especificação completa está em [docs/SPEC.md](docs/SPEC.md).

## Status

| Etapa | Conteúdo | Status |
| --- | --- | --- |
| 1 | Esqueleto: barra na base, taskbar oculta, Iniciar, janelas abertas e bandeja | ✅ |
| 2 | Visual: vidro fosco, tema claro/escuro, relógio | — |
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
  Themes/Dock.xaml        estilos
docs/SPEC.md              especificação
```
