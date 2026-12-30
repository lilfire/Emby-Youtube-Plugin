define([
    'baseView',
    'emby-input',
    'emby-select',
    'emby-button',
    'emby-checkbox'
], function (BaseView) {
    'use strict';

    const pluginId = 'B2C3D4E5-F6A7-4B5C-9D0E-1F2A3B4C5D6E';
    function client() {
        return window.ApiClient || (window.Dashboard && Dashboard.getCurrentApiClient && Dashboard.getCurrentApiClient());
    }

    function field(view, id) {
        return view.querySelector('#' + id);
    }

    function setText(view, id, text) {
        const el = field(view, id);
        if (el) {
            el.textContent = text || '';
        }
    }

    function splitEntries(text) {
        return (text || '')
            .split(/[,\n\r;]+/)
            .map(item => item.trim())
            .filter(item => item.length > 0);
    }

    function setConfigurationControlsDisabled(view, disabled) {
        const form = view.querySelector('.youtubeConfigurationForm');
        if (!form) {
            return;
        }
        form.querySelectorAll('input, select, textarea, button').forEach(control => {
            control.disabled = !!disabled;
        });
    }

    function formatNumber(n) {
        const value = Number(n) || 0;
        try { return value.toLocaleString(); }
        catch (e) { return String(value); }
    }

    function formatResetCountdown(seconds) {
        const total = Math.max(0, Math.floor(Number(seconds) || 0));
        if (total <= 0) return 'now';
        const h = Math.floor(total / 3600);
        const m = Math.floor((total % 3600) / 60);
        if (h >= 1) return h + 'h ' + m + 'm';
        return m + 'm';
    }

    function renderQuotaBucket(view, prefix, usedValue, limitValue, lifetimeValue, unit) {
        const used = Number(usedValue) || 0;
        const limit = Number(limitValue) || 1;
        const lifetime = Number(lifetimeValue) || 0;
        const pct = limit > 0 ? Math.min(100, Math.max(0, (used / limit) * 100)) : 0;

        setText(view, prefix + 'Number', formatNumber(used));
        setText(view, prefix + 'Total', formatNumber(limit));
        setText(view, prefix + 'Percent', pct.toFixed(1) + '%' + warning(pct));
        setText(view, prefix + 'Lifetime', 'Locally tracked: ' + formatNumber(lifetime) + ' ' + unit);

        const bar = field(view, prefix + 'Bar');
        const fill = field(view, prefix + 'BarFill');
        if (fill) fill.style.width = pct.toFixed(2) + '%';
        if (bar) {
            bar.classList.remove('warn', 'danger');
            if (pct >= 90) bar.classList.add('danger');
            else if (pct >= 70) bar.classList.add('warn');
        }
    }

    function warning(pct) {
        return pct >= 100 ? ' · Limit reached' : pct >= 70 ? ' · Near limit' : '';
    }

    function renderQuota(view, config) {
        const units = 100 * (config.QuotaOtherUnitsToday || 0) / (config.QuotaOtherDailyLimit || 10000);
        const searches = config.QuotaSearchCallsToday || 0, limit = config.QuotaSearchDailyLimit || 100;
        setText(view, 'summaryUnits', 'Estimated quota used ' + units.toFixed(1) + '%' + warning(units));
        setText(view, 'summarySearch', 'Searches ' + searches + ' / ' + limit + warning(100 * searches / limit));
        renderQuotaBucket(
            view,
            'quotaSearch',
            config.QuotaSearchCallsToday,
            config.QuotaSearchDailyLimit || 100,
            config.QuotaTotalSearchCalls,
            'calls');
        renderQuotaBucket(
            view,
            'quotaOther',
            config.QuotaOtherUnitsToday,
            config.QuotaOtherDailyLimit || 10000,
            config.QuotaTotalOtherUnits,
            'units');

        const resetSec = Number(config.QuotaResetSeconds) || 0;
        const reset = field(view, 'quotaReset');
        if (reset) {
            reset.textContent = '⏱ Reset in ' + formatResetCountdown(resetSec);
            reset.classList.toggle('quotaResetWarn', resetSec > 0 && resetSec < 1800);
        }
    }

    function pluginUrl(path) {
        const apiClient = client();
        if (apiClient && apiClient.getUrl) {
            return apiClient.getUrl(path);
        }

        return path.charAt(0) === '/' ? path : '/' + path;
    }

    function setGuideImages(view) {
        const images = view.querySelectorAll('[data-guide-image]');
        images.forEach(img => {
            const name = img.getAttribute('data-guide-image');
            if (name && !img.getAttribute('src')) {
                img.src = pluginUrl('YouTubePlugin/GuideImage/' + encodeURIComponent(name));
            }
        });
    }

    function populateTrendingRegions(view, regionResult, selectedValue) {
        const select = field(view, 'selectTrendingRegion');
        if (!select) {
            return false;
        }

        const selected = String(selectedValue || '').trim().toUpperCase();
        const regions = (regionResult && regionResult.Regions) || [];
        select.innerHTML = '';

        const defaultOption = document.createElement('option');
        defaultOption.value = '';
        defaultOption.textContent = 'YouTube default';
        select.appendChild(defaultOption);

        const normalized = Array.isArray(regions) ? regions : [];
        normalized.forEach(region => {
            const option = document.createElement('option');
            option.value = region.Code;
            option.textContent = region.Name + ' (' + region.Code + ')';
            select.appendChild(option);
        });

        const selectedIsSupported = normalized.some(region => region.Code === selected);
        if (selected && !selectedIsSupported) {
            const savedOption = document.createElement('option');
            savedOption.value = selected;
            savedOption.textContent = 'Saved value (' + selected + ')';
            select.appendChild(savedOption);
        }
        select.value = selected;
    }

    function fetchTrendingRegions(apiClient) {
        if (!apiClient || typeof apiClient.ajax !== 'function') {
            return Promise.resolve({ LookupSucceeded: false, Regions: [] });
        }

        return apiClient.ajax({
            type: 'GET',
            url: apiClient.getUrl('YouTubePlugin/Regions'),
            dataType: 'json'
        }).then(payload => {
            if (typeof payload === 'string') {
                try { payload = JSON.parse(payload); }
                catch (e) { return { LookupSucceeded: false, Regions: [] }; }
            }

            const source = (payload && (payload.Regions || payload.regions)) || [];
            if (!Array.isArray(source)) {
                return { LookupSucceeded: false, Regions: [] };
            }
            const seen = new Set();
            const regions = source.map(region => ({
                Code: String((region && (region.Code || region.code)) || '').trim().toUpperCase(),
                Name: String((region && (region.Name || region.name)) || '').trim()
            })).filter(region => {
                if (!/^[A-Z]{2}$/.test(region.Code) || !region.Name || seen.has(region.Code)) {
                    return false;
                }
                seen.add(region.Code);
                return true;
            }).sort((a, b) => a.Name.localeCompare(b.Name));
            return {
                LookupSucceeded: !!(payload && (payload.LookupSucceeded || payload.lookupSucceeded))
                    && regions.length > 0,
                Regions: regions
            };
        }).catch(error => {
            return { LookupSucceeded: false, Regions: [] };
        });
    }

    // Compares two version strings ("2.0.9.8") numerically. Returns >0 if
    // a > b, <0 if a < b, 0 if equal. Tolerates a leading "v" and missing
    // tail components.
    function compareVersions(a, b) {
        const norm = v => String(v || '').replace(/^v/i, '').split('.').map(n => parseInt(n, 10) || 0);
        const av = norm(a);
        const bv = norm(b);
        const len = Math.max(av.length, bv.length);
        for (let i = 0; i < len; i++) {
            const d = (av[i] || 0) - (bv[i] || 0);
            if (d !== 0) return d;
        }
        return 0;
    }

    // Cache the latest-release lookup briefly in sessionStorage so we don't
    // hammer GitHub on every page open, but still pick up new releases fast.
    function fetchLatestGithubVersion() {
        const cacheKey = 'ytPluginLatestRelease';
        // Only cache positive results — never cache "no release found"
        // (otherwise a single hiccup hides updates for the whole session).
        try {
            const cached = JSON.parse(sessionStorage.getItem(cacheKey) || 'null');
            if (cached && cached.v && (Date.now() - cached.t) < 60 * 1000) {
                return Promise.resolve(cached.v);
            }
        } catch (e) { /* ignore */ }

        const repo = 'eliasbruno124-dev/Emby-Youtube-Plugin';
        const headers = { 'Accept': 'application/vnd.github+json' };
        const opts = { headers, cache: 'no-store' };
        const bust = '?_=' + Date.now();

        // /releases/latest only returns releases marked as "latest". Fall back
        // to /releases?per_page=1 if the tag was published without that flag
        // (or if the user is using a draft / pre-release).
        return fetch('https://api.github.com/repos/' + repo + '/releases/latest' + bust, opts)
            .then(r => {
                if (!r.ok) {
                    console.log('[YT] /releases/latest returned', r.status);
                    return null;
                }
                return r.json();
            })
            .then(json => json && (json.tag_name || json.name))
            .catch(err => { console.log('[YT] /releases/latest failed', err); return null; })
            .then(tag => {
                if (tag) return tag;
                return fetch('https://api.github.com/repos/' + repo + '/releases' + bust + '&per_page=5', opts)
                    .then(r => r.ok ? r.json() : null)
                    .then(arr => {
                        if (!Array.isArray(arr) || arr.length === 0) return null;
                        // Prefer non-draft, anything else if all are drafts.
                        const pick = arr.find(x => x && !x.draft) || arr[0];
                        return pick.tag_name || pick.name || null;
                    })
                    .catch(err => { console.log('[YT] /releases fallback failed', err); return null; });
            })
            .then(tag => {
                if (!tag) {
                    console.log('[YT] No GitHub release found for update check');
                    return null;
                }
                console.log('[YT] Latest GitHub tag:', tag);
                try { sessionStorage.setItem(cacheKey, JSON.stringify({ v: tag, t: Date.now() })); } catch (e) { }
                return tag;
            });
    }

    function renderPluginCredits(view, apiClient) {
        const versionEl = view.querySelector('#ytPluginVersion');
        const badgeEl = view.querySelector('#ytUpdateBadge');
        if (!versionEl) return;

        const showUpdateBadge = (latest) => {
            if (!badgeEl) return;
            badgeEl.textContent = 'Update available: ' + String(latest).replace(/^v/i, '').split('-')[0];
            badgeEl.style.cssText = 'display:inline-block;padding:2px 10px;border-radius:999px;background:#d12c2c;color:#fff;font-weight:700;font-size:0.8em;letter-spacing:0.02em;';
        };

        const finish = (currentVersion) => {
            versionEl.textContent = (currentVersion || 'unknown').split('-')[0];
            console.log('[YT] Installed plugin version =', currentVersion);
            fetchLatestGithubVersion().then(latest => {
                if (!latest) return;
                if (!currentVersion) {
                    console.log('[YT] Installed version unavailable; update comparison skipped. Latest published tag:', latest);
                    return;
                }
                const cmp = compareVersions(latest, currentVersion);
                console.log('[YT] Version check installed=' + currentVersion + ' latest=' + latest + ' cmp=' + cmp);
                if (cmp > 0) showUpdateBadge(latest);
            });
        };

        const findPlugin = (plugins) => {
            if (!Array.isArray(plugins)) return null;
            // Match by Id first (case-insensitive). Some Emby builds drop
            // dashes from the GUID, so compare normalized too.
            const wantA = pluginId.toLowerCase();
            const wantB = wantA.replace(/-/g, '');
            const byId = plugins.find(p => {
                const id = ((p && p.Id) || '').toLowerCase();
                return id === wantA || id.replace(/-/g, '') === wantB;
            });
            if (byId) return byId;
            // Fall back to matching by name.
            return plugins.find(p =>
                p && typeof p.Name === 'string'
                && p.Name.toLowerCase().indexOf('youtube') >= 0);
        };

        if (apiClient && typeof apiClient.getInstalledPlugins === 'function') {
            apiClient.getInstalledPlugins().then(plugins => {
                const me = findPlugin(plugins);
                finish(me ? me.Version : null);
            }, err => { console.log('[YT] getInstalledPlugins failed', err); finish(null); });
        } else {
            finish(null);
        }
    }

    function parseEntry(raw) {
        let value = raw;
        const badLink = 'Use a YouTube channel or playlist link.';
        if (/^(?:[\w+.-]+:|\/\/|www\.|(?:[\w-]+\.)+(?:youtube\.com|youtu\.be|[\w-]+\/)|(?:youtube\.com|youtu\.be)(?:\/|$))/i.test(value)) {
            try {
                const url = new URL(value.includes('://') ? value : 'https://' + value.replace(/^\/+/, ''));
                if (!/^https?:$/.test(url.protocol) || url.username || url.password || url.port ||
                    !/^(?:(?:www|m|music)\.)?youtube\.com$|^youtu\.be$/.test(url.hostname)) return { error: badLink };
                const path = decodeURIComponent(url.pathname).replace(/\/+$/, '');
                if (url.searchParams.has('list')) {
                    value = url.searchParams.get('list');
                    if (!/^(PL|UU|OL|WL)/.test(value)) return { error: 'Unsupported playlist ID.' };
                } else if (url.hostname !== 'youtu.be' && /^\/@[^/]+$/.test(path)) value = path.slice(1);
                else if (url.hostname !== 'youtu.be' && path.startsWith('/channel/UC')) value = path.slice(9);
                else return { error: badLink };
            } catch (_) { return { error: badLink }; }
        }
        if (value.startsWith('WL')) return { error: 'Private Watch Later playlists cannot be shared.' };
        if (value.startsWith('@')) return /^@[\p{L}\p{M}\p{N}_.·-]+$/u.test(value)
            ? { value, type: 'Channel' } : { error: 'Invalid channel handle.' };
        if (value.startsWith('UC')) return /^UC[\w-]{22}$/.test(value)
            ? { value, type: 'Channel' } : { error: 'Invalid channel ID. Use UC followed by 22 characters.' };
        if (/^(PL|OL|UU)/.test(value)) return /^(PL|OL|UU)[\w-]+$/.test(value)
            ? { value, type: 'Playlist' } : { error: 'Invalid playlist ID.' };
        return { value, type: 'Search' };
    }

    function action(parent, label, callback) {
        const button = document.createElement('button');
        button.type = 'button';
        button.textContent = label;
        button.addEventListener('click', callback);
        parent.appendChild(button);
        return button;
    }

    return class extends BaseView {
        constructor(view, params) {
            super(view, params);
            this.el = id => field(view, id);
            this.form = view.querySelector('.youtubeConfigurationForm');
            this.entry = this.el('txtSavedItemEntry');
            this.key = this.el('txtApiKey');
            this.pending = {};
            this.generation = 0;
            this.statusRequest = 0;
            this.quotaRequest = 0;
            this.regionsRequest = 0;
            this.bind();
        }

        bind() {
            const el = this.el;
            el('guideToggle').onclick = () => {
                const show = el('setupGuidePage').hidden;
                el('settingsPage').hidden = show;
                el('setupGuidePage').hidden = !show;
                if (show) setGuideImages(this.view);
                el('guideToggle').textContent = show ? 'Back to settings' : 'Setup Guide';
                el('guideToggle').scrollIntoView({ block: 'center' });
            };
            this.form.onsubmit = event => event.preventDefault();
            el('reloadSettings').onclick = () => this.load();
            el('quotaSummary').onclick = () => {
                el('usage').open = true;
                el('usage').querySelector('summary').focus();
                el('usage').scrollIntoView({ block: 'center' });
            };
            el('changeKey').onclick = () => {
                this.showKeyEditor(true);
                this.key.focus();
            };
            el('cancelKey').onclick = () => this.showKeyEditor(!this.hasKey);
            el('saveKey').onclick = () => this.saveKey();
            this.key.onkeydown = e => { if (e.key === 'Enter') { e.preventDefault(); this.saveKey(); } };
            this.entry.oninput = () => {
                el('entryOptions').hidden = !splitEntries(this.entry.value).some(s => parseEntry(s).type === 'Playlist');
                if (el('entryOptions').hidden) el('autoPlaylist').checked = false;
                this.entry.rows = Math.min(5, this.entry.value.split('\n').length);
            };
            this.entry.onkeydown = e => {
                if (e.key === 'Enter' && !e.shiftKey && !e.isComposing) { e.preventDefault(); this.add(); }
            };
            el('btnAddSavedItem').onclick = () => this.add();
            this.view.querySelector('.ytPersonalServerReload').onclick = () => this.checkServer();
            el('retrySave').onclick = () => this.flush();
            el('quotaPolicy').ontoggle = event => { if (event.target.open) this.loadQuota(); };
            el('reloadQuota').onclick = () => this.loadQuota();
            el('quotaControls').oninput = () => {
                // A delayed usage response must not overwrite an edit in progress.
                this.quotaRequest++;
                el('quotaMessage').textContent = '';
            };
            el('quotaControls').onchange = event => {
                if (!this.loaded || !this.quotaSettings) return;
                const input = event.target;
                if (!input.reportValidity()) return;
                const settings = this.quotaSettings;
                if (input.dataset.user) {
                    const id = input.dataset.user;
                    settings.Weights = settings.Weights.filter(w => w.UserId !== id);
                    if (input.valueAsNumber !== 1) settings.Weights.push({ UserId: id, Weight: input.valueAsNumber });
                } else {
                    settings.Weighted = el('quotaMode').value === 'weighted';
                    settings.ManualReserve = el('quotaReserve').value === 'manual';
                    if (settings.ManualReserve) {
                        settings.ReserveUnits = el('reserveUnits').valueAsNumber;
                        settings.ReserveSearches = el('reserveSearches').valueAsNumber;
                    }
                    this.quotaVisibility();
                }
                this.quotaRequest++;
                this.queue({ Quota: { ...settings } }, el('quotaPolicy'));
            };
            this.form.querySelectorAll('[data-setting]').forEach(control => {
                const number = control.type === 'number';
                control.addEventListener(number ? 'input' : 'change', () => {
                    if (!this.loaded) return;
                    const name = control.dataset.setting;
                    const patch = { [name]: number ? control.valueAsNumber :
                        control.type === 'checkbox' ? control.checked : control.value };
                    if (name === 'ShowShorts') patch.HideShorts = false;
                    this.visibleSettings();
                    this.queue(patch, control.closest('section, details'));
                });
            });
        }

        onResume(options) { super.onResume(options); this.load(); }
        onPause(options) {
            clearTimeout(this.timer);
            // A second edit may still be debouncing behind an in-flight save.
            // Keep its patch on the same client and wait for it before reloading.
            if (this.saving && Object.keys(this.pending).length && this.form.checkValidity()) {
                const patch = this.pending;
                this.pending = {};
                this.draining = this.saving.then(() => this.post(patch)).catch(() => {});
            } else this.flush();
            this.loaded = false;
            this.generation++;
            this.statusRequest++;
            this.regionsRequest++;
            this.view.querySelector('.ytPersonalServerStatus').textContent = '';
            this.el('personalSummary').textContent = '';
            this.el('diagnostics').textContent = '';
            this.el('quotaRows').replaceChildren();
            this.el('quotaControls').hidden = true;
            this.quotaSettings = null;
            this.key.value = '';
            super.onPause(options);
        }

        async load() {
            const api = client(), generation = ++this.generation, el = this.el;
            this.loaded = false;
            setConfigurationControlsDisabled(this.view, true);
            el('loadError').hidden = true;
            try {
                await Promise.allSettled([this.draining, this.saving, this.keySave]);
                if (generation !== this.generation || api !== client()) return;
                const config = await api.getPluginConfiguration(pluginId);
                if (generation !== this.generation || api !== client()) return;
                this.api = api;
                this.owner = api.getCurrentUserId();
                this.hasKey = !!(config.ApiKey || '').trim();
                this.restart = false;
                this.savedPersonal = !!config.PersonalYouTubeAlphaEnabled;
                this.regionsLoaded = false;
                this.saved = splitEntries(config.SavedItems);
                this.auto = splitEntries(config.WatchLaterPlaylist);
                this.pollInterval = config.WatchLaterPollMinutes || 3;
                this.pending = {};
                el('youtubeConfigurationStatus').hidden = true;
                this.entry.value = '';
                this.entry.oninput();
                el('entryError').hidden = true;
                populateTrendingRegions(this.view, null, config.TrendingRegion);
                this.form.querySelectorAll('[data-setting]').forEach(control => {
                    const name = control.dataset.setting;
                    if (control.type === 'checkbox') {
                        control.checked = name === 'ShowShorts' && config.HideShorts ? false :
                            config[name] ?? ['ShowShorts','ShowTrending','ShowCategories','ShowLikeCount'].includes(name);
                    } else if (control.type === 'number') control.value = config[name] ?? (name === 'WatchLaterPollMinutes' ? 3 : 50);
                    else if (name !== 'TrendingRegion') {
                        const v = name === 'TrendingCategory' && config[name] === '0' ? '' : config[name] || control.options[0].value;
                        if (![...control.options].some(option => option.value === v)) control.add(new Option(v, v));
                        control.value = v;
                    }
                });
                renderQuota(this.view, config);
                this.showKeyEditor(!this.hasKey);
                renderPluginCredits(this.view, api);
                const homeHelp = version => {
                    if (generation !== this.generation) return;
                    const supported = !version || compareVersions(version, '4.10') >= 0;
                    el('latestYouTubeOption').hidden = !supported;
                    el('homeRowsDescription').textContent = supported
                        ? 'Latest YouTube combines new videos from saved channels in one row. Show channels adds a folder and a row for each channel. Home rows require Emby 4.10 or later.'
                        : 'Show channel folders on Home.';
                };
                if (api.getSystemInfo) api.getSystemInfo().then(info => homeHelp(info.Version), () => homeHelp(''));
                else homeHelp('');
                setConfigurationControlsDisabled(this.view, false);
                // The quota editor loads lazily. Its empty fields must never
                // prevent unrelated settings from saving before it opens.
                el('reserveUnits').disabled = el('reserveSearches').disabled = true;
                this.loaded = true;
                if (el('quotaPolicy').open) this.loadQuota();
                this.titles = new Map();
                this.renderRows();
                if (this.saved.length || this.auto.length) {
                    api.ajax({ type: 'GET', url: api.getUrl('YouTubePlugin/SharedTitles'), dataType: 'json' }).then(data => {
                        if (generation !== this.generation || client() !== api) return;
                        this.titles = new Map(Object.entries(data.Titles || {}));
                        this.el('savedItemsList').querySelectorAll('[data-item]').forEach(node => {
                            node.textContent = this.titles.get(node.dataset.item) || node.dataset.item;
                        });
                    }).catch(() => {}); // The original ID remains usable.
                }
                this.checkServer();
            } catch (_) {
                if (generation === this.generation) el('loadError').hidden = false;
            }
        }

        showKeyEditor(open) {
            const el = this.el;
            this.key.value = '';
            el('keyMessage').textContent = '';
            el('quotaSummary').hidden = el('usageMeters').hidden = !this.hasKey;
            el('changeKey').hidden = open;
            (this.hasKey ? el('keyControls') : el('keySetup')).appendChild(el('keyEditor'));
            el('keyEditor').hidden = !open;
        }

        async saveKey() {
            const el = this.el, generation = this.generation;
            if (!this.loaded || this.key.disabled) return;
            const value = this.key.value.trim();
            if (!value || /\s/.test(value)) {
                el('keyMessage').textContent = 'Enter a key without spaces.';
                this.key.focus();
                return;
            }
            this.key.disabled = el('saveKey').disabled = el('cancelKey').disabled = true;
            el('keyMessage').textContent = 'Saving…';
            try {
                this.keySave = this.post({ ApiKey: value });
                await this.keySave;
                if (generation !== this.generation) return;
                this.hasKey = true;
                this.showKeyEditor(false);
                this.regionsLoaded = false;
                this.visibleSettings();
                el('quotaSummary').focus();
            } catch (_) {
                if (generation === this.generation) el('keyMessage').textContent = 'Could not save. Try Save key again.';
            } finally {
                if (generation === this.generation) this.key.disabled = el('saveKey').disabled = el('cancelKey').disabled = false;
            }
        }

        visibleSettings() {
            const el = this.el, trending = el('chkShowTrending').checked;
            el('categoryRow').hidden = !trending;
            el('regionRow').hidden = !trending && !el('chkShowCategories').checked;
            el('sortHelp').hidden = el('selectChannelSortBy').value === 'date';
            el('pollRow').hidden = !this.auto.length;
            if (!this.auto.length && !el('numWatchLaterPollMinutes').validity.valid) {
                delete this.pending.WatchLaterPollMinutes;
                el('numWatchLaterPollMinutes').value = this.pollInterval;
            }
            if (!el('regionRow').hidden && this.hasKey && !this.regionsLoaded) {
                this.regionsLoaded = true;
                const revision = ++this.regionsRequest;
                fetchTrendingRegions(this.api).then(result => {
                    if (revision === this.regionsRequest) populateTrendingRegions(this.view, result, el('selectTrendingRegion').value);
                });
            }
        }

        quotaVisibility() {
            const el = this.el, settings = this.quotaSettings;
            el('manualQuota').hidden = !settings.ManualReserve;
            el('autoQuota').hidden = settings.ManualReserve;
            el('reserveUnits').disabled = el('reserveSearches').disabled = !settings.ManualReserve;
            el('weightHelp').hidden = !settings.Weighted;
            el('weightHeader').textContent = settings.Weighted ? 'Weight' : '';
            el('quotaRows').querySelectorAll('input').forEach(input => {
                input.hidden = input.disabled = !settings.Weighted;
            });
        }

        async loadQuota() {
            if (!this.loaded || this.pending.Quota) return;
            const el = this.el, request = ++this.quotaRequest, api = this.api, generation = this.generation;
            const current = () => request === this.quotaRequest && generation === this.generation &&
                client() === api && this.owner === api.getCurrentUserId();
            el('quotaMessage').textContent = 'Loading…';
            try {
                const data = await api.ajax({ type: 'GET', url: api.getUrl('YouTubePlugin/Quota'), dataType: 'json' });
                if (!current()) return;
                if (el('quotaControls').contains(document.activeElement) && document.activeElement.type === 'number') {
                    el('quotaMessage').textContent = '';
                    return;
                }
                const settings = this.quotaSettings = data.Settings;
                // Emby also serializes GUIDs as 32 digits. SaveConfiguration expects dashed GUIDs.
                const guid = id => id.toLowerCase().replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5');
                settings.Weights = (settings.Weights || []).map(w => ({ UserId: guid(w.UserId), Weight: w.Weight }));
                el('quotaMode').value = settings.Weighted ? 'weighted' : 'equal';
                el('quotaReserve').value = settings.ManualReserve ? 'manual' : 'auto';
                el('reserveUnits').value = settings.ReserveUnits;
                el('reserveSearches').value = settings.ReserveSearches;
                el('autoQuota').textContent = 'Highest daily server usage in the last 7 days plus 20%, calculated separately for units and searches. ' +
                    'Until usage is known, 20% is reserved for each required quota. Days recorded: ' + data.Days + '.';
                const rows = el('quotaRows');
                rows.replaceChildren();
                const pair = (used, total) => formatNumber(used) + ' / ' + formatNumber(total);
                const row = (name, units, searches) => {
                    const div = document.createElement('div');
                    div.className = 'ytShares';
                    for (const text of [name, units, searches]) {
                        const cell = document.createElement('span');
                        cell.textContent = text;
                        div.appendChild(cell);
                    }
                    rows.appendChild(div);
                    return div;
                };
                row('Server', pair(data.Server.Units, data.Reserve.Units), pair(data.Server.Searches, data.Reserve.Searches));
                if (data.Unattributed.Units || data.Unattributed.Searches)
                    row('Before upgrade', data.Unattributed.Units, data.Unattributed.Searches);
                for (const member of data.Members || []) {
                    const q = member.Usage;
                    const note = member.OwnKey ? ' · Personal key' : q.Deferred ? ' · Next reset' : '';
                    const div = row(member.Name + note, pair(q.UsedUnits, q.UnitLimit), pair(q.UsedSearches, q.SearchLimit));
                    if (note) continue;
                    const input = document.createElement('input');
                    const weight = settings.Weights.find(w => w.UserId === guid(member.Id));
                    input.type = 'number';
                    input.min = '0';
                    input.max = '100';
                    input.required = true;
                    input.dataset.user = guid(member.Id);
                    input.value = weight ? weight.Weight : 1;
                    input.setAttribute('aria-label', 'Weight for ' + member.Name);
                    div.appendChild(input);
                }
                this.quotaVisibility();
                el('quotaControls').hidden = false;
                el('quotaMessage').textContent = '';
            } catch (_) {
                if (current()) el('quotaMessage').textContent = 'Could not load quota distribution.';
            }
        }

        async checkServer() {
            const id = ++this.statusRequest, api = this.api;
            this.serverStatus(null, 'Checking…');
            try {
                const status = await api.ajax({ type: 'GET', url: api.getUrl('YouTubePlugin/PersonalServerStatus'), dataType: 'json' });
                if (this.statusRequest !== id || client() !== api || this.owner !== api.getCurrentUserId()) return;
                this.savedPersonal = !!status.AlphaEnabled;
                this.serverStatus(status);
            } catch (_) {
                if (this.statusRequest === id) this.serverStatus(null, 'Status unavailable');
            }
        }

        serverStatus(status, fallback) {
            const saved = this.savedPersonal ? 'On' : 'Off', el = this.el;
            const running = status ? (status.WorkerRunning && status.RemotePlayback ? 'On' : 'Off') : fallback;
            const restart = status ? saved !== running : this.restart;
            this.restart = restart;
            const summary = [restart ? 'Restart Emby to apply changes' : '', fallback || (!restart ? saved : '')].filter(Boolean).join(' · ');
            el('personalSummary').textContent = summary;
            el('personalSummary').classList.toggle('ytWarning', !!restart || fallback === 'Status unavailable');
            this.view.querySelector('.ytPersonalServerStatus').textContent = (restart ? 'Restart Emby to apply changes. ' : '') +
                'Saved setting: ' + saved + ' · Running server: ' + running;
            const controls = status && status.DispatchVerified && ['Creation', 'References', 'Lists'].every(name => status[name] && status[name].Installed);
            el('diagnostics').textContent = !status ? fallback : 'Worker: ' + (status.WorkerRunning ? 'running' : 'stopped') +
                '. Required controls: ' + (controls ? 'installed' : 'unavailable') +
                '. Direct YouTube playback: ' + (status.RemotePlayback ? 'enabled' : 'inactive') + '.';
        }

        add() {
            const rejected = [], errors = new Set();
            const existing = new Set(this.saved.concat(this.auto));
            let changed = false;
            for (const raw of splitEntries(this.entry.value)) {
                const item = parseEntry(raw);
                if (item.error) { rejected.push(raw); errors.add(item.error); continue; }
                if (existing.has(item.value)) continue;
                existing.add(item.value);
                (item.type === 'Playlist' && this.el('autoPlaylist').checked ? this.auto : this.saved).push(item.value);
                changed = true;
            }
            this.entry.value = rejected.join('\n');
            this.entry.oninput();
            this.el('entryError').textContent = [...errors].join(' ');
            this.el('entryError').hidden = !errors.size;
            if (errors.size) this.entry.focus();
            if (changed) this.commitLists();
        }

        commitLists() {
            this.renderRows();
            this.queue({ SavedItems: this.saved.join(', '), WatchLaterPlaylist: this.auto.join(', ') }, this.el('contentSettings'));
        }

        replace(old, item, automatic) {
            const destination = automatic ? this.auto : this.saved;
            const index = destination.indexOf(old);
            this.saved = this.saved.filter(value => value !== old);
            this.auto = this.auto.filter(value => value !== old);
            const target = automatic ? this.auto : this.saved;
            if (item) target.splice(index < 0 ? target.length : index, 0, item);
            this.commitLists();
            this.entry.focus();
        }

        renderRows() {
            const list = this.el('savedItemsList');
            list.replaceChildren();
            const items = new Set(this.saved.concat(this.auto));
            for (const value of items) {
                const type = parseEntry(value).type || 'Unsupported';
                const automatic = this.auto.includes(value);
                const row = document.createElement('div');
                row.className = 'ytRow';
                const header = document.createElement('div');
                header.className = 'ytLine';
                const title = document.createElement('strong'), label = document.createElement('small');
                title.dataset.item = value;
                title.textContent = this.titles.get(value) || value;
                label.textContent = (automatic ? 'Auto-refresh · ' : '') + type;
                header.append(title, label);
                const menu = document.createElement('div');
                menu.className = 'ytActions';
                menu.hidden = true;
                const toggle = action(header, '•••', () => {
                    menu.hidden = !menu.hidden;
                    toggle.setAttribute('aria-expanded', String(!menu.hidden));
                });
                toggle.setAttribute('aria-label', 'Options for ' + value);
                toggle.setAttribute('aria-expanded', 'false');
                action(menu, 'Edit', () => {
                    const input = document.createElement('input');
                    input.value = value;
                    input.setAttribute('autocomplete', 'off');
                    input.setAttribute('aria-label', 'Edit ' + value);
                    menu.replaceChildren(input);
                    const apply = () => {
                        const raw = input.value.trim(), item = parseEntry(raw);
                        input.setCustomValidity(item.error || (!raw || /[,;\r\n]/.test(raw) ? 'Enter one item.' :
                            item.value !== value && items.has(item.value) ? 'Already added.' : ''));
                        if (!input.reportValidity()) return;
                        if (value !== item.value) this.replace(value, item.value, automatic && item.type === 'Playlist');
                        else this.renderRows();
                    };
                    action(menu, 'Apply', apply);
                    action(menu, 'Cancel', () => this.renderRows());
                    input.onkeydown = e => { if (e.key === 'Enter') { e.preventDefault(); apply(); } };
                    input.focus();
                });
                if (type === 'Playlist') {
                    const refresh = action(menu, 'Automatically check for new videos', () => this.replace(value, value, !automatic));
                    refresh.setAttribute('aria-pressed', String(automatic));
                    if (automatic) refresh.textContent = '✓ ' + refresh.textContent;
                }
                action(menu, 'Remove', () => this.replace(value, null, false));
                row.onkeydown = e => { if (e.key === 'Escape' && !menu.hidden) { toggle.click(); toggle.focus(); } };
                row.append(header, menu);
                list.appendChild(row);
            }
            this.visibleSettings();
        }

        queue(patch, location) {
            Object.assign(this.pending, patch);
            location.appendChild(this.el('youtubeConfigurationStatus'));
            this.feedback('Saving…');
            clearTimeout(this.timer);
            this.timer = setTimeout(() => this.flush(), 320);
        }

        feedback(text, retry) {
            this.el('youtubeConfigurationStatus').hidden = false;
            this.el('saveStatus').textContent = text;
            this.el('retrySave').hidden = !retry;
        }

        async post(patch) {
            const api = this.api;
            if (client() !== api || this.owner !== api.getCurrentUserId()) throw new Error();
            const result = await api.ajax({ type: 'POST', url: api.getUrl('YouTubePlugin/SaveConfiguration'),
                data: JSON.stringify(patch), contentType: 'application/json', dataType: 'json' });
            if (!result || !result.Saved) throw new Error();
        }

        async flush() {
            if (!this.loaded || this.saving || !Object.keys(this.pending).length) return;
            const invalid = [...this.form.querySelectorAll('input[type=number]')].find(input => !input.disabled && !input.validity.valid);
            if (invalid) {
                if (this.el('quotaPolicy').contains(invalid)) {
                    this.el('personal').open = this.el('quotaPolicy').open = true;
                } else this.el('advanced').open = true;
                if (invalid.id === 'numWatchLaterPollMinutes') this.el('pollRow').hidden = false;
                invalid.reportValidity();
                this.feedback('Enter a whole number within the range.');
                return;
            }
            const patch = this.pending, generation = this.generation;
            this.pending = {};
            this.feedback('Saving…');
            this.saving = this.post(patch);
            try {
                await this.saving;
                if (generation !== this.generation) return;
                if (patch.WatchLaterPollMinutes) this.pollInterval = patch.WatchLaterPollMinutes;
                if ('PersonalYouTubeAlphaEnabled' in patch) {
                    this.savedPersonal = patch.PersonalYouTubeAlphaEnabled;
                    this.restart = true;
                    this.checkServer();
                }
                if (!Object.keys(this.pending).length) this.feedback('Saved');
                if (this.el('quotaPolicy').open) this.loadQuota();
            } catch (_) {
                if (generation !== this.generation) return;
                this.pending = Object.assign(patch, this.pending);
                clearTimeout(this.timer);
                this.feedback('Could not save ·', true);
                return;
            } finally { this.saving = null; }
            this.flush();
        }
    };
});
