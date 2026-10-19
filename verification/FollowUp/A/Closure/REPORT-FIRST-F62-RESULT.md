# F62C10A8 installert – ett varmt tidsavvik gjenstår

Gjennomført 2026-10-19 etter eksplisitt godkjenning. Full stoppet backup på
6 994 319 360 byte og arkivsammenligning bestod. Samme container, byteidentisk
plugin-XML, riktig DLL/rettigheter og alle gater/arbeider er lest tilbake.

To ordinære prøvekontoer publiserte to faktiske Google-videoer hver. B-kontoens
første nedlastingsjobb feilet før publisering med InvalidDataException; ett
separat forsøk på samme konto/kanal og uendret budsjett fullførte. Første feil
er bevart. Alle meningsfulle eier-/fremmedkontroller bestod.

Seks varme ende-til-ende-tider: **805,63 / 752,53 / 832,52 / 751,22 / 714,09 /
1271,87 ms**. Fem bestod, én feilet. HTTP-tidene var alle under ett sekund,
men de erstatter ikke det avtalte ende-til-ende-kravet. Siste kall brukte
840,94 ms i HTTP og 430,93 ms rundt Docker/klienten. Første separate kalde
oppslag tok 3104,36 ms. **A er fortsatt åpent.**

Begge kontoer, biblioteker, alle media-/bufferfiler og sensitiv kjøretilstand
er fjernet med readback. Utgåtte private referanser avvises. Backup og
autoritetstombstones beholdes. Lilflix kjører F62C10A8 med fungerende gater,
kildebarriere og arbeider. Ingen ytterligere Items-kall er sendt.

Vertens [SATA-/I/O-hendelse](LILFLIX-LATENCY-STORAGE-INCIDENT.md) er bevart;
maskinvarefeilen er ikke fremstilt som reparert. Den senere lesekontrollen
viser ingen nye ata6-feil siste fem minutter og 0,0 % I/O-trykk.
En [separat engangsprøve](LILFLIX-LATENCY-RECHECK-PLAN.md) er klargjort, men
ble senere godkjent og startet. Den stoppet før kalde eller varme Items-målinger
da B feilet under nedlasting. Ingen automatisk jobb-retry ble kjørt. Begge
kontoer og alle prøvedata er ryddet med readback; installert F62C10A8 og gater
er bekreftet etterpå. Målekravet er fortsatt åpent.

Koden serialiserer allerede nedlasting mellom eiere. Samtidighet er ingen
fastslått årsak. [Et oppsett med 60 sekunders pause før B får sin første jobb](LILFLIX-LATENCY-STAGED-PLAN.md)
er klargjort. Det er en endring av prøveprotokollen, ingen reparasjonspåstand.

[Eksplisitt godkjenning](LILFLIX-LATENCY-APPROVAL.json),
[installasjon/backup](LILFLIX-LATENCY-INSTALL-STATUS.json),
[rettigheter og container](LILFLIX-LATENCY-INSTALL-READBACK.json),
[første jobbfeil](LILFLIX-LATENCY-PRIVATE-FIRST-POLL-FAILURE.json),
[separat B-forsøk](LILFLIX-LATENCY-PRIVATE-B-RETRY.json),
[faktiske målinger](LILFLIX-LATENCY-PRIVATE-EVIDENCE.json),
[opprydding](LILFLIX-LATENCY-PRIVATE-CLEANUP.json) og
[serverstatus etterpå](LILFLIX-LATENCY-FINAL-READBACK.json).
