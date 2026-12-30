// Loaded inside Emby Web's item module. Only augment items confirmed by
// the server. Keep private metadata off the playback and session objects.
const ytDetailPages = new WeakMap();

function ytVideoId(item) {
    return item.ProviderIds && item.ProviderIds.YouTube ||
        ((item.Path || '').match(/^https:\/\/www\.youtube\.com\/watch\?v=([\w-]{11})(?:&|$)/) || [])[1];
}

async function ytMoreFromChannel(client, item, options, signal) {
    const details = ytDetailPages.get(item);
    if (!details) return client.getSpecialFeatures(client.getCurrentUserId(), item.Id, options, signal);
    if (!details.Parent) return [];
    try {
        const page = await client.getItems(client.getCurrentUserId(), {
            ParentId: details.Parent, IsFolder: false, SortBy: 'PremiereDate', SortOrder: 'Descending',
            Limit: 20, Fields: options.Fields + ',ProviderIds,PremiereDate', ImageTypeLimit: 1
        }, signal);
        const seen = new Set([details.Video]);
        return page.Items.filter(other => {
            const id = ytVideoId(other) || other.Id;
            if (other.Id === item.Id || other.IsFolder || other.MediaType !== 'Video' || seen.has(id)) return false;
            seen.add(id);
            return true;
        }).slice(0, 16);
    } catch (_) {
        return [];
    }
}

function ytLanguage() {
    const locale = _globalize.default.getCurrentLocale() || navigator.language;
    return /^(nb|nn|no)(-|$)/i.test(locale) ? 'nb-NO' : 'en-US';
}

function ytCategory(id, norwegian) {
    const categories = {
        1: ['Film & Animation', 'Film og animasjon'], 2: ['Autos & Vehicles', 'Bil og kjøretøy'],
        10: ['Music', 'Musikk'], 15: ['Pets & Animals', 'Kjæledyr og dyr'], 17: ['Sports', 'Sport'],
        19: ['Travel & Events', 'Reiser og arrangementer'], 20: ['Gaming', 'Spill'],
        22: ['People & Blogs', 'Folk og blogger'], 23: ['Comedy', 'Komedie'],
        24: ['Entertainment', 'Underholdning'], 25: ['News & Politics', 'Nyheter og politikk'],
        26: ['Howto & Style', 'Veiledning og stil'], 27: ['Education', 'Utdanning'],
        28: ['Science & Technology', 'Vitenskap og teknologi'], 29: ['Nonprofits & Activism', 'Ideelle organisasjoner og aktivisme']
    };
    return Object.prototype.hasOwnProperty.call(categories, id) ? categories[id][norwegian ? 1 : 0] : null;
}

function ytPresentation(item, details, locale) {
    const display = Object.assign({}, item);
    const no = locale === 'nb-NO';
    // Only move the plugin's generated line. Never treat an arbitrary
    // description or channel name as markup in Emby's tagline renderer.
    const text = item.Overview || '';
    const prefix = text.split(/\r?\n/, 1)[0];
    const pattern = /^[\d,]+ (?:views|likes|comments)(?: \| [\d,]+ (?:views|likes|comments))*$/;
    if (pattern.test(prefix) && (prefix === details.Stats || details.Stats == null || pattern.test(details.Stats)))
        display.Overview = text.slice(prefix.length).trimStart();
    const stats = details.Stats == null ? prefix : details.Stats;
    if (pattern.test(stats)) {
        const labels = {views: 'visninger', likes: 'liker', comments: 'kommentarer'};
        display.Taglines = [stats.split(' | ').map(part => {
            const [number, label] = part.split(' ');
            return Number(number.replace(/,/g, '')).toLocaleString(locale) + ' ' + (no ? labels[label] : label);
        }).join('  ·  ')];
    }
    details.Author = details.Author || item.SeriesName || (item.Studios && item.Studios[0] && item.Studios[0].Name);
    // Reserve the main heading for the actual video title.
    display.SeriesName = null;
    if (item.Studios && item.Studios.length === 1 && item.Studios[0].Name === details.Author)
        display.Studios = [];
    display.ExternalUrls = [{Name: 'YouTube', Url: 'https://www.youtube.com/watch?v=' + details.Video}];
    if (/^UC[\w-]{22}$/.test(details.Channel))
        display.ExternalUrls.push({Name: no ? 'YouTube-kanal' : 'YouTube channel',
            Url: 'https://www.youtube.com/channel/' + details.Channel});
    return display;
}

function ytRenderDetails(instance, client, item, details, locale) {
    const view = instance.view;
    const no = locale === 'nb-NO';
    const find = selector => view.querySelector(selector);
    const element = (name, classes, text) => {
        const node = document.createElement(name);
        node.className = classes;
        if (text) node.textContent = text;
        return node;
    };
    view.querySelectorAll('[data-yt-detail]').forEach(node => node.remove());
    const name = find('.detailNameContainer');
    const channel = details.Author;
    if (name && channel) {
        const header = element('div', 'verticalFieldItem flex align-items-center', channel);
        header.dataset.ytDetail = 'author';
        header.style.cssText = 'gap:.65em;font-weight:600;overflow-wrap:anywhere';
        const avatar = details.AvatarItem
            ? client.getImageUrl(details.AvatarItem, {type:'Primary',maxWidth:96,tag:details.AvatarItem})
            : details.Avatar;
        if (avatar) {
            const image = document.createElement('img');
            image.alt = '';
            image.style.cssText = 'width:2.3em;height:2.3em;border-radius:50%;object-fit:cover';
            image.referrerPolicy = 'no-referrer';
            image.onerror = () => image.remove();
            image.src = avatar;
            header.prepend(image);
        }
        name.prepend(header);
    }
    const heading = find('.extrasSection h2');
    if (heading) heading.textContent = channel ? _globalize.default.translate('MoreFromValue', channel)
        : (no ? 'Flere fra kanalen' : 'More from this channel');

    const published = new Date(item.PremiereDate || NaN);
    const date = Number.isNaN(published.getTime()) ? '' :
        published.toLocaleDateString(locale, {day:'numeric',month:'short',year:'numeric'});
    if (date && item.Type === 'Video') {
        const year = Array.from(view.querySelectorAll('.detail-mediaInfoPrimary .mediaInfoItem'))
            .find(node => node.textContent.trim() === String(item.ProductionYear || published.getFullYear()));
        if (year) year.textContent = date;
    }
    const about = find('.aboutSection');
    if (about) {
        const grid = element('div', 'sectionTitle sectionTitle-cards padded-left padded-left-page padded-right textItems');
        grid.dataset.ytDetail = 'about';
        grid.style.cssText = 'display:flex;flex-wrap:wrap;column-gap:3em;row-gap:1em;margin-bottom:1em;overflow-wrap:anywhere';
        const add = (label, value) => {
            if (!value) return;
            const field = element('div', '');
            field.append(element('strong','',label), element('div','secondaryText',value));
            grid.append(field);
        };
        add(no ? 'Kanal' : 'Channel', channel);
        if (Number.isFinite(details.Subscribers))
            add(no ? 'Abonnenter' : 'Subscribers', details.Subscribers.toLocaleString(locale));
        add(no ? 'Publisert' : 'Published', date);
        add(no ? 'Kategori' : 'Category', ytCategory(details.Category, no));
        let language = details.Language;
        if (language && Intl.DisplayNames) {
            try { language = new Intl.DisplayNames([locale], {type:'language'}).of(language); } catch (_) {}
        }
        add(no ? 'Originalspråk' : 'Original language', language);
        if (grid.childElementCount) {
            about.querySelector('h2').after(grid);
            about.classList.remove('hide');
        }
    }
    // Personal images are always served by the authenticated Emby image route.
    // The shared channel artwork is public CDN artwork, verified by the server.
    if (item.BackdropImageTags && item.BackdropImageTags.length && !details.LargeImage) return;
    const large = details.LargeImage;
    function load(url, ready, failed) {
        if (!url) return failed && failed();
        const image = new Image();
        image.referrerPolicy = 'no-referrer';
        image.onload = () => { if (instance.currentItem === item) ready(image); };
        image.onerror = () => { if (instance.currentItem === item && failed) failed(); };
        image.src = url;
    }
    if (large) load(large, image => {
        const mobile = find('.itemBackdrop');
        if (mobile && mobile.style.backgroundImage) mobile.style.backgroundImage = 'url(' + JSON.stringify(image.src) + ')';
        const thumb = find('.detailImageContainer-main .cardImageContainer');
        if (thumb) {
            const img = thumb.matches('img') ? thumb : thumb.querySelector('img');
            if (img) {
                img.removeAttribute('srcset');
                img.referrerPolicy = 'no-referrer';
                img.src = image.src;
            } else thumb.style.backgroundImage = 'url(' + JSON.stringify(image.src) + ')';
        }
    });
    if (item.BackdropImageTags && item.BackdropImageTags.length || instance.isOpenedAsDialog()) return;
    const background = image => {
        image.dataset.ytDetail = 'backdrop';
        image.alt = '';
        image.style.cssText = 'position:absolute;inset:0;object-fit:cover;width:100%;height:100%;opacity:.19;pointer-events:none;z-index:-1';
        view.style.isolation = 'isolate';
        view.prepend(image);
    };
    load(details.Banner, background, () => load(large, background, () =>
        load(client.getImageUrl(item.Id, {type:'Primary'}), background)));
}

async function ytFetchDetails(instance, client, responses, signal) {
    const original = responses[0].item;
    if (!original || original.MediaType !== 'Video' || !(original.ChannelId || original.ProviderIds && original.ProviderIds.channel_item_mediasources) ||
        !/^[\w-]{11}$/.test(ytVideoId(original) || ''))
        return onDataFetched.call(instance, responses, signal);
    let details, item, locale;
    try {
        details = await client.getJSON(client.getUrl('YouTubePlugin/Details/' + encodeURIComponent(original.Id)), signal);
        if (details && details.Video === ytVideoId(original)) {
            locale = ytLanguage();
            item = ytPresentation(original, details, locale);
            ytDetailPages.set(item, details);
            responses[0].item = item;
        }
    } catch (_) { /* Keep Emby's normal page available during refresh or upgrades. */ }
    if (signal && signal.aborted) return;
    const result = await onDataFetched.call(instance, responses, signal);
    if (item && instance.currentItem === item && !(signal && signal.aborted)) {
        try { ytRenderDetails(instance, client, item, details, locale); }
        catch (_) { /* Optional presentation must not prevent playback. */ }
    }
    return result;
}
