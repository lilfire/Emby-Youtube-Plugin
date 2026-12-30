# J – serverversjoner, plattformer og distribusjon

## Sluttkontroll 29. desember 2026

**J er lukket for det avtalte x64-omfanget.** Tolv isolerte serverkjøringer
bestod 519 av 519 kontroller på samme pakkede DLL. Windows bestod 149,
Linux 370. Alle 24 pakkekontrollene bestod. [Sluttmanifestet](FINAL-20261229.json)
inneholder kommandoene, portene, kontrollene og identitetene til bygg og
testoppsett. [Installasjonsplanen](INSTALLATION-PLAN.md) beskriver
tilgangskontroll, driftsvilkår, tilbakeføring og utgivelse.

| Prøve | Windows 4.10.1.0 | Linux 4.10.1.0 | LinuxServer 4.10.3.0 |
| --- | ---: | ---: | ---: |
| [Konflikt og tap av tilgangskontroll](Test-Platform.py) | 35 | | 49 |
| [Beskyttet lagring, verktøy og oppgradering](Test-Platform.py) | | 32 med overgang til 4.10.3.0 | |
| [Avbrudd under kopiering og etter indeksering](Test-Platform.py) | | | 51 |
| [Avbrudd under nedlasting](../E/Native-Journal.py) | | 12 | |
| [Profil, sletting og gjenoppretting](../F/Native.py) | 34 | | 46 |
| [Slettet konto, HLS og bibliotek](../E/Native-Journal.py) | 32 | | 75 |
| [Slettet konto, Sync, live og bilder](Test-Retirement.py) | 48 | | 60 |
| [Direkteavspilling i Edge](Test-Remote.py) | | | 45 |

### Hva som ble prøvd

1. **Serverkontrakt.** Kontrollmetoden godkjente den faktiske IL-koden til
   `ServiceController.Execute` og avviste et avvik på én byte i en løs kopi
   med samme metodesignatur. Serverfilene var uendret. På 4.10.3.0 ble også
   215 signaturer og hashverdier kontrollert i kjørende Emby.
2. **Harmony og versjonsbytte.** En egen kontroll av tjenestemetoden sammenligner
   installerte Harmony-funksjoner med de forventede funksjonene for lister,
   referanser, hendelser og selve kontrollen. En ekstra passiv funksjon med
   prioritet 900 og fjerning av en påkrevd referansekontroll ble prøvd hver
   for seg på et eksisterende privat bibliotek. Administratorstatus viste
   `DispatchVerified=false`. Eier, fremmed og anonym fikk avslag. Etter ren
   omstart fikk eieren originalen, fremmede ble fortsatt avvist, og offentlig
   innhold virket. Linux-oppgraderingen startet en ny 4.10.3.0-container
   med samme lagring, historikk og plugin som på 4.10.1.0.
3. **Rettigheter.** Linux-konto 1001 leste Embys database. Konto 2000 ble
   nektet tilgang til databasen, historikken, nøkkelen og mediene før og
   etter oppgradering. F kontrollerte private mapper og filer med modus
   0700/0600 samt sikkerhetskopi og gjenoppretting. Dette forutsetter at
   operatøren beskytter hele konfigurasjonsvolumet. Pluginen endrer ikke
   tilgangsrettigheter til andre deler av Emby.
4. **Kontosletting.** Med to kontoer ble native rot, nøkkel, medier og
   staging kontrollert. En ny konto med samme navn fikk ingen arv.
   [Den nye prøven](Test-Retirement.py) hentet et faktisk bilde i endret
   størrelse, lastet ned og kvitterte for en Sync-fil og åpnet en filbasert
   live-kilde. Etter sletting var den avledede bildefilen og attesten borte.
   Gamle referanser til Sync, live, bilder og video ble avvist for begge
   kontoene og anonymt før og etter omstart. B beholdt egen avspilling.
   Den allerede nedlastede klientkopien kunne fortsatt leses. En eldre
   sikkerhetskopi med samme bruker-GUID gjenåpnet ikke slettet innhold
   med bevart ekstern historikk.
5. **Verktøy.** Produksjonen bruker direkteavspilling. Bare prøven med
   eldre lokale biblioteker starter yt-dlp, Node, FFmpeg og ffprobe.
   Versjonskommandoer erstatter den gamle kontrollen av om filer finnes.
   Manglende ffprobe, manglende kjørerett og feil arkitektur/laster ble
   avvist. Et versjonsbytte endret fingeravtrykket, og opprinnelig sett
   ga samme verdi igjen. Oppstartsskript for det offisielle imaget står
   i installasjonsplanen.
6. **Avbrudd.** Linux-serveren ble stoppet brått med en delvis nedlastet
   fil, under kopiering til mediemappen og etter native indeksering før
   aktivering. A fikk fungerende innhold igjen, og B beholdt originalen.
   I en egen [prosessprøve](Program.cs) holdt en lokal HTTP-tjener en
   faktisk yt-dlp-forespørsel åpen. Etter at foreldreprosessen ble avsluttet
   lukket Windows forbindelsen etter 7 ms. På Linux var forbindelsen fortsatt
   åpen etter ett sekund. Etter opprydding med `KillAbandoned` var den lukket
   etter totalt 1 048 ms. Også vanlig oppstart og opprydding uten aktiv
   personlig funksjon kaller nå denne rutinen. Tiden er en observasjon,
   ingen øvre grense.
7. **Plattformer.** Fysisk ARM64, macOS, andre libc-varianter og separat
   Windows-tjenestekonto ble tatt ut av omfanget etter avtale. Windows kjørte
   i tjenestemodus under innlogget konto. Eldre emulering gir ingen
   godkjenning av fysisk maskinvare.
8. **Distribusjon.** [Byggskriptet](Build-Release.ps1) produserte samme DLL
   fra to rene arbeidskopier, bekreftet ZIP-innholdet og skrev separat
   SHA-256. K-kravene er konkretisert i [seks rapporter](release_evidence.py).
   Én bestått observasjon ga avslag. Den eldre pakkebyggeren avviste også
   godkjenningsstatus. Den positive skjemaprøven brukte syntetiske data.
   Ingen tag, GitHub-utgivelse, arbeidsflyt, installasjon på Lilflix eller
   endring av en ekstern server er utført.

### Reproduksjon og grenser

Kildecommit `5ef7e67b1ad4428bdbaa164fca6775a363ee336e`, basert på
`282e443`. Produksjons-DLL `A31172A9AD3C610CD43CEBC0E87BE969457C6C61ED605FA0344F415AAF23EAFC`.
Status er `candidate-not-approved`. Testene gir ingen generell godkjenning
av andre serverbinærer, utvidelser eller klienter. En ukjent eller fjernet
tjenestemetode kan ikke garanteres beskyttet. Hold serveren isolert ved
usikkerhet. Nedgradering til en eldre DLL med svakere kontroller på samme
datarot er utenfor støttet tilbakeføring.

Bygg testprosjektene i egen arbeidskopi med SDK 8.0.416 og Release.
Prosjektene er PersonalChannels, D/Closure/Fixture, E/Fixture, F/Fixture,
J/Fixture og J. Bruk prosjektlokale `bin` og `obj`. Pakkebygget brukte
egne midlertidige Git-arbeidskopier. Legg DLL-en fra verifisert ZIP i
arbeidskopiens `bin/Release/net6.0` og J-verktøyets `bin/Release/net8.0`
etter siste bygg, før testene. Kjør kommandoene fra manifestet fra
repo-roten med gjeldende testskript. Testene krever stoppet WatchState-grunnlag,
de lokale testverktøyene, Docker, Python, FFmpeg, Edge, Playwright og websockets.
Hver prøve brukte egen kopi av serverdata. DLL-hash ble verifisert før
og etter. Prosesser, containere, volumer og midlertidige servermapper ble
kontrollert fjernet. Bygg og lokalt prøvearkiv ligger i den isolerte arbeidskopien.

Produksjonskode håndterte tilgang, HTTP, jobbstatus og opprydding.
Testutvidelsene leverte kontrollerte medier, katalog, filbasert live-kilde,
tidspunkt for avbrudd og Harmony-konflikter. Ingen ekte Google-kall ble
brukt. Nettleseren kom til YouTube-spilleren. Ekstern avspilling inngikk
ikke. De 18 separate komponentobservasjonene inkluderer to demonstrasjoner
av svakheter i en syntetisk Harmony-kontroll. Ingen av disse er telt som
serverprøver.

Under utvikling ble også egne hendelseskontroller og en gammel testutvidelse
registrert som konflikter. Den endelige kontrollen kjenner igjen egne
funksjoner, og forsøkene installerer ikke den gamle prototypen. En tidligere
omstart ga avslag til B på første kall. Oppstartstesten krever nå ferdig
kontroll av tjenestemetoden. Den bruker den ferske administratorøkten i F,
siden den lagrede økten falt utenfor aldersgrensen. Live-prøven følger B
og bruker den autentiserte økten uten å oppgi en annen enhets-ID.
Avvik under utvikling er utelatt fra tallene for de fullførte sluttprøvene.


## Forsiden under bibliotekoppdatering, 29. desember 2026

Etter installasjon av `dfbd33c` fikk Lilflix HTTP 404 på `GetHomeSections`
og `GetUserViews`. Administrasjonssiden viste fortsatt bibliotekene.
Loggen viste `InvalidDataException` og avbrutte kall under `scan`.
Det hjalp å deaktivere pluginen midlertidig. En isolert test på samme
LinuxServer-image gjenskapte 404 for begge brukerne under native
bibliotekskrivinger med 5 000 personoppføringer.

Den nye versjonen tar den eksisterende kildeleselåsen før den bygger
oversikten og overfører låsen til HTTP-svaret. Den kontrollerer fortsatt
objekter, kildeversjon, eier og tilgang ved levering. En manglende
skrivekontroll gir fremdeles avslag på den native serveren.

[Regresjonstesten](Test-HomeInventory.py) bruker ekte Emby-ruter, egne
testkontoer og [syntetiske mediefiler](../D/Closure/Fixture/InventoryLoad.cs).
Med 5 000 personoppføringer fikk begge brukerne HTTP 200 på første kall
under oppdateringen, etter 0,58 og 1,19 sekunder. Begge så offentlige
videoer og egne private videoer. Krysstilgang ble avvist.

Med 63 703 personoppføringer tok første kall 2,63 og 4,85 sekunder.
Begge fikk HTTP 200 under skriving. Første kall etter skrivingen tok
2,33 og 0,88 sekunder. Begge størrelsene bestod 24/24 kontroller.

Release-DLL `5E1F7038BA67F5572BE05946AE8A4A4185F8D6502E1ABBCF05BD8FFCE176FE3C`.
Den bestod 46 komponentkontroller og 145 nettklientkontroller. E-testene
bestod 217 kontroller av kilder, journaler og tilbakekalling og 74
kontroller av konto, HLS og øvrige tilgangsruter. Resultatene gjelder
isolerte servere med syntetiske medier og DLNA 1.5.9.0.

```powershell
dotnet build verification/FollowUp/D/Closure/Fixture/Fixture.csproj -c Release
python verification/FollowUp/J/Test-HomeInventory.py --linuxserver-4103 --people 5000
python verification/FollowUp/J/Test-HomeInventory.py --linuxserver-4103
```

## Emby 4.10.3.0 på Linux x64, 29. desember 2026

Arbeidsgrenen `emby-4.10.3-linux` bygger på `7fdcacd`. Release-DLL
`DE5B5F7BF4192EF4FEFB2563DB9260324132CAA3D06A68B094A99804078CE913`
ble prøvd i isolerte Docker-containere med samme image som Lilflix,
`lscr.io/linuxserver/emby@sha256:c4a09b0defcf0cab1a08021d22dbb64004f6b4140b131604ab56c7f5b2cdd6db`.
Serveren rapporterte 4.10.3.0. Prøvene brukte egne testkontoer, lokale
mediefiler og syntetisk katalog. Edge kjørte på Windows. Klientene brukte
lokal HTTP, og det ble ikke brukt Google-kontoer eller produksjonsdata.

Den tidligere DLL-en stanset arbeideren med `UnsupportedNativeContract`,
`UnsupportedServiceContract` og `UnverifiedListContract`. Den nye DLL-en
aktiverte opprettelse, referanser, lister, Sync, hendelser, sesjoner, globale
utganger og live-strømming. Kildebarrieren og DLNA-kontrollen var aktive.

[Kontrakttabellen](../../../src/Emby/Compatibility/PersonalYouTubeNativeContractAliases4103.cs)
binder metodehash og full signatur til eksakte SHA-256-verdier for seks
DLL-er. [Generatoren](Generate-4103.py) kontrollerer sammenligningsrapportens SHA-256 før
den leser 208 endrede metodehasher med samme oppløste instruksjoner, lokale
variabler, unntaksområder og deklarert typeform. Fem andre kontroller ble
gjennomgått separat for bibliotekspørring, filskriving, WebSocket,
strømoppsett og undertekstformat. DLNA har to egne kontroller. I en kjørende
server stemte alle 215 signaturene og hashene. Ved innlasting fra minne må
også DLNA-modulens MVID stemme med filen på disk. Sync har egen filhash.
`GetSyncJobs` og `GetSyncTargets` har nye kall til `AssertCanManageUser`.

[Tilgangstestene](Access4103.py) bruker de faktiske HTTP-, WebSocket- og
DLNA-rutene. Den eldre kanal-fixturen registrerte to testvideoer uten
spillbare strømmer og utløste `NullReferenceException` i Emby DLNA
`AddVideoResource`. Den ble utelatt fra LinuxServer-oppsettet. Offentlig
DLNA-søk og metadata fungerte etterpå. Private tall-ID-er ga SOAP-feil.
Private GUID-er ga samme rotmappe som en ukjent GUID, uten privat navn
eller ressurslenke. Begge brukerne fikk bare egne hendelser via WebSocket.

### Verifisering

| Kjøring | Bestått |
| --- | ---: |
| [E](../E/Native-Journal.py), DLNA 1.5.9.0, kildeskifte, skadde journaler og profiler, tilbakekalling og omstart | 217/217 |
| E med `--account` og DLNA 1.6.3.0, avspilling, HLS, slettet konto og omstart | 74/74 |
| [F](../F/Native.py) med `--matrix`, innlogging, fremmed bruker-ID, utløpt, sperret, tilbakekalt og slettet konto | 171/171 |
| F, jobbavbrudd, filrettigheter, sletting og ny konto med samme navn | 48/48 |
| [H](../H/Run-H.py), Edge, bilder, hjem, gjenopptak, stopp av aktiv strøm og Sync | 145/145 |

**655/655 kontroller** på 4.10.3.0. En separat regresjonsprøve med E
`--account` på Linux 4.10.1.0 bestod 31/31. I H mottok eieren hele
originalen på 2 200 992 byte med bekreftet SHA-256. Den andre brukeren fikk avslag både på filtilgang og på kvittering for overføring. Den aktive strømmen stanset ved
tilbakekalling. En allerede lastet ned lokal kopi kunne fortsatt leses.
Hver fullført kjøring kontrollerte DLL-hashen og at testcontainer,
testvolumer og midlertidige serverdata var fjernet.

Kommandoer fra repo-roten med eksisterende isolert WatchState-grunnlag,
Docker, .NET 8 SDK, FFmpeg, Python med `websockets` og `playwright`,
Edge og J-verktøyene for medietestene.

```powershell
dotnet build verification/FollowUp/D/Closure/Fixture/Fixture.csproj -c Release
dotnet build verification/FollowUp/F/Fixture/Fixture.csproj -c Release
python verification/FollowUp/E/Native-Journal.py --linuxserver-4103
python verification/FollowUp/E/Native-Journal.py --linuxserver-4103 --account
python verification/FollowUp/F/Native.py --linuxserver-4103 --matrix
python verification/FollowUp/F/Native.py --linuxserver-4103
python verification/FollowUp/H/Run-H.py --linuxserver-4103
```

For 1.6.3.0 la jeg den oppdaterte `Emby.Dlna.dll` med SHA-256
`45395F20A9870FDC1AD3675C8E9B8271197023DFBD0DBDCA1F3B7271E892C52F`
i den midlertidige serverens `plugins`-mappe før oppstart. Standardoppsettet
bruker 1.5.9.0 fra imaget. Prøvene dekker disse Linux-byggene. Andre
4.10.3.0-bygg, fysiske klienter og installasjon på Lilflix er uprøvd.

## Historisk undersøkelse fra oktober 2026

Undersøkelse utført 2026-10-14. **37 komponentobservasjoner og åtte
pakkeobservasjoner fullførte. J sitt samlede ferdigkrav er fortsatt åpent.**
Produksjonskode, allowlists og Lilflix er uendret. Ingen ny kandidat er
installert, publisert eller sendt til GitHub.

## Miljø, versjon og faktisk testinngang

HEAD `e49dc06ec5edf4de3c966a4d49d9cb51419ecfe7`, plugin `2.0.10-alpha.1`,
assembly `2.0.10.0`, .NET SDK `8.0.416`. Prøvd produksjons-DLL SHA256:
`ECCB1B92D991886551DD462B8E99FE1ED31F23C82861910BE234E792BD8E55B0`.
Dette er arbeidskopien med eksisterende endringer fra andre kapitler, ikke
et rent HEAD eller hash av installert Lilflix-plugin.

Windows x64 `10.0.19045` / .NET `8.0.22`: 18 observasjoner.
Linux x64 / .NET `8.0.22` i lokalt Emby-image: 19 observasjoner.
Image-ID, harnesshash, container-gjenskaping og faktisk opprydding finnes i
[PLATFORM-METADATA.json](PLATFORM-METADATA.json). Image-taggen ble ikke hentet
eller oppdatert. Containere hadde nettverk deaktivert, UID 0, egne navn og et
nytt midlertidig volume. Ingen eksisterende container, delt port eller fixture
ble startet/stoppet. **Ingen Emby-server ble startet i denne undersøkelsen.**

[Program.cs](Program.cs) kaller faktisk produksjons-Store, VideoBuffer,
NativeCreationHook og EmbeddedDependencyLoader via eksisterende
InternalsVisibleTo. Native bibliotekadapter er DispatchProxy uten native
metodekjøring. Windows-nedlaster er testprogrammet som ekstern prosess; Linux
bruker en eksplisitt shelladapter. Mediene er 1024 syntetiske bytes, ikke
avspillbare videoer. Ingen ekte Google, yt-dlp, Node eller FFmpeg ble kjørt.
Harmony-prøven bruker en syntetisk metode og samme Harmony 2.4.2 som pluginen.
Den demonstrerer mekanismen, ikke en Emby-rutelekkasje.

## J1 – native kontrakter og serverbuilds

[WINDOWS-NATIVE-INVENTORY.json](WINDOWS-NATIVE-INVENTORY.json) sammenligner
rå metode-IL i lokal portable Emby 4.10.1.0 mot SHA256-litteraler i alle
PersonalYouTube-kilder. 41 metodetreff fordeler seg på Emby.Api (5),
Emby.Drawing (4), Emby.Server.Implementations (26),
Emby.Server.MediaEncoding (4) og MediaBrowser.Controller (2).
[LINUX-NATIVE-INVENTORY.json](LINUX-NATIVE-INVENTORY.json) inspiserer kun
Emby.Server.Implementations fra containerimaget: versjon 4.10.1.0 og samme
26 treff. Det er ikke en full Linux-rutekontrakt eller runtime-test.

Inventaret bruker PEReader, laster ikke serverassemblyene og registrerer
assemblyhash. Treff gjelder bare IL-bytes; signaturer, transitiv oppførsel,
tokenoppløsning og runtime-patching må prøves separat. Native metoder med
ikke-IL-body er ekskludert. Det er ikke undersøkt en annen faktisk Emby-build,
og ingen allowlist er utvidet. SDK 4.9.1.90 er en byggavhengighet, ikke bevis
for kjøring på Emby Server 4.9.

Produksjons-Install avviser en ukjent konkret ILibraryManager-implementasjon
med UnsupportedNativeContract, ContractMatched=false og Installed=false.
RequireAvailable avviser den også. Kodeinspeksjon viser eksakte signatur-/
type-/IL-sperrer i CreationHook, NativeAccess og tilgangsgatene. Et isolert
IL-avvik i en ellers støttet ekte server er ikke injisert og prøvd her.
Avslag på ny publisering er heller ikke en garanti for gamle native private
biblioteker ved unsupported serveroppgradering; tilgangskroker kan mangle.

## J2 – Harmony-konflikt, patch-tap og oppgradering

Prøven har fungerende eierkontroll og fremmedavslag før konfliktene.
En prefix med prioritet 900 og false-retur kan hoppe over den testede
tilgangsprefixen med prioritet 800. GetPatchInfo inneholder fortsatt riktig
owner og MethodInfo. Etter fjerning av konflikt virker kontrollen igjen.
Unpatch av egen prefix fjerner metadata og den faktiske kontrollen; ny patch
gjenoppretter begge. Alle J-patcher er fjernet i finally og lest tilbake.

Dette er en påvist begrensning ved **metadata som runtime-bevis**, ikke
demonstrert utlevering av private Emby-bytes. Production CreationHook sjekker
egen prefix i Snapshot/RequireAvailable; ReferenceGate/StaticSourceGate/
AssetSourceGate og ItemListGate har tilsvarende verifikasjon. Metadata alene
beviser ikke faktisk rekkefølge eller at andre prefixer/postfixer/transpilere
lar kontrollen kjøre. Workerens gatestatus beviser heller ikke alle ruter.

Produksjonsloaderen gjenbruker allerede lastet 0Harmony. Prøven bekrefter
gjenbruk av 2.4.2; en annen plugins eldre/nyere versjon er ikke kjørt.
Forslag til koordinator: pin/valider faktisk Harmony-kontrakt, prøv konflikter
på alle faktiske native innganger, og definer vedvarende karantene ved tap
som også beskytter eksisterende private biblioteker. Ikke stol på en
statusprobe som eneste beskyttelse. Integrasjon krever A/C/D/E/K.

## J3 – avbrudd og miljøvariabler

Begge plattformer prøver produksjonsbufferens cancellation etter faktisk
startet ekstern prosess, med 10 sekunders observasjonsgrense. Oppgaven
avsluttes, stagingfiler fjernes, B-profil er fortsatt aktuell og B-buffer
fullfører etterpå. B med A sin Page avvises før prosessstart. Hash på
positiv A-fil samsvarer med produksjonsresultatet.

Dette er **Buffering-komponentbevis**, også på Windows. Det er ikke faktisk
server-KILL, native JobRuntime-status, orphan-readback av alle underprosesser
eller reell downloader. Linux Preparing-avbrudd gjennom siste ekte Emby-
arbeider er fortsatt uprøvd; historisk Docker-livssyklusbevis er ikke gjentatt.
G sitt påviste pipe-heng etter parent-exit er ikke rettet av denne prøven.

Linux-adapteren krever at både LD_LIBRARY_PATH og LD_PRELOAD er fraværende;
den fullfører og lagrer null for begge. Den aktuelle containeren trenger
derimot /system-biblioteker for et vanlig glibc .NET-apphost. Et første forsøk
med .NET-programmet som child feilet etter stripping med manglende
libpthread.so.0. Endelig test bruker en eksplisitt shelladapter og er merket
slik i rapporten. Dette viser hvorfor administratorens wrapper kan være
nødvendig; stripping er ikke universell kompatibilitet med eksterne verktøy.

## J4/J5 – plattformer, rettigheter, vedvarende lagring og verktøy

En container opprettet et faktisk BusyBox-verktøy (0755) og syntetiske data
(0644) i eget volume. Containeren ble fjernet og erstattet med ny ID.
Ny container kontrollerte begge hasher og kjørte verktøyet fra samme path;
ephemeral testapp var borte. Dette prøver **recreate**, separat fra restart,
men ikke Emby-state, yt-dlp/Node/FFmpeg, verktøyoppdatering eller full restore.

Testcontaineren kjørte UID 0. Den faktiske Emby-tjenestekontoen og en annen
OS-brukers leseadgang er ikke prøvd. F har allerede målt 0755/0644 på
produksjonslageret og brede Windows-ACL-er. J endrer ikke disse rettighetene.
ARM64, macOS, andre libc-varianter og alternative serverbuilds er uprøvd.
Det finnes ingen dokumentert generell arkitektursperre som avviser disse;
de må merkes uverifisert, ikke hevdes automatisk fail closed.

En eksisterende ikke-utførbar verktøyfil avvises først ved Process.Start på
begge OS; staging ryddes. Et vilkårlig kjørbart testverktøy med forventet
output aksepteres. Produksjonen sjekker filtilstedeværelse, ikke verktøyversjon,
arkitektur eller faktisk mediecontainer. J foreslår versjons-/hashmanifest,
begrensede probes i faktisk serverkonto og ffprobe-kontroll før oppgradering.
Media-/prosesslivssyklusrettelser tilhører G/E; konfigurasjonsvisning til I.

## J6/J7 – installasjon, rollback og publisering

Eksisterende Build-ClosedAlphaPackage ble kjørt på aktuelt bygg med status
candidate-not-approved. [PACKAGE-EVIDENCE.json](PACKAGE-EVIDENCE.json) har
ZIP-hash og åtte fullførte observasjoner. [verify_package.py](verify_package.py)
validerer fem tillatte payloadfiler, manifest, prerelease, hash og størrelse,
uten å trekke ut noe. [test_package.py](test_package.py) avviser endret DLL,
traversalsti, duplikat, manglende fil, stabil versjon, feil størrelse og feil
separat archivehash. Tempvarianter er slettet og lest tilbake. En hash fra
samme kanal er ikke autentisert utgiveridentitet, og DLL-versjon er ikke lest
av Python-verifikatoren; eksisterende pakkebygger leser assemblyversjonen.

Pakkebyggeren bygger ikke DLL, binder ikke status til tester og godtar en
Version-parameter uten matching mot InformationalVersion/commit. Forslag til
koordinator: ren commit, eksplisitt build, versjonsbinding, verktøylock og
automatisk verifisering før prerelease-utgivelse. .github/workflows er ignorert
i dagens repo; det må avklares før en versjonert utgivelsesjobb legges der.

[INSTALLATION-PLAN.md](INSTALLATION-PLAN.md) gir konkrete kommandoer og
readback-/stoppkriterier for ren installasjon, oppgradering og rollback.
Den komplette native kjeden er **ikke kjørt**. Sikker rollback må inkludere
slettede kontoer, native private objekter, staging, Sync/live/cache og beskyttet
backup; bare Deleted eller dagens brukeroversikt er ikke nok. F/E/B/C sine
påviste restdata/mismatch betyr at en generell trygg tilbakeføringsgaranti
fortsatt mangler. Ingen eldre tilgangskontroll ble installert i denne prøven.
Ingen ekstern release-status er undersøkt eller hevdet; J publiserte ingenting.

## Reproduksjon, opprydding og begrensninger

Kjør `powershell -NoProfile -File verification/FollowUp/J/Run-J.ps1` fra roten.
Runneren trenger lokal portable 4.10.1.0, lokalt image og SDK; den henter ingen
serverbuild/verktøy og bruker ikke nettverk i containeren. Pakkekommandoer står
i installasjonsplanen. Feil stopper kjøringen. Observed=true betyr reproduksjon;
RequirementMet=false markerer hull og teller ikke som støttegodkjenning.

Windows- og Linux-bevis har Completed=true og TestDataGone=true.
PLATFORM-METADATA bekrefter ContainerGone=true og VolumeGone=true etter faktisk
remove og readback. Ingen Emby-prosess ble startet. Runneren reserverer egne
ubrukte navn og rydder dem også ved feil. Lokale buildfiler, DLL-kopi og ZIP
ligger i ignorert bin; portable leveranse inneholder bare tester, rapporter,
syntetiske observasjoner og hasher, ikke tokens/nøkler/media/rå providerlogger.

Tidlige harnessforsøk feilet på native ikke-IL-metoder i offline inventaret,
et ekstra testmarker som ble beholdt av Release, .NET-childens Linux-loader
og PowerShell-overføring av shellsitater. Disse ble korrigert, egne ressurser
ryddet og hele runneren kjørt på nytt. Ingen ufullført kjøring er bestått bevis.

Åpne ferdigkrav: faktisk annen Emby-build/IL-avvik; native patch-konflikt og
versjonsoppgradering; ekte Linux Preparing/Windows server-KILL Buffering;
ARM64/serverkonto/backuprettigheter; faktisk verktøyoppdatering og native
container-recreate; komplett trygg installasjon/rollback og commitbundet
binær prerelease-prosess. Undersøkelsen er levert, støttegarantien er ikke.
