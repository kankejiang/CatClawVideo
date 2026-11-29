/* 猫爪影视 · API Stub 层（签名对齐未来真实接口，内部返回 Mock）
 *
 * 真实接口约定（TODO: 替换实现，保持入参/返回结构不变）：
 *   GET  /api/home                    -> { categories, movies }
 *   GET  /api/search?q=               -> { items }
 *   GET  /api/vod/{id}                -> { movie }
 *   GET  /api/subscriptions           -> { items }
 *   POST /api/subscriptions {url}     -> { sub }
 *   POST /api/subscriptions/{id}/refresh -> { sub }
 */

const delay = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

const API = {
  // TODO: replace with fetch('/api/home')
  async getHome() {
    await delay(480);
    return { categories: HOME_CATEGORIES, movies: MOVIES };
  },

  // TODO: replace with fetch(`/api/search?q=${encodeURIComponent(q)}`)
  async search(q) {
    await delay(420);
    const key = q.trim().toLowerCase();
    if (!key) return { items: [] };
    const items = MOVIES.filter((m) =>
      m.title.toLowerCase().includes(key) ||
      m.category.includes(key) ||
      m.year.includes(key) ||
      m.area.includes(key)
    );
    // 模拟跨源聚合：同一结果补充来源站点名
    return { items: items.map((m, i) => ({ ...m, siteName: SITE_NAMES[i % SITE_NAMES.length] })) };
  },

  // TODO: replace with fetch(`/api/vod/${id}`)
  async getDetail(id) {
    await delay(260);
    return { movie: MOVIES.find((m) => m.id === id) || MOVIES[0] };
  },

  // TODO: replace with fetch('/api/subscriptions')
  async getSubscriptions() {
    await delay(300);
    return { items: SUBSCRIPTIONS };
  },

  // TODO: replace with POST /api/subscriptions { url }
  async addSubscription(url) {
    await delay(900);
    const sub = {
      id: 's' + Date.now(),
      name: url.includes('catclaw') ? '猫爪源 · 本地文件' : 'TVBox 订阅 · 新导入',
      url,
      sites: 8 + Math.floor(Math.random() * 40),
      enabled: true,
      current: false,
      updated: '刚刚',
    };
    return { sub };
  },

  // TODO: replace with POST /api/subscriptions/{id}/refresh
  async refreshSubscription(id) {
    await delay(800);
    const sub = SUBSCRIPTIONS.find((s) => s.id === id);
    return { sub };
  },
};
