import { beforeEach, describe, expect, it, vi } from "vitest";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import App from "./App";

const harness = vi.hoisted(() => ({
  invoke: vi.fn(),
  openUrl: vi.fn(),
  listen: vi.fn(),
  getCurrent: vi.fn(),
  onOpenUrl: vi.fn(),
  isPermissionGranted: vi.fn(),
  requestPermission: vi.fn(),
  sendNotification: vi.fn(),
  closeHandler: null as null | ((event: { preventDefault: () => void }) => void),
  commands: [] as string[],
  publicState: null as any,
  runtimeState: null as any,
  libraryItems: [] as any[],
  wishlistItems: [] as any[],
  games: [] as any[],
  windowApi: {
    onCloseRequested: vi.fn(),
    close: vi.fn(),
    minimize: vi.fn(),
    toggleMaximize: vi.fn(),
    unminimize: vi.fn(),
    show: vi.fn(),
    setFocus: vi.fn(),
  },
}));

vi.mock("@tauri-apps/api/core", () => ({ invoke: harness.invoke }));
vi.mock("@tauri-apps/api/window", () => ({ getCurrentWindow: () => harness.windowApi }));
vi.mock("@tauri-apps/api/event", () => ({ listen: harness.listen }));
vi.mock("@tauri-apps/plugin-deep-link", () => ({
  getCurrent: harness.getCurrent,
  onOpenUrl: harness.onOpenUrl,
}));
vi.mock("@tauri-apps/plugin-opener", () => ({ openUrl: harness.openUrl }));
vi.mock("@tauri-apps/plugin-notification", () => ({
  isPermissionGranted: harness.isPermissionGranted,
  requestPermission: harness.requestPermission,
  sendNotification: harness.sendNotification,
}));

const alpha = {
  id: "game-alpha",
  slug: "game-alpha",
  title: "Alpha",
  status: "released",
  isFree: true,
  accessType: "free",
  price: "Free",
  downloadAvailable: true,
  genres: ["Action"],
  inLibrary: true,
};
const zeta = {
  id: "game-zeta",
  slug: "game-zeta",
  title: "Zeta",
  status: "released",
  accessType: "paid",
  price: "$9.99",
  currency: "USD",
  downloadAvailable: true,
  genres: ["Racing"],
};

function configureMocks(options: { signedIn?: boolean } = {}) {
  const user = options.signedIn === false ? null : {
    id: "user-1",
    username: "Player",
    email: "player@example.com",
  };
  harness.games = [alpha, zeta];
  harness.publicState = {
    games: harness.games,
    news: [],
    user,
    installed: [],
    downloads: [],
    playtime: {},
  };
  harness.runtimeState = {
    user,
    installed: [],
    downloads: [],
    running: [],
    alerts: [],
    notifications: [],
    achievementToasts: [],
  };
  harness.libraryItems = [{ gameId: "game-alpha" }];
  harness.wishlistItems = [{ gameId: "game-zeta" }];
  harness.commands = [];

  harness.invoke.mockImplementation(async (_operation: string, args: any) => {
    const command = String(args?.command ?? "");
    const payload = args?.payload ?? {};
    harness.commands.push(command);
    switch (command) {
      case "get_settings":
        return {
          language: "en",
          theme: "dark",
          navigation: "expanded",
          animations: true,
          rotateBanners: false,
          achievementToasts: true,
          windowsMaterials: true,
          notifications: true,
          videoBackgrounds: true,
          showNewswireOnHome: true,
        };
      case "get_public_state":
        return harness.publicState;
      case "get_runtime_state":
        return harness.runtimeState;
      case "get_library":
        return harness.libraryItems;
      case "get_wishlist":
        return harness.wishlistItems;
      case "get_game_details":
        return harness.games.find((game: any) => game.slug === payload.slug) ?? alpha;
      case "get_achievements":
      case "get_account_sessions":
        return [];
      case "get_account":
        return { username: "Player", bio: "", websiteUrl: "", location: "" };
      case "get_privacy":
        return { shareGameActivity: true, sharePlaytime: true, shareAchievements: true };
      case "get_totp_status":
        return { enabled: false };
      case "get_itch":
        return { connected: false };
      case "save_settings":
        return payload;
      case "enqueue_download":
        harness.runtimeState = {
          ...harness.runtimeState,
          downloads: [{
            gameId: payload.gameId,
            title: "Alpha",
            status: "downloading",
            percent: 12,
            received: 120,
            total: 1000,
          }],
        };
        return {};
      case "pause_download":
        harness.runtimeState = { ...harness.runtimeState, downloads: harness.runtimeState.downloads.map((job: any) => ({ ...job, status: "paused" })) };
        return {};
      case "resume_download":
        harness.runtimeState = { ...harness.runtimeState, downloads: harness.runtimeState.downloads.map((job: any) => ({ ...job, status: "downloading" })) };
        return {};
      case "cancel_download":
        harness.runtimeState = { ...harness.runtimeState, downloads: [] };
        return {};
      case "toggle_wishlist":
        harness.wishlistItems = harness.wishlistItems.some((item: any) => item.gameId === payload.gameId)
          ? harness.wishlistItems.filter((item: any) => item.gameId !== payload.gameId)
          : [...harness.wishlistItems, { gameId: payload.gameId }];
        return harness.wishlistItems;
      case "update_account":
      case "update_privacy":
        return payload;
      case "launch_game":
        harness.runtimeState = {
          ...harness.runtimeState,
          running: [...harness.runtimeState.running.filter((item: any) => item.gameId !== payload.gameId), {
            gameId: payload.gameId,
            title: "Alpha",
            startedAt: new Date().toISOString(),
          }],
        };
        return {};
      case "stop_game":
        harness.runtimeState = {
          ...harness.runtimeState,
          running: harness.runtimeState.running.filter((item: any) => item.gameId !== payload.gameId),
        };
        return {};
      case "start_sign_in":
      case "logout":
        return {};
      case "check_update":
        return null;
      default:
        return {};
    }
  });

  harness.windowApi.onCloseRequested.mockImplementation(async (handler: any) => {
    harness.closeHandler = handler;
    return () => undefined;
  });
  harness.windowApi.close.mockResolvedValue(undefined);
  harness.windowApi.minimize.mockResolvedValue(undefined);
  harness.windowApi.toggleMaximize.mockResolvedValue(undefined);
  harness.windowApi.unminimize.mockResolvedValue(undefined);
  harness.windowApi.show.mockResolvedValue(undefined);
  harness.windowApi.setFocus.mockResolvedValue(undefined);
  harness.listen.mockResolvedValue(() => undefined);
  harness.getCurrent.mockResolvedValue([]);
  harness.onOpenUrl.mockResolvedValue(() => undefined);
  harness.openUrl.mockResolvedValue(undefined);
  harness.isPermissionGranted.mockResolvedValue(true);
  harness.requestPermission.mockResolvedValue("granted");
  harness.sendNotification.mockResolvedValue(undefined);
}

async function renderReady() {
  const user = userEvent.setup();
  const result = render(<App />);
  await screen.findByPlaceholderText("Search store");
  return { user, ...result };
}

describe("launcher interaction flows", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    configureMocks();
  });

  it("keeps filters in Browse and removes them from Discover", async () => {
    const { user } = await renderReady();
    expect(document.querySelector(".filter-toolbar-heading")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Discover" }));
    expect(document.querySelector(".filter-toolbar-heading")).not.toBeInTheDocument();
    expect(document.querySelector(".filter-panel")).not.toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Browse" }));
    await waitFor(() => expect(document.querySelector(".filter-toolbar-heading")).toBeInTheDocument());
    expect(document.querySelector(".filter-panel")).toBeInTheDocument();
  });

  it("searches, sorts and applies a price filter to the catalog", async () => {
    const { user, container } = await renderReady();
    const search = screen.getByPlaceholderText("Search store");

    await user.type(search, "Zeta");
    expect(screen.getByText("Zeta", { selector: "h2" })).toBeInTheDocument();
    expect(screen.queryByText("Alpha", { selector: "h2" })).not.toBeInTheDocument();

    await user.clear(search);
    await user.selectOptions(screen.getByLabelText("Show:"), "title");
    const titles = [...container.querySelectorAll(".game-info h2")].map(node => node.textContent);
    expect(titles).toEqual(["Alpha", "Zeta"]);

    await user.click(screen.getByText("Price", { selector: "summary" }));
    await user.click(screen.getByLabelText("Free"));
    expect(screen.getByText("Alpha", { selector: "h2" })).toBeInTheDocument();
    expect(screen.queryByText("Zeta", { selector: "h2" })).not.toBeInTheDocument();
  });

  it("opens a game, queues its download and pauses/resumes the job", async () => {
    const { user, container } = await renderReady();
    await user.click(screen.getByText("Alpha", { selector: "h2" }));
    await screen.findByRole("heading", { name: "Alpha", level: 1 });

    const installButton = container.querySelector(".detail-actions .primary-action") as HTMLButtonElement;
    expect(installButton).toBeInTheDocument();
    await user.click(installButton);
    await waitFor(() => expect(harness.commands).toContain("enqueue_download"));
    await screen.findByRole("heading", { name: "Downloads" });
    expect(screen.getByText("Alpha", { selector: ".download-row-head strong" })).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Pause" }));
    await waitFor(() => expect(harness.commands).toContain("pause_download"));
    await screen.findByRole("button", { name: "Resume" });
    await user.click(screen.getByRole("button", { name: "Resume" }));
    await waitFor(() => expect(harness.commands).toContain("resume_download"));
  });

  it("loads Library and Wishlist from their own data sources", async () => {
    const { user } = await renderReady();

    await user.click(screen.getByRole("button", { name: "Library" }));
    await screen.findByRole("heading", { name: "Library", level: 1 });
    expect(screen.getByText("Alpha", { selector: "h2" })).toBeInTheDocument();
    expect(harness.commands).toContain("get_library");

    await user.click(screen.getByRole("button", { name: "Wishlist" }));
    await screen.findByRole("heading", { name: "Wishlist", level: 1 });
    expect(screen.getByText("Zeta", { selector: "h2" })).toBeInTheDocument();
    expect(harness.commands).toContain("get_wishlist");
  });

  it("persists the chosen appearance in Settings", async () => {
    const { user } = await renderReady();
    await user.click(screen.getByRole("button", { name: "Account menu" }));
    await user.click(screen.getByRole("button", { name: "Settings" }));
    await user.selectOptions(screen.getByLabelText("Theme"), "light");

    await waitFor(() => expect(harness.commands).toContain("save_settings"));
    expect(document.querySelector(".app-frame")).toHaveClass("theme-light");
  });

  it("launches an installed game and exposes Stop while it is running", async () => {
    harness.publicState.installed = [{ id: "game-alpha" }];
    harness.runtimeState.installed = [{ id: "game-alpha" }];
    const { user } = await renderReady();

    await user.click(screen.getByRole("button", { name: "Play game" }));
    await waitFor(() => expect(harness.commands).toContain("launch_game"));
    await screen.findByRole("button", { name: "Stop game" });

    await user.click(screen.getByRole("button", { name: "Stop game" }));
    await waitFor(() => expect(harness.commands).toContain("stop_game"));
    await screen.findByRole("button", { name: "Play game" });
  });

  it("opens the account panel and saves profile changes", async () => {
    const { user } = await renderReady();

    await user.click(screen.getByRole("button", { name: "Account menu" }));
    await user.click(screen.getByRole("button", { name: "My account" }));
    await screen.findByRole("heading", { name: "Account", level: 2 });

    await user.clear(screen.getByLabelText("Username"));
    await user.type(screen.getByLabelText("Username"), "UpdatedPlayer");
    await user.click(screen.getByRole("button", { name: "Save profile" }));

    await waitFor(() => expect(harness.commands).toContain("update_account"));
  });

  it("requires sign-in before changing the Wishlist", async () => {
    configureMocks({ signedIn: false });
    const { user } = await renderReady();
    const wishlistButtons = screen.getAllByRole("button", { name: "Toggle wishlist" });
    await user.click(wishlistButtons[0]);
    await waitFor(() => expect(harness.commands).toContain("start_sign_in"));
  });
});
