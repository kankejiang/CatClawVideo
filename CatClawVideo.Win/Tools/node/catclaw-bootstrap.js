'use strict';

// CatClaw 猫源运行时监督进程（Android 内置 libnode 与 Windows node.exe 共用）。
//
// 用法：node catclaw-bootstrap.js <dataRoot> <statusPath>
//
// 1. 启动后把 HOME / cwd 切到 dataRoot，拉起一个只监听 127.0.0.1 的控制服务（随机端口），
//    并把 { controlPort, pid, node, state } 原子写入 statusPath。
// 2. 宿主通过 POST /reload { index, config, md5, roots } 加载猫源 bundle：
//    先停掉旧 bundle（stop()、关闭服务、清理定时器 / 全局变量 / require 缓存），再 require
//    新 bundle 并调用 start(config)；等它通过 global.catServerFactory 创建的 HTTP 服务进入
//    监听后返回 { ok: true, port }。
// 3. 单个 bundle 加载失败只返回 { ok: false, error }，不退出 Node 进程。Android 端 libnode
//    是进程内嵌的（node::Start 只能调一次），所以运行时必须常驻，靠换 bundle 而不是重启。

const http = require('http');
const fs = require('fs');
const path = require('path');

const args = process.argv.slice(2);
const dataRootArg = path.resolve(args[0] || process.cwd());
const statusPathArg = path.resolve(args[1] || path.join(dataRootArg, 'runtime-status.json'));

fs.mkdirSync(dataRootArg, { recursive: true });
process.env.HOME = dataRootArg;
// 有宿主注入的 catServerFactory 时 bundle 不应自行 start；在 require 之前就写好环境变量，
// 避免个别 bundle 只检查环境变量就自动启动、重复监听。
process.env.CATVOD_DISABLE_AUTOSTART = '1';
try {
  process.chdir(dataRootArg);
} catch (_) {
}

const IS_WIN = process.platform === 'win32';

function normPath(value) {
  const resolved = path.resolve(String(value || ''));
  return IS_WIN ? resolved.toLowerCase() : resolved;
}

function logLine(message) {
  const line = `[${new Date().toISOString()}] ${message}`;
  try {
    console.error(line);
  } catch (_) {
  }
  try {
    const file = path.join(dataRootArg, 'supervisor.log');
    if (fs.existsSync(file) && fs.statSync(file).size > 256 * 1024) fs.truncateSync(file, 0);
    fs.appendFileSync(file, line + '\n', 'utf8');
  } catch (_) {
  }
}

// 内存摘要：V8 堆 / RSS / 外部内存。用于判断「是撞到 --max-old-space-size 上限 abort，
// 还是 RSS（含 native）被系统 LMK，抑或与内存无关的 native 崩溃」。
let requestCount = 0;
function memoryBrief() {
  try {
    const m = process.memoryUsage();
    const mb = (value) => Math.round((value || 0) / 1048576);
    let heapLimit = 0;
    try {
      heapLimit = Math.round(require('v8').getHeapStatistics().heap_size_limit / 1048576);
    } catch (_) {
    }
    return `rss=${mb(m.rss)}MB heap=${mb(m.heapUsed)}/${mb(m.heapTotal)}MB` +
        (heapLimit ? `/${heapLimit}MB` : '') + ` ext=${mb(m.external)}MB`;
  } catch (_) {
    return 'mem=?';
  }
}

function writeJsonAtomic(file, value) {
  const text = JSON.stringify(value);
  const tmp = `${file}.${process.pid}.tmp`;
  try {
    fs.writeFileSync(tmp, text, 'utf8');
    try {
      fs.renameSync(tmp, file);
      return;
    } catch (_) {
      // Windows 上杀毒/索引服务偶尔锁住目标文件，退回直接覆盖
      fs.writeFileSync(file, text, 'utf8');
      try {
        fs.unlinkSync(tmp);
      } catch (_) {
      }
    }
  } catch (err) {
    try {
      console.error('[catclaw-supervisor] 写状态文件失败：', err && (err.message || err));
    } catch (_) {
    }
  }
}

let controlPort = 0;
let statusState = 'idle';
let lastError = '';
let current = null;
let pendingServers = [];
let trackingIntervals = false;

function installServerFactory() {
  const servers = [];
  pendingServers = servers;
  globalThis.catServerFactory = function catServerFactory(handler) {
    // 包一层：把每个 /spider 请求的路径、耗时与内存打进 supervisor.log。
    // 32 位电视上 Node 是**进程内嵌**的（libnode 走 JNI），V8 一旦 abort 整个 App 就没了，
    // Java 侧拿不到任何栈；只有这行日志能说明「最后一个请求是什么、当时堆多大」。
    const server = http.createServer((req, res) => {
      const startedAt = Date.now();
      requestCount += 1;
      const seq = requestCount;
      const reqPath = String((req && req.url) || '').slice(0, 120);
      try {
        res.once('finish', () => {
          if (seq <= 500) {
            const mem = seq % 20 === 0 ? ' ' + memoryBrief() : '';
            logLine(`请求#${seq} ${reqPath} ${Date.now() - startedAt}ms${mem}`);
          }
        });
        handler(req, res);
      } catch (err) {
        logLine(`请求处理器抛异常 ${reqPath}: ` + ((err && (err.stack || err.message)) || err));
        try {
          res.statusCode = 500;
          res.end('error');
        } catch (_) {
        }
      }
    });
    servers.push(server);
    return server;
  };
}

installServerFactory();

// 追踪 bundle 注册的 setInterval，切换时统一清掉，避免旧源在后台继续跑。
const nativeSetInterval = globalThis.setInterval;
const nativeClearInterval = globalThis.clearInterval;
const activeIntervals = new Set();
globalThis.setInterval = function catclawSetInterval(callback, delay, ...rest) {
  const handle = nativeSetInterval(callback, delay, ...rest);
  if (trackingIntervals) activeIntervals.add(handle);
  return handle;
};

function clearBundleTimers() {
  for (const handle of activeIntervals) {
    try {
      nativeClearInterval(handle);
    } catch (_) {
    }
  }
  activeIntervals.clear();
}

// 常驻进程必须扛住 bundle 抛出的异步异常：默认行为会结束 Node，Android 端无法再拉起。
process.on('uncaughtException', (err) => {
  logLine('uncaughtException: ' + (err && (err.stack || err.message) || err));
});
process.on('unhandledRejection', (reason) => {
  logLine('unhandledRejection: ' + (reason && (reason.stack || reason.message) || reason));
});
// 进程正常/被要求退出时留痕：如果日志里出现 exit 而宿主没收到 node.native.exit，
// 说明是 native 层直接 abort/segv（V8 致命错误不会走这里）。
process.on('exit', (code) => {
  logLine('process.exit code=' + code + ' ' + memoryBrief());
});
process.on('warning', (warn) => {
  logLine('warning: ' + (warn && (warn.stack || warn.message) || warn));
});

// 记录加载 bundle 之前的全局变量与 process 监听器基线，切换时把 bundle 加进来的东西删掉。
const baseGlobals = new Set(Object.getOwnPropertyNames(globalThis));
const baseProcessListeners = new Map();
for (const event of process.eventNames()) {
  baseProcessListeners.set(String(event), process.listeners(event).slice());
}

function restoreGlobals() {
  for (const name of Object.getOwnPropertyNames(globalThis)) {
    if (baseGlobals.has(name)) continue;
    try {
      delete globalThis[name];
    } catch (_) {
    }
  }
  installServerFactory();
}

function restoreProcessListeners() {
  for (const event of process.eventNames()) {
    const base = baseProcessListeners.get(String(event)) || [];
    for (const listener of process.listeners(event)) {
      if (base.includes(listener)) continue;
      try {
        process.removeListener(event, listener);
      } catch (_) {
      }
    }
  }
}

function normalizeRoots(roots, indexPath) {
  const list = [];
  const add = (value) => {
    if (!value) return;
    try {
      const full = normPath(value);
      if (!full || full === path.parse(full).root) return;
      if (!list.includes(full)) list.push(full);
    } catch (_) {
    }
  };
  if (Array.isArray(roots)) {
    for (const root of roots) add(root);
  }
  add(dataRootArg);
  add(path.dirname(indexPath));
  return list;
}

function matchesRoot(file, roots) {
  const target = normPath(file);
  for (const root of roots) {
    const prefix = root.endsWith(path.sep) ? root : root + path.sep;
    if (target.startsWith(prefix)) return true;
  }
  return false;
}

function purgeRequireCache(roots) {
  if (!roots || roots.length === 0) return;
  const mainFile = require.main && require.main.filename ? normPath(require.main.filename) : '';
  const self = normPath(__filename);
  for (const key of Object.keys(require.cache)) {
    const file = normPath(key);
    if (file === mainFile || file === self) continue;
    if (matchesRoot(file, roots)) delete require.cache[key];
  }
}

function withTimeout(promise, ms, label) {
  let timer = null;
  return Promise.race([
    Promise.resolve(promise),
    new Promise((_, reject) => {
      timer = setTimeout(() => reject(new Error(label || 'timeout')), ms);
      if (timer && typeof timer.unref === 'function') timer.unref();
    }),
  ]).finally(() => {
    if (timer !== null) clearTimeout(timer);
  });
}

function closeServer(server) {
  return new Promise((resolve) => {
    try {
      if (typeof server.closeAllConnections === 'function') server.closeAllConnections();
      if (typeof server.closeIdleConnections === 'function') server.closeIdleConnections();
      server.close(() => resolve());
    } catch (_) {
      resolve();
    }
  });
}

async function unloadCurrent() {
  trackingIntervals = false;
  const cur = current;
  current = null;
  const servers = (cur ? cur.servers : pendingServers).slice();
  clearBundleTimers();
  if (cur && cur.loaded) {
    const loaded = cur.loaded;
    const stopFn = typeof loaded.stop === 'function'
      ? loaded.stop
      : (loaded.default && typeof loaded.default.stop === 'function' ? loaded.default.stop : null);
    if (stopFn) {
      const owner = typeof loaded.stop === 'function' ? loaded : loaded.default;
      try {
        await withTimeout(Promise.resolve().then(() => stopFn.call(owner)), 4000, 'stop() 超时');
      } catch (err) {
        logLine('bundle stop() 失败：' + (err && (err.message || err) || err));
      }
    }
  }
  for (const server of servers) {
    try {
      if (server && server.listening) await withTimeout(closeServer(server), 2500, '关闭服务超时');
    } catch (err) {
      logLine('关闭猫源服务超时：' + (err && (err.message || err) || err));
    }
  }
  if (cur && cur.roots) purgeRequireCache(cur.roots);
  clearBundleTimers();
  restoreProcessListeners();
  restoreGlobals();
}

function isServerListening(server) {
  try {
    const address = server.address();
    return Boolean(server.listening && address && typeof address === 'object' && address.port > 0);
  } catch (_) {
    return false;
  }
}

async function waitForListening(servers, timeoutMs) {
  const deadline = Date.now() + timeoutMs;
  for (;;) {
    for (const server of servers) {
      if (isServerListening(server)) return server;
    }
    if (Date.now() >= deadline) return null;
    await new Promise((resolve) => setTimeout(resolve, 50));
  }
}

async function loadBundle(request) {
  const hasIndex = Boolean(request && request.index);
  const indexPath = path.resolve(String(hasIndex ? request.index : ''));
  const configArg = request && request.config ? String(request.config) : '';
  const configPath = configArg && configArg !== '-' ? path.resolve(configArg) : '';
  const md5 = String((request && request.md5) || '').toLowerCase();
  if (!hasIndex || !fs.existsSync(indexPath)) {
    throw new Error(`猫源入口不存在：${indexPath}`);
  }
  const roots = normalizeRoots(request.roots, indexPath);
  logLine(`reload 开始 md5=${md5 || '-'} ${memoryBrief()} ${indexPath}`);
  await unloadCurrent();
  statusState = 'loading';
  lastError = '';
  purgeRequireCache(roots);
  const startedAt = Date.now();
  trackingIntervals = true;
  try {
    // 先加载配置：部分 bundle（如设置 globalThis.__MINI_CONFIG__ 的迷你引擎）在 require 阶段或
    // start 之前就需要它。配置本身是可选的，加载失败只记日志，不阻止 bundle 启动。
    let configValue = {};
    if (configPath) {
      if (fs.existsSync(configPath)) {
        try {
          const configKey = require.resolve(configPath);
          delete require.cache[configKey];
          const configured = require(configKey);
          configValue = (configured && (configured.default || configured)) || {};
        } catch (err) {
          logLine('读取猫源配置失败，改为空配置：' + (err && (err.message || err) || err));
        }
      } else {
        logLine('猫源配置不存在：' + configPath);
      }
    }
    const modKey = require.resolve(indexPath);
    delete require.cache[modKey];
    const loaded = require(modKey);
    const runtime = loaded && (loaded.default || loaded);
    if (!runtime || typeof runtime.start !== 'function') {
      throw new Error('猫源入口未导出 start(config)');
    }
    await runtime.start(configValue);
    const server = await waitForListening(pendingServers, 15000);
    if (!server) throw new Error('猫源 start() 完成后没有创建 /config 所在的 HTTP 服务');
    const address = server.address();
    const port = address && typeof address === 'object' ? address.port : 0;
    if (!port) throw new Error('猫源服务未返回有效端口');
    current = { loaded, runtime, servers: pendingServers, port, md5, roots };
    statusState = 'ready';
    const elapsedMs = Date.now() - startedAt;
    writeStatus({ state: statusState, port, md5, bundle: indexPath, elapsedMs });
    logLine(`bundle 就绪 port=${port} md5=${md5 || '-'} 用时 ${elapsedMs}ms ${indexPath}`);
    return { ok: true, port, md5, elapsedMs };
  } catch (err) {
    const message = String((err && (err.stack || err.message)) || err);
    lastError = message;
    logLine('bundle 加载失败：' + message);
    try {
      await unloadCurrent();
    } catch (_) {
    }
    statusState = 'error';
    writeStatus({ state: statusState, error: message, md5, bundle: indexPath });
    return { ok: false, error: message };
  }
}

function currentState() {
  return {
    controlPort,
    pid: process.pid,
    node: process.version,
    state: statusState,
    port: current ? current.port : 0,
    md5: current ? current.md5 : '',
    lastError,
  };
}

function writeStatus(extra) {
  const payload = Object.assign({
    controlPort,
    pid: process.pid,
    node: process.version,
    state: statusState,
  }, extra || {});
  writeJsonAtomic(statusPathArg, payload);
}

function readBody(req, limit) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let size = 0;
    req.on('data', (chunk) => {
      size += chunk.length;
      if (size > limit) {
        reject(new Error('请求体过大'));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
    req.on('error', reject);
  });
}

function sendJson(res, code, value) {
  const body = JSON.stringify(value);
  try {
    res.writeHead(code, {
      'Content-Type': 'application/json; charset=utf-8',
      'Content-Length': Buffer.byteLength(body),
      'Connection': 'close',
    });
    res.end(body);
  } catch (_) {
  }
}

// reload 请求排队串行执行：先到先得，不会出现两个 bundle 同时 start。
let reloadQueue = Promise.resolve();
function enqueueReload(request) {
  const run = async () => {
    try {
      return await loadBundle(request || {});
    } catch (err) {
      return { ok: false, error: String((err && (err.stack || err.message)) || err) };
    }
  };
  const result = reloadQueue.then(run, run);
  reloadQueue = result.then(() => undefined, () => undefined);
  return result;
}

const controlServer = http.createServer((req, res) => {
  let pathname = '';
  try {
    pathname = new URL(req.url || '/', 'http://127.0.0.1').pathname;
  } catch (_) {
  }
  if (req.method === 'GET' && (pathname === '/state' || pathname === '/health')) {
    sendJson(res, 200, currentState());
    return;
  }
  if (req.method === 'POST' && pathname === '/reload') {
    readBody(req, 4 * 1024 * 1024).then(async (text) => {
      let request;
      try {
        request = JSON.parse(text || '{}');
      } catch (_) {
        sendJson(res, 200, { ok: false, error: 'reload 请求不是合法 JSON' });
        return;
      }
      const result = await enqueueReload(request);
      sendJson(res, 200, Object.assign({
        controlPort,
        pid: process.pid,
        node: process.version,
      }, result));
    }).catch((err) => {
      sendJson(res, 200, { ok: false, error: String((err && (err.message || err)) || err) });
    });
    return;
  }
  sendJson(res, 404, { ok: false, error: 'not found' });
});

controlServer.on('error', (err) => {
  logLine('控制服务异常：' + (err && (err.message || err) || err));
});

controlServer.listen(0, '127.0.0.1', () => {
  controlPort = controlServer.address().port;
  statusState = 'idle';
  logLine(`控制服务就绪 port=${controlPort} node=${process.version}`);
  // 内存心跳：崩溃后回看这条曲线，就能区分「堆顶到上限」和「堆没涨但进程没了」。
  // 用 nativeSetInterval 且不登记到 activeIntervals：切 bundle 时不能把心跳清掉。
  nativeSetInterval(() => {
    logLine('心跳 ' + memoryBrief());
  }, 15000);
  writeStatus({ state: 'idle' });
});
