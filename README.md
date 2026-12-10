# Windows Dock

Dock personalizada que substitui a barra de tarefas do Windows no monitor principal: Iniciar, janelas abertas, bandeja do sistema e widgets de mídia, clima, desempenho, agenda e uso do Claude, tudo numa barra de vidro fosco.

Feita em C# + WPF (.NET 8) sobre o [ManagedShell](https://github.com/cairoshell/ManagedShell). A especificação completa está em [docs/SPEC.md](docs/SPEC.md).

## Status

| Etapa | Conteúdo | Status |
| --- | --- | --- |
| 1 | Esqueleto: barra na base, taskbar oculta, Iniciar, janelas abertas e bandeja | ✅ |
| 2 | Visual: vidro fosco, tema claro/escuro, relógio | ✅ |
| 3 | Apps fixados, separadores e pastas | ✅ |
| 4 | Configurações rápidas e mídia | ✅ |
| 5 | Clima e desempenho | ✅ |
| 6 | Google Calendar | ✅ |
| 7 | Uso do Claude | ✅ |
| 8 | Painel de configurações e início com o Windows | ✅ |

## Requisitos

- Windows 10 (19041+) ou Windows 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) para compilar

## Compilar e rodar

```powershell
dotnet build
.\src\WindowsDock\bin\Debug\net8.0-windows10.0.19041.0\WindowsDock.exe
```

Clique direito na barra → **Configurações da dock…** abre o painel de configurações; **Sair da dock** fecha a dock e a taskbar do Windows volta na hora.

## Instalar (uso diário)

Para usar a dock no dia a dia, instale a versão Release numa pasta fixa:

```powershell
.\scripts\install.ps1
```

O script compila em Release (`artifacts\publish`), encerra a dock que estiver rodando (Debug ou instalada), copia para `%LOCALAPPDATA%\Programs\WindowsDock`, aponta o **início com o Windows** para o executável instalado e abre a dock. Sem administrador.

- **Atualizar** depois de mudar o código: rode o mesmo comando de novo.
- **Outra pasta**: `.\scripts\install.ps1 -InstallDir D:\Apps\WindowsDock`. `-NoStart` instala sem abrir.
- **Desinstalar**: `.\scripts\install.ps1 -Uninstall` fecha a dock, devolve a taskbar, remove o início com o Windows e apaga a pasta de instalação.

Preferências, layout, logins e log ficam em `%LOCALAPPDATA%\WindowsDock` e são os mesmos para a versão instalada e a de Debug; nem atualizar nem desinstalar apaga essa pasta. Feche a instalada antes de testar a build de Debug.

**Rode o script num PowerShell aberto pelo menu Iniciar**, não pelo terminal do app Claude. O app Claude é um pacote MSIX: o que os processos dele gravam no `HKCU` e em pastas novas do `AppData` vai para a cópia privada do pacote (`%LOCALAPPDATA%\Packages\Claude_…\LocalCache`). O início com o Windows nunca chegaria ao registro real, e o layout da dock aberta por ali ficaria nessa cópia. O script confere a gravação pelo WMI e para com um aviso nesse caso. Rodando fora dele, se `%LOCALAPPDATA%\WindowsDock` ainda não tiver layout, o script traz layout, preferências, atalhos e o login do claude.ai que tenham ficado na cópia do pacote. O login do Google fica no Gerenciador de Credenciais e não é afetado.

Se a barra abrir estreita num canto (o Explorer ainda acomodando a taskbar logo após o logon ou uma troca de versão), a dock percebe em até 5 s e recalcula a posição sozinha.

## Configurações da dock

| Seção | O que dá para mudar |
| --- | --- |
| Geral | **Iniciar com o Windows**. Vem ligado na primeira execução (padrão da especificação); depois vale o que você escolher. |
| Aparência | Tema: **Windows** (segue o sistema), **Claro** ou **Escuro**. A cor de destaque vem sempre do Windows. |
| Widgets na barra | Mostrar/ocultar mídia, clima, desempenho, uso do Claude e próximo evento da agenda. Oculto, o uso do Claude nem é consultado. |
| Clima | Local atual e **Alterar…**, que abre a escolha do local. |
| Contas | Google Agenda (conectar/desconectar) e claude.ai (entrar/sair). |
| Sobre | Versão, pasta de dados e **Sair da dock**. |

Tudo é aplicado na hora e salvo em `%LOCALAPPDATA%\WindowsDock\settings.json`.

**Início com o Windows**: a dock se registra na chave `Run` do usuário (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, valor `WindowsDock`), sem precisar de administrador, apontando para o executável que estava rodando quando a opção foi ligada. No logon ela recebe `--autostart` e espera a taskbar do Explorer existir antes de ocultá-la. Se você mover ou recompilar a dock em outra pasta, o painel avisa que o registro aponta para outro executável: desligue e ligue de novo.

## Visual

- **Vidro fosco**: desfoque acrílico do DWM (`SetWindowCompositionAttribute`) recortado no formato da barra (retangular, de ponta a ponta) e dos pop-ups (arredondados) ([Theming/Glass.cs](src/WindowsDock/Theming/Glass.cs)). Pop-ups e menus usam o mesmo vidro via o estilo `PopupCardStyle` ou o attached property `theming:Glass.IsEnabled`.
- **Tema**: segue o tema claro/escuro do sistema (o mesmo da barra de tarefas) e a cor de destaque do Windows, trocando ao vivo quando você muda nas Configurações ([Theming/ThemeManager.cs](src/WindowsDock/Theming/ThemeManager.cs)). Os pincéis ficam em [Themes/Dock.xaml](src/WindowsDock/Themes/Dock.xaml) e devem ser usados com `DynamicResource`.
- **Relógio**: hora em 24 h e data no formato regional; o clique abre o pop-up da agenda.

O tema também pode ser forçado pelo painel (**Aparência**). Para testar sem mexer em nada salvo, a variável abaixo tem prioridade:

```powershell
$env:WINDOWSDOCK_THEME = 'light'   # ou 'dark'
.\src\WindowsDock\bin\Debug\net8.0-windows10.0.19041.0\WindowsDock.exe
```

Nesse modo forçado, os ícones de sistema da bandeja (volume, bateria) continuam na cor do tema real do Windows, porque quem os desenha é o próprio Windows.

## Apps fixados, separadores e pastas

- **Primeira execução**: os apps fixados na taskbar do Windows são importados na ordem em que foram fixados. Os atalhos são copiados para `%LOCALAPPDATA%\WindowsDock\Atalhos`, porque o Windows apaga os originais quando um app é desafixado da taskbar dele.
- **Fixados primeiro**: os apps fixados aparecem sempre, na ordem escolhida. Apps abertos que não estão fixados vêm depois deles.
- **Indicadores**: um traço pequeno sob o ícone indica app aberto; um traço maior, na cor de destaque, indica a janela em foco.
- **Selos**: há dois tipos, como na taskbar do Windows:
  - **Apps da Store** (WhatsApp, por exemplo) mandam o selo para a plataforma de notificações do Windows. A dock lê esses selos do banco de notificações (`%LOCALAPPDATA%\Microsoft\Windows\Notifications\wpndatabase.db`, só leitura) quando ele muda e a cada minuto. Números aparecem numa pílula vermelha no canto superior direito do ícone (até 99+), e a dica mostra "Notificações: N". Selos de status (ocupado, alerta etc.) aparecem como um ponto vermelho. Não há API pública para isso; se uma atualização do Windows mudar o banco, os selos param de aparecer e o resto da dock segue normal.
  - **Apps de desktop** (Discord, Teams etc.) põem um ícone no canto do botão da taskbar (`SetOverlayIcon`). Ele aparece no canto inferior direito do ícone, e a descrição dele entra na dica. A dock só recebe esses ícones depois que ela abriu: um app que já estava com selo só aparece com ele quando o selo mudar.
  - Numa pasta, um ponto na cor de destaque indica que algum app dentro dela tem selo.
- **Cliques**:
  - Clique abre o app, ou traz a janela para a frente. Se o app tem várias janelas, mostra a lista delas.
  - Clique do meio abre uma nova instância.
  - Clique direito abre o menu: Fixar/Desafixar, Adicionar separador, Fechar janela(s).
- **Arrastar**:
  - Arrastar um ícone reordena a barra.
  - Soltar um app no meio de outro cria uma pasta.
  - Soltar sobre uma pasta adiciona o app a ela.
- **Separadores**: são adicionados pelo menu de clique direito e podem ser arrastados como os outros itens.
- **Pastas**:
  - O ícone mostra miniaturas de até 4 apps e o traço de aberto se algum app dentro dela estiver aberto.
  - O clique abre um pop-up de vidro com a grade de apps e o botão **Renomear**.
  - Arrastar um app para fora o tira da pasta. Uma pasta com um só app volta a ser esse app.
- **Identificação das janelas**: cada janela é ligada a um app pelo AppUserModelID (apps da Store, PWAs do Chrome/Edge, apps que definem o próprio ID). Na falta dele, a ligação é feita pelo executável. Assim, o Chrome e um PWA do YouTube aparecem como ícones separados.

O layout fica em `%LOCALAPPDATA%\WindowsDock\dock.json`. Para reimportar os fixados da taskbar, feche a dock e apague esse arquivo.

## Mídia

- **Na barra**: capa, título e artista do que está tocando, com os botões anterior, reproduzir/pausar e próxima. O widget some quando nada está tocando.
- **Fonte**: os controles de mídia do Windows (`GlobalSystemMediaTransportControlsSessionManager`), os mesmos do pop-up de volume. Funciona com Spotify, navegadores, Media Player etc.
- **Clique na capa**: traz o player para a frente, ou o abre se não estiver aberto.

## Clima

- **Na barra**: ícone, temperatura em °C e cidade. Atualiza a cada 15 minutos.
- **Dados**: [Open-Meteo](https://open-meteo.com/), gratuito e sem chave.
- **Local**: pela localização do Windows (o nome da cidade vem do [Nominatim](https://nominatim.org/), do OpenStreetMap) ou por uma cidade fixa. Para trocar, clique no nome da cidade no pop-up e busque outra, ou escolha **Usar minha localização**. Se o acesso à localização estiver negado, o pop-up já abre na busca.
- **Pop-up**: condição atual (sensação, umidade, vento), as próximas 8 horas e os próximos 7 dias com mínima, máxima e chance de chuva.

## Desempenho

- **Na barra**: uso de CPU e RAM em %, atualizado a cada 2 segundos.
- **Pop-up**:
  - CPU, memória, GPU e disco, cada um com barra e linha de detalhe (frequência, "14,0 de 16 GB", memória da GPU, espaço usado no C:).
  - Velocidade da rede ↓↑.
  - Os 3 apps mais pesados em CPU, com ícone e memória. Processos do Windows ficam de fora.
  - Botão **Abrir Gerenciador de Tarefas**.
- **Fonte**: os contadores de desempenho do Windows (PDH), os mesmos do Gerenciador de Tarefas. GPU, disco, rede e processos só são medidos enquanto o pop-up está aberto.

## Google Agenda

- **Na barra**: ao lado do relógio, o evento em andamento ou o próximo de hoje, com a cor da agenda e "Agora · até 15:00", "em 25 min" ou "às 15:00". Eventos de dia todo não aparecem na barra.
- **Pop-up** (clique no relógio):
  - Eventos do dia, com os de dia todo primeiro. Os que já terminaram ficam apagados.
  - Setas (ou ← →) mudam o dia; **Hoje** volta.
  - Clicar num evento o abre no Google Agenda. **Entrar** abre o link da reunião (Meet etc.).
  - No **⋯**: central de notificações do Windows, trocar a credencial e desconectar a conta.
- **Dados**: Google Calendar API, somente leitura, das agendas marcadas como visíveis no Google Agenda. Eventos recusados ficam de fora. Atualiza a cada 5 minutos.
- **Segurança**: a credencial do app e o token de acesso ficam no Gerenciador de Credenciais do Windows (WindowsDock:GoogleClient e WindowsDock:GoogleToken), não em arquivo.

### Criar a credencial no Google Cloud (uma vez só, gratuita)

1. Acesse o [Google Cloud Console](https://console.cloud.google.com/) e crie um projeto (ex.: "Windows Dock").
2. Ative a [Google Calendar API](https://console.cloud.google.com/apis/library/calendar-json.googleapis.com) no projeto.
3. Abra o [Google Auth Platform](https://console.cloud.google.com/auth/overview) e clique em **Começar**: nome do app (ex.: "Windows Dock"), seu e-mail de suporte, público **Externo** e seu e-mail de contato.
4. Em **Público**, escolha uma das opções:
   - **Mais simples**: em **Usuários de teste**, adicione o seu Gmail. Em modo "Teste", o Google derruba o acesso a cada 7 dias; a dock avisa "A conexão com o Google expirou" e basta conectar de novo.
   - **Sem reconectar toda semana**: clique em **Publicar app** (status "Em produção"). O Google exige antes, em **Branding**, uma página inicial e uma política de privacidade públicas (um gist público serve).
   - Nos dois casos o Google mostra o aviso "O Google não verificou este app" ao conectar: clique em **Avançado** → **Acessar …**. O app é seu e só você o usa.
5. Em **Clientes**, clique em **Criar cliente**, escolha o tipo **App para computador** e, depois de criar, baixe o JSON (client_secret_….json).
6. Na dock: clique no relógio → **Escolher arquivo JSON…** → **Conectar com o Google**, e permita o acesso no navegador **marcando a caixa da agenda** (o Google deixa desmarcar cada permissão; sem ela a dock pede para conectar de novo).

Depois de importado, o JSON pode ser apagado. Se guardá-lo dentro do projeto, use a pasta `.secret/`, que o git ignora. Para trocar de conta, use **⋯ → Desconectar conta** e conecte de novo.

## Uso do Claude

- **Na barra**: ícone do app do Claude e o uso do plano Pro/Max: **5 h** (sessão atual) e **Sem.** (semana, todos os modelos).
- **Pop-up**: barras da sessão de 5 horas e da semana (e dos limites semanais por modelo, quando o plano tem), cada uma com o horário de renovação; o plano; botão **Abrir o Claude** (traz o app para a frente, abre-o ou, sem o app, abre o claude.ai). No **⋯**: ver no claude.ai, entrar com outra conta e sair.
- **Login**: **Entrar no claude.ai** abre o site numa janela da dock (WebView2). O login fica só no perfil da dock, em %LOCALAPPDATA%\WindowsDock\WebView2, e a janela fecha sozinha ao terminar.
- **Dados**: não há API oficial. A dock lê o mesmo endpoint da página claude.ai/settings/usage por um WebView2 oculto, a cada 5 minutos (e ao abrir o pop-up). Se o site mudar ou cair, o widget mostra "indisponível" e o resto da dock segue normal.

## Configurações rápidas

O botão ao lado da bandeja mostra os ícones de rede, volume e bateria. Os ícones equivalentes do Windows são escondidos da bandeja para não aparecerem duas vezes. Rolar a rodinha do mouse sobre o botão muda o volume; clicar abre o pop-up.

| Item | Como funciona |
| --- | --- |
| Wi-Fi | Liga/desliga o rádio. A seta abre a lista de redes, onde dá para conectar (pedindo a senha quando a rede não está salva) e desconectar. |
| Bluetooth | Liga/desliga o rádio. A seta lista os dispositivos pareados; conectar e desconectar abre as Configurações, porque o Windows não oferece API para isso. |
| Modo avião | Pela API interna de gerenciamento de rádios do Windows, a mesma das configurações rápidas dele. |
| Acessibilidade | Lista com Lupa, Narrador, Teclado virtual e Teclas de aderência. |
| Economia de energia | Mostra se está ligada. O clique abre a página nas Configurações, porque o Windows não permite que outros apps a liguem. |
| Legendas ao vivo | Abre/fecha o app de legendas do Windows. |
| Luz noturna | Liga/desliga pelo mesmo controle do botão das configurações rápidas do Windows: a configuração `SystemSettings_Display_BlueLight_ManualToggleQuickAction` de `SettingsHandlers_Display.dll`, aberta com o `GetSetting` que a DLL exporta ([Services/WindowsSettingItem.cs](src/WindowsDock/Services/WindowsSettingItem.cs)). É uma interface interna, sem documentação. Gravar os blobs `bluelightreductionstate` do CloudStore no registro não funciona nas versões recentes: o Windows mantém o estado num serviço e não relê o registro. |
| Hotspot móvel | Compartilha a conexão de internet atual (`NetworkOperatorTetheringManager`), como o botão do Windows. Só aparece se a conexão permitir; a dica mostra o nome da rede e quantos aparelhos estão conectados. Se o PC está num Wi-Fi de 5 GHz, o hotspot também usa 5 GHz e aparelhos que só têm 2,4 GHz não veem a rede (o Windows avisa isso na página do Hotspot móvel). |
| Compartilhamento por proximidade | Liga/desliga pelo controle do botão do Windows (`SystemSettings_SharedExperiences_NearShareQuickAction`, mesmo caminho da Luz noturna). Ao ligar, volta ao último modo usado (Somente meus dispositivos ou Todos nas proximidades), que aparece na dica. Gravar `HKCU\...\CDP` direto não tem efeito com o Windows rodando. |
| Transmitir | Abre o painel Transmitir do Windows (`ms-settings-connectabledevices:devicediscovery`). O atalho Win+K não serve: ele abre a página dentro das configurações rápidas do Windows, presas à taskbar oculta. |
| Projetar | Abre o painel Projetar do Windows (Win+P). |
| Brilho | Controla o monitor principal (onde fica a dock): por DDC/CI em monitor externo ou pelo WMI na tela do notebook. Some se o monitor não aceitar. |
| Volume | Volume e mudo da saída padrão. A seta lista as saídas de som e troca a padrão. |
| Rodapé | Bateria e tempo restante; **Editar** (ocultar/mostrar botões) e atalho para as Configurações do Windows. |

Os botões ocultos em **Editar** ficam salvos em `%LOCALAPPDATA%\WindowsDock\settings.json`.

**Atualizações do Windows**: quando há atualização instalada esperando reinício, aparece na bandeja o ícone de atualização com um ponto laranja, como no Windows 11; o clique abre o Windows Update. A dock consulta o Windows Update Agent e as chaves de reinício pendente a cada 10 minutos. Para ver o ícone sem ter atualização pendente, abra a dock com `$env:WINDOWSDOCK_FAKE_UPDATE = '1'`.

## Como a taskbar do Windows é ocultada e restaurada

Para a área de trabalho não continuar reservada pela taskbar oculta, a dock liga o "ocultar automaticamente" da taskbar, que é uma configuração persistente do Explorer. Por isso há várias camadas para garantir que ela sempre volte ao estado original:

| Situação | O que acontece |
| --- | --- |
| Saída normal (menu, logoff, desligamento) | A dock restaura a taskbar antes de fechar |
| Exceção não tratada | Registrada no log; a dock restaura e fecha |
| Crash ou "Finalizar tarefa" | Um processo **watchdog** (`WindowsDock.exe --watchdog`) percebe a saída e restaura |
| Dock travada (10 s sem responder; 60 s nos 2 min após o PC voltar da suspensão) | O watchdog encerra a dock, restaura a taskbar e reabre a dock (se ela já rodava há 2 min ou mais; senão só restaura, para não entrar em laço) |
| Dock e watchdog mortos juntos | O estado original fica salvo; a próxima execução da dock ou o comando de emergência abaixo o usam |

**Comando de emergência** — encerra qualquer instância da dock (mesmo travada) e devolve a taskbar:

```powershell
.\src\WindowsDock\bin\Debug\net8.0-windows10.0.19041.0\WindowsDock.exe --restore-taskbar
```

Sem estado salvo, ele deixa a taskbar sempre visível (desliga o "ocultar automaticamente").

**Ícones da bandeja**: a dock recebe os ícones porque a janela `Shell_TrayWnd` dela fica acima da do Explorer, e ao abrir ela avisa os apps (mensagem `TaskbarCreated`) para registrarem os ícones de novo. No logon muitos apps ainda estão subindo e registram o ícone no Explorer antes da dock assumir, então o aviso se repete 10 s, 30 s, 60 s e 120 s depois de a dock abrir. Ícones repetidos só são atualizados, não duplicados.

Arquivos em `%LOCALAPPDATA%\WindowsDock`:

- `dock.log`: log da dock e do watchdog
- `dock.json`: layout da barra (apps fixados, separadores, pastas)
- `settings.json`: preferências (tema, widgets visíveis, local do clima, botões ocultos das configurações rápidas)
- `Atalhos\`: cópias dos atalhos importados
- `WebView2\`: perfil do navegador embutido (login do claude.ai)
- `taskbar-state.txt`: estado original da taskbar; só existe enquanto ela está oculta pela dock

## Limitações conhecidas

- "Ocultar automaticamente" é global no Windows: com vários monitores, as taskbars dos monitores secundários ficam em modo de ocultar automaticamente enquanto a dock roda.
- A importação lê os atalhos da pasta `User Pinned\TaskBar`. Apps da Store fixados sem atalho nessa pasta, que o Windows guarda só no registro, não são importados; fixe-os pela dock com o app aberto.
- Na lista de redes Wi-Fi, o Windows 11 só mostra as redes próximas se o acesso à localização estiver liberado para apps da área de trabalho.
- Apps como o FxSound se mantêm como saída de som padrão: a troca feita pela dock é desfeita por eles logo em seguida.
- O recorte arredondado do vidro é feito por região de janela, que não tem antisserrilhamento: em telas com pouca escala os cantos podem ficar levemente serrilhados.

## Estrutura

```
src/WindowsDock/
  Program.cs              ponto de entrada: dock, --watchdog, --restore-taskbar
  App.xaml(.cs)           ciclo de vida, ManagedShell, tratamento de erros
  DockWindow.xaml(.cs)    a barra (AppBar do ManagedShell)
  DockWindow.Items.cs     cliques, menus e área de soltar dos itens da barra
  DockWindow.Widgets.cs   widgets da barra: mídia, clima, desempenho, configurações rápidas, agenda, Claude
  Services/
    AudioService.cs       volume, mudo e saída de som (Core Audio)
    BrightnessService.cs  brilho por DDC/CI ou WMI
    RadioService.cs       Wi-Fi, Bluetooth e Modo avião
    NetworkService.cs     conexão atual e redes Wi-Fi
    BluetoothService.cs   dispositivos pareados
    PowerService.cs       bateria e Economia de energia
    AccessibilityService.cs Lupa, Narrador, Teclado virtual, Teclas de aderência, Legendas ao vivo
    MediaService.cs       mídia tocando agora
    WeatherService.cs     clima (Open-Meteo) e local
    CalendarService.cs    eventos do Google Agenda e próximo evento
    GoogleAuth.cs         OAuth do Google (loopback + PKCE)
    CredentialStore.cs    Gerenciador de Credenciais do Windows
    ClaudeUsageService.cs uso do plano do Claude (claude.ai, não oficial)
    PerformanceService.cs CPU, RAM, GPU, disco, rede e apps mais pesados
    Pdh.cs                contadores de desempenho do Windows
  QuickSettings/
    QuickSettingsModel.cs botões e estado das configurações rápidas
  Settings/DockSettings.cs settings.json
  Controls/SwitchButton.cs interruptor que segue o estado do sistema
  Dock/
    DockModel.cs          itens da barra, ligação janela → app, operações e salvamento
    DockItems.cs          AppItem, SeparatorItem, FolderItem
    AppIdentity.cs        identifica o app de uma janela (AUMID ou executável)
    DragController.cs     arrastar e soltar entre a barra e as pastas
    DockConfig.cs         dock.json
    Shortcuts.cs          leitura de .lnk e importação dos fixados da taskbar
  Flyouts/
    Flyout.cs             base dos pop-ups (janela de vidro acima da barra)
    FolderFlyout.xaml(.cs) pop-up de pasta
    QuickSettingsFlyout.xaml(.cs) pop-up de configurações rápidas
    WeatherFlyout.xaml(.cs) previsão e escolha do local
    PerformanceFlyout.xaml(.cs) detalhes de desempenho
    CalendarFlyout.xaml(.cs) eventos do dia e conexão com o Google
    ClaudeUsageFlyout.xaml(.cs) uso do Claude
    ClaudeLoginWindow.xaml(.cs) login no claude.ai (WebView2)
    SettingsWindow.xaml(.cs) painel de configurações da dock
  Shell/
    TaskbarController.cs  oculta/restaura a taskbar do Explorer
    Watchdog.cs           processo vigia
    Autostart.cs          início com o Windows (chave Run)
    Native.cs             P/Invoke
  Theming/
    ThemeManager.cs       tema claro/escuro e cor de destaque do Windows
    Glass.cs              vidro fosco (acrílico) recortado em cantos arredondados
  Themes/Dock.xaml        pincéis e estilos (botões, menus, tooltips, pop-ups)
  Themes/WeatherIcons.xaml ícones vetoriais do clima
docs/SPEC.md              especificação
```
