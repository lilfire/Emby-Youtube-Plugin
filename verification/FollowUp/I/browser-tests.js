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
async function runTests() {
    await testSubscriptions();
    setup();
    controller.render({...profile(), HasApiKey:false, HasServerApiKey:true, SharedOAuthAvailable:true,
        PersonalOAuthAvailable:true, HistoryAvailable:true, HistoryTracking:true, Channels:[]});
    controller.renderQuota({UsedUnits:0, UnitLimit:9942, UsedSearches:0, SearchLimit:100, ResetSeconds:60});
    const shown = name => controller.el(name).getClientRects().length > 0;
    assert('server-key-shows-both-sign-in-options-above-quota', shown('Connection') && shown('HistoryConnect') &&
        !controller.el('HistoryConnect').disabled && controller.el('HistoryConnect').innerText.includes('Serverens OAuth-klient') &&
        shown('OAuth') && shown('Key') && shown('Quota') &&
        controller.el('OAuth').getBoundingClientRect().bottom <= controller.el('Quota').getBoundingClientRect().top);
    function checkGuide(container) {
        const text = container.textContent;
        const steps = ['Configure consent screen', 'Get started', 'External', 'Test users', 'Add users',
            'Data Access', 'https://www.googleapis.com/auth/youtube', 'Create client', 'TVs and Limited Input devices'];
        return steps.every((s,i) => text.includes(s) && (!i || text.indexOf(s) > text.indexOf(steps[i-1]))) &&
            ['branding','audience','scopes','clients'].every(part => {
                const link = container.querySelector('a[href="https://console.cloud.google.com/auth/' + part + '"]');
                return link && link.target === '_blank' && link.relList.contains('noopener') && link.relList.contains('noreferrer');
            });
    }
    controller.el('GuideToggle').click();
    assert('personal-guide-opens-on-oauth-before-creating-client', shown('SetupGuide') && !shown('PersonalForm') &&
        controller.el('GuideOAuth').open && checkGuide(controller.el('GuideOAuth')) && shown('GuideServer'));
    controller.el('GuideBack').click();
    assert('guide-back-restores-form-and-focus', shown('PersonalForm') && !shown('SetupGuide') &&
        document.activeElement === controller.el('GuideToggle'));
    const choices = controller.el('Methods');
    assert('grouped-methods-prefer-personal-oauth', ['OAuth', 'Key', 'HistoryConnect'].every((name, i) =>
        choices.children[i] === controller.el(name)) && shown('Recommended') &&
        controller.el('OAuth').contains(controller.el('Recommended')) && controller.el('Recommended').innerText === 'Anbefalt' &&
        !controller.el('HistoryConnect').classList.contains('ytPrimary') && controller.el('Badge').textContent === 'I bruk' &&
        controller.el('Key').innerText.includes('bare i Emby') && !view.innerText.includes('større dagskvote'));
    controller.el('Key').querySelector('summary').click();
    controller.el('KeyGuideLink').click();
    assert('key-guide-opens-only-key-steps', controller.el('GuideKey').open && !controller.el('GuideOAuth').open &&
        controller.el('GuideKey').textContent.includes('Restrict key') && shown('GuideDone'));
    controller.el('GuideDone').click();
    assert('key-in-same-group-expands', !controller.key.disabled && controller.key.getClientRects().length);
    controller.el('OAuth').querySelector('summary').click();
    controller.el('OAuthId').value = 'pending-id';
    controller.el('OAuthGuideLink').click();
    assert('oauth-shortcut-opens-oauth-steps', controller.el('GuideOAuth').open && !controller.el('GuideKey').open);
    controller.el('GuideDone').click();
    assert('guide-preserves-unsaved-input-without-requests', controller.el('OAuthId').value === 'pending-id' &&
        document.activeElement === controller.el('OAuthGuideLink') && !requests.length);
    controller.el('OAuthId').value = '';
    assert('server-key-client-fields-visible', shown('OAuthId') && shown('OAuthSecret') && shown('OwnConnect'));
    controller.render({...profile(), HasApiKey:false, PersonalOAuthAvailable:true, SharedOAuthAvailable:false,
        HistoryTracking:false, HistoryAvailable:false});
    assert('personal-recommended-without-server-client', shown('Recommended') && shown('Key') && !controller.el('Key').open &&
        !shown('HistoryInfo') && !shown('HistoryConnect') && !controller.el('OwnNote').textContent.includes('seerhistorikk'));
    controller.render({...profile(), PersonalOAuthAvailable:true, SharedOAuthAvailable:true, HistoryTracking:true});
    assert('stored-key-must-be-removed-first', shown('OAuth') && shown('HistoryConnect') && controller.el('HistoryConnect').disabled &&
        controller.el('OAuthId').disabled && controller.el('HistoryStatus').textContent.includes('fjerne'));
    const sharedOffProfile = {...profile(), HasApiKey:false, HasServerApiKey:true, SharedOAuthAvailable:false,
        PersonalOAuthAvailable:true, HistoryAvailable:false, HistoryLinked:true, HistoryTracking:true};
    controller.render({...sharedOffProfile, HistoryAvailable:true, SharedOAuthAvailable:true});
    assert('switch-from-shared-without-disconnecting', !controller.el('OAuth').hidden && !controller.el('SwitchClient').hidden &&
        !controller.el('HistoryDisconnect').hidden && controller.el('HistoryConnect').hidden);
    controller.render({...sharedOffProfile, HasServerApiKey:false});
    assert('disabled-shared-no-server-key', controller.el('Badge').textContent === 'Utilgjengelig' &&
        controller.query.disabled && controller.el('HistoryStatus').textContent.includes('mangler API-nøkkel') &&
        controller.el('OAuth').open);
    controller.render({...sharedOffProfile, ServerKeyFallback:true});
    assert('disabled-shared-uses-server-key', controller.el('Badge').textContent === 'I bruk' &&
        controller.el('MethodName').textContent === 'Serverens API-nøkkel' &&
        !controller.el('HistoryDisconnect').hidden && controller.el('HistoryConnect').hidden &&
        controller.el('HistorySync').hidden && !controller.query.disabled && !controller.refreshButton.disabled &&
        !controller.el('OAuth').hidden && !controller.el('OAuth').open && controller.el('HistoryStatus').textContent.includes('slått av'));
    const fallbackJob = controller.loadJob();
    pending.shift().resolve({OwnerUserId:ownerA, ProfileRevision:1, State:'Ready', TotalVideos:50,
        ServerQuota:{UsedUnits:7,UnitLimit:400,UsedSearches:1,SearchLimit:12,ResetSeconds:3600}});
    await fallbackJob;
    assert('fallback-uses-server-meters', !controller.el('Quota').hidden && controller.el('OAuthUsage').hidden &&
        controller.el('QuotaTitle').textContent.includes('serverkvoten') && controller.el('QuotaSearch').textContent.includes('1 / 12') &&
        controller.job.textContent.includes('50 videoer'));
    const changeAccess = async profile => {
        clearTimeout(controller.historyTimer);
        controller.pollHistory(0);
        await new Promise(done => setTimeout(done, 5));
        pending.shift().resolve(profile);
        await flush();
    };
    await changeAccess({...sharedOffProfile, SharedOAuthAvailable:true, HistoryAvailable:true, HistoryStatus:'Idle'});
    assert('open-page-restores-oauth', !controller.serverFallback() && controller.el('Badge').textContent === 'Tilkoblet' &&
        !controller.el('HistorySync').hidden && controller.el('Quota').hidden);
    await changeAccess({...sharedOffProfile, ServerKeyFallback:true});
    assert('open-page-handles-disabled-oauth', controller.serverFallback() && !controller.query.disabled &&
        controller.el('HistoryProgress').hidden && controller.el('HistorySync').hidden);
    controller.el('OAuth').open = true;
    controller.el('OAuthId').value = 'example';
    controller.el('OAuthSecret').value = 'dummy';
    controller.el('OAuthSecret').oninput();
    controller.el('OwnConnect').click();
    const start = JSON.parse(pending[0].options.data);
    assert('personal-client-only-on-start', start.Action === 'Start' && start.PersonalOAuth &&
        start.ClientId === 'example' && start.ClientSecret === 'dummy' && !controller.el('OAuthSecret').value);
    pending.shift().resolve({OwnerUserId:ownerA, State:'Start', UserCode:'example', RequestId:'test', Interval:5,
        VerificationUrl:'https://www.google.com/device'}); await flush();
    assert('personal-pair-visible', controller.el('Badge').textContent === 'Venter på Google' &&
        controller.el('MethodNote').textContent.includes('Egen') && controller.el('HistoryDisconnect').hidden);
    assert('waiting-indicator-before-first-reply', shown('HistoryStatus') &&
        controller.el('HistoryStatus').classList.contains('ytPairWaiting') && !shown('PairLastReply') &&
        controller.el('HistoryPair').innerText.includes('allerede godkjent'));
    window.dispatchEvent(new Event('focus'));
    document.dispatchEvent(new Event('visibilitychange'));
    assert('focus-checks-emby-once', pending.length === 1 && JSON.parse(pending[0].options.data).Action === 'Poll');
    pending.shift().resolve({OwnerUserId:ownerA, State:'Waiting', LastGoogleReplyUtc:'2026-12-31T08:04:12.0000000Z', Interval:2});
    await flush();
    assert('last-provider-reply-visible', shown('PairLastReply') && controller.el('PairLastReply').textContent.includes('Siste svar fra Google')
        && controller.el('PairLastReply').textContent.endsWith('12') && controller.pairTimer);
    const waiting = controller.historyAction('Poll');
    const pollBody = JSON.parse(pending[0].options.data);
    assert('poll-without-client', !('ClientId' in pollBody) && !('ClientSecret' in pollBody));
    pending.shift().resolve({OwnerUserId:ownerA, State:'Linked'}); await waiting;
    pending.shift().resolve({...sharedOffProfile, Revision:2, HistoryAvailable:true, PersonalOAuth:true,
        Quota:{OtherUnitsToday:42,SearchCallsToday:3}}); await flush();
    pending.shift().resolve({OwnerUserId:ownerA, ProfileRevision:2, State:'Ready'}); await flush();
    assert('approval-stops-wait-indicator', !controller.el('HistoryStatus').classList.contains('ytPairWaiting') &&
        !controller.pairReturn && !controller.el('PairLastReply').textContent && !shown('HistoryPair'));
    assert('personal-linked-status-after-approval', controller.el('Badge').textContent === 'Tilkoblet' &&
        controller.el('MethodNote').textContent.includes('Egen') && controller.el('OAuthUsage').textContent.includes('42') &&
        controller.el('OAuth').hidden && !controller.el('HistorySync').hidden && !controller.query.disabled);
    controller.render(sharedOffProfile);
    controller.el('OAuthSecret').value = 'new';
    api.owner = ownerB;
    controller.valid();
    assert('personal-client-cleared-on-switch', !controller.el('OAuthSecret').value && !controller.el('MethodNote').textContent);
    setup();
    assert('account-link-off-by-default', controller.el('History').hidden);
    assert('manual-sync-hidden-without-account', controller.el('HistorySync').hidden);
    controller.render({...profile(), HasApiKey:false, HistoryAvailable:true});
    controller.el('HistoryConnect').click();
    assert('link-owner-and-revision', pending.length === 1 && pending[0].options.url.endsWith('/History')
        && JSON.parse(pending[0].options.data).OwnerUserId === ownerA && JSON.parse(pending[0].options.data).ExpectedRevision === 1);
    pending.shift().resolve({OwnerUserId:ownerA, State:'Start', UserCode:'example', RequestId:'test', Interval:5,
        VerificationUrl:'https://www.google.com/device'});
    await flush();
    assert('pair-code-and-edit-lock', controller.el('HistoryCode').textContent === 'example' && controller.key.disabled);
    controller.onPause({});
    controller.onResume({});
    pending.shift().resolve({...profile(), HasApiKey:false, HistoryAvailable:true, HistoryRequestId:'test',
        HistoryUserCode:'example', HistoryVerificationUrl:'https://www.google.com/device'}); await flush();
    assert('resumed-settings-restore-status', controller.pairId === 'test' && controller.el('HistoryCode').textContent === 'example');
    pending.shift().resolve({OwnerUserId:ownerA, ProfileRevision:1, State:'Ready'}); await flush();
    const poll = controller.historyAction('Poll');
    pending.shift().reject({status:503}); await poll;
    assert('retry-status-after-temporary-failure', controller.pairId === 'test' && controller.pairTimer &&
        controller.el('HistoryStatus').textContent.includes('Mistet kontakt'));
    const recovered = controller.historyAction('Poll');
    pending.shift().resolve({OwnerUserId:ownerA, State:'Waiting', LastGoogleReplyUtc:'2026-12-31T08:04:17Z'});
    await recovered;
    assert('status-recovers-after-emby-retry', controller.el('HistoryStatus').textContent.includes('venter på bekreftelse') &&
        shown('PairLastReply'));
    api.owner = ownerB;
    controller.valid();
    window.dispatchEvent(new Event('focus'));
    assert('switch-clears-pair-listener-and-last-reply', !pending.length && !controller.pairReturn &&
        !controller.el('PairLastReply').textContent);
    assert('code-cleared-after-user-switch', !controller.el('HistoryCode').textContent && !controller.pairId
        && !controller.el('HistoryUrl').hasAttribute('href'));
    setup();
    controller.render({...profile(), HasApiKey:false, HistoryAvailable:true, HistoryLinked:true, HistoryStatus:'Accepted'});
    assert('account-search-ready-no-key', controller.hasKey() && controller.el('Key').hidden &&
        !controller.el('HistoryDisconnect').hidden && controller.el('HistoryStatus').textContent.includes('ikke bekreftet'));
    assert('manual-sync-visible', !controller.el('HistorySync').hidden);
    controller.historyProgress({State:'Importing', Pages:4, Entries:80, Matched:12, Videos:150, Finished:8, InProgress:4});
    assert('automatic-import-progress', !controller.el('HistoryProgress').hidden && !controller.el('HistoryActivity').hidden &&
        controller.el('HistoryCoverage').textContent.includes('80 oppføringer') &&
        !controller.el('Metrics').hidden && controller.el('Remaining').textContent === '138' &&
        controller.el('Finished').textContent === '8' && controller.el('Started').textContent === '4');
    controller.historyProgress({State:'Partial', Pages:20, Entries:350, Matched:21});
    assert('automatic-continuation', controller.el('HistoryPhase').textContent.includes('automatisk'));
    controller.el('HistorySync').click();
    assert('manual-sync-uses-history-only', pending.length === 1 && pending[0].options.url.endsWith('/History')
        && JSON.parse(pending[0].options.data).Action === 'Sync' && controller.el('HistorySync').disabled);
    pending.shift().resolve({OwnerUserId:ownerA, State:'Synced', HistorySync:{
        State:'Synced', LastSync:'2026-12-31T07:00:00Z', Pages:25, Entries:410, Matched:22
    }}); await flush();
    assert('completed-history-summary', controller.el('HistoryActivity').hidden &&
        controller.el('HistoryPhase').textContent.includes('Sist synkronisert') &&
        controller.el('HistoryCoverage').textContent.includes('22 treff'));
    assert('manual-sync-complete', !controller.el('HistorySync').disabled
        && controller.el('HistoryStatus').textContent.includes('synkronisert'));
    setup();
    const quota = {Day:'2026-12-29',OtherUnitsToday:1520,OtherDailyLimit:10000,SearchCallsToday:5,SearchDailyLimit:100};
    assert('personal-controller-url', /^configurationpage\?name=YouTubePersonalSettings_[0-9a-f]{10}js$/.test(view.dataset.controller));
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
    assert('api-only-fallback-before-server-allocation', !controller.el('Key').open &&
        !controller.el('Key').hidden && controller.el('OAuth').hidden && controller.el('HistoryConnect').hidden);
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
    assert('settings-before-channel-list', ['Quota','Methods','Key','PersonalAvailability','PersonalSave'].every(name =>
        controller.el(name).compareDocumentPosition(heading) & Node.DOCUMENT_POSITION_FOLLOWING));
    await serverJob({...serverQuota, UsedUnits:0, UnitLimit:0, UsedSearches:49});
    assert('zero-allocation-and-exhausted-search', badge.innerText.includes('Ingen kvote') &&
        badge.innerText.includes('Grensen er nådd') && !badge.innerText.includes('NaN'));
    await serverJob({...serverQuota, Deferred:true});
    assert('deferred-share-hides-meters', controller.el('QuotaMeters').hidden &&
        badge.innerText.includes('neste nullstilling') && !badge.textContent.includes('720'));
    controller.render({...profile(),Quota:quota});
    assert('personal-key-hides-server-reset', !controller.el('QuotaMeters').hidden &&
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
    assert('new-profile-shows-shorts', !shorts.checked && !shorts.disabled && !controller.dirty());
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
    controller.render(profile());
    assert('shorts-preference-ready', !shorts.checked && !shorts.disabled && !controller.dirty()
        && !view.querySelector('.ytShortsDisabled'));
    const shortsLabel = controller.el('ShortsOption');
    assert('shorts-label-only', shortsLabel.control === shorts && shortsLabel.textContent.trim() === 'Skjul Shorts');
    shortsLabel.click();
    const personalSave = controller.save();
    assert('shorts-preference-saved', JSON.parse(pending.at(-1).options.data).HideShorts === true);
    pending.pop().resolve({...profile(ownerA,4), HideShorts:true}); await personalSave;
    api.owner = ownerB;
    controller.valid();
    assert('shorts-reset-on-account-switch', !shorts.checked && shorts.disabled);
    controller.api = api; controller.owner = ownerB; controller.render(profile(ownerB));
    assert('second-account-shows-shorts-by-default', !shorts.checked && !shorts.disabled && !controller.dirty());
    setup(); controller.render({...profile(), Channels:[], HasApiKey:false});
    controller.enabled = false; controller.controls();
    assert('shorts-independent-of-personal-channels', !controller.hideShorts.disabled &&
        controller.el('ShortsOption').checkVisibility() && controller.el('ShortsOption').textContent.trim() === 'Skjul Shorts');
    controller.hideShorts.click();
    const sharedOnly = controller.save();
    const sharedBody = JSON.parse(pending[0].options.data);
    assert('save-shared-only', sharedBody.HideShorts && !sharedBody.Channels.length && !sharedBody.ApiKey);
    pending.shift().resolve({...profile(ownerA,2), Channels:[], HasApiKey:false, HideShorts:true}); await sharedOnly;
    assert('shorts-shared-only-readback', controller.hideShorts.checked && !controller.dirty());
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
    assert('late-profile-account-switch-clears-private-fields', !controller.profile && controller.channels.length === 0 && controller.el('MethodName').textContent === '');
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
    assert('cleared-key-uses-server', controller.el('MethodName').textContent.includes('Serverens API-nøkkel') && controller.el('PersonalClearKey').hidden);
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
    assert('personal-key-has-priority', controller.el('MethodName').textContent.includes('Personlig API-nøkkel') && !controller.el('PersonalClearKey').hidden);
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
    const server = admin('serverSettings');
    assert('admin-one-server-settings-group', server.parentElement === controller.form &&
        ['keyStatus','keyEditor','historySetup','quotaPolicy','personal'].every((name,i) => server.children[i+1] === admin(name)) &&
        server.nextElementSibling === admin('contentSettings') && !admin('personal').contains(admin('historyShared')));
    assert('admin-personal-switch-always-accessible', admin('chkPersonalYouTubeEnabled').checkVisibility() &&
        !admin('quotaPolicy').open && !admin('historySetup').open && !admin('personalDiagnostics').open);
    admin('guideToggle').click();
    assert('admin-guide-includes-consent-and-test-users-before-client', checkGuide(admin('setupGuidePage')));
    assert('admin-open-setup-guide', admin('settingsPage').hidden && admin('backToSettings').checkVisibility());
    admin('backToSettings').click();
    assert('admin-return-from-setup-guide', admin('setupGuidePage').hidden && admin('guideToggle').checkVisibility());
    admin('historySetup').open = true;
    controller.historyStatus(null);
    assert('admin-prevent-save-when-not-loaded', admin('historySave').disabled && !admin('historyRetry').hidden);
    controller.historyStatus({Configured:true, Managed:true, SharedEnabled:true, HasSecret:true, Active:true});
    assert('admin-managed-oauth-read-only', admin('historySave').disabled && admin('historySecret').disabled &&
        admin('historyShared').disabled && admin('historyReset').hidden);
    controller.historyStatus({Configured:false, SharedEnabled:false, Tracking:true});
    assert('admin-automatic-history-without-shared-client', admin('historySharedFields').hidden &&
        admin('historySummary').textContent === 'Shared sign-in Off · History Automatic');
    assert('no-player-configuration-or-guide', !admin('historyPlayer') && !admin('historyVersion') &&
        !/player client|player settings/i.test(admin('historySetup').textContent + admin('setupGuidePage').textContent));
    admin('historyShared').click();
    assert('admin-toggle-shows-credentials', !admin('historySharedFields').hidden &&
        admin('historyId').getClientRects().length && admin('historySecret').getClientRects().length &&
        !admin('historySecret').disabled && admin('historySummary').textContent.includes('Unsaved'));
    admin('historyId').value = 'example';
    admin('historySecret').value = 'dummy';
    admin('historySave').click();
    assert('explicit-admin-history-endpoint', pending[0].options.url.endsWith('/HistorySettings') &&
        JSON.parse(pending[0].options.data).OwnerUserId === ownerA);
    const oauthPayload = JSON.parse(pending[0].options.data);
    assert('admin-saves-only-oauth-credentials', !('PlayerClient' in oauthPayload) && !('PlayerVersion' in oauthPayload) &&
        oauthPayload.ClientId === 'example' && oauthPayload.ClientSecret === 'dummy');
    pending.shift().resolve({Configured:true, Active:true, ClientId:'example', Tracking:true}); await flush();
    assert('admin-login-secret-cleared', !admin('historySecret').value &&
        admin('historyState').textContent.includes('Saved') && admin('historyId').getClientRects().length);
    assert('admin-tracking-ready', admin('historySummary').textContent === 'Shared sign-in On · History Automatic' &&
        !admin('historyReset').hidden && !admin('historyReset').open && !admin('historyClear').checkVisibility());
    admin('historyShared').checked = false;
    admin('historyShared').onchange();
    admin('historySave').click();
    const disabled = JSON.parse(pending[0].options.data);
    assert('admin-pause-without-replacing-credentials', admin('historySharedFields').hidden &&
        !disabled.SharedEnabled && !disabled.Clear && !('ClientSecret' in disabled) && !('ClientId' in disabled));
    pending.shift().resolve({Configured:true, SharedEnabled:false, HasSecret:true, ClientId:'example', Tracking:true}); await flush();
    assert('admin-preserved-signin', !admin('historyShared').checked && admin('historyId').value === 'example' &&
        !admin('historySecret').value && admin('historySecret').placeholder.includes('Saved') &&
        admin('historySummary').textContent === 'Shared sign-in Off · History Automatic');
    admin('historyShared').click();
    assert('admin-restore-saved-credentials', admin('historyId').value === 'example' && !admin('historySecret').value &&
        admin('historySecret').getClientRects().length && !admin('historyId').disabled);
    admin('historySecret').value = 'discard';
    admin('historyShared').click();
    assert('admin-hide-clears-typed-secret', !admin('historySecret').value && admin('historySecret').disabled);
    controller.historyEditing = false;
    admin('historySetup').open = false;
    requests = [];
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
        Server: { Units: 0, Searches: 0 }, Reserve: { Units: 0, Searches: 0 },
        Members: ['PersonalOAuth', 'PersonalApiKey', 'ServerOAuth', 'ServerApiKey', 'ServerApiKey'].map((Source, i) => ({
            Id: String(i + 1).repeat(32), Name: 'Profile ' + i, Source, OwnKey: i < 3,
            Usage: { UsedUnits:0, UnitLimit:i === 3 ? 5000 : 0, UsedSearches:0, SearchLimit:i === 3 ? 50 : 0, Deferred:i === 4 }
        }))
    });
    await usage;
    const quotaRows = [...admin('quotaRows').children].slice(1);
    assert('quota-rows-show-actual-credential', ['Personal OAuth', 'Personal API key', 'Server OAuth', 'Server API key', 'Server API key · Next reset']
        .every((source, i) => quotaRows[i].firstElementChild.textContent === 'Profile ' + i + ' · ' + source));
    assert('quota-weights-only-for-eligible-server-key-profiles', admin('quotaRows').querySelectorAll('input').length === 1 &&
        quotaRows[3].querySelector('input') && quotaRows[3].children[2].textContent === '0 / 50');
    assert('admin-expanded-usage-only', !admin('quotaSummary').checkVisibility() &&
        admin('usageMeters').checkVisibility() && admin('quotaRows').checkVisibility() && admin('quotaSearchNumber').textContent === '38');
    admin('quotaPolicy').open = false;
    assert('admin-collapsed-usage-only', !admin('usageMeters').checkVisibility() && admin('quotaSummary').checkVisibility() &&
        admin('summaryUnits').textContent.includes('25.8%') && admin('summarySearch').textContent.includes('38 / 100'));
    controller.loaded = false;
    const serverStatus = controller.checkServer();
    pending.shift().resolve({PersonalYouTubeEnabled:true, WorkerRunning:false, Creation:{Installed:false},References:{Installed:true},Lists:{Installed:true},MediaToolsAvailable:false,Details:'private-server-path'}); await serverStatus;
    assert('admin-disabled-worker-and-playback', view.textContent.includes('Worker: stopped') && view.textContent.includes('controls: unavailable') && view.textContent.includes('Direct YouTube playback: inactive') && !view.textContent.includes('private-server-path'));
    const pausedAdmin = controller.checkServer(); controller.onPause({}); pending.shift().resolve({PersonalYouTubeEnabled:true,WorkerRunning:true}); await pausedAdmin;
    assert('admin-late-status-after-navigation', view.querySelector('.ytPersonalServerStatus').textContent === '');
    view.querySelector('#chkPersonalYouTubeEnabled').checked = true;
    controller.loaded = true; controller.auto = []; controller.regionsLoaded = true;
    view.querySelectorAll('input[type=number]').forEach(input => input.value = '3');
    const resumeToggle = admin('chkShowYouTubeInContinueWatching');
    assert('continue-watching-opt-in', !resumeToggle.checked && !admin('chkShowLatestYouTubeOnHome').checked);
    resumeToggle.click();
    const saveResume = controller.flush();
    const resumePatch = JSON.parse(pending[0].options.data);
    assert('continue-watching-saves-independently', resumePatch.ShowYouTubeInContinueWatching === true &&
        Object.keys(resumePatch).length === 1);
    pending.shift().resolve({Saved:true});
    await saveResume;
    view.querySelector('#chkPersonalYouTubeEnabled').dispatchEvent(new Event('change'));
    await flush();
    controller.flush();
    const sent = JSON.parse(pending[0].options.data);
    assert('admin-enable-without-tools', sent.PersonalYouTubeEnabled && !('PersonalYouTubeMaxVideos' in sent) && !('PersonalYouTubeDownloaderPath' in sent));
    pending.shift().resolve({Saved:true}); await flush();
    assert('admin-save-reminds-restart', server.contains(admin('youtubeConfigurationStatus')) &&
        admin('personalSummary').checkVisibility() && admin('personalSummary').textContent.includes('Restart Emby'));
}

async function testSubscriptions() {
    setup();
    const personal = {...profile(), HasApiKey:false, HistoryLinked:true, HistoryAvailable:true,
        PersonalOAuth:true, PersonalOAuthAvailable:true, HistoryTracking:false};
    const el = name => controller.el(name);
    assert('subscriptions-hidden-for-api-key', el('Subscriptions').hidden);
    controller.render({...personal, PersonalOAuth:false, SharedOAuthAvailable:true});
    assert('subscriptions-hidden-for-shared-oauth', el('Subscriptions').hidden);
    const items = Array.from({length:127}, (_, i) => ({Id:'UC' + String(i).padStart(22, '0'), Name:'Channel ' + i}));
    const savedIds = items.slice(0,26).map(item => item.Id);
    for (const item of items.slice(0,26)) controller.info.set(item.Id, item);
    controller.render({...personal, Channels:savedIds});
    assert('subscriptions-opt-in-even-with-history-off', !el('Subscriptions').hidden && !requests.length);
    const reply = async (Items, NextPageToken) => {
        pending.shift().resolve({OwnerUserId:ownerA, Items, NextPageToken});
        await flush();
    };
    el('FetchSubscriptions').click();
    const first = JSON.parse(pending[0].options.data);
    assert('subscription-page-owner-from-session', pending[0].options.url.endsWith('/ChannelSearch') &&
        first.Subscriptions && first.ExpectedRevision === 1 && Object.keys(first).length === 2);
    await reply(items.slice(0,50), 'page2');
    assert('subscription-continuation', JSON.parse(pending[0].options.data).PageToken === 'page2');
    await reply(items.slice(48,98), 'page3');
    await reply(items.slice(98));
    const list = el('SubscriptionList');
    assert('subscriptions-no-duplicate-or-preselected', list.children.length === 127 &&
        list.querySelectorAll('input').length === 101 && list.querySelectorAll('small').length === 26 &&
        list.lastElementChild.textContent.includes('Channel 126') && !el('SubscriptionMore') &&
        el('AddSubscriptions').disabled && !controller.dirty());
    assert('subscriptions-use-page-scroll', getComputedStyle(list).overflowY === 'visible' &&
        list.scrollHeight <= list.clientHeight + 1 && el('SubscriptionActions').getBoundingClientRect().bottom <= list.getBoundingClientRect().top);
    list.lastElementChild.click();
    assert('last-subscription-selectable-immediately', el('AddSubscriptions').textContent.includes('(1)') &&
        !el('AddSubscriptionsEnd').hidden && el('AddSubscriptionsEnd').textContent === el('AddSubscriptions').textContent);
    el('SelectSubscriptions').click();
    assert('select-all-new', list.querySelectorAll(':checked').length === 101 && !pending.length);
    el('SelectSubscriptions').click();
    assert('clear-all-new', el('AddSubscriptions').disabled && el('AddSubscriptionsEnd').hidden);
    el('SelectSubscriptions').click();
    list.querySelector('input').click();
    el('AddSubscriptionsEnd').click();
    assert('subscription-import-requires-save', !pending.length && el('Mine').children.length === 126 &&
        !list.children.length && !el('PersonalSave').disabled && !controller.selected().includes(items[26].Id));
    el('PersonalSave').click();
    const saved = JSON.parse(pending[0].options.data);
    assert('save-more-than-100-unique-channels', saved.Channels.length === 126 &&
        new Set(saved.Channels).size === 126 && savedIds.every(id => saved.Channels.includes(id)));
    pending.shift().resolve({...personal, Revision:2, Channels:saved.Channels}); await flush();
    pending.shift().resolve({OwnerUserId:ownerA, ProfileRevision:2, State:'Ready'}); await flush();
    assert('large-selection-saved', !controller.dirty() && el('Mine').children.length === 126);
    controller.query.value = 'Channel 26';
    controller.query.oninput();
    el('Search').click();
    await reply(items.slice(26,27));
    el('Matches').querySelector('button').click();
    assert('manual-search-adds-above-100', controller.selected().length === 127 && controller.dirty());
    el('Mine').querySelector('button').click();
    el('Mine').querySelector('button').click();
    assert('can-undo-removal-above-100', controller.selected().length === 127);
    setup();
    controller.render(personal);
    el('FetchSubscriptions').click();
    el('CloseSubscriptions').click();
    await reply(items, 'cancelled');
    assert('closed-import-ignores-late-response', !pending.length && !el('SubscriptionList').children.length);
    el('FetchSubscriptions').click();
    await reply([]);
    assert('subscriptions-empty', el('SubscriptionStatus').textContent.includes('ingen abonnementer') && el('SubscriptionActions').hidden);
    el('CloseSubscriptions').click();
    el('FetchSubscriptions').click();
    await reply(items.slice(0,2), 'cycle');
    await reply(items.slice(1,3), 'cycle');
    assert('subscription-cycle-stops', !pending.length && el('SubscriptionList').children.length === 3 &&
        el('SubscriptionStatus').textContent.includes('samme side'));
    el('CloseSubscriptions').click();
    el('FetchSubscriptions').click();
    await reply(items.slice(0,2), 'next');
    pending.shift().resolve({OwnerUserId:ownerA, ErrorCode:'YouTubeQuotaExceeded'}); await flush();
    assert('subscription-partial-results-and-quota', el('SubscriptionStatus').textContent.includes('kvoten') &&
        el('SubscriptionList').children.length === 2 && !controller.dirty());
    api.owner = ownerB;
    controller.valid();
    assert('subscriptions-cleared-on-account-switch', !el('SubscriptionList').children.length &&
        el('Subscriptions').hidden && !controller.subscriptions && !controller.info.size);
}
