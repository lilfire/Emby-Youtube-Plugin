# D. Video, transport og tilbakekalling

Sluttprøven for D1–D7 er dokumentert i [godkjenningsmatrisen](ACCEPTANCE.md). Den bygger på de opprinnelige kravene i [planen](PLAN.md). Testingen foregikk på isolerte servere. Oppdraget gjelder lokal integrasjon i Git.

## Endringene som ga fungerende transport

Ved statisk video, lyd og nedlasting blir originalen bundet til eier, kildeidentitet og aktiv generasjon. Pluginen kontrollerer SHA-256 fra publisering og fryser det åpne objektet før Emby får tilgang. Ved bytte av sti kan den gamle leseren bare bruke de frosne bytene. Ved tilbakekalling må den stanse. Filbindingene kontrolleres også ved HEAD, betingede forespørsler og direkte filruter.

HLS-spillelister gir referanser for én kilde, én økt og ett bestemt mål. Adaptiv video kodes med nøkkelbilder ved segmentgrensene. Dette løste manglende segmenter fra en åtte sekunder lang film med bare ett opprinnelig nøkkelbilde. HLS med ett MP4-segment krevde i tillegg at Emby kunne bekrefte startfilen etter fullført koding uten en egen ferdigmelding. Pluginen kontrollerer den lukkede spillelisten, hele filsettet og den ferdige prosessen før den bruker denne kontrollen. Den gjenoppretter deretter native kontrollmodus.

En ren lydjobb i fMP4 fikk en egen avgrenset rettelse i den kontrollerte Emby-kommandobyggeren. Begge serverversjoner er prøvd med reelle, dekodede svar. Referanser fra utgåtte profiler, enheter eller legitimasjon avvises. Ved avbrudd holder bakgrunnsoppryddingen filhåndtakene til native arbeid er ferdig. [Klienter og kodere](CLIENTS-AND-PROVIDERS.md) · [Avbrudd](WAIT-AND-CANCELLATION.md)

## Testoppsett og avgrensninger

Testmodulen registrerte syntetiske kilder, observerte faktiske lesere, styrte tidspunktet for noen filbytter og holdt igjen utvalgte publiseringer. TCP-prøvene med mottrykk brukte klienter som lot svarene stå ulest. Tidligere forsøk på Linux blandet sammen to samtidige opptak av eierlåsen. Sluttprøven krever to identifiserte aktive lesere og måler begge før og etter B sine kontroller.

Publiseringsprøven bruker lokal katalog og en generert, lydløs MP4 på 245 570 byte. Testmodulen bytter kun det validerte inngangsargumentet til en lokal fil og aktiverer fil-URL for den isolerte prosessen. Produksjonskoden lager nedlastingskommandoen og utfører nedlasting med yt-dlp, hashing, publisering, oppdatering og sletting. Alle fem nedlastede filer på begge systemer har samme hash som originalen. Det gir en repeterbar prøve av medieinnhold og tilbakekalling. Katalog- og nedlastingstjenester hos Google og YouTube er utenfor denne prøven.

Windows har også en faktisk 8.3-sti i et midlertidig NTFS-oppsett. Linux har direkte TCP fra containerens egen loopback. Avslag og offentlig kontroll er målt på begge systemer. Prøvene av lyd og video bruker syntetiske signaler. [Ruteoversikt](ROUTE-COVERAGE.md) · [Byteområder](RANGE-CONTRACT.md)

## Historikk

Statusnotatet fra hovedmappen 26. desember 2026 er bevart her.

> Etterkontroll 2026-12-26: Nyere arbeid finnes på `d-closure-20261026`
> (HEAD `cd376a4`, 17 commits foran denne main), i
> `G:/git/.codex-worktrees/emby-D-closure-20261026`. Git-pekerne er reparert.
> På den grenen er D5 lukket og seks D-punkter åpne; fire ucommittede
> resultatfiler med 684 beståtte observasjoner er gjenskapt identisk fra
> bevarte testdata. Gjeldende status står i grenens
> `verification/FollowUp/D/Closure/REPORT.md` og `STATUS-REVIEW-20261226.json`.
> Fixture-versjonene er ulike, og Linux-startskriptet har gamle C:-baner.
> Dette er ikke en integrasjon på main, ny native kjøring eller installasjon
> på Lilflix. Listen nedenfor beskriver fortsatt denne main-versjonens status.

### Tidligere delstatus

Målet er hele TODO/D. Dette er en delstatus, ikke en lukking eller en endret
støtteavgrensning. Arbeidet skjer på `d-closure-20261026`, fra main `e716ea1`.
Krav og beviskrav står i [PLAN.md](PLAN.md).

**Aktivt mål 2026-12-26:** Hele D1–D7 skal fullføres uten redusert omfang.
Gjeldende krav-/beviskobling og neste kjøringer står i [ACCEPTANCE.md](ACCEPTANCE.md).
Nye native kjøringer på produksjons-DLL `9DACE051...` har nå 235/239
original-/metadata-/HLS-observasjoner, 105/105 full-refresh-kontroller og
72/72 native metadata-/store-feilkontroller på Windows/Linux. Se
«Nye kjøringer etter gjenopptakelse» nederst. D5 er fortsatt eneste helt
lukkede D-punkt; nye delmatriser lukker ikke automatisk hele D3/D4.

Status gjennomgått 2026-12-26: Seneste kandidat i de fire ucommittede
resultatfilene er `1AD839CFB17B16043589E898C440702A1FCC221E4455174CC27C3F77765B9AED`.
Original-/metadata-/HLS-matrisen har 235 Windows- og 239 Linux-observasjoner;
full refresh har 105 på hver plattform. Alle fire resultatfiler er gjenskapt
identisk fra bevarte fixture-data med de eksisterende kontrollskriptene.
Dette er etterkontroll av historiske kjøringer, ikke nye native kjøringer.
**D5 er lukket; D1–D4 og D6–D7 er fortsatt åpne.** Se slutten av rapporten
og [etterkontrollmanifestet](STATUS-REVIEW-20261226.json).

## Nåværende verifiserte del

En ny native baseline med faktiske NativePublisher-kilder bekreftet audio-
bytes og HLS-referanser til fremmed bruker/servernøkkel. Den historiske
baseline-DLL-en er ikke brukt som bevis for dagens kode.

Statisk video og de tre audio-originalinngangene er nå bundet til originalens
publiseringsattest. Leseren bruker en frosset innfil (Windows låst fil; Linux
forseglet memfd), kontrollerer faktisk token og kilde på nytt per blokk og har
journalført opprydding av egne innfiler. Video holder ikke eierlåsen gjennom
native produsent/klientoverføring. Et avslag under lesing rydder entityheadere
og gir kontrollert avslag, ikke generell 500.

Samme produksjonskandidat
`3478C4E7AA9347634D77830B9B0C8688CBCA9D9B1BA5F209BC57E74227330846`
har 48 verifiserte Windows-observasjoner og 52 Linux-observasjoner i denne
delen. Dette er gjentatte kontroller, ikke 100 unike sikkerhetskrav.

- [Windows](WINDOWS-SOURCE-EVIDENCE.json): seks native statiske video-/audio-
  innganger, eier-/fremmed-/anonym-/servernøkkelkontroller, filbytte før kall,
  etter autorisering og etter innfrysing, faktisk credential-revokering og
  produksjonsprofilsletting mens native leser er pauset, og fungerende B.
- [Linux](LINUX-SOURCE-EVIDENCE.json): samme matrise, pluss faktisk rename
  med endret inode og symlink til B. Private originaler ligger på Linux tmpfs.
  Dette er ikke et bevis for krasjvarighet. Metadata er eksportert fra den
  kjørende prosessens mount namespace før serveren stoppes.

Alle registrerte innfiler er Purged (25 Windows, 28 Linux), private kilder er
bekreftet borte før serverstopp, og de to beståtte kjøringene har verifisert
opprydding. Bevisene inneholder egne kilde-/fixture-/DLL-hasher og bekreftet
uendret kandidat/testskript. Fixture-kroker endrer bare tidspunkt; de leverer
ingen alternativ tilgangsavgjørelse eller byte-leser.

## Fortsatt påvist / gjenstående

Native dynamisk video og universal audio har nå en fungerende, attestert
eiertransport i en senere kandidat. [Windows-filtransport](WINDOWS-FILE-TRANSPORT-EVIDENCE.json)
registrerer 12 observasjoner: eierens faktiske HTTP-resultater dekodes som
MPEG4/AAC og MP3, mens fremmed bruker, anonym og servernøkkel avvises.
Kandidaten er `D41082587C58768892B5D5631184BBA606BF603F313BA0A6DB6CEBBED2CE81F4`.
Samme kjøring gjentar de statiske kildegrensene, har uendret bygg/testskript,
25 statiske og seks filtransport-journalposter Purged, private kilder borte
før stopp og bekreftet native sluttopprydding. Dette beviser ikke ennå
tilbakekalling/racer under konvertering, flere codecs eller klienter/builds.

En senere [Windows-HLS-matrise](WINDOWS-HLS-TRANSPORT-EVIDENCE.json) har 120
verifiserte observasjoner på kandidat
`56C28CB9A94C4291CA6EAD53C2C4210A3F0826602C97F23BA15DEFD172E70368`:

- Tolv ruter med fire aktører: eier får medieinnhold/spilleliste, mens
  fremmed bruker, anonym og servernøkkel avvises uten entityheadere.
- Faktiske HTTP-resultater dekodes som MPEG4/AAC, MP3, HLS H.264/AAC og
  HLS AAC. Lydkjeden følger også neste segment, ikke bare første segment.
- HLS-referanser bindes til faktisk konto/enhet/token, eksakt avledet URL og
  publiseringsattest. Referanser avvises etter eksakt token-revokering.
  Deretter utstedes og avspilles nye referanser med nytt aktivt token før
  separat profilsletting; disse nye referansene avvises etter slettingen.
- De statiske kildegrensene gjentas. Alle 25 statiske og 13 native
  fil-/segmentjournalposter er Purged og deres eide kataloger er borte.
  Private originaler er borte før stopp, og native sluttopprydding er bekreftet.

Matrisen bruker Embys native encoder, spillelistegenerator og HTTP-fabrikk.
Ferdige native segmenter fryses og leses med ny autoritetskontroll per blokk.
HLS-økten holder samme attesterte innfil gjennom flere segmenter; den lukkes
ved tilbakekalling eller to minutters inaktivitet. Nye segmentkall holder
økten aktiv. Denne kjøringen er ikke en langvarig belastningsprøve.

Tidligere HLS-kjøringer beholdes under `bin/`. Sluttverifikasjonen avviste
først oppryddingen: native FileWriter holdt en forhåndsåpnet leser, og andre
segmenter/spillelisten manglet i attestsettet. Kandidaten lukker den erstattede
native leseren og attesterer hele det navnekontrollerte encoder-utdatasettet.
Journalens bevaring av ukjente eller endrede filer er beholdt.

Dette er avgrenset til Windows 4.10.1.0 og de oppgitte rutene. Andre HLS-
innganger (legacy/live/subtitles), fMP4, samtidige segmentforespørsler,
langvarig last og ny Linux-/klient-/build-matrise gjenstår. D1/D2 er ikke
lukket av disse resultatene.

[Native live-regresjon](WINDOWS-LIVE-REGRESSION-EVIDENCE.json) består dessuten
95 kontroller på samme kandidat: virkelige finite filbaserte native providers,
eier/fremmed/raw-/forfalsket referanse, to native MPEG4-konverteringer med
ffprobe-kontroll, fungerende original etter konvertering og eksplisitt Close.
Fire live-journalposter er Purged; private native DB-rader og registrerte
utdata er borte, og sluttopprydding er verifisert. Dette er en avgrenset
regresjonskjøring av B og lukker ikke resten av D eller hele B-matrisen på
D-kandidaten. Ingen av de egne testserverne fra disse beståtte kjøringene
kjører videre.

Samme kandidat `56C28CB9...` består også den tilsvarende
[Linux-HLS-matrisen](LINUX-HLS-TRANSPORT-EVIDENCE.json): 124 observasjoner med
faktisk dekodede HTTP-resultater, flere lydsegmenter, separate credential-/
profilslettingskontroller og Linux rename/inode/symlink. Alle 28 statiske og
13 native transportposter er Purged. Private metadata ble eksportert fra
kjørende tmpfs før stopp; dette er fortsatt ikke et krasjvarighetsbevis.
Containeren er bekreftet stoppet og fjernet etter bevaring av bevis;
Docker-images og volumer er ikke endret av denne oppryddingen.

## Seneste kandidat: flere HLS-innganger og ferdigstilte segmenter

Kandidat `A2AB12573A6F423CFF6F4A6BB177696A920117EE90069191F7DB2D9DB47EABDB`
har [190 Windows-observasjoner](WINDOWS-HLS-FINALIZATION-EVIDENCE.json) og
[194 Linux-observasjoner](LINUX-HLS-FINALIZATION-EVIDENCE.json). Matrisen
dekker 17 ruter med fire aktører, inklusive video-/audio-`live.m3u8`, de
eldre segmentrutene, rå segmentreferanser uten binding og subtitle-rutene
på en kilde som via native metadata er bekreftet uten subtitle-stream.
Et 404 for fraværende undertekster er ikke bevis for subtitle-avspilling.

Video-/audio-live-HLS og legacy-segmenter er faktisk dekodet. Native encoder
og native spillelistegenerator brukes; legacy-leseren åpner bare segmenter
fra generatorens attesterte utdata. Endrede URL-parametere avvises, og nytt
aktivt credential kan ikke gjenbruke gamle credential-bundne referanser.
Nye referanser avspilles før separat produksjonsprofilsletting og avvises
etter slettingen. Alle 48 Windows- og 51 Linux-journalposter er Purged.
En [ny Linux-gjentakelse](LINUX-HLS-FINALIZATION-REPEAT-EVIDENCE.json) består
samme 194 kontroller på uendret kandidat med samme verifiserte opprydding.

Native minimumsventing krevde tre segmenter også etter at en kort fil var
ferdig med færre. For private, endelige kilder venter kandidaten i stedet
avbrytbart på native prosessavslutning, ferdige segmentnavn uten `.tmp` og
samsvar mellom native segmentmetadata og filsettet før innfrysing. Selve
native `OnExited` setter bare `HasExited`; dette flagget alene brukes ikke
som filferdigstillingsbevis. Leseren sjekker også faktisk request-kansellering
før hver blokk og rydder usendte entityheadere ved tilbakekalling.

Før denne strammingen besto Windows 190 kontroller og to Linux-gjentakelser
194 på kandidat `F147C15C...`; én tidligere Linux-kjøring fikk 404 på et
senere live-playlist-kall etter positive kall. Den indre feilgrensen var
ikke fanget i den kjøringen; nøyaktig årsak hevdes ikke bevist. Mislykket
kjøring er bevart under `bin/linux-source-hls-other01`. Timing og langvarig
belastning må fortsatt prøves før D6 lukkes.

Samme seneste kandidat består også
[100 native encoding-/revokeringskontroller](WINDOWS-ENCODING-REVOKE-REGRESSION-EVIDENCE.json)
fra B. Reell native encoder avbrytes ved revokering, andre eiere og offentlig
kontroll beholdes, og fem live-journalposter er Purged. Den tidligere
F147-kandidaten har i tillegg
[95 konverteringskontroller](WINDOWS-LIVE-EXPANDED-REGRESSION-EVIDENCE.json).
Dette er delregresjoner, ikke hele B eller hele D på den nye kandidaten.

Alle øvrige punkter i PLAN/TODO må fortsatt fullføres: native dynamisk/HLS/
universal audio/live-kjede, HEAD/conditional originalkontroll, aktive journal-
og native metadata-/bibliotekracer, korrupt bindingsfil og feilisolasjon,
virkelig SaveForRefresh/NativePublisher ved kanal-/nøkkelendring, maksimal
ventetid og alle avbrudd/TCP-mottrykk/langvarig belastning, codecs, klienter,
suffix/multiple range og flere builds. Ingen TODO-punkter er krysset av.

## Praktisk gjenopptakelse

### Originalsnapshot for metadata og nedlasting

Kandidat `B7ECE06ED793BED8E3D5E85005D9F319EB9BCD044A71CAFAECAADEF639828572`
har [234 Windows-observasjoner](WINDOWS-METADATA-SNAPSHOT-EVIDENCE.json) og
[238 Linux-observasjoner](LINUX-METADATA-SNAPSHOT-EVIDENCE.json). De tidligere
HLS-/kildegrensene gjentas, med nedlastings-API som attende rute og 40 nye
metadata-/validator-kontroller:

- Seks statiske video-/audio-innganger og `Items/{Id}/Download` gir eksakt
  originalinnhold og ETag til eier; samme ETag gir tom 304.
- Seks deklarerte HEAD-innganger gir korrekt originalstørrelse, stabil ETag
  og ingen body. Fremmede conditional-kall gir ikke private entityheadere.
- B-innhold lagt på A sin godkjente filbane avvises før HEAD-/conditional-
  metadata returneres, også når forespørselen har A sin tidligere ETag.
- Alle 59 statiske og 23 native transportposter er Purged på Windows;
  tilsvarende Linux-tall er 62 og 23. Eide kataloger er borte, private
  originaler er borte før stopp og native sluttopprydding er verifisert.

Filmetadata og body bruker samme attestkontrollerte, frosne objekt. ETag
avledes fra eier, samling, generasjon, kildeidentitet og originalens digest.
Native direkte filoverføring deaktiveres for verifiserte private kilder,
slik at den ikke hopper over leserens kontroll ved hver blokk. Snapshotet
eier også alle åpne lesehåndtak og frigjøres ved ferdig/avvist native skriving,
HEAD, 304 og feil. Den native callbacken alene viste seg utilstrekkelig.

Tidligere metadata-kjøringer beholdes under `bin/win-metadata-001..003` og
`bin/linux-source-metadata01`. De besto ikke sluttverifikasjonen av faktisk
lesegrense/opprydding og brukes ikke som bestått bevis. GET-/HEAD-/304-
snapshot-bindingen lukker en del av D3; virkelig VideoBuffer/full refresh,
aktive native racer, feil/recovery, belastning, klienter og builds gjenstår.
Ingen TODO/D-punkter er krysset av.
Samme kandidat består også [100 native encoding-/revokeringskontroller](WINDOWS-METADATA-ENCODING-REGRESSION-EVIDENCE.json)
med fem live-poster Purged og bekreftet native sluttopprydding.

### Virkelig refresh med endring under publisering

Kandidat `97895EF34D188906013A1826B083DB5ED88B1B014350AA6B7064A1C1CC23FFB5`
har [21 verifiserte Windows-kontroller](WINDOWS-REAL-REFRESH-EVIDENCE.json)
fra `bin/win-refresh-006`. Faktisk `PersonalYouTubeJobRuntime` håndterer
MyProfile/SaveForRefresh, ekte yt-dlp/Node/FFmpeg-nedlasting, VideoBuffer og
NativePublisher. Katalogens HTTP-svar er kontrollert; testen dokumenterer
ikke et ekte Google Data API-kall eller samsvar med en ekstern kanaleier.

Fem faktiske buffer-til-publisher-kall omfatter første A/B-publisering og
tre nye A-generasjoner. To A-jobber stoppes med en timing-prefix etter
opprettet native Preparing-rot, før publisher tar eierlåsen. Kanalendring
beholder nøkkelrevisjonen; neste nøkkelendring øker den. Begge endringene
roterer generasjon og avbryter den foregående jobben. Gammel statisk
original avvises straks og etter ny Ready, ny original spiller, fremmed B
avvises, og B samt vanlig native bibliotekinnhold spiller underveis.
Bufferdigest, faktisk fil og publisherens originalattest stemmer overens.

Den virkelige kjeden avdekket også en Windows-feil: CreateProcess avviste
en 265 tegn lang staging-arbeidskatalog (Win32 267). VideoBuffer starter nå
prosessen fra den private rotkatalogen. Absolutte utfilnavn, eier-/generasjons-
og oppgaveisolasjon er beholdt. Den beståtte kjøringen bruker denne lange
staging-hierarkien og verifiserer produksjons- og harnesshasher før/etter.

Etter profilsletting er alle fem native røtter og private medie-/bufferfiler
borte. Fem journalposter beholdes som sperrehistorikk, inkludert to Preparing-
poster; dette er tilsiktet lifecycle-semantikk. Begge profiler er Deleted uten
lagret nøkkel, og native sluttopprydding består. `win-refresh-001..005`
beholdes som ufullførte/feilede forsøk og brukes ikke som bestått bevis.

D3/D5 er fortsatt åpne: virkelig Linux-publisering, gamle avledede transport-
referanser gjennom full refresh og øvrige samtidighets-/F/G-grenser gjenstår.
Ny kandidat har denne målrettede kjøringen; tidligere brede transportmatriser
gjelder de oppgitte tidligere kandidatene. Ingen TODO/D-punkter er krysset av.

### D5: full refresh med avledede transporter på Windows og Linux

Kandidat `781F94211673CF6E7EEF6B5BAD4A49DD871EA58C6F61A7AC1FB9DA865473E33A`
består [105 Windows-kontroller](WINDOWS-REAL-REFRESH-TRANSPORT-EVIDENCE.json)
og [105 Linux-kontroller](LINUX-REAL-REFRESH-TRANSPORT-EVIDENCE.json).
Fem virkelige VideoBuffer/NativePublisher-kall gjentas på hver plattform,
med separate kanal- og nøkkelendringer under faktisk Publishing etter at
native Preparing-rot og journal er opprettet. Katalog-HTTP er kontrollert;
nedlasting, profil-API, kryptering, scheduler, publisering og FFmpeg er ekte.

Både første og siste generasjon leverer faktisk mottatt og dekodet dynamisk
MPEG4/AAC, universal MP3, master-/live-video-HLS og audio-HLS. Samme gamle
kilde-/variant-/segmentreferanser prøves etter kanalbytte, nøkkelbytte og ny
Ready. Alle avvises uten private entityheadere. Kanalbytte beholder nøkkel-
revisjonen, nøkkelbytte øker den, og hver faktisk publisher-buffer har samme
digest som sitt åpne filinnhold. Publisert første original stemmer også med
publisherens attest. B og vanlig native innhold spiller mens A er pauset og
etter siste publisering. Native fremmedtilgang til siste A-original avvises.

Linux bruker eksisterende hashkontrollerte yt-dlp/Node/FFmpeg/ffprobe-verktøy
fra J-fixturen. Wrapperne angir imagets loader/biblioteksti; de erstatter ikke
nedlasting eller mediebytes. Originaler og privat tilstand er på ekte tmpfs;
tilstanden eksporteres via den kjørende containerens mount før stopp og
filhashene verifiseres etterpå. Det er ingen ny crash-durabilitetspåstand.
Begge kjøringer fjerner alle fem native røtter og private media-/bufferfiler,
beholder journalhistorikk og består native sluttopprydding. Linux-containeren
er fjernet etter kontroll av identitet, avsluttet status og bevart eksport.

Dette lukker D5s konkrete SaveForRefresh-/publiseringskrav. Egne F/G-krav
til forsinket katalog, kontoendringer, kvote, feilfaser og restore er fortsatt
selvstendige. D1–D4 og D6–D7 forblir åpne: full rute-/provider-/optionsmatrise,
aktive kilde-/parent-/bibliotekracer og feilisolasjon, låse-/TCP-/belastnings-
grenser og faktiske klienter/ranges/codecs/flere builds gjenstår.

### D6: avgrenset og kansellerbar venting på eierlåsen

Kandidat `80673B202E1B049B7FEAFBFC68C1C733C48129DF7C783BE0E3C82CC0B5C65506`
har [19 Windows-komponentkontroller](WINDOWS-OWNER-WAIT-COMPONENT-EVIDENCE.json),
[16 native Windows-kontroller](WINDOWS-OWNER-WAIT-EVIDENCE.json) og
[16 native Linux-kontroller](LINUX-OWNER-WAIT-EVIDENCE.json).
Alle består, med den faktiske 30-sekundersgrensen uten forkortet testverdi.

Alle innganger til TransferLease begrenser nå venting til 30 sekunder.
Et større ønsket intervall klemmes til grensen; negativ/uendelig venting
avvises. Native forespørsler og skriverkroker bruker request-/skrivertoken.
Profilbody, ventende Save/Delete, jobbenes ReadActive, oppretting, publisering,
policyoppdatering og cleanup viderefører kansellering. SaveForRefresh og den
kansellerbare API-inngangen deler samme SaveCore med replacePublished=true.
En kansellert eller tidsutløpt venting endrer ikke profilen og varsler ingen
ny jobb. HTTP-mutasjon returnerer 503/ProfileBusy ved ventetimeout.

I native køtesten holder en eksplisitt fixture-adapter den virkelige A-låsen.
Dette er ikke en simulering av native skriving og ikke bevis for TCP-mottrykk
under mediebody. Et ekte TCP-reset av en køet profilsletting fjerner ventingen
på omtrent 15 ms på Windows og 32 ms på Linux; den opprinnelige holderen blir
stående. Neste, uavbrutte sletting returnerer 503 etter henholdsvis 30,04 og
30,01 sekunder. Profilen er uendret etter begge forsøk. B får private mediesvar
og lagrer profil, og vanlig bibliotekinnhold er byte-identisk mens A er låst.
Et nytt forsøk med samme forventede revisjon lykkes etter frigjøring.

Komponenttesten holder en ufullført syntetisk native Task gjennom hele
ventefristen. Den kontrollerer at timeout ikke frigjør den aktive operasjonens
lås, at også en forespurt times venting stopper etter 30 sekunder, og at
kansellering/timeout ikke etterlater køposter eller skjulte senere mutasjoner.
Grensen gjelder opptak til eierlåsen, ikke maksimal levetid for native arbeid
som allerede har låsen eller total HTTP-/disk-/monitorventing.

Samme kandidat består [105 Linux-regresjonskontroller](LINUX-OWNER-WAIT-REFRESH-REGRESSION-EVIDENCE.json)
for hele den ekte refresh-/transportkjeden fra D5. Begge nye containere er
stoppet og fjernet etter bevart/verifisert tmpfs-eksport og native opprydding.

Den første brede PersonalYouTubeStore-komponentkjøringen stoppet
etter 141 kontroller i PublicationJournalChecks, som forventer unntak fra
DeniedRegisteredIds ved manglende journal. Gjeldende, uendrede journalmodul
bruker en fallback-snapshot/klassifikasjon i dette tilfellet. Råresultatet er
bevart i `bin/lease-broad-suite-before.json` og brukes ikke som bestått bevis.
Testkontrakten er avklart i den senere komponentregresjonen nedenfor;
faktisk native feilisolasjon/recovery hører fortsatt til D4.

D6 forblir åpen for virkelig native body-mottrykk, andre avbruddsforløp,
langvarig belastning og øvrige låse-/kilde-/I/O-grenser. D5 er fortsatt det
eneste helt lukkede TODO/D-punktet.

### D6: faktisk TCP-mottrykk og fem minutters native belastning

Kandidat `9D9E7D521B34E8E050E5CF346742CCE095590A4A16549977A7E3B0F44EF476A4`
består [320 Linux-kontroller](LINUX-NATIVE-BACKPRESSURE-EVIDENCE.json) i
`bin/linux-source-pressure04`. Produksjonskildene er uendret fra forrige
eierkø-kandidat; DLL-hashen følger dette bygget. Publiseringen bruker faktisk
NativePublisher med en syntetisk buffer, ikke ekte YouTube-nedlasting i denne
matrisen. Originalen er en gyldig syntetisk MP4 med nullpadding til 64 MiB.
Originalattest, frysing, native fabrikk/skriver og TCP-overføring er ekte.

En observer uten pause-/resultaterstatning leser produksjonsleserens faktiske
byteposisjon. Klienten leser bare headere og 128 kontrollerte bytes før den
slutter å lese. Stabil ufullført posisjon og fortsatt Ready-binding bekrefter
mottrykk. Video, audio og nedlastings-API prøves med faktisk socket-shutdown
eller reset. Alle tre frigjør bindingene på omtrent 0,10–0,12 sekunder.

Deaktivering, tokenrevokering og profilsletting prøves mens en body er
ufullført og klienten ikke leser. Endringene fullfører på 13–44 ms i denne
kjøringen. Når klienten deretter leser videre, avsluttes bodyen etter en
byte-identisk originalprefix, under målt leseposisjon pluss én 64 KiB-blokk.
Semantikken er tilbakekalling ved neste kontrollerte lesing: allerede
godkjente/leste bytes i native-/nettverksbuffere kan fortsatt tømmes ut.
Den opprinnelige 200/Content-Length-headeren var sendt før tilbakekalling og
kan ikke trekkes tilbake. Nye kall etter sletting avvises. Ny innlogging etter
reaktivering og tokenrevokering gir igjen eksakt 1 MiB native 206-range.

To parallelle klienter avbryter 73 overføringer hver i 303,7 sekunder.
Underveis er private B-svar og vanlig bibliotekinnhold byte-identiske, og B
kan lagre profil uten å vente på A. Alle 253 frosne bindinger blir Purged,
deres kataloger er borte, og begge publiserte private originaler er fjernet
før serverstopp.
Tmpfs-eksport, kilde-/DLL-hasher og native sluttopprydding er verifisert.
Alle fire task-eide pressure-containere er stoppet og fjernet etter bevart
eksport. Volumer og andre tjenester er ikke endret.

`pressure01` stoppet i kontrollen etter reaktivering; `pressure02` er en kort
gjennomkjøring uten belastning. `pressure03` fullførte 150 avbrudd, men er
erstattet som sluttbevis av `pressure04`, som også krever fortsatt Ready-
binding før klienthandling. De eldre råresultatene beholdes under bin.
Denne matrisen er avgrenset til native statiske video-/audio-/download-bodyer.
Windows-mottrykk, dynamisk/HLS/provider-avbrudd og andre native låse-/I/O-
grenser gjenstår. D6 er fortsatt åpen.

### Komponentregresjon og journalens sperrekontrakt

Hele [Windows-komponentpakken består 227 kontroller](WINDOWS-STORE-COMPONENT-REGRESSION-EVIDENCE.json),
inkludert den virkelige 30-sekunders eierkøen. Den eldre journaltesten krevde
unntak, men produksjonskoden har allerede en uavhengig klassifikasjon som
fallback. Testen kontrollerer nå den faktiske kontrakten: manglende/korrupt
felles journal sperrer registrerte private identiteter for både A og B,
sperrer ukjente kilder under privat mediarot, og lar vanlig kildeklassifikasjon
være Unknown uten å gi privat eiertillatelse. Oppretting kan ikke rekonstruere
en manglende journal. Matchende gjenoppretting beholder gammel A-sperre og
gir B positiv kontroll igjen. Ingen produksjonsregel er svekket for å gjøre
testen grønn. Dette er komponentbevis; D4s native racer, berørte samlinger
og full recovery er fortsatt åpne.

### Windows-mottrykk og kortvarige filkonflikter

Kandidat `E6414005A4B531EFDA1A5689DB8887ABE1722EB86097B1EE844A4BC8FC6A9187`
består [320 Windows-kontroller](WINDOWS-NATIVE-BACKPRESSURE-EVIDENCE.json)
og [320 Linux-regresjonskontroller](LINUX-SHARING-BACKPRESSURE-REGRESSION-EVIDENCE.json).
Windows gjennomfører 122 avbrutte overføringer på 301,2 sekunder; Linux
gjennomfører 146 på 304,3 sekunder. Begge prøver faktisk 64 MiB-mottrykk på
video/audio/download, fortsatt Ready-binding, shutdown/reset, konto-/token-/
profiltilbakekalling, eksakte B-/offentlige bytes og uavhengig B-profilskriving.
Alle 229 Windows-bindinger og alle Linux-bindinger blir Purged; eide
kataloger og publiserte private originaler er borte før native sluttstopp.

Windows-prøven avdekket en faktisk tilgjengelighetsfeil: et kortvarig
lesehåndtak uten DELETE-sharing kan gi ACCESS_DENIED (Win32 5) ved bytte av
proveniensfilen. Native forsøk 03 etterlot blant annet en Purging-post etter
fjernet katalog og en Preparing-post uten ferdig katalogidentitet; B-kontrollen
feilet. En separat komponentprøve reproduserte feilen deterministisk.

SyncLedger prøver nå det samme kontrollerte filbyttet igjen i maksimalt ett
sekund for aktuelle Windows access-/sharing-/lock-konflikter. Det verifiserte
temporærinnholdet beholdes; målet slettes ikke først og rettigheter endres
ikke. Lenker kontrolleres på nytt før hvert forsøk, og skrivebeskyttede mål
avvises uten retry. Varige konflikter feiler fortsatt. Dette gir ingen ny
crash-atomisitetsgaranti for paret av data- og integritetsfil.

Den beståtte native Windows-kjøringen håndterte 27 slike konflikter, uten
retry-timeout. [57 provenienskontroller](WINDOWS-LEDGER-SHARING-EVIDENCE.json)
dekker både den tidligere feilende leselåsen, kortvarig lås som frigjøres,
varig lås som stanser ved ettsekundsgrensen, uendret skrivebeskyttelse og de
tidligere innholds-/eierskaps-/katalogprøvene. Den brede
[227-kontrollers komponentregresjonen](WINDOWS-SHARING-STORE-REGRESSION-EVIDENCE.json)
består også på samme kandidat.

Testobserveren bruker nå Windows-håndtak med READ/WRITE/DELETE-sharing og
en begrenset leseretry ved selve atomiske navnebyttet. Det hindrer at en
veloppdragen statusleser blokkerer produsenten; den separate komponentprøven
beholder bevisst et blokkerende håndtak for å prøve produksjonsrettelsen.
Windows-forsøk 01–04 beholdes som feilede/korte forsøk, ikke som sluttbevis.
05 er bestått. Ny Windows-testrot ligger på D: fordi C: har lite ledig plass;
kun det eksplisitte `d-closure-pressure-20261027-<nummer>`-området godtas.
Eksisterende `native-main-live-002` og port 8096 er ikke endret.

D6 forblir åpen for dynamiske/HLS-/provider-avbrudd og øvrige native låse-/
I/O-grenser. D5 er fortsatt eneste helt lukkede TODO/D-punkt.

Binær- og serverdata ligger under `Closure/bin/` og nye Windows-prøver under
`D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019/d-closure-pressure-20261027-*`;
rå auth-/profildata er ikke
lagt i Git. Alle bygg og avhengigheter bruker denne worktreens egne bin/obj.
Windows-port er 18180/18181, Linux-port 18182. Serveren som allerede finnes på
8096 er urørt. Main og Lilflix er ikke endret av dette pågående D-arbeidet.

Startskript: `Run-Baseline.ps1 -Fixture <ny-fixture> -SourceBoundaries` og
`Run-Linux.ps1 -Suffix <unik-verdi>`. Bygg produksjon, PersonalChannels,
EmbyFixture og `Closure/Fixture/Fixture.csproj` før ny kjøring. Kopier aldri
en ny DLL inn i en aktiv fixture. `Record-SourceEvidence.py` verifiserer den
avgrensede delmatrisen og markerer fortsatt D som åpent.

## Windows: avledede overføringer under mottrykk, 2026-10-27

Kandidat `B062F2669845175DB1C68174A4294CD1FDD2199DD6BD7B82C896414BCA493642`
er prøvd med faktisk native dynamisk MPEG4/AAC, universal PCM/WAV og både
adaptive og legacy HLS. [Samlet delbevis](WINDOWS-DERIVED-BACKPRESSURE-EVIDENCE.json)
bevarer de opprinnelige resultatene, kilde-/DLL-hashene og avgrensningen av
hvilke delprøver som består. [227 komponentkontroller](WINDOWS-DERIVED-STORE-REGRESSION-EVIDENCE.json)
består på samme kandidat. Ingen nye TODO/D-punkter er krysset av.

Stor dynamisk respons feilet tidligere etter 64 KiB–18 MiB, selv med gyldig
eier, kilde, lease og ferdig konvertering. Global native kildeversjon var
endret av andre metadataoppdateringer. Frame.Allowed revaliderer nå den
konkrete kilden, eieren og leasen mot en stabil native versjon og uendret
myndighetsinnhold, fremfor å forkaste enhver global versjonsendring. Den
begrensede revalideringssløyfen venter høyst 250 ms på en rolig native versjon;
dette er ikke en generell timeout på underliggende native I/O.

Windows 06 leverte og dekodet hele den dynamiske responsen på 75 098 424 bytes
etter en faktisk metadataendring i en annen kilde under overføringen. Fremmed
bruker og servernøkkel ble avvist. Den observerte leseren stoppet før EOF ved
ekte TCP-mottrykk; RST frigjorde konvertering og kilde. B beholdt eksakte bytes,
vanlig bibliotek beholdt eksakte bytes, og B kunne lagre profil mens A ikke
leste. Hele 06-matrisen var likevel **ikke bestått**: den etterfølgende WAV-
responsen på 2,3 MB var mindre enn testens opprinnelige størrelsesgrense.
Bare den komplette dynamiske delprøven brukes som positivt bevis fra 06.

Windows 08 består alle 33 kontroller for universal audio og de to HLS-
variantene. En ekte 60-sekunders lydkilde ga 11 522 126 WAV-bytes; native HLS
ga segmenter på 9 650 040 bytes. Mottatte bytes ble både probet og dekodet.
Alle tre transportene hadde målt leserstopp før EOF med Ready-utdata, beholdt
B-/offentlig kontroll og håndterte klientavbrudd. HLS-referansene kunne brukes
på nytt av eieren etter avbruddet. Størrelse alene teller ikke som mottrykk.

Windows 09 og 10 består tolv kontroller hver for profilsletting under aktiv
henholdsvis HLS- og dynamisk overføring. Bare den allerede autoriserte,
eksakte native byteprefiksen ble mottatt; overføringen sluttet før EOF, nye
private forespørsler ble avvist, og B/offentlig kontroll fortsatte å virke.
Alle fire bevarte testmiljøer har Purged-bindinger uten gjenstående avledede
kataloger samt bekreftet opprydding av testbrukere, biblioteker og server.
Den eksisterende serveren på 8096 ble ikke endret.

Testens administrator og eier bruker forskjellige native enhets-ID-er.
Forsøk 04/05 gjenbrukte samme ID og kunne selv ugyldiggjøre eiersesjonen ved
administrativ polling; de brukes ikke som bevis for en produksjonsfeil.
Forsøk 01–03 og 07 beholdes også separat. Nye testdata ligger under de
avgrensede `d-closure-derived-20261027-*`-røttene på D:.

D2 og D6 forblir åpne: dette er Windows-bevis for endelige filbaserte native
transportforløp. Linux-mottrykk for avledede transporter, hele provider-/I/O-
matrisen, øvrige kilde-/parentracer og resten av D må fortsatt fullføres.

## Native HEAD/OPTIONS og Linux-oppsett, 2026-10-27

[Windows-matrisen](WINDOWS-HEAD-OPTIONS-EVIDENCE.json) består på kandidat
`2B819B5736AFD2B4D020C7E6A9D8290A20A15EFE306DEA012B7636CF7D3D1D51`:
167 observasjoner, med 104 HEAD/OPTIONS-kontroller på 13 konkrete
rute-/queryvarianter for eier, fremmed bruker, anonym og servernøkkel.
GET-matrisen har 52 observasjoner uten fremmed utlevering; fire faktiske
dynamiske/universal GET-responser ble probet og dekodet. HEAD-avslag har
ingen medieheadere, alle prøvde OPTIONS-svar er tomme, og fire finite HEAD-
forløp opprettet og ryddet begge midlertidige ledgerposter før svaret var ferdig.
Native brukere, bibliotek, privat innhold og testserver er bekreftet ryddet.
[227 komponentkontroller](WINDOWS-HEAD-STORE-REGRESSION-EVIDENCE.json) består
også på denne kandidaten.

Matrisen fant to reelle kompatibilitetsfeil: dynamisk video og HLS-master
returnerte 404 til eier på HEAD, mens vanlig native innhold ga 200. Native
progressiv HEAD lager et tomt metadataresultat uten å starte FFmpeg; vår
fullføring krevde likevel en ferdig konvertering. Native master-HEAD har
tilsvarende ingen spilleliste å omskrive. Begge tomme resultatformene er nå
håndtert uttrykkelig. Kilde-/eier-/generasjonskontrollen beholdes gjennom
den siste metadata-writeren, og master-HEAD utsteder ingen HLS-referanser.
Den midlertidige finite HEAD-leasen lukkes straks. Ordinære GET-kall følger
fortsatt full konverterings-/attestasjonskjede. Native dynamisk HEAD beholder
native estimert Content-Length; dette er ikke bevis for eksakt konvertert
GET-lengde eller ferdig D7-kompatibilitet.

Windows-forsøk 01 og 03 bevarer den opprinnelige dynamiske HEAD-feilen;
04 bevarer den etterfølgende HLS-master-HEAD-feilen. 02 stoppet i oppsettet
med FFmpeg-minnefeil og brukes ikke som transportbevis. 05 er den komplette
beståtte matrisen. Nye Windows-røtter ligger på D: i det avgrensede
`d-closure-verbs-20261027-*`-området fordi C: har lite ledig plass.

Linux-versjonen av mottrykkstesten er implementert med samme probe,
containerkontroll, faktisk dekoding og eksport av tmpfs-ledger før stopp.
[Oppsettstatusen](LINUX-DERIVED-SETUP-STATUS.json) er uttrykkelig **ikke
bestått native transportbevis**: Docker pull ga gjentatt unexpected EOF,
og lokal import ga HTTP 502 mens motoren gjentatte ganger startet WSL på nytt.
`Fetch-NativeImage.py` hentet det samme offentlige linux/amd64-imaget via
vertsmaskinen og verifiserte alle seks registerdigester samt ukomprimerte
lagdigester. Den ferdige docker-load-arkivfilen er bevart på D:; ingen binær
imagefil eller autentiseringsopplysning er lagt i Git. Importfeilen besto
etter én Docker Desktop-omstart. Ingen testcontainer ble opprettet.

Windows viste samtidig lavt ledig commit-minne, PowerShell-feil 0x800705AF
og en FFmpeg-allokeringsfeil. Den tomme Docker-motoren og inaktive
byggservere ble stoppet for å redusere ressursbruken. Dette beviser ikke
en bestemt rotårsak til Docker-feilen. Andre apper, volumer og server
på 8096 ble ikke endret. D1, D2 og D6 er fortsatt åpne for sine bredere
rute-/provider-/plattformkrav; D5 er fortsatt eneste helt lukkede D-punkt.

## Utstedte HLS-referanser: faktiske HEAD-bytes, 2026-10-27

[149 native observasjoner](WINDOWS-HLS-HEAD-OPTIONS-EVIDENCE.json) består på
samme produksjonskandidat som HEAD/OPTIONS-matrisen ovenfor. Dette utvider
beviset til adaptive og legacy video-/audio-HLS: seks mottatte segmenter er
probet og dekodet, 64 HEAD/OPTIONS-kontroller dekker utstedte barnehenvisninger
for fire aktører, og 24 GET/HEAD/OPTIONS-kontroller avviser gamle referanser
etter faktisk profilsletting. B beholder eksakte private bytes, og vanlig
bibliotek beholder eksakte bytes etter slettingen. Private video-/live-ledgere
er Purged, avledede kataloger er borte, og testserveren er stoppet.

HEAD leses nå direkte fra TCP til EOF med en begrenset kroppsfanger: vanlige
HTTP-klientbiblioteker ville skjult en eventuell ugyldig HEAD-kropp. De tre
deklarerte hls1-segment-HEAD-svarene har eksakt segmentlengde og ingen bytes
etter headerne. Fremmede/anonyme/servernøkkel-HEAD-svar har ingen mediaheadere
eller wire-kropp. Native legacy-/variant-ruter har ikke deklarert HEAD i
denne builden; deres 404/405 teller bare som sikker native metodehåndtering,
ikke som positiv HEAD-støtte. OPTIONS-svarene er tomme.

Forsøk 06 feilet med FfRunException under native HLS-produksjon og inneholder
OutOfMemoryException i serverloggen; det brukes ikke som støttebevis. 07
består den isolerte HLS-matrisen, og 08 gjentar den med direkte TCP-måling av
HEAD. Oppsettet bruker native EncodingThreadCount=2, lest tilbake etter lagring,
og gjentar ikke den separate 13-ruters matrisen i samme ressursbegrensede prosess.
Ingen produksjonskode er endret i denne utvidelsen. Øvrige alternative
innganger, full provider-/I/O-matrise og resterende D-krav er fortsatt åpne.

## Linux-imaget: bevart feil og ny snapshotkjede

Etter at ledig commit-minne økte, lyktes Docker-importen av det verifiserte
arkivet. [Importresultatet](LINUX-IMAGE-IMPORT-EVIDENCE.json) bevarer også den
etterfølgende feilen: rootfs-metadatadigester stemte, men den installerte
`/bin/[` var 0 bytes mot 1 239 304 bytes i det verifiserte leverandørlaget.
`mkdir` feilet derfor med exec format error. Native02 startet serveren, men
opprettet ingen testbrukere/biblioteker og kjørte ingen transportprobe.
Containeren var stoppet og tom før den og det ubrukte testimaget ble fjernet;
vertsdata og diagnostikk er bevart. En ny vanlig pull beholdt utility-feilen.
Rootfs-metadatadigester alene brukes derfor ikke som bevis for korrekte
installerte filer.

`Repack-NativeImage.py` verifiserer de originale registry-/diff-digestene og
legger 10 KiB nullpadding etter den første tarfilen. Den kontrollerer at hele
den originale filen er en identisk prefiks og at tillegget bare består av
nuller. Dette endrer snapshotkjeden uten å endre noen leverandørfil eller
filmetadata. Testtaggen er `codex-emby-d-verified:4.10.1.0`, ikke den ordinære
release-taggen. [Ny utpakkingskontroll](LINUX-FRESH-UNPACK-EVIDENCE.json) viser
at seks installerte BusyBox-verktøy nå har eksakt SHA-256 fra den originale
registry-filen, og `/bin/true` kjører. Dette er image-/oppsettbevis, ikke en
påstand om bestått transportmatrise eller en fastslått årsak til den gamle
snapshotfeilen.

Linux-testene godtar denne særskilte testtaggen bare med kontrollert repack-
bevis og eksakt forventet rootfs-kjede. Nye fixture-røtter er avgrenset til
`D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019/d-closure-linux-derived-20261027-*`
for å bevare plass på C:. Native03 received and decoded the dynamic body, then failed the original
eight-second TCP plateau observation deadline. During teardown, a Windows
Docker exec client hung after its server-side exec had finished. Direct
native HTTP remained healthy. Cleanup and private tmpfs export later
completed through the Linux Docker CLI. Native03 is not a passing matrix.

## Recovery after host restart

[Interruption evidence](LINUX-DERIVED-INTERRUPTION-EVIDENCE.json) records
native04: the host last booted at 2026-10-27 16:42:23 Europe/Oslo. The test
process no longer exists, its container has exited with code 255, and no
terminal result or private tmpfs export exists. Five received media files
are retained with size and SHA-256. They do not prove completed decoding,
TCP controls or cleanup. The interrupted fixture is never reused.

Test tools can use the installed Docker distribution's unchanged,
hash-verified Linux CLI through WSL against the same local daemon. A local
Git-ignored control file binds the binary hash and daemon PID; the PID is
checked before use. Windows paths are translated only for bind mount
arguments and inspection validation. WSL --exec passes shell characters
literally. Global Docker configuration is unchanged. Control/export calls
have finite observation deadlines; these are not production I/O bounds.

The Linux probe now allows up to 60 seconds to observe the same Ready
reader plateau before EOF, retaining position samples. Actual stalled
reader and exact received-prefix requirements remain. Windows retains its
eight-second observation deadline. Each observation is written atomically;
Completed remains false until scenario and cleanup verification finishes.
An interrupted checkpoint is never accepted as a passing matrix.

Native07 completed with 45 passing observations and verified native cleanup.
See the finite-derived abort evidence below. D5 remains the only closed D
item; six remain open.

[Native03 cleanup evidence](LINUX-NATIVE03-CLEANUP-EVIDENCE.json) verifies
14 retained export files and all three native cleanup conditions before
removing only that stopped test container. Volumes and other services are
preserved. This cleanup does not turn its failed matrix into a pass.

## Current Windows native live-provider regression

[125 actual native controls](WINDOWS-LIVE-REVOCATION-REGRESSION-EVIDENCE.json)
pass on the current 2B819B57 candidate. The existing live-provider suite
rechecks owner discovery/open/bytes/close, foreign and forged references,
and selected revocation through real native file-backed providers. All
six native cleanup conditions pass and production sources still match
the build manifest. This covers finite file-backed providers; infinite
providers and the remaining full D matrices are still open.

## Remaining raw file route: confirmed disclosure

[Pre-fix observations](RAW-FILE-DISCLOSURE-BASELINE.json) on the current
candidate show native GET /Items/File disclosing the exact private original
and a synthetic subtitle sidecar inside its Publisher-created private root
to a foreign user, server key and anonymous caller: six actual disclosures.
Public subtitle-file controls also return exact bytes. The route receives
a filesystem path in Id, unlike the numeric item-reference routes. Its
native handler bypasses normal item lookup for subtitle paths and currently
has no service-reference guard. No passing D1 claim is made.

The source matrix stopped during retirement because the synthetic extra
sidecar remained in the immutable publication directory. Outer native
fixture cleanup completed all six conditions. The baseline retains this
failure explicitly. The probe now removes only its exact synthetic files
before retirement and requires owner original/public bytes as positive
controls, plus rejection of every unattested private-root sidecar. The
subsequent canonical-path fix and its limits are recorded below.

## Linux finite derived abort matrix completed

[45 native observations](LINUX-DERIVED-ABORT-EVIDENCE.json) pass on the
2B819B57 candidate: dynamic MPEG4/AAC, universal audio, adaptive and legacy
HLS responses are actually decoded. Exact native readers plateau with
Ready bindings before EOF under TCP backpressure. Finite writers release
after reset; issued HLS references can be retried. B/public bytes and B
profile mutation continue to work. All 14 bindings are Purged with their
directories absent; all 16 tmpfs export files are hash-verified. Native
users/libraries are removed and the container is stopped. Linux derived
profile-revocation cases remain open, as do the broader D6 IO requirements.
This candidate predates the raw-file fix below.

## Canonical raw-file route bound to attested original

The 18E90466 candidate verifies the actual native GetFile handler contract
and guards its raw filesystem-path Id before native execution. Protected
publication roots, internal caches, attested derived assets and registered
private native items cannot pass through the unauthorised native file
handler. An exact attested original requires an active authenticated owner,
source membership and generation. It uses the existing frozen snapshot,
per-block authority checks and writer cleanup; it does not retain the owner
mutation lock while sending the body. An arbitrary private-root sidecar
cannot establish trust merely by existing. Subtitle/image delivery through
the registered recipe-bound endpoints remains separate.

[12 actual Windows controls](WINDOWS-RAW-FILE-EVIDENCE.json) pass: exact owner
original bytes, seven private denials without entity headers, and four
unchanged public raw-file controls. The one video binding is Purged with
its directory absent; both publications retire and all six native cleanup
conditions pass. [227 component checks](WINDOWS-RAW-FILE-STORE-REGRESSION-EVIDENCE.json)
pass on the same DLL. The new native probe removes only its exact synthetic
sidecars before publication retirement.

This closes the reproduced canonical-path disclosure, not all of D1.
Linux raw-file support, Windows path aliases, raw-route verb/metadata and
active revocation coverage still require verification. Existing broader
route/provider/race/IO/client/build requirements are retained. No main merge
or production deployment has been performed.

## Raw-file aliases and Linux local-only contract

[The alias baseline](RAW-FILE-ALIAS-BASELINE.json) confirms a second bypass
in the canonical-only guard: extended Windows paths (`\\?\`) disclose the
synthetic private sidecar, while the owner extended original fails. The
BEA8FDA6 candidate normalizes supported extended drive/UNC syntax before
classification, rejects other device namespaces, checks links and expands
existing Windows long paths with GetLongPathNameW before applying authority.
The first build used a newer Char API unavailable in net6.0; it failed and
was never tested or deployed. The compatible build succeeds without warnings.

[36 Windows controls](WINDOWS-RAW-FILE-ALIAS-EVIDENCE.json) pass for canonical,
dot-segment and extended paths. All original owner responses equal the exact
published bytes, all private sidecar and foreign original responses deny
without entity headers, and every public control remains byte-identical.
DOS short names were not generated on this fixture volume, so actual 8.3
alias coverage remains open despite use of the native expansion API.

[Linux assembly inspection](LINUX-RAW-FILE-CONTRACT-EVIDENCE.json) verifies
the same GetFile handler IL and its Authenticated(AllowLocalOnly=true)
attribute. The [host-port observations](LINUX-RAW-FILE-HOST-OBSERVATIONS.json)
retain failed owner/public controls and installed production gate state;
they are not presented as positive support. This native endpoint requires
local request origin, unlike the ordinary remote media routes.

[12 Linux controls](LINUX-RAW-FILE-LOOPBACK-EVIDENCE.json) then pass on the
same candidate using actual TCP to container loopback. Setup still uses the
published host port. Docker exec runs the vendor BusyBox TCP client; the
probe parses native HTTP status, headers and the entire framed response,
including error bodies. It does not suppress denial bodies like wget would.
The first loopback client attempt closed stdin too early; the second waited
for process EOF while keeping stdin open. Both were terminal harness failures
with zero observations, not native media passes. The final client reads the
framed HTTP body before closing stdin, with a finite observation deadline.
The private video binding is Purged and its directory absent; the tmpfs
export and all native cleanup conditions are verified.

[Cleanup evidence](LINUX-RAW-FILE-SETUP-CLEANUP.json) verifies retained exports
before removing only the four stopped owned raw-file setup containers.
Volumes and other services remain. D1 is still open for remaining routes,
verbs/options, old references and broader authority controls; D4 retains
hardlink/inode, alias/race and recovery scope. D5 remains the only fully
closed D item, with six still open. No production deployment or main merge.

## Actual encoder-stop authority

[The new baseline](ENCODING-STOP-AUTHORITY-BASELINE.json) confirms an availability
hole: foreign authenticated B supplies A's DeviceId/PlaySessionId to DELETE
/Videos/ActiveEncodings, receives 204, and A's actual native encoder stops.
The failed matrix and its completed native cleanup are retained.

The 1AD839CF candidate verifies the exact StopEncodingProcess DTO and native
handler IL before installing the service boundary. Native RemoveActiveStream
uses the consumer before considering DeviceId, so matching must classify a
protected consumer even when the supplied device is forged. Protected stop
requires the exact active owner credential and device; it closes only the
captured owned leases, not a broad native job selector. Empty device/session
selectors are rejected to prevent wildcard stop. Public pair-specific native
stop still follows the native handler when no protected consumer is present.

[136 actual Windows controls](WINDOWS-ENCODING-STOP-AUTHORITY-EVIDENCE.json)
pass. Both DELETE and POST deny B/serverkey/anonymous calls and missing/forged
selectors while the same actual private encoder stays running. Its owner
successfully stops through each verb. Independent OS observations identify
and then confirm exit of both private FFmpeg processes. Stopped private
conversion responses do not expose incomplete media. A separate actual public
encoder also starts and exits through native POST stop; B and public originals
remain byte-identical. All eight private bindings are Purged with directories
absent; all six native fixture cleanup conditions pass.

The fixture's new RealtimePublicEncoding action accepts only its existing
known synthetic ordinary sources, distinctly from the attested-private timing
action. It changes native read pacing only, not authorization or encoder
implementation. Production and fixture builds succeed without warnings.
The broad startup/session-collision races, other providers and Linux stop
matrix still require verification; this does not close D1 or D6.

## Stronger current original-content race regression — completed evidence

The completed Windows/Linux transport matrices use same-length foreign
replacement bytes and restore the original timestamps before request and
at BeforeFreeze/AfterFreeze. Linux also atomically replaces the original
inode after freeze and tests a symlink to B. Recorded native body/metadata,
B/public controls and cleanup pass. Linux control uses the verified
local Docker CLI and image snapshot chain, and the fixture is on D:.
Windows fixture: d-closure-verbs-20261027-09. Linux fixture:
d-closure-linux-derived-20261027-source09. The terminal files now record
235/239 passing observations and completed cleanup. The 2026-12-26 offline
review reproduced both saved evidence files exactly; D3 is not closed by
these matrices alone. See the review below for fixture-version limits.

## Etterkontroll og gjenopptakelse 2026-12-26

Git-pekerne mellom hovedrepoet og D-worktreen er reparert med
`git worktree repair` og lest tilbake. Aktiv worktree er nå
`G:/git/.codex-worktrees/emby-D-closure-20261026`; grenen er
`d-closure-20261026`, HEAD `cd376a4`, 17 commits foran lokal main `e716ea1`.
Ingen merge, commit eller produksjonsinstallasjon er utført i etterkontrollen.

| Bevisfil | Observasjoner | Etterkontroll |
|---|---:|---|
| [WINDOWS-SAME-LENGTH-SOURCE-EVIDENCE.json](WINDOWS-SAME-LENGTH-SOURCE-EVIDENCE.json) | 235 | Record-HlsEvidence med --require-same-length; identisk resultat |
| [LINUX-SAME-LENGTH-SOURCE-EVIDENCE.json](LINUX-SAME-LENGTH-SOURCE-EVIDENCE.json) | 239 | Samme kontroll; identisk resultat |
| [WINDOWS-CURRENT-REAL-REFRESH-EVIDENCE.json](WINDOWS-CURRENT-REAL-REFRESH-EVIDENCE.json) | 105 | Record-RefreshEvidence; identisk resultat |
| [LINUX-CURRENT-REAL-REFRESH-EVIDENCE.json](LINUX-CURRENT-REAL-REFRESH-EVIDENCE.json) | 105 | Samme kontroll; identisk resultat |

684 observasjoner er gjentatte kontroller, ikke 684 unike sikkerhetskrav.
Kontrollskriptene ble kjørt med nye midlertidige utdata; originale resultater
og fixture-data er bevart. Produksjonskildehashene stemmer med worktreen.
De bevarte produksjons- og fixture-DLL-ene stemmer med registrerte hasher.
Linux-eksportenes filhasher, terminale journaler, dekodede refresh-medier og
registrerte oppryddingsvilkår ble kontrollert av de eksisterende skriptene.
Det ble ikke startet servere, containere eller nye bygg i denne gjennomgangen.

### Gjennomgang av de seks ucommittede kilde-/skriptendringene

Endringene gjelder testoppsettet, ikke nye produksjonsrettelser: en avgrenset
Windows-fixture på D: med navne-/markørkontroll; støtte for samme testrot i
probe, recorder og startskript; separate klientenheter for administrator/A/B;
atomisk lagring av løpende resultater; kontrollert Docker-klient og imagekjede;
og sterkere kontroll av like lange innholdsbytter og Linux-eksporthasher.
Tre Python-filer og to PowerShell-filer består syntakskontroll. C#-endringen
er lest gjennom; ingen ny kompilering eller native prøve er utført nå.

To forhold må beholdes eksplisitt:

- Original-/filbyttematrisene registrerer `RefreshRuntime.cs` fra HEAD
  `cd376a4`, SHA256 `225222FE7EF050D325F2FBE60BECDD0453D416BAEBE97CB32B6961E4B8FFBD78`.
  Denne ene fixture-kilden avviker fra dagens ucommittede fil. De øvrige
  15 fixture-kildene stemmer. De gamle fixture-DLL-ene er bevart og matcher
  bevisene. Refresh-matrisene registrerer derimot dagens endrede fixture og
  har samsvar for alle sine kildehasher. Matrisene bruker samme produksjons-DLL,
  men skal ikke omtales som én uendret fixture-kandidat.
- `Run-LinuxRefresh.ps1` peker fortsatt til verktøy og baseline under
  `C:/git/Emby-Youtube-Plugin`; disse to stiene finnes ikke etter flyttingen.
  Tilsvarende mapper finnes under G:. Historisk Docker-kontroll har også
  en lagret daemon-PID som må valideres på nytt før bruk. Git-reparasjonen
  gjør ikke dette testoppsettet klart til ny kjøring. Skriptene er bevart
  uendret for å beholde kildehashene i de eksisterende bevisene.

Neste arbeid er å gjøre testoppsettet klart for nye isolerte kjøringer,
deretter fullføre rutekart/verb/providers, original-/journal-/recovery- og
feilisolasjonskrav, resterende avbrudd/last og klient/range/codec/build-matrisen.
Ingen flere D-punkter krysses av på grunnlag av denne etterkontrollen.

## Nye kjøringer etter gjenopptakelse 2026-12-26

Alle bygg kjøres i D-worktreen, inkludert adapter, produksjonsprosjekt,
PersonalChannelsFixture, WatchStateFixture og begge B/D-fixtures. Byggene
består uten advarsler eller feil. Felles baseline og verktøy leses fra
hovedworktreen, funnet via Git common-dir i Locations.ps1; disse inputene
bygges eller endres ikke. Docker Desktop er startet, og ordinær Docker-CLI
virker. Ingen gammel daemon-PID gjenbrukes.

Nåværende produksjons-DLL er
`9DACE051CF3D12F0198CE9C0D417900E27B6161881ABDA565518C006EAFAA3D7`.
Produksjonskoden er uendret siden gjenopptakelsen; DLL-identiteten er ny
etter nytt bygg og commit. Native Windows og Linux bruker Emby 4.10.1.0.

| Matrise | Windows | Linux |
|---|---:|---:|
| [Original/metadata/HLS](GOAL-WINDOWS-SOURCE-20261226-EVIDENCE.json) / [Linux](GOAL-LINUX-SOURCE-20261226-EVIDENCE.json) | 235 | 239 |
| [Full refresh](GOAL-WINDOWS-REFRESH-20261226-EVIDENCE.json) / [Linux](GOAL-LINUX-REFRESH-20261226-EVIDENCE.json) | 105 | 105 |
| [Native metadata/store-feil](GOAL-WINDOWS-NATIVE-RACES-20261226-EVIDENCE.json) / [Linux](GOAL-LINUX-NATIVE-RACES-20261226-EVIDENCE.json) | 72 | 72 |

828 gjentatte observasjoner består; dette er ikke 828 unike sikkerhetskrav.
Recorder-skriptene har kontrollert mottatte mediers hasher/dekoding der
matrisen krever det, kilde-/DLL-identiteter, terminale journaler og native
sluttopprydding. Windows- og Linux-serverne er stoppet etter hver kjøring.

NativeSourceMutation er bare en testmodul: den endrer faktisk native Path,
videoens Parent og den fysiske mappens Parent gjennom ILibraryManager og
leser mutasjonene tilbake. Produksjonens resolvere, journaler og skrivere
står installert. Hver mutasjon prøves både før HTTP og mens den faktiske
produksjonsleseren er pauset før I/O. A avvises, B og offentlig innhold
virker, og eksakt A-innhold virker igjen etter native restore.

Skadet bindingsfil, publiseringsjournal eller originalattest sperrer begge
private eiere, mens vanlig innhold fortsatt virker. Restore av de eksakte
bevarte filbytene gjenoppretter begge eieres eksakte originaler. Dette er
den prøvde globale karantenemodellen, ikke bevis for per-samling-isolasjon.
Native restart/crash med varig privat lager, hel konfigurert bibliotekflytting
og de øvrige D4-kravene gjenstår.

Første transportkjøring (goal01) manglet DescribeResults og dermed dekoding
av mottatte progressive/universal-bodyer. Record-HlsEvidence avviste den;
den er ikke brukt som godkjenningsbevis. De opprinnelige fixture-dataene er
bevart. Startskriptene aktiverer nå dekoding automatisk for HLS-matrisene,
og proben avviser en HLS-godkjenning uten denne kontrollen. Nye goal02-røtter
består hele kontrollen. To innledende bygg av mutasjonsmodulen manglet SDK-
namespace/cast; de feilet ved kompilering og ble aldri installert.

## Hel bibliotekflytting og native lagergjenoppretting

Produksjons-DLL
`C0F1119D623F1515CEFE0012208DF2F7E8BD212C947BA4E7734FB6240CD342B8`
har 94 beståtte kontroller per plattform for hel fysisk katalogflytting og
utskifting av alle konfigurerte bibliotekskilder. Se
[Windows](GOAL-WINDOWS-WHOLE-LIBRARY-20261226-EVIDENCE.json) og
[Linux](GOAL-LINUX-WHOLE-LIBRARY-20261226-EVIDENCE.json).
Emby fjerner gamle native elementer når kilden fjernes. Å flytte filene og
stiinnstillingene tilbake er derfor ikke tilstrekkelig gjenoppretting.
Prøven bruker faktisk profilsletting/livssyklus og ny publisering med en ny
generasjon, rot og video-ID. Nye eierreferanser virker; gamle forblir avvist.
B og offentlig kontroll virker under den separate A-flyttingen og recovery.
Eksakte kilder for disse kjøringene er bevart i LibraryMoveInputs-20261226.

[Windows lager-/restartmatrise](GOAL-WINDOWS-STORE-RECOVERY-20261226-EVIDENCE.json)
og [Linux](GOAL-LINUX-STORE-RECOVERY-20261226-EVIDENCE.json) har 105 beståtte
kontroller hver. Tre lagringsfiler skades hver for seg; den faktiske native
prosessen startes på nytt med feilen bevart; begge private eiere avvises,
og offentlig innhold virker. Eksakt bevarte filbytes gjenopprettes før en
ny faktisk restart, og begge eieres eksakte originaler virker igjen.
Hver matrise registrerer seks prosessbytter og terminal opprydding.
Linux bruker et eget persistent volume over hele container-restartkjeden;
terminaltilstand eksporteres og filhasher kontrolleres før serveren stoppes.

Dette gjelder en global karantene ved skadet globalt lager. Det er ikke
per-samling-feilisolasjon. Et A-bibliotek som bevisst konfigureres over B sine
faktiske filer gjør dessuten kilden delt/konfliktfylt og sperrer begge. Den
prøven er bevart separat under Failures/LibraryOverlap-20261226, og brukes
ikke som en kontroll med en uavhengig B-kilde.

Native testavhengigheter må holdes faste. Emby kjører PluginUpdateTask selv
om EnableAutoUpdate=false og hentet nyere DLNA før restart. Den markerte
SoftwareFixture undertrykker nå de eksakt auditerte PluginUpdateTask- og
SystemUpdateTask-metodene i testserveren. Produksjonskode og normalt
installerte servere endres ikke. Alle native plugin-DLL-er i restartmatrisen
er hashet før/etter og er uendret. Prototypevaktens production-only-valg er
også gjort varig gjennom både fixture-konstruktør og fixture-entrypoint.
Windows-kontroll bruker en lokal stderr-fil, slik at en arvet pipe i den
langvarige native prosessen ikke kan holde Python-kontrollen hengende.

Tidligere feilede bootstrap-/oppdateringskjøringer er bevart; deres resultater
er ikke godkjenningsbevis. Native kontraktaudit er utvidet til unntaksregioner
og valgfritt komplett metodeinventar. En andre native build er hentet og
undersøkt offline, men er foreløpig ikke tillatt som støttet runtime.
Neste åpne D4-arbeid er journalendringer, hardlinks og endringer etter faktisk
body-framdrift; øvrige D-punkter følger ACCEPTANCE.md. D er ikke lukket.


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
