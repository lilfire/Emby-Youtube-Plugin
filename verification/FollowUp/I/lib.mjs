// Shared helpers for chapter I integration runs against the isolated server.
import {readFile} from 'node:fs/promises';
import {spawnSync} from 'node:child_process';
import {readFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {sleep} from './cdp.mjs';

export const here = import.meta.dirname;
export const repository = resolve(here, '../../..');
export const isolated = resolve(repository, 'verification/WatchState/bin/emby-isolated');
export const base = 'http://127.0.0.1:18096/emby';
export const web = 'http://127.0.0.1:18096/web/index.html';
export const personalRoot = resolve(isolated, 'data/data/youtube-personal');
export const configPath = resolve(isolated, 'data/plugins/configurations/Emby.YouTubePlugin.xml');
const auth = JSON.parse((await readFile(resolve(isolated, 'test-auth.json'), 'utf8')).replace(/^\uFEFF/, ''));
export const adminToken = auth.Token;
export const tools = {
    PersonalYouTubeDownloaderPath: resolve(repository, 'verification/PersonalChannels/bin/media-tools/yt-dlp.exe'),
    PersonalYouTubeFfmpegPath: resolve(isolated, 'server/system/ffmpeg.exe'),
    PersonalYouTubeNodePath: 'C:\\Program Files\\nodejs\\node.exe'
};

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
export function server(action) {
    // No inherited pipes: the started EmbyServer would keep them open.
    const output = resolve(here, 'bin/server-result.json');
    const result = spawnSync('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve(here, 'Server.ps1'), '-Action', action, '-Output', output], {stdio: 'ignore'});
    if (result.status !== 0) throw Error('Server.ps1 ' + action + ' failed: ' + result.status);
    return JSON.parse(readFileSync(output, 'utf8').replace(/^﻿/, ''));
}
export async function waitServer(timeout = 60000) {
    const deadline = Date.now() + timeout;
    while (Date.now() < deadline) { try { if ((await request('System/Info/Public', {token: null})).status === 200) return; } catch {} await sleep(250); }
    throw Error('Isolated server unavailable');
}
export async function login(name) {
    const result = await call('Users/AuthenticateByName', {token: null, method: 'POST', body: {Username: name, Pw: ''}, device: 'followup-i-http-' + name});
    return result;
}
export async function ensureUser(name, administrator) {
    const existing = (await call('Users')).find(user => user.Name === name);
    const user = existing || await call('Users/New', {method: 'POST', body: {Name: name}});
    const policy = (await call('Users/' + user.Id)).Policy;
    Object.assign(policy, {IsAdministrator: administrator, EnableAllFolders: false, EnabledFolders: [], EnableRemoteControlOfOtherUsers: false, EnableSharedDeviceControl: false});
    await call('Users/' + user.Id + '/Policy', {method: 'POST', body: policy});
    const check = (await call('Users/' + user.Id)).Policy;
    if (check.IsAdministrator !== administrator) throw Error('Policy readback failed for ' + name);
    return user.Id;
}

// Log in through the real Emby web login form and wait for the home screen.
export async function webLogin(page, name) {
    await page.goto(web + '#!/startup/manuallogin.html?serverId=faa414b10408459bae6e69dcc5ddcd6e');
    await page.waitFor(`!!${visible('form input[type=text]')}`, 20000, 'manual login form');
    await page.eval(`const n = ${visible('form input[type=text]')}; n.value = ${JSON.stringify(name)}; n.dispatchEvent(new Event('input', {bubbles: true}));
        const form = n.closest('form'); const p = form.querySelector('input[type=password]'); if (p) p.value = '';
        form.querySelector('button[type=submit]').click(); return true;`);
    await page.waitFor(`!location.hash.includes('login') && window.ApiClient && ApiClient.getCurrentUserId()`, 20000, 'login of ' + name);
    return page.eval(`return ApiClient.getCurrentUserId();`);
}
export async function openPersonal(page) {
    await page.goto(web + '#!/configurationpage?name=YouTubePersonalSettings-alpha1');
    await page.waitFor(`(() => { const s = [...document.querySelectorAll('.ytPersonalSave')].find(e => e.offsetParent); return s && !s.disabled; })()`, 20000, 'personal settings loaded');
}
// Scope DOM queries to the visible personal page (Emby keeps old views in DOM).
export const visible = selector => `[...document.querySelectorAll(${JSON.stringify(selector)})].find(e => e.offsetParent || e.getClientRects().length)`;
export async function personalState(page) {
    return page.eval(`const v = ${visible('.ytPersonalForm')}; const root = v && v.closest('.view');
        const t = s => { const e = root && root.querySelector(s); return e ? e.textContent : null; };
        return {job: t('.ytPersonalAvailability'), status: t('.ytPersonalStatus'), key: t('.ytPersonalKeyStatus'), limits: t('.ytPersonalLimits'),
            channels: root && root.querySelector('#ytPersonalChannels').value, keyValue: root && root.querySelector('#ytPersonalApiKey').value,
            saveDisabled: root && root.querySelector('.ytPersonalSave').disabled, deleteDisabled: root && root.querySelector('.ytPersonalDelete').disabled,
            user: window.ApiClient && ApiClient.getCurrentUserId()};`);
}
export async function submitPersonal(page, {key, channels, clear = false}) {
    await page.eval(`const v = ${visible('.ytPersonalForm')}; const root = v.closest('.view');
        if (${JSON.stringify(key)} !== null) root.querySelector('#ytPersonalApiKey').value = ${JSON.stringify(key ?? '')};
        if (${JSON.stringify(channels)} !== null) root.querySelector('#ytPersonalChannels').value = ${JSON.stringify((channels || []).join('\n'))};
        root.querySelector('.ytPersonalClearKey').checked = ${clear};
        root.querySelector('.ytPersonalSave').click(); return true;`);
}
export async function waitJob(page, predicate, timeout = 120000, label = 'job text') {
    const deadline = Date.now() + timeout; let state;
    while (Date.now() < deadline) { state = await personalState(page); if (predicate(state)) return state; await sleep(300); }
    throw Error('Timeout: ' + label + ' last=' + JSON.stringify(state));
}
export async function readConfig() { return readFile(configPath, 'utf8'); }
export const channel = letter => 'UC' + letter.repeat(22);
