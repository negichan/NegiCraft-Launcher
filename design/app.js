(() => {
  "use strict";

  const INITIAL_FOLDERS = {
    mc: {
      name: "mc",
      items: [
        {
          id: "1.20.6",
          name: "1.20.6",
          versionId: "1.20.6",
          mcVersion: "1.20.6",
          loader: "原版",
          modCount: 0,
          playHours: 18.5,
          icon: "./assets/block_emerald.png",
          lastPlayedDays: 33,
          lastPlayedText: "最近游玩 33 天前",
          isCurrent: true,
        },
        {
          id: "1.20.4",
          name: "1.20.4",
          versionId: "1.20.4",
          mcVersion: "1.20.4",
          loader: "原版",
          modCount: 0,
          playHours: 6.2,
          icon: "./assets/block_crafting.png",
          lastPlayedDays: 36,
          lastPlayedText: "最近游玩 36 天前",
          isCurrent: false,
        },
        {
          id: "create-ab",
          name: "Create: Above and Beyond",
          versionId: "Create: Above and Beyond",
          mcVersion: "1.16.5",
          loader: "Forge 1.16.5-36.2.20",
          modCount: 168,
          playHours: 0,
          icon: "./assets/block_anvil.png",
          lastPlayedDays: null,
          lastPlayedText: "未启动过",
          isCurrent: false,
        },
      ],
    },
    official: {
      name: "官方启动器 (.minecraft)",
      items: [
        {
          id: "1.21.4-fabric",
          name: "1.21.4 优化整合",
          versionId: "1.21.4-fabric-0.16.10",
          mcVersion: "1.21.4",
          loader: "Fabric 0.16.10",
          modCount: 42,
          playHours: 42,
          icon: "./assets/block_grass.png",
          lastPlayedDays: 2,
          lastPlayedText: "最近游玩 2 天前",
          isCurrent: true,
        },
        {
          id: "1.21.1-neoforge",
          name: "NeoForge 测试服客户端",
          versionId: "1.21.1-neoforge-21.1.72",
          mcVersion: "1.21.1",
          loader: "NeoForge 21.1.72",
          modCount: 84,
          playHours: 11.3,
          icon: "./assets/block_diamond.png",
          lastPlayedDays: 9,
          lastPlayedText: "最近游玩 9 天前",
          isCurrent: false,
        },
      ],
    },
    empty: {
      name: "新建空目录",
      items: [],
    },
  };

  const GAME_VERSIONS = [
    { id: "1.21.5", kind: "release", kindLabel: "正式版", releasedAt: "2025-03-25", releasedTime: "16:12:04", javaVersion: 21, isLatest: true, icon: "./assets/block_grass.png" },
    { id: "1.21.4", kind: "release", kindLabel: "正式版", releasedAt: "2024-12-03", releasedTime: "16:18:32", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.21.3", kind: "release", kindLabel: "正式版", releasedAt: "2024-10-23", releasedTime: "14:40:11", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.21.1", kind: "release", kindLabel: "正式版", releasedAt: "2024-08-08", releasedTime: "12:24:45", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.21", kind: "release", kindLabel: "正式版", releasedAt: "2024-06-13", releasedTime: "08:24:03", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.20.6", kind: "release", kindLabel: "正式版", releasedAt: "2024-04-29", releasedTime: "10:15:18", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.20.4", kind: "release", kindLabel: "正式版", releasedAt: "2023-12-07", releasedTime: "12:56:20", javaVersion: 17, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.20.1", kind: "release", kindLabel: "正式版", releasedAt: "2023-06-12", releasedTime: "13:25:51", javaVersion: 17, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.19.2", kind: "release", kindLabel: "正式版", releasedAt: "2022-08-05", releasedTime: "11:57:05", javaVersion: 17, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.18.2", kind: "release", kindLabel: "正式版", releasedAt: "2022-02-28", releasedTime: "10:42:45", javaVersion: 17, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.16.5", kind: "release", kindLabel: "正式版", releasedAt: "2021-01-15", releasedTime: "10:05:32", javaVersion: 8, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.12.2", kind: "release", kindLabel: "正式版", releasedAt: "2017-09-18", releasedTime: "08:39:46", javaVersion: 8, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.8.9", kind: "release", kindLabel: "正式版", releasedAt: "2015-12-09", releasedTime: "09:24:31", javaVersion: 8, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.7.10", kind: "release", kindLabel: "正式版", releasedAt: "2014-05-14", releasedTime: "17:29:23", javaVersion: 8, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "25w14a", kind: "snapshot", kindLabel: "快照", releasedAt: "2025-04-03", releasedTime: "15:20:09", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "25w10a", kind: "snapshot", kindLabel: "快照", releasedAt: "2025-03-05", releasedTime: "13:05:44", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "1.21.5-rc2", kind: "snapshot", kindLabel: "快照", releasedAt: "2025-03-20", releasedTime: "14:48:17", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "24w45a", kind: "snapshot", kindLabel: "快照", releasedAt: "2024-11-06", releasedTime: "12:11:36", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "24w33a", kind: "snapshot", kindLabel: "快照", releasedAt: "2024-08-15", releasedTime: "13:52:28", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "b1.7.3", kind: "old", kindLabel: "远古", releasedAt: "2011-07-08", releasedTime: "00:00:00", javaVersion: 8, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "a1.2.6", kind: "old", kindLabel: "远古", releasedAt: "2010-12-03", releasedTime: "00:00:00", javaVersion: 8, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "rd-132211", kind: "old", kindLabel: "远古", releasedAt: "2009-05-13", releasedTime: "20:11:00", javaVersion: 8, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "25w14craftmine", kind: "april", kindLabel: "愚人节", releasedAt: "2025-04-01", releasedTime: "14:00:00", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "24w14potato", kind: "april", kindLabel: "愚人节", releasedAt: "2024-04-01", releasedTime: "13:30:00", javaVersion: 21, isLatest: false, icon: "./assets/block_grass.png" },
    { id: "23w13a_or_b", kind: "april", kindLabel: "愚人节", releasedAt: "2023-04-01", releasedTime: "13:00:00", javaVersion: 17, isLatest: false, icon: "./assets/block_grass.png" },
  ];

  const LOADER_ORDER = ["forge", "neoforge", "optifine", "fabric", "fabricapi", "quilt", "qsl"];
  const PRIMARY_TILE_KINDS = ["forge", "neoforge", "optifine", "fabric", "quilt"];

  const LOADER_CATALOG = {
    forge: {
      label: "Forge",
      nameSlug: "Forge",
      icon: "./assets/block_anvil.png",
      note: "经典模组加载器 · 可与 OptiFine 叠加",
      incompatibleWith: ["neoforge", "fabric", "fabricapi", "quilt", "qsl"],
      versions: ["55.0.3", "55.0.1", "54.1.0", "54.0.12", "53.0.15", "47.3.12"],
    },
    neoforge: {
      label: "NeoForge",
      nameSlug: "NeoForge",
      icon: "./assets/icon_neoforge.png",
      note: "现代 Forge 分支（1.20.2+）",
      incompatibleWith: ["forge", "fabric", "fabricapi", "quilt", "qsl", "optifine"],
      versions: ["21.5.19-beta", "21.4.124", "21.4.84-beta", "21.1.268", "21.1.72"],
    },
    optifine: {
      label: "OptiFine",
      nameSlug: "OptiFine",
      icon: "./assets/icon_optifine.svg",
      note: "高清画质与光影 · 可与 Forge 叠加安装",
      incompatibleWith: ["neoforge", "fabric", "fabricapi", "quilt", "qsl"],
      versions: ["HD U J3", "HD U J2", "HD U J1"],
    },
    fabric: {
      label: "Fabric",
      nameSlug: "Fabric",
      icon: "./assets/icon_fabric.png",
      note: "轻量快速 · 可与 Fabric API 叠加",
      incompatibleWith: ["forge", "neoforge", "quilt", "qsl", "optifine"],
      versions: ["0.20.1", "0.16.12", "0.16.10", "0.16.9", "0.15.11"],
    },
    fabricapi: {
      label: "Fabric API",
      nameSlug: "FabricAPI",
      icon: "./assets/icon_fabric.png",
      note: "Fabric 核心前置模组",
      incompatibleWith: ["forge", "neoforge", "quilt", "qsl", "optifine"],
      versions: ["0.119.2+1.21.4", "0.118.0+1.21.4", "0.115.4+1.21.4"],
    },
    quilt: {
      label: "Quilt",
      nameSlug: "Quilt",
      icon: "./assets/icon_quilt.png",
      note: "Fabric 生态扩展分支 · 可与 QSL/QFAPI 叠加",
      incompatibleWith: ["forge", "neoforge", "fabric", "fabricapi", "optifine"],
      versions: ["0.28.1", "0.28.0", "0.27.1", "0.26.4"],
    },
    qsl: {
      label: "QSL/QFAPI",
      nameSlug: "QSL",
      icon: "./assets/icon_quilt.png",
      note: "Quilt 标准库 / Fabric API 兼容层",
      incompatibleWith: ["forge", "neoforge", "fabric", "fabricapi", "optifine"],
      versions: ["12.0.0-alpha.4+0.114.0-1.21.4", "11.0.0-beta.2+0.107.0-1.21.1"],
    },
  };

  // 模拟进程会话级全量加载器目录（软件运行期间只拉取一次，关闭后失效；不包含某加载器则列表压根不显示）
  const SESSION_CATALOG_SNAPSHOT = {
    "1.21.5": {
      forge: ["55.0.9", "55.0.3", "55.0.1"],
      neoforge: ["21.5.66", "21.5.19-beta", "21.5.1-beta"],
      fabric: ["0.20.1", "0.16.12", "0.16.10"],
      fabricapi: ["0.121.0+1.21.5", "0.119.9+1.21.5"],
      quilt: ["0.28.1", "0.28.0"],
      qsl: ["13.0.0-alpha.1+0.119.9-1.21.5"],
    },
    "1.21.4": {
      forge: ["54.1.0", "54.0.26", "54.0.12"],
      neoforge: ["21.4.137", "21.4.124", "21.4.84-beta"],
      optifine: ["HD U J3", "HD U J2"],
      fabric: ["0.20.1", "0.16.12", "0.16.10"],
      fabricapi: ["0.119.2+1.21.4", "0.118.0+1.21.4", "0.115.4+1.21.4"],
      quilt: ["0.28.1", "0.27.1"],
      qsl: ["12.0.0-alpha.4+0.114.0-1.21.4", "12.0.0-alpha.2+0.110.0-1.21.4"],
    },
    "1.21.3": {
      neoforge: ["21.3.78", "21.3.60-beta"],
      optifine: ["HD U J2", "HD U J1"],
      fabric: ["0.20.1", "0.16.10"],
      fabricapi: ["0.114.0+1.21.3", "0.106.1+1.21.3"],
    },
    "1.21.1": {
      forge: ["52.1.21", "52.1.20", "52.1.19", "52.0.40"],
      neoforge: ["21.1.268", "21.1.267", "21.1.148", "21.1.72"],
      optifine: ["HD U J1"],
      fabric: ["0.20.1", "0.20.0", "0.16.10"],
      fabricapi: ["0.116.1+1.21.1", "0.115.6+1.21.1"],
      quilt: ["0.27.1", "0.26.4"],
      qsl: ["11.0.0-beta.2+0.107.0-1.21.1"],
    },
    "1.21": {
      forge: ["51.0.33", "51.0.22"],
      neoforge: ["21.0.167", "21.0.166", "21.0.143"],
      fabric: ["0.20.1", "0.16.10"],
      fabricapi: ["0.102.0+1.21", "0.100.8+1.21"],
      quilt: ["0.26.4"],
      qsl: ["10.0.0-alpha.3+0.100.7-1.21"],
    },
    "1.20.6": {
      forge: ["50.1.32", "50.1.0"],
      neoforge: ["20.6.134", "20.6.119"],
      optifine: ["HD U I9"],
      fabric: ["0.16.10", "0.15.11"],
      fabricapi: ["0.100.8+1.20.6"],
    },
    "1.20.4": {
      forge: ["49.1.18", "49.1.0"],
      neoforge: ["20.4.248", "20.4.237"],
      optifine: ["HD U I8"],
      fabric: ["0.16.10", "0.15.11"],
      fabricapi: ["0.97.3+1.20.4"],
      quilt: ["0.26.3"],
      qsl: ["8.0.0-beta.3+0.96.11-1.20.4"],
    },
    "1.20.1": {
      forge: ["47.3.12", "47.3.0", "47.2.0"],
      optifine: ["HD U I6", "HD U I5"],
      fabric: ["0.16.10", "0.15.11"],
      fabricapi: ["0.92.5+1.20.1", "0.92.3+1.20.1"],
      quilt: ["0.26.4"],
      qsl: ["6.1.2+0.92.2-1.20.1"],
    },
    "1.19.2": {
      forge: ["43.4.2", "43.3.0"],
      optifine: ["HD U I2"],
      fabric: ["0.16.10", "0.14.25"],
      fabricapi: ["0.77.0+1.19.2"],
      quilt: ["0.25.0"],
      qsl: ["3.0.5+0.76.0-1.19.2"],
    },
    "1.18.2": {
      forge: ["40.2.21", "40.2.0"],
      optifine: ["HD U H9"],
      fabric: ["0.16.10", "0.14.21"],
      fabricapi: ["0.77.0+1.18.2"],
    },
    "1.16.5": {
      forge: ["36.2.42", "36.2.39", "36.2.20"],
      optifine: ["HD U G8", "HD U G7"],
      fabric: ["0.15.11", "0.14.21"],
      fabricapi: ["0.42.0+1.16"],
    },
    "1.12.2": {
      forge: ["14.23.5.2860", "14.23.5.2859"],
      optifine: ["HD U G5", "HD U F5"],
    },
    "1.8.9": {
      forge: ["11.15.1.2318"],
      optifine: ["HD U M5"],
    },
    "1.7.10": {
      forge: ["10.13.4.1614"],
      optifine: ["HD U E7"],
    },
    "25w14a": { fabric: ["0.20.1", "0.16.12"], fabricapi: ["0.120.1+1.21.5"] },
    "25w10a": { fabric: ["0.20.1", "0.16.12"], fabricapi: ["0.119.0+1.21.5"] },
    "1.21.5-rc2": { fabric: ["0.20.1", "0.16.12"], fabricapi: ["0.119.5+1.21.5"] },
    "24w45a": { fabric: ["0.16.10", "0.16.9"] },
    "24w33a": { fabric: ["0.16.10", "0.16.7"] },
    "25w14craftmine": { neoforge: ["0.25w14craftmine-alpha.1"] },
    "b1.7.3": {},
    "a1.2.6": {},
    "rd-132211": {},
    "24w14potato": {},
    "23w13a_or_b": {},
  };

  const sessionLoaderCatalog = {
    status: "idle", // "idle" | "loading" | "ready"
    data: null,
    promise: null,
  };

  const ICON_PRESETS = [
    { key: "loader:forge", name: "Forge", src: "./assets/block_anvil.png" },
    { key: "loader:neoforge", name: "NeoForge", src: "./assets/icon_neoforge.png" },
    { key: "loader:fabric", name: "Fabric", src: "./assets/icon_fabric.png" },
    { key: "loader:quilt", name: "Quilt", src: "./assets/icon_quilt.png" },
    { key: "loader:optifine", name: "OptiFine", src: "./assets/icon_optifine.svg" },
    { key: "grass", name: "草方块", src: "./assets/block_grass.png" },
    { key: "crafting", name: "工作台", src: "./assets/block_crafting.png" },
    { key: "diamond", name: "钻石块", src: "./assets/block_diamond.png" },
    { key: "emerald", name: "绿宝石块", src: "./assets/block_emerald.png" },
  ];

  const INITIAL_TASKS = [
    { id: "t1", name: "安装 1.21.4 (Fabric 0.16.10)", status: "下载资源文件中", percent: 68, detail: "312 / 458 个文件 · 4.2 MB/s", state: "running" },
    { id: "t2", name: "安装 Create: Above and Beyond", status: "已完成", percent: 100, detail: "已加入实例列表", state: "done" },
  ];

  const state = {
    activePage: "instances",
    designMode: "proposed", // "current" | "proposed"
    folderKey: "mc",
    folders: structuredClone(INITIAL_FOLDERS),
    accounts: [
      { id: "acc-1", name: "MikuMew", type: "离线账户", isCurrent: true },
      { id: "acc-2", name: "NegiChan", type: "离线账户", isCurrent: false },
    ],
    homeLaunch: {
      timer: null,
      running: false,
      stepText: "",
      percent: 0,
    },
    search: "",
    loaderFilter: "全部加载器",
    versionFilter: "全部",
    sort: "recent", // "recent" | "name"
    view: "grid", // "grid" | "list"
    contextTargetId: null,
    pendingDeleteId: null,
    dlCategory: "game",
    dlKind: "release",
    dlSort: "date",
    dlSearch: "",
    dlTargetInstId: "1.21.4-fabric",
    dlRes: {
      mod: { search: "", f0: "全部", f1: "全部", f2: "全部", sort: "downloads", page: 1 },
      pack: { search: "", f0: "全部", f1: "全部", f2: "全部", sort: "downloads", page: 1 },
      rp: { search: "", f0: "全部", f1: "全部", f2: "全部", sort: "downloads", page: 1 },
      shader: { search: "", f0: "全部", f1: "全部", f2: "全部", sort: "downloads", page: 1 },
    },
    dlResDialog: {
      category: null,
      itemId: null,
      versionId: null,
      packName: "",
    },
    dlTasks: structuredClone(INITIAL_TASKS),
    dlInstall: {
      versionId: "1.21.5",
      name: "1.21.5",
      nameBeforeEdit: "1.21.5",
      hasCustomName: false,
      editingName: false,
      loader: null, // 现状单选模式：null | "forge" | "neoforge" | "fabric"
      loaderVersion: null,
      selectedLoaders: {}, // HMCL 可叠加模式：{ forge: "54.1.0", optifine: "HD U J3" }
      iconPreset: null,
    },
    dlPicker: {
      loaderKind: null,
      query: "",
    },
    manageInstId: null,
    manageTab: "overview",
    manageModSearch: "",
    manageModSelected: new Set(),
    manageModLastId: null,
    manageSamples: {
      "1.20.6": {
        mods: [],
        rps: [],
        worlds: [],
      },
      "create-ab": {
        mods: [
          { id: "sodium", name: "Sodium", version: "0.5.11", file: "sodium-fabric-0.5.11+mc1.20.6.jar", size: "1.2 MB", date: "2026-12-10", enabled: true },
          { id: "jei", name: "Just Enough Items", version: "15.20.0", file: "jei-1.16.5-forge-7.8.0.jar", size: "1.8 MB", date: "2026-12-08", enabled: true },
          { id: "create", name: "Create", version: "0.5.1", file: "create-mc1.16.5_v0.3.2g.jar", size: "14.6 MB", date: "2026-11-29", enabled: true },
          { id: "jade", name: "Jade", version: "14.4.1", file: "Jade-1.16.5-2.8.3.jar", size: "486 KB", date: "2026-11-20", enabled: false },
        ],
        rps: [
          { id: "fresh", name: "Fresh Animations", size: "8.4 MB", date: "2026-12-01" },
          { id: "faithful", name: "Faithful 32x", size: "12.1 MB", date: "2026-11-18" },
        ],
        worlds: [
          { id: "sky", name: "机械动力生存档", lastPlayed: "2026-12-19 21:40" },
          { id: "test", name: "红石测试", lastPlayed: "2026-12-02 15:12" },
        ],
      },
    },
  };

  const $ = (sel, root = document) => root.querySelector(sel);
  const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));

  const launcherShell = $("#launcherShell");
  const instancesContainer = $("#instancesContainer");
  const instancesScroller = $("#instancesScroller");
  const searchInput = $("#searchInput");
  const searchClearBtn = $("#searchClearBtn");
  const loaderFilterBtn = $("#loaderFilterBtn");
  const loaderFilterLabel = $("#loaderFilterLabel");
  const loaderPopover = $("#loaderPopover");
  const folderPillBtn = $("#folderPillBtn");
  const headerFolderBtn = $("#headerFolderBtn");
  const headerFolderName = $("#headerFolderName");
  const headerFolderChevron = $("#headerFolderChevron");
  const instSortDropdownBtn = $("#instSortDropdownBtn");
  const instSortLabel = $("#instSortLabel");
  const instSortPopover = $("#instSortPopover");
  const versionFilterBtn = $("#versionFilterBtn");
  const versionFilterLabel = $("#versionFilterLabel");
  const versionFilterPopover = $("#versionFilterPopover");
  const toolbarNewMenuBtn = $("#toolbarNewMenuBtn");
  const instNewPopover = $("#instNewPopover");
  const folderPopover = $("#folderPopover");
  const activeFolderName = $("#activeFolderName");
  const contextPopover = $("#contextPopover");
  const emptyDirState = $("#emptyDirState");
  const emptyFilterState = $("#emptyFilterState");
  const emptyFilterHint = $("#emptyFilterHint");
  const fabInstallBtn = $("#fabInstallBtn");
  const statusRegion = $("#statusRegion");
  const launchToast = $("#launchToast");
  const installDialog = $("#installDialog");
  const installForm = $("#installForm");
  const deleteDialog = $("#deleteDialog");
  const deleteDialogDesc = $("#deleteDialogDesc");

  let toastTimer = null;

  function showToast(msg) {
    launchToast.textContent = msg;
    launchToast.classList.add("is-visible");
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => {
      launchToast.classList.remove("is-visible");
    }, 2400);
  }

  function currentFolder() {
    return state.folders[state.folderKey];
  }

  function getLoaderKind(loader) {
    return (loader || "原版").split(" ")[0];
  }

  function formatTagPair(item) {
    if (state.designMode === "current") {
      return {
        ver: item.versionId,
        loader: item.loader,
        loaderKind: null,
        loaderVer: "",
        split: false,
      };
    }

    // 改进提案：提炼纯净 MC 版本，并将加载器名称与版本号拆分为独立 tag；标题已等于版本号的原版实例只显示「原版」
    const ver = item.mcVersion || item.versionId;
    let loader = item.loader || "原版";
    if (ver && loader.includes(`${ver}-`)) {
      loader = loader.replace(`${ver}-`, "");
    }
    const parts = loader.split(" ");
    const loaderKind = parts[0] || "原版";
    const loaderVer = parts.slice(1).join(" ").trim();
    const isTitleSameAsVer = item.name.trim() === String(ver).trim();
    return {
      ver,
      loader,
      loaderKind: loaderKind === "原版" ? null : loaderKind,
      loaderVer,
      isTitleVanillaMatch: isTitleSameAsVer && loaderKind === "原版",
      split: true,
    };
  }

  function renderInstanceTagsHtml(item) {
    const tags = formatTagPair(item);
    if (!tags.split) {
      return `
        <span class="tag-pill tag-pill--ver" title="${escapeAttr(tags.ver)}">${escapeHtml(tags.ver)}</span>
        <span class="tag-pill tag-pill--loader" title="${escapeAttr(item.loader)}">${escapeHtml(tags.loader)}</span>
      `;
    }
    const modsPill = item.modCount > 0 ? `<span class="tag-pill tag-pill--mods" title="${item.modCount} 个模组">Mods ${item.modCount}</span>` : "";
    if (tags.isTitleVanillaMatch) {
      return `
        <span class="tag-pill tag-pill--neutral" title="Minecraft ${escapeAttr(tags.ver)} 原版">原版</span>
        ${modsPill}
      `;
    }
    const kindKey = tags.loaderKind ? tags.loaderKind.toLowerCase() : "";
    return `
      <span class="tag-pill tag-pill--ver" title="${escapeAttr(tags.ver)}">${escapeHtml(tags.ver)}</span>
      ${tags.loaderKind ? `<span class="tag-pill tag-pill--${escapeAttr(kindKey)}" title="${escapeAttr(item.loader)}">${escapeHtml(tags.loaderKind)}</span>` : ""}
      ${modsPill}
    `;
  }

  function formatCardMetaLine() {
    return "";
  }

  function getFilteredItems() {
    const items = currentFolder().items;
    const q = state.search.trim().toLowerCase();
    return items.filter((item) => {
      if (state.loaderFilter !== "全部加载器" && getLoaderKind(item.loader) !== state.loaderFilter) {
        return false;
      }
      if (state.versionFilter !== "全部" && item.mcVersion !== state.versionFilter) {
        return false;
      }
      if (!q) return true;
      return (
        item.name.toLowerCase().includes(q) ||
        item.versionId.toLowerCase().includes(q) ||
        item.mcVersion.toLowerCase().includes(q) ||
        item.loader.toLowerCase().includes(q)
      );
    });
  }

  function compareItems(a, b) {
    if (state.sort === "name") {
      return a.name.localeCompare(b.name, "zh-CN");
    }
    if (state.sort === "playtime") {
      const ha = a.playHours ?? 0;
      const hb = b.playHours ?? 0;
      if (hb !== ha) return hb - ha;
      return a.name.localeCompare(b.name, "zh-CN");
    }
    const da = a.lastPlayedDays ?? Number.MAX_SAFE_INTEGER;
    const db = b.lastPlayedDays ?? Number.MAX_SAFE_INTEGER;
    if (da !== db) return da - db;
    return a.name.localeCompare(b.name, "zh-CN");
  }

  function formatSortLabel(sortKey) {
    if (sortKey === "name") return "名称";
    if (sortKey === "playtime") return "游玩时长";
    return "最近游玩";
  }

  function createIconSvg(kind) {
    if (kind === "dots") {
      return `<svg width="16" height="16" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><circle cx="5" cy="12" r="2"/><circle cx="12" cy="12" r="2"/><circle cx="19" cy="12" r="2"/></svg>`;
    }
    if (kind === "cog") {
      return `<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-4 0v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1 0-4h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9c.26.6.77 1 1.51 1H21a2 2 0 0 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z"/></svg>`;
    }
    return `<svg width="16" height="16" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><path d="M8 5v14l11-7z"/></svg>`;
  }

  function buildCardNode(item) {
    const el = document.createElement("div");
    el.className = "inst-card";
    el.dataset.id = item.id;
    el.dataset.current = String(item.isCurrent);
    el.tabIndex = 0;

    el.innerHTML = `
      <div class="inst-card-top">
        <div class="inst-icon-wrap">
          <img src="${item.icon}" alt="">
        </div>
        <div class="inst-head-info">
          <div class="inst-name-row">
            <div class="inst-name" title="${escapeAttr(item.name)}">${escapeHtml(item.name)}</div>
            ${item.isCurrent ? '<span class="inst-current-pill" title="主页当前使用的实例">当前</span>' : ""}
          </div>
          <div class="inst-tags">
            ${renderInstanceTagsHtml(item)}
          </div>
        </div>
        <button type="button" class="icon-btn" data-action="more" aria-label="更多操作" title="更多操作（设为当前 / 目录 / 导出 / 删除）">
          ${createIconSvg("dots")}
        </button>
      </div>
      <div class="inst-meta-line">${escapeHtml(formatCardMetaLine(item))}</div>
      <div class="inst-card-bottom">
        <span class="inst-last-played">${escapeHtml(item.lastPlayedText)}</span>
        <button type="button" class="icon-btn" data-action="config" aria-label="实例配置" title="实例配置（Java / 内存 / 模组）">
          ${createIconSvg("cog")}
        </button>
        <button type="button" class="card-play-btn" data-action="launch" aria-label="启动 ${escapeAttr(item.name)}" title="启动">
          ${createIconSvg("play")}
          <span class="card-play-label">启动</span>
        </button>
      </div>
    `;
    return el;
  }

  function buildRowNode(item) {
    const el = document.createElement("div");
    el.className = "inst-row";
    el.dataset.id = item.id;
    el.dataset.current = String(item.isCurrent);
    el.tabIndex = 0;

    el.innerHTML = `
      <span class="inst-row-bar" aria-hidden="true"></span>
      <div class="inst-row-icon"><img src="${item.icon}" alt=""></div>
      <div class="inst-row-name" title="${escapeAttr(item.name)}">${escapeHtml(item.name)}</div>
      <div class="inst-tags">
        ${renderInstanceTagsHtml(item)}
        ${item.modCount > 0 ? `<span class="tag-pill tag-pill--neutral">${item.modCount} 模组</span>` : ""}
      </div>
      <span class="inst-last-played">${escapeHtml(item.lastPlayedText)}</span>
      <div class="inst-row-actions">
        <button type="button" class="icon-btn" data-action="config" aria-label="实例配置" title="实例配置（Java / 内存 / 模组）">
          ${createIconSvg("cog")}
        </button>
        <button type="button" class="card-play-btn" data-action="launch" aria-label="启动 ${escapeAttr(item.name)}" title="启动">
          ${createIconSvg("play")}
          <span class="card-play-label">启动</span>
        </button>
        <button type="button" class="icon-btn" data-action="more" aria-label="更多操作" title="更多操作（设为当前 / 目录 / 导出 / 删除）">
          ${createIconSvg("dots")}
        </button>
      </div>
    `;
    return el;
  }

  function escapeHtml(str) {
    return String(str)
      .replaceAll("&", "&amp;")
      .replaceAll("<", "&lt;")
      .replaceAll(">", "&gt;");
  }

  function escapeAttr(str) {
    return escapeHtml(str).replaceAll('"', "&quot;");
  }

  function renderInstances() {
    const allItems = currentFolder().items;
    const isProposed = state.designMode === "proposed";
    loaderFilterBtn.hidden = false;

    const filtered = getFilteredItems().sort(compareItems);

    instancesContainer.className = state.view === "grid" ? "instances-grid" : "instances-list";
    instancesContainer.replaceChildren();

    for (const item of filtered) {
      const node = state.view === "grid" ? buildCardNode(item) : buildRowNode(item);
      instancesContainer.append(node);
    }

    if (isProposed && state.view === "grid" && allItems.length > 0 && allItems.length < 4 && filtered.length > 0) {
      const newTile = document.createElement("button");
      newTile.type = "button";
      newTile.className = "inst-card--new";
      newTile.innerHTML = `
        <span class="inst-card--new-icon">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" aria-hidden="true">
            <path d="M12 5v14M5 12h14"></path>
          </svg>
        </span>
        <span class="inst-card--new-text">
          <span class="inst-card--new-title">新建实例</span>
          <span class="inst-card--new-sub">安装版本或导入整合包</span>
        </span>
      `;
      newTile.addEventListener("click", () => installDialog.showModal());
      instancesContainer.append(newTile);
    }

    const hasInstances = allItems.length > 0;
    const hasMatches = filtered.length > 0;

    instancesScroller.hidden = !hasInstances || !hasMatches;
    emptyDirState.classList.toggle("is-visible", !hasInstances);
    emptyFilterState.classList.toggle("is-visible", hasInstances && !hasMatches);
    fabInstallBtn.hidden = !hasInstances || isProposed;

    if (hasInstances && !hasMatches) {
      const activeFilters = [];
      if (state.loaderFilter !== "全部加载器") activeFilters.push(state.loaderFilter);
      if (state.versionFilter !== "全部") activeFilters.push(`版本 ${state.versionFilter}`);
      if (state.search) activeFilters.push(`"${state.search}"`);
      emptyFilterHint.textContent = `当前筛选（${activeFilters.join(" · ") || "无"}）下没有实例`;
    }

    const folderName = currentFolder().name;
    activeFolderName.textContent = folderName;
    headerFolderName.textContent = folderName;
    headerFolderBtn.title = `游戏目录: D:\\Games\\Minecraft\\${folderName}`;
    headerFolderChevron.hidden = Object.keys(state.folders).length <= 1;
    instSortLabel.textContent = formatSortLabel(state.sort);
    for (const b of $$("#instSortPopover [data-inst-sort]")) {
      b.setAttribute("aria-current", String(b.dataset.instSort === state.sort));
    }
    loaderFilterLabel.textContent =
      isProposed && state.loaderFilter === "全部加载器" ? "全部" : state.loaderFilter;
    renderLoaderFilterPopover(allItems);
    renderVersionFilterPopover(allItems);
    updateFolderCountsInPopover();
    if (typeof renderHomeDock === "function") renderHomeDock();
  }

  function renderLoaderFilterPopover(allItems) {
    if (!loaderPopover) return;
    const counts = new Map([
      ["原版", 0],
      ["Forge", 0],
      ["Fabric", 0],
      ["NeoForge", 0],
    ]);
    for (const item of allItems) {
      const kind = getLoaderKind(item.loader);
      counts.set(kind, (counts.get(kind) || 0) + 1);
    }
    const options = [
      { value: "全部加载器", label: "全部加载器", count: allItems.length },
      { value: "原版", label: "原版", count: counts.get("原版") || 0 },
      { value: "Forge", label: "Forge", count: counts.get("Forge") || 0 },
      { value: "Fabric", label: "Fabric", count: counts.get("Fabric") || 0 },
      { value: "NeoForge", label: "NeoForge", count: counts.get("NeoForge") || 0 },
    ];
    loaderPopover.innerHTML = options
      .map(
        (opt) => `
          <button type="button" class="flyout-item" data-loader="${escapeAttr(opt.value)}" aria-current="${String(state.loaderFilter === opt.value)}">
            <span>${escapeHtml(opt.label)}</span>
            <span class="flyout-item-count">${opt.count}</span>
          </button>
        `
      )
      .join("");
  }

  function compareMcVersionsDesc(a, b) {
    const pa = a.split(".").map((n) => parseInt(n, 10) || 0);
    const pb = b.split(".").map((n) => parseInt(n, 10) || 0);
    const len = Math.max(pa.length, pb.length);
    for (let i = 0; i < len; i++) {
      if ((pb[i] ?? 0) !== (pa[i] ?? 0)) return (pb[i] ?? 0) - (pa[i] ?? 0);
    }
    return b.localeCompare(a);
  }

  function renderVersionFilterPopover(allItems) {
    if (!versionFilterPopover || !versionFilterLabel) return;
    const counts = new Map();
    for (const item of allItems) {
      const ver = item.mcVersion || "未知";
      counts.set(ver, (counts.get(ver) || 0) + 1);
    }
    if (state.versionFilter !== "全部" && !counts.has(state.versionFilter)) {
      state.versionFilter = "全部";
    }
    versionFilterLabel.textContent = state.versionFilter;

    const versions = Array.from(counts.keys()).sort(compareMcVersionsDesc);
    const options = [{ value: "全部", label: "全部版本", count: allItems.length }, ...versions.map((v) => ({ value: v, label: v, count: counts.get(v) }))];
    versionFilterPopover.innerHTML = options
      .map(
        (opt) => `
          <button type="button" class="flyout-item" data-version-filter="${escapeAttr(opt.value)}" aria-current="${String(state.versionFilter === opt.value)}">
            <span>${escapeHtml(opt.label)}</span>
            <span class="flyout-item-count">${opt.count}</span>
          </button>
        `
      )
      .join("");
  }

  function updateFolderCountsInPopover() {
    for (const btn of $$("#folderPopover [data-folder]")) {
      const key = btn.dataset.folder;
      const countSpan = btn.querySelectorAll("span")[1];
      if (countSpan && state.folders[key]) {
        countSpan.textContent = `${state.folders[key].items.length} 个`;
      }
      btn.setAttribute("aria-current", String(key === state.folderKey));
    }
  }

  // 动态排序：按现代 Web 规范就地重排现有 DOM 节点（moveBefore + View Transitions）
  function reorderExistingNodes() {
    const filtered = getFilteredItems().sort(compareItems);
    const nodeById = new Map();
    for (const child of instancesContainer.children) {
      nodeById.set(child.dataset.id, child);
    }

    const newTile = $(".inst-card--new", instancesContainer);
    const orderedNodes = filtered.map((item) => nodeById.get(item.id)).filter(Boolean);
    const expectedCount = orderedNodes.length + (newTile ? 1 : 0);
    if (expectedCount !== instancesContainer.children.length) {
      renderInstances();
      return;
    }

    const applyMove = () => {
      const move = Object.hasOwn(Element.prototype, "moveBefore")
        ? (node) => instancesContainer.moveBefore(node, null)
        : (node) => instancesContainer.append(node);
      for (const node of orderedNodes) move(node);
      if (newTile) move(newTile);
    };

    if (instancesContainer.startViewTransition) {
      instancesContainer.startViewTransition(applyMove);
    } else if (document.startViewTransition) {
      document.startViewTransition(applyMove);
    } else {
      applyMove();
    }

    const sortLabel = state.sort === "recent" ? "最近游玩" : "名称";
    statusRegion.textContent = `已按${sortLabel}排序，共 ${orderedNodes.length} 个实例`;
  }

  function makeCurrent(id) {
    for (const item of currentFolder().items) {
      item.isCurrent = item.id === id;
    }
    renderInstances();
  }

  function launchInstance(id) {
    const item = currentFolder().items.find((x) => x.id === id);
    if (!item) return;
    makeCurrent(id);
    showToast(`正在模拟启动 ${item.name}（${item.mcVersion} · ${getLoaderKind(item.loader)}）`);
  }

  function getManagedInstance() {
    const items = currentFolder().items;
    return items.find((x) => x.id === state.manageInstId) || items.find((x) => x.isCurrent) || items[0] || null;
  }

  function getManageSample(item) {
    if (!state.manageSamples[item.id]) {
      const modCount = item.modCount || 0;
      state.manageSamples[item.id] = {
        mods: modCount > 0 ? [
          { id: "sodium", name: "Sodium", version: "0.6.0", file: `sodium-${item.mcVersion}.jar`, size: "1.3 MB", date: "2026-12-14", enabled: true },
          { id: "iris", name: "Iris Shaders", version: "1.8.1", file: `iris-${item.mcVersion}.jar`, size: "2.4 MB", date: "2026-12-12", enabled: true },
          { id: "lithium", name: "Lithium", version: "0.14.2", file: `lithium-${item.mcVersion}.jar`, size: "692 KB", date: "2026-12-09", enabled: true },
          { id: "modmenu", name: "Mod Menu", version: "11.0.3", file: `modmenu-${item.mcVersion}.jar`, size: "810 KB", date: "2026-12-05", enabled: false },
        ] : [],
        rps: modCount > 0 ? [
          { id: "staytrue", name: "Stay True", size: "6.2 MB", date: "2026-12-02" },
        ] : [],
        worlds: modCount > 0 ? [
          { id: "main", name: "主生存存档", lastPlayed: "2026-12-20 19:22" },
        ] : [],
      };
    }
    return state.manageSamples[item.id];
  }

  function renderManageLists(item) {
    const sample = getManageSample(item);
    const modCount = sample.mods.length;
    const rpCount = sample.rps.length;
    const worldCount = sample.worlds.length;

    $("#imStatMods").textContent = String(modCount);
    $("#imStatRp").textContent = String(rpCount);
    $("#imStatWorlds").textContent = String(worldCount);

    const modsBadge = $("#imModsBadge");
    modsBadge.textContent = String(modCount);
    modsBadge.hidden = !modCount;
    const rpBadge = $("#imRpBadge");
    rpBadge.textContent = String(rpCount);
    rpBadge.hidden = !rpCount;
    const worldsBadge = $("#imWorldsBadge");
    worldsBadge.textContent = String(worldCount);
    worldsBadge.hidden = !worldCount;

    const q = (state.manageModSearch || "").trim().toLowerCase();
    const filteredMods = q
      ? sample.mods.filter((m) => m.name.toLowerCase().includes(q) || m.file.toLowerCase().includes(q))
      : sample.mods;
    const enabledCount = sample.mods.filter((m) => m.enabled).length;
    $("#imModCountText").textContent = modCount > 0 ? `${enabledCount} / ${modCount} 已启用` : "0 个";

    const modsEmpty = $("#imModsEmpty");
    const modsCard = $("#imModsListCard");
    if (filteredMods.length === 0) {
      modsEmpty.hidden = false;
      modsCard.hidden = true;
      $("#imModsEmptyText").textContent = q
        ? `没有匹配「${state.manageModSearch}」的模组`
        : "可直接把 .jar 放进 mods 文件夹，或前往下载页安装。";
    } else {
      modsEmpty.hidden = true;
      modsCard.hidden = false;
      modsCard.innerHTML = filteredMods.map((m) => {
        const baseFile = m.file.replace(/\.disabled$/i, "").replace(/\.jar$/i, "");
        const selected = state.manageModSelected.has(m.id);
        return `
        <div class="im-list-row im-list-row--mod${m.enabled ? "" : " is-disabled"}${selected ? " is-selected" : ""}" data-im-mod-row="${m.id}" aria-selected="${selected}">
          <div class="im-item-icon-wrap">
            <div class="im-item-icon">
              <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true">
                <path d="M21 8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16Z"></path>
                <path d="m3.3 7 8.7 5 8.7-5M12 22V12"></path>
              </svg>
            </div>
            ${selected ? `<span class="im-sel-check" aria-hidden="true"><svg width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"><path d="M20 6 9 17l-5-5"></path></svg></span>` : ""}
          </div>
          <div class="im-item-meta">
            <div class="im-item-title-line">
              <span class="im-item-title">${m.name}</span>
              ${m.version ? `<span class="im-item-pill">${m.version}</span>` : ""}
              ${m.enabled ? "" : `<span class="im-item-pill im-item-pill--disabled">已禁用</span>`}
            </div>
            <span class="im-item-sub">${baseFile}</span>
          </div>
          <div class="im-row-actions">
            <button type="button" class="im-row-icon-btn" data-im-mod-detail="${m.id}" title="详情" aria-label="详情">
              <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true">
                <circle cx="12" cy="12" r="10"></circle><path d="M12 16v-4"></path><path d="M12 8h.01"></path>
              </svg>
            </button>
            <button type="button" class="im-row-icon-btn" data-im-mod-locate="${m.id}" title="打开文件位置" aria-label="打开文件位置">
              <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true">
                <path d="M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"></path>
              </svg>
            </button>
            <button type="button" class="im-row-icon-btn" data-im-mod-toggle="${m.id}" title="${m.enabled ? "禁用" : "启用"}" aria-label="${m.enabled ? "禁用" : "启用"}">
              ${m.enabled
                ? `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><circle cx="12" cy="12" r="10"></circle><path d="m4.9 4.9 14.2 14.2"></path></svg>`
                : `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><circle cx="12" cy="12" r="10"></circle><path d="m9 12 2 2 4-4"></path></svg>`}
            </button>
            <button type="button" class="im-row-icon-btn im-row-icon-btn--danger" data-im-mod-del="${m.id}" title="删除模组" aria-label="删除 ${m.name}">
              <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true">
                <path d="M3 6h18"></path><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6"></path><path d="M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"></path>
              </svg>
            </button>
          </div>
        </div>
      `;
      }).join("");
    }

    // 同步批量操作条
    const selCount = state.manageModSelected.size;
    const normalBar = $("#imModsNormalToolbar");
    const batchBar = $("#imModsBatchToolbar");
    if (normalBar && batchBar) {
      normalBar.hidden = selCount > 0;
      batchBar.hidden = selCount === 0;
      $("#imModsSelectedCount").textContent = `已选 ${selCount} 个`;
      const allSel = filteredMods.length > 0 && filteredMods.every((m) => state.manageModSelected.has(m.id));
      $("#imModsSelectAllBtn").textContent = allSel ? "取消全选" : "全选";
    }

    $("#imRpCountText").textContent = `${rpCount} 个`;
    const rpEmpty = $("#imRpEmpty");
    const rpCard = $("#imRpListCard");
    rpEmpty.hidden = rpCount > 0;
    rpCard.hidden = rpCount === 0;
    rpCard.innerHTML = sample.rps.map((r) => `
      <div class="im-list-row">
        <div class="im-item-icon">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true">
            <circle cx="13.5" cy="6.5" r=".5" fill="currentColor"></circle><circle cx="17.5" cy="10.5" r=".5" fill="currentColor"></circle>
            <path d="M12 2C6.5 2 2 6.5 2 12s4.5 10 10 10c.93 0 1.65-.75 1.65-1.69 0-.44-.18-.84-.44-1.12a1.64 1.64 0 0 1-.44-1.13c0-.93.75-1.69 1.69-1.69h2c3.05 0 5.54-2.49 5.54-5.55C22 6.01 17.46 2 12 2Z"></path>
          </svg>
        </div>
        <div class="im-item-meta">
          <span class="im-item-title">${r.name}</span>
          <span class="im-item-sub">resourcepacks</span>
        </div>
        <span class="im-item-col">${r.size}</span>
        <span class="im-item-col im-item-col--muted">${r.date}</span>
        <button type="button" class="im-row-del-btn" data-im-rp-del="${r.id}" title="删除资源包" aria-label="删除 ${r.name}">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true">
            <path d="M3 6h18"></path><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6"></path><path d="M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"></path>
          </svg>
        </button>
      </div>
    `).join("");

    $("#imWorldsCountText").textContent = `${worldCount} 个`;
    const worldsEmpty = $("#imWorldsEmpty");
    const worldsCard = $("#imWorldsListCard");
    worldsEmpty.hidden = worldCount > 0;
    worldsCard.hidden = worldCount === 0;
    worldsCard.innerHTML = sample.worlds.map((w) => `
      <div class="im-list-row">
        <div class="im-item-icon">
          <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true">
            <circle cx="12" cy="12" r="10"></circle><path d="M2 12h20"></path>
            <path d="M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z"></path>
          </svg>
        </div>
        <div class="im-item-meta">
          <span class="im-item-title">${w.name}</span>
          <span class="im-item-sub">保存于 ${w.lastPlayed}</span>
        </div>
        <span class="im-item-col"></span>
        <button type="button" class="im-action-btn im-action-btn--sm" data-toast="原型提示：打开世界存档目录">打开</button>
        <button type="button" class="im-row-del-btn" data-im-world-del="${w.id}" title="删除世界存档" aria-label="删除 ${w.name}">
          <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true">
            <path d="M3 6h18"></path><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6"></path><path d="M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"></path>
          </svg>
        </button>
      </div>
    `).join("");
  }

  function renderInstanceManage() {
    const item = getManagedInstance();
    if (!item) return;
    state.manageInstId = item.id;
    const folderName = currentFolder().name || "mc";
    const baseDir = `D:\\MineCraft\\Client\\${folderName}\\.minecraft\\versions\\${item.versionId || item.name}`;
    const createdDate = item.createdAt || "2024-05-15";
    const sizeText = item.sizeText || (item.modCount > 0 ? `${(item.modCount * 2.4 + 25.4).toFixed(1)} MB` : "25.4 MB");
    const lastPlayedShort = (item.lastPlayedText || "未启动过").replace(/^最近游玩\s*/, "");

    $("#imHeroIconImg").src = item.icon || "./assets/block_emerald.png";
    $("#imHeroName").textContent = item.name;
    $("#imHeroSubtitle").textContent = `${item.loader} · 创建于 ${createdDate}`;
    $("#imStatLastPlayed").textContent = lastPlayedShort;
    $("#imStatSize").textContent = sizeText;
    $("#imPathText").textContent = baseDir;
    $("#imFileInstPath").textContent = baseDir;
    $("#imFileSavesPath").textContent = `${baseDir}\\saves`;
    $("#imFileModsPath").textContent = `${baseDir}\\mods`;
    $("#imFileRpPath").textContent = `${baseDir}\\resourcepacks`;

    renderManageLists(item);
    $("#imMakeCurrentWrap").hidden = Boolean(item.isCurrent);
    selectManageTab(state.manageTab, false);
  }

  function selectManageTab(tabName, moveFocus = false) {
    state.manageTab = tabName || "overview";
    const tabs = $$("[data-im-tab]");
    for (const tab of tabs) {
      const active = tab.dataset.imTab === state.manageTab;
      tab.setAttribute("aria-selected", String(active));
      tab.tabIndex = active ? 0 : -1;
      if (active && moveFocus) tab.focus();
    }
    for (const panel of $$("[data-im-panel]")) {
      panel.hidden = panel.dataset.imPanel !== state.manageTab;
    }
  }

  function openConfig(id) {
    const item = currentFolder().items.find((x) => x.id === id);
    if (!item) return;
    state.manageInstId = item.id;
    state.manageTab = "overview";
    state.manageModSelected.clear();
    state.manageModLastId = null;
    renderInstanceManage();
    switchPage("instance_manage");
  }

  function updateStudioChrome() {
    const title = $("#studioTitle");
    const strip = $("#proposalStrip");
    if (state.activePage === "home") {
      if (state.designMode === "proposed") {
        title.textContent = "NegiCraft Launcher · 首页设计沙盒（合体停靠栏 + 下拉面板统一优化）";
        strip.innerHTML = `
          <strong>当前展示（合体停靠栏与下拉菜单统一）：</strong>
          <span class="proposal-chip">1. 停靠栏与下拉面板统一 6px 外内边距、18px 圆角、8px 间距与磨砂材质</span>
          <span class="proposal-chip">2. 去掉图标底色，统一 32px 图标与文字同列对齐，箭头 180° 旋转</span>
          <span class="proposal-chip">3. 精简 Forge 重复版本号，52px 等高行 + 4.5 行滚动 + 键盘上下键</span>
        `;
      } else {
        title.textContent = "NegiCraft Launcher · 首页设计沙盒（原始现状）";
        strip.innerHTML = `
          <strong>当前展示（现行 WPF 首页复刻）：</strong>
          <span class="proposal-chip">1. 左上 3D 皮肤舞台</span>
          <span class="proposal-chip">2. 右下角 380px 合体停靠栏（实例选择 + 启动游戏）</span>
          <span class="proposal-chip">3. 左下角启动进度浮卡</span>
        `;
      }
    } else if (state.activePage === "instance_manage") {
      title.textContent = "NegiCraft Launcher · 实例配置页设计观察";
      strip.innerHTML = `
        <strong>当前展示（全 Tab 统一玻璃材质）：</strong>
        <span class="proposal-chip">1. 返回按钮 10px 圆角与主侧栏顶边齐平，Tab 栏去底板、选中态复用深色玻璃</span>
        <span class="proposal-chip">2. 概览：无底板图标 + 铅笔就地改名 + 四格统计 + 路径/导出/删除聚合卡</span>
        <span class="proposal-chip">3. 设置/模组/资源包/世界/文件全套统一玻璃卡片、分组标题、工具栏与空态</span>
      `;
    } else if (state.activePage === "download") {
      if (state.designMode === "proposed") {
        title.textContent = "NegiCraft Launcher · 下载页设计沙盒（同源毛玻璃材质 + 行内下载）";
        strip.innerHTML = `
          <strong>当前展示（与实例页同源材质系统）：</strong>
          <span class="proposal-chip">1. Panel / Control 材质与压暗层全站统一，主侧栏升至 70%</span>
          <span class="proposal-chip">2. 内嵌圆角行 + 36px 图标磁贴 + Java 合并进副标题 + 悬停右箭头</span>
          <span class="proposal-chip">3. 安静圆点徽标（「最新」/「当前」共用）+ 合并「排序:」与「其他」筛选</span>
          <span class="proposal-chip">4. 分类栏 8% 选中态 + 草方块图标；悬浮圆钮区分待机/进度环下载态</span>
        `;
      } else {
        title.textContent = "NegiCraft Launcher · 下载页设计沙盒（原始现状）";
        strip.innerHTML = `
          <strong>当前展示（原始现状）：</strong>
          <span class="proposal-chip">实心黑面板 + 独立 Java 标签 + 蓝色最新徽标 + 右侧分类计数</span>
        `;
      }
    } else {
      if (state.designMode === "proposed") {
        title.textContent = "NegiCraft Launcher · 实例页设计沙盒（同源提亮选中态）";
        strip.innerHTML = `
          <strong>当前展示（同源材质提亮 + 工具栏减重）：</strong>
          <span class="proposal-chip">1. 选中卡显示「当前」白底徽标，同色底座叠加 12% 均匀提亮 + 18% 微边与 #fafafa 启动按钮</span>
          <span class="proposal-chip">2. 混黑 90% 降饱和（0.75），保持壁纸基调不泛粉；三张卡片顶部齐平无悬浮感</span>
          <span class="proposal-chip">3. 移除工具栏右侧重复「+ 新建」，仅保留底部新建入口；壁纸本地持久化</span>
        `;
      } else {
        title.textContent = "NegiCraft Launcher · 实例页设计沙盒（原始现状）";
        strip.innerHTML = `
          <strong>当前展示（原始现状）：</strong>
          <span class="proposal-chip">旧版实心卡 + 170px 截断 + 右下悬浮 FAB</span>
        `;
      }
    }
  }

  function switchPage(pageName) {
    state.activePage = pageName;
    for (const page of $$(".page")) {
      page.classList.toggle("is-active", page.dataset.page === pageName);
    }
    for (const navBtn of $$("[data-nav]")) {
      if (navBtn.dataset.nav === pageName) {
        navBtn.setAttribute("aria-current", "page");
      } else {
        navBtn.removeAttribute("aria-current");
      }
    }
    updateStudioChrome();
  }

  function openContextAt(id, anchorX, anchorY) {
    const item = currentFolder().items.find((x) => x.id === id);
    if (!item) return;
    state.contextTargetId = id;
    const makeCurBtn = $(`[data-ctx="make-current"]`, contextPopover);
    makeCurBtn.hidden = item.isCurrent;

    if (typeof contextPopover.showPopover === "function") {
      contextPopover.showPopover();
    } else {
      contextPopover.classList.add(":popover-open");
    }

    const rect = contextPopover.getBoundingClientRect();
    const x = Math.max(8, Math.min(anchorX, window.innerWidth - rect.width - 8));
    const y = Math.max(8, Math.min(anchorY, window.innerHeight - rect.height - 8));
    contextPopover.style.left = `${x}px`;
    contextPopover.style.top = `${y}px`;
  }

  function closePopover(el) {
    if (typeof el.hidePopover === "function") {
      try {
        el.hidePopover();
      } catch {
        // already closed
      }
    } else {
      el.classList.remove(":popover-open");
    }
  }

  // =========================================================
  // 事件绑定
  // =========================================================
  instancesContainer.addEventListener("click", (e) => {
    const card = e.target.closest(".inst-card, .inst-row");
    if (!card) return;
    const id = card.dataset.id;
    const actionBtn = e.target.closest("[data-action]");

    if (actionBtn) {
      e.stopPropagation();
      const action = actionBtn.dataset.action;
      if (action === "launch") {
        launchInstance(id);
      } else if (action === "config") {
        openConfig(id);
      } else if (action === "more") {
        const r = actionBtn.getBoundingClientRect();
        openContextAt(id, r.right - 176, r.bottom + 6);
      }
      return;
    }

    makeCurrent(id);
  });

  instancesContainer.addEventListener("dblclick", (e) => {
    const card = e.target.closest(".inst-card, .inst-row");
    if (!card || e.target.closest("[data-action]")) return;
    launchInstance(card.dataset.id);
  });

  instancesContainer.addEventListener("contextmenu", (e) => {
    const card = e.target.closest(".inst-card, .inst-row");
    if (!card) return;
    e.preventDefault();
    openContextAt(card.dataset.id, e.clientX, e.clientY);
  });

  // 搜索
  searchInput.addEventListener("input", () => {
    state.search = searchInput.value;
    searchClearBtn.classList.toggle("is-visible", state.search.length > 0);
    renderInstances();
  });

  searchClearBtn.addEventListener("click", () => {
    state.search = "";
    searchInput.value = "";
    searchClearBtn.classList.remove("is-visible");
    searchInput.focus();
    renderInstances();
  });

  $("#clearFiltersBtn").addEventListener("click", () => {
    state.search = "";
    state.loaderFilter = "全部加载器";
    state.versionFilter = "全部";
    searchInput.value = "";
    searchClearBtn.classList.remove("is-visible");
    for (const b of $$("#instSortPopover [data-inst-sort]")) {
      b.setAttribute("aria-current", String(b.dataset.instSort === "recent"));
    }
    for (const b of $$("#loaderPopover [data-loader]")) {
      b.setAttribute("aria-current", String(b.dataset.loader === "全部加载器"));
    }
    renderInstances();
  });

  // 排序切换
  for (const btn of $$("[data-sort]")) {
    btn.addEventListener("click", () => {
      const nextSort = btn.dataset.sort;
      if (state.sort === nextSort) return;
      state.sort = nextSort;
      for (const b of $$("[data-sort]")) {
        b.setAttribute("aria-pressed", String(b.dataset.sort === nextSort));
      }
      reorderExistingNodes();
    });
  }

  // 视图切换
  for (const btn of $$("[data-view]")) {
    btn.addEventListener("click", () => {
      const nextView = btn.dataset.view;
      if (state.view === nextView) return;
      state.view = nextView;
      for (const b of $$("[data-view]")) {
        b.setAttribute("aria-pressed", String(b.dataset.view === nextView));
      }
      renderInstances();
    });
  }

  // 加载器 Popover 选择
  loaderPopover.addEventListener("click", (e) => {
    const item = e.target.closest("[data-loader]");
    if (!item) return;
    state.loaderFilter = item.dataset.loader;
    for (const b of $$("#loaderPopover [data-loader]")) {
      b.setAttribute("aria-current", String(b === item));
    }
    closePopover(loaderPopover);
    renderInstances();
  });

  // 排序下拉选择
  instSortPopover.addEventListener("click", (e) => {
    const item = e.target.closest("[data-inst-sort]");
    if (!item) return;
    const nextSort = item.dataset.instSort;
    closePopover(instSortPopover);
    if (state.sort === nextSort) return;
    state.sort = nextSort;
    instSortLabel.textContent = formatSortLabel(nextSort);
    for (const b of $$("#instSortPopover [data-inst-sort]")) {
      b.setAttribute("aria-current", String(b === item));
    }
    for (const b of $$("[data-sort]")) {
      b.setAttribute("aria-pressed", String(b.dataset.sort === nextSort));
    }
    reorderExistingNodes();
  });

  // 游戏版本筛选下拉选择
  versionFilterPopover?.addEventListener("click", (e) => {
    const item = e.target.closest("[data-version-filter]");
    if (!item) return;
    const nextVer = item.dataset.versionFilter;
    closePopover(versionFilterPopover);
    if (state.versionFilter === nextVer) return;
    state.versionFilter = nextVer;
    renderInstances();
  });

  // 「新建 ⌄」拆分菜单动作
  instNewPopover.addEventListener("click", (e) => {
    const item = e.target.closest("[data-inst-new]");
    if (!item) return;
    closePopover(instNewPopover);
    if (item.dataset.instNew === "install") {
      installDialog.showModal();
    } else if (item.dataset.instNew === "import") {
      showToast("导入整合包：支持 .mrpack / .zip 拖入或选择");
    }
  });

  $("#manageFoldersInSettingsBtn").addEventListener("click", () => {
    closePopover(folderPopover);
    switchPage("settings");
    showToast("可在设置中管理、添加或重命名游戏目录");
  });

  // 目录 Popover 选择
  folderPopover.addEventListener("click", (e) => {
    const item = e.target.closest("[data-folder]");
    if (!item) return;
    state.folderKey = item.dataset.folder;
    state.versionFilter = "全部";
    closePopover(folderPopover);
    renderInstances();
  });

  // 上下文 Popover 动作
  contextPopover.addEventListener("click", (e) => {
    const btn = e.target.closest("[data-ctx]");
    if (!btn) return;
    const id = state.contextTargetId;
    const inst = currentFolder().items.find((x) => x.id === id);
    closePopover(contextPopover);
    if (!inst) return;

    const act = btn.dataset.ctx;
    if (act === "make-current") makeCurrent(id);
    else if (act === "launch") launchInstance(id);
    else if (act === "config") openConfig(id);
    else if (act === "open-dir") showToast(`打开目录：.minecraft/versions/${inst.name}`);
    else if (act === "open-saves") showToast(`打开存档：${inst.name}/saves`);
    else if (act === "export") showToast(`准备导出整合包：${inst.name}.mrpack`);
    else if (act === "delete") {
      state.pendingDeleteId = id;
      deleteDialogDesc.textContent = `确定要把「${inst.name}」移入回收站吗？（仅在原型内存中生效，可点击顶部「重置示例」恢复）`;
      deleteDialog.showModal();
    }
  });

  // 刷新按钮
  $("#refreshBtn").addEventListener("click", () => {
    renderInstances();
    showToast("已刷新当前目录的实例列表");
  });
  $("#instHeaderRefreshBtn").addEventListener("click", () => {
    renderInstances();
    showToast("已刷新当前目录的实例列表");
  });

  // 导航切换
  for (const navBtn of $$("[data-nav]")) {
    navBtn.addEventListener("click", () => switchPage(navBtn.dataset.nav));
  }
  for (const gotoBtn of $$("[data-goto]")) {
    gotoBtn.addEventListener("click", () => switchPage(gotoBtn.dataset.goto));
  }

  // Toast 通用触发
  document.addEventListener("click", (e) => {
    const t = e.target.closest("[data-toast]");
    if (!t) return;
    if (t.closest("#folderPopover")) closePopover(folderPopover);
    showToast(t.dataset.toast);
  });

  // 新建实例 <dialog>
  installForm.addEventListener("submit", () => {
    const name = $("#newInstName").value.trim();
    const ver = $("#newInstVersion").value.trim() || "1.21.1";
    const loader = $("#newInstLoader").value;
    if (!name) return;

    const icons = [
      "./assets/block_diamond.png",
      "./assets/block_grass.png",
      "./assets/block_crafting.png",
      "./assets/block_anvil.png",
    ];
    const items = currentFolder().items;
    items.unshift({
      id: `custom-${Date.now()}`,
      name,
      versionId: name,
      mcVersion: ver,
      loader,
      modCount: loader === "原版" ? 0 : 120,
      icon: icons[items.length % icons.length],
      lastPlayedDays: 0,
      lastPlayedText: "最近游玩 刚刚",
      isCurrent: items.length === 0,
    });
    renderInstances();
    showToast(`已添加测试实例：${name}`);
  });

  installDialog.addEventListener("close", () => {
    installDialog.returnValue = "";
  });

  // 删除确认 <dialog>
  deleteDialog.addEventListener("close", () => {
    const result = deleteDialog.returnValue;
    deleteDialog.returnValue = "";
    if (result === "delete" && state.pendingDeleteId) {
      const folder = currentFolder();
      const idx = folder.items.findIndex((x) => x.id === state.pendingDeleteId);
      if (idx >= 0) {
        const [removed] = folder.items.splice(idx, 1);
        if (removed.isCurrent && folder.items.length > 0) {
          folder.items[0].isCurrent = true;
        }
        renderInstances();
        showToast(`已从原型列表中移除「${removed.name}」`);
        if (state.activePage === "instance_manage" && state.manageInstId === removed.id) {
          state.manageInstId = null;
          switchPage("instances");
        }
      }
    }
    state.pendingDeleteId = null;
  });

  // =========================================================
  // 原型对比控制台（现状 vs 改进 / 尺寸 / 壁纸 / 模糊度）
  // =========================================================
  for (const modeBtn of $$("[data-mode-btn]")) {
    modeBtn.addEventListener("click", () => {
      const mode = modeBtn.dataset.modeBtn;
      state.designMode = mode;
      document.body.dataset.designMode = mode;
      if (mode === "proposed" && (state.dlKind === "old" || state.dlKind === "april")) {
        state.dlKind = "other";
      } else if (mode === "current" && state.dlKind === "other") {
        state.dlKind = "old";
      }
      for (const b of $$("[data-mode-btn]")) {
        b.setAttribute("aria-pressed", String(b.dataset.modeBtn === mode));
      }
      renderInstances();
      renderDownloadPage();
      renderDownloadTasks();
      updateStudioChrome();
      if (typeof syncToolbarTabStop === "function") syncToolbarTabStop();
    });
  }

  for (const sizeBtn of $$("[data-size-btn]")) {
    sizeBtn.addEventListener("click", () => {
      const sz = sizeBtn.dataset.sizeBtn;
      launcherShell.dataset.size = sz;
      for (const b of $$("[data-size-btn]")) {
        b.setAttribute("aria-pressed", String(b.dataset.sizeBtn === sz));
      }
    });
  }

  const STUDIO_PREFS_KEY = "negicraft_design_prefs_v1";
  const WALLPAPER_DATA_FALLBACK_KEY = "negicraft_design_wallpaper_fallback_v1";
  const WALLPAPER_DB_NAME = "negi_design_studio_db";
  const WALLPAPER_STORE = "assets";
  const WALLPAPER_RECORD_KEY = "custom_wallpaper";
  let currentWallpaperObjectUrl = null;

  function loadStudioPrefs() {
    try {
      const raw = localStorage.getItem(STUDIO_PREFS_KEY);
      if (!raw) return {};
      const parsed = JSON.parse(raw);
      return parsed && typeof parsed === "object" ? parsed : {};
    } catch {
      return {};
    }
  }

  function saveStudioPrefs(patch) {
    try {
      const next = { ...loadStudioPrefs(), ...patch };
      localStorage.setItem(STUDIO_PREFS_KEY, JSON.stringify(next));
    } catch {
      // 忽略无痕模式或存储受限情况
    }
  }

  function openWallpaperDb() {
    return new Promise((resolve, reject) => {
      if (!("indexedDB" in window)) {
        reject(new Error("IndexedDB unavailable"));
        return;
      }
      const req = indexedDB.open(WALLPAPER_DB_NAME, 1);
      req.onupgradeneeded = () => {
        const db = req.result;
        if (!db.objectStoreNames.contains(WALLPAPER_STORE)) {
          db.createObjectStore(WALLPAPER_STORE);
        }
      };
      req.onsuccess = () => resolve(req.result);
      req.onerror = () => reject(req.error || new Error("IndexedDB open error"));
    });
  }

  async function saveWallpaperBlob(file) {
    try {
      const db = await openWallpaperDb();
      await new Promise((resolve, reject) => {
        const tx = db.transaction(WALLPAPER_STORE, "readwrite");
        tx.objectStore(WALLPAPER_STORE).put({ blob: file, name: file.name || "custom" }, WALLPAPER_RECORD_KEY);
        tx.oncomplete = () => resolve();
        tx.onerror = () => reject(tx.error);
      });
      db.close();
      saveStudioPrefs({ hasCustomWallpaper: true, wallpaperName: file.name || "custom" });
      return;
    } catch {
      // IndexedDB 不可用时回退至 localStorage DataURL
    }

    try {
      const reader = new FileReader();
      reader.onload = () => {
        if (typeof reader.result === "string") {
          localStorage.setItem(WALLPAPER_DATA_FALLBACK_KEY, reader.result);
          saveStudioPrefs({ hasCustomWallpaper: true, wallpaperName: file.name || "custom" });
        }
      };
      reader.readAsDataURL(file);
    } catch {
      // 忽略存储超限
    }
  }

  async function loadSavedWallpaperUrl() {
    try {
      const db = await openWallpaperDb();
      const record = await new Promise((resolve, reject) => {
        const tx = db.transaction(WALLPAPER_STORE, "readonly");
        const req = tx.objectStore(WALLPAPER_STORE).get(WALLPAPER_RECORD_KEY);
        req.onsuccess = () => resolve(req.result || null);
        req.onerror = () => reject(req.error);
      });
      db.close();
      if (record?.blob) {
        return { url: URL.createObjectURL(record.blob), name: record.name || "自定义壁纸" };
      }
    } catch {
      // 尝试回退存储
    }

    try {
      const dataUrl = localStorage.getItem(WALLPAPER_DATA_FALLBACK_KEY);
      if (dataUrl) {
        return { url: dataUrl, name: loadStudioPrefs().wallpaperName || "自定义壁纸" };
      }
    } catch {
      // ignore
    }
    return null;
  }

  async function clearSavedWallpaper() {
    try {
      localStorage.removeItem(WALLPAPER_DATA_FALLBACK_KEY);
      localStorage.removeItem(STUDIO_PREFS_KEY);
    } catch {
      // ignore
    }
    try {
      const db = await openWallpaperDb();
      await new Promise((resolve) => {
        const tx = db.transaction(WALLPAPER_STORE, "readwrite");
        tx.objectStore(WALLPAPER_STORE).delete(WALLPAPER_RECORD_KEY);
        tx.oncomplete = () => resolve();
        tx.onerror = () => resolve();
      });
      db.close();
    } catch {
      // ignore
    }
  }

  function applyWallpaperUrl(url) {
    const bgArt = $("#bgArt");
    if (!bgArt) return;
    if (currentWallpaperObjectUrl && currentWallpaperObjectUrl.startsWith("blob:") && currentWallpaperObjectUrl !== url) {
      URL.revokeObjectURL(currentWallpaperObjectUrl);
    }
    currentWallpaperObjectUrl = url || null;
    if (url) {
      bgArt.classList.remove("bg-art--night");
      bgArt.style.backgroundImage = `url("${url}")`;
    } else {
      bgArt.classList.add("bg-art--night");
      bgArt.style.backgroundImage = "";
      document.documentElement.style.setProperty("--wallpaper-dominant", "#122026");
    }
  }

  function applyBgBlur(px, { persist = true } = {}) {
    const clamped = Math.max(0, Math.min(24, Math.round(Number(px) || 0)));
    document.documentElement.style.setProperty("--bg-blur", `${clamped}px`);
    const blurInput = $("#bgBlurRange");
    if (blurInput) blurInput.value = String(clamped);
    if (persist) saveStudioPrefs({ bgBlur: clamped });
    return clamped;
  }

  function applyBgDim(percent, { persist = true } = {}) {
    const clamped = Math.max(0, Math.min(60, Math.round(Number(percent) || 0)));
    document.documentElement.style.setProperty("--bg-dim", String(clamped / 100));
    const studioDim = $("#bgDimRange");
    const settingsDim = $("#settingsBgDimRange");
    const settingsDimVal = $("#settingsBgDimValue");
    if (studioDim) studioDim.value = String(clamped);
    if (settingsDim) settingsDim.value = String(clamped);
    if (settingsDimVal) settingsDimVal.textContent = `${clamped}%`;
    if (persist) saveStudioPrefs({ bgDim: clamped });
    return clamped;
  }

  function sampleWallpaperDominantAndBrightness(url, { autoDim = false } = {}) {
    const img = new Image();
    img.onload = () => {
      try {
        const canvas = document.createElement("canvas");
        canvas.width = 16;
        canvas.height = 16;
        const ctx = canvas.getContext("2d", { willReadFrequently: true });
        if (!ctx) return;
        ctx.drawImage(img, 0, 0, 16, 16);
        const { data } = ctx.getImageData(0, 0, 16, 16);
        let lumSum = 0;
        let satSum = 0;
        let wR = 0;
        let wG = 0;
        let wB = 0;
        let wTotal = 0;
        const pixelCount = data.length / 4;
        for (let i = 0; i < data.length; i += 4) {
          const r8 = data[i];
          const g8 = data[i + 1];
          const b8 = data[i + 2];
          const r = r8 / 255;
          const g = g8 / 255;
          const b = b8 / 255;
          const max = Math.max(r, g, b);
          const min = Math.min(r, g, b);
          const sat = max === 0 ? 0 : (max - min) / max;
          lumSum += 0.2126 * r + 0.7152 * g + 0.0722 * b;
          satSum += sat;
          // 给高饱和、中等以上亮度像素更高权重，抽出真实壁纸主色调
          const weight = 0.25 + sat * 1.5;
          wR += r8 * weight;
          wG += g8 * weight;
          wB += b8 * weight;
          wTotal += weight;
        }
        if (wTotal > 0) {
          const domR = Math.round(wR / wTotal);
          const domG = Math.round(wG / wTotal);
          const domB = Math.round(wB / wTotal);
          document.documentElement.style.setProperty("--wallpaper-dominant", `rgb(${domR}, ${domG}, ${domB})`);
        }
        if (autoDim) {
          const avgLum = lumSum / pixelCount;
          const avgSat = satSum / pixelCount;
          if (avgLum > 0.45 || avgSat > 0.45) {
            const current = Number($("#bgDimRange")?.value ?? 25);
            const boosted = applyBgDim(Math.min(60, Math.max(current, 25) + 12));
            showToast(`检测到高亮度/高饱和壁纸，已自动将背景压暗调至 ${boosted}%`);
          }
        }
      } catch {
        // 忽略跨域或绘制异常，保持当前压暗与基色设置
      }
    };
    img.src = url;
  }

  const initialPrefs = loadStudioPrefs();
  applyBgBlur(initialPrefs.bgBlur ?? Number($("#bgBlurRange")?.value ?? 0), { persist: false });
  applyBgDim(initialPrefs.bgDim ?? Number($("#bgDimRange")?.value ?? 25), { persist: false });
  loadSavedWallpaperUrl().then((saved) => {
    if (saved?.url) {
      applyWallpaperUrl(saved.url);
      sampleWallpaperDominantAndBrightness(saved.url, { autoDim: false });
    }
  });

  $("#bgBlurRange")?.addEventListener("input", (e) => {
    applyBgBlur(e.target.value);
  });

  $("#bgDimRange")?.addEventListener("input", (e) => {
    applyBgDim(e.target.value);
  });

  $("#settingsBgDimRange")?.addEventListener("input", (e) => {
    applyBgDim(e.target.value);
  });

  $("#wallpaperUpload").addEventListener("change", (e) => {
    const file = e.target.files?.[0];
    if (!file) return;
    const url = URL.createObjectURL(file);
    applyWallpaperUrl(url);
    saveWallpaperBlob(file);
    showToast(`已应用并保存自定义壁纸：${file.name}`);
    sampleWallpaperDominantAndBrightness(url, { autoDim: true });
  });

  $("#resetPrototypeBtn").addEventListener("click", () => {
    state.folders = structuredClone(INITIAL_FOLDERS);
    state.folderKey = "mc";
    state.search = "";
    state.loaderFilter = "全部加载器";
    state.versionFilter = "全部";
    state.sort = "recent";
    searchInput.value = "";
    searchClearBtn.classList.remove("is-visible");
    for (const b of $$("[data-sort]")) {
      b.setAttribute("aria-pressed", String(b.dataset.sort === "recent"));
    }
    for (const b of $$("#instSortPopover [data-inst-sort]")) {
      b.setAttribute("aria-current", String(b.dataset.instSort === "recent"));
    }
    for (const b of $$("#loaderPopover [data-loader]")) {
      b.setAttribute("aria-current", String(b.dataset.loader === "全部加载器"));
    }
    applyWallpaperUrl(null);
    clearSavedWallpaper();
    applyBgBlur(0);
    applyBgDim(25);
    renderInstances();
    showToast("已恢复初始原型数据与默认壁纸");
  });

  // =========================================================
  // Modern Web Guidance 标准回退逻辑
  // =========================================================
  // 1. 工具栏 roving tabindex 回退（仅当原生 focusgroup 不存在时）
  let syncToolbarTabStop = null;
  if (!("focusGroup" in HTMLElement.prototype)) {
    const bar = $("#instancesToolbar");
    const getItems = () =>
      $$("button, input", bar).filter((el) => el.offsetParent !== null && el.getAttribute("aria-disabled") !== "true");

    const initRoving = () => {
      const items = getItems();
      const active = items.find((el) => el.tabIndex === 0) || items[0];
      items.forEach((el) => {
        el.tabIndex = el === active ? 0 : -1;
      });
    };
    syncToolbarTabStop = initRoving;
    initRoving();

    bar.addEventListener("focusin", ({ target }) => {
      const items = getItems();
      if (items.includes(target)) {
        items.forEach((el) => {
          el.tabIndex = el === target ? 0 : -1;
        });
      }
    });

    bar.addEventListener("keydown", (e) => {
      if (e.target.tagName === "INPUT" && (e.key === "ArrowLeft" || e.key === "ArrowRight")) {
        return;
      }
      const items = getItems();
      const idx = items.indexOf(document.activeElement);
      if (idx < 0) return;
      const rtl = getComputedStyle(bar).direction === "rtl";
      const stepMap = { ArrowRight: rtl ? -1 : 1, ArrowLeft: rtl ? 1 : -1 };
      let next = -1;
      if (e.key in stepMap) {
        next = (idx + stepMap[e.key] + items.length) % items.length;
      } else if (e.key === "Home") {
        next = 0;
      } else if (e.key === "End") {
        next = items.length - 1;
      }
      if (next >= 0) {
        e.preventDefault();
        items[next].focus();
      }
    });
  }

  // 2. Anchor Positioning 回退 + aria-expanded 同步
  function wireAnchoredPopover(trigger, popover, alignEnd = false, preferAbove = false) {
    popover.addEventListener("toggle", ({ newState }) => {
      const isOpen = newState === "open";
      trigger.setAttribute("aria-expanded", String(isOpen));
      if (!isOpen || CSS.supports("position-area", "block-end")) return;

      const t = trigger.getBoundingClientRect();
      const p = popover.getBoundingClientRect();
      const top = preferAbove
        ? (t.top - p.height - 10 >= 8 ? t.top - p.height - 10 : t.bottom + 6)
        : (t.bottom + 6 + p.height <= window.innerHeight ? t.bottom + 6 : t.top - p.height - 6);
      popover.style.top = `${Math.max(8, top)}px`;
      const rawLeft = alignEnd ? t.right - p.width : t.left;
      popover.style.left = `${Math.max(8, Math.min(rawLeft, window.innerWidth - p.width - 8))}px`;
    });
  }
  wireAnchoredPopover(loaderFilterBtn, loaderPopover, false);
  wireAnchoredPopover(instSortDropdownBtn, instSortPopover, false);
  wireAnchoredPopover(versionFilterBtn, versionFilterPopover, false);
  if (toolbarNewMenuBtn && instNewPopover) wireAnchoredPopover(toolbarNewMenuBtn, instNewPopover, true);

  folderPopover.addEventListener("toggle", ({ newState }) => {
    const isOpen = newState === "open";
    const activeTrigger = state.designMode === "proposed" ? headerFolderBtn : folderPillBtn;
    activeTrigger.setAttribute("aria-expanded", String(isOpen));
    if (!isOpen || CSS.supports("position-area", "block-end")) return;
    const t = activeTrigger.getBoundingClientRect();
    const p = folderPopover.getBoundingClientRect();
    const top = t.bottom + 6 + p.height <= window.innerHeight ? t.bottom + 6 : t.top - p.height - 6;
    folderPopover.style.top = `${Math.max(8, top)}px`;
    const alignEnd = state.designMode !== "proposed";
    const rawLeft = alignEnd ? t.right - p.width : t.left;
    folderPopover.style.left = `${Math.max(8, Math.min(rawLeft, window.innerWidth - p.width - 8))}px`;
  });

  // 3. <dialog closedby="any"> 回退
  if (!("closedBy" in HTMLDialogElement.prototype)) {
    const outside = (e, dialog) => {
      if (e.target.closest("[popover]")) return false;
      const r = dialog.getBoundingClientRect();
      return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
    };
    for (const dialog of $$('dialog[closedby="any"]')) {
      let pressedOutside = false;
      dialog.addEventListener("pointerdown", (e) => {
        pressedOutside = outside(e, dialog);
      });
      dialog.addEventListener("pointerup", (e) => {
        if (pressedOutside && outside(e, dialog)) dialog.close();
      });
    }
  }

  // 4. Invoker Commands 回退（离线/不支持 commandfor 的环境保底）
  if (!("commandForElement" in HTMLButtonElement.prototype)) {
    document.addEventListener("click", (e) => {
      const btn = e.target.closest("button[commandfor][command]");
      if (!btn) return;
      const target = document.getElementById(btn.getAttribute("commandfor"));
      const cmd = btn.getAttribute("command");
      if (!target) return;
      if (cmd === "show-modal" && typeof target.showModal === "function") target.showModal();
      else if (cmd === "close" && typeof target.close === "function") target.close();
    });
  }

  // =========================================================
  // 下载页交互逻辑
  // =========================================================
  const dlGameView = $("#dlGameView");
  const dlPlaceholderBox = $("#dlPlaceholderBox");
  const dlRefreshBtn = $("#dlRefreshBtn");
  const dlSearchInput = $("#dlSearchInput");
  const dlSearchClearBtn = $("#dlSearchClearBtn");
  const dlSortBtn = $("#dlSortBtn");
  const dlSortLabel = $("#dlSortLabel");
  const dlSortPopover = $("#dlSortPopover");
  const dlListCard = $("#dlListCard");
  const dlVersionList = $("#dlVersionList");
  const dlEmptyBox = $("#dlEmptyBox");
  const dlEmptyText = $("#dlEmptyText");
  const dlGameRailCount = $("#dlGameRailCount");
  const dlTaskFabWrap = $("#dlTaskFabWrap");
  const dlTaskRing = $("#dlTaskRing");
  const dlTaskRingVisual = $("#dlTaskRingVisual");
  const dlTaskFabBtn = $("#dlTaskFabBtn");
  const dlVersionScroller = $("#dlVersionScroller");
  const dlTaskBadge = $("#dlTaskBadge");
  const dlTaskPopover = $("#dlTaskPopover");
  const dlTaskList = $("#dlTaskList");
  const dlTaskScroller = $("#dlTaskScroller");
  const dlTaskEmpty = $("#dlTaskEmpty");
  const dlInstallDialog = $("#dlInstallDialog");
  const dlInstallIconBtn = $("#dlInstallIconBtn");
  const dlInstallIconPreview = $("#dlInstallIconPreview");
  const dlSheetNameWrap = $(".dl-sheet-name-wrap");
  const dlInstallNameText = $("#dlInstallNameText");
  const dlEditNameBtn = $("#dlEditNameBtn");
  const dlInstallNameInput = $("#dlInstallNameInput");
  const dlResetVanillaBtn = $("#dlResetVanillaBtn");
  const dlCatalogLoadingBar = $("#dlCatalogLoadingBar");
  const dlInstallLoaderGrid = $("#dlInstallLoaderGrid");
  const dlHmclLoaderGrid = $("#dlHmclLoaderGrid");
  const dlNoLoaderNotice = $("#dlNoLoaderNotice");
  const dlLoaderSelectRows = $("#dlLoaderSelectRows");
  const dlLoaderVerHint = $("#dlLoaderVerHint");
  const dlLoaderVerList = $("#dlLoaderVerList");
  const dlInstallSummary = $("#dlInstallSummary");
  const dlInstallFootTags = $("#dlInstallFootTags");
  const dlIconPickerPopover = $("#dlIconPickerPopover");
  const dlIconPickerGrid = $("#dlIconPickerGrid");

  function compareVersionIds(aId, bId) {
    const a = String(aId).split(/[.\-_\s]+/);
    const b = String(bId).split(/[.\-_\s]+/);
    for (let i = 0; i < Math.min(a.length, b.length); i++) {
      const na = Number(a[i]);
      const nb = Number(b[i]);
      const isNum = Number.isInteger(na) && Number.isInteger(nb) && /^\d+$/.test(a[i]) && /^\d+$/.test(b[i]);
      const cmp = isNum ? na - nb : a[i].localeCompare(b[i], "en", { sensitivity: "base" });
      if (cmp !== 0) return cmp;
    }
    return a.length - b.length;
  }

  function getFilteredVersions() {
    const q = state.dlSearch.trim().toLowerCase();
    const list = GAME_VERSIONS.filter((v) => {
      if (state.dlKind === "other") {
        if (v.kind !== "old" && v.kind !== "april") return false;
      } else if (v.kind !== state.dlKind) {
        return false;
      }
      if (q && !v.id.toLowerCase().includes(q)) return false;
      return true;
    });
    return list.sort((a, b) => {
      if (state.dlSort === "name") return a.id.localeCompare(b.id, "en", { sensitivity: "base" });
      if (state.dlSort === "version") return compareVersionIds(b.id, a.id);
      return `${b.releasedAt} ${b.releasedTime || ""}`.localeCompare(`${a.releasedAt} ${a.releasedTime || ""}`);
    });
  }

  function renderDownloadPage() {
    const isProposed = state.designMode === "proposed";
    if (isProposed) {
      ensureSessionCatalog();
    }
    const isGame = state.dlCategory === "game";
    const isRes = !isGame && isProposed;
    const isPack = state.dlCategory === "pack";

    dlGameView.hidden = !isGame;
    if (dlResView) dlResView.hidden = !isRes;
    if (dlResFilterCard) dlResFilterCard.hidden = !isRes;
    dlPlaceholderBox.hidden = isGame || isRes;
    dlRefreshBtn.hidden = !isGame && !isRes;
    if (dlImportPackHeaderBtn) dlImportPackHeaderBtn.hidden = !(isRes && isPack);
    dlGameRailCount.textContent = String(GAME_VERSIONS.length);

    for (const btn of $$("[data-dl-kind]")) {
      btn.setAttribute("aria-pressed", String(btn.dataset.dlKind === state.dlKind));
    }

    for (const btn of $$("[data-dl-cat]")) {
      btn.setAttribute("aria-current", String(btn.dataset.dlCat === state.dlCategory));
    }

    if (isRes) {
      renderDownloadResources(state.dlCategory);
      return;
    }

    if (!isGame) {
      return;
    }

    const filtered = getFilteredVersions();

    dlVersionList.replaceChildren();
    dlListCard.hidden = filtered.length === 0;
    dlEmptyBox.hidden = filtered.length > 0;
    if (filtered.length === 0) {
      dlEmptyText.textContent = state.dlSearch.trim()
        ? `没有和「${state.dlSearch.trim()}」匹配的版本`
        : "这个筛选下没有版本";
      return;
    }

    for (const ver of filtered) {
      const showKindTag = ver.kind !== "release";
      const kindClass = ver.kind === "snapshot" ? "dl-tag--snapshot" : ver.kind === "april" ? "dl-tag--april" : "";
      if (isProposed) {
        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = "dl-row";
        btn.dataset.verId = ver.id;
        const fullTimestamp = ver.releasedTime ? `${ver.releasedAt} ${ver.releasedTime}` : ver.releasedAt;
        btn.innerHTML = `
          <div class="dl-row-icon-tile">
            <img class="dl-row-icon" src="${ver.icon}" alt="">
          </div>
          <div class="dl-row-info">
            <div class="dl-row-top">
              <span class="dl-row-id" title="${escapeAttr(ver.id)}">${escapeHtml(ver.id)}</span>
              ${ver.isLatest ? `<span class="dl-tag dl-tag--accent">最新</span>` : ""}
              ${showKindTag ? `<span class="dl-tag ${kindClass}">${escapeHtml(ver.kindLabel)}</span>` : ""}
            </div>
            <div class="dl-row-sub">
              <span>Java ${ver.javaVersion}</span>
            </div>
          </div>
          <span class="dl-row-date" title="发布时间：${escapeAttr(fullTimestamp)}">${escapeHtml(ver.releasedAt)}</span>
          <span class="dl-row-arrow" aria-hidden="true">
            <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <path d="M5 12h14M13 5l7 7-7 7"></path>
            </svg>
          </span>
        `;
        dlVersionList.append(btn);
      } else {
        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = "dl-row";
        btn.dataset.verId = ver.id;
        btn.innerHTML = `
          <img class="dl-row-icon" src="${ver.icon}" alt="">
          <div class="dl-row-info">
            <div class="dl-row-top">
              <span class="dl-row-id">${escapeHtml(ver.id)}</span>
              ${ver.isLatest ? `<span class="dl-tag dl-tag--accent">最新</span>` : ""}
              ${showKindTag ? `<span class="dl-tag ${kindClass}">${escapeHtml(ver.kindLabel)}</span>` : ""}
              <span class="dl-tag">Java ${ver.javaVersion}</span>
            </div>
            <div class="dl-row-sub">
              <span>${escapeHtml(ver.releasedAt)}</span>
              ${showKindTag ? `<span class="dl-row-dot dl-row-dup-kind" aria-hidden="true"></span><span class="dl-row-dup-kind">${escapeHtml(ver.kindLabel)}</span>` : ""}
            </div>
          </div>
          <span class="dl-row-arrow" aria-hidden="true">
            <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <path d="M5 12h14M13 5l7 7-7 7"></path>
            </svg>
          </span>
        `;
        dlVersionList.append(btn);
      }
    }
  }

  function renderDownloadTasks() {
    const tasks = state.dlTasks;
    const isProposed = state.designMode === "proposed";
    const activeTasks = tasks.filter((t) => t.state !== "done");
    const activeCount = activeTasks.length;
    const avgPercent = activeCount > 0
      ? Math.round(activeTasks.reduce((sum, t) => sum + (Number(t.percent) || 0), 0) / activeCount)
      : 0;
    const badgeCount = isProposed ? activeCount : tasks.length;

    if (dlTaskFabWrap) {
      dlTaskFabWrap.dataset.state = activeCount > 0 ? "downloading" : "idle";
    }
    if (dlTaskRing) {
      dlTaskRing.value = avgPercent;
      dlTaskRing.setAttribute("aria-valuetext", activeCount > 0 ? `${activeCount} 个任务进行中，平均进度 ${avgPercent}%` : "当前无下载任务");
    }
    if (dlTaskRingVisual) {
      dlTaskRingVisual.style.setProperty("--value", String(avgPercent));
    }

    dlTaskBadge.textContent = String(badgeCount);
    dlTaskBadge.hidden = badgeCount === 0;
    dlTaskScroller.hidden = tasks.length === 0;
    dlTaskEmpty.hidden = tasks.length > 0;
    dlTaskBadge.title = `${activeCount} 个进行中 / 共 ${tasks.length} 个任务`;

    dlTaskList.replaceChildren();
    for (const t of tasks) {
      const row = document.createElement("div");
      row.className = "dl-task-row";
      row.innerHTML = `
        <div class="dl-task-row-top">
          <div>
            <div class="dl-task-name">${escapeHtml(t.name)}</div>
            <div class="dl-task-meta">
              <span>${escapeHtml(t.status)}</span>
              <span>${t.percent}%</span>
            </div>
          </div>
          <div class="dl-task-actions">
            ${t.state === "running"
              ? `<button type="button" class="btn-sm-outline dl-task-mini-btn" data-task-op="pause" data-task-id="${escapeAttr(t.id)}">暂停</button>
                 <button type="button" class="btn-sm-outline dl-task-mini-btn" data-task-op="cancel" data-task-id="${escapeAttr(t.id)}">取消</button>`
              : t.state === "paused"
                ? `<button type="button" class="btn-sm-outline dl-task-mini-btn" data-task-op="resume" data-task-id="${escapeAttr(t.id)}">继续</button>`
                : ""}
          </div>
        </div>
        <div class="dl-task-bar"><span style="width:${t.percent}%"></span></div>
        <div class="dl-task-detail">${escapeHtml(t.detail)}</div>
      `;
      dlTaskList.append(row);
    }
  }

  const sessionKindStates = Object.fromEntries(LOADER_ORDER.map((k) => [k, "idle"]));

  function couldSupportMcVersion(kind, verId) {
    if (!verId) return false;
    const parts = verId.split(/[.\-\s]/);
    if (parts.length < 2) return true;
    const major = Number(parts[0]);
    const minor = Number(parts[1]);
    const patch = parts.length >= 3 ? Number(parts[2]) : 0;
    if (!Number.isFinite(major) || !Number.isFinite(minor)) return true;
    if (kind === "neoforge") {
      return major !== 1 || minor > 20 || (minor === 20 && Number.isFinite(patch) && patch >= 2);
    }
    if (kind === "fabric" || kind === "fabricapi" || kind === "quilt" || kind === "qsl") {
      return major !== 1 || minor >= 14;
    }
    return true;
  }

  function ensureSessionCatalog() {
    if (!sessionLoaderCatalog.data) {
      sessionLoaderCatalog.data = {};
    }
    if (sessionLoaderCatalog.status === "ready") {
      return Promise.resolve(sessionLoaderCatalog.data);
    }
    if (sessionLoaderCatalog.promise) {
      return sessionLoaderCatalog.promise;
    }

    const delays = {
      fabric: 120,
      optifine: 160,
      quilt: 200,
      neoforge: 240,
      fabricapi: 280,
      qsl: 320,
      forge: 420,
    };

    sessionLoaderCatalog.status = "loading";
    const promises = LOADER_ORDER.map((kind) => {
      if (sessionKindStates[kind] === "ready") return Promise.resolve();
      sessionKindStates[kind] = "loading";
      return new Promise((resolve) => {
        setTimeout(() => {
          for (const [verId, entry] of Object.entries(SESSION_CATALOG_SNAPSHOT)) {
            if (!sessionLoaderCatalog.data[verId]) sessionLoaderCatalog.data[verId] = {};
            if (Array.isArray(entry[kind])) {
              sessionLoaderCatalog.data[verId][kind] = entry[kind];
            }
          }
          sessionKindStates[kind] = "ready";
          if (dlInstallDialog.open) {
            if (state.dlInstall.pendingKinds?.[kind]) {
              delete state.dlInstall.pendingKinds[kind];
              const readyList = getVersionLoaders(state.dlInstall.versionId)[kind];
              if (Array.isArray(readyList) && readyList.length > 0) {
                state.dlInstall.selectedLoaders[kind] = readyList[0];
                syncAutoInstallName();
              }
            }
            renderInstallDialog();
          }
          resolve();
        }, delays[kind] || 220);
      });
    });

    sessionLoaderCatalog.promise = Promise.all(promises).then(() => {
      sessionLoaderCatalog.status = "ready";
      sessionLoaderCatalog.promise = null;
      return sessionLoaderCatalog.data;
    });
    return sessionLoaderCatalog.promise;
  }

  function getVersionLoaders(verId) {
    const catalog = sessionLoaderCatalog.data || {};
    return catalog[verId] || {};
  }

  function getSelectedLoaderEntries(ins) {
    return LOADER_ORDER
      .filter((kind) => Boolean(ins.selectedLoaders[kind]))
      .map((kind) => ({ kind, label: LOADER_CATALOG[kind].label, version: ins.selectedLoaders[kind] }));
  }

  function getLoaderConflictReason(kind, selectedLoaders) {
    const def = LOADER_CATALOG[kind];
    if (!def) return null;
    for (const activeKind of LOADER_ORDER) {
      if (!selectedLoaders[activeKind] || activeKind === kind) continue;
      if (def.incompatibleWith.includes(activeKind)) {
        return `与已选 ${LOADER_CATALOG[activeKind].label} 互斥`;
      }
    }
    return null;
  }

  function getEffectiveInstallIcon() {
    if (state.dlInstall.iconPreset) {
      const found = ICON_PRESETS.find((x) => x.key === state.dlInstall.iconPreset);
      if (found) return found.src;
    }
    if (state.designMode === "proposed") {
      const active = getSelectedLoaderEntries(state.dlInstall);
      if (active.length > 0 && LOADER_CATALOG[active[0].kind]) {
        return LOADER_CATALOG[active[0].kind].icon;
      }
    } else if (state.dlInstall.loader && LOADER_CATALOG[state.dlInstall.loader]) {
      return LOADER_CATALOG[state.dlInstall.loader].icon;
    }
    return "./assets/block_grass.png";
  }

  function renderInstallFooterAndIcon() {
    const ins = state.dlInstall;
    const isProposed = state.designMode === "proposed";
    dlInstallIconPreview.src = getEffectiveInstallIcon();

    if (isProposed) {
      const entries = getSelectedLoaderEntries(ins);
      dlResetVanillaBtn.hidden = entries.length === 0;
      const summaryText = entries.length > 0
        ? entries.map((e) => `${e.label} ${e.version}`).join(" + ")
        : "原版";
      dlInstallSummary.textContent = `Minecraft ${ins.versionId} · ${summaryText}`;
      dlInstallFootTags.innerHTML = [
        `<span class="dl-foot-tag dl-foot-tag--mc">${escapeHtml(ins.versionId)}</span>`,
        ...entries.flatMap((e) => [
          `<span class="dl-foot-tag dl-foot-tag--${escapeAttr(e.kind)}">${escapeHtml(e.label)}</span>`,
          `<span class="dl-foot-tag dl-foot-tag--loader-ver">${escapeHtml(e.version)}</span>`,
        ]),
      ].join("");
    } else {
      dlResetVanillaBtn.hidden = true;
      const loaderText = ins.loader
        ? `${LOADER_CATALOG[ins.loader].label} ${ins.loaderVersion || ""}`.trim()
        : "原版";
      dlInstallSummary.textContent = `Minecraft ${ins.versionId} · ${loaderText}`;
      dlInstallFootTags.innerHTML = `<span class="dl-foot-tag dl-foot-tag--mc">${escapeHtml(ins.versionId)}</span>`;
    }
  }

  function updateTileSubMarquees() {
    for (const sub of $$(".dl-hmcl-tile-sub", dlHmclLoaderGrid)) {
      const inner = sub.querySelector(".dl-hmcl-tile-sub-inner");
      if (!inner) continue;
      const overflow = inner.scrollWidth - sub.clientWidth;
      if (overflow > 1) {
        sub.classList.add("is-overflow");
        sub.style.setProperty("--scroll-dist", `-${overflow + 4}px`);
        sub.style.setProperty("--scroll-duration", `${Math.max(3.6, Math.min(7.5, 3.2 + overflow / 18)).toFixed(2)}s`);
      } else {
        sub.classList.remove("is-overflow");
        sub.style.removeProperty("--scroll-dist");
        sub.style.removeProperty("--scroll-duration");
      }
    }
  }

  function renderInlineVersionSelectors(ins, activePrimaryKinds) {
    dlLoaderSelectRows.replaceChildren();
    if (activePrimaryKinds.length === 0) {
      dlLoaderSelectRows.hidden = true;
      return;
    }

    dlLoaderSelectRows.hidden = false;
    const versionLoaders = getVersionLoaders(ins.versionId);

    const buildSelectRow = (kind, labelText, isOptionalApi) => {
      const row = document.createElement("div");
      row.className = "dl-loader-select-row";

      const head = document.createElement("div");
      head.className = "dl-loader-select-head";
      const lbl = document.createElement("label");
      lbl.className = "dl-sheet-sec-title";
      lbl.style.margin = "0";
      lbl.textContent = labelText;
      head.append(lbl);
      row.append(head);

      const sel = document.createElement("select");
      sel.className = "dl-brand-select";
      sel.dataset.inlineKind = kind;
      sel.dataset.optionalApi = String(Boolean(isOptionalApi));

      const isReady = sessionKindStates[kind] === "ready";
      const builds = versionLoaders[kind] || [];

      if (!isReady) {
        sel.disabled = true;
        const loadingOpt = document.createElement("option");
        loadingOpt.value = "";
        loadingOpt.textContent = "加载中…";
        sel.append(loadingOpt);
      } else {
        if (isOptionalApi) {
          if (builds.length === 0) return null;
          const noneOpt = document.createElement("option");
          noneOpt.value = "";
          noneOpt.textContent = "不安装";
          sel.append(noneOpt);
        }
        builds.forEach((ver, idx) => {
          const opt = document.createElement("option");
          opt.value = ver;
          opt.textContent = idx === 0 ? `${ver}（最新）` : ver;
          sel.append(opt);
        });
        sel.value = ins.selectedLoaders[kind] || (isOptionalApi ? "" : builds[0] || "");
      }

      row.append(sel);
      return row;
    };

    for (const kind of activePrimaryKinds) {
      const label = activePrimaryKinds.length === 1 ? "加载器版本" : `${LOADER_CATALOG[kind].label} 版本`;
      const row = buildSelectRow(kind, label, false);
      if (row) dlLoaderSelectRows.append(row);
    }

    if (activePrimaryKinds.includes("fabric")) {
      const apiRow = buildSelectRow("fabricapi", "Fabric API 版本", true);
      if (apiRow) dlLoaderSelectRows.append(apiRow);
    } else if (activePrimaryKinds.includes("quilt")) {
      const apiRow = buildSelectRow("qsl", "QSL/QFAPI 版本", true);
      if (apiRow) dlLoaderSelectRows.append(apiRow);
    }

    if (dlLoaderSelectRows.children.length === 0) {
      dlLoaderSelectRows.hidden = true;
    }
  }

  function renderInstallDialog() {
    const ins = state.dlInstall;
    const isProposed = state.designMode === "proposed";

    const showInput = !isProposed || ins.editingName;
    dlSheetNameWrap.classList.toggle("is-editing", isProposed && ins.editingName);
    dlInstallNameText.textContent = ins.name.trim() || ins.versionId;
    dlInstallNameText.hidden = showInput;
    dlEditNameBtn.hidden = showInput;
    dlInstallNameInput.hidden = !showInput;

    if (isProposed) {
      dlInstallLoaderGrid.replaceChildren();
      dlLoaderVerList.replaceChildren();
      dlCatalogLoadingBar.hidden = true;

      const versionLoaders = getVersionLoaders(ins.versionId);
      const visibleKinds = PRIMARY_TILE_KINDS.filter((kind) => {
        if (!couldSupportMcVersion(kind, ins.versionId)) return false;
        if (sessionKindStates[kind] === "ready") {
          return Array.isArray(versionLoaders[kind]) && versionLoaders[kind].length > 0;
        }
        return true;
      });
      const anyLoading = visibleKinds.some((k) => sessionKindStates[k] !== "ready");
      const activePrimaryKinds = PRIMARY_TILE_KINDS.filter(
        (k) => Boolean(ins.selectedLoaders[k]) || Boolean(ins.pendingKinds?.[k]),
      );

      dlHmclLoaderGrid.replaceChildren();
      dlHmclLoaderGrid.hidden = false;

      // 「原版」磁贴仅展示当前 MC 版本号；若已选加载器，点击可恢复为纯原版
      const vanillaBtn = document.createElement("button");
      vanillaBtn.type = "button";
      vanillaBtn.className = "dl-hmcl-tile";
      vanillaBtn.dataset.hmclVanilla = "1";
      vanillaBtn.setAttribute("aria-pressed", String(activePrimaryKinds.length === 0));
      vanillaBtn.innerHTML = `
        <img src="./assets/block_grass.png" alt="">
        <span class="dl-hmcl-tile-label">原版</span>
        <span class="dl-hmcl-tile-sub"><span class="dl-hmcl-tile-sub-inner">${escapeHtml(ins.versionId)}</span></span>
      `;
      dlHmclLoaderGrid.append(vanillaBtn);

      dlNoLoaderNotice.hidden = anyLoading || visibleKinds.length > 0;

      for (const kind of visibleKinds) {
        const def = LOADER_CATALOG[kind];
        const isChecked = Boolean(ins.selectedLoaders[kind]) || Boolean(ins.pendingKinds?.[kind]);
        const activeAll = { ...ins.selectedLoaders, ...(ins.pendingKinds || {}) };
        const conflictReason = isChecked ? null : getLoaderConflictReason(kind, activeAll);
        const isBlocked = Boolean(conflictReason);
        const isKindLoading = sessionKindStates[kind] !== "ready";

        let subText = "不安装";
        if (isBlocked) {
          subText = conflictReason.replace("与已选 ", "与").replace(" 互斥", "互斥");
        } else if (ins.selectedLoaders[kind]) {
          subText = ins.selectedLoaders[kind];
        } else if (isKindLoading) {
          subText = "加载中…";
        } else if (activePrimaryKinds.length > 0) {
          subText = "可叠加";
        }

        const wrap = document.createElement("div");
        wrap.className = "dl-hmcl-tile-wrap";

        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = "dl-hmcl-tile";
        btn.dataset.hmclPick = kind;
        btn.setAttribute("aria-pressed", String(isChecked));
        btn.disabled = isBlocked;
        if (isBlocked) btn.title = conflictReason;
        btn.innerHTML = `
          <img src="${def.icon}" alt="">
          <span class="dl-hmcl-tile-label">${escapeHtml(def.label)}</span>
          <span class="dl-hmcl-tile-sub" title="${escapeAttr(subText)}"><span class="dl-hmcl-tile-sub-inner">${escapeHtml(subText)}</span></span>
        `;
        wrap.append(btn);

        if (isChecked) {
          const clearBtn = document.createElement("button");
          clearBtn.type = "button";
          clearBtn.className = "dl-hmcl-tile-clear";
          clearBtn.dataset.hmclClear = kind;
          clearBtn.setAttribute("aria-label", `取消选择 ${def.label}`);
          clearBtn.title = `取消选择 ${def.label}`;
          clearBtn.innerHTML = `<svg width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.6" aria-hidden="true"><path d="M18 6 6 18M6 6l12 12"/></svg>`;
          wrap.append(clearBtn);
        }

        dlHmclLoaderGrid.append(wrap);
      }

      renderInlineVersionSelectors(ins, activePrimaryKinds);
      requestAnimationFrame(updateTileSubMarquees);
    } else {
      dlCatalogLoadingBar.hidden = true;
      dlHmclLoaderGrid.hidden = true;
      dlNoLoaderNotice.hidden = true;
      dlLoaderSelectRows.hidden = true;

      const tiles = [
        { kind: "forge", label: "Forge", icon: LOADER_CATALOG.forge.icon },
        { kind: "neoforge", label: "NeoForge", icon: LOADER_CATALOG.neoforge.icon },
        { kind: "fabric", label: "Fabric", icon: LOADER_CATALOG.fabric.icon },
      ];
      dlInstallLoaderGrid.replaceChildren();
      for (const tile of tiles) {
        const isSelected = ins.loader === tile.kind;
        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = "dl-loader-tile";
        btn.dataset.loaderChoice = tile.kind;
        btn.setAttribute("aria-pressed", String(isSelected));
        btn.innerHTML = `<img src="${tile.icon}" alt=""><span>${escapeHtml(tile.label)}</span>`;
        dlInstallLoaderGrid.append(btn);
      }

      dlLoaderVerList.replaceChildren();
      if (!ins.loader) {
        dlLoaderVerHint.hidden = false;
        dlLoaderVerHint.textContent = "未选择加载器（将安装纯净原版）";
      } else {
        dlLoaderVerHint.hidden = true;
        const versions = LOADER_CATALOG[ins.loader].versions;
        versions.forEach((ver, idx) => {
          const btn = document.createElement("button");
          btn.type = "button";
          btn.className = "dl-loader-ver-btn";
          btn.dataset.loaderVer = ver;
          btn.setAttribute("aria-current", String(ver === ins.loaderVersion));
          btn.innerHTML = `<span>${escapeHtml(ver)}</span>${idx === 0 ? `<span class="dl-ver-latest-badge">推荐</span>` : ""}`;
          dlLoaderVerList.append(btn);
        });
      }
    }

    renderInstallFooterAndIcon();

    dlIconPickerGrid.replaceChildren();
    const activeEntries = isProposed ? getSelectedLoaderEntries(ins) : [];
    const fallbackLoaderKey = activeEntries.length > 0
      ? `loader:${activeEntries[0].kind}`
      : (ins.loader ? `loader:${ins.loader}` : "grass");
    const activePreset = ins.iconPreset || fallbackLoaderKey;
    for (const preset of ICON_PRESETS) {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "dl-icon-preset-btn";
      btn.dataset.iconKey = preset.key;
      btn.title = preset.name;
      btn.setAttribute("aria-current", String(preset.key === activePreset));
      btn.innerHTML = `<img src="${preset.src}" alt="${escapeAttr(preset.name)}">`;
      dlIconPickerGrid.append(btn);
    }
  }

  function computeAutoInstallName(ins) {
    const entries = getSelectedLoaderEntries(ins);
    if (entries.length === 0) return ins.versionId;
    return `${ins.versionId}-${entries.map((e) => LOADER_CATALOG[e.kind].nameSlug || e.label).join("-")}`;
  }

  function syncAutoInstallName() {
    const ins = state.dlInstall;
    if (!ins.hasCustomName) {
      ins.name = computeAutoInstallName(ins);
      dlInstallNameInput.value = ins.name;
    }
  }

  function openInstallSheet(verId) {
    state.dlInstall = {
      versionId: verId,
      name: verId,
      nameBeforeEdit: verId,
      hasCustomName: false,
      editingName: false,
      loader: null,
      loaderVersion: null,
      selectedLoaders: {},
      pendingKinds: {},
      iconPreset: null,
    };
    dlInstallNameInput.value = verId;
    if (state.designMode === "proposed") {
      ensureSessionCatalog();
    }
    renderInstallDialog();
    dlInstallDialog.showModal();
  }

  for (const btn of $$("[data-dl-kind]")) {
    btn.addEventListener("click", () => {
      state.dlKind = btn.dataset.dlKind;
      for (const b of $$("[data-dl-kind]")) {
        b.setAttribute("aria-pressed", String(b === btn));
      }
      renderDownloadPage();
    });
  }

  for (const btn of $$("[data-dl-cat]")) {
    btn.addEventListener("click", () => {
      state.dlCategory = btn.dataset.dlCat;
      renderDownloadPage();
    });
  }

  dlSearchInput.addEventListener("input", () => {
    state.dlSearch = dlSearchInput.value;
    dlSearchClearBtn.classList.toggle("is-visible", state.dlSearch.length > 0);
    renderDownloadPage();
  });

  dlSearchClearBtn.addEventListener("click", () => {
    state.dlSearch = "";
    dlSearchInput.value = "";
    dlSearchClearBtn.classList.remove("is-visible");
    dlSearchInput.focus();
    renderDownloadPage();
  });

  dlSortPopover.addEventListener("click", (e) => {
    const item = e.target.closest("[data-dl-sort]");
    if (!item) return;
    state.dlSort = item.dataset.dlSort;
    dlSortLabel.textContent = item.textContent;
    for (const b of $$("#dlSortPopover [data-dl-sort]")) {
      b.setAttribute("aria-current", String(b === item));
    }
    closePopover(dlSortPopover);
    renderDownloadPage();
  });

  dlRefreshBtn.addEventListener("click", () => {
    dlRefreshBtn.classList.remove("is-spinning");
    void dlRefreshBtn.offsetWidth;
    dlRefreshBtn.classList.add("is-spinning");
    renderDownloadPage();
    const refreshLabels = {
      game: "已刷新官方版本清单（原型模拟）",
      mod: "已刷新模组列表（原型模拟）",
      pack: "已刷新整合包列表（原型模拟）",
      rp: "已刷新资源包列表（原型模拟）",
      shader: "已刷新光影列表（原型模拟）",
    };
    showToast(refreshLabels[state.dlCategory] || "已刷新列表（原型模拟）");
  });

  let dlScrollTimer = null;
  if (dlVersionScroller) {
    dlVersionScroller.addEventListener("scroll", () => {
      dlVersionScroller.classList.add("is-scrolling");
      clearTimeout(dlScrollTimer);
      dlScrollTimer = setTimeout(() => {
        dlVersionScroller.classList.remove("is-scrolling");
      }, 800);
    }, { passive: true });
  }

  dlVersionList.addEventListener("click", (e) => {
    const row = e.target.closest("[data-ver-id]");
    if (!row) return;
    openInstallSheet(row.dataset.verId);
  });

  dlEditNameBtn.addEventListener("click", () => {
    state.dlInstall.nameBeforeEdit = state.dlInstall.name;
    state.dlInstall.editingName = true;
    dlInstallNameInput.value = state.dlInstall.name;
    renderInstallDialog();
    dlInstallNameInput.focus();
    dlInstallNameInput.select();
  });

  function commitInstallNameEdit(revert = false) {
    if (!state.dlInstall.editingName) return;
    if (revert) {
      state.dlInstall.name = state.dlInstall.nameBeforeEdit;
      dlInstallNameInput.value = state.dlInstall.name;
    } else {
      const trimmed = dlInstallNameInput.value.trim();
      const autoName = computeAutoInstallName(state.dlInstall);
      if (trimmed.length === 0 || trimmed === autoName) {
        state.dlInstall.name = autoName;
        state.dlInstall.hasCustomName = false;
      } else {
        state.dlInstall.name = trimmed;
        state.dlInstall.hasCustomName = true;
      }
      dlInstallNameInput.value = state.dlInstall.name;
    }
    state.dlInstall.editingName = false;
    renderInstallDialog();
  }

  dlInstallNameInput.addEventListener("input", () => {
    state.dlInstall.name = dlInstallNameInput.value;
  });

  dlInstallNameInput.addEventListener("keydown", (e) => {
    if (e.key === "Enter") {
      e.preventDefault();
      commitInstallNameEdit(false);
    } else if (e.key === "Escape") {
      e.preventDefault();
      e.stopPropagation();
      commitInstallNameEdit(true);
    }
  });

  dlInstallNameInput.addEventListener("blur", () => {
    commitInstallNameEdit(false);
  });

  dlInstallDialog.addEventListener("cancel", (e) => {
    if (state.dlInstall.editingName) {
      e.preventDefault();
      commitInstallNameEdit(true);
    }
  });

  function clearCompanionApiIfNeeded(kind) {
    if (kind === "fabric") delete state.dlInstall.selectedLoaders.fabricapi;
    else if (kind === "quilt") delete state.dlInstall.selectedLoaders.qsl;
  }

  dlHmclLoaderGrid.addEventListener("click", (e) => {
    const clearBtn = e.target.closest("[data-hmcl-clear]");
    if (clearBtn) {
      const clearKind = clearBtn.dataset.hmclClear;
      delete state.dlInstall.selectedLoaders[clearKind];
      if (state.dlInstall.pendingKinds) delete state.dlInstall.pendingKinds[clearKind];
      clearCompanionApiIfNeeded(clearKind);
      syncAutoInstallName();
      renderInstallDialog();
      return;
    }

    const vanillaTile = e.target.closest("[data-hmcl-vanilla]");
    if (vanillaTile) {
      if (Object.keys(state.dlInstall.selectedLoaders).length > 0 ||
          Object.keys(state.dlInstall.pendingKinds || {}).length > 0) {
        state.dlInstall.selectedLoaders = {};
        state.dlInstall.pendingKinds = {};
        syncAutoInstallName();
        renderInstallDialog();
      }
      return;
    }

    const pickTile = e.target.closest("[data-hmcl-pick]");
    if (!pickTile || pickTile.disabled) return;
    const kind = pickTile.dataset.hmclPick;
    if (state.dlInstall.selectedLoaders[kind] || state.dlInstall.pendingKinds?.[kind]) {
      delete state.dlInstall.selectedLoaders[kind];
      if (state.dlInstall.pendingKinds) delete state.dlInstall.pendingKinds[kind];
      clearCompanionApiIfNeeded(kind);
    } else if (sessionKindStates[kind] === "ready") {
      const builds = getVersionLoaders(state.dlInstall.versionId)[kind];
      if (Array.isArray(builds) && builds.length > 0) {
        state.dlInstall.selectedLoaders[kind] = builds[0];
      }
    } else {
      if (!state.dlInstall.pendingKinds) state.dlInstall.pendingKinds = {};
      state.dlInstall.pendingKinds[kind] = true;
    }
    syncAutoInstallName();
    renderInstallDialog();
  });

  dlResetVanillaBtn.addEventListener("click", () => {
    state.dlInstall.selectedLoaders = {};
    state.dlInstall.pendingKinds = {};
    syncAutoInstallName();
    renderInstallDialog();
  });

  dlLoaderSelectRows.addEventListener("change", (e) => {
    const sel = e.target.closest("select[data-inline-kind]");
    if (!sel) return;
    const kind = sel.dataset.inlineKind;
    const isOptional = sel.dataset.optionalApi === "true";
    if (isOptional && !sel.value) {
      delete state.dlInstall.selectedLoaders[kind];
    } else if (sel.value) {
      state.dlInstall.selectedLoaders[kind] = sel.value;
    }
    syncAutoInstallName();
    renderInstallDialog();
  });

  dlInstallLoaderGrid.addEventListener("click", (e) => {
    const tile = e.target.closest("[data-loader-choice]");
    if (!tile) return;
    const kind = tile.dataset.loaderChoice;
    if (kind === "vanilla" || (state.designMode === "current" && state.dlInstall.loader === kind)) {
      state.dlInstall.loader = null;
      state.dlInstall.loaderVersion = null;
    } else {
      state.dlInstall.loader = kind;
      state.dlInstall.loaderVersion = LOADER_CATALOG[kind].versions[0];
    }
    renderInstallDialog();
  });

  dlLoaderVerList.addEventListener("click", (e) => {
    const btn = e.target.closest("[data-loader-ver]");
    if (!btn) return;
    state.dlInstall.loaderVersion = btn.dataset.loaderVer;
    renderInstallDialog();
  });

  dlIconPickerGrid.addEventListener("click", (e) => {
    const btn = e.target.closest("[data-icon-key]");
    if (!btn) return;
    state.dlInstall.iconPreset = btn.dataset.iconKey;
    closePopover(dlIconPickerPopover);
    renderInstallDialog();
  });

  $("#dlConfirmInstallBtn").addEventListener("click", () => {
    const ins = state.dlInstall;
    const finalName = ins.name.trim() || ins.versionId;
    let loaderDesc = "原版";
    if (state.designMode === "proposed") {
      const entries = getSelectedLoaderEntries(ins);
      if (entries.length > 0) {
        loaderDesc = entries.map((e) => `${e.label} ${e.version}`).join(" + ");
      }
    } else if (ins.loader) {
      loaderDesc = `${LOADER_CATALOG[ins.loader].label} ${ins.loaderVersion}`;
    }
    state.dlTasks.unshift({
      id: `t-${Date.now()}`,
      name: `安装 ${finalName} (${loaderDesc})`,
      status: "正在下载核心文件",
      percent: 12,
      detail: `Minecraft ${ins.versionId} · 准备依赖中`,
      state: "running",
    });
    renderDownloadTasks();
    dlInstallDialog.close();
    showToast(`已加入下载队列：${finalName}（${loaderDesc}）`);
  });

  dlInstallDialog.addEventListener("close", () => {
    closePopover(dlIconPickerPopover);
    dlInstallDialog.returnValue = "";
  });

  $("#dlClearTasksBtn").addEventListener("click", () => {
    state.dlTasks = state.dlTasks.filter((t) => t.state !== "done");
    renderDownloadTasks();
  });

  dlTaskList.addEventListener("click", (e) => {
    const btn = e.target.closest("[data-task-op]");
    if (!btn) return;
    const { taskOp, taskId } = btn.dataset;
    const idx = state.dlTasks.findIndex((t) => t.id === taskId);
    if (idx < 0) return;
    if (taskOp === "pause") {
      state.dlTasks[idx].state = "paused";
      state.dlTasks[idx].status = "已暂停";
    } else if (taskOp === "resume") {
      state.dlTasks[idx].state = "running";
      state.dlTasks[idx].status = "下载资源文件中";
    } else if (taskOp === "cancel") {
      state.dlTasks.splice(idx, 1);
    }
    renderDownloadTasks();
  });

  wireAnchoredPopover(dlSortBtn, dlSortPopover, true);
  wireAnchoredPopover(dlTaskFabBtn, dlTaskPopover, true, true);
  wireAnchoredPopover(dlInstallIconBtn, dlIconPickerPopover, false);

  // =========================================================
  // 下载页：其余 4 个分类（模组 / 整合包 / 资源包 / 光影）
  // =========================================================
  const dlImportPackHeaderBtn = $("#dlImportPackHeaderBtn");
  const dlResView = $("#dlResView");
  const dlResFilterCard = $("#dlResFilterCard");
  const dlResRailResetBtn = $("#dlResRailResetBtn");
  const dlResSearchBtn = $("#dlResSearchBtn");
  const dlResSearchInput = $("#dlResSearchInput");
  const dlResSearchClearBtn = $("#dlResSearchClearBtn");
  const dlResFilterBtns = [$("#dlResFilter1Btn"), $("#dlResFilter2Btn"), $("#dlResFilter3Btn")];
  const dlResFilterPrefixes = [$("#dlResFilter1Prefix"), $("#dlResFilter2Prefix"), $("#dlResFilter3Prefix")];
  const dlResFilterLabels = [$("#dlResFilter1Label"), $("#dlResFilter2Label"), $("#dlResFilter3Label")];
  const dlResFilterPopover = $("#dlResFilterPopover");
  const dlResSortBtn = $("#dlResSortBtn");
  const dlResSortLabel = $("#dlResSortLabel");
  const dlResSortPopover = $("#dlResSortPopover");
  const dlResListCard = $("#dlResListCard");
  const dlResScroller = $("#dlResScroller");
  const dlResList = $("#dlResList");
  const dlResPagination = $("#dlResPagination");
  const dlResEmptyBox = $("#dlResEmptyBox");
  const dlResEmptyText = $("#dlResEmptyText");
  const dlResResetFiltersBtn = $("#dlResResetFiltersBtn");
  const dlResDialog = $("#dlResDialog");
  const dlResDialogIcon = $("#dlResDialogIcon");
  const dlResDialogTitle = $("#dlResDialogTitle");
  const dlResDialogMeta = $("#dlResDialogMeta");
  const dlResDialogDesc = $("#dlResDialogDesc");
  const dlResDialogTags = $("#dlResDialogTags");
  const dlResTargetSection = $("#dlResTargetSection");
  const dlResCompatBadge = $("#dlResCompatBadge");
  const dlResTargetRow = $("#dlResTargetRow");
  const dlResPackNameSection = $("#dlResPackNameSection");
  const dlResPackNameInput = $("#dlResPackNameInput");
  const dlResVerList = $("#dlResVerList");
  const dlResOpenSourceBtn = $("#dlResOpenSourceBtn");
  const dlResConfirmInstallBtn = $("#dlResConfirmInstallBtn");

  const RES_CATEGORY_META = {
    mod: {
      name: "模组",
      placeholder: "搜索模组",
      filters: [
        { key: "f0", prefix: "来源:", options: ["全部", "Modrinth", "CurseForge"] },
        { key: "f1", prefix: "版本:", options: ["全部", "1.21.5", "1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"] },
        { key: "f2", prefix: "类型:", options: ["全部", "优化", "前置库", "实用", "装饰", "冒险", "科技", "食物"] },
      ],
    },
    pack: {
      name: "整合包",
      placeholder: "搜索整合包",
      filters: [
        { key: "f0", prefix: "来源:", options: ["全部", "Modrinth", "CurseForge"] },
        { key: "f1", prefix: "版本:", options: ["全部", "1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.2", "1.16.5", "1.12.2"] },
        { key: "f2", prefix: "类型:", options: ["全部", "优化", "冒险", "科技", "魔法", "轻量", "生存"] },
      ],
    },
    rp: {
      name: "资源包",
      placeholder: "搜索资源包",
      filters: [
        { key: "f0", prefix: "来源:", options: ["全部", "Modrinth", "CurseForge"] },
        { key: "f1", prefix: "版本:", options: ["全部", "1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"] },
        { key: "f2", prefix: "类型:", options: ["全部", "原版风格", "写实", "简约", "界面", "实体", "方框", "汉化"] },
      ],
    },
    shader: {
      name: "光影",
      placeholder: "搜索光影",
      filters: [
        { key: "f0", prefix: "来源:", options: ["全部", "Modrinth", "CurseForge"] },
        { key: "f1", prefix: "版本:", options: ["全部", "1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.2", "1.18.2"] },
        { key: "f2", prefix: "类型:", options: ["全部", "原版风格", "奇幻", "半写实", "卡通"] },
      ],
    },
  };

  const RES_SORT_LABELS = {
    downloads: "下载量",
    follows: "收藏数",
    modified: "最近更新",
    name: "名称",
  };

  const RES_PAGE_SIZES = {
    mod: 6,
    pack: 6,
    rp: 8,
    shader: 4,
  };

  const DOWNLOAD_RESOURCES = {
    mod: [
      { id: "P7dR8mSH", title: "Fabric API", author: "modmuss50", sources: ["Modrinth", "CurseForge"], desc: "Fabric 生态核心前置库，为大多数 Fabric 模组提供通用挂钩与兼容接口。", dl: 297449262, follows: 38328, modified: "2026-12-07", icon: "https://cdn.modrinth.com/data/P7dR8mSH/icon.png", loaders: ["Fabric"], cats: ["前置库"], versions: ["1.21.5", "1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "客户端 / 服务端", builds: [{ ver: "0.119.2+1.21.4", mc: "1.21.4", loader: "Fabric", date: "2026-12-07" }, { ver: "0.116.1+1.21.1", mc: "1.21.1", loader: "Fabric", date: "2026-11-18" }, { ver: "0.92.5+1.20.1", mc: "1.20.1", loader: "Fabric", date: "2026-09-02" }] },
      { id: "AANobbMI", title: "Sodium", author: "jellysquid3", sources: ["Modrinth", "CurseForge"], desc: "高性能渲染引擎替代方案，大幅提升帧率并修复原版渲染卡顿问题。", dl: 261367075, follows: 43396, modified: "2026-12-08", icon: "https://cdn.modrinth.com/data/AANobbMI/295862f4724dc3f78df3447ad6072b2dcd3ef0c9_96.webp", loaders: ["Fabric", "NeoForge", "Quilt"], cats: ["优化"], versions: ["1.21.5", "1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "仅客户端", builds: [{ ver: "0.6.5+mc1.21.4", mc: "1.21.4", loader: "Fabric", date: "2026-12-08" }, { ver: "0.6.5+mc1.21.4-nf", mc: "1.21.4", loader: "NeoForge", date: "2026-12-08" }, { ver: "0.6.3+mc1.21.1", mc: "1.21.1", loader: "Fabric", date: "2026-11-04" }, { ver: "0.5.11+mc1.20.1", mc: "1.20.1", loader: "Fabric", date: "2025-10-12" }] },
      { id: "YL57xq9U", title: "Iris Shaders", author: "coderbot", sources: ["Modrinth", "CurseForge"], desc: "现代光影加载器，完美兼容 Sodium 并支持 OptiFine 格式光影包。", dl: 200547852, follows: 31191, modified: "2026-12-05", icon: "https://cdn.modrinth.com/data/YL57xq9U/18d0e7f076d3d6ed5bedd472b853909aac5da202_96.webp", loaders: ["Fabric", "NeoForge", "Quilt"], cats: ["优化", "装饰"], versions: ["1.21.5", "1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "仅客户端", builds: [{ ver: "1.8.8+mc1.21.4", mc: "1.21.4", loader: "Fabric", date: "2026-12-05" }, { ver: "1.8.6+mc1.21.1", mc: "1.21.1", loader: "NeoForge", date: "2026-11-11" }, { ver: "1.7.5+mc1.20.1", mc: "1.20.1", loader: "Fabric", date: "2025-09-20" }] },
      { id: "NNAgCjsB", title: "Entity Culling", author: "tr7zw", sources: ["Modrinth", "CurseForge"], desc: "通过异步射线追踪跳过视野外被遮挡的实体与方块实体，减轻 CPU 负担。", dl: 196709439, follows: 18534, modified: "2026-11-22", icon: "https://cdn.modrinth.com/data/NNAgCjsB/7873452d6cede4daed12da3d7d8c193ab88b4fd6_96.webp", loaders: ["Fabric", "NeoForge", "Forge", "Quilt"], cats: ["优化"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "仅客户端", builds: [{ ver: "1.7.3-mc1.21.4", mc: "1.21.4", loader: "Fabric", date: "2026-11-22" }, { ver: "1.7.2-mc1.21.1", mc: "1.21.1", loader: "NeoForge", date: "2026-10-15" }, { ver: "1.6.7-mc1.20.1", mc: "1.20.1", loader: "Forge", date: "2025-08-30" }] },
      { id: "9s6osm5g", title: "Cloth Config API", author: "shedaniel", sources: ["Modrinth", "CurseForge"], desc: "通用模组配置界面库，为众多模组提供统一的配置面板与数据序列化。", dl: 192279461, follows: 17314, modified: "2026-11-25", icon: "https://cdn.modrinth.com/data/9s6osm5g/ed8a2316cbb6f4fc5f510e8e13a59a85cbbbff4d_96.webp", loaders: ["Fabric", "NeoForge", "Forge"], cats: ["前置库"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "客户端 / 服务端", builds: [{ ver: "17.0.144+fabric", mc: "1.21.4", loader: "Fabric", date: "2026-11-25" }, { ver: "15.0.140+neoforge", mc: "1.21.1", loader: "NeoForge", date: "2026-10-08" }] },
      { id: "uXXizFIs", title: "FerriteCore", author: "malte0811", sources: ["Modrinth", "CurseForge"], desc: "显著降低方块状态与模型缓存的内存占用，大型整合包必备优化。", dl: 173339713, follows: 17215, modified: "2026-03-24", icon: "https://cdn.modrinth.com/data/uXXizFIs/222a126f26f8f9ae1eb339f3b767677f18bff31f_96.webp", loaders: ["Fabric", "NeoForge", "Forge", "Quilt"], cats: ["优化", "实用"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "客户端 / 服务端", builds: [{ ver: "7.1.1-fabric", mc: "1.21.4", loader: "Fabric", date: "2026-03-24" }, { ver: "7.0.2-neoforge", mc: "1.21.1", loader: "NeoForge", date: "2025-12-10" }] },
      { id: "mOgUt4GM", title: "Mod Menu", author: "Prospector", sources: ["Modrinth"], desc: "在游戏主菜单中添加模组列表入口，方便查看已装模组与打开设置。", dl: 166900314, follows: 28555, modified: "2026-12-06", icon: "https://cdn.modrinth.com/data/mOgUt4GM/5a20ed1450a0e1e79a1fe04e61bb4e5878bf1d20.png", loaders: ["Fabric", "Quilt"], cats: ["实用"], versions: ["1.21.5", "1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1"], env: "仅客户端", builds: [{ ver: "13.0.3", mc: "1.21.4", loader: "Fabric", date: "2026-12-06" }, { ver: "11.0.3", mc: "1.21.1", loader: "Fabric", date: "2026-06-14" }] },
      { id: "gvQqBUqZ", title: "Lithium", author: "jellysquid3", sources: ["Modrinth"], desc: "不改变原版机制的服务端与物理逻辑优化模组，提升 TPS 与区块加载速度。", dl: 149406285, follows: 24616, modified: "2026-12-06", icon: "https://cdn.modrinth.com/data/gvQqBUqZ/bcc8686c13af0143adf4285d741256af824f70b7_96.webp", loaders: ["Fabric", "NeoForge", "Quilt"], cats: ["优化"], versions: ["1.21.5", "1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "客户端 / 服务端", builds: [{ ver: "mc1.21.4-0.14.8", mc: "1.21.4", loader: "Fabric", date: "2026-12-06" }, { ver: "mc1.21.1-0.14.6", mc: "1.21.1", loader: "NeoForge", date: "2026-10-19" }] },
      { id: "1bokaNcj", title: "Xaero's Minimap", author: "thexaero", sources: ["Modrinth", "CurseForge"], desc: "清爽的实时小地图，支持实体雷达、路径点与地形高度显示。", dl: 123713003, follows: 19750, modified: "2026-10-25", icon: "https://cdn.modrinth.com/data/1bokaNcj/354080f65407e49f486fcf9c4580e82c45ae63b8_96.webp", loaders: ["Fabric", "NeoForge", "Forge", "Quilt"], cats: ["冒险", "实用"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "客户端（服务端可选）", builds: [{ ver: "25.1.0_Fabric_1.21.4", mc: "1.21.4", loader: "Fabric", date: "2026-10-25" }, { ver: "25.1.0_NeoForge_1.21.1", mc: "1.21.1", loader: "NeoForge", date: "2026-10-25" }] },
      { id: "EsAfCjCV", title: "AppleSkin", author: "squeek502", sources: ["Modrinth", "CurseForge"], desc: "在饥饿条上直观显示饱和度、消耗预览以及手持食物的回复量。", dl: 102254138, follows: 19059, modified: "2026-09-17", icon: "https://cdn.modrinth.com/data/EsAfCjCV/icon.png", loaders: ["Fabric", "NeoForge", "Forge", "Quilt"], cats: ["食物", "实用"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "客户端 / 服务端", builds: [{ ver: "3.0.6+mc1.21.4", mc: "1.21.4", loader: "Fabric", date: "2026-09-17" }, { ver: "3.0.5+mc1.21.1", mc: "1.21.1", loader: "NeoForge", date: "2026-07-02" }] },
      { id: "OhduvhIc", title: "VeinMiner", author: "Miraculixx", sources: ["Modrinth"], desc: "按住快捷键一次性连锁开采整条矿脉或伐倒整棵树木，省去重复操作。", dl: 111285306, follows: 7279, modified: "2026-12-01", icon: "https://cdn.modrinth.com/data/OhduvhIc/5ea1f538e66ee4d4e5e571ad952cba0e06e0bd5c.png", loaders: ["Fabric", "NeoForge", "Forge", "Quilt"], cats: ["科技", "实用"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1"], env: "服务端 / 客户端", builds: [{ ver: "2.3.1+1.21.4", mc: "1.21.4", loader: "Fabric", date: "2026-12-01" }, { ver: "2.2.8+1.21.1", mc: "1.21.1", loader: "NeoForge", date: "2026-08-29" }] },
      { id: "MPCX6s5C", title: "Not Enough Animations", author: "tr7zw", sources: ["Modrinth", "CurseForge"], desc: "把第一人称吃东西、挥图、划船等动作同步到第三人称视角。", dl: 97198556, follows: 9407, modified: "2026-11-01", icon: "https://cdn.modrinth.com/data/MPCX6s5C/b97fd5f7a893165052408b747286d6eb38d57abb_96.webp", loaders: ["Fabric", "NeoForge", "Forge"], cats: ["装饰", "冒险"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "仅客户端", builds: [{ ver: "1.9.2-mc1.21.4", mc: "1.21.4", loader: "Fabric", date: "2026-11-01" }, { ver: "1.9.0-mc1.20.1", mc: "1.20.1", loader: "Forge", date: "2026-09-14" }] },
    ],
    pack: [
      { id: "1KVo5zza", title: "Fabulously Optimized", author: "robotkoer", sources: ["Modrinth", "CurseForge"], desc: "性能优先的轻量优化整合，开箱即用光影、缩放与动态光源。", dl: 38240120, follows: 14920, modified: "2026-12-08", icon: "https://cdn.modrinth.com/data/1KVo5zza/icon.png", cover: "linear-gradient(135deg, #2fb35a 0%, #2b6f63 100%)", loaders: ["Fabric"], cats: ["优化", "轻量"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.2"], env: "新实例安装", builds: [{ ver: "6.4.0", mc: "1.21.4", loader: "Fabric", date: "2026-12-08" }, { ver: "6.1.2", mc: "1.21.1", loader: "Fabric", date: "2026-10-02" }, { ver: "5.11.4", mc: "1.20.1", loader: "Fabric", date: "2025-11-18" }] },
      { id: "atm10", title: "All the Mods 10", author: "ATMTeam", sources: ["CurseForge"], desc: "大型综合整合包，汇集数百个科技、魔法与探索模组及完整进度。", dl: 24890500, follows: 11240, modified: "2026-12-04", icon: "./assets/block_diamond.png", cover: "linear-gradient(135deg, #8b46d6 0%, #7d2f5d 100%)", loaders: ["NeoForge"], cats: ["科技", "魔法", "冒险"], versions: ["1.21.1"], env: "新实例安装", builds: [{ ver: "2.38", mc: "1.21.1", loader: "NeoForge", date: "2026-12-04" }, { ver: "2.32", mc: "1.21.1", loader: "NeoForge", date: "2026-11-01" }] },
      { id: "better-mc-fab", title: "Better MC [FABRIC]", author: "LunaPixelStudios", sources: ["Modrinth", "CurseForge"], desc: "在原版基础上平衡扩展的探索整合包，新增群系、Boss 与地牢。", dl: 19450300, follows: 9830, modified: "2026-11-28", icon: "./assets/block_emerald.png", cover: "linear-gradient(135deg, #6b389d 0%, #4d2859 100%)", loaders: ["Fabric"], cats: ["冒险", "生存"], versions: ["1.21.1", "1.20.4", "1.20.1", "1.19.2"], env: "新实例安装", builds: [{ ver: "BMC4 v34", mc: "1.21.1", loader: "Fabric", date: "2026-11-28" }, { ver: "BMC2 v29.5", mc: "1.20.1", loader: "Fabric", date: "2026-08-19" }] },
      { id: "prominence2", title: "Prominence II: Hasturian Era", author: "LunaPixelStudios", sources: ["Modrinth", "CurseForge"], desc: "以 RPG 为核心的冒险整合，含职业天赋树、武器技能与大型副本。", dl: 16210400, follows: 7650, modified: "2026-12-01", icon: "./assets/block_redstone.png", cover: "linear-gradient(135deg, #c25b2d 0%, #7d6721 100%)", loaders: ["Fabric"], cats: ["冒险", "魔法"], versions: ["1.20.1"], env: "新实例安装", builds: [{ ver: "v3.1.8", mc: "1.20.1", loader: "Fabric", date: "2026-12-01" }, { ver: "v3.1.2", mc: "1.20.1", loader: "Fabric", date: "2026-10-11" }] },
      { id: "cobblemon-pack", title: "Cobblemon Official Modpack", author: "Cobblemon", sources: ["Modrinth"], desc: "官方宝可梦主题轻量化整合包，预装性能优化、小地图与界面增强。", dl: 14730200, follows: 6910, modified: "2026-11-19", icon: "./assets/block_crafting.png", cover: "linear-gradient(135deg, #2b83a8 0%, #3b4f91 100%)", loaders: ["Fabric", "NeoForge"], cats: ["冒险", "轻量"], versions: ["1.21.1", "1.20.1"], env: "新实例安装", builds: [{ ver: "1.6.1-fabric", mc: "1.21.1", loader: "Fabric", date: "2026-11-19" }, { ver: "1.6.1-neoforge", mc: "1.21.1", loader: "NeoForge", date: "2026-11-19" }] },
      { id: "create-ab", title: "Create: Above and Beyond", author: "simibubi", sources: ["CurseForge"], desc: "围绕机械动力展开的科技冒险，附带完整任务线与工业流水线。", dl: 12840000, follows: 8420, modified: "2025-10-14", icon: "./assets/block_anvil.png", cover: "linear-gradient(135deg, #95c033 0%, #3f7c27 100%)", loaders: ["Forge"], cats: ["科技", "生存"], versions: ["1.16.5"], env: "新实例安装", builds: [{ ver: "1.3.1", mc: "1.16.5", loader: "Forge", date: "2025-10-14" }, { ver: "1.3.0", mc: "1.16.5", loader: "Forge", date: "2024-09-21" }] },
      { id: "rlcraft", title: "RLCraft", author: "Shivaxi", sources: ["CurseForge"], desc: "高难度硬核生存整合包，新增龙、瘟疫、季节与极端环境挑战。", dl: 24100800, follows: 10540, modified: "2024-11-12", icon: "./assets/block_tnt.png", cover: "linear-gradient(135deg, #b6472c 0%, #6d5521 100%)", loaders: ["Forge"], cats: ["生存", "冒险"], versions: ["1.12.2"], env: "新实例安装", builds: [{ ver: "v2.9.3", mc: "1.12.2", loader: "Forge", date: "2024-11-12" }] },
      { id: "remarkably-opt", title: "Remarkably Optimized", author: "Qwerty", sources: ["Modrinth"], desc: "专注于极致低配流畅运行与内存控制的精简优化整合包。", dl: 9120800, follows: 4210, modified: "2026-11-26", icon: "./assets/block_glowstone.png", cover: "linear-gradient(135deg, #32946d 0%, #2a5f72 100%)", loaders: ["Fabric", "Quilt"], cats: ["优化", "轻量"], versions: ["1.21.4", "1.21.1", "1.20.4"], env: "新实例安装", builds: [{ ver: "1.12.0", mc: "1.21.4", loader: "Fabric", date: "2026-11-26" }, { ver: "1.11.3", mc: "1.21.1", loader: "Quilt", date: "2026-09-28" }] },
      { id: "skyblock-enh", title: "All in One: Skyblock", author: "ModpackLab", sources: ["CurseForge"], desc: "节奏紧凑的现代空岛生存整合，从一棵树逐步解锁自动化工厂。", dl: 6480500, follows: 3180, modified: "2026-10-09", icon: "./assets/block_cobble.png", cover: "linear-gradient(135deg, #4f6ba8 0%, #2c4a59 100%)", loaders: ["NeoForge", "Forge"], cats: ["生存", "科技"], versions: ["1.21.1", "1.20.1"], env: "新实例安装", builds: [{ ver: "2.1.4", mc: "1.21.1", loader: "NeoForge", date: "2026-10-09" }, { ver: "1.8.2", mc: "1.20.1", loader: "Forge", date: "2026-05-15" }] },
      { id: "additive", title: "Additive", author: "intergrav", sources: ["Modrinth"], desc: "紧跟官方版本更新的纯优化整合，兼容全部主流 Fabric 生态。", dl: 5830200, follows: 2940, modified: "2026-12-06", icon: "./assets/block_grass.png", cover: "linear-gradient(135deg, #4da343 0%, #295d38 100%)", loaders: ["Fabric", "Quilt"], cats: ["优化", "轻量"], versions: ["1.21.4", "1.21.1", "1.20.4"], env: "新实例安装", builds: [{ ver: "1.27.3", mc: "1.21.4", loader: "Fabric", date: "2026-12-06" }] },
      { id: "dawncraft", title: "DawnCraft - Echoes of Legends", author: "bstylia14", sources: ["CurseForge"], desc: "魂系战斗与开放世界任务整合，包含数十位首领与自定义动作。", dl: 8940100, follows: 5620, modified: "2025-12-18", icon: "./assets/block_bookshelf.png", cover: "linear-gradient(135deg, #913f59 0%, #4b3158 100%)", loaders: ["Forge"], cats: ["冒险", "魔法"], versions: ["1.19.2"], env: "新实例安装", builds: [{ ver: "2.0.13", mc: "1.19.2", loader: "Forge", date: "2025-12-18" }] },
      { id: "vault-hunters", title: "Vault Hunters 3rd Edition", author: "Iskall85", sources: ["CurseForge"], desc: "刷宝地牢与技能流派结合的长期生存整合，支持单人与联机。", dl: 7350400, follows: 4890, modified: "2026-06-02", icon: "./assets/block_diamond.png", cover: "linear-gradient(135deg, #c28e2d 0%, #6d3a3a 100%)", loaders: ["Forge"], cats: ["冒险", "科技"], versions: ["1.20.1", "1.19.2"], env: "新实例安装", builds: [{ ver: "3.16.2", mc: "1.20.1", loader: "Forge", date: "2026-06-02" }] },
    ],
    rp: [
      { id: "50dA9Sha", title: "Fresh Animations", author: "FreshLX", sources: ["Modrinth", "CurseForge"], desc: "让生物拥有宣传片般生动流畅的动态表情与动作，需配合 EMF/ETF 使用。", dl: 53864866, follows: 15123, modified: "2026-11-01", icon: "https://cdn.modrinth.com/data/50dA9Sha/3132c10e9e3c73fde9799720fd3da5561071708c_96.webp", cover: "linear-gradient(135deg, #2fb36c 0%, #245764 100%)", res: "16x", cats: ["实体", "原版风格"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "资源包", builds: [{ ver: "1.9.3", mc: "1.21.4", loader: "原版", date: "2026-11-01" }, { ver: "1.9.2", mc: "1.21.1", loader: "原版", date: "2026-07-19" }] },
      { id: "yfDziwn1", title: "Translations for Sodium", author: "robotkoer", sources: ["Modrinth"], desc: "Sodium 设置界面及扩展选项的社区多语言汉化与翻译补全包。", dl: 24094334, follows: 1720, modified: "2026-12-05", icon: "https://cdn.modrinth.com/data/yfDziwn1/907581019df45903df237952ce8d10ac37134cb5_96.webp", cover: "linear-gradient(135deg, #3278b8 0%, #2a3e72 100%)", res: "16x", cats: ["汉化", "界面"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "v4.9.1", mc: "1.21.4", loader: "原版", date: "2026-12-05" }] },
      { id: "uvpymuxq", title: "Better Leaves", author: "Motschen", sources: ["Modrinth", "CurseForge"], desc: "让树叶变得蓬松自然且保持高模组兼容性，对帧率影响极小。", dl: 22353464, follows: 5716, modified: "2026-09-14", icon: "https://cdn.modrinth.com/data/uvpymuxq/fe1a61998ae57dc6ad1a4bb028334c3c3925d22f_96.webp", cover: "linear-gradient(135deg, #4f9e44 0%, #2d6235 100%)", res: "16x", cats: ["方框", "原版风格"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1", "1.19.2"], env: "资源包", builds: [{ ver: "9.2", mc: "1.21.4", loader: "原版", date: "2026-09-14" }] },
      { id: "RRxvWKNC", title: "Low On Fire", author: "Haikis", sources: ["Modrinth", "CurseForge"], desc: "降低第一人称着火时的火焰高度，避免遮挡视线，原版友好。", dl: 18390257, follows: 4016, modified: "2026-06-19", icon: "https://cdn.modrinth.com/data/RRxvWKNC/06a7e7691a6da41798c255108a8563d7ffea171d.png", cover: "linear-gradient(135deg, #bf5831 0%, #7d362d 100%)", res: "16x", cats: ["原版风格", "简约"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "1.21.4", mc: "1.21.4", loader: "原版", date: "2026-06-19" }] },
      { id: "faithful-32x", title: "Faithful 32x", author: "Faithful Team", sources: ["Modrinth", "CurseForge"], desc: "经典双倍分辨率高清原版材质，细节翻倍同时保留熟悉画风。", dl: 14120000, follows: 8930, modified: "2026-11-18", icon: "./assets/block_grass.png", cover: "linear-gradient(135deg, #b85d2d 0%, #6f6c27 100%)", res: "32x", cats: ["原版风格", "写实"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "1.21.4-R2", mc: "1.21.4", loader: "原版", date: "2026-11-18" }] },
      { id: "2YyNMled", title: "Dramatic Skys", author: "thebaum64", sources: ["Modrinth", "CurseForge"], desc: "为昼夜与天气替换高清云层与真实感星空贴图，氛围提升明显。", dl: 11805823, follows: 3888, modified: "2026-09-18", icon: "https://cdn.modrinth.com/data/2YyNMled/75af81c8e31ad9b2848bff6fc40c9d7232f3c3b0_96.webp", cover: "linear-gradient(135deg, #326b9a 0%, #4b387d 100%)", res: "128x+", cats: ["写实", "方框"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "1.5.3.34", mc: "1.21.4", loader: "原版", date: "2026-09-18" }] },
      { id: "oL18adaQ", title: "New Glowing Ores", author: "GridExpert", sources: ["CurseForge"], desc: "给所有矿石添加发光描边，在昏暗洞穴中一眼即可分辨。", dl: 9060767, follows: 4046, modified: "2024-10-23", icon: "https://cdn.modrinth.com/data/oL18adaQ/2bb2608c4f8c4801cbbdd3c60673b3c2228c5027.png", cover: "linear-gradient(135deg, #563e9e 0%, #2d4c85 100%)", res: "32x", cats: ["方框", "原版风格"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "1.21.1-v2", mc: "1.21.1", loader: "原版", date: "2024-10-23" }] },
      { id: "6SLU7tS5", title: "Default Dark Mode", author: "nebulr", sources: ["Modrinth", "CurseForge"], desc: "干净护眼的深色风格原版 UI 界面贴图，兼容主流模组界面。", dl: 8650134, follows: 4227, modified: "2026-09-19", icon: "https://cdn.modrinth.com/data/6SLU7tS5/f90001e4ebed860e7ae913f34c85d745f516a89b.png", cover: "linear-gradient(135deg, #3e455c 0%, #232837 100%)", res: "16x", cats: ["界面", "简约"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "1.21.4-v1", mc: "1.21.4", loader: "原版", date: "2026-09-19" }] },
      { id: "rox3U8B6", title: "Bare Bones", author: "RobotPants", sources: ["Modrinth", "CurseForge"], desc: "还原官方宣传片质感，极简色块搭配明快线条。", dl: 8197621, follows: 3443, modified: "2025-12-20", icon: "https://cdn.modrinth.com/data/rox3U8B6/b502bd8b2a6048f635230da8e8a66eeb4383874b_96.webp", cover: "linear-gradient(135deg, #a8377c 0%, #5c2e6b 100%)", res: "16x", cats: ["简约", "方框"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "1.10.2", mc: "1.21.4", loader: "原版", date: "2025-12-20" }] },
      { id: "r4GILswZ", title: "Faithful 64x", author: "Faithful Team", sources: ["Modrinth", "CurseForge"], desc: "保持原版韵味的四倍高清分辨率材质包，细节更加细腻锐利。", dl: 7900740, follows: 2300, modified: "2026-09-15", icon: "https://cdn.modrinth.com/data/r4GILswZ/9ff7d3c66d6a263c158c2ef034b0361fdfbf354b.png", cover: "linear-gradient(135deg, #b8662d 0%, #8b5b2a 100%)", res: "64x", cats: ["原版风格", "写实"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "1.21.4-R1", mc: "1.21.4", loader: "原版", date: "2026-09-15" }] },
      { id: "sphax-bd", title: "Sphax PureBDcraft", author: "Sphax", sources: ["CurseForge"], desc: "极具辨识度的漫画五边形风格高清材质，支持大量热门模组。", dl: 3920500, follows: 2980, modified: "2026-04-08", icon: "./assets/block_glowstone.png", cover: "linear-gradient(135deg, #a64a28 0%, #7d7425 100%)", res: "64x", cats: ["写实", "方框"], versions: ["1.21.1", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "BD128-1.21", mc: "1.21.1", loader: "原版", date: "2026-04-08" }] },
      { id: "john-smith", title: "John Smith Legacy", author: "JohnSmith", sources: ["CurseForge"], desc: "沉稳复古的中世纪奇幻写实材质包，适合城堡与村庄建筑。", dl: 2710400, follows: 2150, modified: "2026-07-12", icon: "./assets/block_cobble.png", cover: "linear-gradient(135deg, #5d329e 0%, #44276e 100%)", res: "32x", cats: ["写实", "原版风格"], versions: ["1.21.1", "1.20.4", "1.20.1", "1.19.2"], env: "资源包", builds: [{ ver: "v1.21.1", mc: "1.21.1", loader: "原版", date: "2026-07-12" }] },
      { id: "mizunos-16", title: "Mizunos 16 Craft", author: "Mizuno", sources: ["CurseForge"], desc: "温柔治愈的日系手绘建筑材质包，内饰细节丰富耐看。", dl: 2140900, follows: 3420, modified: "2026-08-22", icon: "./assets/block_bookshelf.png", cover: "linear-gradient(135deg, #a84d32 0%, #6d552b 100%)", res: "16x", cats: ["原版风格", "方框"], versions: ["1.21.1", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "1.21.1_r1", mc: "1.21.1", loader: "原版", date: "2026-08-22" }] },
      { id: "stay-true", title: "Stay True", author: "Stay True", sources: ["CurseForge"], desc: "在完全忠于原版的基础上丰富植被变化、方块随机纹理与色彩。", dl: 1930600, follows: 4610, modified: "2026-05-14", icon: "./assets/block_emerald.png", cover: "linear-gradient(135deg, #27809e 0%, #264878 100%)", res: "16x", cats: ["原版风格", "方框"], versions: ["1.20.4", "1.20.1", "1.19.2"], env: "资源包", builds: [{ ver: "1.20.4-v1", mc: "1.20.4", loader: "原版", date: "2026-05-14" }] },
      { id: "vanilla-tweaks", title: "Vanilla Tweaks", author: "VT Team", sources: ["Modrinth"], desc: "按需定制的小巧实用原版改良合集，涵盖界面、音效与方块细节。", dl: 1620300, follows: 3110, modified: "2026-11-30", icon: "./assets/block_crafting.png", cover: "linear-gradient(135deg, #64399d 0%, #4b3175 100%)", res: "16x", cats: ["简约", "界面"], versions: ["1.21.4", "1.21.1", "1.20.6", "1.20.4", "1.20.1"], env: "资源包", builds: [{ ver: "1.21.4-pack", mc: "1.21.4", loader: "原版", date: "2026-11-30" }] },
      { id: "mandala-gui", title: "Mandala's GUI Dark", author: "cesarzorak", sources: ["Modrinth", "CurseForge"], desc: "精致复古暗金纹样深色界面材质，赋予背包与菜单更强仪式感。", dl: 1290400, follows: 1840, modified: "2026-10-03", icon: "./assets/block_anvil.png", cover: "linear-gradient(135deg, #5d4558 0%, #2e293d 100%)", res: "16x", cats: ["界面", "简约"], versions: ["1.21.4", "1.21.1", "1.20.1"], env: "资源包", builds: [{ ver: "v2.5", mc: "1.21.4", loader: "原版", date: "2026-10-03" }] },
    ],
    shader: [
      { id: "HVnmMxH1", title: "Complementary Reimagined", author: "EminGT", sources: ["Modrinth", "CurseForge"], desc: "自然柔和的光照与水面，保留方块云美学并兼顾画质与性能。", dl: 75261204, follows: 11831, modified: "2026-12-03", icon: "https://cdn.modrinth.com/data/HVnmMxH1/79cb7c8123bbc54945305b2ebad6b8881efdf5f8_96.webp", cover: "linear-gradient(180deg, #86cf28 0%, #438b2e 55%, #16301b 100%)", tier: "中等", loadLevel: 2, loadLabel: "中负载", style: "原版风格", loaders: ["Iris", "OptiFine"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.2", "1.18.2"], env: "光影包", builds: [{ ver: "r5.3", mc: "1.21.4", loader: "Iris / OptiFine", date: "2026-12-03" }, { ver: "r5.2.2", mc: "1.21.1", loader: "Iris / OptiFine", date: "2026-08-14" }] },
      { id: "R6NEzAwj", title: "Complementary Unbound", author: "EminGT", sources: ["Modrinth", "CurseForge"], desc: "偏向真实云层与动态水面渲染的变体版本，整体氛围通透大气。", dl: 49284282, follows: 6270, modified: "2026-12-03", icon: "https://cdn.modrinth.com/data/R6NEzAwj/c85ce4049aac76360d2cd24fd9a7003de01ef312_96.webp", cover: "linear-gradient(180deg, #e09c46 0%, #8c4d3e 58%, #22172a 100%)", tier: "高画质", loadLevel: 3, loadLabel: "高负载", style: "半写实", loaders: ["Iris", "OptiFine"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.2", "1.18.2"], env: "光影包", builds: [{ ver: "r5.3", mc: "1.21.4", loader: "Iris / OptiFine", date: "2026-12-03" }] },
      { id: "Q1vvjJYV", title: "BSL Shaders", author: "capttatsu", sources: ["Modrinth", "CurseForge"], desc: "经典全能光影，云层、体积光与泛光细节均可自由微调。", dl: 32853116, follows: 6457, modified: "2026-09-21", icon: "https://cdn.modrinth.com/data/Q1vvjJYV/2a611a3cb434fb52fb81fa5dace13c5d8b67e55d_96.webp", cover: "linear-gradient(180deg, #279fe6 0%, #1d5ba8 55%, #0d1d40 100%)", tier: "轻量", loadLevel: 2, loadLabel: "中负载", style: "卡通", loaders: ["Iris", "OptiFine"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.2", "1.18.2"], env: "光影包", builds: [{ ver: "v8.4", mc: "1.21.4", loader: "Iris / OptiFine", date: "2026-09-21" }] },
      { id: "lLqFfGNs", title: "Photon Shaders", author: "sixthsurge", sources: ["Modrinth"], desc: "专为日常游玩打造的半写实光影，体积雾与天空散射过渡自然。", dl: 30119593, follows: 4555, modified: "2026-10-19", icon: "https://cdn.modrinth.com/data/lLqFfGNs/39cb5f12e7dcc68d6cb666f225fcb2b801dd70fb_96.webp", cover: "linear-gradient(180deg, #c2d629 0%, #5a8e27 56%, #182b18 100%)", tier: "中等", loadLevel: 2, loadLabel: "中负载", style: "半写实", loaders: ["Iris"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.2"], env: "光影包", builds: [{ ver: "v1.1", mc: "1.21.4", loader: "Iris", date: "2026-10-19" }] },
      { id: "EpQFjzrQ", title: "Solas Shader", author: "Septonious", sources: ["Modrinth", "CurseForge"], desc: "现代奇幻风格光影，拥有彩色光源、极光夜空与绚丽黄昏色调。", dl: 19421465, follows: 3662, modified: "2026-11-02", icon: "https://cdn.modrinth.com/data/EpQFjzrQ/e3efc6ba7a63f9e1cf473a794d0224a6daf243c7_96.webp", cover: "linear-gradient(180deg, #32a88a 0%, #245e78 55%, #122138 100%)", tier: "高画质", loadLevel: 3, loadLabel: "高负载", style: "奇幻", loaders: ["Iris", "OptiFine"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.2"], env: "光影包", builds: [{ ver: "v2.8", mc: "1.21.4", loader: "Iris / OptiFine", date: "2026-11-02" }] },
      { id: "izsIPI7a", title: "MakeUp Ultra Fast", author: "javiergcp", sources: ["Modrinth", "CurseForge"], desc: "极致画质性能比，核显与轻薄本也能流畅开启阴影与水面波动。", dl: 14908812, follows: 2510, modified: "2026-11-28", icon: "https://cdn.modrinth.com/data/izsIPI7a/a08432baa86b8ffd58c08f4b3a001ef976ff764d_96.webp", cover: "linear-gradient(180deg, #8b47c9 0%, #562b91 56%, #1f1436 100%)", tier: "极低配", loadLevel: 1, loadLabel: "低负载", style: "半写实", loaders: ["Iris", "OptiFine"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.2", "1.18.2"], env: "光影包", builds: [{ ver: "9.1e", mc: "1.21.4", loader: "Iris / OptiFine", date: "2026-11-28" }] },
      { id: "kmwfVOoi", title: "Rethinking Voxels", author: "gri573", sources: ["Modrinth"], desc: "体素光追风格光影，支持锐利方块阴影与真实彩色光照传播。", dl: 14020806, follows: 4451, modified: "2025-06-19", icon: "https://cdn.modrinth.com/data/kmwfVOoi/fc89eadad417dd376b14c3b31e1a2b87acaca034_96.webp", cover: "linear-gradient(180deg, #c95f4a 0%, #7d2e5c 56%, #24132a 100%)", tier: "截图级", loadLevel: 3, loadLabel: "高负载", style: "奇幻", loaders: ["Iris", "OptiFine"], versions: ["1.20.4", "1.20.1", "1.19.2"], env: "光影包", builds: [{ ver: "r0.1-beta8", mc: "1.20.1", loader: "Iris / OptiFine", date: "2025-06-19" }] },
      { id: "BUxf36AP", title: "Mellow", author: "TheCMK", sources: ["CurseForge"], desc: "宛如水彩画般的柔和低开销光影，适合长时间生存游玩。", dl: 8600440, follows: 1484, modified: "2026-10-31", icon: "https://cdn.modrinth.com/data/BUxf36AP/b2cc2e9b97e5e0c4c7fcd89b7e295f29a29b9c6d_96.webp", cover: "linear-gradient(180deg, #e07d9b 0%, #8e4c78 58%, #261830 100%)", tier: "极低配", loadLevel: 1, loadLabel: "低负载", style: "卡通", loaders: ["Iris", "OptiFine"], versions: ["1.21.4", "1.21.1", "1.20.4", "1.20.1", "1.19.2"], env: "光影包", builds: [{ ver: "1.4.2", mc: "1.21.4", loader: "Iris / OptiFine", date: "2026-10-31" }] },
    ],
  };

  function formatCompactCount(n) {
    if (n >= 100000000) return `${(n / 100000000).toFixed(1)}亿`;
    if (n >= 10000) return `${Math.round(n / 1000) / 10}万`;
    return String(n);
  }

  function formatCardDownloads(n) {
    if (n >= 1000000) {
      const m = n / 1000000;
      return `${m >= 10 ? m.toFixed(1).replace(/\.0$/, "") : m.toFixed(1)}M`;
    }
    if (n >= 1000) return `${Math.round(n / 1000)}K`;
    return String(n);
  }

  function buildPaginationItems(current, total) {
    if (total <= 7) {
      return Array.from({ length: total }, (_, i) => i + 1);
    }
    const items = [1];
    if (current > 3) items.push("…");
    const start = Math.max(2, current - 1);
    const end = Math.min(total - 1, current + 1);
    for (let i = start; i <= end; i += 1) items.push(i);
    if (current < total - 2) items.push("…");
    items.push(total);
    return items;
  }

  function renderResPagination(category, totalItems) {
    if (!dlResPagination) return;
    const fs = state.dlRes[category];
    const pageSize = RES_PAGE_SIZES[category] || 6;
    const totalPages = Math.max(1, Math.ceil(totalItems / pageSize));
    if (totalItems === 0 || totalPages <= 1) {
      dlResPagination.hidden = true;
      dlResPagination.replaceChildren();
      return;
    }
    fs.page = Math.min(Math.max(1, fs.page || 1), totalPages);
    const items = buildPaginationItems(fs.page, totalPages);
    const parts = [
      `<button type="button" class="dl-page-btn" data-page="${fs.page - 1}" aria-label="上一页"${fs.page <= 1 ? " disabled" : ""}>‹</button>`,
    ];
    for (const p of items) {
      if (p === "…") {
        parts.push(`<span class="dl-page-ellipsis" aria-hidden="true">…</span>`);
      } else {
        parts.push(`<button type="button" class="dl-page-btn" data-page="${p}"${p === fs.page ? ' aria-current="page"' : ""}>${p}</button>`);
      }
    }
    parts.push(`<button type="button" class="dl-page-btn" data-page="${fs.page + 1}" aria-label="下一页"${fs.page >= totalPages ? " disabled" : ""}>›</button>`);
    dlResPagination.innerHTML = parts.join("");
    dlResPagination.hidden = false;
  }

  function getAllInstancesFlat() {
    const out = [];
    for (const key of Object.keys(state.folders)) {
      for (const item of state.folders[key].items) {
        out.push(item);
      }
    }
    return out;
  }

  function getTargetInstance() {
    const all = getAllInstancesFlat();
    if (all.length === 0) return null;
    return all.find((x) => x.id === state.dlTargetInstId)
      || currentFolder().items.find((x) => x.isCurrent)
      || all[0];
  }

  function getResTagClass(label) {
    const low = String(label).toLowerCase();
    if (low === "fabric") return "dl-res-tag--fabric";
    if (low === "neoforge") return "dl-res-tag--neoforge";
    if (low === "forge") return "dl-res-tag--forge";
    if (low === "quilt") return "dl-res-tag--quilt";
    return "";
  }

  function buildResourceTagsHtml(category, item) {
    const tags = [];
    if (category === "mod" || category === "pack") {
      for (const l of (item.loaders || []).slice(0, 2)) {
        tags.push({ text: l, cls: getResTagClass(l) });
      }
      if (item.cats?.[0]) tags.push({ text: item.cats[0], cls: "" });
    } else if (category === "rp") {
      if (item.res) tags.push({ text: item.res, cls: "dl-res-tag--accent" });
      if (item.cats?.[0]) tags.push({ text: item.cats[0], cls: "" });
    } else if (category === "shader") {
      if (item.tier) tags.push({ text: item.tier, cls: "dl-res-tag--accent" });
      if (item.style) tags.push({ text: item.style, cls: "" });
    }
    return tags.map((t) => `<span class="dl-res-tag ${t.cls}">${escapeHtml(t.text)}</span>`).join("");
  }

  function getFilteredResources(category) {
    const fs = state.dlRes[category];
    const q = fs.search.trim().toLowerCase();
    const list = (DOWNLOAD_RESOURCES[category] || []).filter((item) => {
      if (q && !`${item.title} ${item.author} ${item.desc}`.toLowerCase().includes(q)) return false;
      if (fs.f0 !== "全部" && !(item.sources || []).includes(fs.f0)) return false;
      if (fs.f1 !== "全部" && !(item.versions || []).includes(fs.f1)) return false;
      if (fs.f2 !== "全部") {
        if (category === "shader") {
          if (item.style !== fs.f2) return false;
        } else if (!(item.cats || []).includes(fs.f2)) {
          return false;
        }
      }
      return true;
    });

    return list.sort((a, b) => {
      if (fs.sort === "follows") return b.follows - a.follows;
      if (fs.sort === "modified") return b.modified.localeCompare(a.modified);
      if (fs.sort === "name") return a.title.localeCompare(b.title, "en", { sensitivity: "base" });
      return b.dl - a.dl;
    });
  }

  function makeFallbackInitial(title) {
    const clean = String(title || "?").replace(/^\[.*?\]\s*/, "").trim();
    return (clean[0] || "?").toUpperCase();
  }

  function attachIconFallbackHandler(container) {
    if (!container) return;
    container.addEventListener("error", (e) => {
      const img = e.target;
      if (!(img instanceof HTMLImageElement) || !img.dataset.fallback) return;
      const span = document.createElement("span");
      span.className = "dl-res-icon-fallback";
      span.textContent = img.dataset.fallback;
      span.setAttribute("aria-hidden", "true");
      img.replaceWith(span);
    }, true);
  }

  function renderDownloadResources(category) {
    const meta = RES_CATEGORY_META[category];
    const fs = state.dlRes[category];
    if (!meta || !fs || !dlResList) return;

    dlResSearchInput.placeholder = meta.placeholder;
    if (dlResSearchInput.value !== fs.search) dlResSearchInput.value = fs.search;
    dlResSearchClearBtn.classList.toggle("is-visible", fs.search.length > 0);

    const sortText = RES_SORT_LABELS[fs.sort] || "下载量";
    dlResSortLabel.textContent = sortText;
    for (const b of $$("#dlResSortPopover [data-res-sort]")) {
      b.setAttribute("aria-current", String(b.dataset.resSort === fs.sort));
    }

    const hasActiveCondition = fs.search.trim().length > 0 || fs.f0 !== "全部" || fs.f1 !== "全部" || fs.f2 !== "全部";
    dlResRailResetBtn?.setAttribute("aria-disabled", String(!hasActiveCondition));

    meta.filters.forEach((f, idx) => {
      const btn = dlResFilterBtns[idx];
      const prefix = dlResFilterPrefixes[idx];
      const label = dlResFilterLabels[idx];
      if (!btn || !prefix || !label) return;
      const val = fs[f.key];
      prefix.textContent = f.prefix;
      label.textContent = val;
      btn.dataset.active = String(val !== "全部");
    });

    const filtered = getFilteredResources(category);
    const pageSize = RES_PAGE_SIZES[category] || 6;
    const totalPages = Math.max(1, Math.ceil(filtered.length / pageSize));
    fs.page = Math.min(Math.max(1, fs.page || 1), totalPages);
    const pageStart = (fs.page - 1) * pageSize;
    const pageItems = filtered.slice(pageStart, pageStart + pageSize);

    dlResList.replaceChildren();
    dlResList.className = category === "mod" ? "dl-version-list" : `dl-res-list--${category}`;
    dlResListCard.hidden = filtered.length === 0;
    dlResEmptyBox.hidden = filtered.length > 0;
    renderResPagination(category, filtered.length);
    if (filtered.length === 0) {
      dlResEmptyText.textContent = fs.search.trim()
        ? `没有和「${fs.search.trim()}」匹配的${meta.name}`
        : `当前筛选下没有匹配的${meta.name}`;
      return;
    }

    if (category === "mod") {
      for (const item of pageItems) {
        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = "dl-row dl-res-row";
        btn.dataset.resId = item.id;
        const fb = makeFallbackInitial(item.title);
        btn.innerHTML = `
          <div class="dl-res-icon-tile">
            <img src="${escapeAttr(item.icon)}" data-fallback="${escapeAttr(fb)}" alt="" loading="lazy">
          </div>
          <div class="dl-res-info">
            <div class="dl-res-top">
              <span class="dl-res-title" title="${escapeAttr(item.title)}">${escapeHtml(item.title)}</span>
              <span class="dl-res-tags">${buildResourceTagsHtml(category, item)}</span>
            </div>
            <div class="dl-res-desc" title="${escapeAttr(item.desc)}">${escapeHtml(item.desc)}</div>
          </div>
          <div class="dl-res-meta">
            <span class="dl-res-dl-stat">${formatCompactCount(item.dl)} 下载</span>
            <span class="dl-res-date-stat">${escapeHtml(item.modified)}</span>
          </div>
          <span class="dl-row-arrow" aria-hidden="true">
            <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <path d="M5 12h14M13 5l7 7-7 7"></path>
            </svg>
          </span>
        `;
        dlResList.append(btn);
      }
      return;
    }

    for (const item of pageItems) {
      const card = document.createElement("article");
      card.className = `dl-res-card dl-res-card--${category}`;
      card.dataset.resId = item.id;
      card.setAttribute("role", "button");
      card.setAttribute("tabindex", "0");
      card.setAttribute("aria-label", `${item.title}，点击查看详情或安装`);
      const coverBg = escapeAttr(item.cover || "linear-gradient(135deg, #3c4355 0%, #1d222c 100%)");
      const dlText = formatCardDownloads(item.dl);

      if (category === "pack") {
        const loader = item.loaders?.[0] || "Fabric";
        const mcVer = item.builds?.[0]?.mc || item.versions?.[0] || "";
        card.innerHTML = `
          <div class="dl-res-card-cover dl-res-card-cover--pack dl-res-card-cover--checker" style="background: ${coverBg}">
            <div class="dl-cover-badges dl-cover-badges--bl">
              <span class="dl-cover-pill">${escapeHtml(loader)}</span>
              ${mcVer ? `<span class="dl-cover-pill">${escapeHtml(mcVer)}</span>` : ""}
            </div>
          </div>
          <div class="dl-res-card-body">
            <div class="dl-res-card-title" title="${escapeAttr(item.title)}">${escapeHtml(item.title)}</div>
            <div class="dl-res-card-author">${escapeHtml(item.author)}</div>
            <div class="dl-res-card-desc" title="${escapeAttr(item.desc)}">${escapeHtml(item.desc)}</div>
            <div class="dl-res-card-foot">
              <span class="dl-card-dl-stat">↓ ${dlText}</span>
              <button type="button" class="dl-card-install-btn" data-install-id="${escapeAttr(item.id)}">安装</button>
            </div>
          </div>
        `;
      } else if (category === "rp") {
        card.innerHTML = `
          <div class="dl-res-card-cover dl-res-card-cover--rp dl-res-card-cover--checker" style="background: ${coverBg}">
            ${item.res ? `<div class="dl-cover-badges dl-cover-badges--tl"><span class="dl-cover-pill">${escapeHtml(item.res)}</span></div>` : ""}
          </div>
          <div class="dl-res-card-body dl-res-card-body--rp">
            <div class="dl-res-card-title" title="${escapeAttr(item.title)}">${escapeHtml(item.title)}</div>
            <div class="dl-res-card-author">${escapeHtml(item.author)}</div>
            <div class="dl-res-card-foot">
              <span class="dl-card-dl-stat">↓ ${dlText}</span>
              <button type="button" class="dl-card-install-btn" data-install-id="${escapeAttr(item.id)}">安装</button>
            </div>
          </div>
        `;
      } else if (category === "shader") {
        const compatText = (item.loaders || ["Iris", "OptiFine"]).join(" · ");
        const loadLevel = item.loadLevel || 2;
        const loadLabel = item.loadLabel || "中负载";
        card.innerHTML = `
          <div class="dl-res-card-cover dl-res-card-cover--shader dl-res-card-cover--sky" style="background: ${coverBg}">
            <div class="dl-cover-badges dl-cover-badges--bl">
              <span class="dl-cover-pill">${escapeHtml(compatText)}</span>
            </div>
          </div>
          <div class="dl-res-card-body">
            <div class="dl-res-card-title" title="${escapeAttr(item.title)}">${escapeHtml(item.title)}</div>
            <div class="dl-res-card-author">${escapeHtml(item.author)}</div>
            <div class="dl-res-card-desc" title="${escapeAttr(item.desc)}">${escapeHtml(item.desc)}</div>
            <div class="dl-res-card-foot">
              <span class="dl-load-meter">
                <span class="dl-load-bars" aria-hidden="true">
                  <i class="${loadLevel >= 1 ? "is-on" : ""}"></i>
                  <i class="${loadLevel >= 2 ? "is-on" : ""}"></i>
                  <i class="${loadLevel >= 3 ? "is-on" : ""}"></i>
                </span>
                <span>${escapeHtml(loadLabel)}</span>
              </span>
              <span class="dl-card-meta-right">
                <span class="dl-card-dl-stat">↓ ${dlText}</span>
                <button type="button" class="dl-card-install-btn" data-install-id="${escapeAttr(item.id)}">安装</button>
              </span>
            </div>
          </div>
        `;
      }
      dlResList.append(card);
    }
  }

  function positionPopoverNearTrigger(popover, trigger, alignEnd = false) {
    const t = trigger.getBoundingClientRect();
    const p = popover.getBoundingClientRect();
    const top = t.bottom + 6 + p.height <= window.innerHeight ? t.bottom + 6 : t.top - p.height - 6;
    const rawLeft = alignEnd ? t.right - p.width : t.left;
    popover.style.top = `${Math.max(8, top)}px`;
    popover.style.left = `${Math.max(8, Math.min(rawLeft, window.innerWidth - p.width - 8))}px`;
  }

  let activeResFilterSlot = -1;
  function openResFilterPopover(slotIdx, triggerBtn) {
    const category = state.dlCategory;
    const meta = RES_CATEGORY_META[category];
    const fs = state.dlRes[category];
    if (!meta || !fs || !dlResFilterPopover) return;
    const filter = meta.filters[slotIdx];
    if (!filter) return;

    if (activeResFilterSlot === slotIdx && dlResFilterPopover.matches(":popover-open")) {
      closePopover(dlResFilterPopover);
      return;
    }

    activeResFilterSlot = slotIdx;
    dlResFilterPopover.innerHTML = filter.options.map((opt) => `
      <button type="button" class="flyout-item" data-filter-key="${escapeAttr(filter.key)}" data-filter-val="${escapeAttr(opt)}" aria-current="${String(fs[filter.key] === opt)}">
        <span>${escapeHtml(opt)}</span>
      </button>
    `).join("");

    for (const b of dlResFilterBtns) b?.setAttribute("aria-expanded", String(b === triggerBtn));
    if (typeof dlResFilterPopover.showPopover === "function") {
      dlResFilterPopover.showPopover();
    } else {
      dlResFilterPopover.classList.add(":popover-open");
    }

    positionPopoverNearTrigger(dlResFilterPopover, triggerBtn, true);
  }

  let activeResSortTrigger = null;
  function openResSortPopover(triggerBtn) {
    if (!dlResSortPopover) return;
    if (activeResSortTrigger === triggerBtn && dlResSortPopover.matches(":popover-open")) {
      closePopover(dlResSortPopover);
      return;
    }
    activeResSortTrigger = triggerBtn;
    for (const b of $$("[data-res-sort-trigger]")) b.setAttribute("aria-expanded", String(b === triggerBtn));
    if (typeof dlResSortPopover.showPopover === "function") {
      dlResSortPopover.showPopover();
    } else {
      dlResSortPopover.classList.add(":popover-open");
    }
    positionPopoverNearTrigger(dlResSortPopover, triggerBtn, true);
  }

  function evaluateCompat(category, item, targetInst) {
    if (!targetInst || category === "pack") return { ok: true, label: "将创建新实例" };
    const instLoader = getLoaderKind(targetInst.loader);
    const verOk = (item.versions || []).includes(targetInst.mcVersion);
    const loaderOk = category !== "mod" || (item.loaders || []).includes(instLoader);
    if (verOk && loaderOk) {
      return { ok: true, label: `已匹配 ${targetInst.mcVersion} · ${instLoader}` };
    }
    if (!loaderOk && !verOk) {
      return { ok: false, label: `不匹配：${targetInst.mcVersion} · ${instLoader}` };
    }
    if (!loaderOk) {
      return { ok: false, label: `加载器不匹配（当前 ${instLoader}）` };
    }
    return { ok: false, label: `可能不支持 ${targetInst.mcVersion}` };
  }

  function renderResDialog() {
    const { category, itemId } = state.dlResDialog;
    const item = (DOWNLOAD_RESOURCES[category] || []).find((x) => x.id === itemId);
    if (!item || !dlResDialog) return;

    const fb = makeFallbackInitial(item.title);
    dlResDialogIcon.innerHTML = `<img src="${escapeAttr(item.icon)}" data-fallback="${escapeAttr(fb)}" alt="">`;
    dlResDialogTitle.textContent = item.title;
    const sourceText = (item.sources || ["Modrinth"]).join(" / ");
    dlResDialogMeta.textContent = `${item.author} · ${sourceText} · ${formatCompactCount(item.dl)} 下载 · ${formatCompactCount(item.follows)} 收藏 · ${item.env}`;
    dlResDialogDesc.textContent = item.desc;
    if (dlResOpenSourceBtn) {
      const primarySource = item.sources?.[0] || "Modrinth";
      dlResOpenSourceBtn.textContent = `在 ${primarySource} 查看`;
    }

    const fullTags = [];
    if (item.loaders) {
      for (const l of item.loaders) fullTags.push({ text: l, cls: getResTagClass(l) });
    }
    if (item.res) fullTags.push({ text: item.res, cls: "dl-res-tag--accent" });
    if (item.tier) fullTags.push({ text: item.tier, cls: "dl-res-tag--accent" });
    if (item.style) fullTags.push({ text: item.style, cls: "" });
    if (item.cats) {
      for (const c of item.cats) fullTags.push({ text: c, cls: "" });
    }
    dlResDialogTags.innerHTML = fullTags.map((t) => `<span class="dl-res-tag ${t.cls}">${escapeHtml(t.text)}</span>`).join("");

    const isPack = category === "pack";
    dlResTargetSection.hidden = isPack;
    dlResPackNameSection.hidden = !isPack;

    if (isPack) {
      dlResPackNameInput.value = state.dlResDialog.packName || item.title;
    } else {
      const target = getTargetInstance();
      const compat = evaluateCompat(category, item, target);
      dlResCompatBadge.textContent = compat.label;
      dlResCompatBadge.dataset.tone = compat.ok ? "ok" : "warn";
      const all = getAllInstancesFlat();
      dlResTargetRow.innerHTML = all.map((inst) => `
        <button type="button" class="dl-res-inst-pill" data-dlg-inst="${escapeAttr(inst.id)}" aria-pressed="${String(target?.id === inst.id)}">
          <img src="${escapeAttr(inst.icon)}" alt="">
          <span>${escapeHtml(inst.name)}</span>
        </button>
      `).join("");
    }

    const builds = item.builds || [];
    if (!builds.some((b) => b.ver === state.dlResDialog.versionId) && builds.length > 0) {
      state.dlResDialog.versionId = builds[0].ver;
    }
    dlResVerList.innerHTML = builds.map((b, idx) => `
      <button type="button" class="dl-res-ver-row" role="radio" data-dlg-ver="${escapeAttr(b.ver)}" aria-checked="${String(b.ver === state.dlResDialog.versionId)}">
        <span class="dl-res-ver-main">
          <span class="dl-res-ver-name">${escapeHtml(b.ver)}${idx === 0 ? "（最新）" : ""}</span>
          <span class="dl-res-ver-sub">MC ${escapeHtml(b.mc)} · ${escapeHtml(b.loader)}</span>
        </span>
        <span class="dl-res-ver-date">${escapeHtml(b.date)}</span>
      </button>
    `).join("");
  }

  function openResDialog(category, itemId) {
    const item = (DOWNLOAD_RESOURCES[category] || []).find((x) => x.id === itemId);
    if (!item) return;
    state.dlResDialog = {
      category,
      itemId,
      versionId: item.builds?.[0]?.ver || null,
      packName: item.title,
    };
    renderResDialog();
    dlResDialog.showModal();
  }

  attachIconFallbackHandler(dlResList);
  attachIconFallbackHandler(dlResDialogIcon);

  function syncResSearch(value) {
    const fs = state.dlRes[state.dlCategory];
    if (!fs) return;
    fs.search = value;
    fs.page = 1;
    renderDownloadResources(state.dlCategory);
  }

  function resetCurrentResFilters() {
    const fs = state.dlRes[state.dlCategory];
    if (!fs) return;
    fs.search = "";
    fs.f0 = "全部";
    fs.f1 = "全部";
    fs.f2 = "全部";
    fs.page = 1;
    renderDownloadResources(state.dlCategory);
  }

  dlResSearchInput?.addEventListener("input", () => syncResSearch(dlResSearchInput.value));
  dlResSearchInput?.addEventListener("keydown", (e) => {
    if (e.key === "Enter") {
      e.preventDefault();
      syncResSearch(dlResSearchInput.value);
    }
  });
  dlResSearchClearBtn?.addEventListener("click", () => {
    syncResSearch("");
    dlResSearchInput.focus();
  });

  dlResSearchBtn?.addEventListener("click", () => {
    const fs = state.dlRes[state.dlCategory];
    if (!fs) return;
    fs.search = dlResSearchInput ? dlResSearchInput.value : fs.search;
    fs.page = 1;
    renderDownloadResources(state.dlCategory);
    const meta = RES_CATEGORY_META[state.dlCategory];
    showToast(`已筛选 ${meta?.name || "资源"}：共 ${getFilteredResources(state.dlCategory).length} 项`);
  });

  for (const btn of $$("[data-res-sort-trigger]")) {
    btn.addEventListener("click", () => openResSortPopover(btn));
  }

  dlResSortPopover?.addEventListener("toggle", ({ newState }) => {
    if (newState !== "open") {
      activeResSortTrigger = null;
      for (const b of $$("[data-res-sort-trigger]")) b.setAttribute("aria-expanded", "false");
    }
  });

  dlResFilterBtns.forEach((btn, idx) => {
    btn?.addEventListener("click", () => openResFilterPopover(idx, btn));
  });

  dlResFilterPopover?.addEventListener("toggle", ({ newState }) => {
    if (newState !== "open") {
      activeResFilterSlot = -1;
      for (const b of dlResFilterBtns) b?.setAttribute("aria-expanded", "false");
    }
  });

  dlResFilterPopover?.addEventListener("click", (e) => {
    const opt = e.target.closest("[data-filter-key]");
    if (!opt) return;
    const fs = state.dlRes[state.dlCategory];
    if (!fs) return;
    fs[opt.dataset.filterKey] = opt.dataset.filterVal;
    fs.page = 1;
    closePopover(dlResFilterPopover);
    renderDownloadResources(state.dlCategory);
  });

  dlResSortPopover?.addEventListener("click", (e) => {
    const opt = e.target.closest("[data-res-sort]");
    if (!opt) return;
    const fs = state.dlRes[state.dlCategory];
    if (!fs) return;
    fs.sort = opt.dataset.resSort;
    fs.page = 1;
    closePopover(dlResSortPopover);
    renderDownloadResources(state.dlCategory);
  });

  dlResPagination?.addEventListener("click", (e) => {
    const btn = e.target.closest("[data-page]");
    if (!btn || btn.disabled) return;
    const fs = state.dlRes[state.dlCategory];
    if (!fs) return;
    const nextPage = Number(btn.dataset.page);
    if (!Number.isFinite(nextPage) || nextPage === fs.page) return;
    fs.page = nextPage;
    renderDownloadResources(state.dlCategory);
    if (dlResScroller) dlResScroller.scrollTop = 0;
  });

  dlImportPackHeaderBtn?.addEventListener("click", () => {
    showToast("导入整合包：支持拖入或选择 .mrpack / .zip 文件（原型模拟）");
  });

  dlResResetFiltersBtn?.addEventListener("click", resetCurrentResFilters);

  dlResRailResetBtn?.addEventListener("click", () => {
    if (dlResRailResetBtn.getAttribute("aria-disabled") === "true") return;
    resetCurrentResFilters();
  });

  dlResList?.addEventListener("click", (e) => {
    const installBtn = e.target.closest("[data-install-id]");
    if (installBtn) {
      e.stopPropagation();
      openResDialog(state.dlCategory, installBtn.dataset.installId);
      return;
    }
    const row = e.target.closest("[data-res-id]");
    if (!row) return;
    openResDialog(state.dlCategory, row.dataset.resId);
  });

  dlResList?.addEventListener("keydown", (e) => {
    if (e.key !== "Enter" && e.key !== " ") return;
    if (e.target instanceof HTMLButtonElement) return;
    const card = e.target.closest("article[data-res-id]");
    if (!card) return;
    e.preventDefault();
    openResDialog(state.dlCategory, card.dataset.resId);
  });

  let dlResScrollTimer = null;
  dlResScroller?.addEventListener("scroll", () => {
    dlResScroller.classList.add("is-scrolling");
    clearTimeout(dlResScrollTimer);
    dlResScrollTimer = setTimeout(() => {
      dlResScroller.classList.remove("is-scrolling");
    }, 800);
  }, { passive: true });

  dlResTargetRow?.addEventListener("click", (e) => {
    const pill = e.target.closest("[data-dlg-inst]");
    if (!pill) return;
    state.dlTargetInstId = pill.dataset.dlgInst;
    renderResDialog();
  });

  dlResPackNameInput?.addEventListener("input", () => {
    state.dlResDialog.packName = dlResPackNameInput.value;
  });

  dlResVerList?.addEventListener("click", (e) => {
    const row = e.target.closest("[data-dlg-ver]");
    if (!row) return;
    state.dlResDialog.versionId = row.dataset.dlgVer;
    renderResDialog();
  });

  dlResOpenSourceBtn?.addEventListener("click", () => {
    const { category, itemId } = state.dlResDialog;
    const item = (DOWNLOAD_RESOURCES[category] || []).find((x) => x.id === itemId);
    const primarySource = item?.sources?.[0] || "Modrinth";
    showToast(`打开 ${primarySource} 页面：${item ? item.title : ""}（原型模拟）`);
  });

  dlResConfirmInstallBtn?.addEventListener("click", () => {
    const { category, itemId, versionId } = state.dlResDialog;
    const item = (DOWNLOAD_RESOURCES[category] || []).find((x) => x.id === itemId);
    if (!item) return;
    const isPack = category === "pack";
    const target = getTargetInstance();
    const packName = (dlResPackNameInput?.value || item.title).trim() || item.title;
    const taskName = isPack
      ? `安装整合包 ${packName} (${versionId || "最新"})`
      : `安装 ${item.title} (${versionId || "最新"})`;
    const taskDetail = isPack
      ? `创建新实例 · 正在下载整合包清单`
      : `目标实例：${target ? target.name : "默认实例"} · 准备文件`;

    state.dlTasks.unshift({
      id: `t-${Date.now()}`,
      name: taskName,
      status: "正在下载",
      percent: 18,
      detail: taskDetail,
      state: "running",
    });
    renderDownloadTasks();
    dlResDialog.close();
    showToast(isPack ? `已加入下载队列：创建「${packName}」` : `已加入下载队列：安装「${item.title}」到「${target?.name || "实例"}」`);
  });

  dlResDialog?.addEventListener("close", () => {
    dlResDialog.returnValue = "";
  });

  // dlResSortPopover 已由 openResSortPopover 按触发按钮动态定位

  // =========================================================
  // 主页逻辑（停靠栏、实例/账户弹层、启动进度与 3D 皮肤预览）
  // =========================================================
  const homePageEl = $('.page[data-page="home"]');
  const homeSkinStage = $("#homeSkinStage");
  const homeSkinCanvas = $("#homeSkinCanvas");
  const homeInstSelectBtn = $("#homeInstSelectBtn");
  const homeInstSelected = $("#homeInstSelected");
  const homeInstEmpty = $("#homeInstEmpty");
  const homeInstIcon = $("#homeInstIcon");
  const homeInstName = $("#homeInstName");
  const homeInstMeta = $("#homeInstMeta");
  const homeLaunchBtn = $("#homeLaunchBtn");
  const homeLaunchProgress = $("#homeLaunchProgress");
  const homeLaunchStepText = $("#homeLaunchStepText");
  const homeLaunchPctText = $("#homeLaunchPctText");
  const homeLaunchProgressBar = $("#homeLaunchProgressBar");
  const homeLaunchProgressFill = $("#homeLaunchProgressFill");
  const homeInstPopover = $("#homeInstPopover");
  const homeInstSearchWrap = $("#homeInstSearchWrap");
  const homeInstSearchInput = $("#homeInstSearchInput");
  const homeInstPopScroller = $("#homeInstPopScroller");
  const homeInstPopList = $("#homeInstPopList");
  const homeInstPopSep = $("#homeInstPopSep");
  const homeNewInstBtn = $("#homeNewInstBtn");
  const homeAccAvatarBtn = $("#homeAccAvatarBtn");
  const sidebarAvatarCanvas = $("#sidebarAvatarCanvas");
  const homeAccPopover = $("#homeAccPopover");
  const homeAccPopList = $("#homeAccPopList");
  const homeAddOfflineAccBtn = $("#homeAddOfflineAccBtn");

  let avatarThumbUrl = "";
  let skinImageEl = null;
  let homeInstSearchQuery = "";

  function formatInstanceMeta(item) {
    if (!item) return "";
    if (item.loader === "原版") return `${item.mcVersion} · 原版`;
    let loaderText = item.loader;
    if (state.designMode === "proposed" && item.mcVersion) {
      // 去掉加载器版本号里重复的 MC 版本号前缀（如 "Forge 1.16.5-36.2.20" -> "Forge 36.2.20"）
      loaderText = loaderText.replace(new RegExp(`\\b${item.mcVersion.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}-`), "");
    }
    return `${item.mcVersion} · ${loaderText}`;
  }

  function getCurrentInstance() {
    const items = currentFolder().items;
    return items.find((x) => x.isCurrent) || items[0] || null;
  }

  function getCurrentAccount() {
    return state.accounts.find((a) => a.isCurrent) || state.accounts[0] || null;
  }

  function renderHomeDock() {
    const items = currentFolder().items;
    const cur = getCurrentInstance();
    const isProposed = state.designMode === "proposed";

    if (cur) {
      homeInstSelected.hidden = false;
      homeInstEmpty.hidden = true;
      homeInstIcon.src = cur.icon;
      homeInstName.textContent = cur.name;
      homeInstName.title = cur.name;
      const meta = formatInstanceMeta(cur);
      homeInstMeta.textContent = meta;
      homeInstMeta.title = meta;
    } else {
      homeInstSelected.hidden = true;
      homeInstEmpty.hidden = false;
    }

    homeLaunchBtn.disabled = !cur || state.homeLaunch.running;
    if (!state.homeLaunch.running) {
      homeLaunchBtn.textContent = "启动游戏";
    }

    const showSearch = isProposed && items.length > 8;
    homeInstSearchWrap.hidden = !showSearch;
    if (!showSearch) homeInstSearchQuery = "";

    const q = homeInstSearchQuery.trim().toLowerCase();
    const visibleItems = q
      ? items.filter((x) => x.name.toLowerCase().includes(q) || formatInstanceMeta(x).toLowerCase().includes(q))
      : items;

    homeInstPopList.innerHTML = "";
    homeInstPopScroller.hidden = visibleItems.length === 0;
    homeInstPopSep.hidden = items.length === 0;

    for (const item of visibleItems) {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "home-pop-row";
      btn.dataset.homeInstId = item.id;
      if (item.isCurrent) btn.setAttribute("aria-current", "true");
      const meta = formatInstanceMeta(item);
      const iconHtml = isProposed
        ? `<span class="home-pop-row-tile"><img src="${escapeHtml(item.icon)}" alt=""></span>`
        : `<img class="home-pop-row-icon" src="${escapeHtml(item.icon)}" alt="">`;
      btn.innerHTML = `
        ${iconHtml}
        <span class="home-pop-row-text">
          <span class="home-pop-row-name" title="${escapeHtml(item.name)}">${escapeHtml(item.name)}</span>
          <span class="home-pop-row-meta" title="${escapeHtml(meta)}">${escapeHtml(meta)}</span>
        </span>
        ${item.isCurrent ? '<svg class="home-pop-check" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" aria-hidden="true"><path d="M20 6 9 17l-5-5"></path></svg>' : "<span></span>"}
      `;
      homeInstPopList.append(btn);
    }
  }

  function renderHomeAccounts() {
    homeAccPopList.innerHTML = "";
    for (const acc of state.accounts) {
      const row = document.createElement("button");
      row.type = "button";
      row.className = "home-pop-row";
      row.dataset.homeAccId = acc.id;
      const thumb = avatarThumbUrl || "./assets/app.png";
      row.innerHTML = `
        <img class="home-pop-row-icon home-pop-row-icon--pixel" src="${thumb}" alt="">
        <span class="home-pop-row-text">
          <span class="home-pop-row-name">${escapeHtml(acc.name)}</span>
          <span class="home-pop-row-meta">${escapeHtml(acc.type)}</span>
        </span>
        ${acc.isCurrent ? '<svg class="home-pop-check" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" aria-hidden="true"><path d="M20 6 9 17l-5-5"></path></svg>' : "<span></span>"}
      `;
      homeAccPopList.append(row);
    }
  }

  function startHomeLaunch() {
    const cur = getCurrentInstance();
    if (!cur) {
      showToast("请先安装或选择一个游戏实例");
      return;
    }
    if (state.homeLaunch.running) return;

    if (state.homeLaunch.timer) {
      clearInterval(state.homeLaunch.timer);
      state.homeLaunch.timer = null;
    }

    const stages = [
      { pct: 18, step: "检查账号与版本清单…" },
      { pct: 46, step: "校验核心与依赖库…" },
      { pct: 78, step: "补全资源索引…" },
      { pct: 100, step: `正在启动 ${cur.name}…` },
    ];

    state.homeLaunch.running = true;
    homeLaunchBtn.disabled = true;
    homeLaunchBtn.textContent = "启动中…";
    homeLaunchProgress.hidden = false;

    const applyStage = (pct, step) => {
      homeLaunchStepText.textContent = step;
      homeLaunchPctText.textContent = `${pct}%`;
      homeLaunchProgressFill.style.width = `${pct}%`;
      homeLaunchProgressBar.setAttribute("aria-valuenow", String(pct));
    };

    let idx = 0;
    applyStage(stages[0].pct, stages[0].step);

    state.homeLaunch.timer = setInterval(() => {
      idx += 1;
      if (idx < stages.length) {
        applyStage(stages[idx].pct, stages[idx].step);
        return;
      }
      clearInterval(state.homeLaunch.timer);
      state.homeLaunch.timer = null;
      homeLaunchBtn.textContent = "游戏运行中";
      showToast(`已模拟启动 ${cur.name}（${formatInstanceMeta(cur)}）`);

      setTimeout(() => {
        state.homeLaunch.running = false;
        homeLaunchProgress.hidden = true;
        applyStage(0, "正在准备启动…");
        renderHomeDock();
      }, 1400);
    }, 520);
  }

  function flashTriggerText() {
    const textWrap = $(".home-inst-text", homeInstSelected);
    if (!textWrap) return;
    textWrap.classList.remove("is-switched");
    void textWrap.offsetWidth;
    textWrap.classList.add("is-switched");
  }

  homeInstPopList.addEventListener("click", (e) => {
    const row = e.target.closest("[data-home-inst-id]");
    if (!row) return;
    makeCurrent(row.dataset.homeInstId);
    closePopover(homeInstPopover);
    flashTriggerText();
  });

  homeInstSearchInput.addEventListener("input", () => {
    homeInstSearchQuery = homeInstSearchInput.value;
    renderHomeDock();
  });

  homeInstSelectBtn.addEventListener("keydown", (e) => {
    if (e.key !== "ArrowUp" && e.key !== "ArrowDown") return;
    e.preventDefault();
    if (!homeInstPopover.matches(":popover-open") && typeof homeInstPopover.showPopover === "function") {
      homeInstPopover.showPopover();
    }
    const rows = $$(".home-pop-row, #homeNewInstBtn", homeInstPopover).filter((el) => !el.hidden);
    if (rows.length === 0) return;
    const current = rows.find((r) => r.getAttribute("aria-current") === "true");
    const target = current || (e.key === "ArrowUp" ? rows[rows.length - 1] : rows[0]);
    target.focus();
  });

  homeInstPopover.addEventListener("keydown", (e) => {
    const focusables = $$(".home-pop-row, #homeNewInstBtn", homeInstPopover).filter((el) => !el.hidden);
    if (focusables.length === 0) return;
    if (e.key === "ArrowDown" || e.key === "ArrowUp" || e.key === "Home" || e.key === "End") {
      if (e.target === homeInstSearchInput && (e.key === "Home" || e.key === "End")) return;
      e.preventDefault();
      const idx = focusables.indexOf(document.activeElement);
      let next = 0;
      if (e.key === "ArrowDown") next = idx < 0 ? 0 : (idx + 1) % focusables.length;
      else if (e.key === "ArrowUp") next = idx <= 0 ? focusables.length - 1 : idx - 1;
      else if (e.key === "End") next = focusables.length - 1;
      focusables[next].focus();
    }
  });

  homeNewInstBtn.addEventListener("click", () => {
    closePopover(homeInstPopover);
    switchPage("download");
  });

  homeLaunchBtn.addEventListener("click", startHomeLaunch);

  homeAccPopList.addEventListener("click", (e) => {
    const row = e.target.closest("[data-home-acc-id]");
    if (!row) return;
    const id = row.dataset.homeAccId;
    for (const acc of state.accounts) {
      acc.isCurrent = acc.id === id;
    }
    renderHomeAccounts();
    closePopover(homeAccPopover);
  });

  homeAddOfflineAccBtn.addEventListener("click", () => {
    const nextNum = state.accounts.length + 1;
    const name = `Player${nextNum}`;
    for (const acc of state.accounts) acc.isCurrent = false;
    state.accounts.push({ id: `acc-${Date.now()}`, name, type: "离线账户", isCurrent: true });
    renderHomeAccounts();
    closePopover(homeAccPopover);
    showToast(`已添加并切换到离线账户：${name}`);
  });

  // Popover fallback 定位（针对无 CSS Anchor Positioning 浏览器）
  homeInstPopover.addEventListener("toggle", ({ newState }) => {
    const isOpen = newState === "open";
    homeInstSelectBtn.setAttribute("aria-expanded", String(isOpen));
    if (!isOpen) {
      if (homeInstSearchQuery) {
        homeInstSearchQuery = "";
        homeInstSearchInput.value = "";
        renderHomeDock();
      }
      return;
    }
    if (!CSS.supports("position-area", "block-start")) {
      const t = homeInstSelectBtn.getBoundingClientRect();
      const p = homeInstPopover.getBoundingClientRect();
      const gapY = state.designMode === "proposed" ? 15 : 19;
      const offsetX = state.designMode === "proposed" ? -7 : -11;
      homeInstPopover.style.top = `${Math.max(8, t.top - p.height - gapY)}px`;
      homeInstPopover.style.left = `${Math.max(8, Math.min(t.left + offsetX, window.innerWidth - p.width - 8))}px`;
    }
  });

  homeAccPopover.addEventListener("toggle", ({ newState }) => {
    const isOpen = newState === "open";
    homeAccAvatarBtn.setAttribute("aria-expanded", String(isOpen));
    if (!isOpen || CSS.supports("position-area", "inline-end")) return;
    const t = homeAccAvatarBtn.getBoundingClientRect();
    const p = homeAccPopover.getBoundingClientRect();
    homeAccPopover.style.top = `${Math.max(8, t.bottom - p.height)}px`;
    homeAccPopover.style.left = `${Math.min(window.innerWidth - p.width - 8, t.right + 16)}px`;
  });

  // =========================================================
  // 首页 3D 皮肤预览器（基于 ./assets/skin_miku_mew.png 实时软件投影）
  // =========================================================
  function initHomeSkinRenderer() {
    const ctx = homeSkinCanvas.getContext("2d");
    const skin = new Image();
    skin.src = "./assets/skin_miku_mew.png";

    const skinState = {
      loaded: false,
      bodyYaw: -0.34,
      targetHeadYaw: 0.14,
      targetHeadPitch: 0.04,
      headYaw: 0.14,
      headPitch: 0.04,
      sneaking: false,
      stageLeft: 8,
      stageTop: 44,
      dragMode: null, // "move" | "rotate"
      lastX: 0,
      lastY: 0,
    };

    const drawAvatarFace = () => {
      if (!skin.complete || !skin.naturalWidth) return;
      const sctx = sidebarAvatarCanvas.getContext("2d");
      sctx.imageSmoothingEnabled = false;
      sctx.clearRect(0, 0, 38, 38);
      // 皮肤头部正面 (8,8,8,8) + 帽子外层 (40,8,8,8)
      sctx.drawImage(skin, 8, 8, 8, 8, 0, 0, 38, 38);
      sctx.drawImage(skin, 40, 8, 8, 8, 0, 0, 38, 38);
      avatarThumbUrl = sidebarAvatarCanvas.toDataURL("image/png");
      renderHomeAccounts();
    };

    skin.addEventListener("load", () => {
      skinImageEl = skin;
      skinState.loaded = true;
      drawAvatarFace();
    });
    if (skin.complete && skin.naturalWidth) {
      skinImageEl = skin;
      skinState.loaded = true;
      drawAvatarFace();
    }

    // 3D 数学与盒体构建
    const rotX = (p, a) => {
      const c = Math.cos(a);
      const s = Math.sin(a);
      return [p[0], p[1] * c - p[2] * s, p[1] * s + p[2] * c];
    };
    const rotY = (p, a) => {
      const c = Math.cos(a);
      const s = Math.sin(a);
      return [p[0] * c + p[2] * s, p[1], -p[0] * s + p[2] * c];
    };
    const rotZ = (p, a) => {
      const c = Math.cos(a);
      const s = Math.sin(a);
      return [p[0] * c - p[1] * s, p[0] * s + p[1] * c, p[2]];
    };
    const add = (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
    const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
    const cross = (a, b) => [
      a[1] * b[2] - a[2] * b[1],
      a[2] * b[0] - a[0] * b[2],
      a[0] * b[1] - a[1] * b[0],
    ];

    // 构造局部坐标系盒子，pivot 为旋转中心，center 为相对 pivot 的偏移
    function createBox(w, h, d, inflate, uv, isOuter = false) {
      const hw = w / 2 + inflate;
      const hh = h / 2 + inflate;
      const hd = d / 2 + inflate;
      const [u, v, tw, th, td] = uv;

      const corners = [
        [-hw, hh, hd],   // 0: L T F
        [hw, hh, hd],    // 1: R T F
        [hw, -hh, hd],   // 2: R B F
        [-hw, -hh, hd],  // 3: L B F
        [-hw, hh, -hd],  // 4: L T B
        [hw, hh, -hd],   // 5: R T B
        [hw, -hh, -hd],  // 6: R B B
        [-hw, -hh, -hd], // 7: L B B
      ];

      // 6 faces: [idx0, idx1, idx2, idx3, sx, sy, sw, sh, shade]
      const faces = [
        [0, 1, 2, 3, u + td, v + td, tw, th, 1.0],             // Front (+Z)
        [5, 4, 7, 6, u + td + tw + td, v + td, tw, th, 0.88],  // Back (-Z)
        [4, 0, 3, 7, u, v + td, td, th, 0.93],                 // Right (-X)
        [1, 5, 6, 2, u + td + tw, v + td, td, th, 0.93],       // Left (+X)
        [4, 5, 1, 0, u + td, v, tw, td, 1.04],                 // Top (+Y)
        [3, 2, 6, 7, u + td + tw, v, tw, td, 0.82],            // Bottom (-Y)
      ];
      return { corners, faces, isOuter };
    }

    function drawTexturedTriangle(p0, p1, p2, uv0, uv1, uv2, sx, sy, sw, sh) {
      // 仿射纹理映射：从纹理矩形 (sx, sy, sw, sh) 映射到画布三角形 (p0, p1, p2)
      const denom = (uv0[0] - uv2[0]) * (uv1[1] - uv2[1]) - (uv1[0] - uv2[0]) * (uv0[1] - uv2[1]);
      if (Math.abs(denom) < 1e-6) return;

      const a = ((p0[0] - p2[0]) * (uv1[1] - uv2[1]) - (p1[0] - p2[0]) * (uv0[1] - uv2[1])) / denom;
      const b = ((p0[1] - p2[1]) * (uv1[1] - uv2[1]) - (p1[1] - p2[1]) * (uv0[1] - uv2[1])) / denom;
      const c = ((uv0[0] - uv2[0]) * (p1[0] - p2[0]) - (uv1[0] - uv2[0]) * (p0[0] - p2[0])) / denom;
      const d = ((uv0[0] - uv2[0]) * (p1[1] - p2[1]) - (uv1[0] - uv2[0]) * (p0[1] - p2[1])) / denom;
      const e = p2[0] - a * uv2[0] - c * uv2[1];
      const f = p2[1] - b * uv2[0] - d * uv2[1];

      ctx.save();
      ctx.beginPath();
      // 微扩 0.35px 消除接缝细线
      const cx = (p0[0] + p1[0] + p2[0]) / 3;
      const cy = (p0[1] + p1[1] + p2[1]) / 3;
      const expand = (p) => {
        const dx = p[0] - cx;
        const dy = p[1] - cy;
        const len = Math.hypot(dx, dy) || 1;
        return [p[0] + (dx / len) * 0.35, p[1] + (dy / len) * 0.35];
      };
      const q0 = expand(p0);
      const q1 = expand(p1);
      const q2 = expand(p2);
      ctx.moveTo(q0[0], q0[1]);
      ctx.lineTo(q1[0], q1[1]);
      ctx.lineTo(q2[0], q2[1]);
      ctx.closePath();
      ctx.clip();

      ctx.transform(a, b, c, d, e, f);
      ctx.imageSmoothingEnabled = false;
      ctx.drawImage(skin, sx, sy, sw, sh, 0, 0, 1, 1);
      ctx.restore();
    }

    // 预构建各身体部位（基座坐标：脚底 y = 0，头顶 y = 32）
    const parts = [
      { name: "rLeg", pivot: [-2, 12, 0], offset: [0, -6, 0], box: createBox(4, 12, 4, 0, [0, 16, 4, 12, 4]), outer: createBox(4, 12, 4, 0.25, [0, 32, 4, 12, 4], true) },
      { name: "lLeg", pivot: [2, 12, 0], offset: [0, -6, 0], box: createBox(4, 12, 4, 0, [16, 48, 4, 12, 4]), outer: createBox(4, 12, 4, 0.25, [0, 48, 4, 12, 4], true) },
      { name: "torso", pivot: [0, 24, 0], offset: [0, -6, 0], box: createBox(8, 12, 4, 0, [16, 16, 8, 12, 4]), outer: createBox(8, 12, 4, 0.25, [16, 32, 8, 12, 4], true) },
      { name: "rArm", pivot: [-6, 22, 0], offset: [0, -4, 0], box: createBox(4, 12, 4, 0, [40, 16, 4, 12, 4]), outer: createBox(4, 12, 4, 0.25, [40, 32, 4, 12, 4], true) },
      { name: "lArm", pivot: [6, 22, 0], offset: [0, -4, 0], box: createBox(4, 12, 4, 0, [32, 48, 4, 12, 4]), outer: createBox(4, 12, 4, 0.25, [48, 48, 4, 12, 4], true) },
      { name: "head", pivot: [0, 24, 0], offset: [0, 4, 0], box: createBox(8, 8, 8, 0, [0, 0, 8, 8, 8]), outer: createBox(8, 8, 8, 0.5, [32, 0, 8, 8, 8], true) },
    ];

    function transformPartPoint(p, part, sneak, breath, sway) {
      let v = add(p, part.offset);
      if (part.name === "head") {
        v = rotX(v, skinState.headPitch);
        v = rotY(v, skinState.headYaw);
      } else if (part.name === "rArm") {
        v = rotZ(v, -0.04 - breath * 0.025);
        v = rotX(v, sway * 0.06 + (sneak ? -0.35 : 0));
      } else if (part.name === "lArm") {
        v = rotZ(v, 0.04 + breath * 0.025);
        v = rotX(v, -sway * 0.06 + (sneak ? -0.35 : 0));
      } else if (part.name === "torso" && sneak) {
        v = rotX(v, 0.42);
      } else if ((part.name === "rLeg" || part.name === "lLeg") && sneak) {
        v = add(v, [0, 1.5, 2.2]);
      }

      let pivot = [...part.pivot];
      if (sneak && (part.name === "head" || part.name === "rArm" || part.name === "lArm" || part.name === "torso")) {
        pivot[1] -= 2.2;
        if (part.name === "head" || part.name === "rArm" || part.name === "lArm") {
          pivot[2] += 3.2;
        }
      }
      v = add(v, pivot);
      // 整体绕角色 Y 轴旋转 + 略微俯视相机倾角
      v = rotY(v, skinState.bodyYaw);
      v = rotX(v, 0.14);
      return v;
    }

    function projectPoint(v) {
      const camZ = 95;
      const scale = 8.4 * (camZ / (camZ - v[2]));
      const px = 160 + v[0] * scale;
      const py = 330 - v[1] * scale;
      return [px, py, v[2]];
    }

    function renderFrame(now) {
      requestAnimationFrame(renderFrame);
      if (state.activePage !== "home") return;

      const t = now * 0.001;
      const reducedMotion = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
      const breath = reducedMotion ? 0 : Math.sin(t * 2.1);
      const sway = reducedMotion ? 0 : Math.sin(t * 1.4);

      skinState.headYaw += (skinState.targetHeadYaw - skinState.headYaw) * 0.14;
      skinState.headPitch += (skinState.targetHeadPitch - skinState.headPitch) * 0.14;

      ctx.clearRect(0, 0, 320, 500);

      // 脚底椭圆阴影（160×250 下 top 160, 56×9 -> 2x 画布下 y 330, rx 54, ry 9）
      ctx.save();
      const shadowGrad = ctx.createRadialGradient(160, 332, 4, 160, 332, 56);
      shadowGrad.addColorStop(0, "rgba(0, 0, 0, 0.45)");
      shadowGrad.addColorStop(1, "rgba(0, 0, 0, 0)");
      ctx.fillStyle = shadowGrad;
      ctx.beginPath();
      ctx.ellipse(160, 332, skinState.sneaking ? 60 : 54, 10, 0, 0, Math.PI * 2);
      ctx.fill();
      ctx.restore();

      if (skinState.loaded) {
        const drawList = [];
        for (const part of parts) {
          for (const box of [part.box, part.outer]) {
            const verts3 = box.corners.map((c) => transformPartPoint(c, part, skinState.sneaking, breath, sway));
            const verts2 = verts3.map(projectPoint);
            for (const f of box.faces) {
              const v0 = verts3[f[0]];
              const v1 = verts3[f[1]];
              const v2 = verts3[f[2]];
              const v3 = verts3[f[3]];
              const normal = cross(sub(v2, v0), sub(v1, v0));
              if (!box.isOuter && normal[2] <= 0) continue;
              const avgZ = (v0[2] + v1[2] + v2[2] + v3[2]) * 0.25 + (box.isOuter ? 0.08 : 0);
              drawList.push({
                z: avgZ,
                p0: verts2[f[0]],
                p1: verts2[f[1]],
                p2: verts2[f[2]],
                p3: verts2[f[3]],
                sx: f[4],
                sy: f[5],
                sw: f[6],
                sh: f[7],
              });
            }
          }
        }
        drawList.sort((a, b) => a.z - b.z);
        for (const q of drawList) {
          drawTexturedTriangle(q.p0, q.p1, q.p2, [0, 0], [1, 0], [1, 1], q.sx, q.sy, q.sw, q.sh);
          drawTexturedTriangle(q.p0, q.p2, q.p3, [0, 0], [1, 1], [0, 1], q.sx, q.sy, q.sw, q.sh);
        }
      }

      // 角色名牌（top 6px）
      const acc = getCurrentAccount();
      const playerName = acc ? acc.name : "Player";
      ctx.save();
      ctx.font = '600 22px "Segoe UI", "Microsoft YaHei UI", sans-serif';
      const tw = ctx.measureText(playerName).width;
      const bw = tw + 24;
      const bx = 160 - bw / 2;
      const by = 14;
      ctx.fillStyle = "rgba(0, 0, 0, 0.45)";
      ctx.beginPath();
      ctx.roundRect(bx, by, bw, 32, 8);
      ctx.fill();
      ctx.fillStyle = "#fafafa";
      ctx.textAlign = "center";
      ctx.textBaseline = "middle";
      ctx.fillText(playerName, 160, by + 16);
      ctx.restore();
    }

    // 窗口内指针跟随头部朝向
    launcherShell.addEventListener("pointermove", (e) => {
      if (state.activePage !== "home" || skinState.dragMode === "rotate") return;
      const stageRect = homeSkinStage.getBoundingClientRect();
      const headX = stageRect.left + stageRect.width * 0.5;
      const headY = stageRect.top + 60;
      const dx = (e.clientX - headX) / 260;
      const dy = (e.clientY - headY) / 220;
      const relYaw = Math.max(-0.75, Math.min(0.75, dx * 0.85)) - skinState.bodyYaw * 0.35;
      skinState.targetHeadYaw = Math.max(-0.75, Math.min(0.75, relYaw));
      skinState.targetHeadPitch = Math.max(-0.45, Math.min(0.45, dy * 0.5));
    });

    // 左键拖动舞台位置，右键拖动旋转模型
    homeSkinStage.addEventListener("contextmenu", (e) => e.preventDefault());

    homeSkinStage.addEventListener("pointerdown", (e) => {
      if (e.button === 2) {
        skinState.dragMode = "rotate";
      } else if (e.button === 0) {
        skinState.dragMode = "move";
      } else {
        return;
      }
      skinState.lastX = e.clientX;
      skinState.lastY = e.clientY;
      homeSkinStage.setPointerCapture(e.pointerId);
    });

    homeSkinStage.addEventListener("pointermove", (e) => {
      if (!skinState.dragMode) return;
      const dx = e.clientX - skinState.lastX;
      const dy = e.clientY - skinState.lastY;
      skinState.lastX = e.clientX;
      skinState.lastY = e.clientY;

      if (skinState.dragMode === "rotate") {
        skinState.bodyYaw += dx * 0.015;
      } else if (skinState.dragMode === "move") {
        const pageRect = homePageEl.getBoundingClientRect();
        const maxLeft = Math.max(8, pageRect.width - 168);
        const maxTop = Math.max(12, pageRect.height - 258);
        skinState.stageLeft = Math.max(8, Math.min(maxLeft, skinState.stageLeft + dx));
        skinState.stageTop = Math.max(12, Math.min(maxTop, skinState.stageTop + dy));
        homeSkinStage.style.left = `${skinState.stageLeft}px`;
        homeSkinStage.style.top = `${skinState.stageTop}px`;
      }
    });

    const endSkinDrag = () => {
      skinState.dragMode = null;
    };
    homeSkinStage.addEventListener("pointerup", endSkinDrag);
    homeSkinStage.addEventListener("pointercancel", endSkinDrag);

    window.addEventListener("keydown", (e) => {
      if (e.key === "Shift") skinState.sneaking = true;
    });
    window.addEventListener("keyup", (e) => {
      if (e.key === "Shift") skinState.sneaking = false;
    });

    requestAnimationFrame(renderFrame);
  }

  function initInstanceManage() {
    const tabs = $$("[data-im-tab]");
    const tablist = $(".im-tablist");
    if (!tablist || tabs.length === 0) return;

    for (const tab of tabs) {
      tab.addEventListener("click", () => selectManageTab(tab.dataset.imTab));
    }

    tablist.addEventListener("keydown", (e) => {
      const idx = tabs.indexOf(document.activeElement);
      if (idx < 0) return;
      let next = -1;
      if (e.key === "ArrowDown" || e.key === "ArrowRight") next = (idx + 1) % tabs.length;
      else if (e.key === "ArrowUp" || e.key === "ArrowLeft") next = (idx - 1 + tabs.length) % tabs.length;
      else if (e.key === "Home") next = 0;
      else if (e.key === "End") next = tabs.length - 1;
      if (next >= 0) {
        e.preventDefault();
        selectManageTab(tabs[next].dataset.imTab, true);
      }
    });

    const titleDisplay = $("#imTitleDisplay");
    const renameBtn = $("#imRenameBtn");
    const renameInput = $("#imRenameInput");
    let renaming = false;

    const finishRename = (commit) => {
      if (!renaming) return;
      renaming = false;
      const item = getManagedInstance();
      const val = renameInput.value.trim();
      if (commit && item && val) {
        item.name = val;
        $("#imHeroName").textContent = val;
        renderInstances();
        showToast(`已重命名为「${val}」`);
      }
      renameInput.hidden = true;
      titleDisplay.hidden = false;
    };

    renameBtn.addEventListener("click", () => {
      const item = getManagedInstance();
      if (!item) return;
      renaming = true;
      renameInput.value = item.name;
      titleDisplay.hidden = true;
      renameInput.hidden = false;
      renameInput.focus();
      renameInput.select();
    });
    renameInput.addEventListener("blur", () => finishRename(true));
    renameInput.addEventListener("keydown", (e) => {
      if (e.key === "Enter") {
        e.preventDefault();
        finishRename(true);
      } else if (e.key === "Escape") {
        e.preventDefault();
        finishRename(false);
      }
    });

    $("#imCopyPathBtn").addEventListener("click", async () => {
      const text = $("#imPathText").textContent;
      try {
        await navigator.clipboard.writeText(text);
        showToast("已复制实例路径");
      } catch {
        showToast("原型提示：已复制路径");
      }
    });

    $("#imIconBtn").addEventListener("click", () => showToast("原型提示：打开实例图标选择器"));
    $("#imOpenDirBtn").addEventListener("click", () => showToast("原型提示：打开实例目录"));
    $("#imExportHeroBtn").addEventListener("click", () => showToast("原型提示：导出整合包"));
    $("#imExportRowBtn").addEventListener("click", () => showToast("原型提示：导出整合包"));

    $("#imMakeCurrentBtn").addEventListener("click", () => {
      const item = getManagedInstance();
      if (!item) return;
      makeCurrent(item.id);
      renderInstanceManage();
      showToast(`已将「${item.name}」设为当前实例`);
    });

    $("#imDeleteBtn").addEventListener("click", () => {
      const item = getManagedInstance();
      if (!item) return;
      state.pendingDeleteId = item.id;
      deleteDialogDesc.textContent = `确定要把「${item.name}」移入回收站吗？（仅在原型内存中生效，可点击顶部「重置示例」恢复）`;
      deleteDialog.showModal();
    });

    // 设置页交互：条件展开行 + 内存读数
    const bindToggleRow = (toggleId, rowId) => {
      const toggle = $(toggleId);
      const row = $(rowId);
      if (!toggle || !row) return;
      toggle.addEventListener("change", () => {
        row.hidden = !toggle.checked;
      });
    };
    bindToggleRow("#imCustomJavaToggle", "#imCustomJavaRow");
    bindToggleRow("#imCustomMemToggle", "#imCustomMemRow");
    bindToggleRow("#imCustomResToggle", "#imCustomResRow");

    const memSlider = $("#imMemSlider");
    const memValue = $("#imMemValue");
    if (memSlider && memValue) {
      memSlider.addEventListener("input", () => {
        memValue.textContent = `${memSlider.value} GB`;
      });
    }

    // 模组 / 资源包 / 世界列表交互
    const modSearch = $("#imModSearchInput");
    if (modSearch) {
      modSearch.addEventListener("input", () => {
        state.manageModSearch = modSearch.value;
        const item = getManagedInstance();
        if (item) renderManageLists(item);
      });
    }

    $("#imModsEnableAllBtn")?.addEventListener("click", () => {
      const item = getManagedInstance();
      if (!item) return;
      const sample = getManageSample(item);
      for (const m of sample.mods) m.enabled = true;
      renderManageLists(item);
      showToast("已启用全部模组");
    });
    $("#imModsDisableAllBtn")?.addEventListener("click", () => {
      const item = getManagedInstance();
      if (!item) return;
      const sample = getManageSample(item);
      for (const m of sample.mods) m.enabled = false;
      renderManageLists(item);
      showToast("已禁用全部模组");
    });

    $("#imModsListCard")?.addEventListener("click", (e) => {
      const detailBtn = e.target.closest("[data-im-mod-detail]");
      if (detailBtn) {
        const item = getManagedInstance();
        const mod = item && getManageSample(item).mods.find((m) => m.id === detailBtn.dataset.imModDetail);
        if (mod) showToast(`模组详情：${mod.name}（${mod.file} · ${mod.size} · ${mod.date}）`);
        return;
      }
      const locateBtn = e.target.closest("[data-im-mod-locate]");
      if (locateBtn) {
        showToast("原型提示：在资源管理器中定位该模组文件");
        return;
      }
      const delBtn = e.target.closest("[data-im-mod-del]");
      if (delBtn) {
        const item = getManagedInstance();
        if (!item) return;
        const sample = getManageSample(item);
        state.manageModSelected.delete(delBtn.dataset.imModDel);
        sample.mods = sample.mods.filter((m) => m.id !== delBtn.dataset.imModDel);
        renderManageLists(item);
        showToast("原型提示：已移除模组");
        return;
      }
      const toggleBtn = e.target.closest("[data-im-mod-toggle]");
      if (toggleBtn) {
        const item = getManagedInstance();
        if (!item) return;
        const mod = getManageSample(item).mods.find((m) => m.id === toggleBtn.dataset.imModToggle);
        if (mod) {
          mod.enabled = !mod.enabled;
          renderManageLists(item);
        }
        return;
      }
      const row = e.target.closest("[data-im-mod-row]");
      if (row) {
        const item = getManagedInstance();
        if (!item) return;
        const id = row.dataset.imModRow;
        const sample = getManageSample(item);
        const q = (state.manageModSearch || "").trim().toLowerCase();
        const visible = q
          ? sample.mods.filter((m) => m.name.toLowerCase().includes(q) || m.file.toLowerCase().includes(q))
          : sample.mods;

        if (e.shiftKey && state.manageModLastId) {
          const from = visible.findIndex((m) => m.id === state.manageModLastId);
          const to = visible.findIndex((m) => m.id === id);
          if (from >= 0 && to >= 0) {
            const target = !state.manageModSelected.has(id);
            const [lo, hi] = from < to ? [from, to] : [to, from];
            for (let i = lo; i <= hi; i++) {
              if (target) state.manageModSelected.add(visible[i].id);
              else state.manageModSelected.delete(visible[i].id);
            }
            state.manageModLastId = id;
            renderManageLists(item);
            return;
          }
        }
        if (state.manageModSelected.has(id)) state.manageModSelected.delete(id);
        else state.manageModSelected.add(id);
        state.manageModLastId = id;
        renderManageLists(item);
      }
    });

    $("#imModsSelectAllBtn")?.addEventListener("click", () => {
      const item = getManagedInstance();
      if (!item) return;
      const sample = getManageSample(item);
      const q = (state.manageModSearch || "").trim().toLowerCase();
      const visible = q
        ? sample.mods.filter((m) => m.name.toLowerCase().includes(q) || m.file.toLowerCase().includes(q))
        : sample.mods;
      const allSel = visible.length > 0 && visible.every((m) => state.manageModSelected.has(m.id));
      for (const m of visible) {
        if (allSel) state.manageModSelected.delete(m.id);
        else state.manageModSelected.add(m.id);
      }
      renderManageLists(item);
    });
    $("#imModsClearSelBtn")?.addEventListener("click", () => {
      state.manageModSelected.clear();
      state.manageModLastId = null;
      const item = getManagedInstance();
      if (item) renderManageLists(item);
    });
    $("#imModsEnableSelBtn")?.addEventListener("click", () => {
      const item = getManagedInstance();
      if (!item) return;
      for (const m of getManageSample(item).mods) {
        if (state.manageModSelected.has(m.id)) m.enabled = true;
      }
      renderManageLists(item);
      showToast("已启用选中模组");
    });
    $("#imModsDisableSelBtn")?.addEventListener("click", () => {
      const item = getManagedInstance();
      if (!item) return;
      for (const m of getManageSample(item).mods) {
        if (state.manageModSelected.has(m.id)) m.enabled = false;
      }
      renderManageLists(item);
      showToast("已禁用选中模组");
    });
    $("#imModsDeleteSelBtn")?.addEventListener("click", () => {
      const item = getManagedInstance();
      if (!item) return;
      const sample = getManageSample(item);
      const count = state.manageModSelected.size;
      sample.mods = sample.mods.filter((m) => !state.manageModSelected.has(m.id));
      state.manageModSelected.clear();
      state.manageModLastId = null;
      renderManageLists(item);
      showToast(`原型提示：已移除选中的 ${count} 个模组`);
    });
    window.addEventListener("keydown", (e) => {
      if (e.key === "Escape" && state.activePage === "instance_manage" && state.manageTab === "mods" && state.manageModSelected.size > 0) {
        state.manageModSelected.clear();
        state.manageModLastId = null;
        const item = getManagedInstance();
        if (item) renderManageLists(item);
      }
    });
    $("#imRpListCard")?.addEventListener("click", (e) => {
      const btn = e.target.closest("[data-im-rp-del]");
      if (!btn) return;
      const item = getManagedInstance();
      if (!item) return;
      const sample = getManageSample(item);
      sample.rps = sample.rps.filter((r) => r.id !== btn.dataset.imRpDel);
      renderManageLists(item);
      showToast("原型提示：已移除资源包");
    });
    $("#imWorldsListCard")?.addEventListener("click", (e) => {
      const btn = e.target.closest("[data-im-world-del]");
      if (!btn) return;
      const item = getManagedInstance();
      if (!item) return;
      const sample = getManageSample(item);
      sample.worlds = sample.worlds.filter((w) => w.id !== btn.dataset.imWorldDel);
      renderManageLists(item);
      showToast("原型提示：已移除世界存档");
    });
  }

  initHomeSkinRenderer();
  initInstanceManage();
  renderInstances();
  renderInstanceManage();
  renderHomeDock();
  renderHomeAccounts();
  renderDownloadPage();
  renderDownloadTasks();
  updateStudioChrome();
})();
