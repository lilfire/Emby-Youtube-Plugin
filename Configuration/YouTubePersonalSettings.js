define(['baseView', 'emby-input', 'emby-textarea', 'emby-button', 'emby-checkbox'], function (BaseView) {
    'use strict';
    function currentClient() {
        return window.ApiClient || (window.Dashboard && Dashboard.getCurrentApiClient && Dashboard.getCurrentApiClient());
    }
    function ownerId(api) { return String(api.getCurrentUserId() || '').replace(/-/g, '').toLowerCase(); }
    function mebibytes(bytes) { return Math.floor(Number(bytes) / 1048576); }
    function limitText(limits) {
        if (!limits) return '';
        if (limits.ChannelsExceedVideoLimit) return 'Du har flere kanaler enn administratorens grense på ' + limits.MaxVideos + ' videoer. Fjern kanaler før du lagrer.';
        return 'Neste oppdatering: opptil ' + limits.MaxVideos + ' videoer totalt, minst ' + limits.VideosPerChannel + ' per kanal når kanalen har så mange, høyst '
            + mebibytes(limits.MaxVideoBytes) + ' MiB per video og ' + mebibytes(limits.MaxCollectionBytes)
            + ' MiB for samlingen. Serverens felles lagringsbudsjett kan gi en lavere grense.';
    }
    function sameOwner(api, profile) {
        return ownerId(api) === String(profile.OwnerUserId || '').replace(/-/g, '').toLowerCase();
    }
    function missingSettings(profile) {
        if (!profile.Channels || !profile.Channels.length) return 'Legg til minst én kanal og velg «Lagre og oppdater».';
        if (!profile.HasApiKey && !profile.HasServerApiKey) return 'Serveren mangler API-nøkkel. Legg inn en personlig nøkkel eller kontakt administrator.';
        return '';
    }
    return class extends BaseView {
        constructor(view, params) {
            super(view, params);
            this.profile = null;
            this.active = false;
            this.sequence = 0;
            this.busy = false;
            this.jobTimer = null;
            this.jobSequence = 0;
            this.jobStatus = view.querySelector('.ytPersonalAvailability');
            this.form = view.querySelector('.ytPersonalForm');
            this.key = view.querySelector('#ytPersonalApiKey');
            this.channels = view.querySelector('#ytPersonalChannels');
            this.clearKey = view.querySelector('.ytPersonalClearKey');
            this.saveButton = view.querySelector('.ytPersonalSave');
            this.deleteButton = view.querySelector('.ytPersonalDelete');
            this.cancelDeleteButton = view.querySelector('.ytPersonalCancelDelete');
            this.deletePending = false;
            this.status = view.querySelector('.ytPersonalStatus');
            this.keyStatus = view.querySelector('.ytPersonalKeyStatus');
            this.limits = view.querySelector('.ytPersonalLimits');
            this.submit = event => { event.preventDefault(); this.save(); };
            this.reload = () => this.load();
            this.remove = () => this.deleteCollection();
            this.cancelDelete = () => { this.resetDelete(); this.status.textContent = ''; };
            this.form.addEventListener('submit', this.submit);
            view.querySelector('.ytPersonalReload').addEventListener('click', this.reload);
            this.deleteButton.addEventListener('click', this.remove);
            this.cancelDeleteButton.addEventListener('click', this.cancelDelete);
        }
        onResume(options) { super.onResume(options); this.active = true; this.load(); }
        onPause(options) {
            clearTimeout(this.jobTimer); this.jobTimer = null;
            this.active = false; this.sequence++; this.profile = null; this.busy = false;
            this.key.value = ''; this.channels.value = ''; this.clearKey.checked = false;
            this.keyStatus.textContent = ''; this.status.textContent = ''; this.jobStatus.textContent = ''; this.limits.textContent = ''; this.saveButton.disabled = true;
            this.resetDelete(); this.deleteButton.disabled = true;
            super.onPause(options);
        }
        render(profile) {
            this.resetDelete();
            this.profile = profile;
            this.profileClient = currentClient();
            this.channels.value = (profile.Channels || []).join('\n');
            this.key.value = ''; this.clearKey.checked = false;
            this.limits.textContent = limitText(profile.Limits);
            this.keyStatus.textContent = profile.HasApiKey
                ? 'Din personlige nøkkel brukes. La feltet stå tomt for å beholde den.'
                : profile.HasServerApiKey ? 'Serverens API-nøkkel brukes. Du kan la feltet stå tomt.'
                : 'Ingen API-nøkkel er tilgjengelig. Legg inn en egen nøkkel eller kontakt administrator.';
            this.clearKey.disabled = !profile.HasApiKey;
            this.deleteButton.disabled = !profile.Revision || profile.State === 'Deleted';
        }
        resetDelete() {
            this.deletePending = false;
            this.deleteButton.textContent = 'Slett samlingen';
            this.cancelDeleteButton.hidden = true;
        }
        matches(api, owner, sequence) {
            return this.active && sequence === this.sequence && currentClient() === api && ownerId(api) === owner;
        }
        clearPrivateView() {
            clearTimeout(this.jobTimer); this.jobTimer = null; this.jobSequence++;
            this.profile = null; this.key.value = ''; this.channels.value = ''; this.clearKey.checked = false;
            this.profileClient = null;
            this.keyStatus.textContent = ''; this.jobStatus.textContent = ''; this.limits.textContent = '';
            this.saveButton.disabled = true; this.resetDelete(); this.deleteButton.disabled = true;
        }
        async load() {
            if (this.busy) return;
            const api = currentClient(), sequence = ++this.sequence;
            const owner = api && ownerId(api);
            this.clearPrivateView();
            this.resetDelete(); this.deleteButton.disabled = true;
            this.status.textContent = 'Laster inn…';
            if (!api || !ownerId(api)) { this.status.textContent = 'Logg inn for å endre YouTube-innstillingene.'; return; }
            try {
                const profile = await api.ajax({ type: 'GET', url: api.getUrl('YouTubePlugin/MyProfile'), dataType: 'json' });
                if (!this.matches(api, owner, sequence)) { if (sequence === this.sequence) this.clearPrivateView(); return; }
                if (!sameOwner(api, profile)) { this.clearPrivateView(); this.status.textContent = 'Brukeren er endret. Last inn på nytt.'; return; }
                this.render(profile); this.status.textContent = ''; this.busy = false; this.saveButton.disabled = false;
                this.loadJob();
            } catch (error) {
                if (this.matches(api, owner, sequence)) this.status.textContent = 'Kunne ikke hente innstillingene. Logg inn på nytt hvis økten er utløpt.';
            }
        }
        async loadJob() {
            clearTimeout(this.jobTimer); this.jobTimer = null;
            const api = currentClient(), sequence = this.sequence;
            const owner = api && ownerId(api), jobSequence = ++this.jobSequence;
            if (!this.active || !api || !this.profile) return;
            if (this.profileClient !== api || !sameOwner(api, this.profile)) { this.clearPrivateView(); return; }
            let poll = true;
            try {
                const job = await api.ajax({ type: 'GET', url: api.getUrl('YouTubePlugin/MyJob'), dataType: 'json' });
                if (!this.matches(api, owner, sequence) || jobSequence !== this.jobSequence) { if (sequence === this.sequence && jobSequence === this.jobSequence) this.clearPrivateView(); return; }
                if (!sameOwner(api, job)) { this.clearPrivateView(); return; }
                if (job.ProfileRevision && job.ProfileRevision !== this.profile.Revision) {
                    this.jobStatus.textContent = 'Innstillingene er endret i en annen økt. Last inn på nytt.'; poll = false; return;
                }
                const messages = {
                    Disabled: 'Personlige biblioteker er ikke aktivert på serveren.',
                    Idle: missingSettings(this.profile) || 'Velg «Lagre og oppdater» for å opprette biblioteket.',
                    WaitingForSettings: missingSettings(this.profile) || 'Velg «Lagre og oppdater» for å starte.',
                    Queued: 'Oppdateringen står i kø.',
                    Cleaning: 'Rydder den tidligere samlingen…',
                    Fetching: 'Henter videoer fra kanalene dine…',
                    Buffering: 'Klargjør videoer: ' + job.CompletedVideos + ' av ' + job.TotalVideos + '.',
                    Publishing: 'Oppdaterer Emby-biblioteket…',
                    Ready: 'Biblioteket er klart med ' + job.TotalVideos + ' videoer.',
                    Cancelled: 'Oppdateringen ble avbrutt. Lagre for å prøve igjen.',
                    Deleted: 'Den personlige samlingen er slettet.',
                    Failed: 'Oppdateringen mislyktes. Kontroller innstillingene og prøv igjen.'
                };
                const errors = {
                    MediaToolsUnavailable: 'Administrator må konfigurere yt-dlp, FFmpeg og Node.js på serveren.',
                    InvalidServerSettings: 'Administrator må kontrollere størrelsesgrensene for personlig YouTube.',
                    StorageBudgetExceeded: 'Serverens lagringsbudsjett for personlig YouTube er brukt opp. Kontakt administrator.',
                    StorageBusy: 'Samlingen din er opptatt med en annen oppgave. Prøv å lagre på nytt om litt.',
                    StorageUnavailable: 'Den personlige medielagringen er ikke tilgjengelig. Kontakt administrator.',
                    YouTubeQuotaExceeded: 'YouTube rapporterer at kvoten eller forespørselsgrensen er nådd. Kvoten deles av alle nøkler i samme Google-prosjekt. Prøv igjen senere.',
                    YouTubeKeyRejected: this.profile.HasApiKey
                        ? 'YouTube avviste din personlige nøkkel. Kontroller at YouTube Data API v3 er aktivert og at nøkkelen tillater serveren.'
                        : 'YouTube avviste serverens nøkkel. Kontakt administrator eller legg inn en personlig nøkkel.',
                    YouTubeRequestFailed: 'Kunne ikke hente kanalene fra YouTube. Kontroller nøkkelen og prøv igjen.',
                    CleanupFailed: 'Serveren kunne ikke rydde den tidligere samlingen. Kontakt administrator før du prøver igjen.',
                    StorageFull: 'Serverens disk har ikke nok ledig plass. Kontakt administrator.',
                    YouTubeUnavailable: 'Fikk ikke kontakt med YouTube. Prøv igjen senere.',
                    YouTubeCatalogIncomplete: 'YouTube returnerte en ufullstendig videoliste. Prøv igjen senere.',
                    YouTubeDownloadBlocked: 'YouTube avviste nedlastinger fra serveren. Prøv igjen senere eller kontakt administrator.',
                    NoVideosFound: 'Kanalene har ingen tilgjengelige videoer.',
                    VideoUnavailable: 'En av videoene er slettet eller ikke tilgjengelig for serveren.',
                    VideoLoginRequired: 'En av videoene er privat eller krever innlogging hos YouTube.',
                    VideoNotReady: 'En av videoene er en premiere eller direktesending som ikke er klar ennå. Prøv igjen senere.',
                    VideoFormatUnsupported: 'En av videoene finnes ikke i et format serveren kan bruke.',
                    VideoTooLarge: 'En av videoene er større enn serverens grense per video.',
                    VideoDownloadFailed: 'En av videoene kunne ikke lastes ned. Prøv igjen senere.',
                    MediaToolTimeout: 'Behandlingen av en video tok for lang tid og ble stoppet. Prøv igjen senere.',
                    PublicationTimeout: 'Emby brukte for lang tid på å oppdatere biblioteket. Prøv igjen senere.',
                    MediaToolStuck: 'Et medieverktøy på serveren svarer ikke. Kontakt administrator.',
                    RefreshFailed: 'Serveren kunne ikke klargjøre eller publisere biblioteket. Kontakt administrator.',
                    StatusUnavailable: 'Serveren kunne ikke lese jobbstatus. Kontakt administrator.'
                };
                this.jobStatus.textContent = (job.State === 'Failed' && errors[job.ErrorCode]) || messages[job.State] || 'Jobbstatus er ikke tilgjengelig.';
            } catch (error) {
                if (this.matches(api, owner, sequence) && jobSequence === this.jobSequence) {
                    const status = error && (error.status || error.statusCode);
                    poll = status !== 401 && status !== 403;
                    this.jobStatus.textContent = poll ? 'Kunne ikke hente jobbstatus.' : 'Økten er utløpt eller tilgangen er fjernet. Logg inn på nytt.';
                    if (!poll) { this.clearPrivateView(); this.jobStatus.textContent = 'Økten er utløpt eller tilgangen er fjernet. Logg inn på nytt.'; }
                } else if (sequence === this.sequence && jobSequence === this.jobSequence) this.clearPrivateView();
            } finally {
                if (poll && this.matches(api, owner, sequence) && jobSequence === this.jobSequence) this.jobTimer = setTimeout(() => this.loadJob(), 3000);
            }
        }
        async save() {
            const api = currentClient();
            if (this.busy) return;
            if (!this.profile || !api || this.profileClient !== api || !sameOwner(api, this.profile)) {
                this.clearPrivateView();
                this.status.textContent = 'Last inn innstillingene på nytt før du lagrer.'; return;
            }
            const channels = [...new Set(this.channels.value.split(/\r?\n/).map(value => value.trim()).filter(Boolean))];
            if (channels.length > 100 || channels.some(value => !/^UC[A-Za-z0-9_-]{22}$/.test(value))) {
                this.status.textContent = 'Bruk gyldige kanal-ID-er som begynner med UC, én per linje.'; return;
            }
            const limits = this.profile.Limits;
            if (limits && channels.length > limits.MaxVideos) {
                this.status.textContent = 'Administrator tillater høyst ' + limits.MaxVideos + ' videoer, og hver kanal trenger minst én. Fjern kanaler før du lagrer.'; return;
            }
            const body = { ExpectedRevision: this.profile.Revision, Channels: channels };
            if (this.clearKey.checked) body.ClearApiKey = true;
            else if (this.key.value) body.ApiKey = this.key.value;
            this.key.value = ''; this.busy = true; this.saveButton.disabled = true;
            this.resetDelete(); this.deleteButton.disabled = true;
            const sequence = ++this.sequence;
            const owner = ownerId(api);
            clearTimeout(this.jobTimer); this.jobTimer = null; this.jobSequence++;
            this.status.textContent = 'Lagrer…';
            try {
                const profile = await api.ajax({ type: 'POST', url: api.getUrl('YouTubePlugin/MyProfile'), data: JSON.stringify(body), contentType: 'application/json', dataType: 'json' });
                if (!this.matches(api, owner, sequence)) { if (sequence === this.sequence) this.clearPrivateView(); return; }
                if (!sameOwner(api, profile)) { this.clearPrivateView(); this.status.textContent = 'Brukeren er endret. Last inn på nytt.'; return; }
                this.render(profile);
                this.status.textContent = missingSettings(profile) ? 'Lagret. ' + missingSettings(profile) : 'Kanalvalgene er lagret.';
                this.loadJob();
            } catch (error) {
                if (this.matches(api, owner, sequence)) {
                    const status = error && (error.status || error.statusCode);
                    if (status === 409) { this.profile = null; this.jobStatus.textContent = ''; this.status.textContent = 'Innstillingene er endret i en annen økt. Last inn på nytt.'; }
                    else this.status.textContent = 'Kunne ikke lagre. Skriv inn nøkkelen på nytt hvis den skal endres.';
                }
            } finally {
                delete body.ApiKey;
                if (this.active && sequence === this.sequence && !this.matches(api, owner, sequence)) this.clearPrivateView();
                if (this.active && sequence === this.sequence) { this.busy = false; this.saveButton.disabled = !this.profile; this.deleteButton.disabled = !this.profile || !this.profile.Revision || this.profile.State === 'Deleted'; }
            }
        }
        async deleteCollection() {
            const api = currentClient();
            if (this.busy || !this.profile || !this.profile.Revision || this.profile.State === 'Deleted') return;
            if (!api || this.profileClient !== api || !sameOwner(api, this.profile)) { this.clearPrivateView(); return; }
            if (!this.deletePending) {
                this.deletePending = true;
                this.deleteButton.textContent = 'Bekreft sletting'; this.cancelDeleteButton.hidden = false;
                this.status.textContent = 'Biblioteket, bufrede videoer, kanalvalg og lagret nøkkel slettes. Bekreft for å fortsette.';
                return;
            }
            const body = { ExpectedRevision: this.profile.Revision }, sequence = ++this.sequence;
            const owner = ownerId(api);
            clearTimeout(this.jobTimer); this.jobTimer = null; this.jobSequence++;
            this.busy = true; this.saveButton.disabled = true; this.deleteButton.disabled = true;
            this.resetDelete(); this.status.textContent = 'Sletter…';
            try {
                const profile = await api.ajax({ type: 'POST', url: api.getUrl('YouTubePlugin/MyProfile/Delete'), data: JSON.stringify(body), contentType: 'application/json', dataType: 'json' });
                if (!this.matches(api, owner, sequence)) { if (sequence === this.sequence) this.clearPrivateView(); return; }
                if (!sameOwner(api, profile)) { this.clearPrivateView(); this.status.textContent = 'Brukeren er endret. Last inn på nytt.'; return; }
                this.render(profile); this.status.textContent = 'Samlingen er slettet. Serveren rydder biblioteket og filene.';
                this.loadJob();
            } catch (error) {
                if (this.matches(api, owner, sequence)) {
                    const status = error && (error.status || error.statusCode);
                    if (status === 409) { this.profile = null; this.jobStatus.textContent = ''; this.status.textContent = 'Innstillingene er endret. Last inn på nytt før sletting.'; }
                    else this.status.textContent = 'Kunne ikke slette samlingen. Prøv igjen.';
                }
            } finally {
                if (this.active && sequence === this.sequence && !this.matches(api, owner, sequence)) this.clearPrivateView();
                if (this.active && sequence === this.sequence) { this.busy = false; this.saveButton.disabled = !this.profile; this.deleteButton.disabled = !this.profile || !this.profile.Revision || this.profile.State === 'Deleted'; }
            }
        }
        destroy(options) {
            clearTimeout(this.jobTimer); this.jobTimer = null;
            this.active = false; this.sequence++; this.key.value = ''; this.profile = null;
            this.form.removeEventListener('submit', this.submit);
            this.view.querySelector('.ytPersonalReload').removeEventListener('click', this.reload);
            this.deleteButton.removeEventListener('click', this.remove);
            this.cancelDeleteButton.removeEventListener('click', this.cancelDelete);
            super.destroy(options);
        }
    };
});
