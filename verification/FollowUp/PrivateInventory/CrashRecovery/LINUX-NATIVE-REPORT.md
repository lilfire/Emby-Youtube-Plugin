# Linux/native prosessavbrudd ved scope-lagring — 2026-10-15

Fire faktiske Emby-containerdrap og åtte etterfølgende oppstarter er prøvd på
Linux. **321/321 observasjoner bestod.** Ved avbrudd mellom scope-JSON og
hashmarkør feiler de prøvde HTTP-inngangene lukket, også for offentlig innhold.
Etter at begge filer er erstattet, beholder eier sitt innhold mens fremmed og
anonym tilgang avvises. Ingen automatisk reparasjon skjer. Produksjonskode og
Lilflix er uendret; kandidaten er ikke installert på hovedserveren.

## Identitet og avgrensning

Arbeidstreet bygger på `25515a35db945842b648aa06af6e9dd992088f2d`, med tidligere
lokale rettelser. DLL SHA256:
`69A4DC67C60F500C6C5C8356D3B2C0149D4E5B1FBEC196DF04667EE11BD3AE5B`.
[LINUX-NATIVE-EVIDENCE.json](LINUX-NATIVE-EVIDENCE.json) binder innlastet DLL,
testfixture, produksjonskilder og testkilder med SHA256, samt native assemblies,
runtimeconfig og lokal image-ID.

Miljøet er faktisk Emby **4.10.1.0**, Linux x64, **.NET 8.0.28**, med native
SQLite `library.db`. Den eksisterende lokale imagen er låst til
`sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2`.
Serveren har eget anonymt volum, internt nettverk og relé på loopback **18109**.
Navnene begynner med `emby-youtube-linux-scope-crash`. Ingen produksjonsmappe
eller lokal mediemappe er montert. Ingen HA-/Google-kall eller klientenheter
brukes.

To syntetiske eiere har hvert sitt native bibliotek og en generert prøvevideo;
et offentlig bibliotek gir positiv kontroll. Profiler og bindinger opprettes
gjennom produksjonslagringen via eksisterende fixture-adapter, ikke hele
Google-/NativePublisher-jobben. Begge brukere har brede native mapperettigheter,
og fixture-prototypens eksperimentelle PrivacyGuard er deaktivert. Produksjonens
listegate, referansegate og Linux-kildebarriere er aktive.

## Faktisk avbruddsinngang

`NativeScopeCrashProbe.cs` er en adminbeskyttet, Linux-avgrenset fixture-rute
som krever den syntetiske A-brukeren, A-biblioteket og dets eksakte teststi.
Den kaller produksjonens `Remember` eller `Reconcile` gjennom refleksjon.
En testlokal Harmony-transpiler legger en venting umiddelbart etter eksisterende
`File.Move` i produksjonens `PrivateScopes.Persist`. Begge filskrivinger,
`Flush(true)` og erstatninger utføres av produksjonskoden. Transpileren krever
nøyaktig to Move-kall og erstatter ingen filoperasjon eller tilgangsavgjørelse.

Ved førstegangs-/fullføringsmigrering klargjør fixture-ruten den aktuelle
syntetiske scope-tilstanden under produksjonens scope-lås, etter å ha lest
intakte journal-/bindingsdata. Kun den armerte testtråden stanser ved grensen.
Når uavhengig status bekrefter ventingen, dreper verten containeren med
`docker kill --signal KILL`. Exitkode **137**, stoppet container og fravær av
OOM-drap kontrolleres. Det ventende HTTP-kallet brytes og reléet gir **502**;
det er transportobservasjon ved drapet, ikke et produksjonsavslag.

Filer leses som rå bytes og sammenlignes etter hver etterfølgende oppstart.
Ingen testpatch installeres igjen etter drapet. Faktiske native HTTP-svar fra
den nye Emby-prosessen er dermed tilgangsbeviset.

## Resultater og kontroller

| Scenario | Stoppunkt | Resultat etter to oppstarter |
|---|---|---|
| Første migrering fra intakt eldre lagring | JSON erstattet; førstegangsmarkør uferdig | Hashavvik; lukket HTTP-avslag |
| Ny historisk alias | JSON erstattet; gammel markør | Hashavvik; lukket HTTP-avslag |
| Fullføring av migrering | Complete=true skrevet; gammel markør | Hashavvik; lukket HTTP-avslag |
| Ny historisk alias, begge filer ferdige | Hashmarkør erstattet | Intakt par; eier/offentlig fungerer, fremmed skjermes |

Før hvert drap prøves Items, Views og Latest med autentisert A/B, både egen og
manipulert UserId, samt anonym og offentlig kontroll. Direkte elementruter
har egne positive eier-/offentligkontroller og negative fremmedkontroller.
Det ferdigskrevne paret får samme kontroller etter hver oppstart.

Ved de tre inkonsistente parene prøves disse listene og direkte A-/B-/
offentligdetaljer igjen etter hver oppstart. Autentiserte kall får **404**,
anonyme lister **401**. Svarene inneholder ingen undersøkte private/offentlige
prøvetitler, biblioteknavn, strukturerte element-/rotreferanser eller privat
lagringssti. Ingen ETag, Last-Modified, Content-Disposition, Content-Range eller
Accept-Ranges forekommer i avslagene. Listegatens forespørselsteller bekrefter
at de autentiserte listekallene når produksjonsgrensen. Uavhengig offentlig
serverinfo svarer fortsatt 200.

Den ekstra private aliasen er faktisk skrevet til JSON i begge aliasløp.
Begge filene forblir byteidentiske med tilstanden ved drapet gjennom to
oppstarter: ingen automatisk reparasjon, rekonstruksjon eller lydløs
tilbakerulling skjer. Offentlig innhold blokkeres også ved inkonsistens;
prøven beviser ikke avgrenset karantene for bare én samling.

De 321 observasjonene inkluderer oppsett, tilgang, grense-/drapskontroller,
filavlesning og oppstart. De er ikke 321 uavhengige HTTP-kall. Plugin og fixture
bygger med 0 feil og 0 advarsler. Tidligere Windows-komponentbevis og denne
native Linux-prøven er separate testlag; [Windows-rapporten](REPORT.md) beholdes.

## Regenerering og opprydding

Kjør fra repo-roten med de eksisterende lokale Docker-imagene:

```powershell
dotnet build verification/PersonalChannels/PersonalChannels.csproj -c Release --no-restore
python verification/FollowUp/PrivateInventory/CrashRecovery/Test-LinuxNative.py
```

Harnessen gjenbruker oppsett-/tilgangsfunksjoner fra
`LinuxBarrier/Test-NativeServer.py` gjennom en valgfri oppfølgingscallback.
Den vanlige Linux-matrisen beholder standardport og vanlig testløp.

Mellom tilfellene gjenopprettes bare det opprinnelige **paret** av syntetiske
scope-filer mens testserveren er stoppet. Native DB, profiler og bindinger
tilbakerulles ikke. Dette er isolering av testtilfeller, ingen anbefalt
reparasjonsprosedyre for brukersamlinger.

Server, relé, internt nettverk og hele det anonyme volumet er fjernet.
Separate navne-/volumoppslag bekrefter fravær i evidensens `Cleanup`.
Testbygg, baseline-paret og rå serverlogger ligger bare i ignorert `bin/`.
Portable bevis inneholder ingen tokens, innloggingspassord eller rå logger.

## Gjenstående støtte-/gjenopprettingsarbeid

Prosessdrap ved disse fire grensene er nå prøvd på Linux/native og Windows-
komponentlaget. Dette er ikke strømbrudd, lagringsenhetsfeil, alle mulige
skriveavbrudd eller garanti for varighet ved tap av katalog-/diskbuffer.
Windows native-serverdrap, andre faktiske builds, øvrige kildeendringsracer,
konkurrerende patcher og koordinert backup/gjenoppretting er fortsatt utenfor
beviset. Automatisk reparasjon er ikke implementert, og ingen sterkere generell
personverngaranti eller løsning på øvrige åpne A–J-hull følger av prøven.
