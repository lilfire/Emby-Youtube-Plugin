# Oppfølging av de neste fem åpne TODO-punktene — 2026-10-15

Omfang: de fem første åpne punktene i A ved oppgavestart: kildeoversikt/
gjenoppretting, større privat last, separat Lilflix-test, MovieRecommendations
og metadatafamilier. Lokale endringer fra før oppgaven er beholdt. Ingen ny
kandidat er installert på Lilflix; ingen utgivelse eller commit er laget.

| Punkt | Status ved slutt |
|---|---|
| 1. Kildeoversikt/restore | Faktisk publisher, kryptert nøkkel, samlet restore og nye kilderacer prøvd; øvrige build-/restoregrenser åpne. |
| 2. Last | To feil rettet; treminutters prøve fullført. 404-avvik og generell ytelsesgaranti fortsatt åpne. |
| 3. Lilflix | Avventer separat avtale; ingen produksjonsendring. |
| 4. MovieRecommendations | Rettet for prøvde kategorier; øvrige kategorier og cachebevis åpne. |
| 5. Metadata | Years/OfficialRatings/Persons og personnavn rettet i prøvd omfang; øvrige navn-/ID-familier og Credits åpne. |

## Produksjonsendringer

- `PersonalYouTubeItemListGate` inkluderer nå GetMovieRecommendations,
  GetYears, GetOfficialRatings og GetPersons. Autentisert bruker overstyrer
  listeforespørselens UserId; fremmed ParentId avvises. GetPeopleItems og
  GetNameIdPairs filtreres før native kategorier, telling og paginering.
  Native typed QueryResult pakkes i den eksisterende resultatfabrikken og
  registreres for samme kildeversjon-/eierkontroll ved faktisk skriving.
- `PersonalYouTubeNativeAccess` klassifiserer Person som global metadata.
  Tilgang krever en aktuell, synlig og tillatt innholdskilde gjennom native
  PersonIds-predikatet. `PersonalYouTubeServiceReferenceGate` håndhever dette
  også for direkte personnavn og eksisterende direkte ID-oppslag. Manipulert
  UserId på navneoppslag avvises, mens listeoppslag normaliseres til innlogget bruker.
- `PersonalYouTubeDiscoveryContract` verifiserer 31 metodekropper i native
  MoviesService med iteratorer/lambdaer, samt metadatahandlerne og Persons sin
  GetItems/GetResultSlim-kjede før kontrakten åpnes.
- `PersonalYouTubePrivateScopes.Reconcile` fletter aliaser én gang per
  generasjon. Tidligere ble hele den voksende listen kopiert, deduplisert og
  sortert for hver enkelt binding under en felles lås. Konflikter innen en
  generasjon og mot lagret eier/samling avvises fortsatt før lagring.
- Metadataresolveren slipper repositoryens pooled lesekontekst før oppslag
  av kilder/foreldre og eierskap. En kilde utenfor inventaret kunne tidligere
  åpne en ny leseforbindelse mens den holdt en annen; en ventende skriver som
  drenerte leserpoolen kunne da låse begge. Native ID-filteret og de faktiske
  metadata-lenkene kontrolleres fortsatt. Kildeversjonen verifiseres igjen ved
  resultat og skriver; ingen tilgang gis fra et tidsbasert cachehint.

`NativeListWriteGate` er kun testadapter. Den leser nå produksjonens faktiske
skriverregistrering, i stedet for å patche en async-kickoff som kunne ha blitt
JIT-inlinet før pausen ble installert. Dette endrer ikke produksjonens tilgangskontroll.

## 1. Kildeoversikt, konflikter og samlet restore

[RECOVERY-EVIDENCE.json](RECOVERY-EVIDENCE.json) bruker faktisk Emby,
NativePublisher, PublicationJournal, private bindinger og lagrede profiler.
To syntetiske nøkler krypteres av produksjonslageret. Syntetisk lokal video
publiseres gjennom den faktiske produksjonsmetoden, ikke en Google-/yt-dlp-jobb.

Serveren stoppes. Hele `/config`, inkludert alle mediefiler, profiler,
krypteringsnøkkel, journal/markør, ledger/markør, scope-par og native bruker-/
biblioteksdatabaser, kopieres samlet. Opprinnelig container og volum fjernes.
Restore skjer til nytt, tomt volum. Alle ordinære filer sammenlignes byte for
byte før oppstart. Etter oppstart kan begge profiler dekryptere nøyaktig samme
syntetiske nøkkel; eier får nøyaktig opprinnelige publiserte videobytes og fremmed
får avslag. Midlertidig arkiv slettes og fraværet leses tilbake.

Fire faktiske native forelder-/stibytter fra en A-film til B sin kilde mens
HTTP-skriveren er pauset avviser både A og B sitt direkte oppslag. De allerede
ferdige Years-, OfficialRatings-, Persons- og MovieRecommendations-svarene
avvises med ren 404 uten privat innhold eller entity-headere. Feltene
restaureres og leses tilbake; etterfølgende eierkontroller og omstart inngår.
Dette er database-/objektendringer, ikke fysisk Linux rename/inode-bytte.

[Runtime-prøvene](KNOWN-RUNTIME.json) gjentar konkurrerende/tapte Harmony-
patcher og at gammel kildeversjon ikke gjenopplives når konflikten fjernes.
[Annen faktisk build](OTHER-BUILD-RUNTIME.json) avviser 4.10.0.40-kontrakten.
Disse runtime-prøvene bruker uinitialiserte native adaptere uten I/O; de
beviser ikke serverstøtte eller karantene av gamle private biblioteker der.

Punktet står åpent for andre serverbuilds, snapshot av avbrutt publisering,
eksterne mounts, strømbrudd, Windows native-serverdrap og backup under annen
OS-konto. Et gammelt samlet snapshot ruller tilbake senere slettinger og
revokeringer. Konsistent restore er ingen selektiv personverngjenoppretting.

## 2. Last og timeoutrettelser

[Bevart timeout](LOAD-TIMEOUT-EVIDENCE.json) og
[stakkdiagnostikk](LOAD-STACK-DIAGNOSTIC-EVIDENCE.json) bruker kandidaten før
de to siste rettelsene. Begge løp står som Completed=false. Stakkene viser
aliasfletting under lås, samt native pooled lesere og en skriver som venter.
Det første løpets stack-finner hadde feil lokal verktøysti; dette er bevart
som diagnostikkfeil. En separat sen stack-prosess fikk exit 137 uten stakker;
den brukes ikke som årsaksbevis.

[SCOPE-BASELINE-EVIDENCE.json](SCOPE-BASELINE-EVIDENCE.json) og
[SCOPE-EVIDENCE.json](SCOPE-EVIDENCE.json) prøver samme 4 096 syntetiske
aliaser, blandede generasjoner, duplikater, historikk, konflikter og integritet.
Medianen for tre uendrede Reconcile-kall gikk fra 614 ms til 16 ms i denne
Windows-komponentprøven. Dette er ikke native HTTP-ytelse.

[METADATA-BASELINE-EVIDENCE.json](METADATA-BASELINE-EVIDENCE.json) reproduserer
nestet kilde-/foreldrelesing under holdt pooled kontekst i gammel DLL med en
SDK-adapter. [METADATA-EVIDENCE.json](METADATA-EVIDENCE.json) kontrollerer at
produksjonsresolveren slipper konteksten, beholder eierens positive metadata,
avviser fremmed metadata og fortsatt kjører kildefilteret under lesekontekst.
Adapteren modellerer ventepunktet; faktisk native last er en separat prøve.

[LOAD-180-EVIDENCE.json](LOAD-180-EVIDENCE.json) har 1 024 private native
Movies per eier og fire offentlige positivkontroller. Rettet kandidat fullførte
180,83 s vedvarende last, 22 native publiseringer og 942 lastkall: 882 HTTP 200
og 60 lukkede 404. Under last var rutemedianene Items 1 154 ms, Views 667 ms og
Latest 722 ms. Kaldt og to varme Items etter bulkpublisering fikk også 404.
Tilgjengelighetsavvik regnes ikke som vellykket HTTP-ytelse. 1 172 sikkerhets-/
kontrollobservasjoner fullførte, med eier/fremmed etter last og full opprydding.

Ingen forespørsel i siste løp traff den diagnostiske firesekundersgrensen.
Dette er én avgrenset fullført prøve etter rettelsene, ikke bevis for at alle
tidligere timeouter er løst. Native scan av titusener private elementer, ekte
arbeider/nedlaster og en generell under-ett-sekund-garanti står fortsatt åpne.

## 3. Lilflix

TODO krever separat avtalt prøve med midlertidige private samlinger.
Avklaring er etterspurt, men ikke eksplisitt avklart. «Fortsett» er fulgt opp
med videre isolert arbeid. Ingen nye samlinger, installasjon, omstart eller
belastning på hovedserveren er utført. Punktet står åpent.

## 4–5. Anbefalinger og metadata

[NATIVE-EVIDENCE.json](NATIVE-EVIDENCE.json) har 427 beståtte native
kontroller: begge eiere med brede native mapperettigheter, offentlig innhold,
delt person, manipulert UserId, anonym, faktisk spilt/favoritt-state,
kildenes kategori-ID/navn, innhold, telling, Limit=0, paging etter slutt,
profilsletting, gjentatte kall, fire skriver-/kilderacer og omstart.
Offentlige og egne svar inneholder reelle navn og filmer; tomme negative
svar brukes ikke som positive kontroller. Fremmed ParentId avvises.

Åpnet omfang er rekursive Movie-kilder for Years/OfficialRatings, Persons og
direkte personnavn, samt prøvde native skuespiller-/regissørkategorier. Hvert
prøvd kategori-ID/navn-par må tilhøre en faktisk tillatt kilde. Elementene
filtreres før kategorien dannes, og før native telling/paging i metadata.

Andre anbefalingskategorier og medietyper, påviste native resultatcachetreff,
øvrige navn-/ID-familier, musikk og meningsfull positiv Credits-transport er
ikke godkjent. Gjentatte kall beviser ikke et cachetreff. Den ikke-rekursive
Years-inngangen ga native null-års-feil og lukket 404 i den første prøven;
rekursive kall har eget positivt bevis. Derfor er de resterende beviskravene
beholdt i TODO i stedet for å erklære full API-skjerming.

Tidligere mislykkede testforløp er bevart. `INITIAL-DIAGNOSTIC.json` gjelder
Years uten rekursjon. `RESTART-AVAILABILITY-DIAGNOSTIC.json` hadde et lukket
404-avslag mens native oppstartarbeid endret kildene; det er ikke bestått
rutetilgjengelighet. Sluttmatrisen venter på det planlagte oppstartarbeidet
før omstartskontrollene; ingen faktisk matrisekontroll forsøkes på nytt.
`PUBLISH-DIAGNOSTIC.json`, `RECOVERY-HARNESS-DIAGNOSTIC.json` og
`RECOVERY-LOAD-EVIDENCE.json` gjelder tidligere adapterfeil: ugyldig syntetisk
video-ID og en forventning om fortsatt tilgang til den gamle, direkte bundne
roten etter aktivering av en ny journalrot. Disse er ikke personvernlekkasjer
eller beståtte restoreløp. Det gamle kombinerte verktøyet er beholdt som
`Diagnostic-RecoveryLoad.py`; de separate sluttverktøyene erstatter det.

## Identitet, regresjon og opprydding

Sluttkandidat: `8AE28D19FB6371752A8DCA1869C25C030A9897B643BCDED4C524C9D1071E5A38`.
Arbeidskopi fra `25515a35db945842b648aa06af6e9dd992088f2d`; dette er ingen ren
utgivelsescommit. Emby 4.10.1.0 Linux x64/.NET 8.0.28 og Windows x64.

Sluttkontroller: native matrise 427, Windows-regresjon 128, restore 47,
last 1 172, eksisterende komponentregresjon 46, scope-regresjon 9,
metadata-regresjon 5 og runtime 7 + 2. Bygg har null feil og advarsler.
[SUMMARY.json](SUMMARY.json) binder DLL, sluttkilder, testfiler og evidens.
Hver tidligere diagnostikk beholder sin egen DLL-/kildeidentitet og feilstatus.

Windows-serveren er stoppet; syntetiske brukere, biblioteker, media, profiler
og fixture er lest tilbake som fjernet. Native Docker-containere, nettverk og
anonyme volum er fjernet også ved feil. Arkivene er slettet. Tokens, nøkler,
mediefiler og rå logger ligger ikke i portable leveranser. Egne midlertidige
komponentmapper slettes med readback.

Reproduser fra repo-roten, native runnerne sekvensielt:

```powershell
dotnet build verification/PersonalChannels/PersonalChannels.csproj -c Release
python verification/FollowUp/NextFive2/Test-Native.py
python verification/FollowUp/NextFive2/Test-Recovery.py
python verification/FollowUp/NextFive2/Test-Load.py
powershell -NoProfile -File verification/FollowUp/NextFive2/Run-Windows.ps1
powershell -NoProfile -File verification/FollowUp/NextFive2/Run-Runtime.ps1
dotnet run --project verification/FollowUp/NextFive2/ScopeChecks -c Release -- verification/FollowUp/NextFive2/SCOPE-EVIDENCE.json
dotnet run --project verification/FollowUp/NextFive2/MetadataChecks -c Release -- verification/FollowUp/NextFive2/METADATA-EVIDENCE.json
```

Runtime-runneren bruker den eksisterende self-contained proben under NextFive;
bygg/publiser den etter oppskriften i den tidligere rapporten ved ren checkout.
Windows bruker isolert port 18096; native runnerne bruker egne interne nettverk,
eide volumer og loopback-porter 18120–18122. Ingen produksjonsmounts brukes.
