# Linux Items etter omstart: nøstet databaseoppslag rettet

Tidsavbruddet er gjenskapt og årsaken avgrenset til produksjonens
`BeforeViewSources`: filteret åpnet en ny databaseforbindelse inne i Emby sin
allerede aktive lesekontekst. Lokal kandidat **`69A4DC67…`** bruker nå kopierte
kildefingeravtrykk fra forespørselens tilgangskontroll. Ingen ny database-
forbindelse åpnes i dette filteret. Kandidaten er ikke installert på Lilflix.

## Reproduksjon og årsak

Gammel kandidat:
`AA29FAFA04DA6662D988476F308BCE38A05FD73A9DFD07DD03774C0793F9B333`.
Emby 4.10.1.0, Linux x64, .NET 8.0.28, samme lokale image som i
[forrige native prøve](NATIVE-SERVER-REPORT.md). Arbeidstreet bygger på
`25515a35db945842b648aa06af6e9dd992088f2d`; bevisene binder faktiske kildehasher.

En ny serie med gammel kandidat fikk det opprinnelige 35-sekunders
tidsavbruddet på første A-Items-kall etter tredje omstart. Serverens offentlige
info og gatestatus svarte fortsatt 200. En separat forespørsel som gikk direkte
til Emby, uten HTTP-reléet eller vertens port, fikk også tidsavbrudd. Reléet
hadde opprettet forbindelsen til Emby, men ikke mottatt svarheadere.

EventPipe-trådstakkene viser denne kjeden i den blokkerte HTTP-forespørselen:

```text
ItemsService.GetItems
  UserRootFolder / LibraryManager.SetUserAndParents (IDataContext)
    UserViewManager.GetUserViews
      PersonalYouTubeItemListGate.BeforeViewSources
        PersonalYouTubeNativeAccess.DecideOrdinaryItem
          LibraryManager.GetItemById
            PooledDatabaseConnectionManager.CreateConnection / BlockingCollection.Take
```

Samtidig stod en native `SetNamedValue`-skriver i `WaitForWriteAccess`, og andre
lesere ventet på forbindelser. Dette passer med en writer som har stanset
utlån av nye forbindelser og venter på den ytre leseren, mens leseren venter
på et ekstra utlån. Forbindelsespuljens interne låseeierskap er ikke dumpet;
den observerte nøstede lesekjeden og writer-ventingen er dokumentert.

[Diagnostikkbeviset](RESTART-DIAGNOSTIC-WRITE-LEASE-EVIDENCE.json) beholder det
ufullførte løpet, direkte transportkontroller, gatetellere og relevante
trådstakker. Stakkene inneholder metodenavn, ikke forespørselsinnhold. Rå logger
og komplette stakker ligger i ignorert `bin/`.

## Produksjonsrettelse

`PersonalYouTubeItemListGate.cs` bygger et forespørselsbundet oppslag over
tillatte mapper før native tjenestekjøring. Det kopierer type, GUID,
forelder-ID, sti og navn, indeksert med intern ID. Dublette ID-er og allerede
avviste kilder tas ikke med. `BeforeViewSources` krever at den faktiske kilden
matcher disse verdiene; ukjente eller endrede kilder filtreres bort.

Tilgangsfilenes innhold og den tilgjengelige native kildeversjonen kontrolleres
før og etter filtreringen. Nye registrerte avslag leses fortsatt fra lagring.
Resultat- og skriverkontroller med fersk native validering beholdes. Disse skjer
etter at den native tjenestens lesekontekst er ferdig. Ingen TTL, global bypass
eller ny autorisasjonskilde er innført. Den eksisterende fullskanningsfallbacken
får også mappeoppslaget bygget før tjenesten kjører.

Ny kandidat, assembly `2.0.11.0`, SHA256:
`69A4DC67C60F500C6C5C8356D3B2C0149D4E5B1FBEC196DF04667EE11BD3AE5B`.
Plugin og fixture bygger med 0 feil og 0 advarsler.

## Kontroller

Den nye native testadapteren `NativeViewSourceReadAudit.cs` legger en
kontroll rett før og etter produksjonsfilteret, uten å erstatte native
metodekropper. Den avviser nye `GetItemById`, `GetCollectionFolders` og
`GetVirtualFolders` bare mens akkurat dette filteret er aktivt. Dermed blir
feilmekanismen deterministisk uten å måtte treffe en konkurrerende writer.

- [Gammel DLL](VIEW-READ-BASELINE-EVIDENCE.json): kontrollen registrerer et
  nøstet native oppslag og eierens Items-positivkontroll feiler med 404.
  Dette er forventet reproduksjon, ikke et bestått tilgangsløp.
  Produksjonskildehashene i denne baseline-JSON-en beskriver nåværende
  arbeidsmappe; den overstyrte gamle DLL-en identifiseres av sin egen binærhash.
- [Ny DLL, kontroll aktiv](VIEW-READ-FIX-EVIDENCE.json): **292/292** kontroller,
  ti faktiske omstarter og null nøstede native lesinger.
- [Ny DLL, kontroll deaktivert](VIEW-READ-WRITE-LEASE-FIX-EVIDENCE.json):
  **258/258** kontroller, ti faktiske omstarter og ingen diagnostiserte trege
  listekall. Ingen testprefix avviser lesinger i dette løpet.
- Begge Linux-matrisene bruker faktisk server, SQLite, native tjenester og
  HTTP-skriver, med brede ordinære mapperettigheter og deaktivert eksperimentell
  PrivacyGuard. Eier/fremmed, manipulert UserId, anonym, offentlig video,
  cachegjenbruk, kildevekst/sletting, profilsletting og restart inngår.
- Fem separate erstatninger av en faktisk view-kilde endrer GUID, forelder,
  sti, navn og intern ID. Hver endring bekreftes som faktisk utført og fjernet
  fra kildearrayet før native metodekropp. Offentlig view beholdes. Deretter
  fungerer den opprinnelige eierkilden igjen med negativ fremmedkontroll.
- Før skriverkontroll blir lagret tilbakekalling et generisk 404-svar uten
  private data/entity-headere. Etter skriverkontroll venter profilsletting på
  eierleasen, mens B-oppdatering fullfører. Slettingen lagres etter utlevering.
- [Windows native metadata/kilde-matrise](VIEW-READ-WINDOWS-METADATA-EVIDENCE.json):
  **119/119** observasjoner på samme DLL. [Komponentprøven](VIEW-READ-COMPONENT-EVIDENCE.json)
  bestod **46/46**. Servernøkkel-/coverage-komponentprøven bestod **16/16**;
  [samlebeviset](VIEW-READ-SUMMARY.json) binder disse til DLL-en.

Dette er avgrenset regresjonsbevis, ikke en garanti for alle builds eller
langvarig belastning. Bindinger opprettes gjennom fixture-adapteren til
produksjonens lagringskode, ikke gjennom ekte Google eller hele NativePublisher.

## Ekstra Windows-diagnostikk og testoppsett

De bredere Windows Views-/skriverprøvene ga 12 tellingavvik: et eksisterende
`Playlists`-view kommer i tillegg til de private fixture-viewene, mens verktøyet
forventer bare de private. Dette er sammenlignet med gammel DLL på samme
isolerte database. Navn, antall, status og private eier-/fremmedresultater er
identiske. Disse suitene regnes **ikke** som bestått tellingverifikasjon.
Separate [dynamiske baseline](VIEW-READ-WINDOWS-DYNAMIC-BASELINE.json)/
[kandidatbevis](VIEW-READ-WINDOWS-DYNAMIC-CANDIDATE.json) og
[skriver-baseline](VIEW-READ-WINDOWS-LEASE-BASELINE.json)/
[kandidatbevis](VIEW-READ-WINDOWS-LEASE-CANDIDATE.json) beholdes. Ingen generell
spilleliste-/avledet innholdsstøtte følger av denne sammenligningen.

Utvidelsen med kildebytte traff først interne forberedelsesoppslag uten aktiv
produksjonsscope. Adapteren er avgrenset til samme aktive scope og InternalScan-
betingelse som produksjonsfilteret. Dette var et testoppsettavvik.

En omstart nådde også System/Info før pluginens entry point var ferdig:
gatestatus var `NotInitialized`, med null forespørsler. Readiness venter nå
på installert gate/barriere etter hver omstart, slik den allerede gjorde etter
plugininstallasjon. Bare readiness poller; ingen mislykket tilgangsobservasjon
gjentas. Prøvene sertifiserer ikke tilgang før plugininitialisering.

## Regenerering og opprydding

Kjør sekvensielt fra repo-roten med de eksisterende lokale Docker-imagene:

```powershell
dotnet build verification/PersonalChannels/PersonalChannels.csproj -c Release --no-restore
python verification/FollowUp/PrivateInventory/LinuxBarrier/Test-NativeServer.py --diagnose --audit-view-reads --restart-rounds 10 --output verification/FollowUp/PrivateInventory/LinuxBarrier/VIEW-READ-FIX-EVIDENCE.json
python verification/FollowUp/PrivateInventory/LinuxBarrier/Test-NativeServer.py --after-write-check --diagnose --restart-rounds 10 --output verification/FollowUp/PrivateInventory/LinuxBarrier/VIEW-READ-WRITE-LEASE-FIX-EVIDENCE.json
```

Etter native-/komponentprøvene og Windows-baselinesammenligningene valideres
samlebevis og separat sluttopprydding med
`python verification/FollowUp/PrivateInventory/LinuxBarrier/Collect-ViewReadEvidence.py`.

For baseline-kontrollen brukes bevart `bin/candidate.dll` med verifisert gammel
SHA256 og `--plugin .../bin/candidate.dll --audit-view-reads`. Den skal feile
eierens positivkontroll og ha `FailureViewReadAudit.NestedReads > 0`.
`--diagnose` henter transportstatus ved fire sekunders venting. EventPipe-stakker
kan hentes med lokalt `dotnet-stack` 10.0.750501 under ignorert
`bin/diagnostic-tools`; verktøyet kjøres fra lokal .NET 8-runtime-image uten
nettverk, i testserverens PID-namespace. Ingen produksjonsprosess undersøkes.

Linux-server, HTTP-relé, internt nettverk og hele det anonyme datavolumet er
fjernet med separate fraværsoppslag. Windows-fixturens brukere, biblioteker,
medier, profiler og testplugin er fjernet; serveren er stoppet. Samlebeviset
bekrefter dette etter at alle løp er avsluttet. Ingen tokens eller rå logger
inngår i portable bevis. Lilflix, HA og klientenheter er uendret.

Andre builds, konkurrerende patcher, øvrige mappe-/kilderacer og prosessavbrudd
mellom scope-JSON og integritetsmarkør står fortsatt i TODO. Automatisk
gjenoppretting av skadet klassifikasjonsautoritet er ikke levert.
