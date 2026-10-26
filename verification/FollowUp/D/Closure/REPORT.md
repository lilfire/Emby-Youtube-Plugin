# D: arbeid pågår — alle sju krav beholdes

Målet er hele TODO/D. Dette er en delstatus, ikke en lukking eller en endret
støtteavgrensning. Arbeidet skjer på `d-closure-20261026`, fra main `e716ea1`.
Krav og beviskrav står i [PLAN.md](PLAN.md).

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

Alle øvrige punkter i PLAN/TODO må fortsatt fullføres: native dynamisk/HLS/
universal audio/live-kjede, HEAD/conditional originalkontroll, aktive journal-
og native metadata-/bibliotekracer, korrupt bindingsfil og feilisolasjon,
virkelig SaveForRefresh/NativePublisher ved kanal-/nøkkelendring, maksimal
ventetid og alle avbrudd/TCP-mottrykk/langvarig belastning, codecs, klienter,
suffix/multiple range og flere builds. Ingen TODO-punkter er krysset av.

## Praktisk gjenopptakelse

Binær- og serverdata ligger under `Closure/bin/`; rå auth-/profildata er ikke
lagt i Git. Alle bygg og avhengigheter bruker denne worktreens egne bin/obj.
Windows-port er 18180/18181, Linux-port 18182. Serveren som allerede finnes på
8096 er urørt. Main og Lilflix er ikke endret av dette pågående D-arbeidet.

Startskript: `Run-Baseline.ps1 -Fixture <ny-fixture> -SourceBoundaries` og
`Run-Linux.ps1 -Suffix <unik-verdi>`. Bygg produksjon, PersonalChannels,
EmbyFixture og `Closure/Fixture/Fixture.csproj` før ny kjøring. Kopier aldri
en ny DLL inn i en aktiv fixture. `Record-SourceEvidence.py` verifiserer den
avgrensede delmatrisen og markerer fortsatt D som åpent.
