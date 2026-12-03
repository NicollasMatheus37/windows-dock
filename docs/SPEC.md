# Dock personalizada para Windows — Especificação

## Visão geral

A dock substitui a barra de tarefas do Windows no monitor principal. Ela junta numa só barra de vidro fosco o Iniciar, os apps fixados e abertos, a bandeja do sistema e widgets de clima, mídia, desempenho, agenda e uso do Claude.

| Decisão | Escolha |
| --- | --- |
| Posição | Base da tela, só no monitor principal |
| Taskbar do Windows | Substituída pela dock (oculta enquanto a dock roda; volta se ela fechar) |
| Uso do Claude | % de uso diária e semanal do plano Pro/Max |
| Chat com o Claude | Só um ícone que abre o Claude |
| Visual | Vidro fosco (acrílico), estilo Windows 11, tema claro/escuro do sistema |
| Tecnologia | C# + WPF (.NET 8) + ManagedShell |

## Layout (esquerda → direita)

1. Botão Iniciar (abre o menu Iniciar do Windows)
2. Apps fixados e janelas abertas, como na taskbar do Windows:
   - Fixados aparecem sempre, na ordem escolhida; um app aberto não fixado entra depois deles
   - Traço pequeno = app aberto; traço maior na cor de destaque = janela em foco
   - Clique direito fixa/desafixa
   - **Separadores**: linhas finas entre grupos, adicionadas pelo clique direito e arrastáveis
   - **Pastas**: ícone com miniaturas de até 4 apps; clique abre pop-up de vidro com os apps em grade e botão Renomear; arrastar um app sobre outro cria a pasta; arrastar para dentro/fora muda o conteúdo; pasta mostra traço se algum app de dentro estiver aberto
3. Mídia: capa, título, artista, botões anterior / pausar / próxima
4. Clima (ícone, °C, cidade)
5. Botão de desempenho (CPU e RAM em %)
6. Botão de uso do Claude (% dia e semana)
7. Bandeja do sistema (ícones ocultos) + botão de configurações rápidas (ícones de Wi-Fi, volume e bateria)
8. Próximo evento da agenda + relógio e data

Medidas: altura 56 px, de ponta a ponta na base da tela, sem cantos arredondados nem margem. Clique direito na barra abre as configurações da dock.

## Pop-ups

Todos usam o mesmo vidro fosco, abrem acima do botão e fecham ao clicar fora.

| Pop-up | Conteúdo |
| --- | --- |
| Clima | Previsão das próximas horas e dias |
| Mídia | Abre o player |
| Desempenho | CPU, RAM, GPU e disco com barra e detalhe (ex.: 6,7 de 16 GB); rede ↓↑; 3 apps mais pesados; botão "Abrir Gerenciador de Tarefas" |
| Uso do Claude | Barras de hoje e da semana com horário de renovação; botão "Abrir o Claude" |
| Pasta | Grade de apps, Renomear, dica de arrastar |
| Configurações rápidas | Botões Wi-Fi, Bluetooth, Modo avião, Acessibilidade, Economia de energia, Legendas ao vivo (os com seta abrem lista); sliders de brilho e volume com escolha da saída de áudio; rodapé com bateria e tempo restante, "Editar" e atalho para Configurações do Windows |
| Agenda | Eventos do dia |

## Fontes de dados

| Widget | Fonte | Atualização |
| --- | --- | --- |
| Clima | Open-Meteo (gratuita, sem chave); cidade fixa ou localização do Windows, com seletor | 15 min |
| Mídia | Windows System Media Transport Controls (GlobalSystemMediaTransportControlsSessionManager) | por evento |
| Desempenho | Contadores de desempenho do Windows | 2 s |
| Agenda | Google Calendar API (OAuth com credencial do próprio usuário no Google Cloud) | 5 min |
| Claude | Conta logada no claude.ai (não oficial) | 5 min |

## Arquitetura

| Camada | Responsabilidade |
| --- | --- |
| Shell (ManagedShell) | Reserva a base da tela (AppBar), lista janelas abertas, hospeda a bandeja, oculta/restaura a taskbar |
| Widgets | Um módulo por widget, cada um com atualização e tratamento de erro próprios |
| Serviços | Clima, mídia, sistema, Google Calendar, uso do Claude |
| Configurações | JSON local; tokens no Gerenciador de Credenciais do Windows |

## Riscos

- **Uso do Claude**: não há API oficial para os limites do plano Pro/Max. O dado vem da conta logada e pode quebrar quando o site mudar. O widget fica isolado e mostra "indisponível" sem afetar o resto.
- **Substituir a taskbar**: atualizações do Windows podem mudar o comportamento. Precisa de um jeito fácil e garantido de restaurar a taskbar (inclusive se a dock travar).
- **Google Calendar**: exige credencial gratuita no Google Cloud.
- **Bandeja**: alguns apps antigos podem exibir ícones de forma diferente.

## Padrões

- Abre junto com o Windows
- °C, horário 24 h
- Tema segue o Windows; cor de destaque do Windows

## Plano de construção

1. Esqueleto: barra na base, taskbar oculta, Iniciar, janelas abertas e bandeja
2. Visual: vidro fosco, tema claro/escuro, relógio
3. Apps fixados, separadores e pastas
4. Configurações rápidas (Wi-Fi, volume, bateria) e mídia
5. Clima com seletor de localização e botão de desempenho
6. Google Calendar
7. Uso do Claude e atalho para abrir o Claude
8. Painel de configurações da dock e início com o Windows
