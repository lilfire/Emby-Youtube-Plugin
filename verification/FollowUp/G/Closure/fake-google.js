// Synthetic www.googleapis.com for the isolated container network only.
// Behaviour is chosen per API key through the plain-HTTP control port.
const https = require('https'), http = require('http'), fs = require('fs');
const modes = {}, log = []; let catalog = {};
const json = (res, status, value) => { res.writeHead(status, { 'Content-Type': 'application/json' }); res.end(JSON.stringify(value)); };
const plain = process.env.PLAIN_PORT; // The Windows test redirects inside the server process.
const answer = async (req, res) => {
  const url = new URL(req.url, 'https://www.googleapis.com'), q = url.searchParams, key = q.get('key'), mode = modes[key] || {};
  log.push({ at: Date.now(), key, resource: url.pathname.split('/').pop() });
  const reason = mode.error;
  if (reason) return json(res, mode.status || 403, { error: { message: 'synthetic-private-detail ' + key, errors: [{ reason }] } });
  if (mode.stall) { res.writeHead(200, { 'Content-Type': 'application/json' }); res.write('{"items":['); return; }
  if (mode.delay) await new Promise(r => setTimeout(r, mode.delay));
  if (url.pathname.endsWith('/channels')) { const id = q.get('id'); return json(res, 200, { items: [{ id, contentDetails: { relatedPlaylists: { uploads: 'UU' + id.slice(2) } } }] }); }
  const channelId = 'UC' + q.get('playlistId').slice(2), all = catalog[channelId] || [], from = +(q.get('pageToken') || 0);
  const items = all.slice(from, from + 50).map(id => ({ contentDetails: { videoId: id }, snippet: { channelId, title: 'Video ' + id, description: 'd' }, status: { privacyStatus: 'public' } }));
  json(res, 200, from + 50 < all.length ? { items, nextPageToken: String(from + 50) } : { items });
};
if (plain) http.createServer(answer).listen(+plain, '127.0.0.1');
else https.createServer({ key: fs.readFileSync('/c/server.key'), cert: fs.readFileSync('/c/server.crt') }, answer).listen(443);
http.createServer((req, res) => {
  let body = ''; req.on('data', c => body += c); req.on('end', () => {
    if (req.method === 'POST') { const v = JSON.parse(body); if (v.catalog) catalog = v.catalog; if (v.modes) Object.assign(modes, v.modes); if (v.clear) log.length = 0; }
    json(res, 200, { log });
  });
}).listen(+(process.env.CONTROL_PORT || 8081), ...(plain ? ['127.0.0.1'] : []));
