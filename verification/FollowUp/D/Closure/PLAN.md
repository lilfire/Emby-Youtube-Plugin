# D: fullføring fra main e716ea1

Mål: utføre og lukke alle sju punkter i TODO/D. Ingen av punktene kan
erstattes av en erklæring om manglende støtte eller bare negative svar.

Arbeidsgren `d-closure-20261026`, egen worktree
`G:/git/.codex-worktrees/emby-D-closure-20261026` (Git-pekerne reparert
2026-12-26 etter flytting fra C:). Bygg/obj og fixture-data
isoleres i denne worktreen. Eksisterende server på port 8096 skal ikke endres.
Windows-testport 18180/18181, Linux-testport 18182. Produksjonsinstallasjon
inngår ikke i denne oppgaven.

| Krav | Bevis som må foreligge før lukking |
|---|---|
| D1 Alternative innganger | Native audio/video/HLS-rutekart; fungerende eierbytes og negative fremmed-/anonym-/forfalsket-/gammel-generasjonskontroller; ingen private referanser eller entityheadere ved avslag |
| D2 Faktiske transportsystemer | Native dynamisk video, faktisk dekodet HLS fra native FFmpeg, universal audio og live providers med fungerende eier; tilbakekalling av avledede transportreferanser |
| D3 Betrodd original | Hash fra faktisk VideoBuffer/NativePublisher; eksakt innhold fra åpnet/frosset objekt, med bytte før/etter autorisering og native åpning; både Windows og Linux |
| D4 Native racer/feilisolasjon | Aktiv publiseringsjournal, native Path/Parent og hel bibliotekflytting, senere lesing, Linux rename/inode/symlink; modell for korrupt binding og gjenoppretting som dokumenterer konsekvens for annen samling |
| D5 Produksjonspublisering | Virkelig SaveForRefresh/NativePublisher for kanal-/nøkkelendring under aktiv publisering; gamle referanser avvises, ny generasjon/eier B/offentlig kontroll virker |
| D6 Lås/kansellering | Dokumentert maksimal venting og avbrudd ved alle transport-/mutasjonsgrenser; faktisk TCP-mottrykk og avbrudd; langvarig belastning; fortsatt B-/offentlig tilgang |
| D7 Klient/range/build | Suffix og multiple range med etterprøvbare bytes/headere; flere codecs; faktisk klientavspilling; minst to native builds og offentlig kontroll |

Utgangspunkter: TODO/D, den historiske D-rapporten fra 14. oktober og Bs
sluttkandidat. B har betrodd kilde/frosset innfil og tilbakekallbar lesing for
Sync/live; dette skal vurderes og gjenbrukes der kontrakten passer, og ikke
tas som bevis for de fremdeles ubeskyttede statiske/audio-/HLS-inngangene.

Hver kjøring registrerer kilde-/DLL-hasher før og etter, native runtime,
inngang, positive og negative kontroller, begrensninger og sluttopprydding.
Mislykkede kjøringer beholdes separat. Ingen tokens eller rå auth-logger i Git.

## Bekreftet fremdrift 2026-10-26

- Ny Publisher-baseline: 44 observasjoner; 12 fremmede/servernøkkel-svar
  utleverte audio-bytes eller HLS-referanser. Gamle baselinefunn er gjentatt
  på faktisk gjeldende kode.
- Implementert attestert statisk video-/audio-leser med frosset innfil,
  per-blokk-kontroll og journalført opprydding. 48 Windows- og 52 Linux-
  kontroller i denne delen er verifisert. HLS-hullene står fortsatt åpne.
- Begge beståtte servere og alle seks Linux-testcontainere er stoppet;
  containerne er fjernet etter bevaring av bevis. Ingen aktiv fixture skal
  gjenbrukes. Alle nye kjøringer krever ny rot/suffiks og uendret byggartefakt.
- Neste arbeid: faktisk dynamisk video/HLS/universal audio/live-kjede med
  native encoder og eier-/generasjonsbundet utdata. Native transport-IL og
  rutesignaturer ligger i `Closure/bin/native-transports-41010.json`.
- Native HTTP-resultattyper/playlist-body og encoder-state/output-cache må
  undersøkes før dette implementeres; ingen native FFmpeg-erstatning eller
  rene negative svar kan brukes som støttebevis.
- Nedlastings-API og HEAD/conditional er ennå ikke dekket av den nye
  original-leseren. Global bindings-/attestfil og video-proveniens må inngå
  i D4s feilisolasjons-/gjenopprettingsmodell. Ikke kryss av D3/D4 ennå.

## Senere filtransport-kandidat

Native dynamisk MPEG4/AAC-video og universal MP3 fungerer for eier og er
dekodet fra faktisk HTTP-respons; tre ruter med fire aktører gir 12 nye
kontroller i `WINDOWS-FILE-TRANSPORT-EVIDENCE.json`. En senere kandidat har
120 verifiserte observasjoner i `WINDOWS-HLS-TRANSPORT-EVIDENCE.json`, med
faktisk dekodet video-/audio-HLS, flere lydsegmenter og separate HLS-token-
og profilslettingskontroller. Alle 38 journalposter er Purged. Disse
matrisene gjentar mange av samme krav; antallet er ikke unike krav.
Ingen D-punkter er lukket av delmatrisene. Andre HLS-innganger, samtidighet,
Linux, aktive publiserings-/recovery-/belastningsmatriser og faktiske
klienter/flere builds gjenstår; alle opprinnelige krav beholdes.

## Utvidede HLS-innganger

Ny seneste kandidat har 190 Windows- og 194 Linux-observasjoner for 17 ruter
med fire aktører, også faktisk dekodet live-/legacy-HLS, URL-endring og nye
credentials mot gamle referanser. Alle 48/51 journalposter er Purged.
Native filferdigstilling kontrolleres utover `HasExited` før innfrysing.
100 encoding-/revokeringskontroller fra B består på samme kandidat.
Se de to `HLS-FINALIZATION-EVIDENCE`-filene og encoding-regresjonen.
Ingen TODO/D-punkter krysses av: full rute-/verb-/optionsmatrise, encoding-
stop-autoritet, HEAD/conditional/download, virkelig VideoBuffer/full refresh,
aktive journal-/bibliotekracer, recovery/feilisolasjon, låsegrenser, TCP/
belastning og klient-/range-/build-krav skal fortsatt fullføres.

## Metadata fra samme attesterte original

234 Windows-/238 Linux-observasjoner på B7ECE06E-kandidaten dekker også
HEAD, ETag/304 og nedlastings-API med samme frosne original som body.
40 kontroller undersøker metadata, fremmede conditional-kall og B-innhold
på A-banen før metadata. Alle 82/85 journalposter er Purged. Native sendfile
er deaktivert for verifiserte private kilder, og snapshotet eier alle åpne
lesehåndtak til native skriving er ferdig eller avvist. Se de to
`METADATA-SNAPSHOT-EVIDENCE`-filene. Full VideoBuffer/refresh-kjede og alle
øvrige krav i de sju punktene beholdes uendret.

## Ekte refresh under aktiv publisering

21 Windows-kontroller på 97895EF3-kandidaten bruker virkelig JobRuntime,
SaveForRefresh, yt-dlp/VideoBuffer og NativePublisher. Bare katalog-HTTP er
kontrollert. Kanal- og nøkkelbytte skjer etter opprettet Preparing-rot og
avbryter hver sin faktiske jobb; siste generasjon, B og vanlig bibliotek
virker. Digesten fra buffer stemmer med publisert original og attest.
Alle fem native røtter og private filer er ryddet; journalhistorikken beholdes.
En Windows CreateProcess-feil ved lang staging-cwd er rettet og prøvd i samme
løp. Se WINDOWS-REAL-REFRESH-EVIDENCE.json og Run-Refresh.ps1.

Neste krav i denne delen er virkelig Linux-refresh og tilbakekalling av
avledede transportreferanser gjennom full publisering. D1–D7 forblir åpne;
aktive kilde-/parent-/bibliotekracer, feilisolasjon, låse-/TCP-/belastnings-
grenser, klient/range/codec/build-matrisen må fortsatt fullføres.

## D5 verifisert på begge plattformer

Kandidat 781F9421 har 105 kontroller på Windows og 105 på Linux i
WINDOWS-REAL-REFRESH-TRANSPORT-EVIDENCE.json og
LINUX-REAL-REFRESH-TRANSPORT-EVIDENCE.json. Hele den virkelige refresh-kjeden
gjentas, med mottatt/dekodet dynamisk MPEG4/AAC, universal MP3, master-/live-
video-HLS og audio-HLS før og etter generasjonsbyttene. Samme utstedte
referanser avvises uten private entityheadere etter kanalbytte, nøkkelbytte
og siste Ready. Ekte B og vanlig native bibliotek virker underveis.

D5s konkrete publiseringskrav er dermed lukket i TODO. Dette lukker ikke
F/Gs egne krav til konto-/providerfeil, backup, kvote eller andre jobbgrenser.
De seks andre D-punktene forblir åpne, med uendret opprinnelig omfang.
Linux-verktøy er eksisterende hashkontrollerte binærfiler med nødvendige
loader-wrappere i testroten; ingen verktøy-/encoder-erstatning brukes.

## D6: eierkø med 30-sekundersgrense

80673B20-kandidaten begrenser alle TransferLease-innganger til maksimalt
30 sekunders køventing og viderefører kansellering fra native request,
skriver og jobb. 19 komponentkontroller og 16 native HTTP-kontroller på
hver plattform består, sammen med 105 Linux-regresjonskontroller fra D5.
Køtesten bruker en fixture som holder den virkelige låsen; TCP-reset og
profiltimeout går gjennom ekte native HTTP. Dette beviser ikke native
mediebody-mottrykk eller langvarig belastning. Se OWNER-WAIT-bevisene.

Neste D6-arbeid er virkelige native skriver-/socketforløp under mottrykk,
flere samtidige avbrudd og belastning med fungerende B/offentlig kontroll.
Andre monitor-/kilde-/diskgrenser må også avgrenses. D6 krysses ikke av.
Den brede komponentpakken stoppet i en eldre journalforventning etter
141 kontroller; D4 må avklare testkontrakt og faktisk fallback-isolasjon.

## Native mottrykk og belastning

320 Linux-kontroller i LINUX-NATIVE-BACKPRESSURE-EVIDENCE.json bruker ekte
64 MiB native statiske video-/audio-/download-bodyer. Leserposisjon må stå
stille før EOF med fortsatt Ready-binding mens klienten ikke leser. Ekte
shutdown/reset, deaktivering, tokenrevokering og profilsletting prøves med
fungerende B og byte-identisk vanlig innhold. To klienter gjennomfører 146
avbrudd i 303,7 sekunder. Alle kilder og bindinger er ryddet og eksportert.

Hele komponentpakken består nå 227 kontroller etter at den gamle journal-
testen er tilpasset den eksisterende fail-closed klassifikasjonskontrakten.
Native D4-recovery er fortsatt uavklart. Neste D6-arbeid er tilsvarende
Windows-mottrykk og dynamiske/HLS-/providerforløp, samt øvrige låse-/I/O-
grenser. D5 er fortsatt eneste helt lukkede TODO/D-punkt.

## Windows-mottrykk og proveniensbytte

E6414005-kandidaten består 320 Windows-kontroller med 122 avbrudd på fem
minutter og 320 Linux-regresjonskontroller med 146 avbrudd. En reprodusert
Windows-leselås kunne tidligere avbryte proveniensbytte og ramme B. Samme
filbytte prøves nå igjen i maksimalt ett sekund ved aktuelle Windows-konflikter,
uten sletting av målet eller endring av rettigheter. Native kjøring håndterer
27 konflikter uten timeout; 57 proveniens- og 227 øvrige komponentkontroller
består. Se WINDOWS-NATIVE-BACKPRESSURE-, WINDOWS-LEDGER-SHARING- og
LINUX-SHARING-BACKPRESSURE-REGRESSION-EVIDENCE.json.

Windows-data bruker en eksplisitt ny undermappe på D: for å spare C:-plass.
Originale server-/bevisdata beholdes. Neste D6-arbeid er dynamiske/HLS-/
providerforløp og øvrige native I/O-grenser; D6 krysses fortsatt ikke av.

## Gjenopptakelse 2026-12-26

Fire tidligere ucommittede resultatfiler er gjenskapt identisk fra bevarte
fixture-data: 235/239 original-/metadata-/HLS-observasjoner og 105/105
full-refresh-observasjoner. Det ble ikke kjørt nye native matriser.
Seneste produksjons-DLL er `1AD839CF...`; D5 er eneste helt lukkede punkt.
Se [rapportens etterkontroll](REPORT.md) og
[manifestet](STATUS-REVIEW-20261226.json) for hasher og fixture-versjoner.

Før nye kjøringer må verktøy-/baselinebanene i Run-LinuxRefresh flyttes fra
gamle C:-baner til tilgjengelige G:-baner, og Docker-kontroll/daemon og nye
isolerte fixture-røtter må valideres. Endrede skript krever nye kildehasher;
historiske bevis beholdes med sine opprinnelige hasher. Deretter fullføres
D1–D4 og D6–D7 innenfor de opprinnelige kravene i tabellen over.

## Aktivt fullføringsmål 2026-12-26

Målet er eksplisitt aktivert av brukeren: hele D skal fullføres. De gamle
repo-banene i D-startskriptene er erstattet med Locations.ps1 og Git common-dir.
Ordinær Docker-motor virker. Ny produksjons-DLL `9DACE051...` har bestått
235/239 original-/metadata-/HLS-kontroller, 105/105 ekte full-refresh-kontroller
og 72/72 native Path/Parent-/store-feilkontroller på Windows/Linux.
Native metadata-mutasjon gjelder både før forespørsel og senere I/O; eksakt
restore og B/offentlig kontroll består. Se rapportens GOAL-bevisfiler.

Neste D4-arbeid: faktisk flytting av alle konfigurerte bibliotekskilder og
native restart/crash med varig privat lager, inkludert global karantene og
eksakt gjenoppretting. Fortsett deretter resterende ruter/providers/verb,
avbrudd/last og klient/range/codec/build. D5 forblir eneste helt lukkede punkt.


## Senere original-I/O og native identitetstap, 2026-12-26

Kandidat C9073F2649B1FEC34222D8B1524758A2F1B012E9A3B717034D762479E92E0EA2
har bestått 179 senere-I/O-kontroller, 188 kombinert med restart og
204 kombinert med tvungen native identitetssletting per plattform.
Se GOAL-*-LATER-IO, GOAL-*-D4-COMBINED og GOAL-*-D4-NATIVE-RETIREMENT.
Dette er overlappende matriser, ikke like mange nye krav. To forskjellige
2-MiB MP4-originaler gir reell body-framdrift før Path/Parent/bibliotek-,
journal- og hardlink-mutasjoner. Mottatte byteartefakter i de kombinerte
prøvene er uavhengig kontrollert mot A-originalens prefiks. B og ordinært
innhold virker gjennom gyldige, isolerte A-endringer.

En bevart Linux-feil avdekket native sletting før testens sluttopprydding.
Den nye testen fremtvinger ekte native skanning mens originalfilen er
midlertidig flyttet. Filrestore alene gjenoppliver ikke gammel ID. Faktisk
profil/livssyklus og NativePublisher oppretter ny generasjon/rot/video; ny
eiertransport virker, gammel referanse forblir avvist. Eksisterende IDs
med feilende eierkontroll retries ikke. Se RECOVERY-CONTRACT.md og bevarte
Failures/Ext4HardlinkRestore-20261226. En ugyldig Preparing-testpost er
også bevart separat og brukes ikke som godkjenningsbevis.

Begge 204-matrisene har seks native prosessbytter, fast plugininventar,
verifisert terminalopprydding og stoppet testserver. Linux beholder samme
private persistent volume gjennom restartene og hashet terminaleksport.
Produksjonskildene er uendret fra foregående kandidat; ingen produksjons-
installasjon er utført. D4 beholdes i samlet sluttregresjon på slutt-DLL,
sammen med D3s tidligere rename/symlink-kontroller. Hele D er fortsatt åpent.

Andre-build-auditen er utvidet fra transportutvalget til alle native
Emby/MediaBrowser-metoder. 715/715 valgte produksjonskontrakter har like
oppløste instrukser, locals, exception regions og deklarerte typestrukturer;
72 trenger assembly-/signaturbundne bytehashaliaser. 19 andre endrede
metoder er identifisert. Dette er offline sammenligning, ikke runtime-støtte
eller D7-godkjenning. Se NATIVE-4100040-COMPATIBILITY-AUDIT-20261226.json.

## Andre native build prøvd, 2026-12-26

Kandidat 9FB951671264B78BEB20B2E0E52C028FEC409DF43A2F094C22B0A2E0BA1911B4
har 235 transportkontroller på Windows 4.10.1.0 og 239 på både Linux
4.10.1.0 og 4.10.0.40. Alle tre kjører samme produksjons-DLL og har mottatt,
dekodet media, eier-/fremmed-/anonym-/servernøkkelkontroller, HLS-referansers
tilbakekalling og terminal opprydding. Se GOAL-*-NATIVE-ALIAS-FINAL og
GOAL-LINUX-4100040-AUDIT-BOUND-20261226-EVIDENCE.json.

72 IL-aliaser gjelder bare Linux, eksakte DLL-filhasher og komplette native
metodesignaturer. Alle er kontrollert i den faktiske 4.10.0.40-prosessen og
uavhengig mot offline-auditens forventede signaturer/hashes. Ukjente bygg
beholder sin faktiske hash og eksisterende vakter avviser dem. Den separate
Sync-assemblykontrollen avviste første oppstart; feilen er bevart. Hele
Sync-modulens administrerte seksjoner er deretter sammenlignet etter
eksplisitt og dokumentert versjonsnormalisering før en eksakt Linux-filpin
ble lagt til. Ingen normalisering brukes på produksjonens hele-filkontroll.
Se NATIVE-COMPATIBILITY.md og NATIVE-4100040-SYNC-MANAGED-SECTIONS-AUDIT.

Buildkravet har dermed faktisk positivt runtime-bevis. Det er ikke full
D7-godkjenning: suffix/multiple ranges, flere codecs, faktiske klienter og
samlet sluttregresjon gjenstår sammen med øvrige åpne D1–D7-krav.

## Suffix-rettelse og konkrete range-bevis, 2026-12-26

Native FileWriter ga to første bytes for bytes=-1 på begge plattformer.
Dette er nå rettet for verifiserte frosne originaler: eksplisitte offsets
beregnes fra snapshotets lengde før native factory fanger Range. Native
conditional-/If-Range-logikk og tilbakekallbar I/O beholdes, og den interne
headeroversettelsen tilbakeføres i både success-/feilforløp. Den native
single-part-politikken for flere områder dokumenteres eksplisitt.

Kandidat CA5237EA3D600A24C4675CD8CD185BA64E42BF0FB4ADCCF88CD1348CBEB5521C
har 254 kontroller på Windows 4.10.1.0, Linux 4.10.1.0 og Linux 4.10.0.40.
Åtte tilfeller på sju innganger og fire aktører gir 224 bevarte range-
responser per kjøring. NativePublishers bevarte originalattest binder
uavhengig bytekontroll til den publiserte originalen. Begge feilende
baseliner er bevart. Windows har også 235 beståtte metadata-/original-/HLS-
regresjoner på samme DLL. Se RANGE-CONTRACT.md og GOAL-*-RANGES-bevisene.
Hele D7 og D er fortsatt åpne; faktisk klientavspilling, flere codecs og
øvrige D1–D7-krav videreføres.
