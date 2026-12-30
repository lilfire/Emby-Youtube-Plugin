// Minimal Chrome DevTools Protocol driver for headless Edge (no dependencies).
import {spawn} from 'node:child_process';
import {mkdir} from 'node:fs/promises';

const sleep = ms => new Promise(done => setTimeout(done, ms));

export async function launch(profile, port = 9333) {
    await mkdir(profile, {recursive: true});
    const edge = spawn('C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', ['--headless=new', '--disable-gpu', '--no-first-run',
        '--no-default-browser-check', '--remote-debugging-port=' + port, '--user-data-dir=' + profile, '--window-size=1280,900', 'about:blank'], {stdio: 'ignore'});
    let info;
    for (let i = 0; i < 100 && !info; i++) { try { info = await (await fetch(`http://127.0.0.1:${port}/json/version`)).json(); } catch { await sleep(100); } }
    if (!info) throw Error('Edge DevTools endpoint unavailable');
    const socket = new WebSocket(info.webSocketDebuggerUrl);
    await new Promise((done, fail) => { socket.onopen = done; socket.onerror = fail; });
    let id = 0; const pending = new Map(); const listeners = [];
    socket.onmessage = event => {
        const message = JSON.parse(event.data);
        if (message.id && pending.has(message.id)) {
            const {resolve, reject} = pending.get(message.id); pending.delete(message.id);
            message.error ? reject(Error(message.error.message)) : resolve(message.result);
        } else for (const listener of listeners) listener(message);
    };
    const send = (method, params = {}, sessionId) => new Promise((resolve, reject) => {
        const messageId = ++id; pending.set(messageId, {resolve, reject});
        socket.send(JSON.stringify({id: messageId, method, params, sessionId}));
    });
    const browser = {
        browserVersion: info.Browser, send, process: edge,
        async newContext() { return (await send('Target.createBrowserContext', {disposeOnDetach: true})).browserContextId; },
        async newPage(url = 'about:blank', browserContextId) {
            const {targetId} = await send('Target.createTarget', {url: 'about:blank', browserContextId});
            const {sessionId} = await send('Target.attachToTarget', {targetId, flatten: true});
            await send('Page.enable', {}, sessionId); await send('Runtime.enable', {}, sessionId);
            const page = new Page(send, sessionId, targetId, listeners);
            if (url !== 'about:blank') await page.goto(url);
            return page;
        },
        async close() { try { await send('Browser.close'); } catch {} socket.close(); await new Promise(done => { if (edge.exitCode !== null) done(); else edge.on('exit', done); }); }
    };
    return browser;
}

class Page {
    constructor(send, sessionId, targetId, listeners) {
        this.send = (method, params) => send(method, params, sessionId);
        this.sessionId = sessionId; this.targetId = targetId; this.console = [];
        listeners.push(message => {
            if (message.sessionId !== sessionId) return;
            if (message.method === 'Runtime.exceptionThrown') this.console.push('exception: ' + message.params.exceptionDetails.text + ' ' + (message.params.exceptionDetails.exception?.description || ''));
            if (message.method === 'Runtime.consoleAPICalled' && message.params.type === 'error') this.console.push('error: ' + message.params.args.map(a => a.value ?? a.description).join(' '));
        });
    }
    async goto(url) { await this.send('Page.navigate', {url}); await this.waitFor('document.readyState === "complete"', 20000); }
    async eval(expression) {
        const result = await this.send('Runtime.evaluate', {expression: `(async () => { ${expression} })()`, awaitPromise: true, returnByValue: true});
        if (result.exceptionDetails) throw Error('Page eval failed: ' + (result.exceptionDetails.exception?.description || result.exceptionDetails.text));
        return result.result.value;
    }
    async waitFor(condition, timeout = 15000, label = condition) {
        const deadline = Date.now() + timeout; let last;
        while (Date.now() < deadline) {
            try { last = await this.eval(`return (${condition});`); if (last) return last; } catch (error) { last = error.message; }
            await sleep(150);
        }
        throw Error('Timeout waiting for ' + label + ' (last=' + JSON.stringify(last) + ')');
    }
    async text(selector) { return this.eval(`const e = document.querySelector(${JSON.stringify(selector)}); return e ? e.textContent : null;`); }
    async screenshot() { return (await this.send('Page.captureScreenshot', {format: 'png'})).data; }
    async close(send) { await this.send('Page.close'); }
}
export {sleep};
