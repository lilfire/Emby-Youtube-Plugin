// Chapter I: actual isolated Windows Emby 4.10.1.0, production plugin DLL,
// real Emby web client in headless Edge (CDP), real HTTP and on-disk state.
// Catalog transport is the controlled FollowUpIFixture handler (no Google);
// media extraction uses real yt-dlp/FFmpeg/Node against a public test video.
// Usage: node Run-Integration.mjs <admin|errors|concurrency|metadata|cleanup>
import {writeFile, copyFile, rm, mkdir, readFile, stat} from 'node:fs/promises';
import {existsSync} from 'node:fs';
import {createHash} from 'node:crypto';
import {resolve} from 'node:path';
import {launch, sleep} from './cdp.mjs';
import * as l from './lib.mjs';

const phase = process.argv[2];
const rows = [];
let failures = 0;
function row(label, pass, values = {}) { rows.push({Label: label, Pass: !!pass, ...values}); if (!pass) { failures++; console.log('FAIL ' + label + ' ' + JSON.stringify(values).slice(0, 400)); } else console.log('ok   ' + label); }
const note = (label, values) => { rows.push({Label: label, Informational: true, ...values}); console.log('info ' + label); };
const sha = async path => createHash('sha256').update(await readFile(path)).digest('hex').toUpperCase();
const personalFields = json => Object.fromEntries(Object.entries(json).filter(([key]) => key.startsWith('PersonalYouTube')));
const pluginId = 'B2C3D4E5-F6A7-4B5C-9D0E-1F2A3B4C5D6E';
const ids = {};
async function users() {
    ids.admin = await l.ensureUser('followup-i-admin', true);
    ids.a = await l.ensureUser('followup-i-a', false);
    ids.b = await l.ensureUser('followup-i-b', false);
    ids.tokenA = (await l.login('followup-i-a')).AccessToken;
    ids.tokenB = (await l.login('followup-i-b')).AccessToken;
}
const leaks = text => ['synthetic provider detail', 'followup-i-rejected', 'followup-i-quota', 'followup-i-provider', 'followup-i-ok', 'followup-i-hold', 'googleapis', 'yt-dlp.exe', 'youtube-personal'].filter(value => String(text).includes(value));
async function pageLeaks(page) { return leaks(await page.eval(`return document.body.innerText + [...document.querySelectorAll('input,textarea')].map(e => e.value).join(' ');`)); }
async function job(token = ids.tokenA) { return l.call('YouTubePlugin/MyJob', {token}); }
async function profile(token = ids.tokenA) { return l.call('YouTubePlugin/MyProfile', {token}); }
async function waitJobState(states, token = ids.tokenA, timeout = 180000) {
    const deadline = Date.now() + timeout; let value;
    while (Date.now() < deadline) { value = await job(token); if (states.includes(value.State)) return value; await sleep(250); }
    throw Error('Job did not reach ' + states + ': ' + JSON.stringify(value));
}
// Submit through the real form, then wait for the server job of exactly that revision.
async function saveAndWait(page, input, terminal = ['Ready', 'Failed', 'Cancelled'], timeout = 240000) {
    const before = await profile();
    await l.submitPersonal(page, input);
    let saved; const deadline = Date.now() + 20000;
    while (Date.now() < deadline) { saved = await profile(); if (saved.Revision > before.Revision) break; await sleep(150); }
    if (!(saved.Revision > before.Revision)) throw Error('Form save did not create a new revision');
    const end = Date.now() + timeout; let value;
    while (Date.now() < end) { value = await job(); if (value.ProfileRevision === saved.Revision && terminal.includes(value.State)) break; await sleep(250); }
    if (!(value.ProfileRevision === saved.Revision && terminal.includes(value.State))) throw Error('Job for revision ' + saved.Revision + ' not terminal: ' + JSON.stringify(value));
    return {revision: saved.Revision, job: value};
}
async function controlsReady() {
    const deadline = Date.now() + 30000;
    while (Date.now() < deadline) { const value = await status(); if (value.Creation.Installed && value.References.Installed && value.Lists.Installed) return; await sleep(200); }
    throw Error('Production controls not installed after restart');
}
async function adminSave(body, token = l.adminToken) { return l.request('YouTubePlugin/SaveConfiguration', {token, method: 'POST', body}); }
async function status() { return l.call('YouTubePlugin/PersonalServerStatus'); }
async function restart() { l.server('Stop'); l.server('Start'); await l.waitServer(); }
const limits = {PersonalYouTubeMaxVideos: 5, PersonalYouTubeMaxVideoBytes: 2 * 1048576, PersonalYouTubeMaxCollectionBytes: 4 * 1048576, PersonalYouTubeMaxStorageBytes: 16 * 1048576};

async function adminPhase(browser) {
    const page = await browser.newPage();
    await l.webLogin(page, 'followup-i-admin');
    await page.goto(l.web + '#!/configurationpage?name=YouTubeConfiguration-alpha1');
    const statusText = () => page.eval(`const e = ${l.visible('.ytPersonalServerStatus')}; return e ? e.textContent : null;`);
    await page.waitFor(`(${l.visible('.ytPersonalServerStatus')} || {}).textContent?.startsWith('Saved alpha setting')`, 20000, 'admin status');
    const initial = await statusText();
    row('Admin UI status before setup: alpha disabled, worker stopped, controls installed, tools missing',
        initial.includes('disabled') && initial.includes('Worker: stopped') && initial.includes('controls: installed') && initial.includes('files: missing'), {Text: initial});

    // UI-side limit validation must not POST.
    const xmlBefore = await sha(l.configPath);
    const setField = (id, value) => page.eval(`const e = ${l.visible('#' + id)}; ${typeof value === 'boolean' ? `e.checked = ${value}` : `e.value = ${JSON.stringify(String(value))}`}; e.dispatchEvent(new Event('change', {bubbles: true})); return true;`);
    const adminStatus = () => page.eval(`const e = ${l.visible('#youtubeConfigurationStatus')} || document.querySelector('#youtubeConfigurationStatus'); return e ? e.textContent : null;`);
    await setField('numPersonalYouTubeMaxVideoMiB', 10); await setField('numPersonalYouTubeMaxCollectionMiB', 5);
    await sleep(2500);
    row('Admin UI rejects video > collection locally without saving', (await adminStatus())?.startsWith('Invalid personal YouTube limits') && await sha(l.configPath) === xmlBefore, {Status: await adminStatus()});
    await page.goto(l.web + '#!/configurationpage?name=YouTubeConfiguration-alpha1');
    await page.waitFor(`(${l.visible('.ytPersonalServerStatus')} || {}).textContent?.startsWith('Saved alpha setting')`, 20000, 'admin status reload');

    // Server-side validation through real HTTP: rejection and no mutation.
    const readback = async () => personalFields(await l.call(`Plugins/${pluginId}/Configuration`));
    const fieldsBefore = await readback();
    const invalid = {
        'relative tool path': {PersonalYouTubeDownloaderPath: 'yt-dlp.exe'},
        'missing absolute tool': {PersonalYouTubeDownloaderPath: resolve(l.here, 'bin/missing-tool.exe')},
        'directory as tool': {PersonalYouTubeNodePath: l.here},
        'control character in path': {PersonalYouTubeFfmpegPath: l.tools.PersonalYouTubeFfmpegPath + '\n'},
        'enable without tools': {PersonalYouTubeAlphaEnabled: true},
        'video over collection': {PersonalYouTubeMaxVideoBytes: 8 * 1048576, PersonalYouTubeMaxCollectionBytes: 4 * 1048576, PersonalYouTubeMaxStorageBytes: 16 * 1048576},
        'zero videos': {PersonalYouTubeMaxVideos: 0},
        'storage over maximum': {PersonalYouTubeMaxStorageBytes: 1099511627777},
        'valid tools plus invalid limit (atomic)': {...l.tools, PersonalYouTubeMaxVideos: 10001}
    };
    for (const [name, body] of Object.entries(invalid)) {
        const result = await adminSave(body);
        row('HTTP rejects ' + name + ' without mutation', result.status === 400 && await sha(l.configPath) === xmlBefore && JSON.stringify(await readback()) === JSON.stringify(fieldsBefore),
            {Status: result.status, Body: result.text.slice(0, 160)});
    }
    const malformed = await l.request('YouTubePlugin/SaveConfiguration', {method: 'POST', body: '{"PersonalYouTubeMaxVideos":', raw: true});
    row('HTTP rejects malformed JSON with fixed message', malformed.status === 400 && malformed.text.includes('Malformed YouTube configuration payload') && await sha(l.configPath) === xmlBefore, {Status: malformed.status, Body: malformed.text.slice(0, 160)});
    for (const [who, token] of [['ordinary user', ids.tokenA], ['anonymous', null]]) {
        const result = await adminSave({...l.tools, PersonalYouTubeAlphaEnabled: true}, token);
        row('HTTP denies ' + who + ' configuration save without mutation', [401, 403].includes(result.status) && await sha(l.configPath) === xmlBefore, {Status: result.status});
        const serverStatus = await l.request('YouTubePlugin/PersonalServerStatus', {token});
        row('PersonalServerStatus denies ' + who, [401, 403].includes(serverStatus.status) && !serverStatus.text.includes('Creation'), {Status: serverStatus.status, Body: serverStatus.text.slice(0, 80)});
    }

    // Valid save through the real admin form and autosave.
    await setField('txtPersonalYouTubeDownloaderPath', l.tools.PersonalYouTubeDownloaderPath);
    await setField('txtPersonalYouTubeFfmpegPath', l.tools.PersonalYouTubeFfmpegPath);
    await setField('txtPersonalYouTubeNodePath', l.tools.PersonalYouTubeNodePath);
    await setField('numPersonalYouTubeMaxVideos', 5); await setField('numPersonalYouTubeMaxVideoMiB', 2);
    await setField('numPersonalYouTubeMaxCollectionMiB', 4); await setField('numPersonalYouTubeMaxStorageMiB', 16);
    await setField('chkPersonalYouTubeAlphaEnabled', true);
    await page.waitFor(`(${l.visible('#youtubeConfigurationStatus')} || document.querySelector('#youtubeConfigurationStatus') || {}).textContent?.startsWith('Saved automatically')`, 20000, 'admin autosave');
    const xml = await l.readConfig();
    const expected = {...l.tools, PersonalYouTubeAlphaEnabled: true, ...limits};
    const persisted = Object.entries(expected).every(([key, value]) => xml.includes(`<${key}>${value}</${key}>`));
    row('Admin form saves tools, limits and alpha to the plugin XML', persisted, {Fields: Object.keys(expected)});
    const live = await status();
    row('Saved alpha setting is visible before restart; worker not started until restart', live.AlphaEnabled && !live.WorkerRunning && live.MediaToolsAvailable, {Status: {AlphaEnabled: live.AlphaEnabled, WorkerRunning: live.WorkerRunning, MediaToolsAvailable: live.MediaToolsAvailable}});

    // Restart with alpha enabled and no personal profiles: production worker starts; no catalog request is possible.
    const profiles = existsSync(l.personalRoot) ? (await import('node:fs')).readdirSync(l.personalRoot).filter(name => name.endsWith('.json')) : [];
    if (profiles.length) throw Error('Refusing alpha-enabled restart with personal profiles present');
    await restart();
    const early = await status(); const startedAt = Date.now(); let after = early;
    while (!after.WorkerRunning && Date.now() - startedAt < 30000) { await sleep(250); after = await status(); }
    note('Worker start delay after HTTP is reachable', {FirstStatusWorkerRunning: early.WorkerRunning, SecondsUntilRunning: (Date.now() - startedAt) / 1000});
    const xmlAfter = await l.readConfig();
    row('Configuration persists across restart', Object.entries(expected).every(([key, value]) => xmlAfter.includes(`<${key}>${value}</${key}>`)));
    row('After restart: production worker running with controls and tool files', after.AlphaEnabled && after.WorkerRunning && after.Creation.Installed && after.References.Installed && after.Lists.Installed && after.MediaToolsAvailable,
        {Status: {AlphaEnabled: after.AlphaEnabled, WorkerRunning: after.WorkerRunning, MediaToolsAvailable: after.MediaToolsAvailable}});
    await l.webLogin(page, 'followup-i-admin');
    await page.goto(l.web + '#!/configurationpage?name=YouTubeConfiguration-alpha1');
    await page.waitFor(`(${l.visible('.ytPersonalServerStatus')} || {}).textContent?.startsWith('Saved alpha setting')`, 20000, 'admin status after restart');
    const running = await statusText();
    row('Admin UI shows enabled, running, installed controls and tool files after restart', running.includes('enabled') && running.includes('Worker: running') && running.includes('controls: installed') && running.includes('files: available'), {Text: running});
    const userJob = await job();
    row('Ordinary user sees Idle (worker running, no profile) instead of Disabled', userJob.State === 'Idle', {State: userJob.State});

    // Executability/version are not attested: a non-executable existing file is accepted.
    const notExecutable = resolve(l.here, 'bin/not-an-executable.exe');
    await writeFile(notExecutable, 'synthetic text, not a program');
    const accepted = await adminSave({PersonalYouTubeDownloaderPath: notExecutable});
    const fake = await status();
    row('Finding reproduced: non-executable downloader file accepted and reported as available', accepted.status === 200 && fake.MediaToolsAvailable === true, {Status: accepted.status, MediaToolsAvailable: fake.MediaToolsAvailable});
    note('Tool version tracking', {ReportedFields: Object.keys(fake), VersionReported: Object.keys(fake).some(key => /version/i.test(key))});
    ids.notExecutable = notExecutable;

    // Disabled worker after restart.
    const disabled = await adminSave({PersonalYouTubeAlphaEnabled: false, PersonalYouTubeDownloaderPath: l.tools.PersonalYouTubeDownloaderPath});
    row('Disable alpha via HTTP', disabled.status === 200);
    await rm(notExecutable);
    await restart();
    const off = await status();
    row('After restart with alpha disabled: worker stopped, controls still installed', !off.AlphaEnabled && !off.WorkerRunning && off.Creation.Installed && off.MediaToolsAvailable, {Status: {AlphaEnabled: off.AlphaEnabled, WorkerRunning: off.WorkerRunning}});
    ids.tokenA = (await l.login('followup-i-a')).AccessToken;
    const userPage = await browser.newPage('about:blank', await browser.newContext());
    await l.webLogin(userPage, 'followup-i-a'); await l.openPersonal(userPage);
    const disabledText = await l.waitJob(userPage, state => state.job === 'Personlige biblioteker er ikke aktivert på serveren.', 20000, 'disabled');
    row('User UI shows worker disabled after restart', true, {Text: disabledText.job});
}

async function errorsPhase(browser) {
    const started = await l.call('FollowUpI/Jobs', {method: 'POST'});
    row('Fixture starts production JobRuntime with saved configuration', started.Started && !started.ReplacedProductionRuntime, started);
    const context = await browser.newContext();
    const page = await browser.newPage('about:blank', context);
    await l.webLogin(page, 'followup-i-a'); await l.openPersonal(page);
    row('User page shows admin limits from MyProfile readback', (await l.personalState(page)).limits.includes('opptil 5 videoer totalt, minst 5 per kanal når kanalen har så mange, høyst 2 MiB per video og 4 MiB'), {Text: (await l.personalState(page)).limits});
    const expectFailure = async (label, key, code, text, prepare) => {
        if (prepare) await prepare();
        const {job: view} = await saveAndWait(page, {key, channels: [l.channel('a')]});
        const state = await l.waitJob(page, value => value.job === text, 20000, label);
        const raw = JSON.stringify(view);
        row('Real worker error shown: ' + label, view.State === 'Failed' && view.ErrorCode === code && state.keyValue === '' && !(await pageLeaks(page)).length && !leaks(raw).length,
            {ErrorCode: view.ErrorCode, Text: state.job, Leaks: await pageLeaks(page)});
    };
    await expectFailure('key rejected', 'followup-i-rejected', 'YouTubeKeyRejected', 'YouTube avviste nøkkelen. Kontroller at YouTube Data API v3 er aktivert og at nøkkelen tillater serveren.');
    await expectFailure('quota exceeded', 'followup-i-quota', 'YouTubeQuotaExceeded', 'YouTube rapporterer at kvoten eller forespørselsgrensen er nådd. Prøv igjen senere.');
    await expectFailure('provider failure', 'followup-i-provider', 'YouTubeRequestFailed', 'Kunne ikke hente kanalene fra YouTube. Kontroller nøkkelen og prøv igjen.');

    // Tools: configured file removed after a valid save.
    const copy = resolve(l.here, 'bin/tools-copy/ffmpeg.exe');
    await mkdir(resolve(copy, '..'), {recursive: true});
    await expectFailure('media tools removed', 'followup-i-ok', 'MediaToolsUnavailable', 'Administrator må konfigurere yt-dlp, FFmpeg og Node.js på serveren.', async () => {
        await copyFile(l.tools.PersonalYouTubeFfmpegPath, copy);
        if ((await adminSave({PersonalYouTubeFfmpegPath: copy})).status !== 200) throw Error('Tool copy save failed');
        await rm(copy);
    });
    row('Admin status reports missing tool file', (await status()).MediaToolsAvailable === false);
    if ((await adminSave({PersonalYouTubeFfmpegPath: l.tools.PersonalYouTubeFfmpegPath})).status !== 200) throw Error('Tool restore failed');

    // Shared budget consumed by synthetic staging bytes.
    await expectFailure('storage budget exhausted', null, 'StorageBudgetExceeded', 'Serverens lagringsbudsjett for personlig YouTube er brukt opp. Kontakt administrator.',
        () => l.call('FollowUpI/Filler', {method: 'POST', body: {Bytes: 16 * 1048576}}));
    await l.call('FollowUpI/Filler', {method: 'POST', body: {Bytes: 0}});

    // Positive control: Ready with real media, owner-only.
    const {job: view} = await saveAndWait(page, {key: 'followup-i-ok', channels: [l.channel('a')]});
    const ready = await l.waitJob(page, value => value.job?.startsWith('Biblioteket er klart'), 20000, 'ready');
    const views = await l.call(`Users/${ids.b}/Views`, {token: ids.tokenB});
    row('Positive control: Ready shown with one video; B views exclude A library', view.State === 'Ready' && view.TotalVideos === 1 && !views.Items.some(item => String(item.Id) === String(view.LibraryId)),
        {Text: ready.job, LibraryId: view.LibraryId});
    const bJob = await job(ids.tokenB);
    row('Foreign control: B job status is B-owned and empty', bJob.OwnerUserId.replace(/-/g, '') === ids.b && bJob.State === 'Idle', {State: bJob.State});

    // Publication failure: block the generation media directory while the catalog is held.
    await l.call('FollowUpI/Catalog', {method: 'POST', body: {Arm: true}});
    const held = saveAndWait(page, {key: 'followup-i-hold', channels: [l.channel('a')]});
    await waitFor(async () => (await l.call('FollowUpI/Catalog')).Held, 'catalog held');
    const blocked = await l.call('FollowUpI/BlockPublication', {method: 'POST', body: {OwnerUserId: ids.a}});
    await l.call('FollowUpI/Catalog', {method: 'POST', body: {Release: true}});
    const {job: publishView} = await held;
    const failedPublish = await l.waitJob(page, value => value.job === 'Serveren kunne ikke klargjøre eller publisere biblioteket. Kontakt administrator.', 20000, 'publish failure');
    row('Real publication failure shown as RefreshFailed without detail', blocked.Blocked && publishView.ErrorCode === 'RefreshFailed' && !(await pageLeaks(page)).length, {Text: failedPublish.job, Catalog: await l.call('FollowUpI/Catalog')});
    await l.call('FollowUpI/BlockPublication', {method: 'POST', body: {OwnerUserId: ids.a, Remove: true}});
    const {job: retriedJob} = await saveAndWait(page, {key: 'followup-i-ok', channels: [l.channel('a')]});
    const retried = await l.waitJob(page, value => value.job?.startsWith('Biblioteket er klart') || value.job?.startsWith('Serveren kunne'), 20000, 'retry after publish failure');
    row('Retry after publication failure reaches Ready', retriedJob.State === 'Ready' && retried.job.startsWith('Biblioteket er klart'), {Text: retried.job, Job: retriedJob});

    // Missing native control (real Harmony unpatch) and admin status.
    const lost = await l.call('FollowUpI/RemoveCreationPatch', {method: 'POST'});
    const lostStatus = await status();
    row('Patch loss reported by status as unavailable', !lost.Installed && !lostStatus.Creation.Installed && lostStatus.Creation.Error === 'PatchLost', {Creation: lostStatus.Creation});
    const adminPage = await browser.newPage('about:blank', await browser.newContext());
    await l.webLogin(adminPage, 'followup-i-admin');
    await adminPage.goto(l.web + '#!/configurationpage?name=YouTubeConfiguration-alpha1');
    await adminPage.waitFor(`(${l.visible('.ytPersonalServerStatus')} || {}).textContent?.startsWith('Saved alpha setting')`, 20000, 'admin status patch lost');
    const lostText = await adminPage.eval(`return ${l.visible('.ytPersonalServerStatus')}.textContent;`);
    row('Admin UI shows required controls unavailable', lostText.includes('Required controls: unavailable'), {Text: lostText});
    await expectFailure('native control missing', 'followup-i-ok', 'RefreshFailed', 'Serveren kunne ikke klargjøre eller publisere biblioteket. Kontakt administrator.');

    // Restart restores the patch; the fixture runtime recovers the failed profile.
    await l.call('FollowUpI/Jobs', {method: 'DELETE'});
    await restart();
    await controlsReady();
    await l.call('FollowUpI/Jobs', {method: 'POST'});
    const recovered = await waitJobState(['Ready', 'Failed']);
    row('Restart restores controls and recovery republishes', recovered.State === 'Ready' && (await status()).Creation.Installed, {Job: recovered});
    const pageAfter = await l.waitJob(page, value => value.job?.startsWith('Biblioteket er klart'), 60000, 'ui after restart');
    row('Open browser tab recovers display after restart without reload', true, {Text: pageAfter.job});

    // Hard kill while fetching, then recovery.
    await l.call('FollowUpI/Catalog', {method: 'POST', body: {Arm: true}});
    await l.submitPersonal(page, {key: 'followup-i-hold', channels: [l.channel('a')]});
    await waitFor(async () => (await l.call('FollowUpI/Catalog')).Held, 'catalog held before kill');
    const fetching = await l.personalState(page);
    l.server('Kill');
    const down = await l.waitJob(page, value => value.job === 'Kunne ikke hente jobbstatus.', 30000, 'server down text');
    row('Server down while job runs: UI shows status unavailable, keeps form', true, {Before: fetching.job, Down: down.job, Channels: down.channels});
    l.server('Start'); await l.waitServer(); await controlsReady();
    await l.call('FollowUpI/Catalog', {method: 'POST', body: {Arm: true}});
    await l.call('FollowUpI/Jobs', {method: 'POST'});
    await waitFor(async () => (await l.call('FollowUpI/Catalog')).Held, 'catalog held after recovery');
    await l.call('FollowUpI/Catalog', {method: 'POST', body: {Release: true}});
    const afterKill = await waitJobState(['Ready', 'Failed']);
    const uiAfterKill = await l.waitJob(page, value => value.job?.startsWith('Biblioteket er klart') || value.job?.startsWith('Oppdateringen mislyktes') || value.job?.startsWith('Serveren'), 60000, 'ui after kill');
    row('Recovery after hard kill during Fetching reaches Ready and UI follows', afterKill.State === 'Ready' && uiAfterKill.job.startsWith('Biblioteket er klart'), {Job: afterKill, Text: uiAfterKill.job});
}
async function waitFor(check, label, timeout = 60000) {
    const deadline = Date.now() + timeout;
    while (Date.now() < deadline) { if (await check()) return; await sleep(200); }
    throw Error('Timeout ' + label);
}

async function concurrencyPhase(browser) {
    try { await l.call('FollowUpI/Jobs', {method: 'POST'}); } catch (error) { if (!String(error).includes('already')) throw error; }
    const context = await browser.newContext();
    const one = await browser.newPage('about:blank', context);
    await l.webLogin(one, 'followup-i-a');
    const two = await browser.newPage('about:blank', context);
    await l.openPersonal(one); await l.openPersonal(two);
    const start = await profile();
    // Two tabs, same revision: the first save wins, the second gets a native 409.
    await l.submitPersonal(one, {key: null, channels: [l.channel('a'), l.channel('c')]});
    await l.waitJob(one, value => value.status === 'Lagret. Biblioteket oppdateres når personlig YouTube er aktivert.', 20000, 'tab one saved');
    await l.submitPersonal(two, {key: 'followup-i-ok', channels: [l.channel('d')]});
    const conflict = await l.waitJob(two, value => value.status === 'Innstillingene er endret i en annen økt. Last inn på nytt.', 20000, 'tab two conflict');
    const afterConflict = await profile();
    row('Concurrent tabs: second save rejected with 409, first persisted, key retained', afterConflict.Revision === start.Revision + 1 && afterConflict.Channels.join() === [l.channel('a'), l.channel('c')].join() && afterConflict.HasApiKey && conflict.saveDisabled && conflict.keyValue === '',
        {Before: start.Revision, After: afterConflict.Revision, Channels: afterConflict.Channels.length, Text: conflict.status});
    const stale = await l.waitJob(two, value => value.job === 'Innstillingene er endret i en annen økt. Last inn på nytt.' || value.saveDisabled, 20000, 'tab two stale');
    row('Stale tab after conflict: save disabled and old job text cleared', stale.saveDisabled && !String(stale.job).startsWith('Biblioteket'), {Job: stale.job, SaveDisabled: stale.saveDisabled});
    const raw = await l.request('YouTubePlugin/MyProfile', {token: ids.tokenA, method: 'POST', body: {ExpectedRevision: start.Revision, Channels: [l.channel('e')]}});
    row('Native server rejects stale revision directly (409, no mutation)', raw.status === 409 && (await profile()).Revision === afterConflict.Revision, {Status: raw.status, Body: raw.text});

    // Double submit in one tab: one mutation only.
    await l.openPersonal(one);
    const beforeDouble = await profile();
    await one.eval(`const root = ${l.visible('.ytPersonalForm')}.closest('.view'); root.querySelector('#ytPersonalChannels').value = ${JSON.stringify(l.channel('a'))};
        const save = root.querySelector('.ytPersonalSave'); save.click(); save.disabled = false; save.click(); root.querySelector('.ytPersonalForm').requestSubmit(); return true;`);
    await l.waitJob(one, value => value.status?.startsWith('Lagret'), 20000, 'double save');
    await sleep(1500);
    const afterDouble = await profile();
    row('Double save in one tab: exactly one native revision', afterDouble.Revision === beforeDouble.Revision + 1, {Before: beforeDouble.Revision, After: afterDouble.Revision});

    // Delete from a stale tab is rejected; double confirm deletes once.
    await l.openPersonal(two);
    await l.submitPersonal(one, {key: null, channels: [l.channel('a')]});
    await l.waitJob(one, value => value.status?.startsWith('Lagret'), 20000, 'save before stale delete');
    const clickDelete = page => page.eval(`${l.visible('.ytPersonalForm')}.closest('.view').querySelector('.ytPersonalDelete').click(); return true;`);
    await clickDelete(two); await clickDelete(two);
    const staleDelete = await l.waitJob(two, value => value.status === 'Innstillingene er endret. Last inn på nytt før sletting.', 20000, 'stale delete');
    row('Stale tab delete rejected with conflict; profile not deleted', (await profile()).State !== 'Deleted', {Text: staleDelete.status});

    // Session revocation (real token invalidation) while the page polls.
    await waitJobState(['Ready', 'Failed']);
    await l.openPersonal(one);
    const devices = await l.call('Devices');
    const device = (devices.Items || []).filter(item => String(item.LastUserId).replace(/-/g, '') === ids.a && /Edg|Chrome|Emby Web/i.test(item.AppName + item.Name));
    note('Browser devices for A', {Count: device.length, Apps: device.map(item => item.AppName)});
    for (const item of device) await l.call('Devices?Id=' + encodeURIComponent(item.Id), {method: 'DELETE'});
    const expired = await l.waitJob(one, value => value.job === 'Økten er utløpt eller tilgangen er fjernet. Logg inn på nytt.' || !value.user || value.channels === null, 30000, 'session revoked');
    const location = await one.eval('return location.hash;');
    row('Revoked session: private fields cleared, no key/channels left in DOM', !expired.channels && !expired.keyValue, {Job: expired.job, Channels: expired.channels, Location: location, Leaks: await pageLeaks(one)});
    const after401 = await l.request('YouTubePlugin/MyProfile', {token: await one.eval('return ApiClient.accessToken && ApiClient.accessToken();')});
    note('Old browser token after revocation', {Status: after401.status});

    // Account switch in the same browser: B never sees A channels.
    const switchPage = await browser.newPage('about:blank', await browser.newContext());
    await l.webLogin(switchPage, 'followup-i-a'); await l.openPersonal(switchPage);
    const aView = await l.personalState(switchPage);
    await switchPage.eval('return ApiClient.logout().then(() => true);');
    await l.webLogin(switchPage, 'followup-i-b'); await l.openPersonal(switchPage);
    const bView = await l.personalState(switchPage);
    row('Account switch in one browser: B page has no A channels or job', aView.channels.includes(l.channel('a')) && !bView.channels.includes(l.channel('a')) && !String(bView.job).startsWith('Biblioteket er klart'), {A: aView.job, B: bView.job});

    // Persistence across restart.
    const persisted = await profile();
    await l.call('FollowUpI/Jobs', {method: 'DELETE'});
    await restart();
    ids.tokenA = (await l.login('followup-i-a')).AccessToken;
    const reread = await profile();
    row('Profile revision, channels and stored key persist across restart', reread.Revision === persisted.Revision && reread.Channels.join() === persisted.Channels.join() && reread.HasApiKey === persisted.HasApiKey && reread.KeyRevision === persisted.KeyRevision,
        {Revision: reread.Revision, KeyRevision: reread.KeyRevision});
}

async function metadataPhase(browser) {
    try { await l.call('FollowUpI/Jobs', {method: 'POST'}); } catch (error) { if (!String(error).includes('already')) throw error; }
    const description = 'Amp: Rock & roll | Encoded: Rock &amp; roll | Numeric: &#169; &#x263A; | Tag: <b>bold</b> | Script: <script>alert(1)</script> | Encoded script: &lt;script&gt;x&lt;/script&gt; | Quote: "q" \'s\'';
    await l.call('FollowUpI/Catalog', {method: 'POST', body: {Description: description}});
    const page = await browser.newPage('about:blank', await browser.newContext());
    await l.webLogin(page, 'followup-i-a'); await l.openPersonal(page);
    const {job: view} = await saveAndWait(page, {key: 'followup-i-ok', channels: [l.channel('a')]});
    if (view.State !== 'Ready') throw Error('Metadata publication failed: ' + JSON.stringify(view));
    const items = await l.call(`Users/${ids.a}/Items?ParentId=${view.LibraryId}&Recursive=true&IncludeItemTypes=Video&Fields=Overview`, {token: ids.tokenA});
    const item = items.Items[0];
    const native = await l.call('FollowUpI/Overview?ItemId=' + item.Id);
    const expectedOverview = description.replace(/</g, '&lt;').replace(/>/g, '&gt;');
    row('Stored Overview encodes only angle brackets and equals API Overview', native.Overview === item.Overview && item.Overview === expectedOverview, {Stored: native.Overview});
    note('Catalog description input', {Description: description});
    note('Overview returned by Emby API to owner', {Overview: item.Overview});
    await page.goto(`${l.web}#!/item?id=${item.Id}&serverId=faa414b10408459bae6e69dcc5ddcd6e`);
    await page.waitFor(`!!${l.visible('.overview-text')} || !!${l.visible('.itemOverview')}`, 20000, 'details overview');
    const rendered = await page.eval(`const e = ${l.visible('.overview-text')} || ${l.visible('.itemOverview')}; const d = document.createElement('div'); d.innerHTML = ${JSON.stringify(item.Overview)};
        return {text: e.innerText, html: e.innerHTML, decoded: d.textContent, elements: e.querySelectorAll('*').length, scripts: e.querySelectorAll('script').length, bold: e.querySelectorAll('b').length};`);
    note('Emby web details page rendering', rendered);
    const norm = value => value.replace(/\s+/g, ' ').trim();
    row('Emby web renders Overview as HTML text without any elements', norm(rendered.text) === norm(rendered.decoded) && rendered.elements === 0, {Text: rendered.text});
    row('Web shows ordinary &, quotes and tag text from the catalog unchanged', ['Rock & roll', '"q"', "'s'", '<b>bold</b>', '<script>alert(1)</script>'].every(value => rendered.text.includes(value)), {Text: rendered.text});
    row('Emby web does not execute or create script/bold elements from description', rendered.scripts === 0 && rendered.bold === 0);
    await writeFile(resolve(l.here, 'bin/metadata-state.json'), JSON.stringify({ItemId: item.Id, LibraryId: view.LibraryId, Overview: item.Overview, Description: description}, null, 2));
}

// Remaining real-server error displays: StatusUnavailable, StorageUnavailable,
// InvalidServerSettings (hand-edited XML) and CleanupFailed (locked media).
async function faultsPhase(browser) {
    const {spawnSync} = await import('node:child_process');
    const fs = await import('node:fs');
    if ((await adminSave({...l.tools, ...limits, PersonalYouTubeAlphaEnabled: false})).status !== 200) throw Error('Valid configuration save failed');
    try { await l.call('FollowUpI/Jobs', {method: 'POST'}); } catch (error) { if (!String(error).includes('already')) throw error; }
    let page = await browser.newPage('about:blank', await browser.newContext());
    await l.webLogin(page, 'followup-i-a'); await l.openPersonal(page);
    const ready = await saveAndWait(page, {key: 'followup-i-ok', channels: [l.channel('a')]});
    row('Faults baseline: Ready', ready.job.State === 'Ready', {Job: ready.job});

    // StatusUnavailable: a status file with a foreign owner, then a truncated one.
    const statusFile = resolve(l.personalRoot, 'jobs', ids.a + '.json');
    const original = fs.readFileSync(statusFile);
    const dashed = id => id.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5');
    const foreign = JSON.parse(original.toString('utf8')); foreign.OwnerUserId = dashed(ids.b);
    fs.writeFileSync(statusFile, JSON.stringify(foreign));
    const invalid = await l.waitJob(page, value => value.job === 'Serveren kunne ikke lese jobbstatus. Kontakt administrator.', 20000, 'status unavailable');
    const invalidView = await l.request('YouTubePlugin/MyJob', {token: ids.tokenA});
    row('Real StatusUnavailable shown for foreign-owner status file; no foreign owner returned', invalidView.status === 200 && invalidView.json.ErrorCode === 'StatusUnavailable' && invalidView.json.OwnerUserId.replace(/-/g, '') === ids.a && !(await pageLeaks(page)).length,
        {Status: invalidView.status, Text: invalid.job, Body: invalidView.text});
    fs.writeFileSync(statusFile, original);
    await l.waitJob(page, value => value.job?.startsWith('Biblioteket er klart'), 20000, 'status restored');
    fs.writeFileSync(statusFile, '{"OwnerUserId":');
    const truncatedUi = await l.waitJob(page, value => value.job === 'Serveren kunne ikke lese jobbstatus. Kontakt administrator.', 20000, 'truncated status');
    const truncated = await l.request('YouTubePlugin/MyJob', {token: ids.tokenA});
    row('Truncated status JSON: StatusUnavailable without parser detail', truncated.status === 200 && truncated.json?.ErrorCode === 'StatusUnavailable' && !/JsonException|Path:|LineNumber|BytePosition|youtube-personal/i.test(truncated.text),
        {Status: truncated.status, Body: truncated.text.slice(0, 200), Text: truncatedUi.job});
    // Restart with the corrupt file in place: recovery must still start and repair it.
    await l.call('FollowUpI/Jobs', {method: 'DELETE'});
    await restart(); await controlsReady();
    const restarted = await l.call('FollowUpI/Jobs', {method: 'POST'});
    ids.tokenA = (await l.login('followup-i-a')).AccessToken;
    const repairedStatus = await waitJobState(['Ready', 'Failed']);
    row('Worker starts despite corrupt status file and recovery rewrites it', restarted.Started && repairedStatus.State === 'Ready' && JSON.parse(fs.readFileSync(statusFile, 'utf8')).State === 'Ready', {Job: repairedStatus});
    page = await browser.newPage('about:blank', await browser.newContext());
    await l.webLogin(page, 'followup-i-a'); await l.openPersonal(page);

    // StorageUnavailable: a junction inside the shared staging area.
    const target = resolve(l.here, 'bin/junction-target');
    fs.mkdirSync(target, {recursive: true}); fs.writeFileSync(resolve(target, 'outside.txt'), 'outside personal storage');
    const link = resolve(l.personalRoot, 'buffer', 'followup-i-junction');
    const made = spawnSync('cmd.exe', ['/c', 'mklink', '/J', link, target], {stdio: 'ignore'});
    if (made.status !== 0) throw Error('Junction creation failed');
    const {job: storage} = await saveAndWait(page, {key: null, channels: [l.channel('a'), l.channel('c')]});
    const storageUi = await l.waitJob(page, value => value.job === 'Den personlige medielagringen er ikke tilgjengelig. Kontakt administrator.', 20000, 'storage unavailable');
    row('Real StorageUnavailable shown for reparse point in staging; outside target untouched', storage.ErrorCode === 'StorageUnavailable' && fs.existsSync(resolve(target, 'outside.txt')), {Job: storage, Text: storageUi.job});
    fs.rmdirSync(link);
    row('Junction removed, target kept', !fs.existsSync(link) && fs.existsSync(resolve(target, 'outside.txt')));
    fs.rmSync(target, {recursive: true});

    // InvalidServerSettings: limits edited by hand in the XML while stopped.
    await l.call('FollowUpI/Jobs', {method: 'DELETE'});
    l.server('Stop');
    let xml = await l.readConfig();
    xml = xml.replace(/<PersonalYouTubeMaxVideoBytes>\d+<\/PersonalYouTubeMaxVideoBytes>/, '<PersonalYouTubeMaxVideoBytes>8388608</PersonalYouTubeMaxVideoBytes>');
    await writeFile(l.configPath, xml);
    l.server('Start'); await l.waitServer(); await controlsReady();
    const loaded = personalFields(await l.call(`Plugins/${pluginId}/Configuration`));
    row('Hand-edited invalid limits load unnormalized', loaded.PersonalYouTubeMaxVideoBytes === 8388608 && loaded.PersonalYouTubeMaxCollectionBytes === 4194304, {Loaded: {Video: loaded.PersonalYouTubeMaxVideoBytes, Collection: loaded.PersonalYouTubeMaxCollectionBytes}});
    await l.call('FollowUpI/Jobs', {method: 'POST'});
    ids.tokenA = (await l.login('followup-i-a')).AccessToken;
    page = await browser.newPage('about:blank', await browser.newContext());
    await l.webLogin(page, 'followup-i-a'); await l.openPersonal(page);
    note('User limits text with hand-edited invalid limits', {Text: (await l.personalState(page)).limits});
    const {job: settings} = await saveAndWait(page, {key: null, channels: [l.channel('a')]});
    const settingsUi = await l.waitJob(page, value => value.job === 'Administrator må kontrollere størrelsesgrensene for personlig YouTube.', 20000, 'invalid settings');
    row('Real InvalidServerSettings shown for hand-edited limits', settings.ErrorCode === 'InvalidServerSettings', {Job: settings, Text: settingsUi.job});
    const repaired = await adminSave(limits);
    const {job: afterRepair} = await saveAndWait(page, {key: null, channels: [l.channel('a')]});
    row('Admin repair via validated save, then retry reaches Ready', repaired.status === 200 && afterRepair.State === 'Ready', {Job: afterRepair});

    // CleanupFailed: published media held open without delete sharing.
    const locked = await l.call('FollowUpI/LockMedia', {method: 'POST', body: {OwnerUserId: ids.a}});
    const clickDelete = () => page.eval(`${l.visible('.ytPersonalForm')}.closest('.view').querySelector('.ytPersonalDelete').click(); return true;`);
    await clickDelete(); await clickDelete();
    const failedCleanup = await waitJobState(['Failed', 'Deleted']);
    const cleanupUi = await l.waitJob(page, value => value.job === 'Serveren kunne ikke rydde den tidligere samlingen. Kontakt administrator før du prøver igjen.' || value.job === 'Den personlige samlingen er slettet.', 20000, 'cleanup failed');
    const mediaRoot = resolve(l.personalRoot, 'media', ids.a);
    const mp4 = () => fs.existsSync(mediaRoot) ? fs.readdirSync(mediaRoot, {recursive: true}).filter(name => String(name).endsWith('.mp4')).length : 0;
    const libraries = (await l.call('Library/VirtualFolders/Query')).Items.filter(item => (item.Locations || []).some(path => path.toLowerCase().startsWith(l.personalRoot.toLowerCase())));
    row('Real CleanupFailed shown while media is locked; profile already Deleted', locked.Locked > 0 && failedCleanup.ErrorCode === 'CleanupFailed' && (await profile()).State === 'Deleted' && cleanupUi.job.startsWith('Serveren kunne ikke rydde'),
        {Locked: locked.Locked, Job: failedCleanup, Text: cleanupUi.job, RemainingMp4: mp4(), NativeLibraries: libraries.length});
    const foreignAfter = await l.request(`Users/${ids.b}/Views`, {token: ids.tokenB});
    row('B still cannot see A content during failed cleanup', !foreignAfter.text.includes('Follow-up I test video'));
    await l.call('FollowUpI/LockMedia', {method: 'POST', body: {Release: true}});
    await l.call('FollowUpI/Jobs', {method: 'DELETE'});
    await restart(); await controlsReady();
    await l.call('FollowUpI/Jobs', {method: 'POST'});
    ids.tokenA = (await l.login('followup-i-a')).AccessToken;
    const recovered = await waitJobState(['Deleted', 'Failed']);
    row('Restart recovery completes cleanup after lock release', recovered.State === 'Deleted' && mp4() === 0, {Job: recovered, RemainingMp4: mp4()});
}

async function cleanupPhase(browser) {
    const result = {};
    try {
        if ((await l.request('System/Info/Public', {token: null})).status !== 200) { l.server('Start'); await l.waitServer(); }
    } catch { l.server('Start'); await l.waitServer(); }
    try { await l.call('FollowUpI/Jobs', {method: 'POST'}); } catch {}
    const userA = (await l.call('Users')).find(item => item.Name === 'followup-i-a');
    if (userA) ids.tokenA = (await l.login('followup-i-a')).AccessToken;
    const before = userA ? await profile() : {Revision: 0};
    if (before.Revision && before.State !== 'Deleted') {
        const page = await browser.newPage('about:blank', await browser.newContext());
        await l.webLogin(page, 'followup-i-a'); await l.openPersonal(page);
        const clickDelete = () => page.eval(`${l.visible('.ytPersonalForm')}.closest('.view').querySelector('.ytPersonalDelete').click(); return true;`);
        await clickDelete(); await clickDelete(); await clickDelete();
        await l.waitJob(page, value => value.job === 'Den personlige samlingen er slettet.', 120000, 'deleted');
        const deleted = await profile();
        row('UI delete (confirm + extra click) removes collection once', deleted.State === 'Deleted' && deleted.Revision === before.Revision + 1, {Before: before.Revision, After: deleted.Revision});
    }
    await l.call('FollowUpI/Jobs', {method: 'DELETE'});
    const personalLibraries = (await l.call('Library/VirtualFolders/Query')).Items.filter(item => (item.Locations || []).some(path => path.toLowerCase().startsWith(l.personalRoot.toLowerCase())));
    row('No personal native libraries remain', personalLibraries.length === 0, {Count: personalLibraries.length});
    for (const name of ['followup-i-a', 'followup-i-b', 'followup-i-admin']) {
        const user = (await l.call('Users')).find(item => item.Name === name);
        if (user) await l.call('Users/' + user.Id, {method: 'DELETE'});
    }
    result.UsersGone = !(await l.call('Users')).some(item => item.Name.startsWith('followup-i-'));
    l.server('Stop');
    await copyFile(resolve(l.here, 'bin/config-baseline.xml'), l.configPath);
    result.ConfigRestored = await sha(l.configPath) === await sha(resolve(l.here, 'bin/config-baseline.xml'));
    if (existsSync(l.personalRoot)) await rm(l.personalRoot, {recursive: true});
    result.PersonalRootGone = !existsSync(l.personalRoot);
    await rm(resolve(l.here, 'bin/tools-copy'), {recursive: true, force: true});
    result.Fixture = l.server('Remove');
    row('Cleanup readback', result.UsersGone && result.ConfigRestored && result.PersonalRootGone && result.Fixture.FixtureRemoved, result);
}

const browser = await launch(resolve(l.here, 'bin/edge-' + phase));
let completed = false, error = null;
try {
    if (phase !== 'cleanup') await users();
    await ({admin: adminPhase, errors: errorsPhase, concurrency: concurrencyPhase, metadata: metadataPhase, faults: faultsPhase, cleanup: cleanupPhase})[phase](browser);
    completed = true;
} catch (caught) { error = caught.message; console.log('ERROR ' + caught.stack); }
finally {
    await browser.close();
    const evidence = {Phase: phase, Completed: completed && failures === 0, Error: error, Failures: failures, Observations: rows,
        Browser: browser.browserVersion, EmbyVersion: '4.10.1.0', Platform: 'Windows 10 x64 portable isolated server, port 18096',
        PluginSHA256: await sha(resolve(l.isolated, 'data/plugins/Emby.YouTubePlugin.dll')).catch(() => null),
        RepoPluginSHA256: await sha(resolve(l.repository, 'bin/Release/net6.0/Emby.YouTubePlugin.dll')),
        Transport: 'Real Emby web client and HTTP; controlled FollowUpIFixture catalog (no Google); real yt-dlp/FFmpeg/Node media extraction',
        Time: new Date().toISOString()};
    await writeFile(resolve(l.here, `INTEGRATION-${phase.toUpperCase()}-EVIDENCE.json`), JSON.stringify(evidence, null, 2) + '\n');
    console.log(JSON.stringify({Phase: phase, Completed: evidence.Completed, Failures: failures, Error: error}));
}
