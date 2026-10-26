# B: fullføring fra main efe4bbc

**Historisk arbeidslogg. B ble lukket 2026-10-26:** se
[gjeldende sluttstatus](FINAL-STATUS.md) og [sluttmanifestet](B-CLOSURE-MANIFEST.json).
Mellomstatus og tidligere blokkeringer nedenfor er bevart som historikk.

Arbeidsgren: `b-closure-20261019`. Egen worktree:
`C:/git/.codex-worktrees/emby-B-closure-20261019`.
Alle prosjekter har egne bin/obj i denne worktreen. Windows-fixturen har
egen serverkopi, programdata og port 18170/18171. Ingen produksjonsressurs
eller gammel B-fixture skal endres. Den gamle B-agentens arbeid beholdes.
Nye native kopier lagres også under den avgrensede oppgavemappen
`D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019`, fordi C-disken har lite
plass. Eksisterende diagnostikk er beholdt. NativeTestLocation/Prepare
avviser fortsatt andre mål og lenkede forfedre. Linux-instansene bruker
det lokale, pinnede `emby/embyserver:4.10.1.0` og separat data; deres HTTP-
port er bare publisert på verts-loopback 18172. Ingen installert server
eller eksisterende container er endret.

## Gjeldende status

Alle 13 Windows-sluttscenarier og Sync-lagringsfeilprøven er ferdige på samme
kandidat: 1 430 beståtte native kontroller. Se [samlet sluttstatus](FINAL-STATUS.md)
og `WINDOWS-FINAL-MANIFEST.json`. Linux live- og varsel-/session-sluttprøver
venter på Docker/WSL. B er derfor fortsatt åpent. Tabellen og arbeidsloggen
under er historiske øyeblikksbilder; sluttrapporten viser samlet gjeldende status.

## Opprinnelige krav og status ved oppstart

| TODO | Krav og nødvendig sluttbevis | Gjeldende status |
|---|---|---|
| B1 | Eiere får egne Sync-jobber, Original og konverterte bytes; fremmed, anonym, manipulert bruker og tilbakekalte generasjoner får avslag ved siste skriver/leser | Åpent |
| B2 | Eierskap ved oppretting, blandede kilder, mutasjoner, jobitem, mål, cloud/folder og fungerende nedlastingsklient | Åpent |
| B3 | Faktisk publisering i ny generasjonsmappe, gammelt mappe-/ID-gjenbruk avvises, ny eier fungerer, Sync etter gjenbruk og restart | Åpent |
| B4 | Varig kilde-/mål-/generasjons-/utdatahistorikk; opprydding uten native jobbposter; ingen sletting av fremmed, lenket eller byttet innhold | Komponent implementert; native integrering og race-bevis gjenstår |
| B5 | Original og flere konverteringsprofiler; sletting under ffmpeg, kansellering, prosessdrap, restart, kontosletting og etterlatte filer | Åpent |
| B6 | OpenToken/Open/MediaInfo/Close bundet til eier, kilde, generasjon og consumer; gamle referanser har rent avslag også etter restart | Åpent |
| B7 | Eieren får fungerende live-bytes via faktisk native provider-/transportkjede; fremmed avvises og aktiv strøm tilbakekalles | Åpent; samordnes med D sin eksisterende kildegrense |
| B8 | Naturlige og kontrollerte varsler, WebSocket og andre session controllers, Sessions, status, køer og fjernstyring har mottakerkontroll og ingen tom aktivitetslekkasje | Åpent |
| B9 | Fungerende DLNA discovery og offentlig SOAP-/ressurskontroll; private kilder er utilgjengelige uten autentisert eier | Åpent |

Den tidligere prototypen er kopiert til `Prototype/` som undersøkelsesgrunnlag,
ikke aktiv produksjonskode. Den stenger private Sync/live-kilder også for eier
og kan derfor ikke alene oppfylle de positive eierkravene. Gamle negative
prøver skal ikke omklassifiseres som fungerende privat transport.

## Første implementeringssteg

`PersonalYouTubeSyncLedger` lagrer konverteringshensikt før filproduksjon,
attesterte utdata, tilbakekalling og varige historiske identiteter. Oppslag og
opprydding trenger ikke GetJob/GetJobItem. Før sletting flyttes utdata til en
unik, journalført karantenesti. Byttede attesterte filer beholdes. Originaler
slettes aldri av denne oppryddingen.

Kontrollerte byteutdata fryses i en midlertidig fil som slettes ved lukking.
Dermed kan Linux-filbytte etter hashkontroll ikke bytte responsbytene.
Tilgangen kontrolleres igjen per lesebit. Ingen HTTP-inngang benytter denne
komponenten ennå; den er ikke et native integrasjonsbevis.

Windows- og Linux-komponentprøver dekker restart, historisk ID-konflikt,
kontroll av kilde-/utdatasti, filbytte, gjenoppretting av karantene, beholdte
andreierfiler, delvis konvertering, manglende/skadet lager og tilbakekalling
etter at lesing er startet. Linux har i tillegg faktiske symlink-prøver.

Videre arbeid: bind native Sync-oppretting, prosessering og siste HTTP-skriver
til komponenten; prøv avbrudd og oppryddingsracer i faktisk Emby. Fullfør
live-/session-/DLNA-grensene og før sluttevidens per rad over. Først etter
samlet regresjon og gjennomgang skal B markeres lukket og integreres på main.

## Kontrollert arbeidsstatus

- Ny baseline mot denne worktreens main-grunnlag fullførte 213 observasjoner
  med 95 faktisk mislykkede assertions (konsolltallet 101 inkluderer seks
  uverifiserte DLNA-rader). Dette gjenskaper B-funnene, ikke nye sluttbevis.
  Baseline og oppryddingsreadback er beholdt i `bin/BASELINE-*`.
- `PROVENANCE-COMPONENT-EVIDENCE.json` binder de nye komponentprøvene til
  kildehashene. Bygg av produksjonsprosjektet består med null feil/advarsler.
- Publisher kopierer nå fra ett åpent håndtak, hasher de kopierte bytene mot
  VideoBuffer-beviset og lagrer varig originalattest før aktivering.
  `PUBLISHER-SOURCE-EVIDENCE.json` dokumenterer 26 native kontroller med
  faktisk kildeattest for to generasjoner og restart. Kjøringen har uttrykkelig
  ikke Sync-bevis. Den tidligere fulltesten stoppet ved en foreldet forventning
  om at rekursiv privat Refresh skulle lykkes; feilen er bevart i bin som
  `REUSE-FIRST-REFRESH-DIAGNOSTIC.json`. Gamle Sync-referanser er fortsatt åpne.
- `Run-Reuse.ps1 -PublicationOnly` er en avgrenset Publisher-regresjon.
  Full `Run-Reuse.ps1` inkluderer Sync og er ikke bestått ennå.
- Windows-fixturen er stoppet og port 18170 er borte. Den siste
  Start-NativeClientFixture-cleanup returnerte før prosessen var helt borte;
  helperen venter nå eksplisitt og bevarer journalen hvis serveren ikke stopper.
  Etterkontroll bekreftet prosessavslutning, men profiltilstand og B-fixture-DLL
  ble liggende. Automatisk verktøypolicy avviste manuell rekursiv sletting.
  Disse dataene ligger fortsatt i den ignorerte, isolerte testmappen og skal
  ikke slettes via andre verktøy for å omgå avslaget. Ingen hovedserver er endret.
- Den eksisterende fixture-mappen er derfor ikke ren for neste test. Bruk en
  ny, selvstendig fixture-kopi for videre integrasjon; ikke overskriv den
  beholdte diagnosetilstanden. Komponentprøvene bruker egne UUID-mapper og
  bekrefter at sine egne midlertidige mapper er borte.

Ingen B-kode er integrert på main, og ingen B-punkter er erklært lukket.

## Native Sync-integrering 2026-10-20

`PersonalYouTubeSyncGate`, `SyncHttp` og `SyncNative` er nå koblet til
produksjonens dispatcher, native utvidelse, SQL-lagring og siste HTTP-skriver.
Eierskap kontrolleres fra autentisering og native jobbdata før metadataversering.
Paging/telling filtreres før native DTO-produksjon. Private filutdata får
attestert, tilbakekallbar leser; originalkilden attesteres ved publisering.

En tidlig prøve viste at de små native repository-wrappere kunne være inlinet:
native Ready ble observert uten en attestert fil. Grensen er derfor lagt på
faktisk InsertOrUpdate og den generiske SQL-leseren, i tillegg til wrapperne.
Konkurrerende Harmony-patcher avvises. Fixture-observatører fjernes fysisk fra
Sync-kjeden ved produksjonsprøver; en deaktivert eksperimentell callback er
ikke et godkjent unntak fra produksjonskontrakten.

`SYNC-WINDOWS-CORE-EVIDENCE.json` dokumenterer 105 beståtte native kontroller:
to eiere, Original/Custom med faktisk FFmpeg, metadata og bytes, administrator/
fremmed/anonym avslag, mål og forfalsket bruker, paging/telling, Range/HEAD,
fremmede mutasjoner og faktisk egen navneoppdatering. Profilsletting tilbakekaller
A sine beholdte referanser. B virker etter faktisk restart. Fjerning av native
jobb-/jobitemposter uten filopprydding etterfølges av proveniensbasert purge,
mens B sin andre jobb fortsatt virker. DLL-hash er lest tilbake før/etter.
Alle fire Sync-oppføringer er til slutt Purged, alle deres utdata er borte,
begge publiserte originaler er borte, og testkontoer/fixture og server er ryddet.

Feilprøvene 001–005 er beholdt i bin. 001 avdekket konkurrerende fixture-patcher;
002 avdekket den inlinede skrivewrappen. 004/005 stoppet i testkode (PowerShell
arrayinnpakking og manglende lokal WaitServer), ikke en bestått sluttkjøring.
105-tallet gjelder den nye, separate 006-kjøringen.

`PROVENANCE-COMPONENT-EVIDENCE.json` er oppdatert: 39 Windows- og 40 Linux-
kontroller, inkludert Linux memfd-seals og Windows delingslås for FFmpeg-input.
`SYNC-NATIVE-CONTRACT-EVIDENCE.json` sammenligner alle 720 native Sync-metoder
på Windows/Linux, med signaturer, instruksjoner, locals og exception handlers.
Bare SQL-strengenes CRLF/LF normaliseres. De eksakte DLL-hashene er tillatt;
en faktisk Linux Sync-kjøring gjenstår. Native syntetiske videokilder og en
syntetisk SupportsSync-klient er ikke en fysisk eller offisiell offline-klient.

Videre: positive øvrige mutasjoner og flere profiler, avbrudd mens FFmpeg går,
kansellering/prosessdrap/kontosletting, safe cleanup-racer og konfigurerte Sync-
stier, faktisk Linux, cloud/folder og faktisk klient. Deretter live/consumer-
proveniens og fungerende transport, varsler/sesjoner og DLNA med positive
offentlige kontroller. Hele B er fortsatt åpent til denne matrisen er fullført.

## B8: kontrollerte og naturlige bibliotekmeldinger 2026-10-20

`EVENT-CONTROLLER-EVIDENCE.json` dokumenterer 25 beståtte native kontroller
og 18 separate payload-kontroller. To faktisk publiserte private videokilder
brukes i blandede meldinger. Begge eiere får egne referanser uten den andres
via både ekte WebSocket og en ikke-WebSocket ISessionController. Dette gjelder
både anonyme meldingsobjekter og native LibraryUpdateInfo. En privat melding
til feil eier gir heller ikke en tom aktivitetsmelding; etterfølgende egen
melding er positiv kontroll. Naturlige, tidsstyrte bibliotekmeldinger leveres
også med egne video-ID-er og uten fremmede video-/rot-/mappe-ID-er i alle
testede bibliotekfelt. En native batch kan slå sammen add og metadata-edit.
Kjøring 017 er sluttbeviset for dette delsettet, ikke for hele B8.

Den nye leveringsbroen erstatter lukkede SendMessageToUserSessions-kall i
ikke-generiske kallermetoder. Den sender gjennom native dispatch med en
midlertidig kopi av sesjonen og mottakerbundne kontrollere som sjekker tilgang
ved faktisk sending. Den opprinnelige sesjonen og dens konkrete kontrollere
endres ikke. Dette unngår å ødelegge native EnsureController<T>/WebSocket-
gjenbruk. En egen kontroll ligger også ved siste WebSocket-tekstsending.
Broen bruker en liten adapter innebygd i samme plugin-DLL; Harmony forblir
2.4.2. Adapteren lastes først etter den eksisterende Harmony-resolveren.

Direkte Harmony-patching av generiske sendemetoder er forkastet. En separat
.NET 8.0.22-reproduksjon med 2.4.2 viser både manglende callbacks på direkte
kall og forskjøvede argumenter/InvalidCastException på reflektive kall.
Reproduksjonen lagrer nå strukturerte observasjoner i ignored bin. En konkret
transpiler på en ikke-generisk kaller virker. Generiske callbacks ga dessuten
upålitelig patch-readback; adapteren har en konkret, ikke-generisk signatur.
Emby sin deserialisering av anonyme payloads mistet readonly-verdiene uten
exception. Disse kopieres nå med objektets faktiske konstruktør og native
deserialisering av hvert parameter, uten å endre det delte originalobjektet.

Feilkjøringer 001–011 beholdes som diagnostikk. 012 besto ti avgrensede
ikke-WebSocket-kontroller. 013 avdekket feil antakelse om at native dispatch
leverer til alle kontrollere: native stopper etter den første vellykkede.
014–016 avdekket for kort ventetid/coalescing og en inspeksjonskontroller som
tok prioritet foran WebSocket. 017 bruker separate reelle sesjoner per
leveringsvei og fjerner inspeksjonskontrolleren før naturlige varsler.

DLL-hash og kildehasher er lagret i evidensen. Installasjonsfilen matcher
bygget. Begge publiserte originalfiler er borte etter cleanup. Kontoer,
fixture, bibliotek og server er kontrollert ryddet; port 18170 lytter ikke.
Main er fortsatt ren på efe4bbc. Ingen nye B-punkter er erklært lukket.

**Gjenstår i B8 før produksjonsinstallering:**

- Broer og kontrakter for admin-, device-, job-, brukerdata- og direkte
  sesjonsmeldinger; åpne generiske videresendere må dekkes fra sine faktiske
  kallere. Nå er bare det beskrevne bibliotek-/user-sessions-delsettet prøvd.
- Verifiser alle endrede native kallerkontrakter og hele patchkjeden,
  inkludert konkurrerende patcher. Dekk nye kallere og sent tilkoblede
  kontrollere uten et ubeskyttet vindu.
- Kontroller nøyaktig aktiv mottaker/klient og fortsatt tilkoblet kontroller
  ved levering; prøv token-/profil-/kontotilbakekalling og kø-/in-flight-racer.
- HTTP Sessions, status/avspillingskøer og fjernstyring, med siste skriver-
  kontroll og positive eier-/offentlige kontroller.
- Globale notifications/activity-sinks og faktisk Linux-levering.
- Gå gjennom eksisterende generiske Sync-hooks mot den observerte runtime-
  feilen; de 105 native Sync-kontrollene er fortsatt konkrete delbevis, men
  metadata om installerte patcher alene beviser ikke en generisk grense.
- Koble inn EventGate i produksjonsinstalleringen først når kravene over
  har reelle sluttbevis, og kjør samlet regresjon før lukking/commit til main.

EventGate er fortsatt bare aktivert av den isolerte B-fixturen. Det er ikke
en ferdig, aktivert produksjonsgrense eller en lukking av B8.

## B8: jobbvarsler og admin-/device-ruter

`JOB-EVENT-EVIDENCE.json` dokumenterer den nye samlede 006-kjøringen: 39
beståtte native kontroller og de eksisterende 18 payload-kontrollene. To eiere
publiserer reelle private kilder, oppretter Original-jobber, mottar native
SyncJobCreated/SyncJobItemReady og laster ned de attesterte originalbytene.
En kontroll sender A sin faktiske jobb mot henholdsvis A og B sin enhet,
med direkte kilde-ID-er fjernet fra meldingen. A mottar metadataene, B gjør
ikke det. En separat syntetisk administratorkonto med ekte brukertoken og
WebSocket mottar native offentlige UI-kontrollmeldinger, uten private
naturlige eller kontrollerte jobbmeldinger i den observerte sekvensen.
Kontrollerte og naturlige bibliotekmeldinger består fortsatt på begge
leveringsveier i samme kjøring.

Broen støtter nå også lukkede kall for admin-, device-, device+admin-,
enkelt-sesjons- og factory-baserte brukerutsendinger. Native UI-only-valg
gjøres på de konkrete opprinnelige WebSocket-kontrollerne før innpakking;
native dispatch og fallback beholdes. Før levering sjekkes også at den
opprinnelige kontrolleren fortsatt er tilkoblet den faktiske sesjonen.
De nye formene har ikke alle selvstendige sluttprøver ennå.

`PersonalYouTubeSyncEvents` kontrollerer jobbens faktiske eier og alle
refererte kilder før navn, mål, stier og fremdrift kan sendes. Jobb-ID-er
behandles derfor ikke som bibliotek-ID-er. Item-varsler slås opp mot den
native foreldrejobben, eller varig proveniens hvis foreldreposten mangler.
Sync sin strenge patchkontroll godtar bare eksakt registrerte EventGate-
transpilere på SyncNotificationEntryPoint/DownloadNotificationScheduledTask;
andre eiere, metoder og callback-er avvises fortsatt. Dette er ikke et
generelt unntak for samtidige patcher i Sync-kjeden.

Jobbprøve 001 stoppet ved native Sync-oppretting mens den nye adapteren ennå
ikke var fullt registrert i patchkontrollen. 002 besto 19 kontroller, 003
besto 21 med feil-device-prøven. 004 stoppet på Users/Me med kontrollnøkkelen;
sluttprøven oppretter og sletter i stedet en egen autentisert administrator.
005 besto jobb-/admin-prøvene, men leste opptakskontrolleren umiddelbart
etter WebSocket. 006 venter avgrenset på den uavhengige leveringsveien og
besto hele matrisen. Ingen av feilkjøringene er omklassifisert som bestått.

Sluttbeviset binder installert DLL til bygget og kildehashene. Begge Sync-
oppføringer er Purged, alle attesterte utdata og begge publiserte originaler
er borte, og også den syntetiske administratoren er slettet. Serveren er
stoppet og port 18170 lytter ikke. Main er fortsatt ren på efe4bbc.

Fortsett med HTTP Sessions/fjernstyring og faktiske tilbakekallings-/køracer,
øvrige brukerdata-/Ready-signaler, alle åpne videresendere, offentlige
positiver for øvrige former, cancellation/restart, global activity/notification,
native Linux, full kaller-/patchkjedevalidering og produksjonsinstallering.
Eksakt credential/device-binding ved ikke-WebSocket-levering og sletting
under aktiv levering er fortsatt ikke sluttbevist. Sync-, live- og DLNA-
kravene i hele B-matrisen består uendret. B8 og hele B er fortsatt åpne.

Diskopprydding av identiske serverkopier fra avsluttede native-events- og
native-job-events-kjøringer ble avvist av automatisk verktøypolicy med bare
«blocked by policy». Ingen filer ble slettet. Kopiene beholdes; avslaget
skal ikke omgås med et annet slettingsverktøy. Den aktive prøven og den
tidligere sperrede gamle diagnosemappen var uttrykkelig utenfor forsøket.

## B8: HTTP-sesjoner, fjernstyring og slettet kilde

`SESSION-HTTP-EVIDENCE.json` dokumenterer 37 beståtte native kontroller ved
første HTTP-grense. `SESSION-REVOCATION-EVIDENCE.json` binder den sterkere
005-kjøringen til eksakt installert DLL og kildehash: 64 native kontroller
og 18 payload-kontroller. Sesjoner med privat avspilling fjernes helt for
fremmede og servernøkler. Eier får egen kø og faktisk Play/Stop-levering.
Forfalsket sesjon, MediaSourceId, ControllingUserId, blandet eierkø og
nøstet fremmed kilde i GeneralCommand avvises før native handling.
En annen bruker kan ikke legges til en sesjon som spiller privat innhold.

Sesjonsrapporter bindes til native ISessionContext.GetSession(IRequest),
ikke en fritt oppgitt DeviceId. AuthorizationInfo.DeviceId er et internt
heltall, og ikke klientens rapporterte enhetsnavn. Den første prøven feilet
på denne forskjellen og beholdes som diagnostikk.

Etter faktisk profilsletting og Retire avvises beholdt kø og ny Play.
Eieren får fortsatt sende Stop og rapportere avsluttet avspilling. Prøve
003 avdekket at native userdata-lagring feiler med SQLite-fremmednøkkel når
elementraden allerede er slettet. En avgrenset, kontrakthashet prefix hopper
bare over denne lagringen for autorisert opprydding av egen historiske kilde;
native øvre opprydding fortsetter. 004 besto de første 53 kontrollene; 005
gjentar med faste kontoidentiteter, offentlig positiv baseline og eksplisitt
native fjernstyringstillatelse. Begge returnerer 204 og bekrefter nøyaktig
én slik utelatt lagring. Alle syv oppryddingskontroller er sanne, originalene
er borte og serveren er stoppet. Feilprøve 003 er ikke omklassifisert.

Dette er fortsatt fixture-aktivert kode. Offentlig formatkompatibilitet,
eksakt credential-binding for øvrige controllere, konto-/tokenendringer,
aktive skrivere, kø-racer og produksjonsinstallering er ikke sluttbevist.
B8 og hele B er fortsatt åpne; ingen B-commit er integrert på main.

## B8: samlet sesjon-/jobb-/WebSocket-regresjon

`SESSION-JOB-WEBSOCKET-EVIDENCE.json` dokumenterer COMBINED-005 med 104
beståtte native kontroller og 18 payload-kontroller. Samme installerte DLL
dekker reelle Original-jobber og nedlasting, naturlige og kontrollerte
WebSocket-/recorder-varsler, ekte administratorkonto, HTTP-sesjoner, køer
og fjernstyring. En uavhengig offentlig fixture-video har positive
avspillings-, metadata- og køkontroller for eier, annen bruker, servernøkkel
og administrator. Private sesjoner fjernes helt for de tre andre aktørene.

COMBINED-004 besto de første 96 kontrollene. 005 legger til factory-ruten:
ingen factory-evaluering eller recorder-levering uten mottakere, nøyaktig
én evaluering for begge eiere og uavhengig privat filtrering på recorder og
WebSocket. Broen tar native mottakersnapshot før factory-kallet, slik at
den beholder native lazy-semantikk. Dette gjelder lukkede, registrerte
kallere; de åpne generiske videresenderne er fortsatt ikke sluttbevist.

Tilbakekallingsbeviset med 64 kontroller er tatt før den påfølgende
factory-rettingen; filene beholder hver sin eksakte DLL-/kildehash og er
ikke fremstilt som én full regresjon av alle B-krav på nyeste kandidat.

Begge syntetiske brukere har eksplisitt aktivert native rett til å styre
andre brukere og delte enheter, med readback før prøvene. Dermed skyldes
ikke private avslag bare Emby sin standardpolicy. COMBINED-002 stoppet på
feil responsfelt i den nye prøvekoden (Body i stedet for Text); 003 avdekket
at native fjernstyringspolicy ikke var aktivert for den offentlige
annenbrukerkontrollen. Begge er bevart som feilkjøringer, ikke grønne bevis.

Utsatt autorisasjon beholder nå brukerens Guid og interne ID som faste
verdier og laster aktuell konto og aktivt token ved ny kontroll. Den holder
ikke på et muterbart User-objekt som opprinnelig identitetsbevis.
Read-only metadataforespørsler arver ikke senderguard for utilsiktede
native sidevarsler mens snapshot-kildesettet bygges. Dette fjerner ikke
behovet for de utestående samtidighets-/credential-prøvene.

Alle syv oppryddingskontroller består. Evidensgeneratoren leser også den
stoppede native library.db skrivebeskyttet og bekrefter at begge private
MediaItems-rader er borte, uavhengig av HTTP-grensene. Sync-proveniens er
Purged og attesterte originaler/utdata er borte. Bygget har null feil og
advarsler. Koden er fortsatt bare aktivert av fixturen; B8 er ikke lukket.

Neste arbeid i B8 inkluderer åpne generiske videresendere, SyncJobsReady,
global activity/notification, formatkompatibilitet og faktisk levering under
token-/kontoendringer og in-flight-racer. De øvrige B1–B9-kravene i tabellen
øverst er uendret åpne og må sluttbevises før integrering på main.

## Native kandidat 0AF462EF (20. oktober)

Den faktiske EncodingJobFactory rekonstruerer MediaSource fra item-ID;
StreamInfo.MediaSource.Path alene bestemte derfor ikke FFmpeg-input.
Sync kontrollerer n? de fire nongeneriske GetPlayackMediaSources-overlastene
under den aktive jobbens WorkScope og leverer den frosne kilden der.
Windows bruker en verifisert, lesel?st fil under jobbens .private-inputs;
DeleteOnClose p? inputh?ndtaket er uforenlig med FFmpegs Windows-leser.
Opprydding bruker ReOpenFile med beholdt filobjektidentitet. Linux bruker
fortsatt forseglet memfd. Native FFmpeg-logger beviser begge faktiske inputer.

- SYNC-LINUX-CORE-EVIDENCE.json: 77 faktiske kontroller, to native
  konverteringer med /proc/<pid>/fd-input, profil- og kontosletting,
  restart, bevarte originaler og purgede konverteringsfiler.
- DOWNLOAD-CLIENT-EVIDENCE.json: 22 kontroller med fungerende egen CLI:
  autentisering, registrering, Original/Custom, Ready, bytes til disk,
  transfer-ACK, faktisk ffprobe og cachelesing med native server stoppet.
  Dette er ikke en p?stand om en offisiell Emby-klient.
- REUSE-SYNC-EVIDENCE.json: 48 observasjoner med faktiske generasjoner,
  Sync, historiske avslag, manuell gammel biblioteksti og restart. En
  native fixtureleser bekrefter registreringen bak HTTP-filtreringen;
  oppryddingen bekrefter at denne manuelle registreringen er fjernet.
- GLOBAL-DLNA-EVIDENCE.json: 38 best?tte native kontroller fra en tidligere
  kandidat, inkludert SSDP, offentlig SOAP/resource-bytes og privat avslag
  med konfigurert DLNA-eier, etter pensjonering og restart. M? regresjonstestes
  samlet p? sluttkandidaten.

Build-Candidate.py registrerer kildesett f?r og etter bygg og avviser endringer
under bygging. De nye sluttbevisene krever samme kilde- og DLL-hasher.
Native avbrudd under aktiv FFmpeg og senere B6?B8 er fortsatt under arbeid.
Ingen av disse delbevisene alene lukker hele B eller godkjenner main-integrasjon.

## Avbrudd under faktisk FFmpeg (20. oktober)

SYNC-INTERRUPTION-EVIDENCE.json binder 36 native kontroller til kandidat
40E7F933. Hver av fem hendelser krever observert aktiv FFmpeg med forseglet
input og riktig jobbutdatasti: jobbkansellering, SIGKILL av hele serveren,
SIGKILL av kun den identifiserte encoderprosessen, profilsletting og
native kontosletting. Alle delvise jobbkataloger purges, originalinputen
bevares, filreferansen avvises og avslaget gjentas etter faktisk restart.
Serverens Preparing-intent er varig ved krasj og gjenkjennes p? neste oppstart.
Den samme kandidaten besto 105 native Windows Sync-kontroller;
SYNC-WINDOWS-CORE-EVIDENCE.json krever n? ogs? faktiske .private-inputs-
referanser i begge FFmpeg-loggene og fire purgede proveniensposter.

Encoderfeil tilbakekaller n? den uferdige jobben selv med aktiv eier. Native
ProcessJobItem har en metadatafase som legitimt forblir Queued; den m? ikke
forveksles med terminal Failed/Cancelled. En mellomkandidat som gjorde det,
feilet og er ikke sluttbevis. Komplette profiler/aktiverte reader-racer og
providertransport er fortsatt egne gjenst?ende krav.

B8: den konservative IL-grafen finner ogs? native generiske hjelpefunksjoner
i ServerEventNotifier, RecordingNotifier og PartyEventNotifier. Nye broer
er lagt i deres nongeneriske produsenters kallsteder, med pinnet wrapper-
og async-state-IL. Native kontroll av disse broene er under kj?ring;
patch-metadata alene regnes ikke som utf?rt leveranse.

## B8: generiske produsenter, historikk og credential-binding

EVENT-FORWARDER-EVIDENCE.json: 114 native + 18 komponentkontroller. Native
brukerpolicy-produsenter og RecordingNotifier.TimerCreated utf?rer faktisk
de eide broene fra nongeneriske kallsteder; eier f?r ProgramId i opptaker
og WebSocket, fremmed f?r ingen privat eller tom opptaksaktivitet.
EVENT-RECEIVER-EVIDENCE.json: 120 native kontroller med eksplisitt binding av
opptakeren til faktisk IRequest/native session/token/enhet. Firebase/Roku/WNS
enrulleres ved native Ensure*-kall innen autentisert request-scope; ukjente
kontrollere uten slikt bevis f?r bare den offentlige payload-projeksjonen.
EVENT-CREDENTIAL-EVIDENCE.json: 128 native + 18 komponentkontroller. Native
autentiseringslager SetInactive tilbakekaller eksakt opptaker- og WebSocket-
token mens konto og session beholdes. En annen faktisk innlogging av samme
konto er fortsatt aktiv og f?r private bytes i meldingen. Den tilbakekalte
mottakeren f?r offentlig kontrollmelding, men ingen privat/tom aktivitet.
En annen kontotoken kan ikke binde den gamle mottakeren via dens DeviceId.
Siste HTTP-transport i native push-kontrollere og flere kontoracer gjenst?r.

GLOBAL-DLNA-EVIDENCE.json er oppdatert: 47 native kontroller p? CF5D57FB.
Fire uttrykkelig opprettede historiske aktivitetsrader beholdes i databasen,
men filtreres ved native sp?rring, med korrekt paging/totalantall. Dette
dekker ItemId og generasjons-ID uten ItemId. Nye private aktiviteter og
varsler undertrykkes, offentlige hendelser og faktisk SSDP/SOAP/ressursbytes
fungerer fortsatt etter pensjonering/restart. Siste HTTP-skriver for
aktivitetsprojeksjonen, sen k?tilbakekalling og samlet regresjon gjenst?r.

## Kopiert mark?r og isolerte native mediefiler

En ny komponentpr?ve reproduserte at en kopiert .private-youtube-sync-owner
kunne f? en innbyttet Preparing-mappe med fremmed fil til ? bli purget.
Dette var en reell feil; provenance-copied-marker-before.json feiler med
forventet assertion. Ledgeren binder n? i tillegg til varig Windows
volum-/128-bit fil-ID eller Linux device/inode via statx. Identiteten
kontrolleres ved attest, ?pning og f?r/etter karantene. En filsystemidentitet
lagres f?r native produsenter f?r begynne. En krasjet oppretting uten
slik identitet gir ingen rett til ? rydde en ukjent mappe.
PROVENANCE-COMPONENT-EVIDENCE.json: 47 Windows og 48 Linux, alle best?tt,
inkludert bevart innbyttet innhold og senere opprydding av originalmappen.
Native container-/serverrestart p? denne endringen er neste beviskrav.

Provider-grensen avgrenser private eksporter til autentiserte appnedlastinger.
Server-side mappe-/cloud-eksport har andre skriver-/slettekjeder og f?r ikke
arve tillatelsen. CheckTarget, native jobb-/jobitemlagring, arbeidere og
MediaSync.SendFile/TryDeleteFile kontrollerer dette ogs? for eldre native jobber.
Faktisk builtin mappeprovider og en kontrollert IServerSyncProvider +
IRemoteSyncProvider testes med offentlige native jobber som positiv kontroll;
ingen leverand?r-cloud eller fysisk app p?st?s pr?vd. Full provider-matrise
er ikke sluttbevis enn?.

En offentlig native mappeeksport fra diagnostikk ga en ekstra video i det
tidligere delte syntetiske mediebiblioteket. Filen er bevart reversibelt
i oppgavens retained-shared-artifacts, uten ? p?st? ubevist kildehash.
Ny Start-NativeClientFixture med eksplisitt testrot bruker n? egen media-
mappe under den roten. Journalen binder oppryddingen til samme fixture og
medierot, slik at ?n testkj?ring ikke forurenser neste skanning.

## Native cache alias regression

SYNC-CACHE-ALIAS-EVIDENCE.json records 154 passing native Windows controls on candidate 7601F768. A manually registered library over a real converted Sync output was indexed, then denied for owner, foreign user, administrator and anonymous caller. Numeric/GUID references stay denied after library deletion and actual restart; supported owner Sync bytes and ordinary public video bytes remain exact. The failing pre-fix native run (013) is preserved. Its list leak was caused by the optimized source inventory omitting internal-cache paths from its candidate set. Cache aliases are now candidates and their identities are retained in the independent classification history. All four native jobs were purged and fixture cleanup passed.

## Frozen input reader and pending activity writer proof

PROVENANCE-COMPONENT-EVIDENCE.json now records 51 Windows and 51 Linux component controls. Windows holds non-delete-sharing handles for every frozen-input directory component until producer completion, preventing ancestor substitution. Independent readers reopen the frozen file object (Windows ReOpenFile / Linux sealed descriptor path under the disposal lock), with independent offsets and denial after disposal. Native FFmpeg/regression evidence for this additional lock remains pending.

The activity HTTP response now freezes its filtered rows, retains query authority/source-version proof, negotiates native serialization, and rechecks exact active credentials and source authority at the final writer. The partial native 016 run passed both paused-writer revocation tests and ordinary public/private DLNA controls, then failed on native DX11 detection during restart. Its 45 passing observations are not a completed-run claim. All synthetic resources from that run were cleaned. A new disposable software-only fixture uses an explicitly marked, hash-pinned test-only no-op for the unrelated native GPU discovery task; hidden native tasks ignore persisted trigger overrides. The current complete-run attempt must still pass before this activity change is promoted.

SyncItemsReady now requires an actually ReadyToTransfer native job owned by the current receiver and targeted to its authenticated device; private jobs additionally require current Ready provenance. The final WebSocket transport resolves its device from the active native authentication row. This source change builds; native positive/negative notification evidence remains pending.

GLOBAL-DLNA-EVIDENCE.json now records the completed native 019 run: 55 passing controls on candidate 65223992. Exact active-token revocation and changed source authority reject an already prepared native activity writer; native XML remains supported. Public/private SSDP/SOAP/resource controls and historical filtering pass after an actual server restart. All synthetic resources were cleaned and the server stopped. This run uses a 384 MiB test heap and the marked, hash-pinned software-only fixture GPU-probe suppression. Both settings and their source are included in evidence; no hardware acceleration claim is made. Queued late notifier/controller transport tests and full production integration remain open.

## Native empty Ready activity

EVENT-READY-EVIDENCE.json records 78 native and 18 outbound component controls on candidate F6B6CA10. Four actual private Original jobs reach native Ready for separate recorder/WebSocket devices. The actual DownloadNotificationScheduledTask performs positive owner delivery through both paths. The private Ready-target extension uses current native job/item status and provenance; receiver and final WebSocket checks bind exact owner/device/credential. A UI administrator without a job, another genuinely authenticated device of the same B account without a job, and a retired A source receive no empty Ready activity while public markers and the remaining B Ready socket work. All four provenance records were purged, private original paths are absent, and fixture cleanup/server shutdown passed. Earlier 001-003 failures are preserved rather than counted as pass; 003 cleanup was completed after removing an unnecessary unscoped Sync API read when the fixture had no recorded Sync jobs.

GLOBAL-DLNA-EVIDENCE.json now records the completed native 020 run: 60 passing controls on candidate F6B6CA10. An actual native queue delivery is paused before the production DeliverNotification check; the formerly public native Video.Path is updated through the real library manager to an attested private source. The resumed production callback increments QueueDrops and the concrete notifier receives zero deliveries. The exact same native source/notifier path had positive public delivery beforehand; original public file bytes are preserved. The prior activity writer, XML, SSDP/SOAP/public-resource and retirement/restart controls still pass. Full fixture cleanup/server shutdown passed. Actual native push-controller transports, Linux native events, B6/B7 and the remaining full regression/production installation are still open.

## Concrete native push transports

EVENT-NATIVE-PUSH-EVIDENCE.json records 37 native and 22 outbound component controls on candidate 8B641539. Actual native EnsureRoku/Firebase/Wns factories enroll the real concrete controllers against the authenticated owner session. Their real async producers and BaseHttpClientManager.SendAsync carry private and public Play references over HTTP to a controlled loopback receiver. Test-only redirects remove credentials; vendor authorization is a fake cached value and no vendor service/physical device is claimed. Immutable recipient payload copies prevent post-filter mutation; Play/Playstate/GeneralCommand/DisplayContent reject inaccessible references atomically rather than emitting empty/partial commands.

Paused native HTTP requests are denied after exact credential revocation (accounts and sessions retained), changed serialized destinations with unchanged current receiver proof, and actual source retirement with the exact controller credential still working against its own native user route. Final native HTTP counters: 18 checked, 7 denied. All private original/native rows are gone after cleanup; the loopback listener and server are stopped. Earlier 001/002 diagnostics are retained as failed/partial, not promoted. Session XML/native format compatibility, Linux native event delivery, B6/B7 and full current-candidate regression/production installation remain open.


## Session JSON/XML wire snapshots (2026-10-21)

`SESSION-FORMAT-EVIDENCE.json` records 128 native controls plus the 22
outbound component controls on candidate
`E31057E12E1AB60494E6EACA8D246D154F301E32F14AB7E07F3C6D83667D3F36`.
The native session model computes NowPlayingItem, PlayState and capability
fields through internal getters. Deserializing directly to that model loses
those values. A frozen wire DTO now preserves the exported fields and lets
the native result factory negotiate JSON/XML. RemoteEndPoint retains the
native JSON string representation so XML does not serialize IPAddress internals.

The successful run contains 24 XML session/queue controls across owners,
foreign users, administrators and server keys, public positives, private
owner positives, source retirement, stale session control denial and native
stop cleanup, as well as real WebSocket/non-WebSocket positives and filtering.
All cleanup flags are true, the native private rows are absent and the
isolated server is stopped. Earlier attempts 001-005 are retained locally
and are not promoted as complete evidence. These exposed the native computed
getter issue, IPAddress XML serialization, the XML test's singleton counting,
and a harness ordering conflict between positive delivery and retirement.
Natural notification positives now run before retirement controls.

This is an isolated native integration snapshot. Production installation,
Linux coverage, remaining in-flight races and B6/B7 still prevent full B closure.


## Current Windows multi-profile native Sync regression (2026-10-21)

`SYNC-MULTIPROFILE-EVIDENCE.json` records 157 successful native controls on
candidate `E31057E12E1AB60494E6EACA8D246D154F301E32F14AB7E07F3C6D83667D3F36`.
Two actual native FFmpeg conversions produce MPEG4 and HEVC respectively,
verified with ffprobe and distinct bytes, alongside two Original jobs. The
durable ledger retains both conversion profiles, all four entries are Purged
at cleanup and the native FFmpeg logs identify frozen private inputs. This
also exercises the new Windows ancestor-directory locks with actual encoders.
The full extended paging/counts, ownership, range/HEAD, cache-alias library,
retirement, restart and native-row-independent cleanup controls pass.

The software-only fixture initially skipped FFmpeg capability and codec
initialization together with the crashing GPU probe. Failed runs 001/002 are
retained and not promoted. The fixture now invokes the actual hash-pinned
FfmpegManager.Initialize and CodecManager.Init with the native software codec
provider only. No codec capability is fabricated and the native converter is
unchanged. Hardware encoding remains outside this fixture's claims. An earlier
H.264 target remuxed the original video; HEVC replaces it so the successful
proof establishes a second video conversion rather than counting a remux.
All cleanup flags are true and the isolated server is stopped.


## Native session final-writer revocation (2026-10-21)

`SESSION-WRITER-RACE-EVIDENCE.json` records 144 successful native controls
and 22 outbound component controls on candidate E31057E12E1AB60494E6EACA8D246D154F301E32F14AB7E07F3C6D83667D3F36.
Four actual registered native StreamWriter responses (Sessions/PlayQueue,
JSON/XML) are paused before the production writer guard. Native SetInactive
revokes their exact credential while retaining its account and session;
an independent token of that account remains usable. All four frozen
responses are denied without private metadata or entity headers. A second
four-writer batch is similarly denied after actual profile/source retirement.
Both batches release without timeout. The full format, ownership, native
WebSocket/non-WebSocket and retirement/stop controls also pass. Cleanup is
complete, native private rows are absent, and the isolated server is stopped.


## Public-to-private session transition at final write (2026-10-21)

A real native reproduction is retained in local SESSION-WRITERS-002.json:
A could read B's public session, four registered JSON/XML Sessions/PlayQueue
writers were paused, and native B playback changed to B-private content.
The old Sessions writer still returned 200. This is not promoted as passing
security evidence. The session gate now remembers every visible native session
and every retained payload reference, including initially public references.
The final writer resolves their current authority instead of limiting its
check to sessions/references that were already private at snapshot creation.

`SESSION-LATE-VISIBILITY-EVIDENCE.json` records the corrected full 154-control
native run plus 22 outbound component controls on candidate
`7464003C04DEC70A600CBC4B2300C2117B3E5134D8509586091F181C366BA34B`.
All four formerly public responses are denied after the transition, alongside
all eight credential/source revocation writer denials and format/remote-control
controls. Cleanup is complete and the isolated server is stopped.

`LIVE-HISTORY-COMPONENT-EVIDENCE.json` separately records 19 Windows and
19 Linux component controls for durable, hash-only classification of native
OpenToken and LiveStreamId references. It covers restart, concurrent instances,
missing required state, corruption, duplicate/unknown identities and token
bounds without persisting raw references. This component is still in Prototype
and does not establish B6/B7 native live access or transport.


## Current Linux native Sync regression (2026-10-21)

`SYNC-LINUX-REGRESSION-EVIDENCE.json` records 77 successful native controls
and two actual sealed-memfd FFmpeg executions on candidate
7464003C04DEC70A600CBC4B2300C2117B3E5134D8509586091F181C366BA34B.
All four provenance entries are Purged, converted outputs are absent and
native directory-identity/restart/provider controls pass. The owned Linux
container is stopped. This is current Sync regression evidence; it does not
claim native Linux event/controller delivery or private live transport.


## First native owner-positive file-backed live transport (2026-10-21)

`LIVE-FILE-TRANSPORT-EVIDENCE.json` records 64 actual native controls on
candidate 4CD99B7D694601C6A7E23464E5512DA2D61C73EF8EDE16DA900F706855579152.
Both owners obtain opaque offers through native PlaybackInfo, open a concrete
provider in the actual native registry, receive native media info and exact
attested video bytes plus byte ranges through the native HTTP file writer,
and close their native consumers. Foreign users, server keys, anonymous calls,
wrong consumers, raw references/case variants and replayed offers are rejected.
Foreign attempts do not consume an owner's valid offer or close its stream.
Both original files retain their hashes after live cleanup. All two live
provenance entries are Purged; final fixture cleanup removes the private source
rows/files and stops the server. No hardware or physical client claim is made.

The supported provider source is a finite local file with publication content
attestation. Before native probe/open continues, the provider stream receives
a frozen input path and sharing is disabled. A hash-pinned native stream-state
postfix detaches that request's push transport while retaining the registered
consumer; native ProcessRequest then selects its ordinary file writer with
its real HEAD/range behavior. The content factory reads the frozen input,
checking credential, owner, generation, consumer, native registration and
ledger authority per bounded read. Probe/construction retains its input handle
until its native task ends, preventing Linux descriptor reuse after revocation.

Earlier native-live-001/002/003 attempts are retained and not promoted: a
synthetic video ID had the wrong length, native PlaySessionId is generated
inside the async method when the caller passes null, and a non-null native
LiveStream selects the push writer even if the provider cannot CopyToAsync.
The successful run fixes these issues and does not replace an unsuccessful
positive with a negative-only result. Native progressive conversion, alternate
lookup routes, public positives, active races, restart and Linux live proofs
still remain before B6/B7 or production installation can be closed.

The current live-reference history component now has 20 passing controls on
each OS, including case-equivalent native references. It remains classification
only, with no authorization granted by history membership.

`LIVE-PUBLIC-CONSUMER-EVIDENCE.json` records 75 native controls on candidate
7F8E0D5924848493D9D05A6F454374E18E988418D11B567C08C21B7990226836.
The normal public native provider and push writer remain usable. Private raw
tokens cannot be paired with a public item ID, and an authenticated owner
cannot substitute a different consumer for bytes, metadata or Close.
Native registry lookup guards cover both raw and unique stream IDs.

`LIVE-RESTART-EVIDENCE.json` records 95 native controls on that candidate,
including an actual isolated server process interruption with a live consumer.
Startup revokes and purges the durable prior lease. Used and unused opaque
offers, raw native offers including case variants, and prior metadata/Close/
HTTP references are denied after restart. A fresh owner discovery/Open returns
the exact original bytes through the actual native transport after restart.
Four live provenance entries are Purged after teardown. Graceful shutdown
already closes its streams; the recovery assertion deliberately uses a
verified owned process interruption. Failed test-driver attempts are retained
without being counted as successful evidence.

`LIVE-ACTIVE-REVOCATION-EVIDENCE.json` records 106 native controls on
FB4C2A1B241F9B95B2EEB6FB8B249C251719D4D305A824C757EF6AE112D5068A.
The concrete native HTTP reader is paused before its next authorization check
after actually delivering 65,536 bytes. Exact native token SetInactive (with
account and session retained), actual profile/source retirement, and native
account deletion each abort the remainder of the HTTP response and deny a new
request. An independent credential of A still opens and reads its source after
the dedicated test token is revoked. B remains usable after A retirement.
Public native live playback still works after both private retirements. All
five derived live entries are Purged. Original B publication removal at terminal
teardown is explicit fixture cleanup through the store/lifecycle; native account
deletion is not claimed to delete the published original source automatically.

`LIVE-NATIVE-TRANSCODING-REGRESSION-EVIDENCE.json` records 93 native controls on
B44DCB5F34A0F35504E2B737D6A26A5FA0B15F6833D73EF14439C324C7837EDB.
Both owners use the actual native progressive GetState/StartFfMpeg pipeline,
with a frozen original input and separately journalled native output directory.
The finite conversion is buffered to successful native FFmpeg exit, frozen,
attested, then returned through the guarded native file-result writer. Native
ffprobe confirms MPEG4 video in the requested dimensions, and delivered bytes
match the output digest. Original live delivery remains usable after conversion.
Both raw native ID case variants are denied through actual audio and HLS routes.
All four original/conversion provenance entries are Purged after teardown.
This supports finite file-backed live conversion, not infinite providers or
private adaptive HLS. Those remain outside the grant and receive no private
transport authority. No B or production-enablement closure is claimed yet.

## Production installation and final native regression, 2026-10-21

The normal plugin entry point now installs Sync, event/controller, session,
global/DLNA and live boundaries. This is no longer fixture-only installation.
`LIVE-PRODUCTION-EVIDENCE.json` and `LIVE-PRODUCTION-RESTART-EVIDENCE.json`
read every outbound boundary back before fixture installation calls and record
95 and 105 actual native controls respectively. `LIVE-CONTRACT-LOSS-EVIDENCE.json`
records 102 controls, including removal/restoration of a concrete native lookup
prefix. Missing/lost live contracts cannot fall through to unguarded native
Open with a forged public item and a private token.

`LIVE-PRODUCTION-REVOCATION-EVIDENCE.json` records 125 native controls, including
retained Open/MediaInfo/Close references before restart after exact token,
profile/source and account revocation. `LIVE-ENCODER-REVOCATION-EVIDENCE.json`
records 100 controls: a real native progressive encoder is observed running
with the frozen input and owned output; its exact credential is revoked;
the HTTP request returns no media; the independently identified OS process
exits; Preparing input/output provenance is purged; the original is preserved;
and an independent A credential still opens and reads. The fixture changes
only the synthetic input's native encoding rate to create the timing window.

`SYNC-STORAGE-FAILURE-EVIDENCE.json` records 241 native controls on candidate
5E0299E7B0C7F9100B7ACD4FD02AB7E35A24498A2615237569F1CFD96334C8A2.
This includes both genuinely missing and corrupt required provenance files
across actual native restarts. Owner, foreign, server-key and anonymous requests
receive no retained Original/converted metadata or bytes while the store is
unavailable. Existing outputs are preserved. Restoring the exact recorded
store and restarting restores the exact owner bytes. The HTTP denial boundary
is installed before Sync initializes, so failed recovery does not remove it.
Live/Sync/session HTTP admission and prepared writers also require current
overall private-reference readiness.

The installed-production event/session regressions record 165 native + 22
component controls (`SESSION-PRODUCTION-EVIDENCE.json`), 158 + 22 for actual
Ready/job dispatch (`READY-PRODUCTION-EVIDENCE.json`), 142 + 22 for credential
and receiver identities (`CREDENTIALS-PRODUCTION-EVIDENCE.json`), 38 + 22 for
actual native Roku/FCM/WNS HTTP controllers (`PUSH-PRODUCTION-EVIDENCE.json`),
and 61 native global/DLNA controls (`GLOBAL-PRODUCTION-EVIDENCE.json`). These
are historical candidate snapshots, superseded per surface by the running
`Run-FinalWindows.ps1` matrix on the stable 5E0299E7 candidate.

Historical activity rows are now inserted/read back through the actual native
repository, with the production creation/read guards left installed. The API
already filters those rows before the fixture's idempotent installation call.
Their raw repository persistence and the absence of new private activity rows
are independently checked after teardown.

All final Windows cases run sequentially in fresh owned roots and record native
cleanup, source hashes and deployed artifact hashes before the next case.
Source media and native encoder threads are bounded in the disposable fixtures.
The final matrix subsequently completed: see FINAL-STATUS.md and the combined
WINDOWS-FINAL-MANIFEST.json.

The Linux live driver is implemented, but Docker/WSL currently fails during
bootstrap with 0xc00000fd. Clean helper restarts and a WSL shutdown were tried;
the only registered WSL distribution is Docker Desktop. No VM/image reset or
system restart was performed. Linux component/native Sync evidence remains
historical evidence; it is not promoted to a new Linux live result. A user
question about restoring the local Docker engine is pending while independent
Windows work continues. B is not declared fully closed on that basis.
