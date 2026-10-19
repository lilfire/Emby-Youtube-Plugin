# Avgrenset ny kandidatprøve på Lilflix

Klargjort 2026-10-19. **Ikke godkjent eller startet.** Kandidaten gjennomgår
fortsatt isolerte regresjoner; endelig manifest og reviewpakke må foreligge
før brukerens konkrete godkjenning innhentes.

DLL SHA256:
`F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A`.
Dette er en ny fil. Tidligere godkjenning og installasjon gjaldt `353EDCC7…`,
som fortsatt kjører på Lilflix. Den prøven bestod eier-/fremmedkontrollene,
men feilet alle seks varme tidsmålinger. Prøvedataene er ryddet med readback.

[Ytelsesoppfølging](LATENCY-FOLLOWUP.md) og
[kvalifisert isolert sammenligning](METADATA-SCALE-COMPARISON.json) beskriver
rettelsen: færre gjentatte metadata-kildelesinger, fortsatt fersk native
synlighet, eierkontroll, faktiske linker og full fallback ved manglende hint.
Isolerte målinger gir ingen garanti for Lilflix. Det gjenstående A-punktet
lukkes bare dersom den nye faktiske prøven består.

1. Bruk eksisterende HA-MCP/SSH. Overfør kun eksakt hashkontrollert DLL til
   en ny privat, formålsmerket arbeidsmappe utenfor Emby-config. Ingen fixture
   installeres. Les filhash, samme container/config-mount og native assemblyer
   tilbake. Forvent forrige DLL `353EDCC7…`; avbryt ved avvik.
2. Bekreft plass og at alle private autoritets-/mediefiler inngår i samme
   config-snapshot, uten ukordinerte eksterne eller nestede mounts.
3. **Stopp Emby og ta full samlet config-backup med ACL/xattrs.** Sammenlign
   arkivet mot det stoppede config-området før DLL byttes. Bevar gammel DLL og
   plugin-XML. Dette gir nedetid; forrige backup/kontroll av rundt 7 GB tok
   omtrent seks minutter. Ny varighet avhenger av faktisk datamengde og I/O.
4. Installer eksakt F62C10A8, start samme container og bekreft DLL/rettigheter,
   byteidentisk plugin-XML, Creation/References/Lists, SourceBarrier og arbeider.
   Ingen globale runtime-, GC-, JIT- eller workerbudsjettinnstillinger endres.
5. Opprett to midlertidige, skjulte ordinære kontoer med tilfeldige passord.
   Bruk eksisterende Google-konfigurasjon og uendret budsjett, høyst to faktiske
   Google-videoer per eier. Ingen belastning eller feilinjeksjon på hovedserveren.
6. Registrer første kalde Items-oppslag separat. Prøv faktisk eierinnhold,
   fremmed avslag og seks sekvensielle varme `Items?Limit=12`-kall, tre per eier.
   **Alle seks må være under 1000 ms i samme ende-til-ende-måling som sist.**
   Curl HTTP-tid registreres som ekstra diagnostikk; den erstatter ikke kravet.
   Ingen feilrespons gjentas og telles som opprinnelig bestått kontroll.
7. Slett bare disse prøveprofilene gjennom produksjons-API/lifecycle og vent
   på opprydding. Slett bare de to prøvekontoene. Les fravær av kontoer,
   biblioteker, alle filer i deres media/buffer og sensitiv kjøretilstand tilbake.
   Autoritetstombstones og den samlede backupen beholdes.
8. Ved oppstarts-/gatefeil: stopp igjen og gjenopprett hele det verifiserte
   snapshotet, med endret config bevart separat. Ingen DLL-alene-rollback.
   Et rent tidsavvik registreres og undersøkes; det lukker ikke A og utløser
   ingen automatisk full restore over senere serverendringer.

[Installasjon](Lilflix-LatencyInstall.py), [privat prøve](Lilflix-LatencyPrivate.py)
og [sikker overføring](Run-LatencyTransfer.py) er lokalt klargjort. Arbeidsmappe,
prøvenavn, sensitiv tilstandsfil og backupmappe er egne for denne kjøringen.
URL-er, tokens og API-nøkler eksporteres ikke.
