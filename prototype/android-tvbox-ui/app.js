/* =========================================================
   猫爪影视 · TVBox 风格 UI 原型
   状态 / 路由 / 渲染 / 交互（单 App Shell，hash 路由）
   ========================================================= */

/* ---------- 图标（内联 Lucide，离线可用） ---------- */
const ICO = {
  paw: '<circle cx="11" cy="4" r="2"/><circle cx="18" cy="8" r="2"/><circle cx="20" cy="16" r="2"/><path d="M9 10a5 5 0 0 1 5 5v3.5a3.5 3.5 0 0 1-6.84 1.045Q6.52 17.48 4.46 16.84A3.5 3.5 0 0 1 5.5 10Z"/>',
  home: '<path d="m3 9 9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/><polyline points="9 22 9 12 15 12 15 22"/>',
  tv: '<rect width="20" height="15" x="2" y="7" rx="2" ry="2"/><polyline points="17 2 12 7 7 2"/>',
  search: '<circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>',
  user: '<path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/>',
  settings: '<path d="M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z"/><circle cx="12" cy="12" r="3"/>',
  play: '<polygon points="6 3 20 12 6 21 6 3"/>',
  pause: '<rect x="14" y="4" width="4" height="16" rx="1"/><rect x="6" y="4" width="4" height="16" rx="1"/>',
  heart: '<path d="M19 14c1.49-1.46 3-3.21 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.76 0-3 .5-4.5 2-1.5-1.5-2.74-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.3 1.5 4.05 3 5.5l7 7Z"/>',
  star: '<polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2"/>',
  clock: '<circle cx="12" cy="12" r="10"/><polyline points="12 6 12 12 16 14"/>',
  download: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" x2="12" y1="15" y2="3"/>',
  plus: '<path d="M5 12h14"/><path d="M12 5v14"/>',
  refresh: '<path d="M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8"/><path d="M21 3v5h-5"/><path d="M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16"/><path d="M3 21v-5h5"/>',
  trash: '<path d="M3 6h18"/><path d="M19 6v14c0 1-1 2-2 2H7c-1 0-2-1-2-2V6"/><path d="M8 6V4c0-1 1-2 2-2h4c1 0 2 1 2 2v2"/><line x1="10" x2="10" y1="11" y2="17"/><line x1="14" x2="14" y1="11" y2="17"/>',
  x: '<path d="M18 6 6 18"/><path d="m6 6 12 12"/>',
  chevLeft: '<path d="m15 18-6-6 6-6"/>',
  chevRight: '<path d="m9 18 6-6-6-6"/>',
  chevDown: '<path d="m6 9 6 6 6-6"/>',
  chevUp: '<path d="m18 15-6-6-6 6"/>',
  arrowLeft: '<path d="m12 19-7-7 7-7"/><path d="M19 12H5"/>',
  skipBack: '<polygon points="19 20 9 12 19 4 19 20"/><line x1="5" x2="5" y1="19" y2="5"/>',
  skipForward: '<polygon points="5 4 15 12 5 20 5 4"/><line x1="19" x2="19" y1="5" y2="19"/>',
  maximize: '<path d="M8 3H5a2 2 0 0 0-2 2v3"/><path d="M21 8V5a2 2 0 0 0-2-2h-3"/><path d="M3 16v3a2 2 0 0 0 2 2h3"/><path d="M16 21h3a2 2 0 0 0 2-2v-3"/>',
  minimize: '<path d="M8 3v3a2 2 0 0 1-2 2H3"/><path d="M21 8h-3a2 2 0 0 1-2-2V3"/><path d="M3 16h3a2 2 0 0 1 2 2v3"/><path d="M16 21v-3a2 2 0 0 1 2-2h3"/>',
  volume: '<path d="M11 4.702a.705.705 0 0 0-1.203-.498L6.413 7.587A1.4 1.4 0 0 1 5.416 8H3a1 1 0 0 0-1 1v6a1 1 0 0 0 1 1h2.416a1.4 1.4 0 0 1 .997.413l3.383 3.384A.705.705 0 0 0 11 19.298z"/><path d="M16 9a5 5 0 0 1 0 6"/><path d="M19.364 18.364a9 9 0 0 0 0-12.728"/>',
  volumeX: '<path d="M11 4.702a.705.705 0 0 0-1.203-.498L6.413 7.587A1.4 1.4 0 0 1 5.416 8H3a1 1 0 0 0-1 1v6a1 1 0 0 0 1 1h2.416a1.4 1.4 0 0 1 .997.413l3.383 3.384A.705.705 0 0 0 11 19.298z"/><line x1="22" x2="16" y1="9" y2="15"/><line x1="16" x2="22" y1="9" y2="15"/>',
  listVideo: '<path d="M12 12H3"/><path d="M16 6H3"/><path d="M12 18H3"/><path d="m16 12 5 3-5 3v-6Z"/>',
  gauge: '<path d="m12 14 4-4"/><path d="M3.34 19a10 10 0 1 1 17.32 0"/>',
  cast: '<path d="M2 8V6a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-6"/><path d="M2 12a9 9 0 0 1 8 8"/><path d="M2 16a5 5 0 0 1 4 4"/><line x1="2" x2="2.01" y1="20" y2="20"/>',
  wifi: '<path d="M12 20h.01"/><path d="M2 8.82a15 15 0 0 1 20 0"/><path d="M5 12.859a10 10 0 0 1 14 0"/><path d="M8.5 16.429a5 5 0 0 1 7 0"/>',
  folder: '<path d="M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"/>',
  database: '<ellipse cx="12" cy="5" rx="9" ry="3"/><path d="M3 5V19A9 3 0 0 0 21 19V5"/><path d="M3 12A9 3 0 0 0 21 12"/>',
  hardDrive: '<line x1="22" x2="2" y1="12" y2="12"/><path d="M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z"/><line x1="6" x2="6.01" y1="16" y2="16"/><line x1="10" x2="10.01" y1="16" y2="16"/>',
  info: '<circle cx="12" cy="12" r="10"/><path d="M12 16v-4"/><path d="M12 8h.01"/>',
  bell: '<path d="M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9"/><path d="M10.3 21a1.94 1.94 0 0 0 3.4 0"/>',
  shield: '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/>',
  sparkles: '<path d="m12 3-1.912 5.813a2 2 0 0 1-1.275 1.275L3 12l5.813 1.912a2 2 0 0 1 1.275 1.275L12 21l1.912-5.813a2 2 0 0 1 1.275-1.275L21 12l-5.813-1.912a2 2 0 0 1-1.275-1.275L12 3Z"/><path d="M5 3v4"/><path d="M19 17v4"/><path d="M3 5h4"/><path d="M17 19h4"/>',
  more: '<circle cx="12" cy="12" r="1"/><circle cx="19" cy="12" r="1"/><circle cx="5" cy="12" r="1"/>',
  link: '<path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71"/><path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71"/>',
  sun: '<circle cx="12" cy="12" r="4"/><path d="M12 2v2"/><path d="M12 20v2"/><path d="m4.93 4.93 1.41 1.41"/><path d="m17.66 17.66 1.41 1.41"/><path d="M2 12h2"/><path d="M20 12h2"/><path d="m6.34 17.66-1.41 1.41"/><path d="m19.07 4.93-1.41 1.41"/>',
  moon: '<path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z"/>',
  globe: '<circle cx="12" cy="12" r="10"/><path d="M12 2a14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0-20"/><path d="M2 12h20"/>',
  signal: '<path d="M2 20h.01"/><path d="M7 20v-4"/><path d="M12 20v-8"/><path d="M17 20V8"/><path d="M22 4v16"/>',
  calendar: '<path d="M8 2v4"/><path d="M16 2v4"/><rect width="18" height="18" x="3" y="4" rx="2"/><path d="M3 10h18"/>',
  fileText: '<path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/><path d="M10 9H8"/><path d="M16 13H8"/><path d="M16 17H8"/>',
  filter: '<polygon points="22 3 2 3 10 12.46 10 19 14 21 14 12.46 22 3"/>',
  check: '<path d="M20 6 9 17l-5-5"/>',
  monitor: '<rect width="20" height="14" x="2" y="3" rx="2"/><line x1="8" x2="16" y1="21" y2="21"/><line x1="12" x2="12" y1="17" y2="21"/>',
  smartphone: '<rect width="14" height="20" x="5" y="2" rx="2" ry="2"/><path d="M12 18h.01"/>',
  history: '<path d="M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/><path d="M12 7v5l4 2"/>',
  subtitles: '<rect width="18" height="14" x="3" y="5" rx="2"/><path d="M7 15h4"/><path d="M15 15h2"/><path d="M7 11h2"/><path d="M13 11h4"/>',
  zap: '<polygon points="13 2 3 14 12 14 11 22 21 10 12 10 13 2"/>',
  film: '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M7 3v18"/><path d="M17 3v18"/><path d="M3 7.5h4"/><path d="M3 12h18"/><path d="M3 16.5h4"/><path d="M17 7.5h4"/><path d="M17 16.5h4"/>',
  bookmark: '<path d="m19 21-7-4-7 4V5a2 2 0 0 1 2-2h10a2 2 0 0 1 2 2z"/>',
  eye: '<path d="M2.062 12.348a1 1 0 0 1 0-.696 10.75 10.75 0 0 1 19.876 0 1 1 0 0 1 0 .696 10.75 10.75 0 0 1-19.876 0"/><circle cx="12" cy="12" r="3"/>',
  radio: '<path d="M4.9 19.1C1 15.2 1 8.8 4.9 4.9"/><path d="M7.8 16.2c-2.3-2.3-2.3-6.1 0-8.5"/><circle cx="12" cy="12" r="2"/><path d="M16.2 7.8c2.3 2.3 2.3 6.1 0 8.5"/><path d="M19.1 4.9C23 8.8 23 15.1 19.1 19"/>',
};

function ico(name, size = 18, solid = false) {
  const body = ICO[name] || '';
  const paint = solid
    ? 'fill="currentColor" stroke="none"'
    : 'fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"';
  return `<svg viewBox="0 0 24 24" width="${size}" height="${size}" ${paint} aria-hidden="true">${body}</svg>`;
}

/* ---------- 工具 ---------- */
const $ = (sel, el = document) => el.querySelector(sel);
const $$ = (sel, el = document) => Array.from(el.querySelectorAll(sel));
const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const pad2 = (n) => String(Math.floor(n)).padStart(2, '0');
const fmtTime = (sec) => {
  const s = Math.max(0, Math.floor(sec));
  return `${pad2(s / 3600)}:${pad2((s % 3600) / 60)}:${pad2(s % 60)}`.replace(/^00:/, '');
};
const movieById = (id) => MOVIES.find((m) => m.id === id) || MOVIES[0];
const store = {
  get(key, fallback) { try { const v = localStorage.getItem(key); return v ? JSON.parse(v) : fallback; } catch { return fallback; } },
  set(key, val) { try { localStorage.setItem(key, JSON.stringify(val)); } catch { /* ignore */ } },
};

/* ---------- 全局状态 ---------- */
const state = {
  orientation: 'portrait',
  page: 'home',
  nav: 'home',
  category: '全部',
  query: '',
  searchLoading: false,
  searchResults: null,
  searchSites: [],
  detailId: 'm1',
  lineIndex: 0,
  episodeIndex: 0,
  descOpen: false,
  favorites: new Set(store.get('cc-favs', FAVORITES)),
  searchHistory: store.get('cc-search-history', ['风起长安', '机械之心', '极夜追凶']),
  settings: Object.assign({}, DEFAULT_SETTINGS, store.get('cc-settings', {})),
  subs: SUBSCRIPTIONS.map((s) => ({ ...s })),
  libraryTab: 'history',
  liveGroup: LIVE_GROUPS[0].name,
  liveChannel: LIVE_GROUPS[0].channels[0].name,
  player: {
    id: null, lineIndex: 0, epIndex: 0, playing: true, progress: 0.12,
    speed: '1.0x', danmaku: true, muted: false, controls: true, drawer: false,
  },
};

let currentKey = '';
let ticker = null;
let searchTimer = null;
let toastTimer = null;
let sheetApi = null;

const app = document.getElementById('app');
const view = document.getElementById('view');
const appbar = document.getElementById('appbar');
const overlay = document.getElementById('overlay');
const toastEl = document.getElementById('toast');
const device = document.getElementById('device');

/* ---------- 主题 / 方向 ---------- */
function hexToRgb(hex) {
  const h = hex.replace('#', '');
  const n = parseInt(h.length === 3 ? h.split('').map((c) => c + c).join('') : h, 16);
  return [n >> 16 & 255, n >> 8 & 255, n & 255];
}
function mix(hex, ratio) {
  const [r, g, b] = hexToRgb(hex);
  const m = (c) => Math.round(c + (255 - c) * ratio);
  return `rgb(${m(r)}, ${m(g)}, ${m(b)})`;
}
function applyAccent(hex) {
  const root = document.documentElement.style;
  const [r, g, b] = hexToRgb(hex);
  root.setProperty('--accent', hex);
  root.setProperty('--accent-2', mix(hex, 0.42));
  root.setProperty('--accent-soft', `rgba(${r}, ${g}, ${b}, 0.14)`);
  root.setProperty('--accent-line', `rgba(${r}, ${g}, ${b}, 0.40)`);
  state.settings.accent = hex;
  store.set('cc-settings', state.settings);
}

function isLandscapeLayout() {
  return state.orientation === 'landscape' || (state.orientation === 'auto' && device.clientWidth > 700);
}
function updateLayout() {
  app.classList.toggle('layout-landscape', isLandscapeLayout());
}
function setOrientation(mode) {
  state.orientation = mode;
  device.classList.remove('portrait', 'landscape', 'auto');
  device.classList.add(mode);
  $$('.seg-btn').forEach((b) => b.classList.toggle('active', b.dataset.orient === mode));
  updateLayout();
}

/* ---------- 路由 ---------- */
const ROUTES = ['home', 'live', 'search', 'library', 'detail', 'player', 'settings', 'sources'];
function parseHash() {
  const raw = location.hash.replace(/^#\/?/, '');
  const [page, id] = raw.split('/');
  return { page: ROUTES.includes(page) ? page : 'home', id: id || null };
}
function go(hash) {
  if (location.hash === hash) render();
  else location.hash = hash;
}

/* ---------- 渲染入口 ---------- */
function render() {
  const route = parseHash();
  const key = route.page + '/' + (route.id || '');

  if (route.page !== 'player' && state.page === 'player') stopTicker();

  state.page = route.page;
  if (['home', 'live', 'search', 'library'].includes(route.page)) state.nav = route.page;
  if (['settings', 'sources'].includes(route.page)) state.nav = 'library';

  if (route.page === 'detail') {
    state.detailId = route.id || state.detailId;
  }
  if (route.page === 'player') ensurePlayer(route.id);

  app.classList.toggle('player-mode', route.page === 'player');
  app.dataset.page = route.page;
  updateLayout();
  updateNav();
  appbar.innerHTML = renderAppbar(route);
  view.innerHTML = renderPage(route);

  if (key !== currentKey) view.scrollTop = 0;
  currentKey = key;

  if (route.page === 'player') {
    startTicker();
    updateSeekUI();
  } else {
    stopTicker();
  }
}

function updateNav() {
  const active = state.nav;
  $$('[data-nav]').forEach((el) => el.classList.toggle('active', el.dataset.nav === active));
}

/* ---------- 标题栏 ---------- */
function renderAppbar(route) {
  const back = `<button class="icon-btn" data-action="back" aria-label="返回">${ico('arrowLeft')}</button>`;
  const title = (t, sub) => `<div class="appbar-title"><h1>${esc(t)}</h1><p>${esc(sub)}</p></div>`;

  switch (route.page) {
    case 'home':
      return `${`<div class="appbar-brand"><span class="paw-badge">${ico('paw', 18)}</span><div class="appbar-title"><h1>猫爪影视</h1><p>MULTI-SOURCE STREAMING</p></div></div>`}
        <div class="appbar-spacer"></div>
        <div class="appbar-actions">
          <button class="icon-btn" data-action="go-search" aria-label="搜索">${ico('search')}</button>
          <button class="icon-btn" data-action="cast" aria-label="投屏">${ico('cast')}</button>
        </div>`;
    case 'live':
      return `${title('直播', 'LIVE · 6 组频道')}<div class="appbar-spacer"></div>
        <div class="appbar-actions">
          <button class="icon-btn" data-action="go-search" aria-label="搜索">${ico('search')}</button>
          <button class="icon-btn" data-action="refresh-live" aria-label="刷新">${ico('refresh')}</button>
        </div>`;
    case 'search':
      return `${title('搜索', 'SEARCH ACROSS SOURCES')}<div class="appbar-spacer"></div>
        <div class="appbar-actions"><button class="icon-btn" data-action="toggle-source-filter" aria-label="筛选">${ico('filter')}</button></div>`;
    case 'library':
      return `${title('我的', 'LIBRARY & ACCOUNT')}<div class="appbar-spacer"></div>
        <div class="appbar-actions"><button class="icon-btn" data-action="open-settings" aria-label="设置">${ico('settings')}</button></div>`;
    case 'detail': {
      const m = movieById(state.detailId);
      return `${back}${title(m.title, 'DETAIL · ' + m.year + ' · ' + m.category)}
        <div class="appbar-spacer"></div>
        <div class="appbar-actions">
          <button class="icon-btn" data-action="share" aria-label="分享">${ico('link')}</button>
          <button class="icon-btn" data-action="more-detail" aria-label="更多">${ico('more')}</button>
        </div>`;
    }
    case 'settings':
      return `${back}${title('设置', 'SETTINGS')}`;
    case 'sources':
      return `${back}${title('源配置', 'SUBSCRIPTIONS')}<div class="appbar-spacer"></div>
        <div class="appbar-actions"><button class="icon-btn" data-action="focus-source" aria-label="添加源">${ico('plus')}</button></div>`;
    case 'player':
    default:
      return '';
  }
}

/* ---------- 页面分发 ---------- */
function renderPage(route) {
  switch (route.page) {
    case 'home': return renderHome();
    case 'live': return renderLive();
    case 'search': return renderSearch();
    case 'library': return renderLibrary();
    case 'detail': return renderDetail();
    case 'player': return renderPlayer();
    case 'settings': return renderSettings();
    case 'sources': return renderSources();
    default: return renderHome();
  }
}

/* ---------- 首页 ---------- */
function renderHome() {
  const featured = MOVIES[0];
  const list = state.category === '全部' ? MOVIES : MOVIES.filter((m) => m.category === state.category);
  const resume = HISTORY.map((h) => ({ h, m: movieById(h.movieId) }));
  const ranked = [...MOVIES].sort((a, b) => b.score - a.score).slice(0, 6);
  const updates = MOVIES.filter((m) => /更新|全|第/.test(m.remarks)).slice(0, 5);

  const chips = HOME_CATEGORIES.map((c) => {
    const count = c === '全部' ? MOVIES.length : MOVIES.filter((m) => m.category === c).length;
    return `<button class="chip ${state.category === c ? 'active' : ''}" data-action="set-category" data-cat="${c}">${c}<span class="count">${count}</span></button>`;
  }).join('');

  const resumeCards = resume.map(({ h, m }, i) => `
    <div class="resume-card" data-action="resume" data-id="${m.id}" data-ep="${h.ep}" data-progress="${h.progress}" style="--i:${i}">
      <div class="resume-thumb">
        <img src="${m.backdrop}" alt="${esc(m.title)}" loading="lazy">
        <span class="resume-play">${ico('play', 14, true)}</span>
      </div>
      <div class="resume-info">
        <div class="t">${esc(m.title)}</div>
        <div class="s"><span>${esc(m.lines[0].episodes[h.ep]?.name || '正片')}</span><span>已看 ${Math.round(h.progress * 100)}%</span></div>
        <div class="resume-bar"><i style="width:${Math.round(h.progress * 100)}%"></i></div>
      </div>
    </div>`).join('');

  const grid = list.map((m, i) => posterCard(m, i)).join('');

  const rankItems = ranked.map((m, i) => `
    <div class="rank-item" data-action="open-detail" data-id="${m.id}">
      <span class="rank-no">${i + 1}</span>
      <span class="rank-thumb"><img src="${m.poster}" alt="" loading="lazy"></span>
      <span class="rank-info"><span class="t">${esc(m.title)}</span><span class="m">${esc(m.category)} · ${esc(m.remarks)}</span></span>
      <span class="rank-score">${m.score.toFixed(1)}</span>
    </div>`).join('');

  const updateItems = updates.map((m) => `
    <div class="update-item" data-action="open-detail" data-id="${m.id}">
      <span class="update-dot"></span>
      <div class="update-info"><div class="t">${esc(m.title)}</div><div class="m">${esc(m.remarks)} · ${esc(m.year)}</div></div>
    </div>`).join('');

  return `
  <div class="page home">
    <div class="home-main">
      <section class="hero" data-action="open-detail" data-id="${featured.id}" style="--i:0">
        <img src="${featured.backdrop}" alt="${esc(featured.title)}">
        <div class="hero-rank"><b>TOP 1</b><span>本周热播</span></div>
        <div class="hero-content">
          <div class="hero-kicker">CATCLAW PICK · 今日推荐</div>
          <h1>${esc(featured.title)}</h1>
          <div class="hero-meta">
            <span class="hero-score">${featured.score.toFixed(1)}</span>
            <span class="dot"></span><span>${featured.year}</span>
            <span class="dot"></span><span>${esc(featured.area)}</span>
            <span class="dot"></span><span>${esc(featured.category)}</span>
            ${featured.tags.map((t) => `<span class="badge badge-accent">${esc(t)}</span>`).join('')}
          </div>
          <p class="hero-desc">${esc(featured.description)}</p>
          <div class="hero-actions">
            <button class="btn btn-primary" data-action="play-featured" data-id="${featured.id}">${ico('play', 15, true)}立即播放</button>
            <button class="btn btn-ghost" data-action="open-detail" data-id="${featured.id}">详情</button>
          </div>
        </div>
      </section>

      <section class="section" style="--i:1">
        <div class="section-head"><h2>继续观看</h2><span class="kicker">CONTINUE</span>
          <button class="more" data-action="go-library">全部${ico('chevRight', 14)}</button></div>
        <div class="hscroll">${resumeCards}</div>
      </section>

      <section class="section" style="--i:2">
        <div class="section-head"><h2>片库</h2><span class="kicker">LIBRARY</span>
          <button class="more" data-action="go-search">搜索${ico('search', 13)}</button></div>
        <div class="chip-row">${chips}</div>
        <div class="poster-grid stagger" style="margin-top:2px">${grid}</div>
      </section>
    </div>

    <aside class="home-side">
      <section class="rank-card" style="--i:2">
        <div class="rank-head"><h2>热播榜</h2><span>TRENDING NOW</span></div>
        ${rankItems}
      </section>
      <section class="rank-card" style="--i:3">
        <div class="rank-head"><h2>最近更新</h2><span>NEW EPISODES</span></div>
        ${updateItems}
      </section>
    </aside>
  </div>`;
}

function posterCard(m, i = 0) {
  const fav = state.favorites.has(m.id);
  return `
  <div class="poster-card" data-action="open-detail" data-id="${m.id}" style="--i:${i}">
    <div class="poster">
      <img src="${m.poster}" alt="${esc(m.title)}" loading="lazy">
      <div class="poster-top">
        <span class="poster-score">${m.score.toFixed(1)}</span>
        ${fav ? `<span class="poster-flag">收藏</span>` : ''}
      </div>
      <div class="poster-meta">
        <div class="name">${esc(m.title)}</div>
        <div class="sub">${esc(m.remarks)} · ${esc(m.year)}</div>
      </div>
    </div>
  </div>`;
}

/* ---------- 搜索 ---------- */
function renderSearch() {
  return `
  <div class="page search-page">
    <div class="search-box">
      ${ico('search', 18)}
      <input id="search-input" type="search" placeholder="搜索影片、演员、站点…" value="${esc(state.query)}" autocomplete="off">
      ${state.query ? `<button class="search-clear" data-action="clear-search" aria-label="清空">${ico('x', 13)}</button>` : ''}
    </div>
    <div id="search-dynamic">${renderSearchDynamic()}</div>
  </div>`;
}

function renderSearchDynamic() {
  if (!state.query.trim()) {
    const hot = HOT_SEARCHES.map((q, i) => `<button class="hot-tag" data-action="quick-search" data-q="${esc(q)}"><span class="idx">${String(i + 1).padStart(2, '0')}</span>${esc(q)}</button>`).join('');
    const hist = state.searchHistory.map((q) => `
      <span class="history-tag">${esc(q)}
        <button class="x" data-action="remove-search-history" data-q="${esc(q)}" aria-label="删除">${ico('x', 11)}</button>
      </span>`).join('');
    return `
      <div class="search-block">
        <div class="head"><h3>热门搜索</h3><span class="kicker" style="margin-left:auto">TRENDING</span></div>
        <div class="hot-tags">${hot}</div>
      </div>
      <div class="search-block">
        <div class="head"><h3>搜索历史</h3>
          ${state.searchHistory.length ? `<button data-action="clear-search-history">${ico('trash', 12)}清空</button>` : ''}</div>
        ${state.searchHistory.length ? `<div class="history-tags">${hist}</div>` : `<div class="empty" style="padding:22px 0"><p>还没有搜索记录</p></div>`}
      </div>
      <div class="search-block">
        <div class="head"><h3>可搜索站点</h3><span class="kicker" style="margin-left:auto">${SITE_NAMES.length} SOURCES</span></div>
        <div class="search-sites">${SITE_NAMES.slice(0, 8).map((s, i) => `<span class="site-pill ${i === 0 ? 'active' : ''}">${esc(s)}</span>`).join('')}</div>
      </div>`;
  }

  if (state.searchLoading) {
    return `
      <div class="search-summary">正在跨源检索 <b>“${esc(state.query)}”</b>…</div>
      <div class="search-skeleton">
        ${Array.from({ length: 5 }).map(() => `
          <div class="row-card" style="pointer-events:none">
            <div class="row-thumb skeleton"></div>
            <div class="row-main" style="gap:7px"><div class="skeleton" style="height:12px;width:55%"></div><div class="skeleton" style="height:10px;width:75%"></div><div class="skeleton" style="height:10px;width:40%"></div></div>
          </div>`).join('')}
      </div>`;
  }

  const items = state.searchResults || [];
  if (!items.length) {
    return `<div class="empty" style="padding-top:56px">
      <div class="ico">${ico('search', 22)}</div>
      <h3>没有找到 “${esc(state.query)}”</h3>
      <p>换个关键词，或检查源配置里是否启用了对应站点</p>
    </div>`;
  }

  const sites = [...new Set(items.map((i) => i.siteName).filter(Boolean))];
  const rows = items.map((m, i) => `
    <div class="row-card" data-action="open-search-result" data-id="${m.id}" data-q="${esc(m.title)}" style="--i:${i}">
      <div class="row-thumb"><img src="${m.poster}" alt="" loading="lazy"></div>
      <div class="row-main">
        <div class="t">${esc(m.title)}</div>
        <div class="m">${esc(m.year)} · ${esc(m.area)} · ${esc(m.category)} · ${esc(m.remarks)}</div>
        <div class="d">${esc(m.description)}</div>
      </div>
      <div class="row-side">
        <span class="badge badge-ghost">${esc(m.siteName || '猫爪源')}</span>
        <span class="row-side-score" style="font-family:var(--mono);color:var(--accent-2);font-size:12px;font-weight:700">${m.score.toFixed(1)}</span>
      </div>
    </div>`).join('');

  return `
    <div class="search-summary">找到 <b>${items.length}</b> 个结果 · 来自 <b>${sites.length || 1}</b> 个站点</div>
    <div class="search-sites">${sites.map((s) => `<span class="site-pill">${esc(s)}</span>`).join('')}</div>
    <div style="margin-top:4px">${rows}</div>`;
}

function runSearch(q, addHistory = true) {
  state.query = q;
  state.searchLoading = true;
  const input = $('#search-input');
  if (input) input.value = q;
  syncSearchClear();
  renderSearchDynamicIntoDom();
  clearTimeout(searchTimer);
  searchTimer = setTimeout(async () => {
    const res = await API.search(q);
    if (state.page !== 'search' || state.query !== q) return;
    state.searchResults = res.items;
    state.searchLoading = false;
    if (addHistory && q.trim()) {
      state.searchHistory = [q.trim(), ...state.searchHistory.filter((x) => x !== q.trim())].slice(0, 8);
      store.set('cc-search-history', state.searchHistory);
    }
    renderSearchDynamicIntoDom();
  }, 360);
}

function renderSearchDynamicIntoDom() {
  const host = $('#search-dynamic');
  if (host) host.innerHTML = renderSearchDynamic();
}

function syncSearchClear() {
  const box = $('.search-box');
  if (!box) return;
  const clear = $('.search-clear', box);
  if (state.query && !clear) {
    const btn = document.createElement('button');
    btn.className = 'search-clear';
    btn.dataset.action = 'clear-search';
    btn.setAttribute('aria-label', '清空');
    btn.innerHTML = ico('x', 13);
    box.appendChild(btn);
  } else if (!state.query && clear) {
    clear.remove();
  }
}

function onSearchInput(value) {
  clearTimeout(searchTimer);
  state.query = value;
  syncSearchClear();
  if (!value.trim()) {
    state.searchResults = null;
    state.searchLoading = false;
    renderSearchDynamicIntoDom();
    return;
  }
  runSearch(value, false);
}

/* ---------- 详情 ---------- */
function renderDetail() {
  const m = movieById(state.detailId);
  if (state.lineIndex >= m.lines.length) state.lineIndex = 0;
  const line = m.lines[state.lineIndex];
  if (state.episodeIndex >= line.episodes.length) state.episodeIndex = 0;
  const fav = state.favorites.has(m.id);

  const tags = [...new Set(['4K', m.category, m.area, m.year, ...m.tags])].map((t) => `<span class="badge badge-ghost">${esc(t)}</span>`).join('');
  const stars = Array.from({ length: 5 }).map((_, i) => `<span style="opacity:${i < Math.round(m.score / 2) ? 1 : 0.25}">${ico('star', 11, true)}</span>`).join('');

  const episodes = line.episodes.map((e, i) => `
    <button class="episode ${i === state.episodeIndex ? 'active' : ''}" data-action="set-episode" data-index="${i}">
      ${esc(e.name.replace(/^第0?/, '').replace(/集$|期$/, ''))}
    </button>`).join('');

  const lines = m.lines.map((l, i) => `
    <button class="line-tab ${i === state.lineIndex ? 'active' : ''}" data-action="set-line" data-index="${i}">
      ${esc(l.name)}<span class="n">${l.episodes.length}</span>
    </button>`).join('');

  const related = MOVIES.filter((x) => x.id !== m.id).slice(0, 6).map((x, i) => posterCard(x, i)).join('');

  return `
  <div class="page detail-page">
    <div class="detail-head" style="background-image:linear-gradient(180deg, rgba(7,8,12,.1), rgba(7,8,12,.55)), url('${m.backdrop}')">
      <div class="detail-info">
        <div class="detail-poster"><img src="${m.poster}" alt="${esc(m.title)}"></div>
        <div class="detail-text">
          <h1>${esc(m.title)}</h1>
          <div class="detail-tags">${tags}</div>
          <div class="detail-score">
            <span class="num">${m.score.toFixed(1)}</span>
            <span class="stars">${stars}</span>
            <span class="lbl">猫爪评分</span>
          </div>
          <div class="detail-meta-line">${esc(m.remarks)} · ${esc(m.year)} · ${esc(m.area)} · ${esc(m.category)}</div>
        </div>
      </div>
      <div class="detail-actions">
        <button class="btn btn-primary" data-action="play-detail">${ico('play', 16, true)}播放 · ${esc(line.episodes[state.episodeIndex].name)}</button>
        <button class="btn btn-ghost ${fav ? 'on' : ''}" data-action="toggle-fav" data-id="${m.id}" aria-label="收藏">${ico('heart', 18, fav)}</button>
        <button class="btn btn-ghost" data-action="share" aria-label="分享">${ico('link', 18)}</button>
      </div>
    </div>

    <p class="detail-desc ${state.descOpen ? 'open' : ''}">${esc(m.description)}</p>
    <button class="desc-toggle ${state.descOpen ? 'open' : ''}" data-action="toggle-desc">${state.descOpen ? '收起' : '展开全部'}${ico('chevDown', 13)}</button>

    <div class="detail-body">
      <section class="section">
        <div class="section-head"><h2>播放列表</h2><span class="kicker">EPISODES</span>
          <span class="more" style="pointer-events:none">${esc(line.name)} · 共 ${line.episodes.length} 集</span></div>
        <div class="line-tabs">${lines}</div>
        <div class="episode-grid">${episodes}</div>
      </section>

      <section class="section">
        <div class="section-head"><h2>相关推荐</h2><span class="kicker">MORE LIKE THIS</span></div>
        <div class="poster-grid">${related}</div>
      </section>
    </div>
  </div>`;
}

/* ---------- 播放页 ---------- */
function ensurePlayer(id) {
  const pid = id || state.player.id || state.detailId;
  if (state.player.id !== pid) {
    state.player.id = pid;
    state.player.progress = 0.12;
    state.player.playing = true;
    state.player.drawer = false;
  }
  const m = movieById(pid);
  if (state.player.lineIndex >= m.lines.length) state.player.lineIndex = 0;
  const line = m.lines[state.player.lineIndex];
  if (state.player.epIndex >= line.episodes.length) state.player.epIndex = 0;
}

function startPlayback(id, lineIndex, epIndex, progress) {
  const m = movieById(id);
  if (lineIndex >= m.lines.length) lineIndex = 0;
  if (epIndex >= m.lines[lineIndex].episodes.length) epIndex = 0;
  state.player.id = id;
  state.player.lineIndex = lineIndex;
  state.player.epIndex = epIndex;
  state.player.progress = progress == null ? 0.02 : progress;
  state.player.playing = true;
  state.player.drawer = false;
  state.detailId = id;
  state.lineIndex = lineIndex;
  state.episodeIndex = epIndex;
  go(`#/player/${id}`);
}

function playerDuration(m) {
  return Math.max(60, (m.duration || 120) * 60);
}
function episodeName(m) {
  const line = m.lines[state.player.lineIndex] || m.lines[0];
  return (line.episodes[state.player.epIndex] || { name: '正片' }).name;
}

function renderPlayer() {
  const p = state.player;
  const m = movieById(p.id || state.detailId);
  const line = m.lines[p.lineIndex];
  const total = playerDuration(m);
  const cur = total * p.progress;
  const showDanmaku = state.settings.danmaku && p.danmaku;
  const travel = -Math.round((device.clientWidth || 390) + 260);

  const dm = showDanmaku ? DANMAKU.map((t, i) => {
    const top = 10 + ((i * 37) % 52);
    const dur = 9 + (i % 5) * 1.6;
    const delay = -(i * 1.35);
    return `<span class="danmaku-item" style="top:${top}%;animation-duration:${dur}s;animation-delay:${delay}s;--travel:${travel}px;opacity:${0.55 + (i % 3) * 0.15}">${esc(t)}</span>`;
  }).join('') : '';

  const episodes = line.episodes.map((e, i) => `
    <button class="episode ${i === p.epIndex ? 'active' : ''}" data-action="select-episode" data-index="${i}">
      ${esc(e.name.replace(/^第0?/, '').replace(/集$|期$/, ''))}
    </button>`).join('');

  return `
  <div class="player ${p.controls ? '' : 'controls-hidden'}" id="player-root">
    <div class="player-stage" data-action="toggle-controls">
      <img class="art" src="${m.backdrop}" alt="">
      <div class="danmaku-layer" style="${showDanmaku ? '' : 'display:none'}">${dm}</div>
      <div class="player-mid" style="${p.playing ? 'opacity:0;pointer-events:none' : ''}">
        <button class="player-bigplay" data-action="toggle-play" aria-label="播放">${ico('play', 27, true)}</button>
        <div class="player-ep-label"><b>${esc(m.title)}</b> · ${esc(episodeName(m))}</div>
      </div>
    </div>

    <div class="player-ui">
      <div class="player-top">
        <button class="icon-btn" data-action="player-back" aria-label="返回">${ico('arrowLeft')}</button>
        <div class="player-title">
          <h2>${esc(m.title)}</h2>
          <p>${esc(line.name)} · ${esc(episodeName(m))} · ${esc(m.year)} · ${esc(m.area)}</p>
        </div>
        <button class="icon-btn" data-action="cast" aria-label="投屏">${ico('cast')}</button>
        <button class="icon-btn" data-action="more-player" aria-label="更多">${ico('more')}</button>
      </div>

      <div class="player-bottom">
        <div class="player-progress">
          <span class="time" id="cur-time">${fmtTime(cur)}</span>
          <input id="seek" class="seek" type="range" min="0" max="1000" value="${Math.round(p.progress * 1000)}" style="--p:${(p.progress * 100).toFixed(2)}%">
          <span class="time r" id="left-time">-${fmtTime(total - cur)}</span>
        </div>
        <div class="player-controls">
          <button class="pc" data-action="prev-ep" aria-label="上一集">${ico('skipBack')}</button>
          <button class="pc pc-main" data-action="toggle-play" aria-label="${p.playing ? '暂停' : '播放'}">${ico(p.playing ? 'pause' : 'play', 20, true)}</button>
          <button class="pc" data-action="next-ep" aria-label="下一集">${ico('skipForward')}</button>
          <button class="pc" data-action="mute" aria-label="静音">${ico(p.muted ? 'volumeX' : 'volume')}</button>
          <div class="spacer"></div>
          <button class="pc ${showDanmaku ? 'on' : ''}" data-action="toggle-danmaku" aria-label="弹幕">${ico('subtitles')}</button>
          <button class="pc" data-action="open-speed" id="speed-label" aria-label="倍速">${p.speed}</button>
          <button class="pc" data-action="toggle-drawer" aria-label="选集">${ico('listVideo')}<span>选集</span></button>
          <button class="pc" data-action="fullscreen" aria-label="全屏">${ico(isLandscapeLayout() ? 'minimize' : 'maximize')}</button>
        </div>
      </div>
    </div>

    <div class="player-ep-drawer ${p.drawer ? 'open' : ''}" id="ep-drawer">
      <div class="drawer-head">
        <h3>选集</h3><span>${esc(line.name)} · 共 ${line.episodes.length} 集</span>
        <button class="icon-btn" data-action="toggle-drawer" aria-label="关闭">${ico('x')}</button>
      </div>
      <div class="drawer-body"><div class="episode-grid">${episodes}</div></div>
    </div>
  </div>`;
}

function updateSeekUI() {
  const p = state.player;
  const m = movieById(p.id || state.detailId);
  const total = playerDuration(m);
  const seek = document.getElementById('seek');
  if (!seek) return;
  seek.value = Math.round(p.progress * 1000);
  seek.style.setProperty('--p', (p.progress * 100).toFixed(2) + '%');
  const cur = document.getElementById('cur-time');
  const left = document.getElementById('left-time');
  if (cur) cur.textContent = fmtTime(total * p.progress);
  if (left) left.textContent = '-' + fmtTime(total * (1 - p.progress));
}

function startTicker() {
  if (ticker) return;
  ticker = setInterval(() => {
    if (state.page !== 'player') return;
    const p = state.player;
    if (!p.playing) return;
    const m = movieById(p.id || state.detailId);
    const total = playerDuration(m);
    p.progress += 10 / total; // 演示节奏：每秒推进 10 秒正片
    if (p.progress >= 1) { p.progress = 1; nextEpisode(); return; }
    updateSeekUI();
  }, 1000);
}
function stopTicker() { if (ticker) { clearInterval(ticker); ticker = null; } }

function nextEpisode() {
  const m = movieById(state.player.id);
  const line = m.lines[state.player.lineIndex];
  if (state.player.epIndex < line.episodes.length - 1) {
    state.player.epIndex += 1;
    state.player.progress = 0.02;
    if (!state.settings.autoNext) state.player.playing = false;
  } else {
    state.player.playing = false;
    state.player.progress = 1;
    toast('已经是最后一集了');
  }
  state.episodeIndex = state.player.epIndex;
  render();
}

/* ---------- 直播 ---------- */
function liveChannels() {
  return (LIVE_GROUPS.find((g) => g.name === state.liveGroup) || LIVE_GROUPS[0]).channels;
}
function liveBg() {
  const map = { 影视: BACKDROPS.m2, 卫视: BACKDROPS.m9, 体育: BACKDROPS.m10 };
  return map[state.liveGroup] || BACKDROPS.m1;
}

function renderLive() {
  const groups = LIVE_GROUPS.map((g) => `<button class="chip ${g.name === state.liveGroup ? 'active' : ''}" data-action="live-group" data-group="${esc(g.name)}">${esc(g.name)}<span class="count">${g.channels.length}</span></button>`).join('');
  const channels = liveChannels();
  const current = channels.find((c) => c.name === state.liveChannel) || channels[0];

  const list = channels.map((c) => `
    <div class="channel-row ${c.name === current.name ? 'active' : ''}" data-action="live-channel" data-name="${esc(c.name)}">
      <div class="channel-logo">${esc(c.name.slice(0, 4))}</div>
      <div class="channel-info">
        <div class="n">${esc(c.name)}${c.name === current.name ? `<span class="badge badge-live">LIVE</span>` : ''}</div>
        <div class="now">${esc(c.now)}</div>
        <div class="p"><i style="width:${Math.round(c.progress * 100)}%"></i></div>
      </div>
      <button class="channel-play" aria-label="播放">${ico('play', 13, true)}</button>
    </div>`).join('');

  return `
  <div class="page live-page">
    <div class="live-preview" data-action="live-fullscreen">
      <img src="${liveBg()}" alt="">
      <span class="sig badge badge-live">LIVE</span>
      <div class="live-preview-content">
        <div class="now">${ico('signal', 12)} 正在播放 · ${esc(state.liveGroup)}</div>
        <h2>${esc(current.name)}</h2>
        <p>${esc(current.now)} · 已播 ${Math.round(current.progress * 100)}%</p>
      </div>
      <button class="live-play" aria-label="全屏播放">${ico('play', 17, true)}</button>
    </div>

    <div class="live-side">
      <div class="live-groups"><div class="chip-row">${groups}</div></div>
      <div class="channel-list">${list}</div>
    </div>
  </div>`;
}

/* ---------- 我的 ---------- */
function renderLibrary() {
  const tabs = [['history', '继续观看'], ['favorites', '收藏'], ['downloads', '下载']];
  const seg = tabs.map(([k, label]) => `<button class="${state.libraryTab === k ? 'active' : ''}" data-action="lib-tab" data-tab="${k}">${label}</button>`).join('');

  let body = '';
  if (state.libraryTab === 'history') {
    body = HISTORY.map((h, i) => {
      const m = movieById(h.movieId);
      return `
      <div class="row-card" data-action="resume" data-id="${m.id}" data-ep="${h.ep}" data-progress="${h.progress}" style="--i:${i}">
        <div class="row-thumb wide"><img src="${m.backdrop}" alt="" loading="lazy"></div>
        <div class="row-main">
          <div class="t">${esc(m.title)}</div>
          <div class="m">${esc(m.lines[0].episodes[h.ep]?.name || '正片')} · ${esc(h.updated)}</div>
          <div class="row-progress"><i style="width:${Math.round(h.progress * 100)}%"></i></div>
        </div>
        <div class="row-side"><span class="badge badge-ghost">${Math.round(h.progress * 100)}%</span><span style="color:var(--accent);font-size:11px">续播</span></div>
      </div>`;
    }).join('');
  } else if (state.libraryTab === 'favorites') {
    const favs = [...state.favorites];
    body = favs.length
      ? `<div class="poster-grid">${favs.map((id) => posterCard(movieById(id), 0)).join('')}</div>`
      : emptyState('heart', '还没有收藏', '在详情页点击心形按钮收藏影片');
  } else {
    body = DOWNLOADS.map((d, i) => {
      const m = movieById(d.movieId);
      const done = d.status === 'done';
      return `
      <div class="row-card" data-action="open-download" data-id="${m.id}" style="--i:${i}">
        <div class="row-thumb"><img src="${m.poster}" alt="" loading="lazy"></div>
        <div class="row-main">
          <div class="t">${esc(m.title)}</div>
          <div class="m">${esc(m.lines[0].episodes[d.ep]?.name || '正片')} · ${esc(d.size)}</div>
          <div class="row-progress"><i style="width:${Math.round(d.progress * 100)}%;${done ? 'background:var(--success)' : ''}"></i></div>
        </div>
        <div class="row-side">
          <span class="badge ${done ? 'badge-ghost' : 'badge-accent'}">${done ? '已完成' : Math.round(d.progress * 100) + '%'}</span>
          <span style="font-size:10px;color:var(--text-dim)">${esc(d.speed)}</span>
        </div>
      </div>`;
    }).join('');
  }

  return `
  <div class="page library-page">
    <div class="profile-card">
      <div class="avatar">${ico('paw', 27)}</div>
      <div class="profile-info">
        <h2>猫爪用户</h2>
        <p><span class="dot"></span>Xiaomi M2011K2C · Android 14</p>
        <p style="margin-top:3px">当前源：${esc((state.subs.find((s) => s.current) || state.subs[0])?.name || '未配置')}</p>
      </div>
      <button class="icon-btn" data-action="open-settings" aria-label="设置">${ico('settings')}</button>
    </div>

    <div class="stats">
      <div class="stat"><b>${state.favorites.size}</b><span>收藏</span></div>
      <div class="stat"><b>${HISTORY.length}</b><span>观看记录</span></div>
      <div class="stat"><b>${DOWNLOADS.length}</b><span>下载任务</span></div>
    </div>

    <div class="quick-grid">
      <button class="quick" data-action="open-sources"><span class="qi">${ico('database', 16)}</span>源配置</button>
      <button class="quick" data-action="open-settings"><span class="qi">${ico('settings', 16)}</span>设置</button>
      <button class="quick" data-action="open-local"><span class="qi">${ico('folder', 16)}</span>本地媒体</button>
      <button class="quick" data-action="open-about"><span class="qi">${ico('info', 16)}</span>关于</button>
    </div>

    <div class="segmented">${seg}</div>
    <div class="lib-list">${body}</div>
  </div>`;
}

function emptyState(icon, title, text) {
  return `<div class="empty"><div class="ico">${ico(icon, 22)}</div><h3>${esc(title)}</h3><p>${esc(text)}</p></div>`;
}

/* ---------- 设置 ---------- */
function settingRow(action, icon, title, desc, right, attrs) {
  return `
  <div class="setting-row" data-action="${action || 'noop'}" ${attrs || ''}>
    <span class="setting-ico">${ico(icon, 16)}</span>
    <div class="setting-text"><div class="t">${esc(title)}</div>${desc ? `<div class="d">${esc(desc)}</div>` : ''}</div>
    ${right || ''}
  </div>`;
}
function toggle(key) {
  return `<span class="switch ${state.settings[key] ? 'on' : ''}" data-switch="${key}"></span>`;
}

function renderSettings() {
  const accentList = ['#FF6B35', '#FFB547', '#4A9EFF', '#38D9A9', '#F25C9C', '#9B7ED8'];
  const accents = accentList.map((c) => `<button class="accent-dot ${state.settings.accent.toLowerCase() === c.toLowerCase() ? 'active' : ''}" data-action="set-accent" data-color="${c}" style="background:${c}" aria-label="主题色 ${c}"></button>`).join('');

  return `
  <div class="page settings-page">
    <div class="settings-group">
      <h3>播放</h3>
      <div class="settings-card">
        ${settingRow('toggle-setting', 'zap', '硬件解码', '优先使用硬件解码，降低功耗', toggle('hardware'), 'data-key="hardware"')}
        ${settingRow('toggle-setting', 'refresh', '自动换线', '当前线路无法播放时自动切换', toggle('autoSwitch'), 'data-key="autoSwitch"')}
        ${settingRow('toggle-setting', 'skipForward', '自动连播', '一集结束后自动播放下一集', toggle('autoNext'), 'data-key="autoNext"')}
        ${settingRow('toggle-setting', 'subtitles', '弹幕显示', '播放页默认开启弹幕', toggle('danmaku'), 'data-key="danmaku"')}
        ${settingRow('open-speed-setting', 'gauge', '默认倍速', '', `<span class="setting-value">${esc(state.settings.speed)}${ico('chevRight', 14)}</span>`)}
      </div>
    </div>

    <div class="settings-group">
      <h3>外观</h3>
      <div class="settings-card">
        <div class="setting-row" style="cursor:default">
          <span class="setting-ico">${ico('sparkles', 16)}</span>
          <div class="setting-text"><div class="t">主题色</div><div class="d">用于按钮、选中态与高亮</div></div>
        </div>
        <div class="accent-row">${accents}</div>
        ${settingRow('noop', 'moon', '深色模式', '影院暗色（当前固定）', `<span class="setting-value">深色${ico('chevRight', 14)}</span>`)}
        ${settingRow('noop', 'globe', '语言', '', `<span class="setting-value">简体中文${ico('chevRight', 14)}</span>`)}
      </div>
    </div>

    <div class="settings-group">
      <h3>存储与源</h3>
      <div class="settings-card">
        ${settingRow('open-cache-setting', 'hardDrive', '磁力缓存上限', '超限后自动清理最旧分片', `<span class="setting-value">${esc(state.settings.cache)}${ico('chevRight', 14)}</span>`)}
        ${settingRow('open-sources', 'database', '源配置', '管理 TVBox / 影视仓 / 猫爪源', `<span class="setting-value">${state.subs.filter((s) => s.enabled).length} 个启用${ico('chevRight', 14)}</span>`)}
        ${settingRow('clear-cache', 'trash', '清除缓存', '封面、弹幕与播放分片', `<span class="setting-value">1.8 GB${ico('chevRight', 14)}</span>`)}
      </div>
    </div>

    <div class="settings-group">
      <h3>其他</h3>
      <div class="settings-card">
        ${settingRow('open-logs', 'fileText', '诊断日志', '记录爬虫与播放链路日志', `<span class="setting-value">关闭${ico('chevRight', 14)}</span>`)}
        ${settingRow('check-update', 'bell', '检查更新', '', `<span class="setting-value">v0.1.0${ico('chevRight', 14)}</span>`)}
        ${settingRow('open-about', 'info', '关于猫爪影视', 'MIT License · @kankejiang', `<span class="setting-value">${ico('chevRight', 14)}</span>`)}
      </div>
    </div>
  </div>`;
}

/* ---------- 源配置 ---------- */
function renderSources() {
  const current = state.subs.find((s) => s.current) || state.subs[0] || { name: '未配置', sites: 0 };
  const subs = state.subs.map((s) => `
    <div class="sub-card ${s.current ? 'current' : ''}">
      <div class="sub-top">
        <span class="name">${esc(s.name)}</span>
        ${s.current ? '<span class="badge badge-accent">当前</span>' : ''}
        <span class="switch ${s.enabled ? 'on' : ''}" data-action="toggle-sub" data-id="${s.id}" role="switch" aria-checked="${s.enabled}"></span>
      </div>
      <div class="sub-url" title="${esc(s.url)}">${esc(s.url)}</div>
      <div class="sub-meta">
        <span>${s.sites} 个站点</span><span>·</span><span>${esc(s.updated)}</span>
        <span class="spacer"></span>
        ${s.current ? '' : `<button data-action="set-current-sub" data-id="${s.id}">${ico('check', 12)}设为当前</button>`}
        <button data-action="refresh-sub" data-id="${s.id}">${ico('refresh', 12)}刷新</button>
        <button class="del" data-action="delete-sub" data-id="${s.id}">${ico('trash', 12)}删除</button>
      </div>
    </div>`).join('');

  return `
  <div class="page sources-page">
    <div class="hint-card">${ico('info', 17)}
      <div>支持 <b>TVBox 单仓</b>、<b>影视仓多仓</b> 与 <b>猫爪源 JSON</b>。加密源会自动走三重解密通道；本地文件路径同样可用。</div>
    </div>

    <div class="source-add">
      <div class="search-box">${ico('link', 18)}
        <input id="source-url" type="text" placeholder="粘贴订阅地址或猫爪源文件路径" autocomplete="off">
      </div>
      <button class="btn btn-primary" id="add-source-btn" data-action="add-sub">${ico('plus', 16)}添加</button>
    </div>

    <div class="section">
      <div class="section-head"><h2>我的订阅</h2><span class="kicker">${state.subs.length} SUBSCRIPTIONS</span></div>
      ${subs || emptyState('database', '还没有订阅', '在上方粘贴 TVBox / 猫爪源地址导入')}
    </div>

    <div class="section">
      <div class="section-head"><h2>当前站点</h2><span class="kicker">SITES · ${esc(current.name)}</span></div>
      <div class="sites-preview">${SITE_NAMES.slice(0, current.sites > 12 ? SITE_NAMES.length : 8).map((s, i) => `<span class="site-pill ${i === 0 ? 'active' : ''}">${esc(s)}</span>`).join('')}</div>
    </div>
  </div>`;
}

/* ---------- 浮层 ---------- */
function openSheet(html, api) {
  sheetApi = api || {};
  overlay.innerHTML = `<div class="sheet-mask" data-sheet-close></div><div class="sheet"><div class="sheet-grip"></div>${html}</div>`;
  requestAnimationFrame(() => overlay.classList.add('open'));
}
function closeSheet() {
  overlay.classList.remove('open');
  setTimeout(() => { if (!overlay.classList.contains('open')) overlay.innerHTML = ''; }, 240);
  sheetApi = null;
}
function openOptions(title, options, value, onPick) {
  const html = `
    <h3>${esc(title)}</h3>
    <div class="options">${options.map((o, i) => `
      <button class="option ${o === value ? 'active' : ''}" data-option="${i}">
        <span>${esc(o)}</span><span class="check">${ico('check', 16)}</span>
      </button>`).join('')}
    </div>`;
  openSheet(html, {
    onPick: (i) => { const v = options[i]; closeSheet(); onPick(v); },
  });
}
function openConfirm(title, text, onConfirm, danger = true) {
  const html = `
    <h3>${esc(title)}</h3>
    <p class="sheet-sub">${esc(text)}</p>
    <div class="sheet-actions">
      <button class="btn btn-ghost" data-sheet-close>取消</button>
      <button class="btn ${danger ? 'btn-danger' : 'btn-primary'}" data-confirm>确定</button>
    </div>`;
  openSheet(html, { onConfirm });
}
function openAbout() {
  openSheet(`
    <h3>猫爪影视</h3>
    <p class="sheet-sub">CatClawVideo · 原生安卓 UI 原型</p>
    <div class="settings-card" style="margin-top:4px">
      ${settingRow('noop', 'shield', '版本', 'v0.1.0 (prototype)', '<span class="setting-value">MIT</span>')}
      ${settingRow('noop', 'user', '作者', '@kankejiang', '<span class="setting-value">GitHub</span>')}
      ${settingRow('noop', 'database', '包名', 'com.catclaw.video.kt', '<span class="setting-value"></span>')}
    </div>
    <p class="sheet-sub" style="margin-top:12px">本原型仅用于 UI/交互评审，不内置任何片源。所有海报为 AI 生成的演示素材。</p>
    <div class="sheet-actions"><button class="btn btn-primary" data-sheet-close>知道了</button></div>
  `, {});
}

/* ---------- Toast ---------- */
function toast(msg) {
  toastEl.textContent = msg;
  toastEl.classList.add('show');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => toastEl.classList.remove('show'), 1900);
}

/* ---------- 事件 ---------- */
function bindEvents() {
  // hash 路由
  window.addEventListener('hashchange', () => render());

  // 导航点击：记录来源 tab
  document.addEventListener('click', (e) => {
    const navEl = e.target.closest('[data-nav]');
    if (navEl) state.nav = navEl.dataset.nav;
  });

  // 方向切换
  $$('.seg-btn').forEach((btn) => btn.addEventListener('click', () => {
    setOrientation(btn.dataset.orient);
    if (state.page === 'player') render();
  }));

  // 输入
  document.addEventListener('input', (e) => {
    if (e.target.id === 'search-input') onSearchInput(e.target.value);
    if (e.target.id === 'seek') {
      const p = state.player;
      p.progress = Number(e.target.value) / 1000;
      e.target.style.setProperty('--p', (p.progress * 100).toFixed(2) + '%');
      updateSeekUI();
    }
  });

  // 回车搜索
  document.addEventListener('keydown', (e) => {
    if (e.target.id === 'search-input' && e.key === 'Enter') {
      e.preventDefault();
      const q = e.target.value.trim();
      if (q) runSearch(q, true);
    }
    if (e.target.id === 'source-url' && e.key === 'Enter') {
      e.preventDefault();
      addSubscription();
    }
  });

  // 主点击代理
  document.addEventListener('click', (e) => {
    const el = e.target.closest('[data-action]');
    if (!el) return;
    const act = el.dataset.action;
    const d = el.dataset;

    switch (act) {
      case 'back': {
        if (state.page === 'settings' || state.page === 'sources') {
          go('#/library');
        } else if (state.page === 'detail') {
          const tab = ['search', 'live', 'library'].includes(state.nav) ? state.nav : 'home';
          go('#/' + tab);
        } else {
          go('#/home');
        }
        break;
      }
      case 'go-search': go('#/search'); break;
      case 'go-library': state.nav = 'library'; go('#/library'); break;
      case 'open-settings': go('#/settings'); break;
      case 'open-sources': go('#/sources'); break;
      case 'cast': toast('正在搜索可投屏设备…'); break;
      case 'share': toast('已复制分享链接（原型示意）'); break;
      case 'more-detail': toast('更多操作（原型示意）'); break;
      case 'more-player': toast('更多播放设置（原型示意）'); break;
      case 'noop': break;

      case 'set-category':
        state.category = d.cat;
        view.innerHTML = renderHome();
        break;

      case 'open-detail':
        state.detailId = d.id;
        state.lineIndex = 0;
        state.episodeIndex = 0;
        state.descOpen = false;
        go(`#/detail/${d.id}`);
        break;

      case 'open-search-result':
        if (d.q) {
          state.searchHistory = [d.q, ...state.searchHistory.filter((x) => x !== d.q)].slice(0, 8);
          store.set('cc-search-history', state.searchHistory);
        }
        state.detailId = d.id;
        state.lineIndex = 0;
        state.episodeIndex = 0;
        go(`#/detail/${d.id}`);
        break;

      case 'play-featured': startPlayback(d.id, 0, 0, 0.02); break;
      case 'play-detail': startPlayback(state.detailId, state.lineIndex, state.episodeIndex, 0); break;
      case 'resume': startPlayback(d.id, 0, Number(d.ep) || 0, Number(d.progress) || 0.05); break;

      case 'toggle-fav': {
        if (state.favorites.has(d.id)) state.favorites.delete(d.id); else state.favorites.add(d.id);
        store.set('cc-favs', [...state.favorites]);
        toast(state.favorites.has(d.id) ? '已加入收藏' : '已取消收藏');
        view.innerHTML = renderDetail();
        break;
      }

      case 'set-line':
        state.lineIndex = Number(d.index);
        state.episodeIndex = 0;
        view.innerHTML = renderDetail();
        break;

      case 'set-episode':
        state.episodeIndex = Number(d.index);
        view.innerHTML = renderDetail();
        break;

      case 'toggle-desc':
        state.descOpen = !state.descOpen;
        view.innerHTML = renderDetail();
        break;

      case 'player-back':
        state.detailId = state.player.id || state.detailId;
        state.lineIndex = state.player.lineIndex;
        state.episodeIndex = state.player.epIndex;
        go(`#/detail/${state.detailId}`);
        break;

      case 'toggle-play':
        state.player.playing = !state.player.playing;
        {
          const root = document.getElementById('player-root');
          const mid = $('.player-mid');
          const main = $('.player-controls .pc-main');
          if (state.player.playing) {
            if (root) root.classList.add('controls-hidden');
            state.player.controls = false;
            if (mid) { mid.style.opacity = '0'; mid.style.pointerEvents = 'none'; }
            if (main) main.innerHTML = ico('pause', 20, true);
          } else {
            if (root) root.classList.remove('controls-hidden');
            state.player.controls = true;
            if (mid) { mid.style.opacity = ''; mid.style.pointerEvents = ''; }
            if (main) main.innerHTML = ico('play', 20, true);
          }
        }
        startTicker();
        break;

      case 'prev-ep':
        state.player.drawer = false;
        state.player.epIndex = Math.max(0, state.player.epIndex - 1);
        state.player.progress = 0.02;
        state.episodeIndex = state.player.epIndex;
        render();
        break;
      case 'next-ep':
        state.player.drawer = false;
        state.player.epIndex = Math.min(movieById(state.player.id).lines[state.player.lineIndex].episodes.length - 1, state.player.epIndex + 1);
        state.player.progress = 0.02;
        state.episodeIndex = state.player.epIndex;
        render();
        break;

      case 'mute':
        state.player.muted = !state.player.muted;
        el.innerHTML = ico(state.player.muted ? 'volumeX' : 'volume');
        toast(state.player.muted ? '已静音' : '已取消静音');
        break;

      case 'toggle-danmaku':
        state.player.danmaku = !state.player.danmaku;
        render();
        break;

      case 'open-speed':
        openOptions('播放倍速', ['0.5x', '0.75x', '1.0x', '1.25x', '1.5x', '2.0x'], state.player.speed, (v) => {
          state.player.speed = v;
          const label = document.getElementById('speed-label');
          if (label) label.textContent = v;
          toast('倍速已切换为 ' + v);
        });
        break;

      case 'toggle-drawer': {
        state.player.drawer = !state.player.drawer;
        const drawer = document.getElementById('ep-drawer');
        if (drawer) drawer.classList.toggle('open', state.player.drawer);
        break;
      }

      case 'select-episode':
        state.player.epIndex = Number(d.index);
        state.player.progress = 0.02;
        state.player.drawer = false;
        state.episodeIndex = state.player.epIndex;
        render();
        break;

      case 'toggle-controls': {
        const root = document.getElementById('player-root');
        if (!root) break;
        const hidden = root.classList.toggle('controls-hidden');
        state.player.controls = !hidden;
        break;
      }

      case 'fullscreen':
        setOrientation(isLandscapeLayout() ? 'portrait' : 'landscape');
        render();
        break;

      case 'live-group':
        state.liveGroup = d.group;
        state.liveChannel = liveChannels()[0].name;
        view.innerHTML = renderLive();
        break;
      case 'live-channel':
        state.liveChannel = d.name;
        view.innerHTML = renderLive();
        toast('正在切换：' + d.name);
        break;
      case 'live-fullscreen':
        toast('进入全屏直播（原型示意）');
        break;
      case 'refresh-live':
        toast('直播源已刷新');
        break;

      case 'lib-tab':
        state.libraryTab = d.tab;
        view.innerHTML = renderLibrary();
        break;
      case 'open-download':
        toast('下载任务详情（原型示意）');
        break;
      case 'open-local':
        toast('本地媒体扫描中…');
        break;
      case 'open-about':
        openAbout();
        break;

      case 'toggle-setting': {
        const key = d.key;
        if (!key) break;
        state.settings[key] = !state.settings[key];
        store.set('cc-settings', state.settings);
        toast((state.settings[key] ? '已开启' : '已关闭') + ' · ' + ({
          hardware: '硬件解码', autoSwitch: '自动换线', autoNext: '自动连播', danmaku: '弹幕显示',
        }[key] || key));
        view.innerHTML = renderSettings();
        break;
      }
      case 'open-speed-setting':
        openOptions('默认倍速', ['0.75x', '1.0x', '1.25x', '1.5x'], state.settings.speed, (v) => {
          state.settings.speed = v;
          store.set('cc-settings', state.settings);
          view.innerHTML = renderSettings();
        });
        break;
      case 'open-cache-setting':
        openOptions('磁力缓存上限', ['5 GB', '10 GB', '20 GB', '30 GB', '50 GB'], state.settings.cache, (v) => {
          state.settings.cache = v;
          store.set('cc-settings', state.settings);
          view.innerHTML = renderSettings();
          toast('缓存上限已设为 ' + v);
        });
        break;
      case 'set-accent':
        applyAccent(d.color);
        view.innerHTML = renderSettings();
        toast('主题色已更新');
        break;
      case 'clear-cache':
        openConfirm('清除缓存', '将删除封面缓存、弹幕缓存与磁力播放分片，共约 1.8 GB。', () => {
          toast('缓存已清除（原型示意）');
        });
        break;
      case 'check-update':
        toast('正在检查更新…');
        setTimeout(() => toast('已是最新版本 v0.1.0'), 1000);
        break;
      case 'open-logs':
        toast('诊断日志：已记录 128 条（原型示意）');
        break;

      case 'add-sub': addSubscription(); break;
      case 'focus-source': {
        const input = document.getElementById('source-url');
        if (input) input.focus();
        break;
      }
      case 'toggle-sub': {
        const s = state.subs.find((x) => x.id === d.id);
        if (s) { s.enabled = !s.enabled; view.innerHTML = renderSources(); }
        break;
      }
      case 'set-current-sub': {
        state.subs.forEach((x) => { x.current = x.id === d.id; });
        view.innerHTML = renderSources();
        toast('已切换当前源');
        break;
      }
      case 'refresh-sub': {
        el.innerHTML = ico('refresh', 12) + '刷新中';
        toast('正在刷新订阅…');
        API.refreshSubscription(d.id).then(() => {
          const s = state.subs.find((x) => x.id === d.id);
          if (s) { s.updated = '刚刚'; s.sites = s.sites + 1; }
          if (state.page === 'sources') view.innerHTML = renderSources();
          toast('订阅已刷新');
        });
        break;
      }
      case 'delete-sub': {
        const s = state.subs.find((x) => x.id === d.id);
        if (!s) break;
        openConfirm('删除订阅', `确定要删除「${s.name}」吗？该订阅下的站点将不可用。`, () => {
          state.subs = state.subs.filter((x) => x.id !== d.id);
          if (!state.subs.some((x) => x.current) && state.subs[0]) state.subs[0].current = true;
          view.innerHTML = renderSources();
          toast('已删除订阅');
        });
        break;
      }

      case 'quick-search':
        state.query = d.q;
        runSearch(d.q, true);
        break;
      case 'clear-search':
        state.query = '';
        state.searchResults = null;
        state.searchLoading = false;
        state.query = '';
        render();
        break;
      case 'remove-search-history':
        state.searchHistory = state.searchHistory.filter((x) => x !== d.q);
        store.set('cc-search-history', state.searchHistory);
        renderSearchDynamicIntoDom();
        break;
      case 'clear-search-history':
        state.searchHistory = [];
        store.set('cc-search-history', []);
        renderSearchDynamicIntoDom();
        break;
      case 'toggle-source-filter':
        toast('筛选：全部站点 / 仅已启用（原型示意）');
        break;

      default:
        break;
    }
  });

  // 浮层事件
  overlay.addEventListener('click', (e) => {
    if (e.target.closest('[data-sheet-close]')) { closeSheet(); return; }
    const opt = e.target.closest('[data-option]');
    if (opt && sheetApi && sheetApi.onPick) { sheetApi.onPick(Number(opt.dataset.option)); return; }
    if (e.target.closest('[data-confirm]') && sheetApi && sheetApi.onConfirm) {
      const fn = sheetApi.onConfirm;
      closeSheet();
      fn();
    }
  });

  // 自适应尺寸变化
  window.addEventListener('resize', () => {
    if (state.orientation === 'auto') updateLayout();
  });

  // 时钟
  const tickClock = () => {
    const el = document.getElementById('top-clock');
    if (el) {
      const d = new Date();
      el.textContent = `${pad2(d.getHours())}:${pad2(d.getMinutes())}`;
    }
  };
  tickClock();
  setInterval(tickClock, 20000);
}

/* ---------- 订阅添加 ---------- */
async function addSubscription() {
  const input = document.getElementById('source-url');
  const btn = document.getElementById('add-source-btn');
  if (!input) return;
  const url = input.value.trim();
  if (!url) { toast('请先粘贴订阅地址或文件路径'); input.focus(); return; }
  if (!/^(https?:\/\/|file:\/\/|\/|content:\/\/)/i.test(url)) { toast('地址格式不正确'); return; }
  if (btn) { btn.disabled = true; btn.style.opacity = '0.6'; btn.textContent = '导入中…'; }
  const { sub } = await API.addSubscription(url);
  state.subs.unshift(sub);
  if (state.page === 'sources') view.innerHTML = renderSources();
  toast(`添加成功 · 解析到 ${sub.sites} 个站点`);
}

/* ---------- 启动 ---------- */
function init() {
  // 静态图标填充（只做一次）
  $$('[data-ico]').forEach((el) => {
    const name = el.dataset.ico;
    el.innerHTML = ico(name, el.classList.contains('tab-ico') ? 21 : 20, name === 'paw');
  });

  applyAccent(state.settings.accent || '#FF6B35');
  setOrientation('portrait');
  bindEvents();

  if (!location.hash) location.hash = '#/home';
  render();
}

init();
