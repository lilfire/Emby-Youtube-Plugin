// Shared helpers for chapter I integration runs against the isolated server.
import {readFile} from 'node:fs/promises';
import {resolve} from 'node:path';

export const here = import.meta.dirname;
export const repository = resolve(here, '../../..');
export const isolated = resolve(repository, 'verification/WatchState/bin/emby-isolated');
export const base = 'http://127.0.0.1:18096/emby';
export const web = 'http://127.0.0.1:18096/web/index.html';
const auth = JSON.parse((await readFile(resolve(isolated, 'test-auth.json'), 'utf8')).replace(/^\uFEFF/, ''));
export const adminToken = auth.Token;
export async function request(path, {token = adminToken, method = 'GET', body, raw, device} = {}) {
    const headers = {};
    if (device) headers['Authorization'] = `MediaBrowser Client="Follow-up I HTTP", Device="Isolated", DeviceId="${device}", Version="1"`;
    if (token) headers['X-Emby-Token'] = token;
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    const response = await fetch(base + '/' + path, {method, headers, body: body === undefined ? undefined : (raw ? body : JSON.stringify(body))});
    const text = await response.text();
    let json = null; try { json = text ? JSON.parse(text) : null; } catch {}
    return {status: response.status, text, json};
}
export async function call(path, options) {
    const result = await request(path, options);
    if (result.status !== 200 && result.status !== 204) throw Error(`HTTP ${result.status} ${path}: ${result.text.slice(0, 200)}`);
    return result.json;
}
export async function serverId() {
    const {Id} = await call('System/Info/Public', {token: null});
    if (!/^[a-f0-9]{32}$/i.test(Id)) throw Error('Expected an isolated Emby server ID');
    return Id;
}

// Log in through the real Emby web login form and wait for the home screen.
export async function webLogin(page, name) {
    await page.goto(web + '#!/startup/manuallogin.html?serverId=' + await serverId());
    await page.waitFor(`!!${visible('form input[type=text]')}`, 20000, 'manual login form');
    await page.eval(`const n = ${visible('form input[type=text]')}; n.value = ${JSON.stringify(name)}; n.dispatchEvent(new Event('input', {bubbles: true}));
        const form = n.closest('form'); const p = form.querySelector('input[type=password]'); if (p) p.value = '';
        form.querySelector('button[type=submit]').click(); return true;`);
    await page.waitFor(`!location.hash.includes('login') && window.ApiClient && ApiClient.getCurrentUserId()`, 20000, 'login of ' + name);
    return page.eval(`return ApiClient.getCurrentUserId();`);
}
// Scope DOM queries to the visible personal page (Emby keeps old views in DOM).
export const visible = selector => `[...document.querySelectorAll(${JSON.stringify(selector)})].find(e => e.offsetParent || e.getClientRects().length)`;
