> Historisk delrapport. Gjeldende kandidat, sluttstatus og avgrensninger: [sluttrapporten](REPORT.md).

# A: lokal spillelisterettelse, 2026-10-16

Dette er den historiske rapporten for kandidaten `7B01B4F4…`.
Nyere kandidat, oppgradering av gamle lister og nye regresjonsbevis er
dokumentert i [oppgraderingsrapporten](LEGACY-REPORT.md).

Kapittel A er fortsatt åpent. Nye spillelister og de prøvde mutasjonene er
rettet og kontrollert isolert. Gamle spillelister opprettet før rettelsen
har ennå ikke eget migrerings-/karantenebevis. Kandidaten er ikke installert
på Lilflix.

## Kandidat og isolasjon

Kildecommit `25515a35db945842b648aa06af6e9dd992088f2d`, med eksisterende og nye
lokale endringer. Produksjons-DLL:
`7B01B4F4F6935FF8EDA3009D6C0F496B3E852F448406ADF31787F69BC8AC53A7`.
Linux x64 Emby 4.10.1.0, låst image fra den eksisterende native-fixturen.
Testen bruker faktisk HTTP, SQLite, NativePublisher og publiseringsjournal,
men syntetiske mediefiler og testprofiler. Ingen Google-transport eller
produksjonsmonteringer inngår.

Egen worktree: `C:/git/.codex-worktrees/emby-A-closure-20261016`.
Produksjon, fixture, komponentprøve og scope-prøve har hver sine `bin`/`obj`
under denne roten. `Prepare-Worktree.ps1` leser de oppløste byggbanene og
avviser byggutdata utenfor roten før bygging. Native-fixturen bruker egen
container, relay, internt nettverk, nytt datavolum og loopback-port 18127.
Kandidaten kopieres inn før serveren starter. Hashene til produksjons-DLL og
fixture er identiske før kjøring, i serveren etter testen og i byggmappene
etter testen. `PLAYLIST-SUMMARY.json` binder bevis, kilder og verktøy.

## Reproduksjon og rettelse

Den opprinnelige arbeidskopiens baseline og den låste gamle DLL-en `8BB3D115…`
lot begge ordinære kontoer opprette spillelister med den andres private
videoer og legge dem til i egne lister. Faktisk etterfølgende HTTP-lesing
leverte fremmed innhold. Se `PLAYLIST-BASELINE.json` og
`PLAYLIST-FROZEN-BASELINE.json`. Den frosne baseline-DLL-en identifiseres ved
hash; den kjøringens observerte arbeidskilder er ikke dens byggproveniens.

`PersonalYouTubePlaylistGate` validerer brukerkrav og hele kildefeltet før
native behandling. Native mappe-/metadatautvidelse kontrolleres også.
Det synkrone repository-kallet `AddListItems` reautoriserer de faktisk
utvidede kildene under en kilde-leselås før SQL-transaksjonen begynner.
Private kilder uten autentisert forespørselskontekst avvises ved denne
native inngangen. Tap eller konkurrerende patcher på de beskyttede
metodene avvises av kontraktkontrollen; egen native creation-prefix er
eksplisitt tillatt. Patchtap har ikke egen ny feilinjeksjonsprøve her.

Privat klassifisering av både spilleliste og foreldermappe lagres før
native oppretting. Native identiteter bindes deretter til samme private
generasjon med et serverstyrt `Derived`-felt. Journalen tillater disse
avledede objektene utenfor den opprinnelige mediemappen, samtidig som
eier, generasjon, identitetskonflikter og aktiv journal fortsatt kontrolleres.
Feltet kan ikke settes gjennom spilleliste-DTO-en. Fjerning av siste private
element opphever ikke klassifiseringen. Sletting av profilen avviser også
disse referansene etter opprydding og serveromstart.

GetPlaylistItems bruker listegatens SQL-eksklusjoner før telling/paging og
beskytter den endelige HTTP-skriveren. Removal og Move bruker direkte
referanseautorisasjon. AddToPlaylistInfo og mutasjonssvar har også
skriverkontroll når selve spillelisten er privat, selv med bare offentlig
innhold i forespørselen.

## Kontroller og beholdte feilprøver

`PLAYLIST-WRITER-EVIDENCE.json`: **129/129** samlede native-/HTTP-kontroller,
inkludert oppsett og felles Items/Views/Latest-kontroller. Spillelistematrisen
har to eiere, offentlig innhold, manipulerte UserId-krav, manglende/blandede/
fremmede kilder, native duplikatinformasjon, telling/paging, faktisk flytting,
DELETE og POST-removal, tømt avledet liste og ny lagring.

En fixture-prefix bytter en utvidet kilde til den fremmedes video ved
LibraryManager.AddListItems. Produksjonens repository-prefix kjører deretter
uten fixture-patcher på selve commit-metoden. Den faktiske substitusjonen
avvises, og native ListItems er uendret. Dette er native timing/fault-injeksjon
med syntetisk innhold, ikke en klientstyrt produksjonsutvidelse.

En faktisk mutasjon med privat målliste og offentlig kilde pauses ved native
HTTP-skriver før produksjonens siste autorisasjon. Profilen slettes mens
svaret venter. Svaret blir deretter eksakt `Items not found.`, HTTP 404,
uten private navn/ID-er, tellere eller entity-headere. Dette prøver grenen
som også må beskytte den private målreferansen ved offentlig kilde.

Etter sletting prøves både native rester, eksplisitt kjøring av produksjonens
Lifecycle.CleanupAsync gjennom fixture-adapter, og faktisk containeromstart.
Fremmed/tilbakekalt innhold avvises; B og offentlig innhold har positive
kontroller. Automatisk bakgrunnsplanlegging av cleanup er ikke bevist her.

Tidlige kandidater ga foreign-key-feil ved første eieroppretting. Den
diagnostiske databasen manglet forelderen som det native barnet refererte
til. Rettelsen oppretter den nøyaktige native-valgte mappen før innsetting;
klassifikasjonen er allerede lagret da. Dette støtter et kappløp rundt
foreldermappen; hvilken native bakgrunnsjobb som fjernet den, er ikke
instrumentert. Tidlige feilprøver beholdes som diagnostikk.

En senere gyldig public-add traff 404 mens forrige metadataarbeid skrev
kilder (`PLAYLIST-FINAL-EVIDENCE.json`, ikke bestått). Commit venter nå
avgrenset på en fersk lesetillatelse og reautoriserer kildene etterpå.
Dette gjentar bare adgang til låsen før native SQL; ingen HTTP-feil eller
allerede beregnet respons prøves om igjen. Den auditerte native
LibraryManager-wrapperen åpner ingen DB-kontekst før repository-kallet;
dens faktiske async-bodyhash må matche Windows-/Linux-kontrakten.
Dette er ingen generell løsning på kapittel As øvrige last-/timeoutavvik.

Komponentregresjon: **46/46** i `COMPONENT-EVIDENCE.json`.
Scope-/klassifikasjonsregresjon: **9/9** i `SCOPE-EVIDENCE.json`.
Dette er produksjonskomponenter med SDK-adapter/syntetisk lagring, og skal
ikke telles som ytterligere native HTTP-kontroller.

Den eldre E-undersøkelsen stopper på forventningen om lokalt avslag etter
manipulert journal-eier. Gjeldende klassifikasjonsautoritet kaster i stedet
`InvalidDataException` ved identitetskonflikten. Samme test stopper likt med
gammel DLL og ny kandidat, med oppryddet testdata. Disse diagnostikkene
regnes ikke som bestått regresjon.

## Gjenstående før spillelistepunktet kan fjernes

* Gamle native spillelister med private eller blandede referanser fra før
  rettelsen: direkte metadata, avledet klassifisering, removal og omstart.
* Øvrige kilde-/medietyper, native import-/skriveveier og deres positive
  innholdskontroller, samt patchtap med gjenoppretting.
* Flere kilde-/factory-/skrivergrenser og samtidige mutasjoner. Den prøvde
  source-swapen og skrivergrensen beviser sine konkrete forløp.
* Native Windows-kjøring av denne kandidaten. Windows-bygg og statiske
  kontrakthasher alene er ikke et slikt runtime-bevis.

Alle egne containere, nettverk og volum er fjernet og fraværet lest tilbake.
Rå logger, diagnostisk SQLite og mediefiler ligger bare under ignorert
`bin`. Denne kjøringen endret ikke Lilflix.

## Gjenta

```powershell
./verification/FollowUp/A/Closure/Prepare-Worktree.ps1
python verification/FollowUp/A/Closure/Test-PlaylistContract.py --worktree C:/git/.codex-worktrees/emby-A-closure-20261016 --output verification/FollowUp/A/Closure/PLAYLIST-WRITER-EVIDENCE.json
```

Kjør sekvensielt med ledig port 18127. Hver native kjøring oppretter et nytt
eget datavolum og rydder det også ved feil.
