// Only mounted on the disposable Docker network. Never log text or key values.
const fs = require('fs');
const id = n => 'UC' + String(n).padStart(22, '0');
const snippet = n => ({
    title: n <= 2 ? 'Friluftsliv' : 'Kanal ' + n, description: 'Tur ' + n, customUrl: '@tur' + n,
    thumbnails: {default: {url: 'https://yt3.ggpht.com/test-' + n}}
});
require('https').createServer({key: fs.readFileSync('/c/server.key'), cert: fs.readFileSync('/c/server.crt')}, async (req, res) => {
    const url = new URL(req.url, 'https://www.googleapis.com');
    const path = url.pathname.split('/').pop(), p = url.searchParams, text = p.get('q');
    const reply = (data, status = 200) => {
        res.writeHead(status, {'Content-Type':'application/json'});
        res.end(JSON.stringify(data));
    };
    const fail = reason => reply({error:{message:'fixture private detail',errors:[{reason}]}},403);
    const key = p.get('key');
    console.log(path, key?.startsWith('server-test') ? 'shared' : 'personal');
    if (key === 'bad-test') return fail('keyInvalid');
    if (key === 'full-test') return fail('quotaExceeded');
    if (key === 'no-video-test' && path === 'playlistItems') return fail('accessNotConfigured');
    if (text === 'quota') return fail('quotaExceeded');
    if (text === 'timeout') return;
    if (text === 'slow') await new Promise(done => setTimeout(done, 1200));
    if (path === 'search' && p.get('type') === 'channel') {
        if (p.get('part') !== 'snippet' || p.get('maxResults') !== '5') return fail('badRequest');
        const numbers = text === 'empty' ? [] : p.get('pageToken') === 'next' ? [6] : [1,2,3,4,5];
        return reply({items:numbers.map(n => ({id:{channelId:id(n)},snippet:snippet(n)})),nextPageToken:numbers.length === 5 ? 'next' : undefined});
    }
    if (path === 'channels') {
        if (p.get('part') === 'id' && p.get('forHandle') === 'YouTube') return reply({items:[{id:id(9)}]});
        const ids = p.has('forHandle') ? [id(Number(p.get('forHandle').slice(4)))] : (p.get('id') || '').split(',');
        return reply({items:ids.filter(x => x && x !== id(99)).map(x => ({id:x,snippet:snippet(+x.slice(2)),contentDetails:{relatedPlaylists:{uploads:'UU'+x.slice(2)}}}))});
    }
    if (path === 'playlistItems') {
        const n = Number(p.get('playlistId').slice(2));
        return reply({items:n === 99 ? [] : [{contentDetails:{videoId:String(n).padStart(11,'0')},snippet:{title:'Tur',description:'Tur',channelId:id(n)},status:{privacyStatus:'public'}}]});
    }
    if (path === 'videos') {
        const n = Number(p.get('id'));
        return reply({items:[{id:p.get('id'),snippet:{title:'Turfilm '+n,channelTitle:snippet(n).title,channelId:id(n),description:'Tur',publishedAt:'2026-10-10T12:00:00Z',liveBroadcastContent:'none'},statistics:{viewCount:'13'},contentDetails:{duration:'PT5M'},status:{privacyStatus:'public',embeddable:true}}]});
    }
    if (path === 'i18nRegions') return reply({items:[{id:'NO',snippet:{gl:'NO',name:'Norway'}}]});
    reply({items:[]});
}).listen(443);
