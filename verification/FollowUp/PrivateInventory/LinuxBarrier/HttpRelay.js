// Isolated fixture relay. Telemetry never retains headers, tokens or bodies.
const http = require('http');
const target = process.argv[2];
let sequence = 0;
const recent = [];
http.createServer((request, response) => {
  if (request.url === '/__inventory_relay_status') {
    response.writeHead(200, { 'Content-Type': 'application/json' });
    response.end(JSON.stringify(recent));
    return;
  }
  const row = {
    Sequence: ++sequence,
    Route: request.url.split('?')[0].replace(/[0-9a-f]{32,36}/gi, 'subject'),
    Started: Date.now(),
  };
  recent.push(row);
  if (recent.length > 30) recent.shift();
  const pending = http.request({
    hostname: target, port: 8096, path: request.url,
    method: request.method, headers: request.headers,
  }, upstream => {
    row.UpstreamStatus = upstream.statusCode;
    row.HeadersReceived = Date.now();
    upstream.on('end', () => { row.UpstreamEnded = Date.now(); });
    response.writeHead(upstream.statusCode, upstream.headers);
    upstream.pipe(response);
  });
  pending.on('socket', socket => {
    socket.once('lookup', error => { row.LookupError = error?.code || ''; });
    socket.once('connect', () => { row.Connected = Date.now(); });
  });
  pending.on('error', error => {
    row.Error = error.code || error.name;
    if (!response.headersSent) response.writeHead(502);
    response.end();
  });
  response.on('finish', () => { row.Finished = Date.now(); });
  request.pipe(pending);
}).listen(8080, '0.0.0.0');
