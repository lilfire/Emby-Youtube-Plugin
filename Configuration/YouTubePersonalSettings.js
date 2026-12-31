define(['baseView', 'emby-input', 'emby-button', 'emby-checkbox'], function (BaseView) {
    'use strict';

    const profilePath = 'YouTubePlugin/MyProfile';
    const subscriptionPageSize = 10;
    const disabled = 'Personlig YouTube er ikke aktivert på serveren. Kontakt administrator.';
    const missingKey = 'Lagre en personlig nøkkel før du søker, eller be administratoren konfigurere serveren.';
    const keyErrors = {
        HistoryAuthFailed: 'YouTube-innloggingen mislyktes. Koble fra kontoen og logg inn på nytt.',
        PersonalKeyRejected: 'YouTube avviste din personlige nøkkel. Endre nøkkel og lagre på nytt.',
        ServerKeyRejected: 'YouTube avviste serverens nøkkel. Kontakt administrator eller legg inn en personlig nøkkel.'
    };
    const quotaErrors = {
        PersonalUnitLimit: 'Du har brukt opp dagens andel av serverens API-enheter.',
        PersonalSearchLimit: 'Du har brukt opp dagens søk. Prøv et @brukernavn eller en kanallenke.',
        QuotaStartsTomorrow: 'Etter at du fjerner egen nøkkel, får du tilgang til serverkvoten ved neste nullstilling.',
        QuotaUnavailable: 'Serveren kan ikke kontrollere kvoten akkurat nå. Prøv igjen senere.'
    };
    const searchErrors = {
        ...quotaErrors,
        ...keyErrors,
        MissingKey: missingKey,
        PersonalOAuthRequired: 'Koble til med egen OAuth-klient for å hente abonnementer.',
        InvalidChannelLink: 'Lim inn en lenke til en kanal, eller søk etter kanalnavnet.',
        SearchQuotaExceeded: 'Du kan ikke søke etter navn akkurat nå. Prøv igjen senere.',
        DirectLookupAvailable: 'Du kan ikke søke etter navn akkurat nå. Prøv et @brukernavn eller en kanallenke.',
        YouTubeQuotaExceeded: 'YouTube-kvoten er brukt opp. Prøv igjen senere.',
        Busy: 'Et annet oppslag pågår. Prøv igjen om litt.'
    };
    const jobErrors = {
        HistoryAuthFailed: keyErrors.HistoryAuthFailed,
        ...quotaErrors,
        StorageBusy: 'Samlingen din er opptatt med en annen oppgave. Prøv å lagre på nytt om litt.',
        StorageUnavailable: 'Den personlige medielagringen er ikke tilgjengelig. Kontakt administrator.',
        YouTubeQuotaExceeded: 'YouTube rapporterer at kvoten eller forespørselsgrensen er nådd. Prøv igjen senere.',
        YouTubeRequestFailed: 'Kunne ikke hente kanalene fra YouTube. Kontroller nøkkelen og prøv igjen.',
        CleanupFailed: 'Serveren kunne ikke rydde samlingen. Kontakt administrator før du prøver igjen.',
        StorageFull: 'Serverens disk har ikke nok ledig plass. Kontakt administrator.',
        YouTubeUnavailable: 'Fikk ikke kontakt med YouTube. Prøv igjen senere.',
        YouTubeCatalogIncomplete: 'YouTube returnerte en ufullstendig videoliste. Prøv igjen senere.',
        NoVideosFound: 'Kanalene har ingen tilgjengelige videoer.',
        RefreshFailed: 'Serveren kunne ikke hente videolisten. Kontakt administrator.',
        StatusUnavailable: 'Serveren kunne ikke lese jobbstatus. Kontakt administrator.'
    };

    function currentClient() {
        return window.ApiClient || (window.Dashboard && Dashboard.getCurrentApiClient && Dashboard.getCurrentApiClient());
    }
    function id(value) { return String(value || '').replace(/-/g, '').toLowerCase(); }
    function owner(api) { return api && id(api.getCurrentUserId()); }
    function element(tag, text, style) {
        const node = document.createElement(tag);
        if (style) node.className = style;
        node.textContent = text || '';
        return node;
    }

    return class extends BaseView {
        constructor(view, params) {
            super(view, params);
            const find = selector => view.querySelector(selector);
            this.el = name => find('.yt' + name);
            const form = this.el('PersonalForm');
            const guide = this.el('SetupGuide');
            const guideButton = this.el('GuideToggle');
            let origin = guideButton;
            const showGuide = (show, section) => {
                if (show) {
                    origin = section ? this.el(section + 'GuideLink') : guideButton;
                    if (section) {
                        for (const option of guide.querySelectorAll('details'))
                            option.open = option === this.el('Guide' + section);
                    }
                }
                form.hidden = show;
                guide.hidden = !show;
                const target = show ? this.el('GuideBack') : origin.getClientRects().length ? origin : guideButton;
                target.focus({ preventScroll: true });
                target.scrollIntoView({ block: 'center' });
            };
            guideButton.onclick = () => showGuide(true);
            this.el('OAuthGuideLink').onclick = () => showGuide(true, 'OAuth');
            this.el('KeyGuideLink').onclick = () => showGuide(true, 'Key');
            this.el('GuideBack').onclick = this.el('GuideDone').onclick = () => showGuide(false);
            this.query = find('#ytChannelQuery');
            this.key = find('#ytPersonalApiKey');
            this.hideShorts = this.el('HideShorts');
            this.hideShorts.onchange = () => { this.confirmDelete(false); this.controls(); };
            this.status = this.el('PersonalStatus');
            this.job = this.el('PersonalAvailability');
            this.searchStatus = this.el('SearchStatus');
            this.generation = 0;
            this.searchNumber = 0;
            this.jobNumber = 0;
            this.el('SearchForm').onsubmit = event => { event.preventDefault(); this.search(); };
            this.query.oninput = () => this.closeResults();
            this.el('More').onclick = () => this.search(this.next);
            this.el('Close').onclick = () => { this.closeResults(); this.query.focus(); };
            this.el('FetchSubscriptions').onclick = () => this.fetchSubscriptions();
            this.el('SubscriptionMore').onclick = () => {
                const s = this.subscriptions;
                if (!this.valid() || !s || s.loading) return;
                const first = s.visible;
                s.visible += subscriptionPageSize;
                this.renderSubscriptions(new Set(this.selected()), first);
                const row = this.el('SubscriptionList').children[first];
                if (row) {
                    row.tabIndex = -1;
                    row.focus({ preventScroll: true });
                    row.scrollIntoView({ block: 'nearest' });
                }
            };
            this.el('CloseSubscriptions').onclick = () => {
                this.closeSubscriptions();
                this.el('FetchSubscriptions').focus();
            };
            this.el('SelectSubscriptions').onclick = () => {
                const s = this.subscriptions;
                if (!this.valid() || !s) return;
                const select = s.checked.size !== s.available.length;
                s.checked = new Set(select ? s.available : []);
                for (const input of this.el('SubscriptionList').querySelectorAll('input')) input.checked = select;
                this.subscriptionActions();
            };
            this.el('AddSubscriptions').onclick = () => this.addSubscriptions();
            this.el('PersonalSave').onclick = () => this.save();
            this.refreshButton = this.el('PersonalRefresh');
            if (this.refreshButton) this.refreshButton.onclick = () => this.save(false, true);
            this.el('SaveKey').onclick = () => this.save();
            this.el('PersonalReload').onclick = () => {
                if (!this.dirty() || window.confirm('Forkast ulagrede endringer og last inn på nytt?')) this.load();
            };
            this.el('PersonalDelete').onclick = () => {
                if (this.pendingDelete) this.save(true);
                else this.confirmDelete(true);
            };
            this.el('PersonalCancelDelete').onclick = () => this.confirmDelete(false);
            this.el('PersonalClearKey').onclick = () => {
                this.removeKey = !this.removeKey;
                this.key.value = '';
                this.status.textContent = this.removeKey ?
                    'Nøkkelen fjernes når du lagrer. Serverkvoten kan tidligst brukes etter neste nullstilling.' : '';
                this.controls();
            };
            this.key.oninput = () => this.controls();
            if (this.el('History')) {
                this.el('HistoryConnect').onclick = () => this.historyAction('Start');
                this.el('OAuthId').oninput = this.el('OAuthSecret').oninput = () => this.controls();
                this.el('OwnConnect').onclick = () => this.historyAction('Start', true);
                this.el('HistoryDisconnect').onclick = () => this.historyAction('Disconnect');
                this.el('HistorySync').onclick = () => this.historyAction('Sync');
                this.el('HistoryCancel').onclick = () => this.historyAction('Cancel');
            }
        }

        onResume(options) {
            super.onResume(options);
            this.active = true;
            this.load();
        }
        onPause(options) { this.active = false; this.clear(); super.onPause(options); }
        destroy(options) { this.active = false; this.clear(); super.destroy(options); }

        resetPair() {
            clearTimeout(this.pairTimer);
            if (this.pairReturn) {
                window.removeEventListener('focus', this.pairReturn);
                document.removeEventListener('visibilitychange', this.pairReturn);
                this.pairReturn = null;
            }
            this.pairId = null;
            this.ownPair = false;
            if (!this.el('History')) return;
            const status = this.el('HistoryStatus');
            if (status.classList.contains('ytPairWaiting')) status.textContent = '';
            status.classList.remove('ytPairWaiting');
            this.el('PairLastReply').textContent = '';
            this.el('HistoryPair').hidden = true;
            this.el('HistoryCode').textContent = '';
            this.el('HistoryUrl').removeAttribute('href');
        }

        watchPair(requestId, code, url, interval) {
            this.pairId = requestId;
            this.el('HistoryCode').textContent = code;
            this.el('HistoryUrl').href = url;
            this.el('HistoryPair').hidden = false;
            this.el('HistoryStatus').classList.add('ytPairWaiting');
            this.pairReturn = () => {
                // Only check Emby's local state. The server follows Google's own interval.
                if (!document.hidden && this.pairId === requestId && !this.busy) this.historyAction('Poll');
            };
            window.addEventListener('focus', this.pairReturn);
            document.addEventListener('visibilitychange', this.pairReturn);
            this.nextPairStatus({ Interval: interval });
        }

        nextPairStatus(result) {
            if (result) {
                const status = this.el('HistoryStatus');
                const waiting = 'Emby venter på bekreftelse fra Google …';
                if (status.textContent !== waiting) status.textContent = waiting;
                const time = Date.parse(result.LastGoogleReplyUtc);
                if (Number.isFinite(time)) {
                    this.el('PairLastReply').textContent = 'Siste svar fra Google kl. ' +
                        new Date(time).toLocaleTimeString('nb-NO', {hour:'2-digit', minute:'2-digit', second:'2-digit'});
                }
            }
            clearTimeout(this.pairTimer);
            const generation = this.generation;
            this.pairTimer = setTimeout(() => {
                if (this.valid(generation) && this.pairId) this.historyAction('Poll');
            }, result ? (result.Interval || 2) * 1000 : 3000);
        }

        historyProgress(sync) {
            clearTimeout(this.historyTimer);
            const box = this.el('HistoryProgress');
            if (!box) return;
            box.hidden = !this.profile?.HistoryLinked || !this.profile.HistoryAvailable || this.profile.HistoryTracking === false ||
                this.profile.HistoryStatus === 'CatalogOnly';
            if (box.hidden) {
                if (this.profile?.HistoryLinked) this.pollHistory(15000);
                return;
            }
            const phase = sync?.State || 'Waiting';
            const running = ['Importing', 'Refreshing'].includes(phase);
            const when = sync?.LastSync ? new Date(sync.LastSync).toLocaleString('nb-NO') : '';
            this.el('HistoryActivity').hidden = !running;
            this.el('HistoryPhase').textContent = ({
                Waiting: 'Venter på kanalene. Synkroniseringen starter automatisk.',
                Importing: 'Henter eldre seerhistorikk …',
                Refreshing: 'Henter nye avspillinger …',
                Partial: 'Henter resten av seerhistorikken automatisk etter en kort pause.',
                Failed: 'Synkroniseringen ble avbrutt. Prøver igjen automatisk.',
                Synced: when ? 'Sist synkronisert ' + when : 'Synkronisert'
            })[phase] || '';
            this.el('HistoryCoverage').textContent = sync?.Pages ?
                'Historikk fra YouTube · ' + sync.Pages + (sync.Pages === 1 ? ' side · ' : ' sider · ') +
                sync.Entries + (sync.Entries === 1 ? ' oppføring · ' : ' oppføringer · ') +
                sync.Matched + ' treff i dine kanaler' : '';
            this.el('Metrics').hidden = !sync?.Videos;
            this.el('Finished').textContent = sync?.Finished ?? 0;
            this.el('Started').textContent = sync?.InProgress ?? 0;
            this.el('Remaining').textContent = Math.max(0, (sync?.Videos || 0) - (sync?.Finished || 0) - (sync?.InProgress || 0));
            this.pollHistory(running ? 2500 : phase === 'Synced' ? 30000 : 8000);
        }

        // Check the local profile even with sync off so an open page sees admin changes.
        pollHistory(interval) {
            const generation = this.generation;
            const revision = this.profile.Revision;
            const poll = async () => {
                if (!this.valid(generation) || this.profile?.Revision !== revision) return;
                try {
                    const latest = await this.call(profilePath);
                    if (!this.valid(generation, latest) || latest.Revision !== revision || !latest.HistoryLinked) return;
                    if (this.pairId) return;
                    const fields = ['HistoryStatus', 'HistoryAvailable', 'SharedOAuthAvailable', 'PersonalOAuthAvailable',
                        'HistoryTracking', 'ServerKeyFallback', 'HasServerApiKey'];
                    if (fields.some(name => this.profile[name] !== latest[name])) {
                        for (const name of fields) this.profile[name] = latest[name];
                        this.accountStatus(this.profile);
                        this.renderQuota(latest.Quota);
                        this.controls();
                    }
                    if (this.el('HistoryStatus').textContent === 'Synkroniseringen fortsetter automatisk.' &&
                        latest.HistorySync?.State === 'Synced') this.el('HistoryStatus').textContent = 'Seerhistorikken er synkronisert.';
                    this.historyProgress(latest.HistorySync);
                } catch {
                    if (this.valid(generation)) this.historyTimer = setTimeout(poll, 15000);
                }
            };
            this.historyTimer = setTimeout(poll, interval);
        }

        async historyAction(action, personal = false) {
            if (this.busy || !this.valid() || !this.profile || this.dirty() || this.conflict) return;
            const generation = this.generation;
            this.busy = true;
            clearTimeout(this.pairTimer);
            this.controls();
            try {
                if (action === 'Sync') {
                    this.el('HistoryStatus').textContent = 'Henter seerhistorikk fra YouTube …';
                    this.historyProgress({ State: 'Importing' });
                }
                const payload = {
                    OwnerUserId: this.profile.OwnerUserId, ExpectedRevision: this.profile.Revision,
                    Action: action, RequestId: this.pairId || undefined
                };
                if (action === 'Start') {
                    this.ownPair = personal;
                    if (personal) {
                        payload.PersonalOAuth = true;
                        payload.ClientId = this.el('OAuthId').value.trim();
                        payload.ClientSecret = this.el('OAuthSecret').value.trim();
                    }
                    this.clearOAuth();
                    this.el('HistoryStatus').textContent = 'Henter innloggingskode …';
                }
                const result = await this.call(profilePath + '/History', payload);
                if (!this.valid(generation, result)) return;
                if (action === 'Sync') {
                    this.historyProgress(result.HistorySync);
                    this.el('HistoryStatus').textContent = result.State === 'Synced' ? 'Seerhistorikken er synkronisert.' :
                        ['Partial', 'Waiting'].includes(result.State) ? 'Synkroniseringen fortsetter automatisk.' :
                        'Kunne ikke hente seerhistorikken. Prøv igjen senere.';
                } else if (result.State === 'Start') {
                    this.watchPair(result.RequestId, result.UserCode, result.VerificationUrl, result.Interval);
                } else if (result.State === 'Waiting') {
                    this.nextPairStatus(result);
                } else {
                    this.resetPair();
                    this.busy = false;
                    this.load();
                }
            } catch (error) {
                if (!this.failure(error, generation)) {
                    if (action === 'Sync') {
                        this.el('HistoryStatus').textContent = 'Kunne ikke hente seerhistorikken. Prøv igjen senere.';
                    } else if (action === 'Poll' && this.pairId && (!error?.status || error.status >= 500)) {
                        this.el('HistoryStatus').textContent = 'Mistet kontakt med Emby. Sjekker status på nytt …';
                        this.nextPairStatus();
                    } else if (action === 'Poll') {
                        this.busy = false;
                        this.load();
                    } else {
                        this.resetPair();
                        this.el('HistoryStatus').textContent = 'Tilkoblingen mislyktes. Last inn på nytt og prøv igjen.';
                    }
                }
            } finally {
                if (this.valid(generation)) {
                    this.busy = false;
                    this.controls();
                }
            }
        }

        clear() {
            clearTimeout(this.historyTimer);
            if (this.el('HistoryProgress')) this.el('HistoryProgress').hidden = true;
            this.resetPair();
            this.clearOAuth();
            this.el('Connection').hidden = true;
            this.el('HistoryInfo').open = false;
            this.el('OAuthUsage').textContent = '';
            this.el('Metrics').hidden = true;
            for (const name of ['MethodName', 'MethodNote', 'Badge', 'Finished', 'Started', 'Remaining', 'HistoryPhase', 'HistoryCoverage'])
                this.el(name).textContent = '';
            if (this.el('History')) {
                this.el('History').hidden = true;
                this.el('HistoryStatus').textContent = '';
            }
            this.generation++;
            this.jobNumber++;
            clearTimeout(this.jobTimer);
            this.jobTimer = null;
            clearInterval(this.identityTimer);
            this.api = this.profile = this.owner = null;
            this.denied = this.busy = this.conflict = this.removeKey = this.enabled = this.resolving = false;
            this.lookupTask = null;
            this.refreshing = this.resolveAfterSave = false;
            this.channels = [];
            this.removed = new Set();
            this.info = new Map();
            this.query.value = this.key.value = '';
            this.hideShorts.checked = false;
            this.status.textContent = this.job.textContent = '';
            this.el('Key').open = this.el('Options').open = false;
            this.el('KeyAction').textContent = 'Egen API-nøkkel';
            this.el('PersonalLimits').textContent = this.el('KeyHelp').textContent = '';
            this.el('Mine').replaceChildren();
            this.el('Count').textContent = '';
            this.renderQuota(null);
            this.el('Empty').hidden = true;
            this.closeSubscriptions();
            this.confirmDelete(false);
            this.closeResults();
        }

        valid(generation = this.generation, response) {
            if (!this.active || generation !== this.generation || !this.api) return false;
            if (currentClient() === this.api && owner(this.api) === this.owner &&
                (!response || id(response.OwnerUserId) === this.owner)) return true;
            this.clear();
            this.status.textContent = 'Brukeren er endret. Last inn på nytt.';
            this.el('Options').open = true;
            return false;
        }

        async call(path, body) {
            const api = this.api;
            const options = { type: body ? 'POST' : 'GET', url: api.getUrl(path), dataType: 'json' };
            if (body) Object.assign(options, { data: JSON.stringify(body), contentType: 'application/json' });
            return api.ajax(options);
        }

        failure(error, generation) {
            if (!this.valid(generation)) return true;
            const status = error && (error.status || error.statusCode);
            if (status === 401 || status === 403) {
                this.clear();
                this.status.textContent = 'Økten er utløpt eller tilgangen er fjernet. Logg inn på nytt.';
                return true;
            }
            if (status === 409) { this.changed(); return true; }
            return false;
        }

        changed() {
            this.closeSubscriptions();
            this.resetPair();
            this.clearOAuth();
            this.conflict = true;
            this.renderQuota(null);
            this.jobNumber++;
            this.searchNumber++;
            this.searching = false;
            clearTimeout(this.jobTimer);
            this.jobTimer = null;
            this.job.textContent = this.searchStatus.textContent = '';
            this.status.textContent = 'Innstillingene er endret i en annen økt. Last inn på nytt.';
            this.el('Options').open = true;
            this.controls();
        }

        async load() {
            if (this.busy || !this.active) return;
            this.clear();
            this.api = currentClient();
            this.owner = owner(this.api);
            if (!this.owner) { this.status.textContent = 'Logg inn for å endre YouTube-innstillingene.'; return; }
            const generation = this.generation;
            this.identityTimer = setInterval(() => this.valid(), 500);
            this.status.textContent = 'Laster inn…';
            try {
                const profile = await this.call(profilePath);
                if (!this.valid(generation, profile)) return;
                this.status.textContent = '';
                this.render(profile);
                if (profile.HistoryRequestId && profile.HistoryUserCode && profile.HistoryVerificationUrl) {
                    this.ownPair = !!profile.PersonalPair;
                    this.watchPair(profile.HistoryRequestId, profile.HistoryUserCode, profile.HistoryVerificationUrl);
                    this.controls();
                }
                this.loadJob();
            } catch (error) {
                if (!this.failure(error, generation)) {
                    this.status.textContent = 'Kunne ikke hente innstillingene. Prøv igjen.';
                    this.el('Options').open = true;
                }
            }
        }

        connection() {
            const p = this.profile;
            this.el('Connection').hidden = !p;
            if (!p) return;
            const linked = p.HistoryLinked && !this.serverFallback();
            const unavailable = linked && !p.HistoryAvailable;
            const waiting = !!this.pairId;
            const failed = linked && p.HistoryStatus === 'AuthFailed';
            const label = this.el('Badge');
            label.dataset.state = waiting || unavailable ? 'pending' : failed ? 'error' : linked ? 'active' : '';
            label.textContent = waiting ? 'Venter på Google' : unavailable ? 'Utilgjengelig' : failed ? 'Logg inn på nytt' :
                linked ? 'Tilkoblet' : this.hasKey() ? 'I bruk' : 'Velg tilgang';
            this.el('MethodName').textContent = waiting ? 'Google-innlogging' :
                linked ? 'YouTube-konto' : p.HasApiKey ? 'Personlig API-nøkkel' :
                p.HasServerApiKey ? 'Serverens API-nøkkel' : 'Koble til YouTube';
            this.el('MethodNote').textContent = waiting ? (this.ownPair ? 'Egen OAuth-klient' : 'Serverens OAuth-klient') :
                this.serverFallback() ? 'Delt kvote · Historikksynk er av' :
                linked ? (p.PersonalOAuth ? 'Egen OAuth-klient · eget prosjekt' : 'Serverens OAuth-klient · delt prosjekt') :
                this.hasKey() ? 'Seerstatus lagres bare i Emby' : 'Velg Google-innlogging eller en API-nøkkel';
        }

        clearOAuth() {
            this.el('OAuthId').value = this.el('OAuthSecret').value = '';
            this.el('OAuth').open = false;
        }

        accountStatus(profile) {
            if (this.el('History')) {
                const states = {
                    Denied: 'Google-tilgangen ble avvist. Start tilkoblingen på nytt.',
                    Expired: 'Koden utløp. Start tilkoblingen på nytt for å få en ny kode.',
                    Revoked: 'Emby-økten eller profilen ble endret. Start tilkoblingen på nytt.',
                    ClientRejected: 'Google avviste OAuth-klienten. Kontroller klient-ID og klienthemmelighet.',
                    MissingRefresh: 'Google ga ingen varig tilgang. Tilkoblingen ble ikke lagret.',
                    PairFailed: 'Emby kunne ikke fullføre tilkoblingen. Prøv på nytt.',
                    CatalogOnly: 'Google-kontoen er koblet til. Serveren mangler spillerinnstillinger for historikk.',
                    Matched: 'YouTube oppgir samme avspillingsposisjon som siste rapport fra Emby.',
                    Accepted: 'YouTube mottok siste rapport. Endringen i seerloggen er ikke bekreftet.',
                    MarkPending: 'Markeringen er lagret i Emby. Venter på YouTube.',
                    MarkAccepted: 'YouTube mottok sluttposisjonen. Endringen i seerloggen er ikke bekreftet.',
                    MarkConfirmed: 'Videoen er bekreftet som sett i YouTube-loggen.',
                    MarkRemoved: 'YouTube bekreftet fjerning fra seerloggen.',
                    MarkFailed: 'Endringen hos YouTube kunne ikke bekreftes. Emby bruker status fra YouTube ved neste treff.',
                    ReportFailed: 'Siste avspilling kunne ikke rapporteres til YouTube.',
                    AuthFailed: keyErrors.HistoryAuthFailed
                };
                this.el('HistoryStatus').textContent = profile.HistoryLinked ?
                    (!profile.HistoryAvailable ? ((profile.PersonalPair && states[profile.HistoryStatus]) ||
                        (this.serverFallback() ?
                            'Serverens OAuth er slått av. Kanalsøk og oppdateringer bruker serverens API-nøkkel. Google-tilkoblingen er lagret og tas i bruk igjen når OAuth slås på.' :
                            profile.PersonalOAuth || !profile.PersonalOAuthAvailable ?
                            'Google-innlogging er utilgjengelig. Tilkoblingen er lagret.' :
                            'Serverens OAuth er slått av, og serveren mangler API-nøkkel. Koble til med egen OAuth-klient for å søke og oppdatere kanaler.')) :
                        states[profile.HistoryStatus] || '') :
                    profile.HasApiKey ? 'For å bytte til Google-innlogging må du først fjerne den personlige API-nøkkelen og lagre.' :
                        states[profile.HistoryStatus] || (profile.HistoryTracking === false ?
                        'Du kan koble til Google for kanalsøk og videolister. Seerhistorikk er av på serveren.' :
                        '');
            }
        }

        render(profile) {
            this.quota = null;
            this.profile = profile;
            this.historyProgress(profile.HistorySync);
            this.renderQuota(profile.HasApiKey || profile.HistoryLinked && profile.HistoryAvailable ? profile.Quota : null);
            this.accountStatus(profile);
            this.clearOAuth();
            if (profile.HistoryLinked && !this.hasKey()) this.el('OAuth').open = true;
            this.channels = [...profile.Channels];
            this.hideShorts.checked = !!profile.HideShorts;
            this.removed.clear();
            this.removeKey = false;
            this.key.value = '';
            this.el('PersonalLimits').textContent = profile.Limits && profile.Limits.VideosPerChannel ?
                'Viser opptil ' + profile.Limits.VideosPerChannel + ' videoer per kanal, som for serverens kanaler.' : '';
            this.el('KeyAction').textContent = profile.HasApiKey ? 'Endre egen API-nøkkel' : 'Egen API-nøkkel';
            this.el('KeyHelp').textContent = profile.HasApiKey ? 'La feltet stå tomt for å beholde nøkkelen.' :
                profile.HasServerApiKey ? 'En egen nøkkel er valgfri. Lar du feltet stå tomt, bruker du fortsatt serverens nøkkel.' : missingKey;
            this.el('Key').open = !this.hasKey() && this.enabled && !profile.PersonalOAuthAvailable && !profile.HistoryLinked;
            this.renderLists();
        }

        renderQuota(quota) {
            const usage = this.el('OAuthUsage');
            usage.hidden = !this.profile?.HistoryLinked || !quota || !this.profile.HistoryAvailable;
            usage.textContent = usage.hidden ? '' : 'Din bruk i Emby i dag · ' + quota.OtherUnitsToday +
                ' API-enheter · ' + quota.SearchCallsToday + ' søk';
            if (this.profile?.HistoryLinked && !this.serverFallback()) quota = null;
            const summary = this.el('Quota');
            const personal = this.profile?.HasApiKey;
            // A job poll may finish after a more recent channel lookup.
            const last = this.quota;
            if (personal && quota && last && (quota.Day < last.Day || quota.Day === last.Day &&
                (quota.SearchCallsToday < last.SearchCallsToday || quota.OtherUnitsToday < last.OtherUnitsToday))) return;
            this.quota = personal ? quota : null;
            summary.hidden = !quota;
            const deferred = !personal && quota?.Deferred;
            this.el('QuotaMeters').hidden = !quota || !!deferred;
            this.el('QuotaDeferred').textContent = deferred ? quotaErrors.QuotaStartsTomorrow : '';
            if (!quota || deferred) {
                this.el('QuotaUnits').textContent = this.el('QuotaSearch').textContent = '';
                this.el('QuotaUnitsFill').style.width = this.el('QuotaSearchFill').style.width = '0%';
                if (!quota) {
                    this.el('QuotaTitle').textContent = this.el('QuotaNote').textContent = '';
                    return;
                }
            }
            if (personal) {
                this.el('QuotaTitle').textContent = 'Din personlige kvote i dag';
                this.el('QuotaNote').textContent = 'Estimert forbruk i Emby';
                this.renderMeter('QuotaUnits', 'API-enheter', quota.OtherUnitsToday, quota.OtherDailyLimit);
                this.renderMeter('QuotaSearch', 'Søk', quota.SearchCallsToday, quota.SearchDailyLimit);
            } else {
                this.el('QuotaTitle').textContent = 'Din andel av serverkvoten i dag';
                // ResetSeconds is truncated to whole seconds. Round to the nearest minute.
                const reset = new Date(Math.round((Date.now() + quota.ResetSeconds * 1000) / 60000) * 60000);
                this.el('QuotaNote').textContent = 'Nullstilles kl. ' +
                    reset.toLocaleTimeString('nb-NO', {hour: '2-digit', minute: '2-digit'});
                if (deferred) return;
                this.renderMeter('QuotaUnits', 'API-enheter', quota.UsedUnits, quota.UnitLimit);
                this.renderMeter('QuotaSearch', 'Søk', quota.UsedSearches, quota.SearchLimit);
            }
        }

        renderMeter(name, label, used, limit) {
            const line = this.el(name);
            const bar = this.el(name + 'Fill');
            const percent = limit > 0 ? 100 * used / limit : 0;
            bar.style.width = Math.min(100, percent) + '%';
            bar.classList.toggle('danger', percent >= 100);
            bar.classList.toggle('warn', percent >= 70 && percent < 100);
            const warning = percent >= 100 ? ' · Grensen er nådd' : percent >= 70 ? ' · Nær grensen' : '';
            const fraction = name === 'QuotaUnits' && limit ? ' (' + percent.toFixed(1).replace('.', ',') + ' %)' : '';
            const value = limit ? used + ' / ' + limit + fraction : 'Ingen kvote';
            line.replaceChildren(element('span', label + warning), ' ', element('strong', value));
        }

        serverFallback() {
            const p = this.profile;
            return !!(p?.ServerKeyFallback && p.HistoryLinked && !p.HistoryAvailable && !p.PersonalOAuth && p.HasServerApiKey);
        }

        hasKey() { return this.profile && (this.profile.HistoryLinked ? this.profile.HistoryAvailable || this.serverFallback() :
            this.profile.HasApiKey || this.profile.HasServerApiKey); }
        selected() { return this.channels.filter(channel => !this.removed.has(channel)); }
        dirtyChannels() {
            return this.profile && (this.selected().join(',') !== this.profile.Channels.join(',') ||
                this.hideShorts.checked !== !!this.profile.HideShorts);
        }
        dirty() { return this.profile && (this.removeKey || !!this.key.value || this.dirtyChannels()); }

        controls() {
            const locked = this.busy || !this.profile || this.conflict || !!this.pairId;
            const linked = !!this.profile?.HistoryLinked;
            this.el('Key').hidden = linked || !!this.pairId;
            if (this.el('History')) {
                const shared = this.profile?.SharedOAuthAvailable ?? this.profile?.HistoryAvailable;
                const own = this.profile?.PersonalOAuthAvailable;
                const historyOff = linked && !this.profile?.HistoryAvailable;
                const blocked = locked || !!this.dirty() || !!this.profile?.HasApiKey || !this.enabled;
                this.connection();
                this.el('History').hidden = !linked && !this.pairId && !(this.enabled && (shared || own));
                const sync = this.profile?.HistoryTracking === false ? 'Kanalsøk og videolister' : 'Synkroniser seerhistorikk';
                this.el('OwnNote').textContent = 'Egen kvote · ' + sync;
                this.el('SharedNote').textContent = 'Delt kvote · ' + sync;
                this.el('HistoryConnect').hidden = linked || !shared || !!this.pairId || !this.enabled;
                this.el('HistoryConnect').disabled = blocked;
                this.el('SwitchClient').hidden = !linked;
                this.el('OAuth').hidden = !own || !!this.profile?.PersonalOAuth || !!this.pairId || !this.enabled;
                this.el('Methods').hidden = this.el('Key').hidden && this.el('OAuth').hidden && this.el('HistoryConnect').hidden;
                const clientId = this.el('OAuthId'), secret = this.el('OAuthSecret');
                clientId.disabled = secret.disabled = blocked;
                this.el('OwnConnect').disabled = blocked || !clientId.value.trim() || !secret.value.trim();
                this.el('HistoryInfo').hidden = this.el('History').hidden || !!this.pairId || this.profile?.HistoryTracking === false;
                this.el('HistorySync').hidden = !linked || historyOff || this.profile?.HistoryTracking === false || this.profile?.HistoryStatus === 'CatalogOnly' || !!this.pairId;
                this.el('HistorySync').disabled = locked || !!this.dirty();
                this.el('HistoryDisconnect').textContent = historyOff ? 'Fjern lagret Google-tilkobling' : 'Koble fra YouTube';
                this.el('HistoryDisconnect').hidden = !linked || !!this.pairId;
                this.el('HistoryDisconnect').disabled = locked || !!this.dirty();
                this.el('HistoryCancel').disabled = this.busy;
            }
            const canSearch = !locked && this.enabled && this.hasKey();
            const personal = this.enabled && linked && this.profile.PersonalOAuth && this.profile.HistoryAvailable && !this.conflict;
            this.el('Subscriptions').hidden = !personal;
            if (!personal && this.subscriptions) this.closeSubscriptions();
            this.el('FetchSubscriptions').disabled = locked || !personal;
            this.el('SubscriptionMore').disabled = locked;
            this.el('SelectSubscriptions').disabled = locked;
            this.subscriptionActions();
            this.query.disabled = !canSearch;
            this.el('Search').disabled = !canSearch || !this.query.value.trim() || this.searching;
            this.el('More').disabled = !canSearch || this.searching;
            this.el('PersonalForm').classList.toggle('ytDirty', !!this.dirty());
            this.job.hidden = this.enabled && !!this.dirtyChannels() && !this.busy;
            this.el('PersonalSave').disabled = locked || !this.dirty();
            if (this.refreshButton) this.refreshButton.disabled = !canSearch || this.refreshing || this.dirty() || !this.profile.Channels.length;
            this.hideShorts.disabled = locked;
            this.el('PersonalReload').disabled = this.busy;
            this.el('PersonalDelete').disabled = locked || !this.profile.Revision || this.profile.State === 'Deleted';
            this.el('PersonalClearKey').hidden = !this.profile || !this.profile.HasApiKey;
            this.el('PersonalClearKey').disabled = locked;
            this.el('PersonalClearKey').textContent = this.removeKey ? 'Angre fjerning av nøkkel' : 'Fjern personlig nøkkel';
            this.el('SaveKey').hidden = !this.profile || this.dirtyChannels() || !!this.hasKey() && !this.key.value;
            this.el('SaveKey').disabled = locked || !this.key.value.trim();
            this.key.disabled = locked || this.removeKey || linked;
            this.el('PersonalForm').querySelectorAll('[data-action]').forEach(button => {
                button.disabled = locked || button.dataset.action === 'locked';
            });
        }

        async loadJob() {
            clearTimeout(this.jobTimer);
            this.jobTimer = null;
            if (!this.valid() || !this.profile || this.conflict) return;
            const generation = this.generation, number = ++this.jobNumber;
            try {
                const job = await this.call('YouTubePlugin/MyJob');
                if (number !== this.jobNumber || !this.valid(generation, job)) return;
                if (job.ProfileRevision && job.ProfileRevision !== this.profile.Revision) {
                    if (this.pairId) {
                        if (!this.busy) this.load();
                    } else this.changed();
                    return;
                }
                if ((this.profile.HasApiKey || this.profile.HistoryLinked && !this.serverFallback()) && job.Quota) this.renderQuota(job.Quota);
                const wasEnabled = this.enabled;
                this.enabled = job.State !== 'Disabled' && !this.denied;
                this.refreshing = ['Queued', 'Cleaning', 'Fetching'].includes(job.State);
                if (!this.profile.HasApiKey && (!this.profile.HistoryLinked || this.serverFallback()))
                    this.renderQuota(this.enabled ? job.ServerQuota : null);
                const refreshHint = this.profile.Channels.length ? 'Velg «Oppdater alle kanaler» under «Flere valg» for å hente videoer.' : '';
                const messages = {
                    Disabled: disabled,
                    Idle: refreshHint,
                    WaitingForSettings: this.hasKey() ? refreshHint : this.profile.PersonalOAuthAvailable ?
                        'Velg Google-innlogging eller en API-nøkkel for å søke etter kanaler.' : missingKey,
                    Queued: 'Oppdaterer samlingen …', Cleaning: 'Rydder samlingen …', Fetching: 'Henter videoer …',
                    Ready: job.TotalVideos + (job.TotalVideos === 1 ? ' video' : ' videoer') + ' tilgjengelig under YouTube i Emby',
                    Cancelled: 'Oppdateringen ble avbrutt. Velg «Oppdater alle kanaler» under «Flere valg» for å prøve igjen.',
                    Deleted: 'Den personlige samlingen er slettet.',
                    Failed: 'Oppdateringen mislyktes. Kontroller innstillingene og prøv igjen.'
                };
                const rejected = this.profile.HistoryLinked && !this.serverFallback() ? keyErrors.HistoryAuthFailed : this.profile.HasApiKey ? keyErrors.PersonalKeyRejected : keyErrors.ServerKeyRejected;
                const failure = job.ErrorCode === 'YouTubeKeyRejected' ? rejected : jobErrors[job.ErrorCode];
                this.job.textContent = this.profile.HistoryLinked && !this.hasKey() ?
                    'Kanalsøk og oppdateringer krever en tilgjengelig nøkkel eller Google-innlogging.' :
                    (job.State === 'Failed' && failure) || (messages[job.State] ?? 'Jobbstatus er ikke tilgjengelig.');
                if (!this.enabled) {
                    this.job.textContent = disabled;
                    this.closeResults();
                    if (wasEnabled) this.el('Key').open = false;
                } else if (!wasEnabled) {
                    if (!this.hasKey() && !this.profile.PersonalOAuthAvailable && !this.profile.HistoryLinked) this.el('Key').open = true;
                    if (this.profile.Channels.length && this.hasKey()) this.resolveSaved();
                } else if (this.resolveAfterSave && job.State === 'Ready') {
                    // Resolve names from the completed listing, avoiding extra API calls while it loads.
                    this.resolveAfterSave = false;
                    this.resolveSaved();
                }
                this.controls();
            } catch (error) {
                if (number === this.jobNumber && !this.failure(error, generation)) this.job.textContent = 'Kunne ikke hente jobbstatus.';
            } finally {
                if (number === this.jobNumber && this.valid(generation)) this.jobTimer = setTimeout(() => this.loadJob(), 3000);
            }
        }

        closeResults() {
            this.searchNumber++;
            this.searching = false;
            this.results = [];
            this.next = null;
            this.searchStatus.textContent = '';
            this.el('Results').hidden = true;
            this.el('Matches').replaceChildren();
            this.controls();
        }

        // Serialize metadata, subscription and search requests, skipping superseded work.
        async lookup(input, number, subscriptions) {
            const generation = this.generation;
            const previous = this.lookupTask;
            const status = subscriptions ? this.el('SubscriptionStatus') : this.searchStatus;
            const current = () => this.valid(generation) && !this.conflict && !this.busy &&
                (!subscriptions || subscriptions === this.subscriptions) &&
                (number == null || this.searchNumber === number);
            const task = (async () => {
                if (previous) await previous;
                if (!current()) return;
                try {
                    const result = await this.call(profilePath + '/ChannelSearch', { ExpectedRevision: this.profile.Revision, ...input });
                    if (!current() || !this.valid(generation, result)) return;
                    if (result.ErrorCode === 'ProfileConflict') { this.changed(); return; }
                    if (result.ErrorCode === 'Disabled') {
                        this.denied = true;
                        this.enabled = false;
                        this.closeResults();
                        this.job.textContent = disabled;
                        return;
                    }
                    if ((this.profile.HasApiKey || this.profile.HistoryLinked && !this.serverFallback()) && result.Quota) this.renderQuota(result.Quota);
                    if (!subscriptions) for (const item of result.Items || []) this.info.set(item.Id, item);
                    if (result.ErrorCode) {
                        status.textContent = searchErrors[result.ErrorCode] || 'Kunne ikke hente kanaler. Prøv igjen.';
                        if (['MissingKey','PersonalKeyRejected','ServerKeyRejected'].includes(result.ErrorCode)) {
                            this.el('Key').open = true;
                            this.el('KeyHelp').textContent = this.searchStatus.textContent;
                        }
                    }
                    return result;
                } catch (error) {
                    if (current() && !this.failure(error, generation)) status.textContent = 'Kunne ikke hente kanaler. Prøv igjen.';
                }
            })();
            this.lookupTask = task;
            const result = await task;
            if (this.lookupTask === task) this.lookupTask = null;
            return result;
        }

        closeSubscriptions() {
            this.subscriptions = null;
            this.el('SubscriptionList').replaceChildren();
            this.el('SubscriptionMore').hidden = true;
            this.el('SubscriptionStatus').textContent = '';
            this.el('SubscriptionActions').hidden = this.el('CloseSubscriptions').hidden = true;
            this.el('FetchSubscriptions').hidden = false;
        }

        async fetchSubscriptions() {
            const fetch = this.el('FetchSubscriptions');
            if (!this.valid() || fetch.disabled || fetch.hidden) return;
            const s = this.subscriptions = { items: new Map(), checked: new Set(), available: [], loading: true, visible: subscriptionPageSize };
            const status = this.el('SubscriptionStatus');
            fetch.hidden = true;
            this.el('CloseSubscriptions').hidden = false;
            this.el('CloseSubscriptions').focus();
            const pages = new Set();
            let page;
            do {
                status.textContent = s.items.size ? 'Henter abonnementer … ' + s.items.size + ' funnet' : 'Henter abonnementer …';
                const result = await this.lookup({ Subscriptions: true, PageToken: page }, null, s);
                if (this.subscriptions !== s || !this.valid()) return;
                if (!result || result.ErrorCode) {
                    status.textContent ||= 'Kunne ikke hente abonnementene. Prøv igjen.';
                    break;
                }
                for (const item of result.Items) s.items.set(item.Id, item);
                page = result.NextPageToken;
                if (page && pages.has(page)) {
                    status.textContent = 'YouTube returnerte samme side flere ganger.';
                    break;
                }
                pages.add(page);
                status.textContent = '';
            } while (page);
            s.loading = false;
            s.error = status.textContent;
            this.renderSubscriptions(new Set(this.selected()));
            this.controls();
        }

        renderSubscriptions(selected, start = 0) {
            const s = this.subscriptions;
            if (!s || s.loading) return;
            const rows = document.createDocumentFragment();
            s.available = [];
            let index = 0;
            for (const [channel, item] of s.items) {
                const added = selected.has(channel);
                if (added) s.checked.delete(channel);
                else s.available.push(channel);
                // Select all applies to the complete import, including rows not yet displayed.
                index++;
                if (index <= start || index > s.visible) continue;
                const row = element(added ? 'div' : 'label', '', 'ytChannel');
                row.append(this.avatar(item, item.Name), element('span', item.Name, 'ytChannelInfo'));
                if (added) {
                    row.appendChild(element('small', 'Allerede lagt til'));
                } else {
                    const input = element('input');
                    input.type = 'checkbox';
                    input.dataset.action = 'change';
                    input.checked = s.checked.has(channel);
                    input.onchange = () => {
                        if (input.checked) s.checked.add(channel);
                        else s.checked.delete(channel);
                        this.subscriptionActions();
                    };
                    row.appendChild(input);
                }
                rows.appendChild(row);
            }
            const list = this.el('SubscriptionList');
            if (start) list.appendChild(rows);
            else list.replaceChildren(rows);
            const count = s.items.size;
            const more = this.el('SubscriptionMore');
            more.hidden = s.visible >= count;
            if (!more.hidden) more.textContent = 'Vis flere (' + s.visible + ' av ' + count + ' vist)';
            this.el('SubscriptionStatus').textContent = (s.error ? s.error + ' ' : '') +
                (count ? count + ' kanaler hentet · ' + s.available.length + ' nye' : s.error ? '' : 'Fant ingen abonnementer.');
        }

        subscriptionActions() {
            const s = this.subscriptions;
            if (!s) return;
            this.el('SubscriptionActions').hidden = !s.available.length;
            const count = s.checked.size;
            this.el('SelectSubscriptions').textContent = count === s.available.length ? 'Fjern alle valg' : 'Velg alle nye';
            const add = this.el('AddSubscriptions');
            add.disabled = !count || this.el('SelectSubscriptions').disabled;
            add.textContent = 'Legg til valgte (' + count + ')';
        }

        addSubscriptions() {
            const s = this.subscriptions;
            if (!this.valid() || !s || this.el('AddSubscriptions').disabled) return;
            const existing = new Set(this.channels);
            for (const channel of s.checked) {
                if (!existing.has(channel)) this.channels.push(channel);
                this.removed.delete(channel);
                if (!this.info.has(channel)) this.info.set(channel, s.items.get(channel));
            }
            this.closeSubscriptions();
            this.confirmDelete(false);
            this.status.textContent = s.checked.size + (s.checked.size === 1 ? ' kanal' : ' kanaler') +
                ' lagt til. Velg «Lagre» for å oppdatere.';
            this.renderLists();
            this.el('PersonalSave').focus();
        }

        async resolveSaved() {
            if (this.resolving || !this.valid() || !this.hasKey()) return;
            const generation = this.generation;
            this.searchStatus.textContent = '';
            this.resolving = true;
            this.renderLists();
            await this.lookup({ ResolveSaved: true });
            if (!this.valid(generation)) return;
            this.resolving = false;
            this.renderLists();
        }

        async search(page) {
            const text = this.query.value.trim();
            if (!this.valid() || this.query.disabled || this.searching || !text) return;
            if (!page) this.closeResults();
            const number = ++this.searchNumber;
            this.searching = true;
            this.searchStatus.textContent = 'Søker …';
            this.controls();
            const result = await this.lookup(page ? { Query: text, PageToken: page } : { Query: text }, number);
            if (number !== this.searchNumber || !this.valid()) return;
            this.searching = false;
            if (result && !result.ErrorCode) {
                this.results = [...new Set([...this.results, ...result.Items.map(item => item.Id)])];
                this.next = result.NextPageToken;
                this.searchStatus.textContent = this.results.length ? this.results.length + ' treff' :
                    'Fant ingen kanaler. Prøv et annet navn eller et @brukernavn.';
            }
            this.renderLists();
        }

        renderLists() {
            const selected = new Set(this.selected());
            const saved = new Set(this.profile.Channels);
            const count = selected.size;
            this.el('Count').textContent = '(' + count + ')';
            this.el('Empty').hidden = !!count;
            this.renderSubscriptions(selected);
            this.el('Results').hidden = !this.results.length && !this.next;
            this.el('More').hidden = !this.next;
            const focused = document.activeElement;
            const previous = focused && focused.dataset.focus;
            this.el('Matches').replaceChildren(...this.results.map(channel => this.row(channel, true, selected.has(channel), saved.has(channel))));
            this.el('Mine').replaceChildren(...this.channels.map(channel => this.row(channel, false, selected.has(channel), saved.has(channel))));
            this.controls();
            if (previous) {
                const replacement = [...this.el('PersonalForm').querySelectorAll('[data-focus]')].find(button => button.dataset.focus === previous);
                if (replacement && !replacement.disabled) replacement.focus({ preventScroll: true });
            }
        }

        avatar(item, name) {
            const avatar = element('span', name.split(/\s+/).slice(0, 2).map(word => word[0]).join('').toUpperCase(), 'ytAvatar');
            avatar.setAttribute('aria-hidden', 'true');
            if (item && item.Image) {
                const image = element('img');
                image.alt = '';
                image.loading = 'lazy';
                image.referrerPolicy = 'no-referrer';
                image.onerror = () => image.remove();
                image.src = item.Image;
                avatar.appendChild(image);
            }
            return avatar;
        }

        row(channel, result, selected, saved) {
            const item = this.info.get(channel);
            const name = item ? item.Name : this.resolving ? 'Henter kanal …' : 'Kanal utilgjengelig';
            const row = element('div', '', 'ytChannel');
            const info = element('div', '', 'ytChannelInfo');
            const link = element('a', name);
            link.href = 'https://www.youtube.com/channel/' + encodeURIComponent(channel);
            link.rel = 'noopener noreferrer';
            link.target = '_blank';
            info.appendChild(link);
            if (item && item.Handle) info.appendChild(element('small', item.Handle));
            if (item && result && item.Description) info.appendChild(element('small', item.Description));
            if (!item && !this.resolving && this.hasKey()) {
                const retry = element('button', 'Prøv igjen', 'ytAction');
                retry.type = 'button';
                retry.dataset.action = 'retry';
                retry.onclick = () => this.resolveSaved();
                info.appendChild(retry);
            }
            const removed = this.removed.has(channel);
            if (!result && (removed || !saved)) {
                info.appendChild(element('small', removed ? 'Fjernet' : 'Ny'));
            }
            const label = result ? (selected ? 'Lagt til' : 'Legg til') : (removed ? 'Angre' : 'Fjern');
            const button = element('button', label, 'ytAction');
            button.type = 'button';
            button.dataset.focus = (result ? 'match-' : 'mine-') + channel;
            button.dataset.action = result && selected ? 'locked' : 'change';
            button.setAttribute('aria-label', label + ' ' + name + (item && item.Handle ? ' ' + item.Handle : ''));
            button.onclick = () => {
                if (!this.valid() || button.disabled) return;
                if (selected) this.removed.add(channel);
                else {
                    if (!this.channels.includes(channel)) this.channels.push(channel);
                    this.removed.delete(channel);
                }
                this.confirmDelete(false);
                this.status.textContent = name + (selected ? ' er fjernet.' : ' er lagt til.') + ' Lagre for å oppdatere.';
                this.renderLists();
            };
            row.append(this.avatar(item, name), info, button);
            return row;
        }

        confirmDelete(pending) {
            this.pendingDelete = pending;
            this.el('PersonalCancelDelete').hidden = !pending;
            this.el('PersonalDelete').textContent = pending ? 'Bekreft sletting' : 'Slett samlingen';
            this.el('Confirm').textContent = pending ? 'Både kanalene og den personlige nøkkelen blir slettet.' : '';
        }

        async save(deleting = false, forceRefresh = false) {
            if (this.busy || this.conflict || !this.valid() || !this.profile) return;
            const body = { ExpectedRevision: this.profile.Revision };
            if (forceRefresh) {
                if (deleting || this.dirty() || this.refreshing || !this.enabled || !this.hasKey() || !this.profile.Channels.length) return;
                body.ForceRefresh = true;
            }
            if (!deleting) {
                body.Channels = this.selected();
                if (this.hideShorts.checked !== !!this.profile.HideShorts)
                    body.HideShorts = this.hideShorts.checked;
                if (this.removeKey) body.ClearApiKey = true;
                else if (this.key.value.trim()) body.ApiKey = this.key.value.trim();
            }
            this.confirmDelete(false);
            this.closeSubscriptions();
            this.key.value = '';
            this.busy = true;
            const generation = ++this.generation;
            this.jobNumber++;
            this.searchNumber++;
            this.searching = this.resolving = false;
            clearTimeout(this.jobTimer);
            this.jobTimer = null;
            this.controls();
            this.job.textContent = this.searchStatus.textContent = '';
            this.status.textContent = deleting ? 'Sletter …' : forceRefresh ? 'Starter oppdatering …' : 'Lagrer …';
            try {
                const profile = await this.call(profilePath + (deleting ? '/Delete' : ''), body);
                if (!this.valid(generation, profile)) return;
                if (deleting) { this.closeResults(); this.info.clear(); this.query.value = ''; }
                this.render(profile);
                this.resolveAfterSave = profile.Channels.some(channel => !this.info.has(channel));
                this.status.textContent = forceRefresh ? '' : deleting ? 'Kanalene og den personlige nøkkelen er slettet.' :
                    body.ApiKey && !body.Channels.length ? 'Nøkkelen er lagret.' : 'Innstillingene er lagret.';
                if (forceRefresh) {
                    this.refreshing = true;
                    this.job.textContent = 'Oppdaterer alle kanaler …';
                }
            } catch (error) {
                if (!this.failure(error, generation)) this.status.textContent = forceRefresh ? 'Kunne ikke starte oppdateringen. Prøv igjen.' : deleting ?
                    'Kunne ikke slette samlingen. Prøv igjen.' : body.ApiKey ? 'Kunne ikke lagre. Skriv inn nøkkelen på nytt og prøv igjen.' : 'Kunne ikke lagre. Prøv igjen.';
            } finally {
                if (this.valid(generation)) {
                    this.busy = false;
                    this.controls();
                    this.loadJob();
                }
            }
        }
    };
});
