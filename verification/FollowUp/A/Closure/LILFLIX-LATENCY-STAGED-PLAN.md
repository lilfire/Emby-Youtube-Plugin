# Avgrenset prøve med pause før B-kontoens første jobb

Klargjort, ikke godkjent eller startet. Samme installerte F62C10A8-DLL,
ingen installasjon, restart, nye globale innstillinger eller maskinvaretiltak.

Første F62-prøve bestod alle private kontroller, men bare fem av seks varme
ende-til-ende-tider. Avviket 1271,87 ms beholdes. Den separat godkjente
kontrollprøven stoppet før kaldt oppslag eller varme målinger: B feilet under
nedlasting. Ingen jobb-retry ble kjørt. Kontoer og prøvedata fra begge
prøvene er fjernet med readback.

To første B-jobber har feilet, mens A har fullført og et senere separat
B-forsøk tidligere fullførte. Koden serialiserer allerede nedlasting mellom
eiere. Samtidig nedlasting er derfor ingen fastslått årsak. Den konkrete
leverandørfeilen er ikke bevart av nedlasteren. Nytt oppsett legger inn en
eksplisitt pause før B får sin første jobb; dette er en kontrollert endring
av prøveprotokollen, ingen påstand om reparert provider-/nedlastingsfeil.

1. Bekreft uendret installert DLL/hash, fungerende gater og arbeider.
   Krev ingen nye ata6-feil siste fem minutter, I/O-trykk avg10 under 5 %
   og ingen RAID-degradering. Ingen permanent maskinvareutbedring hevdes.
2. Opprett to midlertidige, skjulte ordinære kontoer, med tilfeldige passord.
   Start bare A-profilens første jobb: samme kanal, uendret budsjett,
   maks to faktiske Google-videoer. B får foreløpig ingen profil eller jobb.
3. Når A er Ready med to videoer: vent minst 60 sekunder fra første observert
   Ready, les vertskravet igjen og start B-profilens første jobb, maks to videoer.
   Ingen automatisk jobb-retry. Ved feil: rydd begge kontoene og avslutt prøven.
4. Når begge er Ready: les vertskravet igjen og registrer ett kaldt Items-kall.
   Les vertskravet igjen før én sekvens med seks varme Items-kall, tre per eier.
   Samme ende-til-ende-måling og grense under 1000 ms. Curl-tid er diagnostikk.
   Guard hindrer gjentatt kaldmåling eller varm sekvens i samme prøvetilstand.
5. Kontroller faktiske private eier-/fremmedreferanser og rydd alle kontoer,
   profiler, biblioteker, media/buffer og sensitiv tilstand med readback,
   uansett utfall. Backup og autoritetstombstones beholdes.

[Skript](Lilflix-LatencyStaged.py), [runner](Run-LatencyStaged.py),
[forberedelseskvittering med hash](LATENCY-STAGED-PREPARATION.json).
Dette gjelder én ny prøve med endret oppsett; tidligere feil omklassifiseres ikke.
