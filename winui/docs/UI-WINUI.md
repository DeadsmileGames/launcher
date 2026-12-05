# Interface nativa WinUI 3 + Epic Design System — versão 2.2.0

A UI segue as quatro imagens de referência fornecidas: WinUI 3 Gallery, página de um jogo da Microsoft Store página inicial da Store e Xbox Game Bar. O launcher conserva sua identidade e seus contratos de API; conteúdo de outros produtos da Store não é adicionado ao catálogo.

| Elemento | Implementação |
|---|---|
| Sidebar | NavigationView nativo, LeftCompact; EDS neutral.100 (`#101014`). Itens no topo; recolher/expandir no PaneFooter. Voltar sempre visível na TitleBar. |
| Corpo e superfícies | EDS neutral.200 (`#202024`), surface low (`#28282C`) e surface medium (`#303034`); cards EDS com raio 12 px e borda faint. |
| Barra superior | TitleBar nativo, EDS SearchInput de 36 px com magnifier oficial, e PersonPicture com MenuFlyout. O botão da foto abre Configurações; o menu separa Configurações de Minha conta. |
| Tipografia | Escala EDS high-density: UI 12/14 px, caption 11 px, subtítulo 18 px e títulos 28/36 px. Família `Inter` definida como primeira opção; Windows usa fallback se a família não estiver instalada. |
| Entrada | Boot de pelo menos três segundos e verificação do catálogo público; visitante entra direto. Autenticação no site pelo navegador com state + PKCE e retorno por protocolo registrado; o Launcher não coleta a senha. |
| Conta | PersonPicture recebe URL ou imagem embutida validada. O editor de foto tem preview circular, zoom centrado e arraste para reposicionar. Download/executar/wishlist solicitam login por diálogo. Desativar 2FA pede e envia o código atual. |
| Catálogo/biblioteca | GridView com capa 180×270 DIPs; Poster/BoxArt da Store, depois cover do banco. Tipografia, teclado, foco e rolagem nativos. |
| Busca | AutoSuggestBox apresenta jogos no popup; se não há jogo correspondente, oferece Configurações. |
| Newswire | Cards na Home e página própria; ContentDialog com conteúdo e ScrollViewer centralizados, largura limitada à janela e rolagem vertical. |
| Produto | Banner de 360 DIPs; MediaPlayerElement com trailer direto/DASH da Store ou mídia direta do jogo. Capa do banco como fallback. Ícone apenas se existe na Store, com cantos de 16 DIPs. |
| Galeria | ContentDialog com largura adaptável, Stretch.Uniform, navegação anterior/próxima e controles de zoom com ajuste e redefinição; imagens panorâmicas e verticais podem ser ampliadas e reposicionadas por rolagem sem cortar os botões. |
| Downloads | ProgressBar, botões padrão e InfoBadge na navegação. |
| Configurações | Tema escuro/claro/sistema, navegação compacta/expandida, animações, rotação do banner, efeitos do Windows e avisos de conquistas; controles padrão. |
| Tray/notificações | Shell notification icon; menu de abrir/sair desenhado pelo menu nativo do Windows. App notifications com fallback de notificações do Shell. Preferências e aviso inicial único. Toasts flutuantes usam região HWND arredondada para evitar cantos pretos. |
| Conquistas | Aviso XAML com fundo sólido no Windows 10; Mica opaco e cantos do DWM no Windows 11 quando disponíveis. O fallback do Mica continua opaco. |
| Ícone | ICO com 15 tamanhos e assets MSIX targetsize com variantes unplated/lightunplated; sem margem extra adicionada no build. |
| Movimento | EntranceThemeTransition, ContentThemeTransition, RepositionThemeTransition e FadeInThemeAnimation do WinUI; opção do app e preferência de animações do Windows respeitadas. |

## Epic Design System — port nativo

O código oficial do EDS React é uma biblioteca React/CSS, enquanto o launcher continua sendo WinUI 3 nativo. Por isso, esta implementação não tenta carregar componentes React num WebView: ela porta o contrato visual do EDS para os lightweight theme resources e estilos XAML do WinUI, preservando os templates nativos, teclado, foco, acessibilidade e estados visuais.

A referência usada é o repositório oficial [Epic Design System](https://github.com/EpicGames/Epic-Design-System), snapshot `65a8b00f8b4c7924964e559ed71ad8d5abd6d542`. O perfil é `high-density`, adequado a desktop. Os recursos estão centralizados em `EpicDesignSystem.xaml` e carregados pelo `App.xaml`.

| Área EDS | Aplicação no WinUI |
|---|---|
| Neutral/background | Neutral.100 `#101014` na sidebar; neutral.200 `#202024` no fundo da aplicação; neutral.250/300 como superfícies elevadas. |
| Foreground | Primary `#F2FFFFFF`, secondary `#A6FFFFFF`, e disabled derivados dos tokens transparent light. |
| Accent | Blue.400 `#33BFFF`, hover blue.500 `#69D0FF`, texto on-accent blue.100 `#0A2633`. |
| Button solid | `LauncherButtonStyle`: subtle fill, sem borda, 28 px, raio 4 px, padding horizontal 8 px. |
| Button CTA | `LauncherPrimaryButtonStyle`: accent fill e on-accent foreground, com os estados hover/press/disabled do EDS. |
| Button ghost | `LauncherSubtleButtonStyle`: transparente no estado normal e subtle no hover. |
| ActionIconButton | `LauncherIconButtonStyle` 36×36 px e `LauncherCompactIconButtonStyle` 28×28 px. |
| SearchInput | `LauncherSearchBoxStyle`: 36 px, tipografia UI MD (12 px), formato pill (`radius: full`), input fill, strong/focus border e magnifier EDS de 20 px. |
| TextField / ComboBox | Tokens `TextControl*` e `ComboBox*`; TextField 36 px/12 px com raio 6 px, ComboBox 32 px/12 px com raio 5 px. |
| Checkbox / Switch / SideNav | Recursos WinUI mapeados para os tokens EDS de fill, borda, foreground, seleção e estados. |
| Flyout / suggestions | MenuFlyout de conta/notificações e linhas da lista de sugestões mapeados para superfícies, foregrounds, hover, pressed, disabled e focus EDS. |
| Card | `Panel` com elevated-low fill, faint border, raio 12 px e espaçamento high-density. |
| Typography | Inter como primeira família, escala UI 12/14 px, caption 11 px e headings 18/28/36 px. |

As variantes EDS são mapeadas para `DefaultButtonStyle`, `AccentButtonStyle`, `SubtleButtonStyle` e templates de controle WinUI. Os tokens controlam cores e dimensões; os templates nativos continuam a gerir estados de interação e acessibilidade. `Default`, `Light` e `HighContrast` recebem dicionários próprios. A família Inter é referenciada pelo nome, mas não é redistribuída nesta versão; em uma instalação sem Inter, o Windows usa a fonte substituta disponível.

O placeholder da busca usa a chave localizada `Search games` nos três idiomas. A janela principal usa o mínimo nativo de 960 × 640 DIPs; não existe janela de assistente de instalação: instalação e desinstalação são controladas pelo Windows por meio do MSIX. A Newswire recalcula colunas com base em `PageLayout.ActualWidth`; os demais layouts refluem conforme o espaço disponível.

A ação adicional “Verificar instalação” foi removida da UI. “Verificar compra” foi mantida segundo o fluxo original. Os serviços de autenticação, downloads, instalações, processos, saves e conquistas permanecem no Core. Os testes adicionais conferem os nomes alternativos de campos da API usados por capas e conquistas.

## Validação

O pipeline compila o aplicativo e produz um único pacote de distribuição MSIX. Uma compilação separada com `ValidateNativeUi=true` ativa fixtures e captura a própria árvore XAML por RenderTargetBitmap. Esse código de validação é excluído dos binários de distribuição pelo pré-processador; o pipeline verifica essa exclusão.

O teste visual nativo no workflow atual verifica login, navegação, busca, detalhes, redimensionamento, posicionamento dos controles, cores, limites da galeria, tema claro, persistência de preferências, localização em português/espanhol, colunas adaptáveis da Newswire e o fundo sólido do toast de conquista. Consulte a execução atual do Actions antes de considerar esses checks aprovados. As capturas usam dados e imagens locais de teste; não representam uma conta ou biblioteca real. Testes com jogos/contas reais permanecem fora da validação automática de layout.


O ícone é derivado da arte quadrada existente. A falta de variantes targetsize/unplated fazia o Windows escolher a representação de tile com placa e redução. Gerar os tamanhos adequados também evita reutilizar apenas o ICO antigo de 256 pixels.

## Fontes do design system

- [Epic Design System — repositório oficial](https://github.com/EpicGames/Epic-Design-System)
- [EDS tokens — perfil high-density](https://github.com/EpicGames/Epic-Design-System/tree/65a8b00f8b4c7924964e559ed71ad8d5abd6d542/packages/eds-tokens)
- [EDS React Button variants](https://github.com/EpicGames/Epic-Design-System/tree/65a8b00f8b4c7924964e559ed71ad8d5abd6d542/packages/eds-react/src/Button)
- [EDS SearchInput](https://github.com/EpicGames/Epic-Design-System/tree/65a8b00f8b4c7924964e559ed71ad8d5abd6d542/packages/eds-react/src/SearchInput)
- [EDS ActionIconButton](https://github.com/EpicGames/Epic-Design-System/tree/65a8b00f8b4c7924964e559ed71ad8d5abd6d542/packages/eds-react/src/ActionIconButton)
- [Licença e aviso EDS](./EPIC-DESIGN-SYSTEM-LICENSE.md)

## Documentação consultada

- [NavigationView](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/navigationview)
- [TitleBar](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/title-bar)
- [Tipografia](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/typography)
- [Cor](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/color)
- [Layouts responsivos](https://learn.microsoft.com/en-us/windows/apps/design/layout/responsive-design)
- [Acessibilidade](https://learn.microsoft.com/en-us/windows/apps/design/accessibility/accessibility-overview)

As decisões usam navegação consistente, hierarquia tipográfica, espaçamento regular e adaptação à largura da janela, conforme a documentação da Microsoft.

- [Animações XAML](https://learn.microsoft.com/en-us/windows/apps/develop/motion/xaml-animation)
- [Transições de conteúdo](https://learn.microsoft.com/en-us/windows/apps/design/motion/content-transition-animations)
- [Materiais e fallback](https://learn.microsoft.com/en-us/windows/apps/develop/ui/materials)
- [System backdrops](https://learn.microsoft.com/en-us/windows/apps/develop/ui/system-backdrops)
- [Construção do ícone Windows](https://learn.microsoft.com/en-us/windows/apps/design/iconography/app-icon-construction)

- [MediaPlayerElement e transporte](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/media-playback)
- [Compartilhamento WinRT com HWND](https://learn.microsoft.com/en-us/windows/apps/develop/ui/display-ui-objects)
- [App notifications](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/app-notifications-quickstart)
- [Segoe Fluent Icons / Windows 10](https://learn.microsoft.com/en-us/windows/apps/design/iconography/segoe-fluent-icons-font)
