# Gjenstående Items-tidskrav

Oppdatert 2026-10-19. A er fortsatt åpent. Lilflix kjører godkjent
`353EDCC71ED3F5590354B496EC3D3AAFD1ED2EE9E043DFD9C151636869B8B984`.
Full stoppet backup og installasjon/readback bestod. Begge ordinære
prøvekontoer publiserte to faktiske Google-videoer, og alle innholdskontroller
bestod. Seks varme Items-kall tok 1053,31–1178,14 ms; tidskravet feilet.
Prøvedata og sensitiv kjøretilstand er ryddet med readback.

## Isolert reproduksjon

Egen worktree: `C:/git/.codex-worktrees/emby-A-latency-20261019`.
Produksjonskandidaten på Lilflix og den tidligere worktreeens artefakter
beholdes uendret. Ny kode er foreløpig bare i denne nye worktreeen.
Ingen ekstra serie med generelle Items-tidsmålinger er kjørt på Lilflix.

[Baseline på 353EDCC7](METADATA-SCALE-353-BASELINE.json) er en ekte isolert
Linux Emby 4.10.1.0 med 11 301 offentlige Movies, 3 300 separate metadata-kilder,
1 100 ulike Genre/Studio/Tag-verdier hver og 8 000 kilder med felles metadata.
Metadata skrives gjennom native API. Serveren omstartes etter oppsett, og
skrivebarrieren må være rolig før måling. Det er ingen Google-transport.

Alle innholds-/tilgangskontroller bestod. Hvert varmt Items-kall gjenbrukte
kildeoversikten, men leste 11 300 metadata-kildelinker. Metadatafasen tok
omtrent 520–600 ms. Fersk folder-policy skjulte de offentlige metadataene
selv etter oppvarming; gjenopprettet policy ga alle reelle verdier tilbake.
Dette er isolert årsaksundersøkelse, ikke et bestått Lilflix-tidsbevis.

## Rettelse som nå prøves

Ny DLL: `F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A`.
Fixture: `CB1DBD87BEBE3FC2A40267AF108767B851850C497117FFBC9D1E3D7DCF61C29A`.
Bygget uten feil/advarsler i egen bin/obj. Byggmiljøets PGO-/GC-innstillinger
gjelder bare den lokale byggeprosessen; de er ikke endret på Lilflix.

Søkehint knyttes til faktisk metadata-ID og brukes bare i aktuell bolk.
Hvert hint krever fortsatt fersk native synlighet, eierkontroll og faktisk
link. Ingen tillatelse caches. Når en bolk har fått alle sine vitner, avsluttes
kildelesingen. Et reservesøk bruker bare fortsatt uløste metadata-ID-er,
slik at en indeksverdi uten kilde ikke henter kjente felleskilder på nytt.
Manglende/utdaterte hint faller fortsatt tilbake til native søk.

Den mellomliggende `9B02C2B4…`-prøven er bevart i
[diagnostikken](METADATA-SCALE-9B02-DIAGNOSTIC.json). Den bestod
innholdskontrollene, men beholdt 11 300 linklesinger; den er ikke sluttkandidat.
[Prøven på F62C10A8](METADATA-SCALE-LATENCY-CANDIDATE.json) bestod alle 51
kontroller. De seks varme Items-kallene tok 285,03 / 312,06 / 317,77 / 309,52 /
356,21 / 296,96 ms. Hver varm forespørsel gjenbrukte kildeoversikten og gjorde
3 301 linklesinger, mot 11 300 i baseline; metadatafasen tok 119,73–159,10 ms.
Første kalde globale oppslag tok fortsatt 1461,33 ms og første oppslag for den
andre kontoen 852,02 ms. Ingen generell kaldgrense under ett sekund hevdes.

Alle 1 100 distinkte verdier per metadatafamilie kom tilbake for begge kontoer.
Fersk folder-policy nektet offentlig metadata etter oppvarming, og gjenopprettet
policy fant innholdet igjen. DLL/fixture ble lest tilbake før/etter, og container,
relay, nettverk og volum ble fjernet. Ingen produksjonsmåling følger av dette.

Regresjoner på samme låste F62C10A8 pågår. Ingen ny kandidat er godkjent
eller installert på Lilflix. [Run-LatencyRegression.py](Run-LatencyRegression.py)
nekter endret DLL/fixture, kjører sekvensielt og krever komplette observasjoner,
hash-readback og opprydding før hver kjøring godtas.
