# Siste avgrensede A-prøve på Lilflix

**Utført etter brukerens uttrykkelige godkjenning 2026-10-19.** Samlet stoppet
backup, installasjon/readback og eier-/fremmedkontroller bestod. Alle seks varme
Items-kall tok over ett sekund; tidskravet er ikke bestått. Prøvedataene er
ryddet og serveren kjører godkjent DLL `353EDCC7…`. Se [gjeldende rapport](REPORT.md)
og manifestets Lilflix-bevis. Planens formuleringer nedenfor er bevart fra
klargjøringen; de betyr ikke at inngrepet fortsatt venter på godkjenning.

Klargjort 2026-10-19. Ikke kjørt. Den tidligere godkjente installasjonen gjaldt
8BB3D115…; denne planen gjelder nøyaktig den nye kandidaten nedenfor.
TODO krever separat avtalt hovedserverprøve og forbyr ny kandidatinstallasjon
som del av den isolerte undersøkelsen. Det gjenstående inngrepet må derfor
avklares konkret etter at lokal kandidat og bevis er ferdige.

**DLL SHA256:**
`353EDCC71ED3F5590354B496EC3D3AAFD1ED2EE9E043DFD9C151636869B8B984`.
[Manifest](RELEASE-MANIFEST.json), [rutebeslutninger](ROUTE-CLOSURE.csv) og
[støtteomfang](SUPPORT-CONTRACT.md) beskriver den prøvde kandidaten. Dette er
en kandidat fra en endret arbeidskopi, ikke en bred alfa-utgivelsesgodkjenning.

Den eksisterende HA-MCP-/SSH-forbindelsen brukes. Fersk lesekontroll bekrefter
at Lilflix kjører gammel DLL, at gater/arbeider virker og at de native
assemblyene matcher Linux-testene. URL-er, tokens og API-nøkler eksporteres ikke.

1. Overfør bare den hashkontrollerte DLL-en til en ny formålsmerket, privat
   arbeidsmappe utenfor Emby-config. Les filhash og native assemblyer tilbake.
2. Bekreft samme container/image og config-mount, tilstrekkelig plass og ingen
   ukordinerte private eksterne/nestede mounts. Avbryt ved avvik.
3. **Stopp Emby mens hele config tas i samlet backup og arkivet sammenlignes
   mot filene.** Dette gir nedetid mens backup og kontroll pågår. Autoritet,
   profiler, krypterte nøkler, journal/bindinger, native databaser, buffer og
   private medier inngår. Gammel DLL og plugin-XML bevares. Ingen DLL byttes
   før sammenligningen har bestått.
4. Installer eksakt kandidat, start samme container og les DLL, Creation,
   References, Lists, SourceBarrier og arbeider tilbake. Plugin-XML skal være
   byteidentisk. Ingen globale miljø-/GC-/JIT-innstillinger endres på Lilflix.
5. Opprett to midlertidige skjulte ordinære kontoer med tilfeldig passord.
   Bruk eksisterende Google-konfigurasjon og uendret budsjett på høyest to
   faktiske videoer per eier. Ingen belastning eller feilinjeksjon kjøres.
6. Prøv faktisk privat eierinnhold, fremmed avslag og seks sekvensielle
   `Items?Limit=12`-kall, tre per eier. Registrer kaldt oppslag separat.
   Tidskravet er ikke bestått dersom noen av de seks varme kallene er ≥1 000 ms.
   Ingen feilrespons prøves om igjen og telles som den opprinnelige kontrollen.
7. Slett prøveprofilene gjennom produksjons-API og vent på lifecycle-opprydding.
   Fjern bare disse to kontoene. Les fravær av deres biblioteker, private media,
   buffer og sensitiv kjøretilstand tilbake; behold autoritetstombstones.
8. Ved oppstarts-/gatefeil: stopp igjen og gjenopprett hele det verifiserte
   snapshotet, med endret config bevart separat. DLL alene er ikke rollback.
   Et rent tidsavvik skal dokumenteres og undersøkes; det er ikke et bestått
   A-punkt og utløser ingen automatisk full restore over nyere serverendringer.

[Lilflix-Install.py](Lilflix-Install.py) og [Lilflix-Private.py](Lilflix-Private.py)
er klargjort med nye arbeidsnavn og eksakt hash. HTTP-fallback for DLL-henting
er deaktivert. [Run-Lilflix.py](Run-Lilflix.py) skjermer rå transportfeil.
Ingen av installasjons-/prøveoperasjonene er startet ved klargjøringen.
