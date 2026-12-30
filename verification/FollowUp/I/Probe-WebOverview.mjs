// Does Emby web sanitize Overview HTML? Uses an existing non-personal isolated
// fixture item, sets a synthetic Overview through the admin API and restores it.
import {writeFile} from 'node:fs/promises';
import {resolve} from 'node:path';
import {launch, sleep} from './cdp.mjs';
import * as l from './lib.mjs';
const adminName = process.env.EMBY_FIXTURE_ADMIN;
if (!adminName) throw Error('Set EMBY_FIXTURE_ADMIN to the isolated test administrator');
const adminUser = (await l.call('Users')).find(user => user.Name === adminName && user.Policy?.IsAdministrator);
if (!adminUser) throw Error('No matching administrator in the fixture');
const item = (await l.call(`Items?Recursive=true&IncludeItemTypes=Video&SearchTerm=Fixture Video 1&Fields=Overview`)).Items.find(value => value.Name === 'Fixture Video 1');
const full = await l.call(`Users/${adminUser.Id}/Items/${item.Id}`);
const original = full.Overview ?? null;
const probe = 'Plain & amp | Entity &amp; | <b>bold</b> | <img src="x" onerror="window.__followupI=1"> | <script>window.__followupS=1</script> | <a href="javascript:window.__followupL=1">link</a>';
const result = {ItemId: item.Id, OriginalOverviewPresent: original !== null, Probe: probe};
const browser = await launch(resolve(l.here, 'bin/edge-web-overview'));
try {
    await l.call(`Items/${item.Id}`, {method: 'POST', body: {...full, Overview: probe}});
    const page = await browser.newPage();
    await l.webLogin(page, adminName);
    await page.goto(`${l.web}#!/item?id=${item.Id}&serverId=${await l.serverId()}`);
    await page.waitFor(`!!${l.visible('.overview-text')}`, 20000, 'overview');
    await sleep(1500);
    result.Rendered = await page.eval(`const e = ${l.visible('.overview-text')}; return {text: e.innerText, html: e.innerHTML, images: e.querySelectorAll('img').length, bold: e.querySelectorAll('b').length, scripts: e.querySelectorAll('script').length, links: [...e.querySelectorAll('a')].map(a => a.getAttribute('href')), onerror: !!window.__followupI, script: !!window.__followupS};`);
} finally {
    await l.call(`Items/${item.Id}`, {method: 'POST', body: {...full, Overview: original}});
    result.Restored = ((await l.call(`Users/${adminUser.Id}/Items/${item.Id}`)).Overview ?? null) === original;
    await browser.close();
}
await writeFile(resolve(l.here, 'bin/web-overview.json'), JSON.stringify(result, null, 2) + '\n');
console.log(JSON.stringify(result, null, 2));
