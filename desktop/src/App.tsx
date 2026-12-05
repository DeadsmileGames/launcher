import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { getCurrentWindow } from "@tauri-apps/api/window";
import { getCurrent, onOpenUrl } from "@tauri-apps/plugin-deep-link";
import { openUrl } from "@tauri-apps/plugin-opener";
import { isPermissionGranted, requestPermission, sendNotification } from "@tauri-apps/plugin-notification";
import { QRCodeSVG } from "qrcode.react";

type Loose = Record<string, unknown>;
type Game = Loose & {
  id: string;
  slug: string;
  title: string;
  description?: string;
  shortDescription?: string;
  coverImage?: string;
  cover_image?: string;
  cover?: string;
  poster?: string;
  posterImage?: string;
  productIcon?: string;
  resolvedScreenshots?: string[];
  releaseAt?: string;
  image?: string;
  accessType?: string;
  isFree?: boolean;
  price?: number | string;
  currency?: string;
  status?: string;
  genres?: string[];
  developer?: string;
  publisher?: string;
  releaseDate?: string;
  downloadAvailable?: boolean;
  owned?: boolean;
  inLibrary?: boolean;
  preorderEnabled?: boolean;
  preorderRegistered?: boolean;
  preorderStatus?: string;
  backgroundVideo?: string;
  trailerUrl?: string;
  screenshots?: string[];
  microsoftStore?: Loose & {
    images?: { url?: string; width?: number; height?: number; purpose?: string }[];
    screenshots?: (string | { url?: string })[];
    ratings?: Loose[];
    primaryRating?: Loose;
    stale?: boolean;
    version?: string;
    lastUpdated?: string;
    releaseNotes?: string;
    privacyUrl?: string;
    storeUrl?: string;
  };
  offers?: { provider?: string; href?: string }[];
  purchaseUrl?: string;
  purchase_url?: string;
  preorderWindowOpen?: boolean;
};
type NewsItem = Loose & {
  slug: string;
  title: string;
  excerpt?: string;
  body?: string;
  game_slug?: string;
  gameSlug?: string;
  image?: string;
  coverImage?: string;
  publishedAt?: string;
  published_at?: string;
};
type Installed = { id?: string; gameId?: string; path?: string; folderPath?: string; version?: string };
type DownloadJob = {
  gameId: string;
  title: string;
  status: string;
  received: number;
  total: number;
  percent: number;
  error?: string;
  busy?: boolean;
};
type User = { id?: string; username?: string; email?: string; fullName?: string; avatarUrl?: string; bio?: string; websiteUrl?: string; location?: string };
type Snapshot = { games: Game[]; news: NewsItem[]; user: User | null; installed: Installed[]; downloads: DownloadJob[]; playtime?: Record<string, number>; preferences?: Loose };
type Runtime = { user: User | null; installed: Installed[]; downloads: DownloadJob[]; running: { gameId: string; title: string; startedAt?: string }[]; achievementToasts: { gameId: string; achievement: Loose }[]; notifications?: Loose[]; alerts?: string[] };
type View = "discover" | "browse" | "news" | "library" | "wishlist";
type Detail = { kind: "game"; game: Game } | { kind: "news"; news: NewsItem } | null;
type Drawer = "downloads" | "settings" | "account" | "notifications" | null;

const localized: Record<string, [string, string]> = {
  Store: ["Loja", "Tienda"], Library: ["Biblioteca", "Biblioteca"], Wishlist: ["Lista de desejos", "Lista de deseos"],
  Discover: ["Descobrir", "Descubrir"], Browse: ["Explorar", "Explorar"], News: ["Notícias", "Noticias"],
  Downloads: ["Downloads", "Descargas"], Settings: ["Configurações", "Configuración"], Account: ["Conta", "Cuenta"],
  Notifications: ["Notificações", "Notificaciones"], "My account": ["Minha conta", "Mi cuenta"],
  "Search store": ["Pesquisar na loja", "Buscar en la tienda"], Filters: ["Filtros", "Filtros"], Reset: ["Limpar", "Restablecer"],
  Events: ["Eventos", "Eventos"], Price: ["Preço", "Precio"], Genre: ["Gênero", "Género"],
  "Any price": ["Qualquer preço", "Cualquier precio"], Free: ["Gratuito", "Gratis"], Paid: ["Pago", "De pago"],
  "Coming soon": ["Em breve", "Próximamente"], Unavailable: ["Indisponível", "No disponible"],
  "Base game": ["Jogo base", "Juego base"], "About this game": ["Sobre este jogo", "Acerca de este juego"],
  "No description available.": ["Descrição indisponível.", "Descripción no disponible."],
  Install: ["Instalar", "Instalar"], Play: ["Jogar", "Jugar"], Stop: ["Parar", "Detener"], Running: ["Em execução", "En ejecución"],
  "Update game": ["Atualizar jogo", "Actualizar juego"], Uninstall: ["Desinstalar", "Desinstalar"],
  "Verify purchase": ["Verificar compra", "Verificar compra"], "Pre-register": ["Pré-registrar", "Prerregistrarse"],
  "Pre-registered": ["Pré-registrado", "Prerregistrado"], "Register for launch": ["Registrar-se para o lançamento", "Registrarse para el lanzamiento"],
  "Cancel pre-registration": ["Cancelar pré-registro", "Cancelar prerregistro"], "Get on ": ["Obter na ", "Obtener en "],
  "Buy on ": ["Comprar na ", "Comprar en "], "Sign in": ["Entrar", "Iniciar sesión"], "Sign out": ["Sair", "Cerrar sesión"],
  "Sign in to continue": ["Entre para continuar", "Inicia sesión para continuar"], "Your library is empty.": ["Sua biblioteca está vazia.", "Tu biblioteca está vacía."],
  "Your wishlist is empty.": ["Sua lista de desejos está vazia.", "Tu lista de deseos está vacía."],
  "No active downloads": ["Nenhum download ativo", "No hay descargas activas"],
  "Navigation layout": ["Layout de navegação", "Diseño de navegación"], Compact: ["Compacto", "Compacto"], Expanded: ["Expandido", "Expandido"],
  "Windows materials": ["Materiais do Windows", "Materiales de Windows"], "Time played": ["Tempo jogado", "Tiempo jugado"],
  "Release date": ["Data de lançamento", "Fecha de lanzamiento"], "Release date not announced": ["Data de lançamento não anunciada", "Fecha de lanzamiento no anunciada"],
  "Release date has passed": ["A data de lançamento já passou", "La fecha de lanzamiento ya pasó"],
  "Store information": ["Informações da loja", "Información de la tienda"], "Pending rating": ["Classificação pendente", "Clasificación pendiente"],
  "Last updated": ["Atualizado em", "Última actualización"], Version: ["Versão", "Versión"],
  "Privacy policy": ["Política de privacidade", "Política de privacidad"], "View in Microsoft Store": ["Ver na Microsoft Store", "Ver en Microsoft Store"],
  Installed: ["Instalado", "Instalado"], "Download available": ["Download disponível", "Descarga disponible"],
  "Downloads in progress": ["Downloads em andamento", "Descargas en curso"],
  "Cancel downloads and exit?": ["Cancelar os downloads e sair?", "¿Cancelar las descargas y salir?"],
  Cancel: ["Cancelar", "Cancelar"], Exit: ["Sair", "Salir"],
  "Cancelling downloads...": ["Cancelando downloads...", "Cancelando descargas..."],
  "Close running games before exiting the launcher.": ["Feche os jogos em execução antes de sair do Launcher.", "Cierra los juegos en ejecución antes de salir del Launcher."],
  "Your downloads will appear here": ["Seus downloads aparecerão aqui", "Tus descargas aparecerán aquí"],
  "Download manager": ["Gerenciador de downloads", "Administrador de descargas"],
  "Account activity": ["Atividade da conta", "Actividad de la cuenta"], "You are all caught up.": ["Tudo em dia.", "Estás al día."],
  "Game progress": ["Progresso do jogo", "Progreso del juego"], Achievements: ["Conquistas", "Logros"],
  "No achievements yet.": ["Ainda não há conquistas.", "Todavía no hay logros."],
  UNLOCKED: ["DESBLOQUEADA", "DESBLOQUEADO"], LOCKED: ["BLOQUEADA", "BLOQUEADO"],
  "Achievement unlocked": ["Conquista desbloqueada", "Logro desbloqueado"],
  "Profile": ["Perfil", "Perfil"], "Save profile": ["Salvar perfil", "Guardar perfil"],
  "Email address": ["Endereço de e-mail", "Dirección de correo"], "New email": ["Novo e-mail", "Nuevo correo"],
  "Current password": ["Senha atual", "Contraseña actual"], "Request email change": ["Solicitar alteração de e-mail", "Solicitar cambio de correo"],
  Privacy: ["Privacidade", "Privacidad"], "Share game activity": ["Compartilhar atividade dos jogos", "Compartir actividad de juegos"],
  "Share playtime": ["Compartilhar tempo de jogo", "Compartir tiempo de juego"],
  "Share achievements": ["Compartilhar conquistas", "Compartir logros"], "Save privacy settings": ["Salvar preferências de privacidade", "Guardar preferencias de privacidad"],
  "Two-step verification": ["Verificação em duas etapas", "Verificación en dos pasos"],
  "Authentication code": ["Código de autenticação", "Código de autenticación"],
  "Set up two-step verification": ["Configurar verificação em duas etapas", "Configurar verificación en dos pasos"],
  "Disable two-step verification": ["Desativar verificação em duas etapas", "Desactivar verificación en dos pasos"],
  "Confirm and enable": ["Confirmar e ativar", "Confirmar y activar"], "Active sessions": ["Sessões ativas", "Sesiones activas"],
  Revoke: ["Revogar", "Revocar"], Current: ["Atual", "Actual"], "itch.io integration": ["Integração com itch.io", "Integración con itch.io"],
  "Connect itch.io": ["Conectar itch.io", "Conectar itch.io"], "Disconnect itch.io": ["Desconectar itch.io", "Desconectar itch.io"],
  Language: ["Idioma", "Idioma"], Theme: ["Tema", "Tema"], Dark: ["Escuro", "Oscuro"], Light: ["Claro", "Claro"], System: ["Sistema", "Sistema"],
  Animations: ["Animações", "Animaciones"], "Rotate featured images": ["Alternar imagens em destaque", "Rotar imágenes destacadas"],
  "Achievement notifications": ["Notificações de conquistas", "Notificaciones de logros"],
  "Update and release notifications": ["Notificações de atualizações e lançamentos", "Notificaciones de actualizaciones y lanzamientos"],
  "Play video backgrounds": ["Reproduzir vídeos de fundo", "Reproducir fondos de vídeo"],
  "Show Newswire on Home": ["Mostrar Newswire na página inicial", "Mostrar Newswire en inicio"],
  "Check for updates": ["Verificar atualizações", "Buscar actualizaciones"], "No launcher update is available.": ["Não há atualizações do Launcher.", "No hay actualizaciones del Launcher."],
  "View release": ["Ver versão", "Ver versión"], "Back to store": ["Voltar à loja", "Volver a la tienda"], "Back to news": ["Voltar às notícias", "Volver a noticias"],
  "Your account email will receive a confirmation message.": ["Um e-mail de confirmação será enviado para sua conta.", "Se enviará un correo de confirmación a tu cuenta."],
  "Pre-registration requested. Check the email linked to your account.": ["Pré-registro solicitado. Verifique o e-mail da sua conta.", "Prerregistro solicitado. Revisa el correo de tu cuenta."],
  "Minimize": ["Minimizar", "Minimizar"],
  "Maximize": ["Maximizar", "Maximizar"],
  "Close": ["Fechar", "Cerrar"],
  "Back": ["Voltar", "Volver"],
  "Clear search": ["Limpar pesquisa", "Borrar búsqueda"],
  "Account menu": ["Menu da conta", "Menú de cuenta"],
  "Quick launch": ["Início rápido", "Inicio rápido"],
  "Installed games appear here": ["Os jogos instalados aparecerão aqui", "Los juegos instalados aparecerán aquí"],
  "Loading details…": ["Carregando detalhes…", "Cargando detalles…"],
  "Visit ESRB ratings guide": ["Consultar guia de classificação ESRB", "Consultar guía de clasificación ESRB"],
  "Hidden achievement": ["Conquista oculta", "Logro oculto"],
  "Achievement": ["Conquista", "Logro"],
  "Updates from the studio": ["Atualizações do estúdio", "Actualizaciones del estudio"],
  "No news published yet.": ["Nenhuma notícia publicada ainda.", "Aún no hay noticias publicadas."],
  "Your games": ["Seus jogos", "Tus juegos"],
  "Refresh": ["Atualizar", "Actualizar"],
  "Manage games linked to your Deadsmile Games account.": ["Gerencie os jogos vinculados à sua conta Deadsmile Games.", "Administra los juegos vinculados a tu cuenta Deadsmile Games."],
  "Show": ["Exibir", "Mostrar"],
  "New Release": ["Lançamentos recentes", "Nuevos lanzamientos"],
  "Alphabetical": ["Ordem alfabética", "Orden alfabético"],
  "View details": ["Ver detalhes", "Ver detalles"],
  "View all": ["Ver todas", "Ver todas"],
  "View game": ["Ver jogo", "Ver juego"],
  "Related game": ["Jogo relacionado", "Juego relacionado"],
  "Retry": ["Tentar novamente", "Reintentar"],
  "No games match these filters.": ["Nenhum jogo corresponde a esses filtros.", "Ningún juego coincide con estos filtros."],
  "No active events": ["Nenhum evento ativo", "No hay eventos activos"],
  "All genres": ["Todos os gêneros", "Todos los géneros"],
  "Features": ["Recursos", "Características"],
  "Game features": ["Recursos do jogo", "Características del juego"],
  "Types": ["Tipos", "Tipos"],
  "Apps": ["Aplicativos", "Aplicaciones"],
  "Editor": ["Editor", "Editor"],
  "Game releases, updates and news will appear here.": ["Lançamentos, atualizações e notícias dos jogos aparecerão aqui.", "Aquí aparecerán lanzamientos, actualizaciones y noticias de los juegos."],
  "Downloads, paused jobs and completed installations will appear here.": ["Downloads, downloads pausados e instalações concluídas aparecerão aqui.", "Aquí aparecerán las descargas, las descargas pausadas y las instalaciones completadas."],
  "Pause": ["Pausar", "Pausar"],
  "Resume": ["Retomar", "Reanudar"],
  "Preferences": ["Preferências", "Preferencias"],
  "Deadsmile account": ["Conta Deadsmile", "Cuenta Deadsmile"],
  "Sign in to your account": ["Entre na sua conta", "Inicia sesión en tu cuenta"],
  "Connect your account to use the library, downloads, wishlist and cloud features.": ["Conecte sua conta para usar a biblioteca, downloads, lista de desejos e recursos na nuvem.", "Conecta tu cuenta para usar la biblioteca, las descargas, la lista de deseos y las funciones en la nube."],
  "Username": ["Nome de usuário", "Nombre de usuario"],
  "Bio": ["Biografia", "Biografía"],
  "Website": ["Site", "Sitio web"],
  "Location": ["Localização", "Ubicación"],
  "Two-step verification is enabled.": ["A verificação em duas etapas está ativada.", "La verificación en dos pasos está activada."],
  "Protect your account with an authenticator app.": ["Proteja sua conta com um aplicativo autenticador.", "Protege tu cuenta con una aplicación de autenticación."],
  "Connected to itch.io.": ["Conectado ao itch.io.", "Conectado a itch.io."],
  "Connect itch.io to sync eligible purchases.": ["Conecte o itch.io para sincronizar compras elegíveis.", "Conecta itch.io para sincronizar compras elegibles."],
  "Device": ["Dispositivo", "Dispositivo"],
  "Pre-registration": ["Pré-cadastro", "Prerregistro"],
  "First name": ["Nome", "Nombre"],
  "Last name": ["Sobrenome", "Apellido"],
  "Age": ["Idade", "Edad"],
  "A confirmation message will be sent to": ["Uma mensagem de confirmação será enviada para", "Se enviará un mensaje de confirmación a"],
  "your account email": ["o e-mail da sua conta", "el correo de tu cuenta"],
  "Keywords": ["Palavras-chave", "Palabras clave"],
  "Launcher update available": ["Atualização do Launcher disponível", "Actualización del Launcher disponible"],
  "A new version is ready.": ["Uma nova versão está pronta.", "Hay una nueva versión disponible."],
  "No results found.": ["Nenhum resultado encontrado.", "No se encontraron resultados."],
  "No results found": ["Nenhum resultado encontrado", "No se encontraron resultados"],
  "Newswire": ["Newswire", "Newswire"],
  "Queued": ["Na fila", "En cola"],
  "Downloading": ["Baixando", "Descargando"],
  "Extracting": ["Extraindo", "Extrayendo"],
  "Paused": ["Pausado", "En pausa"],
  "Failed": ["Falhou", "Falló"],
  "Completed": ["Concluído", "Completado"],
  "Installing": ["Instalando", "Instalando"],
  "Toggle wishlist": ["Alternar lista de desejos", "Alternar lista de deseos"],
  "Games": ["Jogos", "Juegos"],
  "Forward": ["Avançar", "Adelante"],
  "Search library": ["Pesquisar biblioteca", "Buscar biblioteca"],
  "Activity": ["Atividade", "Actividad"],
  "Recent": ["Recentes", "Recientes"],
  "No recent activity.": ["Sem atividades recentes.", "Sin actividad reciente."],
  "Play game": ["Jogar", "Jugar"],
  "Install game": ["Instalar", "Instalar"],
  "Add to wishlist": ["Adicionar à lista de desejos", "Añadir a la lista de deseos"],
  "Clear all": ["Limpar tudo", "Borrar todo"],
  "Close gallery": ["Fechar galeria", "Cerrar galería"],
  "Previous screenshot": ["Captura anterior", "Captura anterior"],
  "Zoom": ["Zoom", "Zoom"],
  "Next screenshot": ["Próxima captura", "Siguiente captura"],
};

function translate(language: string, key: string): string {
  const entry = localized[key];
  if (!entry) return key;
  if (language === "pt-BR") return entry[0];
  if (language === "es") return entry[1];
  return key;
}

function downloadStatus(language: string, status: string): string {
  const labels: Record<string, string> = {
    queued: "Queued", downloading: "Downloading", extracting: "Extracting", paused: "Paused",
    failed: "Failed", complete: "Completed", committing: "Installing",
  };
  return translate(language, labels[status] ?? status);
}

const emptySnapshot: Snapshot = { games: [], news: [], user: null, installed: [], downloads: [] };
const emptyRuntime: Runtime = { user: null, installed: [], downloads: [], running: [], achievementToasts: [] };
const busyDownloadStatuses = new Set(["queued", "downloading", "extracting", "paused", "committing"]);
const isDownloadBusy = (job: DownloadJob) => busyDownloadStatuses.has(job.status);

const iconPaths: Record<string, ReactNode> = {
  store: <><path d="M3 9.5h18l-1.4-5H4.4L3 9.5Z"/><path d="M5 9.5v10h14v-10M9 19.5v-6h6v6"/><path d="M3 9.5a2.4 2.4 0 0 0 4.8 0 2.4 2.4 0 0 0 4.8 0 2.4 2.4 0 0 0 4.8 0 2.4 2.4 0 0 0 4.6 0"/></>,
  library: <><path d="M4 4v16M9 4v16M14 5h6v14h-6z"/><path d="M16.5 8h1M16.5 11h1"/></>,
  news: <><path d="M5 4h14v16H5z"/><path d="M8 8h8M8 12h8M8 16h5"/></>,
  search: <><circle cx="10.8" cy="10.8" r="6.8"/><path d="m16 16 4.2 4.2"/></>,
  heart: <path d="M20.8 8.8c0 5-8.8 11-8.8 11s-8.8-6-8.8-11A4.8 4.8 0 0 1 12 6.2a4.8 4.8 0 0 1 8.8 2.6Z"/>,
  download: <><path d="M12 3v12m0 0 4-4m-4 4-4-4"/><path d="M4 16v4h16v-4"/></>,
  bell: <><path d="M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9"/><path d="M10 21h4"/></>,
  settings: <><circle cx="12" cy="12" r="3"/><path d="m19.4 15 .1.1 1.2 2-2 2-2-1.2a7.8 7.8 0 0 1-1.7.7l-.6 2.2h-2.8l-.6-2.2a7.8 7.8 0 0 1-1.7-.7l-2 1.2-2-2 1.2-2a7.8 7.8 0 0 1-.7-1.7L3 12.7V9.9l2.2-.6a7.8 7.8 0 0 1 .7-1.7l-1.2-2 2-2 2 1.2a7.8 7.8 0 0 1 1.7-.7l.6-2.2h2.8l.6 2.2a7.8 7.8 0 0 1 1.7.7l2-1.2 2 2-1.2 2a7.8 7.8 0 0 1 .7 1.7l2.2.6v2.8l-2.2.6a7.8 7.8 0 0 1-.7 1.7Z" transform="translate(0 1) scale(.92)"/></>,
  user: <><circle cx="12" cy="8" r="3.5"/><path d="M5 20a7 7 0 0 1 14 0"/></>,
  back: <><path d="m14.5 5-7 7 7 7"/><path d="M8 12h12"/></>,
  close: <><path d="m6 6 12 12M18 6 6 18"/></>,
  chevron: <path d="m7 10 5 5 5-5"/>,
  grid: <><rect x="4" y="4" width="6" height="6" rx="1"/><rect x="14" y="4" width="6" height="6" rx="1"/><rect x="4" y="14" width="6" height="6" rx="1"/><rect x="14" y="14" width="6" height="6" rx="1"/></>,
  filter: <><path d="M4 6h16M7 12h10m-7 6h4"/></>,
  refresh: <><path d="M20 7v5h-5"/><path d="M4.6 9A8 8 0 0 1 18.4 6L20 7M4 17v-5h5"/><path d="M19.4 15A8 8 0 0 1 5.6 18L4 17"/></>,
  external: <><path d="M14 4h6v6M20 4l-9 9"/><path d="M18 13v6H4V5h6"/></>,
  play: <path d="m8 5 11 7-11 7z"/>,
  pause: <><path d="M8 5h3v14H8zM15 5h3v14h-3z"/></>,
  stop: <rect x="6" y="6" width="12" height="12" rx="1"/>,
  check: <path d="m5 12 4 4L19 6"/>,
  more: <><circle cx="5" cy="12" r="1"/><circle cx="12" cy="12" r="1"/><circle cx="19" cy="12" r="1"/></>,
};

function Icon({ name, size = 18 }: { name: string; size?: number }) {
  return <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">{iconPaths[name] ?? iconPaths.grid}</svg>;
}

async function core<T>(command: string, payload: Loose = {}): Promise<T> {
  return invoke<T>("core_call", { command, payload });
}

function listOf<T>(value: unknown): T[] {
  if (Array.isArray(value)) return value as T[];
  if (value && typeof value === "object") {
    const record = value as Loose;
    for (const key of ["items", "sessions", "activeSessions", "games", "data"]) {
      if (Array.isArray(record[key])) return record[key] as T[];
    }
  }
  return [];
}

function coverOf(game: Game): string {
  const direct = game.posterImage || game.coverImage || game.cover_image || game.cover || game.poster || game.image;
  if (typeof direct === "string" && direct.length > 0) return direct;
  const images = game.microsoftStore?.images ?? [];
  const square = images.find(item => item.width === item.height && item.url);
  return square?.url ?? images.find(item => item.url)?.url ?? "";
}

function screenshotsOf(game: Game): string[] {
  const resolved = game.resolvedScreenshots ?? [];
  const direct = game.screenshots ?? [];
  const store = (game.microsoftStore?.screenshots ?? []).map(item =>
    typeof item === "string" ? item : item.url ?? ""
  );
  return [...new Set([...resolved, ...direct, ...store].filter(value =>
    typeof value === "string" && value.startsWith("https://")
  ))];
}

function safeHttpsUrl(value: unknown): string {
  if (typeof value !== "string") return "";
  try {
    const url = new URL(value);
    return url.protocol === "https:" ? url.toString() : "";
  } catch {
    return "";
  }
}

function formatPlaytime(seconds: number, language: string): string {
  const totalMinutes = Math.max(0, Math.floor(seconds / 60));
  const hours = Math.floor(totalMinutes / 60);
  const minutes = totalMinutes % 60;
  if (language === "pt-BR" || language === "es") return hours ? hours + " h " + minutes + " min" : minutes + " min";
  return hours ? hours + " hr " + minutes + " min" : minutes + " min";
}

function formatReleaseCountdown(value: string | undefined, now: number, language: string): string {
  if (!value) return translate(language, "Release date not announced");
  const release = new Date(value).getTime();
  if (!Number.isFinite(release)) return translate(language, "Release date not announced");
  const delta = release - now;
  if (delta <= 0) return translate(language, "Release date has passed");
  const totalMinutes = Math.ceil(delta / 60000);
  const days = Math.floor(totalMinutes / 1440);
  const hours = Math.floor((totalMinutes % 1440) / 60);
  const minutes = totalMinutes % 60;
  if (language === "pt-BR" || language === "es") return days ? days + " d " + hours + " h" : hours ? hours + " h " + minutes + " min" : minutes + " min";
  return days ? days + " d " + hours + " hr" : hours ? hours + " hr " + minutes + " min" : minutes + " min";
}

function isFree(game: Game): boolean {
  return game.isFree === true || game.accessType?.toLowerCase() === "free";
}

function priceOf(game: Game, language = "en"): string {
  if (isFree(game)) return translate(language, "Free");
  if (typeof game.price === "string" && game.price.trim()) return game.price;
  if (typeof game.price === "number") {
    return new Intl.NumberFormat("en-US", {
      style: "currency",
      currency: typeof game.currency === "string" ? game.currency : "USD",
    }).format(game.price);
  }
  if (game.status && game.status !== "released") return "Coming soon";
  return translate(language, "Unavailable");
}

function gameIdOf(item: Loose): string {
  const value = item.gameId ?? item.game_id ?? item.id;
  return typeof value === "string" ? value : "";
}

function bytesOf(value: number): string {
  if (value >= 1024 ** 3) return (value / 1024 ** 3).toFixed(1) + " GB";
  if (value >= 1024 ** 2) return (value / 1024 ** 2).toFixed(1) + " MB";
  if (value >= 1024) return Math.round(value / 1024) + " KB";
  return value + " B";
}

function displayDate(value: unknown): string {
  if (typeof value !== "string" || !value) return "";
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? "" : date.toLocaleDateString();
}

function plainNewsBody(value: unknown): string {
  if (typeof value !== "string") return "";
  const withParagraphs = value.replace(/<[^>]*>/g, tag => {
    const normalized = tag.trim().toLowerCase();
    return normalized.startsWith("</p") ||
      normalized.startsWith("</div") ||
      normalized.startsWith("</li") ||
      normalized.startsWith("</h") ||
      normalized.startsWith("<br") ? "\n\n" : "";
  });
  return withParagraphs
    .replace(/&nbsp;/gi, " ")
    .replace(/&amp;/gi, "&")
    .replace(/&lt;/gi, "<")
    .replace(/&gt;/gi, ">")
    .replace(/&quot;/gi, '"')
    .replace(/&#39;|&apos;/gi, "'")
    .trim();
}

async function sendBackgroundNotification(title: string, body: string) {
  if (document.hasFocus()) return;
  try {
    let granted = await isPermissionGranted();
    if (!granted) granted = (await requestPermission()) === "granted";
    if (granted) sendNotification({ title, body, sound: "Default" });
  } catch {
    // Native notifications may be unavailable until the app is installed.
  }
}

function App() {
  const [snapshot, setSnapshot] = useState<Snapshot>(emptySnapshot);
  const [runtime, setRuntime] = useState<Runtime>(emptyRuntime);
  const [view, setView] = useState<View>("browse");
  const [detail, setDetail] = useState<Detail>(null);
  const [detailData, setDetailData] = useState<Game | NewsItem | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [query, setQuery] = useState("");
  const [searchFocused, setSearchFocused] = useState(false);
  const [sort, setSort] = useState("newest");
  const [priceFilter, setPriceFilter] = useState("all");
  const [genreFilter, setGenreFilter] = useState("all");
  const [filterOpen, setFilterOpen] = useState(false);
  const [recentOpen, setRecentOpen] = useState(false);
  const [drawer, setDrawer] = useState<Drawer>(null);
  const [accountMenu, setAccountMenu] = useState(false);
  const [notice, setNotice] = useState("");
  const [language, setLanguage] = useState("pt-BR");
  const [settings, setSettings] = useState<Loose>({
    theme: "dark", navigation: "expanded", animations: true, rotateBanners: true, achievementToasts: true,
    windowsMaterials: true, notifications: true, videoBackgrounds: true, showNewswireOnHome: true, language: "pt-BR",
  });
  const [libraryData, setLibraryData] = useState<Loose[]>([]);
  const [wishlistData, setWishlistData] = useState<Loose[]>([]);
  const [privacyData, setPrivacyData] = useState<Loose>({
    shareGameActivity: true, sharePlaytime: true, shareAchievements: true,
  });
  const [sessions, setSessions] = useState<Loose[]>([]);
  const [totp, setTotp] = useState<Loose>({});
  const [achievementItems, setAchievementItems] = useState<Loose[]>([]);
  const [notifications, setNotifications] = useState<Loose[]>([]);
  const [totpSetup, setTotpSetup] = useState<Loose | null>(null);
  const [preorderGame, setPreorderGame] = useState<Game | null>(null);
  const [verifyPurchaseRef] = useState<{ current: (game: Game) => Promise<void> }>({ current: async () => undefined });
  const [galleryImages, setGalleryImages] = useState<string[]>([]);
  const [galleryIndex, setGalleryIndex] = useState(0);
  const [galleryZoom, setGalleryZoom] = useState(1);
  const [clockNow, setClockNow] = useState(Date.now());
  const [closeConfirm, setCloseConfirm] = useState(false);
  const [closeCancelling, setCloseCancelling] = useState(false);
  const [preorderForm, setPreorderForm] = useState({ firstName: "", lastName: "", age: "" });
  const [totpToken, setTotpToken] = useState("");
  const [emailForm, setEmailForm] = useState({ email: "", password: "" });
  const [itchConnected, setItchConnected] = useState(false);
  const [profileForm, setProfileForm] = useState({ username: "", bio: "", websiteUrl: "", location: "" });
  const [updates, setUpdates] = useState<Loose | null>(null);
  const callbackSeen = useRef(new Set<string>());
  const runtimeRef = useRef<Runtime>(emptyRuntime);
  const downloadsRef = useRef<DownloadJob[]>([]);
  const allowWindowClose = useRef(false);
  const closeCancellingRef = useRef(false);
  const currentWindow = useMemo(() => getCurrentWindow(), []);
  const [featuredIndex, setFeaturedIndex] = useState(0);
  const [featuredPaused, setFeaturedPaused] = useState(false);

  const notify = useCallback((message: string) => {
    setNotice(message);
    window.setTimeout(() => setNotice(""), 3800);
  }, []);

  useEffect(() => {
    runtimeRef.current = runtime;
    downloadsRef.current = runtime.downloads ?? snapshot.downloads ?? [];
  }, [runtime, snapshot.downloads]);

  useEffect(() => {
    let active = true;
    let unlisten: (() => void) | undefined;
    void currentWindow.onCloseRequested(event => {
      if (allowWindowClose.current) return;
      event.preventDefault();
      if ((runtimeRef.current.running ?? []).length > 0) {
        notify(translate(language, "Close running games before exiting the launcher."));
        return;
      }
      if (downloadsRef.current.some(isDownloadBusy)) {
        setCloseConfirm(true);
        return;
      }
      allowWindowClose.current = true;
      void currentWindow.close().catch(reason => {
        allowWindowClose.current = false;
        notify(String(reason));
      });
    }).then(dispose => {
      if (active) unlisten = dispose;
      else dispose();
    }).catch(reason => notify(String(reason)));
    return () => {
      active = false;
      unlisten?.();
    };
  }, [currentWindow, language, notify]);

  const refresh = useCallback(async () => {
    setLoading(true);
    setError("");
    try {
      const result = await core<Snapshot>("get_public_state", { language });
      setSnapshot(result);
      const nextRuntime = { ...emptyRuntime, user: result.user, installed: result.installed ?? [], downloads: result.downloads ?? [] };
      runtimeRef.current = nextRuntime;
      downloadsRef.current = nextRuntime.downloads;
      setRuntime(nextRuntime);
    } catch (reason) {
      setError(String(reason));
    } finally {
      setLoading(false);
    }
  }, [language]);

  const refreshRuntime = useCallback(async () => {
    try {
      const result = await core<Runtime>("get_runtime_state");
      runtimeRef.current = result;
      downloadsRef.current = result.downloads ?? [];
      setRuntime(result);
      if (result.alerts?.length) result.alerts.forEach(message => notify(message));
      if (result.notifications?.length) {
        setNotifications(previous => [...result.notifications!, ...previous].filter((item, index, all) =>
          all.findIndex(other => other.id === item.id) === index).slice(0, 50));
        const newest = result.notifications[0];
        const payload = newest.payload && typeof newest.payload === "object" ? newest.payload as Loose : {};
        const title = String(payload.title ?? newest.event_type ?? "New Deadsmile update");
        notify(title);
        if (settings.notifications !== false) void sendBackgroundNotification(title, "Deadsmile Games has a new update.");
      }
      if (result.achievementToasts?.length) {
        const enabled = settings.achievementToasts !== false;
        if (enabled) {
          const first = result.achievementToasts[0];
          const title = typeof first.achievement.title === "string" ? first.achievement.title : "Achievement unlocked";
          notify(title);
          if (settings.notifications !== false) void sendBackgroundNotification("Achievement unlocked", title);
        }
      }
    } catch {
      // Keep the last known runtime snapshot while the worker recovers.
    }
  }, [notify, settings.achievementToasts, settings.notifications]);

  useEffect(() => {
    let alive = true;
    void core<Loose>("get_settings").then(value => {
      if (!alive) return;
      setSettings(value);
      if (typeof value.language === "string" && value.language !== language) setLanguage(value.language);
    }).catch(() => undefined);
    return () => { alive = false; };
  }, []);

  useEffect(() => { void refresh(); }, [refresh]);
  useEffect(() => {
    const timer = window.setInterval(() => setClockNow(Date.now()), 30000);
    return () => window.clearInterval(timer);
  }, []);
  useEffect(() => {
    const timer = window.setInterval(() => { void refreshRuntime(); }, 1500);
    return () => window.clearInterval(timer);
  }, [refreshRuntime]);

  const handleDeepLink = useCallback(async (raw: string) => {
    if (callbackSeen.current.has(raw)) return;
    callbackSeen.current.add(raw);
    try {
      const url = new URL(raw);
      if (url.protocol !== "deadsmile:") return;
      if (url.hostname === "launch") {
        const gameId = url.pathname.startsWith("/") ? url.pathname.slice(1) : url.pathname;
        if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(gameId)) return;
        await currentWindow.unminimize();
        await currentWindow.show();
        await currentWindow.setFocus();
        const fresh = await core<Snapshot>("refresh", { language });
        setSnapshot(fresh);
        await core("launch_game", { gameId });
        await refreshRuntime();
        notify(language === "pt-BR" ? "Jogo iniciado pelo atalho." : language === "es" ? "Juego iniciado desde el acceso directo." : "Game launched from shortcut.");
        return;
      }
      if (url.hostname !== "auth" || url.pathname !== "/callback" || url.port || url.username || url.password || url.hash) return;
      const params = [...url.searchParams.entries()];
      if (params.length !== 2 || params.some(([key]) => key !== "code" && key !== "state") || new Set(params.map(([key]) => key)).size !== 2) return;
      await currentWindow.unminimize();
      await currentWindow.show();
      await currentWindow.setFocus();
      const code = url.searchParams.get("code") ?? "";
      const state = url.searchParams.get("state") ?? "";
      const result = await core<Snapshot>("complete_browser_sign_in", { code, state, language });
      setSnapshot(result);
      setRuntime({ ...emptyRuntime, user: result.user, installed: result.installed ?? [], downloads: result.downloads ?? [] });
      setDrawer(null);
      notify(language === "pt-BR" ? "Login concluído." : "You are signed in.");
    } catch (reason) {
      notify(String(reason));
    }
  }, [currentWindow, language, notify, refreshRuntime]);

  useEffect(() => {
    let disposeOpen: (() => void) | undefined;
    let disposeEvent: (() => void) | undefined;
    let active = true;
    void (async () => {
      try {
        disposeOpen = await onOpenUrl(urls => { for (const url of urls) void handleDeepLink(url); });
        disposeEvent = await listen<string>("deadsmile-deep-link", event => { void handleDeepLink(event.payload); });
        const initial = await getCurrent();
        if (active && initial) for (const url of initial) void handleDeepLink(url.toString());
      } catch {
        // Deep links are only available in the packaged desktop application.
      }
    })();
    return () => {
      active = false;
      disposeOpen?.();
      disposeEvent?.();
    };
  }, [handleDeepLink]);

  useEffect(() => {
    void core<Loose | null>("check_update").then(value => { if (value) setUpdates(value); }).catch(() => undefined);
  }, []);

  const games = snapshot.games ?? [];
  const installedIds = useMemo(() => new Set((runtime.installed ?? []).map(item => item.id ?? item.gameId ?? "")), [runtime.installed]);
  const wishlistIds = useMemo(() => new Set(wishlistData.map(gameIdOf)), [wishlistData]);
  const libraryIds = useMemo(() => new Set(libraryData.map(gameIdOf)), [libraryData]);
  const genres = useMemo(() => [...new Set(games.flatMap(game => game.genres ?? []).filter(Boolean))].sort((a, b) => a.localeCompare(b)), [games]);
  const filteredGames = useMemo(() => {
    let result = games.filter(game => {
      const matchesText = !query.trim() || [
        game.title, game.description, game.shortDescription, game.developer, game.publisher, ...(game.genres ?? []),
      ].join(" ").toLocaleLowerCase().includes(query.trim().toLocaleLowerCase());
      const matchesPrice = priceFilter === "all" || (priceFilter === "free" ? isFree(game) : !isFree(game));
      const matchesGenre = genreFilter === "all" || (game.genres ?? []).includes(genreFilter);
      return matchesText && matchesPrice && matchesGenre;
    });
    result = [...result];
    if (sort === "title") result.sort((a, b) => a.title.localeCompare(b.title));
    if (sort === "price") result.sort((a, b) => Number(a.price ?? 0) - Number(b.price ?? 0));
    if (sort === "newest") result.sort((a, b) => String(b.releaseDate ?? "").localeCompare(String(a.releaseDate ?? "")));
    return result;
  }, [games, query, priceFilter, genreFilter, sort]);

  const searchSuggestions = useMemo(() => {
    const value = query.trim().toLocaleLowerCase();
    if (!value) return [];
    const matches = games.filter(game =>
      [game.title, game.description, game.shortDescription, game.developer, game.publisher, ...(game.genres ?? [])]
        .filter(Boolean).join(" ").toLocaleLowerCase().includes(value)
    ).slice(0, 8).map(game => ({ kind: "game" as const, id: game.id, label: game.title, game }));
    if (matches.length) return matches;
    const actions = [
      { kind: "action" as const, id: "settings", label: translate(language, "Settings"), action: "settings" },
      { kind: "action" as const, id: "news", label: translate(language, "News"), action: "news" },
      { kind: "action" as const, id: "library", label: translate(language, "Library"), action: "library" },
      { kind: "action" as const, id: "wishlist", label: translate(language, "Wishlist"), action: "wishlist" },
      { kind: "action" as const, id: "downloads", label: translate(language, "Downloads"), action: "downloads" },
    ];
    return actions.filter(item => item.label.toLocaleLowerCase().includes(value)).slice(0, 5);
  }, [games, query, language]);

  const installedGames = games.filter(game => installedIds.has(game.id));
  const libraryGames = games.filter(game => game.inLibrary || game.owned || installedIds.has(game.id) || libraryIds.has(game.id));
  const wishlistGames = games.filter(game => wishlistIds.has(game.id));
  const featuredGames = games.filter(game => game.status === "released" && coverOf(game));
  const featured = featuredGames[featuredIndex % Math.max(1, featuredGames.length)] ?? games[0];

  useEffect(() => {
    if (view !== "discover" || settings.rotateBanners === false || featuredPaused || featuredGames.length < 2) return;
    const timer = window.setInterval(() => setFeaturedIndex(value => (value + 1) % featuredGames.length), 9000);
    return () => window.clearInterval(timer);
  }, [view, settings.rotateBanners, featuredPaused, featuredGames.length]);

  const loadLibrary = useCallback(async () => {
    try {
      const result = await core<unknown>("get_library");
      setLibraryData(listOf<Loose>(result));
      setView("library");
      setDetail(null);
    } catch (reason) {
      notify(String(reason));
      if (!snapshot.user) await signIn();
    }
  }, [notify, snapshot.user]);

  const loadWishlist = useCallback(async () => {
    try {
      const result = await core<unknown>("get_wishlist");
      setWishlistData(listOf<Loose>(result));
      setView("wishlist");
      setDetail(null);
    } catch (reason) {
      notify(String(reason));
      if (!snapshot.user) await signIn();
    }
  }, [notify, snapshot.user]);

  const signIn = useCallback(async () => {
    try {
      await core("start_sign_in");
      notify(language === "pt-BR"
        ? "O login foi aberto no navegador. Conclua a autenticação e volte ao Launcher."
        : "Sign-in opened in your browser. Complete it and return to the Launcher.");
    } catch (reason) {
      notify(String(reason));
    }
  }, [language, notify]);

  const openGame = useCallback(async (game: Game) => {
    setDetail({ kind: "game", game });
    setDetailData(null);
    setDetailLoading(true);
    try {
      const [result] = await Promise.all([
        core<Game>("get_game_details", { slug: game.slug, language }),
        snapshot.user ? core<unknown>("get_achievements", { gameId: game.id }).then(value => setAchievementItems(listOf<Loose>(value))).catch(() => setAchievementItems([])) : Promise.resolve(setAchievementItems([])),
      ]);
      setDetailData(result);
    } catch {
      setDetailData(game);
      setAchievementItems([]);
    } finally {
      setDetailLoading(false);
    }
  }, [language, snapshot.user]);

  const openNews = useCallback(async (news: NewsItem) => {
    setDetail({ kind: "news", news });
    setDetailData(null);
    setDetailLoading(true);
    try {
      const result = await core<NewsItem>("get_news_item", { slug: news.slug, language });
      setDetailData(result);
    } catch {
      setDetailData(news);
    } finally {
      setDetailLoading(false);
    }
  }, [language]);

  const toggleWishlist = useCallback(async (game: Game) => {
    if (!snapshot.user) { await signIn(); return; }
    try {
      const result = await core<unknown>("toggle_wishlist", { gameId: game.id });
      setWishlistData(listOf<Loose>(result));
      notify(wishlistIds.has(game.id)
        ? (language === "pt-BR" ? "Removido da lista de desejos." : "Removed from wishlist.")
        : (language === "pt-BR" ? "Adicionado à lista de desejos." : "Added to wishlist."));
    } catch (reason) { notify(String(reason)); }
  }, [language, notify, signIn, snapshot.user, wishlistIds]);

  const runPrimaryAction = useCallback(async (game: Game) => {
    if (installedIds.has(game.id)) {
      if (!snapshot.user) { await signIn(); return; }
      try {
        if (runtime.running.some(item => item.gameId === game.id)) {
          await core("stop_game", { gameId: game.id });
          notify(language === "pt-BR" ? "Jogo encerrado." : language === "es" ? "Juego detenido." : "Game stopped.");
        } else {
          await core("launch_game", { gameId: game.id });
          notify(language === "pt-BR" ? "Jogo iniciado." : language === "es" ? "Juego iniciado." : "Game launched.");
        }
        await refreshRuntime();
      } catch (reason) { notify(String(reason)); }
      return;
    }

    const paid = game.accessType?.toLowerCase() === "paid" && !isFree(game);
    if (paid && !snapshot.user) { await signIn(); return; }
    if (paid && !game.owned && !game.inLibrary) {
      const purchase = safeHttpsUrl(game.purchaseUrl ?? game.purchase_url);
      if (purchase) {
        try { await openUrl(purchase); } catch { notify("Could not open the purchase page."); }
      } else {
        notify(language === "pt-BR" ? "Este jogo exige uma licença vinculada à sua conta." : "This game requires an entitlement linked to your account.");
      }
      return;
    }
    if (paid && game.owned && !game.inLibrary) {
      await verifyPurchaseRef.current(game);
      return;
    }
    if (!game.downloadAvailable) {
      notify(language === "pt-BR" ? "O download ainda não está disponível." : language === "es" ? "La descarga todavía no está disponible." : "The download is not available yet.");
      return;
    }
    if (!snapshot.user) { await signIn(); return; }
    try {
      await core("enqueue_download", { gameId: game.id });
      await refreshRuntime();
      setDrawer("downloads");
    } catch (reason) { notify(String(reason)); }
  }, [installedIds, language, notify, refreshRuntime, signIn, snapshot.user, runtime.running]);

  const checkLauncherUpdates = async () => {
    try {
      const result = await core<Loose | null>("check_update");
      if (result) {
        setUpdates(result);
        notify(language === "pt-BR" ? "Uma atualização do Launcher está disponível." : language === "es" ? "Hay una actualización del Launcher disponible." : "A Launcher update is available.");
      } else {
        notify(t("No launcher update is available."));
      }
    } catch (reason) { notify(String(reason)); }
  };

  const changeView = useCallback((next: View) => {
    setDetail(null);
    setDetailData(null);
    setView(next);
    setAccountMenu(false);
  }, []);

  const openAccount = useCallback(async () => {
    setDrawer("account");
    setAccountMenu(false);
    if (!snapshot.user) return;
    try {
      const [account, privacy, accountSessions, totpState, itch] = await Promise.all([
        core<Loose>("get_account"),
        core<Loose>("get_privacy"),
        core<unknown>("get_account_sessions"),
        core<Loose>("get_totp_status"),
        core<Loose>("get_itch"),
      ]);
      setProfileForm({
        username: String(account.username ?? ""),
        bio: String(account.bio ?? ""),
        websiteUrl: String(account.websiteUrl ?? ""),
        location: String(account.location ?? ""),
      });
      setPrivacyData(privacy);
      setSessions(listOf<Loose>(accountSessions));
      setTotp(totpState);
      setItchConnected(Boolean(itch.connected));
    } catch (reason) { notify(String(reason)); }
  }, [notify, snapshot.user]);

  const saveProfile = async () => {
    try {
      const result = await core<Loose>("update_account", profileForm);
      setSnapshot(value => ({ ...value, user: { ...(value.user ?? {}), ...result } }));
      notify(language === "pt-BR" ? "Perfil atualizado." : "Profile updated.");
    } catch (reason) { notify(String(reason)); }
  };

  const savePrivacy = async () => {
    try {
      const result = await core<Loose>("update_privacy", {
        shareGameActivity: Boolean(privacyData.shareGameActivity),
        sharePlaytime: Boolean(privacyData.shareGameActivity) && Boolean(privacyData.sharePlaytime),
        shareAchievements: Boolean(privacyData.shareAchievements),
      });
      setPrivacyData(result);
      notify(language === "pt-BR" ? "Preferências de privacidade salvas." : "Privacy preferences saved.");
    } catch (reason) { notify(String(reason)); }
  };

  const saveEmail = async () => {
    try {
      await core("request_email_change", emailForm);
      setEmailForm({ email: "", password: "" });
      notify(language === "pt-BR" ? "Solicitação de confirmação enviada." : "Confirmation email requested.");
    } catch (reason) { notify(String(reason)); }
  };

  const saveTotp = async () => {
    try {
      if (totp.enabled) {
        if (!totpToken) { notify("Enter the current authentication code first."); return; }
        await core("disable_totp", { token: totpToken });
        setTotp({ ...totp, enabled: false });
        setTotpSetup(null);
      } else if (totpSetup && totpToken) {
        await core("enable_totp", { token: totpToken });
        setTotp({ ...totp, enabled: true });
        setTotpSetup(null);
      } else if (!totpSetup) {
        const result = await core<Loose>("setup_totp");
        setTotpSetup(result);
      }
      setTotpToken("");
    } catch (reason) { notify(String(reason)); }
  };

  const connectItch = async () => {
    if (!snapshot.user) { await signIn(); return; }
    try {
      await openUrl("https://deadsmilegames.onrender.com/account#games");
      notify(language === "pt-BR"
        ? "Conclua a conexão do itch.io no navegador usando esta mesma conta."
        : "Complete the itch.io connection in your browser using this account.");
      let attempts = 0;
      const timer = window.setInterval(async () => {
        attempts += 1;
        try {
          const status = await core<Loose>("get_itch");
          if (status.connected) {
            window.clearInterval(timer);
            setItchConnected(true);
            await core("sync_library");
            await refresh();
            notify(language === "pt-BR" ? "itch.io conectado e biblioteca sincronizada." : "itch.io connected and library synced.");
          }
        } catch { /* connection may not have completed yet */ }
        if (attempts >= 38) window.clearInterval(timer);
      }, 8000);
    } catch (reason) { notify(String(reason)); }
  };

  const saveSettings = async (next: Loose) => {
    setSettings(next);
    try {
      const targetLanguage = typeof next.language === "string" ? next.language : language;
      const saved = await core<Loose>("save_settings", { ...next, language: targetLanguage });
      setSettings(saved);
      setLanguage(String(saved.language ?? targetLanguage));
      notify(language === "pt-BR" ? "Configurações salvas." : "Settings saved.");
    } catch (reason) { notify(String(reason)); }
  };

  const exitAfterCancellingDownloads = async () => {
    if (closeCancellingRef.current) return;
    closeCancellingRef.current = true;
    setCloseCancelling(true);
    try {
      if ((runtimeRef.current.running ?? []).length > 0) {
        setCloseConfirm(false);
        notify(translate(language, "Close running games before exiting the launcher."));
        return;
      }
      const activeDownloads = downloadsRef.current.filter(isDownloadBusy);
      await Promise.all(activeDownloads.map(job => core("cancel_download", { gameId: job.gameId })));
      let finished = false;
      for (let attempt = 0; attempt < 120; attempt += 1) {
        const latest = await core<Runtime>("get_runtime_state");
        runtimeRef.current = latest;
        downloadsRef.current = latest.downloads ?? [];
        setRuntime(latest);
        if (!downloadsRef.current.some(isDownloadBusy)) { finished = true; break; }
        await new Promise<void>(resolve => window.setTimeout(resolve, 100));
      }
      if (!finished) throw new Error("DOWNLOAD_CANCELLATION_TIMEOUT");
      setCloseConfirm(false);
      allowWindowClose.current = true;
      await currentWindow.close();
    } catch (reason) {
      allowWindowClose.current = false;
      notify(String(reason));
    } finally {
      closeCancellingRef.current = false;
      setCloseCancelling(false);
    }
  };

  const downloadAction = async (job: DownloadJob, action: "pause" | "resume" | "cancel") => {
    try {
      await core(action + "_download", { gameId: job.gameId });
      await refreshRuntime();
    } catch (reason) { notify(String(reason)); }
  };

  const logout = async () => {
    try {
      await core("logout");
      setSnapshot(value => ({ ...value, user: null }));
      setRuntime(value => ({ ...value, user: null }));
      setDrawer(null);
      setLibraryData([]);
      setWishlistData([]);
      notify(language === "pt-BR" ? "Você saiu da conta." : "You have signed out.");
    } catch (reason) { notify(String(reason)); }
  };

  const beginPreorder = async (game: Game) => {
    if (!snapshot.user) { await signIn(); return; }
    if (!game.preorderWindowOpen && !game.preorderRegistered) {
      notify(language === "pt-BR" ? "A janela de pré-registro não está aberta." : language === "es" ? "El período de prerregistro no está abierto." : "The pre-registration window is not open.");
      return;
    }
    if (game.preorderRegistered) {
      try {
        await core("cancel_preorder", { slug: game.slug });
        await refresh();
        notify(language === "pt-BR" ? "Pré-registro cancelado." : language === "es" ? "Prerregistro cancelado." : "Pre-registration cancelled.");
      } catch (reason) { notify(String(reason)); }
      return;
    }
    const names = String(snapshot.user.fullName ?? "").trim().split(/\s+/, 2);
    setPreorderForm({ firstName: names[0] ?? "", lastName: names[1] ?? "", age: "" });
    setPreorderGame(game);
  };

  const submitPreorder = async () => {
    if (!preorderGame) return;
    const age = Number.parseInt(preorderForm.age, 10);
    if (!preorderForm.firstName.trim() || !preorderForm.lastName.trim() || !Number.isInteger(age) || age < 1 || age > 120) {
      notify("Enter your first name, last name and age.");
      return;
    }
    try {
      await core("register_preorder", { slug: preorderGame.slug, firstName: preorderForm.firstName.trim(), lastName: preorderForm.lastName.trim(), age });
      setPreorderGame(null);
      await refresh();
      notify("Pre-registration requested. Check the email linked to your account.");
    } catch (reason) { notify(String(reason)); }
  };

  const checkGameUpdate = async (game: Game) => {
    try {
      const result = await core<{ available: boolean }>("check_game_update", { gameId: game.id });
      await refreshRuntime();
      if (result.available) { setDrawer("downloads"); notify(language === "pt-BR" ? "Atualização adicionada aos downloads." : "Update added to downloads."); }
      else notify(language === "pt-BR" ? "O jogo já está atualizado." : "The game is up to date.");
    } catch (reason) { notify(String(reason)); }
  };

  const verifyPurchase = async (game: Game) => {
    if (!snapshot.user) { await signIn(); return; }
    try {
      await core("verify_purchase", { gameId: game.id });
      await refresh();
      notify(language === "pt-BR" ? "Licença verificada." : "Purchase verified.");
    } catch (reason) { notify(String(reason)); }
  };
  verifyPurchaseRef.current = verifyPurchase;

  const openNotification = (item: Loose) => {
    const payload = item.payload && typeof item.payload === "object" ? item.payload as Loose : {};
    const kind = String(item.event_type ?? "");
    const id = String(payload.gameId ?? payload.game_id ?? payload.id ?? "");
    const slug = String(payload.slug ?? payload.game_slug ?? payload.gameSlug ?? payload.newsSlug ?? "");
    setDrawer(null);
    if (kind.startsWith("news.")) {
      const story = snapshot.news.find(news => news.slug === slug);
      if (story) void openNews(story);
      else changeView("news");
      return;
    }
    const game = games.find(value => value.id === id || value.slug === slug);
    if (game) void openGame(game);
    else changeView("browse");
  };

  const removeGame = async (game: Game) => {
    try {
      await core("uninstall_game", { gameId: game.id });
      await refresh();
      await refreshRuntime();
      notify(language === "pt-BR" ? "Jogo desinstalado." : "Game uninstalled.");
    } catch (reason) { notify(String(reason)); }
  };

  const handleStoreReset = () => {
    setQuery("");
    setPriceFilter("all");
    setGenreFilter("all");
    setSort("newest");
  };

  const isPt = language === "pt-BR";
  const t = (key: string) => translate(language, key);
  const pageTitle = t(view === "discover" ? "Discover" : view === "browse" ? "Browse" : view === "news" ? "News" : view === "library" ? "Library" : "Wishlist");
  const displayedGames = view === "library" ? libraryGames : view === "wishlist" ? wishlistGames : filteredGames;
  const jobs = runtime.downloads ?? snapshot.downloads ?? [];
  const activeDownload = jobs.find(isDownloadBusy);
  const isStoreView = view === "discover" || view === "browse";
  const isLibraryView = view === "library" || view === "wishlist";
  const runningIds = new Set((runtime.running ?? []).map(item => item.gameId));
  const appClasses = [
    "app-frame",
    settings.theme === "light" ? "theme-light" : settings.theme === "system" ? "theme-system" : "",
    settings.navigation === "compact" ? "navigation-compact" : "",
    settings.animations === false ? "no-animations" : "",
    settings.windowsMaterials === false ? "" : "windows-materials"
  ].filter(Boolean).join(" ");

  return (
    <div className={appClasses}>
      <div className="window-chrome" data-tauri-drag-region>
        <div className="preview-navigation" data-tauri-drag-region>
          <button className="preview-brand-button" onClick={() => changeView("discover")} aria-label={t("Store")}>
            <span className="preview-wordmark">DEADSMILE</span><span className="preview-brand-sub">GAMES</span><Icon name="chevron" size={12}/>
          </button>
          <div className="preview-history">
            <button className="preview-history-button" aria-label={t("Back")} onClick={() => detail ? (setDetail(null), setDetailData(null)) : changeView("discover")}><Icon name="back" size={15}/></button>
            <button className="preview-history-button preview-forward" aria-label={t("Forward")} onClick={() => changeView("browse")}><Icon name="back" size={15}/></button>
          </div>
          <nav className="primary-tabs" aria-label="Main navigation">
            <button className={isStoreView ? "active" : ""} onClick={() => changeView("discover")}>{t("Store")}</button>
            <button className={isLibraryView ? "active" : ""} onClick={() => void loadLibrary()}>{t("Library")}</button>
            <button className={view === "news" ? "active" : ""} onClick={() => changeView("news")}>{t("Newswire")}</button>
          </nav>
        </div>

        <div className="topbar-right">
          <button className={"top-icon-button notification-action " + (drawer === "notifications" ? "selected" : "")} onClick={() => setDrawer("notifications")} aria-label={t("Notifications")}>
            <Icon name="bell" size={16}/>{notifications.length > 0 && <i className="notification-count">{Math.min(notifications.length, 9)}</i>}
          </button>
          <button className="top-icon-button" onClick={() => setDrawer("settings")} aria-label={t("Settings")}><Icon name="settings" size={16}/></button>
          <div className="account-wrap">
            <button className="avatar-button" onClick={() => setAccountMenu(value => !value)} aria-label={t("Account menu")}>
              {snapshot.user?.avatarUrl ? <img src={snapshot.user.avatarUrl} alt=""/> : <span>{snapshot.user?.username?.slice(0, 1).toUpperCase() || "D"}</span>}
              {snapshot.user && <i className="online-dot"/>}
            </button>
            {accountMenu && <div className="account-menu">
              {snapshot.user ? (
                <>
                  <div className="account-menu-user"><strong>{snapshot.user.username ?? t("Account")}</strong><small>{snapshot.user.email ?? ""}</small></div>
                  <button onClick={() => void openAccount()}><Icon name="user" size={16}/> {t("My account")}</button>
                  <button onClick={() => setDrawer("settings")}><Icon name="settings" size={16}/> {t("Settings")}</button>
                  <button onClick={() => void logout()}>{t("Sign out")}</button>
                </>
              ) : <button onClick={() => void signIn()}><Icon name="user" size={16}/> {t("Sign in")}</button>}
            </div>}
          </div>
          <div className="window-controls">
            <button aria-label={t("Minimize")} onClick={() => void currentWindow.minimize()}><span>−</span></button>
            <button aria-label={t("Maximize")} onClick={() => void currentWindow.toggleMaximize()}><span>□</span></button>
            <button aria-label={t("Close")} className="close-window" onClick={() => void currentWindow.close()}><Icon name="close" size={13}/></button>
          </div>
        </div>
      </div>

      <div className="launcher-layout">
        <main className="main-region">
          <div className="workspace-toolbar">
            <nav className="workspace-tabs" aria-label="Page navigation">
              {isStoreView && <>
                <button className={view === "discover" ? "active" : ""} onClick={() => changeView("discover")}>{t("Discover")}</button>
                <button className={view === "browse" ? "active" : ""} onClick={() => changeView("browse")}>{t("Browse")}</button>
              </>}
              {isLibraryView && <>
                <button className={view === "library" ? "active" : ""} onClick={() => void loadLibrary()}>{t("Games")}</button>
                <button className={view === "wishlist" ? "active" : ""} onClick={() => void loadWishlist()}>{t("Wishlist")}</button>
              </>}
              {view === "news" && <span>{t("Newswire")}</span>}
            </nav>
            <div className="workspace-toolbar-actions">
              {view !== "news" && <div className="preview-search-wrap">
                <label className="search-box">
                  <Icon name="search" size={15}/>
                  <input value={query} onFocus={() => setSearchFocused(true)} onBlur={() => setSearchFocused(false)} onChange={event => setQuery(event.target.value)} placeholder={t(isLibraryView ? "Search library" : "Search store")} aria-label={t(isLibraryView ? "Search library" : "Search store")}/>
                  {query && <button className="clear-search" onMouseDown={event => event.preventDefault()} onClick={() => setQuery("")} aria-label={t("Clear search")}><Icon name="close" size={13}/></button>}
                </label>
                {searchFocused && query.trim() && <div className="search-suggestions">
                  {searchSuggestions.length === 0 ? <div className="search-suggestion-empty">{language === "pt-BR" ? "Nenhum resultado encontrado." : language === "es" ? "No se encontraron resultados." : "No results found."}</div> :
                    searchSuggestions.map(item => <button key={item.id} className="search-suggestion" onMouseDown={event => event.preventDefault()} onClick={() => {
                      setSearchFocused(false);
                      setQuery("");
                      if (item.kind === "game") void openGame(item.game);
                      else if (item.action === "settings") setDrawer("settings");
                      else if (item.action === "downloads") setDrawer("downloads");
                      else if (item.action === "library") void loadLibrary();
                      else if (item.action === "wishlist") void loadWishlist();
                      else if (item.action === "news") changeView("news");
                    }}>
                      {item.kind === "game" ? <><span className="suggestion-cover">{coverOf(item.game) ? <img src={coverOf(item.game)} alt=""/> : item.game.title.slice(0,1)}</span><span>{item.label}</span></> : <><Icon name={item.action === "settings" ? "settings" : item.action === "downloads" ? "download" : item.action === "library" ? "library" : item.action === "wishlist" ? "heart" : "news"} size={16}/><span>{item.label}</span></>}
                    </button>)}
                </div>}
              </div>}
              {view !== "news" && <label className="sort-control"><span>{t("Show")}:</span><select value={sort} onChange={event => setSort(event.target.value)}><option value="newest">{t("New Release")}</option><option value="title">{t("Alphabetical")}</option><option value="price">{t("Price")}</option></select><Icon name="chevron" size={12}/></label>}
              {isStoreView && <button className={"filter-toggle " + (filterOpen ? "active" : "")} onClick={() => setFilterOpen(value => !value)}><Icon name="filter" size={15}/>{t("Filters")}</button>}
            </div>
          </div>
          <div className="content-scroll">
            {detail ? (
              <section className="detail-view">
                <button className="detail-back" onClick={() => { setDetail(null); setDetailData(null); }}><Icon name="back" size={16}/> Back to {detail.kind === "game" ? "store" : "news"}</button>
                {detailLoading && <div className="detail-loading">{t("Loading details…")}</div>}
                {detail.kind === "game" && (() => {
                  const game = (detailData as Game | null) ?? detail.game;
                  const videoCandidate = safeHttpsUrl(game.backgroundVideo || game.trailerUrl);
                  const video = videoCandidate && /\.mp4$/i.test(new URL(videoCandidate).pathname) ? videoCandidate : "";
                  const screenshots = screenshotsOf(game);
                  const installed = installedIds.has(game.id);
                  const inWishlist = wishlistIds.has(game.id);
                  const storedPlaytime = snapshot.playtime?.[game.id] ?? 0;
                  const runningSession = runtime.running.find(item => item.gameId === game.id);
                  const livePlaytime = runningSession?.startedAt ? Math.max(0, (clockNow - new Date(runningSession.startedAt).getTime()) / 1000) : 0;
                  const playedSeconds = storedPlaytime + livePlaytime;
                  const releaseCountdown = game.status !== "released" ? formatReleaseCountdown(game.releaseAt, clockNow, language) : "";
                  return (
                    <>
                      <div className="detail-hero">
                        {video && settings.videoBackgrounds !== false && <video className="detail-video" src={video} poster={coverOf(game)} autoPlay muted loop playsInline/>}
                        {!video && coverOf(game) && <img className="detail-backdrop" src={coverOf(game)} alt=""/>}
                        <div className="detail-shade"/>
                        <div className="detail-copy">
                          <span className="eyebrow">{t("Base game")}</span>
                          <h1>{game.title}</h1>
                          <p>{game.shortDescription ?? game.description ?? ""}</p>
                          <div className="detail-meta">{(game.genres ?? []).slice(0, 4).join(" · ")}</div>
                          <div className="detail-actions">
                            <button className="primary-action" onClick={() => void (game.status !== "released" ? beginPreorder(game) : runPrimaryAction(game))}>
                              {installed ? t(runningIds.has(game.id) ? "Stop" : "Play") :
                                game.status !== "released" ? t(game.preorderRegistered ? "Pre-registered" : game.preorderWindowOpen ? "Pre-register" : "Coming soon") :
                                t("Install")}
                            </button>
                            <button className={"square-action " + (inWishlist ? "liked" : "")} onClick={() => void toggleWishlist(game)} aria-label={t("Add to wishlist")}><Icon name="heart"/></button>
                            {installed && <button className="square-action" onClick={() => void checkGameUpdate(game)} aria-label={t("Update game")}><Icon name="refresh"/></button>}
                            {installed && <button className="square-action" onClick={() => void removeGame(game)} aria-label={t("Uninstall")}><Icon name="download"/></button>}
                          </div>
                          {installed && <button className="secondary-action detail-update" onClick={() => void checkGameUpdate(game)}>{t("Update game")}</button>}
                          {!installed && game.accessType === "paid" && game.owned && !game.inLibrary && <button className="secondary-action" onClick={() => void verifyPurchase(game)}>{t("Verify purchase")}</button>}
                          {Array.isArray(game.offers) && game.offers.filter(offer => typeof offer.href === "string" && offer.href.startsWith("https://") && (offer.provider === "itch" || offer.provider === "microsoft")).map(offer => {
                            const href = offer.href as string;
                            const provider = offer.provider === "itch" ? "itch.io" : "Microsoft Store";
                            const safe = offer.provider === "itch" ? (() => { try { const host = new URL(href).hostname; return host === "itch.io" || host.endsWith(".itch.io"); } catch { return false; } })() : true;
                            return safe ? <button className="secondary-action" key={href} onClick={() => void openUrl(href)}>{t(isFree(game) ? "Get on " : "Buy on ")}{provider}</button> : null;
                          })}
                          {game.status !== "released" && game.preorderEnabled && (game.preorderRegistered || game.preorderWindowOpen) && (
                            <button className="secondary-action" onClick={() => void beginPreorder(game)}>{t(game.preorderRegistered ? "Cancel pre-registration" : "Register for launch")}</button>
                          )}
                        </div>
                      </div>
                      <div className="detail-description">
                        <div>
                          <span className="eyebrow">{t("About this game")}</span>
                          <h2>About {game.title}</h2>
                          <p>{game.description ?? game.shortDescription ?? t("No description available.")}</p>
                          {screenshots.length > 0 && <div className="screenshot-strip">{screenshots.slice(0, 5).map((image, index) => <button className="screenshot-thumb" key={image + index} onClick={() => { setGalleryImages(screenshots); setGalleryIndex(index); setGalleryZoom(1); }}><img src={image} alt={game.title + " screenshot " + (index + 1)}/></button>)}</div>}
                        </div>
                        <aside className="detail-price">
                          <span>{priceOf(game, language)}</span>
                          <small>{game.developer ?? game.publisher ?? "Deadsmile Games"}</small>
                          <small>{installed ? t("Installed") : game.downloadAvailable ? t("Download available") : t("Unavailable")}</small>
                          {playedSeconds > 0 && <small>{t("Time played")}: {formatPlaytime(playedSeconds, language)}</small>}
                          {releaseCountdown && <div className="release-countdown"><small>{t("Release date")}</small><strong>{releaseCountdown}</strong></div>}
                        </aside>
                      </div>
                      {game.microsoftStore && <section className="store-information">
                        <div><span className="eyebrow">{t("Store information")}</span><h2>Microsoft Store</h2></div>
                        {(() => {
                          const store = game.microsoftStore ?? {};
                          const ratings = [
                            ...(store.primaryRating && typeof store.primaryRating === "object" ? [store.primaryRating as Loose] : []),
                            ...(Array.isArray(store.ratings) ? store.ratings : [])
                          ];
                          const targetSystem = language === "pt-BR" ? "DJCTQ" : language === "es" ? "PEGI" : "ESRB";
                          const rating = ratings.find(item =>
                            String(item.system ?? "").toUpperCase() === targetSystem ||
                            String(item.id ?? "").toUpperCase().startsWith(targetSystem + ":")
                          );
                          const ratingSystem = String(rating?.system ?? targetSystem);
                          const ratingLabel = String(rating?.rating ?? rating?.value ?? rating?.label ?? "");
                          const ratingDescription = String(rating?.description ?? rating?.label ?? "");
                          const ratingImage = safeHttpsUrl(rating?.imageUrl ?? rating?.image ?? rating?.iconUrl);
                          const storeUrl = safeHttpsUrl(store.storeUrl ?? store.url);
                          const privacyUrl = safeHttpsUrl(store.privacyUrl);
                          const publisher = String(store.publisher ?? store.developer ?? "");
                          const publisherUrl = publisher ? "https://apps.microsoft.com/search/publisher?name=" + encodeURIComponent(publisher) + "&hl=" + encodeURIComponent(language) + "&gl=" + (language === "pt-BR" ? "BR" : language === "es" ? "ES" : "US") : "";
                          const releaseNotes = Array.isArray(store.releaseNotes) ? store.releaseNotes.map(note => String(note)).join("\n") : String(store.releaseNotes ?? "");
                          return <div className="store-info-content">
                            <div className="store-rating">
                              {ratingImage ? <img src={ratingImage} alt={ratingSystem + " " + ratingLabel}/> : <span className="rating-pending">{t("Pending rating")}</span>}
                              <div><strong>{ratingSystem} {ratingLabel}</strong><small>{ratingDescription || (store.stale ? "Store metadata may be out of date." : "")}</small></div>
                            </div>
                            <div className="store-meta">
                              {typeof store.version === "string" && store.version.length > 0 && <small>{t("Version")}: {store.version}</small>}
                              {typeof store.updatedAt === "string" && store.updatedAt.length > 0 && <small>{t("Last updated")}: {displayDate(store.updatedAt)}</small>}
                              {store.stale === true && <small>{language === "pt-BR" ? "Informações da loja podem estar desatualizadas." : "Store information may be out of date."}</small>}
                            </div>
                            {releaseNotes && <p className="store-release-notes">{releaseNotes}</p>}
                            <div className="store-links">
                              {storeUrl && <button className="secondary-action" onClick={() => void openUrl(storeUrl)}>{t("View in Microsoft Store")}</button>}
                              {privacyUrl && <button className="text-action" onClick={() => void openUrl(privacyUrl)}>{t("Privacy policy")}</button>}
                              {publisherUrl && <button className="text-action" onClick={() => void openUrl(publisherUrl)}>{language === "pt-BR" ? "Mais deste publicador" : language === "es" ? "Más de este editor" : "More from this publisher"}</button>}
                              {!rating && targetSystem === "ESRB" && <button className="text-action" onClick={() => void openUrl("https://www.esrb.org/ratings-guide/")}>{t("Visit ESRB ratings guide")}</button>}
                            </div>
                          </div>;
                        })()}
                      </section>}
                      {snapshot.user && <section className="achievement-section"><div className="section-heading"><div><span className="eyebrow">{t("Game progress").toUpperCase()}</span><h2>{t("Achievements")}</h2></div></div>
                        {achievementItems.length === 0 ? <p className="empty-achievements">{t("No achievements yet.")}</p> : <div className="achievement-grid">{achievementItems.map((achievement, index) => {
                          const unlocked = Boolean(achievement.unlocked_at ?? achievement.unlockedAt);
                          const hidden = Boolean(achievement.hidden) && !unlocked;
                          return <article className={"achievement-card " + (unlocked ? "unlocked" : "")} key={String(achievement.key ?? index)}><span className="achievement-state">{unlocked ? t("UNLOCKED") : t("LOCKED")} · {Number(achievement.points ?? 0)} XP</span><strong>{hidden ? t("Hidden achievement") : String(achievement.title ?? t("Achievement"))}</strong><p>{hidden ? "" : String(achievement.description ?? "")}</p></article>;
                        })}</div>}
                      </section>}
                    </>
                  );
                })()}
                {detail.kind === "news" && (() => {
                  const news = (detailData as NewsItem | null) ?? detail.news;
                  const image = news.image ?? news.coverImage ?? "";
                  return (
                    <article className="news-detail">
                      <span className="eyebrow">DEADSMILE NEWSWIRE</span>
                      <h1>{news.title}</h1>
                      <div className="news-date">{displayDate(news.publishedAt ?? news.published_at)}</div>
                      {image && <img src={image} alt=""/>}
                      {news.excerpt && <p className="news-excerpt">{news.excerpt}</p>}
                      <div className="news-body">{plainNewsBody(news.body ?? news.content ?? news.article ?? news.excerpt)}</div>
                      {(() => {
                        const slug = String(news.game_slug ?? news.gameSlug ?? "");
                        const related = games.find(game => game.slug === slug);
                        return related ? <section className="related-game">
                          <span className="eyebrow">{t("Related game").toUpperCase()}</span>
                          <button className="related-game-button" onClick={() => void openGame(related)}>
                            <span className="related-game-cover">{coverOf(related) ? <img src={coverOf(related)} alt=""/> : related.title.slice(0,1)}</span>
                            <strong>{related.title}</strong>
                            <span>{t("View game")}</span>
                          </button>
                        </section> : null;
                      })()}
                    </article>
                  );
                })()}
              </section>
            ) : (
              <>
                {view === "news" ? (
                  <section className="news-page">
                    <div className="section-heading"><div><span className="eyebrow">{t("Updates from the studio").toUpperCase()}</span><h1>{t("News")}</h1></div></div>
                    <div className="news-grid">
                      {snapshot.news.map(item => (
                        <button className="news-card" key={item.slug} onClick={() => void openNews(item)}>
                          <div className="news-image">{(item.image || item.coverImage) && <img src={String(item.image || item.coverImage)} alt=""/>}</div>
                          <div className="news-copy"><span className="eyebrow">NEWSWIRE</span><h2>{item.title}</h2><p>{item.excerpt ?? ""}</p><small>{displayDate(item.publishedAt ?? item.published_at)}</small></div>
                        </button>
                      ))}
                    </div>
                    {!loading && snapshot.news.length === 0 && <div className="empty-state">{t("No news published yet.")}</div>}
                  </section>
                ) : view === "library" || view === "wishlist" ? (
                  <section className="store-content">
                    <div className="store-toolbar">
                      <div><div className="eyebrow">{t("Your games").toUpperCase()}</div><h1>{pageTitle}</h1></div>
                      <div className="toolbar-controls"><button className="filter-toggle" onClick={() => void refresh()}><Icon name="refresh" size={15}/> {t("Refresh")}</button></div>
                    </div>
                    {!snapshot.user ? (
                      <div className="account-gate"><div className="gate-icon"><Icon name={view === "library" ? "library" : "heart"} size={26}/></div><h2>{t("Sign in to continue")}</h2><p>{t("Manage games linked to your Deadsmile Games account.")}</p><button className="primary-action" onClick={() => void signIn()}>{t("Sign in")}</button></div>
                    ) : (
                      <div className="catalog-grid library-grid">
                        {displayedGames.map(game => (
                          <GameCard key={game.id} game={game} installed={installedIds.has(game.id)} inWishlist={wishlistIds.has(game.id)} language={language} showPrice={false}
                            onOpen={() => void openGame(game)} onWishlist={() => void toggleWishlist(game)} onPrimary={() => void runPrimaryAction(game)}/>
                        ))}
                        {displayedGames.length === 0 && <div className="empty-state">{view === "library" ? t("Your library is empty.") : t("Your wishlist is empty.")}</div>}
                      </div>
                    )}
                  </section>
                ) : (
                  <section className="store-content">
                    {view === "discover" && featured && (
                      <div className="discover-hero" style={{ backgroundImage: coverOf(featured) ? "url('" + coverOf(featured) + "')" : undefined }}>
                        <div className="discover-overlay"/>
                        <div className="discover-copy">
                          <span className="eyebrow">{isPt ? "ESCOLHA SUA PRÓXIMA AVENTURA" : language === "es" ? "ELIGE TU PRÓXIMA AVENTURA" : "PICK YOUR NEXT ADVENTURE"}</span>
                          <h1>{featured.title}</h1>
                          <p>{featured.shortDescription ?? featured.description ?? ""}</p>
                          <div className="discover-actions"><button className="primary-action" onClick={() => void openGame(featured)}>{t("View details")}</button>{featuredGames.length > 1 && <button className="secondary-action" onClick={() => setFeaturedPaused(value => !value)}>{featuredPaused ? t("Resume") : t("Pause")}</button>}</div>
                        </div>
                      </div>
                    )}
                    <div className="store-toolbar">
                      <div><div className="eyebrow">{view === "discover" ? "PICK YOUR NEXT ADVENTURE" : "EXPLORE THE CATALOG"}</div><h1>{pageTitle}</h1></div>
                      <div className="toolbar-controls">
                        <label className="sort-control"><span>{t("Show")}:</span><select value={sort} onChange={event => setSort(event.target.value)}><option value="newest">{t("New Release")}</option><option value="title">{t("Alphabetical")}</option><option value="price">{t("Price")}</option></select><Icon name="chevron" size={13}/></label>
                        <button className={"filter-toggle " + (filterOpen ? "active" : "")} onClick={() => setFilterOpen(value => !value)}><Icon name="filter" size={16}/> {t("Filters")}</button>
                      </div>
                    </div>

                    {updates && <div className="update-banner"><div><strong>{t("Launcher update available")} — {String(updates.version ?? "")}</strong><span>{String(updates.name ?? t("A new version is ready."))}</span></div><button onClick={() => { const url = updates.url; if (typeof url === "string" && url.startsWith("https://")) void openUrl(url); }}>{t("View release")} <Icon name="external" size={14}/></button></div>}
                    {error && <div className="error-strip"><span>{error}</span><button onClick={() => void refresh()}><Icon name="refresh" size={15}/> {t("Retry")}</button></div>}
                    {loading ? <div className="loading-grid">{Array.from({ length: 8 }, (_, index) => <div className="skeleton-card" key={index}><div/><i/><i/></div>)}</div> : (
                      <div className={"catalog-layout " + (filterOpen ? "" : "filters-hidden")}>
                        <div className="catalog-grid">
                          {filteredGames.map(game => (
                            <GameCard key={game.id} game={game} installed={installedIds.has(game.id)} inWishlist={wishlistIds.has(game.id)} language={language} showPrice={true}
                              onOpen={() => void openGame(game)} onWishlist={() => void toggleWishlist(game)} onPrimary={() => void runPrimaryAction(game)}/>
                          ))}
                          {filteredGames.length === 0 && <div className="empty-state">{t("No games match these filters.")}</div>}
                        </div>
                        {filterOpen && (
                          <aside className="filter-panel">
                            <div className="filter-heading"><strong>{t("Filters")}</strong><button onClick={handleStoreReset}>{t("Reset")}</button></div>
                            <label className="filter-search"><Icon name="search" size={14}/><input value={query} onChange={event => setQuery(event.target.value)} placeholder={t("Keywords")}/></label>
                            <details><summary>{t("Events")}</summary><p className="filter-muted">{t("No active events")}</p></details>
                            <details><summary>{t("Price")}</summary>
                              <label className="filter-option"><input type="radio" checked={priceFilter === "all"} onChange={() => setPriceFilter("all")}/> {t("Any price")}</label>
                              <label className="filter-option"><input type="radio" checked={priceFilter === "free"} onChange={() => setPriceFilter("free")}/> {t("Free")}</label>
                              <label className="filter-option"><input type="radio" checked={priceFilter === "paid"} onChange={() => setPriceFilter("paid")}/> {t("Paid")}</label>
                            </details>
                            <details><summary>{t("Genre")}</summary>
                              <select className="filter-select" value={genreFilter} onChange={event => setGenreFilter(event.target.value)}><option value="all">{t("All genres")}</option>{genres.map(genre => <option key={genre} value={genre}>{genre}</option>)}</select>
                            </details>
                            <details><summary>{t("Features")}</summary><p className="filter-muted">{t("Game features")}</p></details>
                            <details open><summary>{t("Types")}</summary><label className="filter-option"><input type="checkbox" disabled/> {t("Apps")}</label><label className="filter-option"><input type="checkbox" disabled/> {t("Editor")}</label></details>
                          </aside>
                        )}
                      </div>
                    )}
                    {view === "discover" && settings.showNewswireOnHome !== false && snapshot.news.length > 0 && <section className="home-news"><div className="home-news-heading"><div><span className="eyebrow">DEADSMILE NEWSWIRE</span><h2>{t("News")}</h2></div><button className="text-action" onClick={() => changeView("news")}>{t("View all")}</button></div><div className="home-news-grid">{snapshot.news.slice(0, 3).map(item => <button className="home-news-card" key={item.slug} onClick={() => void openNews(item)}>{(item.image || item.coverImage) && <img src={String(item.image || item.coverImage)} alt=""/>}<strong>{item.title}</strong><small>{displayDate(item.publishedAt ?? item.published_at)}</small></button>)}</div></section>}
                  </section>
                )}
              </>
            )}
          </div>
        </main>

        <aside className="preview-social-rail">
          <div className="social-rail-heading">{t("Activity")}</div>
          {snapshot.user ? (
            <button className="social-account" onClick={() => void openAccount()}>
              <span className="social-avatar">{snapshot.user.avatarUrl ? <img src={snapshot.user.avatarUrl} alt=""/> : (snapshot.user.username ?? "D").slice(0,1).toUpperCase()}</span>
              <span><strong>{snapshot.user.username ?? t("Account")}</strong><small>{snapshot.user.email ?? ""}</small></span>
              <Icon name="chevron" size={12}/>
            </button>
          ) : (
            <div className="social-signin"><span>{t("Sign in to your account")}</span><button onClick={() => void signIn()}>{t("Sign in")}</button></div>
          )}
          <div className="social-section-heading">
            <strong>{t("Notifications")}</strong>
            <button onClick={() => setDrawer("notifications")}>{t("View all")}</button>
          </div>
          <div className="social-notifications">
            {notifications.slice(0, 7).map((item, index) => {
              const payload = item.payload && typeof item.payload === "object" ? item.payload as Loose : {};
              return <button className="social-notification" key={String(item.id ?? index)} onClick={() => openNotification(item)}>
                <span className="social-notification-kind">{String(item.event_type ?? "UPDATE").replace(".", " · ").toUpperCase()}</span>
                <strong>{String(payload.title ?? "Deadsmile Games update")}</strong>
                <small>{displayDate(item.created_at ?? item.createdAt)}</small>
              </button>;
            })}
            {notifications.length === 0 && <div className="social-empty">{t("No recent activity.")}</div>}
          </div>
          <div className="social-rail-bottom">
            <button onClick={() => setDrawer("settings")}><Icon name="settings" size={14}/>{t("Settings")}</button>
            <button onClick={() => setDrawer("downloads")}><Icon name="download" size={14}/>{t("Downloads")}</button>
          </div>
        </aside>
      </div>

      <footer className="preview-footer">
        <div className="recent-games-wrap">
          <button className="recent-button" onClick={() => setRecentOpen(value => !value)}><Icon name="clock" size={14}/>{t("Recent")}<Icon name="chevron" size={11}/></button>
          {recentOpen && <div className="recent-games-menu">
            {installedGames.length > 0 ? installedGames.slice(0, 8).map(game => <button key={game.id} onClick={() => { setRecentOpen(false); void runPrimaryAction(game); }}><span className="recent-game-cover">{coverOf(game) ? <img src={coverOf(game)} alt=""/> : game.title.slice(0,1)}</span><span>{game.title}</span></button>) : <span className="recent-empty">{t("Installed games appear here")}</span>}
          </div>}
        </div>
        <button className="downloads-footer-button" onClick={() => setDrawer("downloads")}><Icon name="download" size={14}/>{t("Downloads")}{jobs.some(isDownloadBusy) && <span className="downloads-count">{jobs.filter(isDownloadBusy).length}</span>}</button>
        <div className="footer-download-state">
          {activeDownload && <><span>{activeDownload.title}</span><span className="footer-progress"><i style={{width: Math.max(0,Math.min(100,activeDownload.percent))+"%"}}/></span><small>{Math.round(activeDownload.percent)}%</small></>}
        </div>
      </footer>

      {drawer && (
        <div className="overlay" onMouseDown={event => { if (event.target === event.currentTarget) setDrawer(null); }}>
          {drawer === "notifications" && (
            <section className="side-drawer">
              <header><div><span className="eyebrow">{t("Account activity").toUpperCase()}</span><h2>{t("Notifications")}</h2></div><div className="notification-drawer-actions"><button className="text-action" onClick={() => setNotifications([])}>{t("Clear all")}</button><button className="icon-button" onClick={() => setDrawer(null)}><Icon name="close"/></button></div></header>
              <div className="drawer-content notification-list">
                {notifications.length === 0 ? <div className="drawer-empty"><Icon name="bell" size={28}/><strong>{t("You are all caught up.")}</strong><span>{t("Game releases, updates and news will appear here.")}</span></div> : notifications.map((item, index) => {
                  const payload = item.payload && typeof item.payload === "object" ? item.payload as Loose : {};
                  return <button className="notification-row" key={String(item.id ?? index)} onClick={() => openNotification(item)}><span className="notification-kind">{String(item.event_type ?? "UPDATE").replace(".", " · ").toUpperCase()}</span><strong>{String(payload.title ?? "Deadsmile Games update")}</strong><small>{displayDate(item.created_at ?? item.createdAt)}</small></button>;
                })}
              </div>
            </section>
          )}

          {drawer === "downloads" && (
            <section className="side-drawer">
              <header><div><span className="eyebrow">{t("Download manager").toUpperCase()}</span><h2>{t("Downloads")}</h2></div><button className="icon-button" onClick={() => setDrawer(null)}><Icon name="close"/></button></header>
              <div className="drawer-content">
                {jobs.length === 0 ? <div className="drawer-empty"><Icon name="download" size={28}/><strong>{t("No active downloads")}</strong><span>{t("Downloads, paused jobs and completed installations will appear here.")}</span></div> :
                  jobs.map(job => (
                    <div className="download-row" key={job.gameId}>
                      <div className="download-row-head"><strong>{job.title}</strong><span>{downloadStatus(language, job.status)}</span></div>
                      <div className="download-progress"><i style={{ width: Math.max(0, Math.min(100, job.percent)) + "%" }}/></div>
                      <div className="download-row-foot"><span>{bytesOf(job.received)} / {bytesOf(job.total)}</span><div>
                        {job.status === "downloading" && <button onClick={() => void downloadAction(job, "pause")}>{t("Pause")}</button>}
                        {(job.status === "paused" || job.status === "failed") && <button onClick={() => void downloadAction(job, "resume")}>{t("Resume")}</button>}
                        {!["complete", "committing"].includes(job.status) && <button onClick={() => void downloadAction(job, "cancel")}>{t("Cancel")}</button>}
                      </div></div>
                      {job.error && <small className="error-text">{job.error}</small>}
                    </div>
                  ))}
              </div>
            </section>
          )}

          {drawer === "settings" && (
            <section className="settings-drawer">
              <header><div><span className="eyebrow">{t("Preferences").toUpperCase()}</span><h2>{t("Settings")}</h2></div><button className="icon-button" onClick={() => setDrawer(null)}><Icon name="close"/></button></header>
              <div className="drawer-content settings-content">
                <label className="settings-field"><span>{t("Language")}</span><select value={language} onChange={event => { const value = event.target.value; setLanguage(value); void saveSettings({ ...settings, language: value }); }}><option value="pt-BR">Português (Brasil)</option><option value="en">English</option><option value="es">Español</option></select></label>
                <label className="settings-field"><span>{t("Theme")}</span><select value={String(settings.theme ?? "dark")} onChange={event => void saveSettings({ ...settings, theme: event.target.value })}><option value="dark">{t("Dark")}</option><option value="light">{t("Light")}</option><option value="system">{t("System")}</option></select></label>
                <label className="settings-field"><span>{t("Navigation layout")}</span><select value={String(settings.navigation ?? "expanded")} onChange={event => void saveSettings({ ...settings, navigation: event.target.value })}><option value="expanded">{t("Expanded")}</option><option value="compact">{t("Compact")}</option></select></label>
                <button className="secondary-action settings-update-check" onClick={() => void checkLauncherUpdates()}>{t("Check for updates")}</button>
                <SettingToggle label={t("Animations")} value={settings.animations !== false} onChange={value => void saveSettings({ ...settings, animations: value })}/>
                <SettingToggle label={t("Windows materials")} value={settings.windowsMaterials !== false} onChange={value => void saveSettings({ ...settings, windowsMaterials: value })}/>
                <SettingToggle label={t("Rotate featured images")} value={settings.rotateBanners !== false} onChange={value => void saveSettings({ ...settings, rotateBanners: value })}/>
                <SettingToggle label={t("Achievement notifications")} value={settings.achievementToasts !== false} onChange={value => void saveSettings({ ...settings, achievementToasts: value })}/>
                <SettingToggle label={t("Update and release notifications")} value={settings.notifications !== false} onChange={value => void saveSettings({ ...settings, notifications: value })}/>
                <SettingToggle label={t("Play video backgrounds")} value={settings.videoBackgrounds !== false} onChange={value => void saveSettings({ ...settings, videoBackgrounds: value })}/>
                <SettingToggle label={t("Show Newswire on Home")} value={settings.showNewswireOnHome !== false} onChange={value => void saveSettings({ ...settings, showNewswireOnHome: value })}/>
              </div>
            </section>
          )}

          {drawer === "account" && (
            <section className="account-drawer">
              <header><div><span className="eyebrow">{t("Deadsmile account").toUpperCase()}</span><h2>{t("Account")}</h2></div><button className="icon-button" onClick={() => setDrawer(null)}><Icon name="close"/></button></header>
              {!snapshot.user ? (
                <div className="drawer-empty"><Icon name="user" size={28}/><strong>{t("Sign in to your account")}</strong><span>{t("Connect your account to use the library, downloads, wishlist and cloud features.")}</span><button className="primary-action" onClick={() => void signIn()}>{t("Sign in")}</button></div>
              ) : (
                <div className="drawer-content account-content">
                  <div className="account-profile">
                    <div className="account-avatar">{snapshot.user.avatarUrl ? <img src={snapshot.user.avatarUrl} alt=""/> : (snapshot.user.username ?? "D").slice(0, 1).toUpperCase()}</div>
                    <div><strong>{snapshot.user.username ?? "Deadsmile user"}</strong><small>{snapshot.user.email ?? ""}</small></div>
                    <button className="text-action" onClick={() => void logout()}>{t("Sign out")}</button>
                  </div>
                  <section className="account-section">
                    <h3>{t("Profile")}</h3>
                    <label className="settings-field"><span>{t("Username")}</span><input value={profileForm.username} onChange={event => setProfileForm({ ...profileForm, username: event.target.value })}/></label>
                    <label className="settings-field"><span>{t("Bio")}</span><textarea value={profileForm.bio} onChange={event => setProfileForm({ ...profileForm, bio: event.target.value })}/></label>
                    <label className="settings-field"><span>{t("Website")}</span><input value={profileForm.websiteUrl} onChange={event => setProfileForm({ ...profileForm, websiteUrl: event.target.value })}/></label>
                    <label className="settings-field"><span>{t("Location")}</span><input value={profileForm.location} onChange={event => setProfileForm({ ...profileForm, location: event.target.value })}/></label>
                    <button className="secondary-action" onClick={() => void saveProfile()}>{t("Save profile")}</button>
                  </section>

                  <section className="account-section">
                    <h3>{t("Email address")}</h3>
                    <label className="settings-field"><span>{t("New email")}</span><input type="email" value={emailForm.email} onChange={event => setEmailForm({ ...emailForm, email: event.target.value })}/></label>
                    <label className="settings-field"><span>{t("Current password")}</span><input type="password" value={emailForm.password} onChange={event => setEmailForm({ ...emailForm, password: event.target.value })}/></label>
                    <button className="secondary-action" onClick={() => void saveEmail()}>{t("Request email change")}</button>
                  </section>

                  <section className="account-section">
                    <h3>{t("Privacy")}</h3>
                    <SettingToggle label={t("Share game activity")} value={Boolean(privacyData.shareGameActivity)} onChange={value => setPrivacyData({ ...privacyData, shareGameActivity: value })}/>
                    <SettingToggle label={t("Share playtime")} value={Boolean(privacyData.sharePlaytime)} onChange={value => setPrivacyData({ ...privacyData, sharePlaytime: value })}/>
                    <SettingToggle label={t("Share achievements")} value={Boolean(privacyData.shareAchievements)} onChange={value => setPrivacyData({ ...privacyData, shareAchievements: value })}/>
                    <button className="secondary-action" onClick={() => void savePrivacy()}>{t("Save privacy settings")}</button>
                  </section>

                  <section className="account-section">
                    <h3>{t("Two-step verification")}</h3>
                    <p className="account-hint">{totp.enabled ? t("Two-step verification is enabled.") : t("Protect your account with an authenticator app.")}</p>
                    {totpSetup && <div className="totp-setup"><QRCodeSVG value={String(totpSetup.otpauthUrl ?? totpSetup.otpauth_uri ?? ("otpauth://totp/" + encodeURIComponent("Deadsmile Games:" + (snapshot.user?.email ?? snapshot.user?.username ?? "account")) + "?secret=" + encodeURIComponent(String(totpSetup.secret ?? "")) + "&issuer=Deadsmile%20Games&algorithm=SHA1&digits=6&period=30"))} size={152} bgColor="#ffffff" fgColor="#111111"/><code>{String(totpSetup.secret ?? "")}</code></div>}
                    {(totp.enabled || totpSetup) && <label className="settings-field"><span>{t("Authentication code")}</span><input inputMode="numeric" value={totpToken} onChange={event => setTotpToken(event.target.value)} maxLength={8}/></label>}
                    <button className="secondary-action" onClick={() => void saveTotp()}>{totp.enabled ? t("Disable two-step verification") : totpSetup ? t("Confirm and enable") : t("Set up two-step verification")}</button>
                  </section>

                  <section className="account-section">
                    <h3>{t("itch.io integration")}</h3>
                    <p className="account-hint">{itchConnected ? t("Connected to itch.io.") : t("Connect itch.io to sync eligible purchases.")}</p>
                    <button className="secondary-action" onClick={() => void (itchConnected
                      ? core("disconnect_itch").then(() => setItchConnected(false)).catch(reason => notify(String(reason)))
                      : connectItch())}>{itchConnected ? t("Disconnect itch.io") : t("Connect itch.io")}</button>
                  </section>

                  <section className="account-section">
                    <h3>{t("Active sessions")}</h3>
                    {sessions.map((session, index) => (
                      <div className="session-row" key={String(session.id ?? index)}>
                        <div><strong>{String(session.device ?? session.userAgent ?? "Device")}</strong><small>{String(session.location ?? session.createdAt ?? "")}</small></div>
                        {session.current ? <span>{t("Current")}</span> : <button onClick={async () => {
                          try { await core("revoke_session", { sessionId: String(session.id ?? "") }); setSessions(items => items.filter(item => item.id !== session.id)); }
                          catch (reason) { notify(String(reason)); }
                        }}>{t("Revoke")}</button>}
                      </div>
                    ))}
                  </section>
                </div>
              )}
            </section>
          )}
        </div>
      )}

      {closeConfirm && <div className="preorder-modal-backdrop" onMouseDown={event => { if (event.target === event.currentTarget && !closeCancelling) setCloseConfirm(false); }}>
        <section className="preorder-modal" role="dialog" aria-modal="true" aria-labelledby="close-confirm-title">
          <div className="preorder-modal-head"><div><span className="eyebrow">{t("Download manager")}</span><h2 id="close-confirm-title">{t("Downloads in progress")}</h2></div><button className="icon-button" disabled={closeCancelling} onClick={() => setCloseConfirm(false)} aria-label="Close"><Icon name="close"/></button></div>
          <p className="account-hint">{t("Cancel downloads and exit?")}</p>
          <div className="preorder-modal-actions"><button className="secondary-action" disabled={closeCancelling} onClick={() => setCloseConfirm(false)}>{t("Cancel")}</button><button className="primary-action" disabled={closeCancelling} onClick={() => void exitAfterCancellingDownloads()}>{closeCancelling ? t("Cancelling downloads...") : t("Exit")}</button></div>
        </section>
      </div>}

      {preorderGame && <div className="preorder-modal-backdrop" onMouseDown={event => { if (event.target === event.currentTarget) setPreorderGame(null); }}>
        <form className="preorder-modal" onSubmit={event => { event.preventDefault(); void submitPreorder(); }}>
          <div className="preorder-modal-head"><div><span className="eyebrow">{t("Pre-registration").toUpperCase()}</span><h2>{preorderGame.title}</h2></div><button type="button" className="icon-button" onClick={() => setPreorderGame(null)}><Icon name="close"/></button></div>
          <label className="settings-field"><span>{t("First name")}</span><input value={preorderForm.firstName} onChange={event => setPreorderForm({ ...preorderForm, firstName: event.target.value })} maxLength={100} required/></label>
          <label className="settings-field"><span>{t("Last name")}</span><input value={preorderForm.lastName} onChange={event => setPreorderForm({ ...preorderForm, lastName: event.target.value })} maxLength={100} required/></label>
          <label className="settings-field"><span>{t("Age")}</span><input type="number" min="1" max="120" value={preorderForm.age} onChange={event => setPreorderForm({ ...preorderForm, age: event.target.value })} required/></label>
          <p className="account-hint">{t("A confirmation message will be sent to")} {snapshot.user?.email ?? t("your account email")}.</p>
          <div className="preorder-modal-actions"><button type="button" className="secondary-action" onClick={() => setPreorderGame(null)}>{t("Cancel")}</button><button type="submit" className="primary-action">{t("Pre-register")}</button></div>
        </form>
      </div>}

      {galleryImages.length > 0 && <div className="gallery-overlay" onMouseDown={event => { if (event.target === event.currentTarget) setGalleryImages([]); }}>
        <button className="gallery-close" onClick={() => setGalleryImages([])} aria-label={t("Close gallery")}><Icon name="close"/></button>
        <button className="gallery-nav gallery-prev" onClick={() => { setGalleryIndex(index => (index - 1 + galleryImages.length) % galleryImages.length); setGalleryZoom(1); }} aria-label={t("Previous screenshot")}><Icon name="back" size={22}/></button>
        <div className="gallery-stage"><img src={galleryImages[galleryIndex]} alt="" style={{ transform: "scale(" + galleryZoom + ")" }}/><div className="gallery-controls"><span>{galleryIndex + 1} / {galleryImages.length}</span><button onClick={() => setGalleryZoom(value => Math.max(1, value - 0.25))}>−</button><input aria-label={t("Zoom")} type="range" min="1" max="4" step="0.25" value={galleryZoom} onChange={event => setGalleryZoom(Number(event.target.value))}/><button onClick={() => setGalleryZoom(value => Math.min(4, value + 0.25))}>+</button></div></div>
        <button className="gallery-nav gallery-next" onClick={() => { setGalleryIndex(index => (index + 1) % galleryImages.length); setGalleryZoom(1); }} aria-label={t("Next screenshot")}><Icon name="back" size={22}/></button>
      </div>}
      {notice && <div className="toast-notice">{notice}</div>}
    </div>
  );
}

function GameCard({ game, installed, inWishlist, language, showPrice, onOpen, onWishlist, onPrimary }: {
  game: Game; installed: boolean; inWishlist: boolean; language: string; showPrice: boolean; onOpen: () => void; onWishlist: () => void; onPrimary: () => void;
}) {
  const image = coverOf(game);
  const t = (key: string) => translate(language, key);
  const available = game.status === "released";
  return (
    <article className="game-card">
      <button className="game-card-open" onClick={onOpen}>
        <div className="game-cover">
          {image ? <img src={image} alt="" loading="lazy"/> : <div className="cover-fallback">{game.title.slice(0, 1)}</div>}
        </div>
        <div className="game-info">
          <h2>{game.title}</h2>
          <div className="game-card-meta">{showPrice && <span className="game-price">{priceOf(game, language)}</span>}<span className="game-card-status">{installed ? t("Installed") : available ? t("Download available") : t("Coming soon")}</span></div>
        </div>
      </button>
      <div className="game-card-actions">
        <button className={inWishlist ? "liked" : ""} aria-label={t("Toggle wishlist")} onClick={onWishlist}><Icon name="heart" size={14}/></button>
        <button className="game-card-primary" aria-label={installed ? t("Play game") : t("Install game")} onClick={onPrimary}>{installed ? t("Play") : available ? t("Install") : t("Coming soon")}</button>
      </div>
    </article>
  );
}

function SettingToggle({ label, value, onChange }: { label: string; value: boolean; onChange: (value: boolean) => void }) {
  return <label className="setting-toggle"><span>{label}</span><input type="checkbox" checked={value} onChange={event => onChange(event.target.checked)}/><i/></label>;
}

export default App;