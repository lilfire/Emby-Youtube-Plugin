# Én separat kontrollprøve på allerede installert F62C10A8

Klargjort 2026-10-19, ikke startet eller godkjent. Ingen ny installasjon,
restart eller backup er nødvendig. Verifisert samlet backup fra installasjonen
beholdes. Eksakt installert DLL er fortsatt
`F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A`.

Den fullførte første F62-prøven bestod alle innholds-/tilgangskontroller,
men bare fem av seks ende-til-ende-tider: 805,63 / 752,53 / 832,52 / 751,22 /
714,09 / 1271,87 ms. HTTP-tidene var 629,18–840,94 ms. Siste kall hadde
430,93 ms Docker-/klientoverhead. Den prøven forblir feilet; ingen måling
erstattes. Alle prøvedata er ryddet. A er fortsatt åpent.

SATA-tidsavbrudd og forsinket oppstart er [dokumentert](LILFLIX-LATENCY-STORAGE-INCIDENT.md).
Ingen maskinvarereparasjon hevdes. Fersk [lesekontroll](LILFLIX-LATENCY-RECHECK-QUIET.json)
viser ingen nye ata6-feillinjer siste fem minutter, 0,0 % I/O-trykk over siste
ti sekunder, clean md0 og ingen degradering. Dette er en konkret forutsetning
for en separat engangsprøve, ingen garanti om fremtidig vertsstabilitet.

1. Les DLL/hash, installerte gater og arbeider tilbake. Kontroller igjen at
   ingen ata6-feil er logget siste fem minutter, I/O-trykk avg10 er under 5 %,
   og md0 ikke er degradert. Avbryt ny prøvestart ved avvik.
2. Opprett to nye, midlertidige, skjulte ordinære kontoer. Bruk samme kanal og
   uendret Google-/workerbudsjett, høyst to videoer per eier. Ingen nye
   runtime-/lagringsinnstillinger, andre tjenester, last eller feilinjeksjon.
3. Begge kontoer må være Ready før tidsprøven. Ingen automatiske jobb-retries.
4. Les vertskravet igjen og registrer ett kaldt oppslag separat.
5. Les vertskravet igjen. Kjør nøyaktig seks sekvensielle varme Items-kall,
   tre per eier, med samme ende-til-ende-måling og grense under 1000 ms.
   Curl-tid er bare diagnostikk. SingleVerify-guard hindrer ny sekvens i samme
   prøvetilstand. Første F62-prøve og eventuelle nye feil beholdes synlige.
6. Kontroller faktiske private eier-/fremmedreferanser. Rydd begge profiler,
   kontoer, biblioteker, media/buffer og sensitiv tilstand med readback,
   uansett resultat. Behold autoritetstombstones og samlet backup.

[Frosset prøveskript](Lilflix-LatencyRecheck.py),
[godkjenningsstyrt runner](Run-LatencyRecheck.py) og
[forberedelseskvittering](LATENCY-RECHECK-PREPARATION.json).
Dette er én ytterligere prøve på samme DLL. Det er ingen tillatelse til en
ubegrenset serie med forsøk til én serie tilfeldigvis består.
