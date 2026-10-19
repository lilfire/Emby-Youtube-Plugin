// Temporarily allow only the living-room TV (/32) to reach the isolated server.
import {writeFile, readFile, rm} from 'node:fs/promises';
import {existsSync} from 'node:fs';
import {resolve} from 'node:path';
import * as l from './lib.mjs';
const action = process.argv[2], snapshot = resolve(l.here, 'bin/tv-network-before.json');
const names = ['EnableRemoteAccess', 'LocalNetworkSubnets', 'LocalNetworkAddresses', 'RemoteIPFilter', 'IsRemoteIPFilterBlacklist'];
const info = await l.call('System/Info/Public', {token: null});
if (info.Id !== 'faa414b10408459bae6e69dcc5ddcd6e') throw Error('Unexpected server');
const configuration = await l.call('System/Configuration');
if (action === 'Enable') {
    if (existsSync(snapshot)) throw Error('Inspect saved network state first');
    await writeFile(snapshot, JSON.stringify(Object.fromEntries(names.map(name => [name, configuration[name]])), null, 2));
    Object.assign(configuration, {EnableRemoteAccess: false, LocalNetworkSubnets: ['127.0.0.0/8', '10.0.0.95/32'], LocalNetworkAddresses: ['10.0.10.17', '127.0.0.1'], RemoteIPFilter: ['127.0.0.1', '10.0.0.95'], IsRemoteIPFilterBlacklist: false});
} else Object.assign(configuration, JSON.parse(await readFile(snapshot, 'utf8')));
await l.call('System/Configuration', {method: 'POST', body: configuration});
const readback = await l.call('System/Configuration');
for (const name of names) if (JSON.stringify(readback[name]) !== JSON.stringify(configuration[name])) throw Error('Readback failed ' + name);
if (action !== 'Enable') await rm(snapshot);
console.log(JSON.stringify({Action: action, Verified: true, RemoteAccess: readback.EnableRemoteAccess, Subnets: readback.LocalNetworkSubnets}));
