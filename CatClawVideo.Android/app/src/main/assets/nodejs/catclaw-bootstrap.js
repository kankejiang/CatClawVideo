'use strict';

// CatClaw 的 Node 运行时启动壳：加载 index.js 猫源，记录它通过
// global.catServerFactory 创建的本地 HTTP 服务端口，供宿主调用。
const http = require('http');
const fs = require('fs');
const path = require('path');

const [, , indexPathArg, configArg, dataRootArg, statusPathArg] = process.argv;
if (!indexPathArg || !dataRootArg || !statusPathArg) {
    throw new Error('node bootstrap requires <index.js> <config.js|-> <dataRoot> <statusFile>');
}

fs.mkdirSync(dataRootArg, { recursive: true });
process.env.HOME = dataRootArg;
try { process.chdir(dataRootArg); } catch (_) {}

let runtimeServer = null;
global.catServerFactory = (handler) => {
    runtimeServer = http.createServer(handler);
    return runtimeServer;
};

const indexPath = path.resolve(indexPathArg);
const dataRoot = path.resolve(dataRootArg);
const statusPath = path.resolve(statusPathArg);

function writeStatus(value) {
    const tmp = statusPath + '.tmp';
    fs.writeFileSync(tmp, JSON.stringify(value), 'utf8');
    fs.renameSync(tmp, statusPath);
}

async function main() {
    const loaded = require(indexPath);
    const runtime = loaded && (loaded.default || loaded);
    if (!runtime || typeof runtime.start !== 'function') {
        throw new Error('猫源入口未导出 start(config)');
    }
    let config = {};
    if (configArg && configArg !== '-') {
        const configured = require(path.resolve(configArg));
        config = configured && (configured.default || configured) || {};
    }
    await runtime.start(config);
    const address = runtimeServer && runtimeServer.address();
    if (!address || typeof address !== 'object') {
        throw new Error('猫源 start() 完成后没有创建 /config 所在的 HTTP 服务');
    }
    writeStatus({ port: address.port, pid: process.pid, node: process.version });
}

main().catch((error) => {
    fs.writeFileSync(statusPath + '.err',
        String(error && (error.stack || error.message) || error), 'utf8');
    process.exit(1);
});
