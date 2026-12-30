/* Real DOM/controller, synthetic transport and BaseView. No Emby server or Google. */
class BaseView {
    constructor(view) { this.view = view; }
    onResume() {} onPause() {} destroy() {}
}
let Controller;
window.define = (dependencies, factory) => { Controller = factory(BaseView); };
const results = [];
const flush = async () => { for (let i = 0; i < 8; i++) await Promise.resolve(); };
const assert = (name, condition) => { results.push({ Name: name, Passed: !!condition }); if (!condition) throw Error(name); };
const ownerA = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', ownerB = 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb';
const profile = (owner = ownerA, revision = 1) => ({ OwnerUserId: owner, Revision: revision, Channels: ['UCaaaaaaaaaaaaaaaaaaaaaa'], HasApiKey: true, State: 'Active' });
let pending, requests, api, view, controller;
function setup() {
    if (controller) controller.destroy({});
    document.querySelector('#fixture').innerHTML = window.fixtureHtml;
    view = document.querySelector('#fixture').firstElementChild;
    pending = []; requests = [];
    api = { owner: ownerA, getCurrentUserId() { return this.owner; }, getUrl: path => path,
        ajax(options) { requests.push(options); return new Promise((resolve, reject) => pending.push({ options, resolve, reject })); } };
    window.ApiClient = api;
    controller = new Controller(view, {}); controller.active = true;
    if (controller.clear) {
        controller.clear(); controller.api = api; controller.owner = ownerA;
        controller.enabled = true;
        controller.info.set(profile().Channels[0], {Name:'Channel'});
    }
    controller.render(profile());
    if (controller.saveButton) controller.saveButton.disabled = false;
}
async function runBaseline() {
    setup(); const switched = controller.loadJob(); api.owner = ownerB;
    pending.shift().resolve({OwnerUserId:ownerB,State:'Ready',TotalVideos:777}); await switched;
    assert('baseline-late-job-painted-after-account-switch', controller.jobStatus.textContent.includes('777') && !!controller.profile);
    setup(); controller.jobStatus.textContent = 'private ready status'; controller.onPause({});
    assert('baseline-pause-retains-private-job-status', controller.jobStatus.textContent === 'private ready status');
    setup(); const stale = controller.loadJob(), fresh = controller.loadJob();
    pending[1].resolve({OwnerUserId:ownerA,State:'Ready',TotalVideos:2}); await fresh;
    pending[0].resolve({OwnerUserId:ownerA,State:'Ready',TotalVideos:888}); await stale;
    assert('baseline-old-job-response-overwrites-new', controller.jobStatus.textContent.includes('888'));
    controller.destroy({});
}
async function runTests() {
    setup();
    const quota = {Day:'2026-12-29',OtherUnitsToday:1520,OtherDailyLimit:10000,SearchCallsToday:5,SearchDailyLimit:100};
    assert('new-controller-url', view.dataset.controller.endsWith('YouTubePersonalSettingsjs-settings6'));
    controller.el('PersonalSave').click();
    assert('unchanged-save-disabled', controller.el('PersonalSave').disabled && requests.length === 0);
    controller.el('PersonalRefresh').click();
    assert('explicit-full-refresh', JSON.parse(pending[0].options.data).ForceRefresh === true && controller.el('PersonalRefresh').disabled);
    pending.shift().resolve(profile()); await flush();
    pending.shift().resolve({OwnerUserId:ownerA,ProfileRevision:1,State:'Fetching'}); await flush();
    assert('no-repeat-during-full-refresh', controller.el('PersonalRefresh').disabled && controller.job.textContent.includes('Henter videoer'));
    setup();
    controller.el('Mine').querySelector('button').click();
    controller.el('PersonalSave').click();
    const removal = JSON.parse(pending[0].options.data);
    assert('remove-without-refresh', !removal.ForceRefresh && !removal.Channels.length);
    pending.shift().resolve({...profile(ownerA,2), Channels:[]}); await flush();
    assert('last-removal-no-channel-lookup', pending.length === 1 && pending[0].options.url.endsWith('MyJob') &&
        controller.el('PersonalRefresh').disabled && !controller.job.textContent.includes('Henter videoer'));
    setup();
    const badge = controller.el('Quota');
    assert('hide-quota-without-usage', badge.hidden);
    controller.render({...profile(),Quota:quota});
    assert('personal-quota', !badge.hidden && badge.textContent.includes('15,2 %') && badge.textContent.includes('Søk 5 / 100'));
    const delayedPoll = controller.loadJob();
    controller.query.value='test';
    const search = controller.search();
    pending[1].resolve({OwnerUserId:ownerA,Items:[],Quota:{...quota,SearchCallsToday:6}});
    await search;
    pending[0].resolve({OwnerUserId:ownerA,State:'Idle',ProfileRevision:1,Quota:quota});
    await delayedPoll;
    assert('older-poll-does-not-undo-search', badge.textContent.includes('Søk 6 / 100'));
    controller.renderQuota({...quota,OtherUnitsToday:7000,SearchCallsToday:100});
    assert('quota-warnings', badge.textContent.includes('Nær grensen') && badge.textContent.includes('Grensen er nådd'));
    controller.renderQuota({...quota,Day:'2026-12-30',OtherUnitsToday:0,SearchCallsToday:0});
    assert('daily-reset', badge.textContent.includes('0,0 %') && badge.textContent.includes('Søk 0 / 100'));
    controller.render({...profile(),HasApiKey:false,HasServerApiKey:true,Quota:quota});
    assert('server-key-never-shows-personal-usage', badge.hidden && !badge.textContent.includes('Søk'));
    const advice = controller.el('KeyAdvice');
    assert('recommend-key-before-first-server-allocation', !advice.hidden && !controller.el('Key').open &&
        advice.innerText.includes('større dagskvote') && advice.innerText.includes('Google Cloud-prosjekt'));
    const serverQuota = {UsedUnits:720,UnitLimit:3235,UsedSearches:35,SearchLimit:49,ResetSeconds:3600};
    const serverJob = async data => {
        const job = controller.loadJob();
        pending.pop().resolve({OwnerUserId:ownerA,State:'Ready',TotalVideos:1311,ServerQuota:data});
        await job;
    };
    const now = Date.now;
    try {
        Date.now = () => new Date(2026, 11, 30, 8, 0, 0, 500).getTime();
        await serverJob({...serverQuota,ResetSeconds:3599});
        assert('reset-rounds-truncated-seconds-to-minute', controller.el('QuotaNote').textContent.endsWith('09:00'));
    } finally {
        Date.now = now;
    }
    assert('server-share-shows-both-budgets', !badge.hidden && badge.innerText.includes('720 / 3235') &&
        badge.innerText.includes('35 / 49') && badge.innerText.includes('Nær grensen') && badge.innerText.includes('Nullstilles kl.'));
    const heading = controller.el('Count').parentElement;
    assert('settings-before-channel-list', ['Quota','KeyAdvice','Key','PersonalAvailability','PersonalSave'].every(name =>
        controller.el(name).compareDocumentPosition(heading) & Node.DOCUMENT_POSITION_FOLLOWING));
    await serverJob({...serverQuota, UsedUnits:0, UnitLimit:0, UsedSearches:49});
    assert('zero-allocation-and-exhausted-search', badge.innerText.includes('Ingen kvote') &&
        badge.innerText.includes('Grensen er nådd') && !badge.innerText.includes('NaN'));
    await serverJob({...serverQuota, Deferred:true});
    assert('deferred-share-hides-meters', controller.el('QuotaMeters').hidden &&
        badge.innerText.includes('neste nullstilling') && !badge.textContent.includes('720'));
    controller.render({...profile(),Quota:quota});
    assert('personal-key-hides-advice-and-server-reset', advice.hidden && !controller.el('QuotaMeters').hidden &&
        !badge.textContent.includes('Nullstilles') && !badge.textContent.includes('neste nullstilling'));
    api.owner=ownerB;
    controller.valid();
    assert('clear-quota-on-switch', badge.hidden && !badge.textContent.includes('15,2'));

    for (const state of ['Disabled','Idle','WaitingForSettings','Queued','Cleaning','Fetching','Ready','Cancelled','Deleted','Failed']) {
        setup(); const task = controller.loadJob(); pending.shift().resolve({OwnerUserId:ownerA,ProfileRevision:1,State:state,CompletedVideos:2,TotalVideos:3}); await task;
        assert('visible-state-' + state, controller.job.textContent.length > 10 && controller.job.textContent !== 'Jobbstatus er ikke tilgjengelig.');
    }
    for (const code of ['YouTubeKeyRejected','StorageUnavailable','YouTubeQuotaExceeded','YouTubeRequestFailed','CleanupFailed','RefreshFailed','StatusUnavailable','UnknownPrivateFailure']) {
        setup(); const task = controller.loadJob();
        pending.shift().resolve({ OwnerUserId: ownerA, ProfileRevision: 1, State: 'Failed', ErrorCode: code, Details: '<script>private-key</script>' }); await task;
        assert('sanitized-browser-error-' + code, controller.job.textContent.length > 20 && !view.textContent.includes('private-key') && !controller.job.querySelector('script'));
    }
    const text = async code => { setup(); const task = controller.loadJob(); pending.shift().resolve({ OwnerUserId: ownerA, ProfileRevision: 1, State: 'Failed', ErrorCode: code }); await task; return controller.job.textContent; };
    const general = await text('UnknownPrivateFailure'), seen = new Set();
    for (const code of ['YouTubeUnavailable', 'YouTubeCatalogIncomplete', 'NoVideosFound', 'StorageFull', 'StorageBusy']) {
        const shown = await text(code); assert('own-text-for-' + code, shown.length > 20 && shown !== general && !seen.has(shown)); seen.add(shown);
    }
    setup(); controller.render({...profile(), Limits:{VideosPerChannel:50}});
    assert('server-per-channel-limit', controller.el('PersonalLimits').textContent.includes('50 videoer per kanal') && !view.textContent.includes('MiB'));
    const shorts = controller.el('HideShorts');
    assert('legacy-profile-shows-shorts', !shorts.checked && !shorts.disabled && !controller.dirty());
    shorts.click();
    assert('shorts-only-change-needs-save', controller.dirty() && controller.job.hidden && controller.el('PersonalRefresh').disabled && !controller.el('PersonalSave').disabled);
    const hide = controller.save();
    assert('save-hide-shorts', shorts.disabled && JSON.parse(pending[0].options.data).HideShorts === true && !JSON.parse(pending[0].options.data).ForceRefresh);
    pending.shift().resolve({...profile(ownerA,2), HideShorts:true}); await hide;
    assert('hide-shorts-readback', shorts.checked && !controller.dirty() && !controller.job.textContent.includes('Henter videoer'));
    shorts.click();
    const show = controller.save();
    assert('save-show-shorts', JSON.parse(pending.at(-1).options.data).HideShorts === false);
    pending.pop().resolve({...profile(ownerA,3), HideShorts:false}); await show;
    controller.render({...profile(), Limits:{ShortsDisabled:true}});
    assert('legacy-server-flag-ignored', !shorts.checked && !shorts.disabled && !controller.dirty()
        && !view.querySelector('.ytShortsDisabled') && controller.el('ShortsScope').innerText.includes('bare for deg'));
    shorts.click();
    const personalSave = controller.save();
    assert('legacy-server-flag-allows-personal-choice', JSON.parse(pending.at(-1).options.data).HideShorts === true);
    pending.pop().resolve({...profile(ownerA,4), HideShorts:true}); await personalSave;
    api.owner = ownerB;
    controller.valid();
    assert('shorts-reset-on-account-switch', !shorts.checked && shorts.disabled);
    controller.api = api; controller.owner = ownerB; controller.render(profile(ownerB));
    assert('second-account-shows-shorts-by-default', !shorts.checked && !shorts.disabled && !controller.dirty());
    setup(); controller.render({...profile(), Channels:[], HasApiKey:false});
    controller.enabled = false; controller.controls();
    assert('shorts-independent-of-personal-channels', !controller.hideShorts.disabled &&
        controller.el('ShortsScope').textContent.includes('felleskanaler'));
    controller.hideShorts.click();
    const sharedOnly = controller.save();
    const sharedBody = JSON.parse(pending[0].options.data);
    assert('save-shared-only', sharedBody.HideShorts && !sharedBody.Channels.length && !sharedBody.ApiKey);
    pending.shift().resolve({...profile(ownerA,2), Channels:[], HasApiKey:false, HideShorts:true}); await sharedOnly;
    setup(); controller.key.value = 'synthetic-key';
    const firstSave = controller.save(); controller.save(); controller.load();
    assert('double-save-and-reload-no-extra-request', requests.length === 1 && controller.key.value === '');
    assert('expected-revision-no-owner-parameter', JSON.parse(requests[0].data).ExpectedRevision === 1 && !('OwnerUserId' in JSON.parse(requests[0].data)));
    pending.shift().resolve(profile(ownerA, 2)); await firstSave; pending.shift().resolve({OwnerUserId:ownerA, ProfileRevision:2, State:'Ready', TotalVideos:1}); await flush();
    assert('save-readback', controller.profile.Revision === 2 && controller.job.textContent.includes('1 video tilgjengelig'));
    setup(); const conflict = controller.save(); pending.shift().reject({status:409}); await conflict;
    assert('revision-conflict-blocks-save-delete', controller.conflict && controller.el('PersonalSave').disabled && controller.el('PersonalDelete').disabled && controller.status.textContent.includes('annen økt'));
    setup(); controller.el('PersonalDelete').click(); assert('delete-confirmation-no-request', requests.length === 0);
    const deletion = controller.save(true); controller.save(true); assert('double-delete-single-request', requests.length === 1);
    pending.shift().resolve({...profile(ownerA,2), State:'Deleted', Channels:[], HasApiKey:false}); await deletion;
    assert('delete-readback-clears-fields', controller.channels.length === 0 && controller.key.value === '' && controller.el('PersonalDelete').disabled);
    setup(); controller.load(); api.owner = ownerB; pending.shift().resolve(profile()); await flush();
    assert('late-profile-account-switch-clears-private-fields', !controller.profile && controller.channels.length === 0 && controller.el('PersonalKeyStatus').textContent === '');
    setup(); const oldJob = controller.loadJob(); api.owner = ownerB; pending.shift().resolve({OwnerUserId:ownerB,State:'Ready',TotalVideos:777}); await oldJob;
    assert('late-job-switch-rejects-even-new-owner-response', !controller.profile && !controller.job.textContent.includes('777') && !controller.jobTimer);
    setup(); const oldServer = controller.loadJob(); window.ApiClient = {...api}; pending.shift().resolve({OwnerUserId:ownerA,State:'Ready',TotalVideos:999}); await oldServer;
    assert('late-job-server-switch', !controller.job.textContent.includes('999') && !controller.profile);
    setup(); window.ApiClient = {...api}; await controller.loadJob();
    assert('server-switch-before-poll-no-stale-profile-request', requests.length === 0 && !controller.profile && controller.channels.length === 0);
    setup(); const switchedError = controller.loadJob(); api.owner = ownerB; pending.shift().reject({status:500}); await switchedError;
    assert('late-job-error-clears-on-account-switch', !controller.profile && controller.channels.length === 0 && !controller.jobTimer);
    setup(); const stale = controller.loadJob(); const fresh = controller.loadJob(); pending[1].resolve({OwnerUserId:ownerA,ProfileRevision:1,State:'Ready',TotalVideos:2}); await fresh;
    pending[0].resolve({OwnerUserId:ownerA,ProfileRevision:1,State:'Ready',TotalVideos:888}); await stale;
    assert('out-of-order-job-response', controller.job.textContent.includes('2 videoer') && !controller.job.textContent.includes('888'));
    setup(); const paused = controller.loadJob(); controller.onPause({}); pending.shift().resolve({OwnerUserId:ownerA,State:'Ready',TotalVideos:999}); await paused;
    assert('navigation-stops-poll-and-late-response', !controller.jobTimer && !controller.profile && !controller.job.textContent.includes('999'));
    for (const status of [401,403]) {
        setup(); const expired = controller.loadJob(); pending.shift().reject({status}); await expired;
        assert('session-' + status + '-stops-poll-clears-fields', !controller.jobTimer && !controller.profile && controller.channels.length === 0 && controller.status.textContent.includes('Logg inn'));
    }
    setup(); const newer = controller.loadJob(); pending.shift().resolve({OwnerUserId:ownerA,ProfileRevision:2,State:'Ready',TotalVideos:5}); await newer;
    assert('other-tab-job-revision-not-painted', controller.status.textContent.includes('annen økt') && !controller.jobTimer);
    setup(); const switchedSave = controller.save(); api.owner = ownerB; pending.shift().reject({status:500}); await switchedSave;
    assert('late-save-error-account-switch-clears-fields', !controller.profile && controller.channels.length === 0 && controller.el('PersonalSave').disabled);
    setup(); controller.job.textContent = 'private ready status'; controller.onPause({});
    assert('pause-clears-existing-job-status', controller.job.textContent === '');
    setup(); controller.el('PersonalDelete').click(); controller.el('PersonalCancelDelete').click();
    assert('cancel-delete-no-server-mutation', !controller.pendingDelete && requests.length === 0);
    controller.el('PersonalDelete').click(); const deleteConflict = controller.save(true); pending.shift().reject({status:409}); await deleteConflict;
    assert('delete-conflict-blocks-mutations', controller.conflict && controller.el('PersonalSave').disabled && controller.el('PersonalDelete').disabled);
    setup(); const retainKey = controller.save();
    assert('blank-key-retains-personal-key', !('ApiKey' in JSON.parse(pending[0].options.data)) && !('ClearApiKey' in JSON.parse(pending[0].options.data)));
    pending.shift().resolve(profile(ownerA,2)); await retainKey;
    setup(); controller.el('PersonalClearKey').click(); const clearKey = controller.save();
    assert('clear-key-explicit', JSON.parse(pending[0].options.data).ClearApiKey === true && !('ApiKey' in JSON.parse(pending[0].options.data)));
    pending.shift().resolve({...profile(ownerA,2),HasApiKey:false,HasServerApiKey:true}); await clearKey;
    assert('cleared-key-uses-server', controller.el('PersonalKeyStatus').textContent.includes('Serverens nøkkel') && controller.el('PersonalClearKey').hidden);
    setup(); controller.render({...profile(), HasApiKey:false, HasServerApiKey:true});
    const fallback = controller.save();
    assert('server-key-never-submitted', !('ApiKey' in JSON.parse(pending[0].options.data)) && controller.key.value === '');
    pending.shift().resolve({...profile(ownerA,2),HasApiKey:false,HasServerApiKey:true}); await fallback;
    pending.shift().resolve({OwnerUserId:ownerA, ProfileRevision:2, State:'Fetching'}); await flush();
    assert('server-key-allows-fetching', controller.job.textContent.includes('Henter videoer'));
    setup(); const missing = controller.save();
    pending.shift().resolve({...profile(ownerA,2),HasApiKey:false,HasServerApiKey:false}); await missing;
    assert('missing-both-keys-explained', controller.el('KeyHelp').textContent.includes('Lagre en personlig nøkkel'));
    setup(); controller.render({...profile(), HasServerApiKey:true});
    assert('personal-key-has-priority', controller.el('PersonalKeyStatus').textContent.includes('Personlig nøkkel') && !controller.el('PersonalClearKey').hidden);
    setup(); const wrongOwner = controller.load(); pending.shift().resolve(profile(ownerB)); await wrongOwner;
    assert('foreign-profile-response-rejected', !controller.profile && controller.channels.length === 0 && controller.el('PersonalSave').disabled);
    setup();
    const secondView = view.cloneNode(true); document.querySelector('#fixture').appendChild(secondView);
    const secondTab = new Controller(secondView, {}); secondTab.active = true; secondTab.clear(); secondTab.api = api; secondTab.owner = ownerA; secondTab.render(profile());
    const tab1 = controller.save(), tab2 = secondTab.save();
    assert('two-tabs-send-same-expected-revision', pending.slice(0,2).every(p=>JSON.parse(p.options.data).ExpectedRevision === 1));
    pending.shift().resolve(profile(ownerA,2)); pending.shift().reject({status:409}); await Promise.all([tab1,tab2]);
    assert('two-tabs-winning-readback-losing-conflict', controller.profile.Revision === 2 && secondTab.conflict && secondTab.el('PersonalSave').disabled);
    secondTab.destroy({});
    controller.destroy({});
    await new Promise((done, reject) => { const script = document.createElement('script'); script.src = '/admin.js'; script.onload = done; script.onerror = reject; document.head.appendChild(script); });
    document.querySelector('#fixture').innerHTML = window.adminHtml;
    view = document.querySelector('#fixture').firstElementChild;
    controller = new Controller(view, {}); pending = []; requests = []; api.owner = ownerA; window.ApiClient = api;
    assert('admin-no-shorts-setting', !view.querySelector('[data-setting="ShowShorts"], [data-setting="HideShorts"]'));
    assert('admin-no-local-media-controls', !view.querySelector('#numPersonalYouTubeMaxVideos') && !view.querySelector('#txtPersonalYouTubeDownloaderPath'));
    controller.api = api; controller.owner = ownerA;
    const admin = controller.el;
    controller.hasKey = true;
    controller.showKeyEditor(false);
    admin('changeKey').click();
    assert('admin-edit-key-at-top', document.activeElement === admin('txtApiKey') && admin('keyStatus').hidden);
    admin('cancelKey').click();
    assert('admin-cancel-key', document.activeElement === admin('changeKey') && admin('keyEditor').hidden);
    controller.loaded = true;
    admin('quotaPolicy').open = true;
    const usage = controller.loadQuota();
    pending.shift().resolve({
        Settings: { ReserveUnits: 0, ReserveSearches: 0 }, Days: 0,
        Usage: { QuotaOtherUnitsToday: 2583, QuotaSearchCallsToday: 38 },
        Server: { Units: 0, Searches: 0 }, Reserve: { Units: 0, Searches: 0 }, Unattributed: {}
    });
    await usage;
    assert('admin-expanded-usage-only', !admin('quotaSummary').checkVisibility() &&
        admin('usageMeters').checkVisibility() && admin('quotaRows').checkVisibility() && admin('quotaSearchNumber').textContent === '38');
    admin('quotaPolicy').open = false;
    assert('admin-collapsed-usage-only', !admin('usageMeters').checkVisibility() && admin('quotaSummary').checkVisibility() &&
        admin('summaryUnits').textContent.includes('25.8%') && admin('summarySearch').textContent.includes('38 / 100'));
    controller.loaded = false;
    const serverStatus = controller.checkServer();
    pending.shift().resolve({AlphaEnabled:true, WorkerRunning:false, Creation:{Installed:false},References:{Installed:true},Lists:{Installed:true},MediaToolsAvailable:false,Details:'private-server-path'}); await serverStatus;
    assert('admin-disabled-worker-and-playback', view.textContent.includes('Worker: stopped') && view.textContent.includes('controls: unavailable') && view.textContent.includes('Direct YouTube playback: inactive') && !view.textContent.includes('private-server-path'));
    const pausedAdmin = controller.checkServer(); controller.onPause({}); pending.shift().resolve({AlphaEnabled:true,WorkerRunning:true}); await pausedAdmin;
    assert('admin-late-status-after-navigation', view.querySelector('.ytPersonalServerStatus').textContent === '');
    view.querySelector('#chkPersonalYouTubeAlphaEnabled').checked = true;
    controller.loaded = true; controller.auto = []; controller.regionsLoaded = true;
    view.querySelectorAll('input[type=number]').forEach(input => input.value = '3');
    view.querySelector('#chkPersonalYouTubeAlphaEnabled').dispatchEvent(new Event('change'));
    await flush();
    controller.flush();
    const sent = JSON.parse(pending[0].options.data);
    assert('admin-enable-without-tools', sent.PersonalYouTubeAlphaEnabled && !('PersonalYouTubeMaxVideos' in sent) && !('PersonalYouTubeDownloaderPath' in sent));
    pending.shift().resolve({Saved:true}); await flush();
    assert('admin-save-reminds-restart', view.querySelector('#personalSummary').textContent.includes('Restart Emby'));
}
