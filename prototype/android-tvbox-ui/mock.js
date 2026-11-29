/* 猫爪影视 · TVBox 风格 UI 原型 —— 单一 Mock 数据源 */

const IMG = (prompt, size = 'portrait_16_9') =>
  `https://trae-api-cn.mchost.guru/api/ide/v1/text_to_image?prompt=${encodeURIComponent(prompt)}&image_size=${size}`;

const poster = (p) => IMG(`cinematic movie poster, ${p}, dramatic cinematic lighting, high detail, photorealistic, no text, no letters, no watermark`, 'portrait_16_9');
const backdrop = (p) => IMG(`cinematic wide shot, ${p}, anamorphic lens, dramatic lighting, high detail, photorealistic, no text, no watermark`, 'landscape_16_9');

const eps = (n, unit = '集') =>
  Array.from({ length: n }, (_, i) => ({ name: `第${String(i + 1).padStart(2, '0')}${unit}` }));

const mk = (id, title, year, area, category, score, remarks, duration, description, prompt, epCount, unit, tags) => ({
  id, title, year, area, category, score, remarks, duration, description, tags,
  poster: poster(prompt),
  backdrop: null,
  lines: [
    { name: '线路一 · 蓝光', episodes: eps(epCount, unit) },
    { name: '线路二 · 备用', episodes: eps(epCount, unit) },
    { name: '磁力播放', episodes: [{ name: '正片' }] },
  ],
});

const MOVIES = [
  mk('m1', '星际回声', '2026', '美国', '电影', 9.1, '4K HDR', 132,
    '一艘失联二十年的深空探测器突然回传信号，信号里却出现了本该不存在的求救声。宇航员林舟被派往回收，却发现回声来自另一个时间线。',
    'lone astronaut standing on a cliff facing a giant ringed planet, teal and amber rim light, volumetric fog, epic scale', 1, '集', ['4K', 'HDR', '杜比音效']),
  mk('m2', '长夜将明', '2025', '中国大陆', '电视剧', 8.7, '更新至24集', 45,
    '滨江市连环失踪案重启调查，刑警队长周野在雨夜追查到一条被刻意抹去的线索，而所有证据都指向他最信任的人。',
    'neo-noir detective in a rain soaked neon alley at night, orange street lamp, cinematic shadows', 24, '集', ['悬疑', '犯罪']),
  mk('m3', '山海之间', '2024', '中国大陆', '纪录片', 9.3, '全6集', 50,
    '摄制组用三年时间穿越中国六大山系，记录在山海之间生活的人与动物，以及正在消失的古老生活方式。',
    'misty mountain village at dawn, terraced fields, lone figure walking, soft golden light, cinematic documentary', 6, '集', ['纪录', '人文']),
  mk('m4', '机械之心', '2026', '日本', '动漫', 8.9, '更新至12集', 24,
    '在人类与仿生人共存的近未来，一名失去记忆的少女发现自己体内藏着一颗可以改写城市命运的机械心脏。',
    'female android with glowing seams in a dark laboratory, cyan and orange lights, cinematic close up', 12, '集', ['科幻', '热血']),
  mk('m5', '雾都谜案', '2023', '英国', '电视剧', 8.5, '全8集', 55,
    '1888 年的伦敦，一位被警局除名的侦探与一名报社女记者联手调查泰晤士河畔的连环命案，却触碰到城市最深的秘密。',
    'foggy Victorian London street, gas lamp, silhouette with umbrella, muted teal and amber, cinematic mystery', 8, '集', ['悬疑', '英剧']),
  mk('m6', '云端恋人', '2025', '韩国', '电视剧', 8.2, '全16集', 60,
    '两个在云端数据中心工作的陌生人，因为一次错误推送开始互相留言，他们在现实里擦肩而过，却不知道对方就是屏幕另一端的人。',
    'young couple on a rooftop above a sea of clouds at sunset, warm pink and gold light, cinematic romance', 16, '集', ['爱情', '治愈']),
  mk('m7', '深海信号', '2026', '中国大陆', '电影', 8.8, 'HD', 118,
    '深潜器在马里亚纳海沟失联七十二小时后，唯一生还的驾驶员坚持说：海底有东西在回应我们的声呐。',
    'deep sea submersible with a beam of light in the dark ocean, bioluminescent particles, cinematic thriller', 1, '集', ['科幻', '惊悚']),
  mk('m8', '归途列车', '2022', '中国大陆', '电影', 8.4, 'HD', 105,
    '春运最后一班绿皮火车上，七个陌生人因为一场暴雪被困在途中，他们各自带着不能说的理由踏上这趟归途。',
    'passenger looking out a night train window, warm interior light and blue dusk outside, cinematic drama', 1, '集', ['剧情', '公路']),
  mk('m9', '霓虹尽头', '2026', '美国', '电影', 9.0, '4K', 128,
    '在永夜城的最后一条霓虹街，一名赏金猎人接到寻找失踪 AI 的委托，却发现委托人是自己早已死去的记忆。',
    'cyberpunk rain soaked neon alley with a lone figure in a long coat, magenta and cyan neon, cinematic', 1, '集', ['赛博朋克', '动作']),
  mk('m10', '风起长安', '2024', '中国大陆', '电视剧', 8.6, '全40集', 45,
    '开元盛世的长安城暗流涌动，一名出身寒门的金吾卫在追查一桩粮仓案时，卷入了改变王朝走向的权力风暴。',
    'ancient Chinese city at dusk with lanterns and palace roofs, a general silhouette, epic historical cinematic', 40, '集', ['古装', '权谋']),
  mk('m11', '极夜追凶', '2025', '挪威', '电视剧', 8.9, '全10集', 52,
    '北极圈内的极夜里，一座小镇发生离奇命案，警探必须在永夜结束前找到凶手，否则太阳升起时所有证据都会消失。',
    'arctic snow covered forest at polar night, lone cabin with warm window light, cold blue tones, cinematic thriller', 10, '集', ['悬疑', '北欧']),
  mk('m12', '夏日回声', '2023', '日本', '动漫', 8.3, '全12集', 24,
    '海边小镇的最后一个夏天，四个少年决定用一台旧录音机记录下所有声音，包括那些来不及说出口的告别。',
    'teenagers on a seaside pier in summer, bright sky, nostalgic film grain, cinematic anime style', 12, '集', ['青春', '治愈']),
  mk('m13', '今晚开麦', '2026', '中国大陆', '综艺', 8.0, '更新至10期', 90,
    '一档没有剧本的深夜脱口秀，嘉宾在完全不知情的情况下被推上舞台，用真实反应完成一场场即兴对话。',
    'minimal dark talk show stage with warm spotlights and a single microphone, cinematic', 10, '期', ['脱口秀', '喜剧']),
  mk('m14', '闪婚日记', '2026', '中国大陆', '短剧', 7.6, '全30集', 8,
    '一场酒后冲动领证的闪婚，让两个完全不同世界的人被迫开始同居生活，鸡飞狗跳的日常里藏着真心。',
    'two young adults awkwardly sharing a bright modern apartment, warm comedic cinematic still', 30, '集', ['爱情', '喜剧']),
];

/* 横屏剧照（首页 hero / 详情 / 播放页） */
const BACKDROPS = {
  m1: backdrop('lone astronaut before a giant ringed planet, teal and amber rim light, volumetric fog, epic cinematic scale'),
  m2: backdrop('detective in a rain soaked neon alley at night, orange street lamp, cinematic shadows, wide shot'),
  m9: backdrop('cyberpunk rain soaked neon alley, lone figure in a long coat, magenta and cyan neon, wide cinematic'),
  m10: backdrop('ancient Chinese city at dusk with lanterns and palace roofs, epic historical wide shot, cinematic'),
};
MOVIES.forEach((m) => { m.backdrop = BACKDROPS[m.id] || m.poster; });

const HOME_CATEGORIES = ['全部', '电影', '电视剧', '动漫', '纪录片', '综艺', '短剧'];

const HOT_SEARCHES = ['星际回声', '长夜将明', '风起长安', '深海信号', '霓虹尽头', '夏日回声', '机械之心', '雾都谜案', '今晚开麦', '极夜追凶'];

const HISTORY = [
  { movieId: 'm2', ep: 7, progress: 0.42, updated: '今天 21:12' },
  { movieId: 'm10', ep: 20, progress: 0.77, updated: '今天 19:40' },
  { movieId: 'm6', ep: 4, progress: 0.18, updated: '昨天 23:05' },
  { movieId: 'm1', ep: 0, progress: 0.63, updated: '昨天 21:33' },
  { movieId: 'm12', ep: 2, progress: 0.91, updated: '11-26 20:18' },
];

const FAVORITES = ['m3', 'm5', 'm9', 'm10', 'm11'];

const DOWNLOADS = [
  { movieId: 'm9', ep: 0, size: '1.8 GB', progress: 0.68, speed: '3.4 MB/s', status: 'downloading' },
  { movieId: 'm5', ep: 2, size: '640 MB', progress: 0.32, speed: '1.1 MB/s', status: 'downloading' },
  { movieId: 'm7', ep: 0, size: '1.2 GB', progress: 1, speed: '已完成', status: 'done' },
];

const LIVE_GROUPS = [
  { name: '央视', channels: [
    { name: 'CCTV-1 综合', now: '新闻联播', progress: 0.62 },
    { name: 'CCTV-5 体育', now: '英超直播', progress: 0.38 },
    { name: 'CCTV-6 电影', now: '光影星播客', progress: 0.51 },
    { name: 'CCTV-13 新闻', now: '新闻直播间', progress: 0.24 },
  ]},
  { name: '卫视', channels: [
    { name: '湖南卫视', now: '你好星期六', progress: 0.44 },
    { name: '浙江卫视', now: '奔跑吧', progress: 0.57 },
    { name: '江苏卫视', now: '非诚勿扰', progress: 0.33 },
    { name: '东方卫视', now: '东方新闻', progress: 0.71 },
  ]},
  { name: '影视', channels: [
    { name: '猫爪影院 1', now: '长夜将明 第08集', progress: 0.42 },
    { name: '猫爪影院 2', now: '星际回声', progress: 0.63 },
    { name: '光影频道', now: '雾都谜案 第02集', progress: 0.15 },
  ]},
  { name: '体育', channels: [
    { name: '五星体育', now: '欧冠集锦', progress: 0.30 },
    { name: '广东体育', now: 'CBA 直播', progress: 0.48 },
  ]},
  { name: '少儿', channels: [
    { name: '金鹰卡通', now: '熊出没', progress: 0.22 },
    { name: '优漫卡通', now: '小猪佩奇', progress: 0.40 },
  ]},
  { name: '地方', channels: [
    { name: '北京纪实', now: '山海之间 第03集', progress: 0.55 },
    { name: '上海都市', now: '城市晚高峰', progress: 0.18 },
  ]},
];

const SUBSCRIPTIONS = [
  { id: 's1', name: '猫爪源 · 官方示例', url: 'file:///sdcard/CatClaw/catclaw-source.json', sites: 12, enabled: true, current: true, updated: '今天 09:12' },
  { id: 's2', name: 'TVBox 聚合仓', url: 'https://example.com/tvbox/config.json', sites: 48, enabled: true, current: false, updated: '昨天 22:40' },
  { id: 's3', name: '影视仓 · 备用线路', url: 'https://example.com/yscang/multi.json', sites: 31, enabled: false, current: false, updated: '11-20 18:03' },
];

const SITE_NAMES = ['猫爪源', '苹果CMS', '量子资源', '非凡资源', '天空资源', '卧龙资源', '极速资源', '豆瓣推荐', '红牛资源', '快看影视', '樱花动漫', '低端影视'];

const DEFAULT_SETTINGS = {
  hardware: true,
  autoSwitch: true,
  autoNext: true,
  danmaku: true,
  speed: '1.0x',
  cache: '20 GB',
  accent: '#FF6B35',
  autoTheme: true,
};

const DANMAKU = ['这镜头绝了', '前方高能', '配乐太顶了', '这个反转没想到', '猫爪打卡', '画面质感拉满', '进度条警告', '二刷依旧好看', '求个片名', '这里埋了伏笔'];
