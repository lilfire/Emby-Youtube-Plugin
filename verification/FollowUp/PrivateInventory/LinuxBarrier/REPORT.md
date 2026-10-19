# Linux-skrivebarriere: årsak og kandidat — 2026-10-15

**Årsaken til `SourceBarrierInstalled=false` er reprodusert:** den utgitte
DLL-en godtar bare Windows-settet av repository-IL-hasher. Sju av 13 hasher
avviker i Lilflix sin Linux-build av Emby 4.10.1.0. Avvisningen skjer før
Harmony-patching. Fullskanningsfallback var derfor forventet oppførsel.

Produksjonskoden har nå en separat, eksakt Linux-kontrakt og begrenset
feildiagnostikk. Kandidaten består Linux runtime-proben og Windows native
regresjon. **Kandidaten er ikke installert på Lilflix.** Full Linux
HTTP-/databaseverifikasjon er senere kjørt: 103/103 og 105/105 i to komplette
matriser, men en ekstra gjentakelse fikk tidsavbrudd etter omstart. Se
[native oppfølgingsrapport](NATIVE-SERVER-REPORT.md). Omstartslåsingen er
senere gjenskapt og rettet i kandidat `69A4DC67…`, med 292 og 258 beståtte
Linux-kontroller over ti omstarter per serie; [rettelse og bevis](VIEW-READ-REPORT.md).
De øvrige støtte-/gjenopprettingspunktene i TODO er fortsatt åpne.

## Identitet og lesediagnostikk

Arbeidstreet bygger på `25515a35db945842b648aa06af6e9dd992088f2d`.
Uendret utgitt baseline, `2.0.11-alpha.1` / assembly `2.0.11.0`:
`2DE94E0F869D303F6E6C2870285B44FCA81852A125EFAE8B3B974C65609C1F66`.
Sluttkandidaten beholder versjonsnummeret og har SHA256:
`AA29FAFA04DA6662D988476F308BCE38A05FD73A9DFD07DD03774C0793F9B333`.
Dette er et lokalt arbeidsbygg, ikke en ny utgivelse.

Eksisterende HA-MCP-konfigurasjon og tidligere verifisert SSH-mål ble brukt
til **lesing** av image-identitet, runtimeconfig og native DLL-hasher på
Lilflix. MCP svarte vellykket. Ingen hovedserverfil, konfigurasjon, container
eller plugin ble endret, og hovedserveren ble ikke startet på nytt.
`EmbyServer.runtimeconfig.json` oppgir .NET 8.0.28. Ingen tokens, webhook-URL-er,
medier eller rå serverlogger er tatt med i bevisene.

De to Linux-DLL-ene fra den lokale Emby-imagen er byteidentiske med Lilflix:

| Assembly | Linux SHA256 |
|---|---|
| Emby.Server.Implementations | `00C8DE4D8DE23C6518ADF92C03D11CC43352310EE90EBF712A414908D9F2FB1D` |
| MediaBrowser.Controller | `30ADF1939F6EB07DE419FCC7C26A810131E1E55850A4C8CD6ABD54C04B959B07` |

Lilflix bruker `linuxserver/emby`, mens runtime-proben bruker den tidligere
lokale `emby/embyserver`-imagen. Likhet i de **to konkrete DLL-ene** er
kontrollert; image, operativsystem, native SQLite-bibliotek og komplett
installasjon hevdes ikke å være identiske. Probe-imagen er låst til lokal
image-ID `sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2`.
Lilflix-image-ID og registry-digest finnes i [kontraktbeviset](CONTRACT-EVIDENCE.json).

## Kontraktundersøkelse og endring

Alle **25** auditerte innganger har samme signatur, static-flagg og dekodede
metodekropp på Windows og Linux: 13 repository-metoder, ti bibliotek-/
mediestimetoder og to CollectionFolder-metoder. Sammenligningen inkluderer
opkoder, løste operander, instruksjons-/grenoffsets, lokale variabler,
stackgrense og unntaksområder. Sju rå repository-hasher avviker på grunn av
metadata-tokenrepresentasjonen; de øvrige 18 rå hashene er like.

`NativeContract/Program.cs` kan nå lese en eksplisitt native mappe og skrive
til separat evidensfil. Den eksporterer dekodede metodekropper, slik at
[Compare-Contracts.py](Compare-Contracts.py) kan kontrollere likheten uten å
starte eller laste Emby. Normaliserte kroppshasher og alle 25 par av rå
IL-hasher er lagret i kontraktbeviset. Normalisering brukes **bare i denne
undersøkelsen**, ikke som en ny runtime-tillatelsesregel.

Produksjonens `PersonalYouTubeNativeSourceBarrier` godtar enten hele det
tidligere Windows-settet eller hele det nye Linux-settet. En vilkårlig
blanding av de to settene er ikke tillatt. Metodeantall, returtypekontroller,
bibliotek-/mappekontrakter og kontinuerlig Harmony-patchkontroll beholdes.
Ukjente kontrakter beholder fullskanningsfallback.

Ny `Lists.SourceBarrierError` skiller blant annet `RepositoryContract`,
`LibraryContract`, `FolderContract`, `PatchLost` og installasjonsfase med
unntakstype. Feltet inneholder ingen forespørsel, privat sti, token eller
rå unntaksmelding. Barriereinstallasjon og feil leses fra samme snapshot.

## Verifikasjon av sluttkandidaten

Bygg av plugin og Windows-fixture: **0 feil, 0 advarsler**. Identisk kandidat-
hash er lest fra Release, Windows-testserverens pluginmappe, komponentprøven
og Linux-proben. [SUMMARY.json](SUMMARY.json) binder disse og kildehashene.

| Lag | Resultat | Faktisk testinngang |
|---|---:|---|
| Linux utgitt baseline | 2/2 forventede observasjoner | Faktiske Linux-typer; produksjonens Install avviser før patching |
| Linux ukjent kontrakt | 4/4 | Separat prosess med feilinjisert forventet Linux-fingerprint; avslag før patching, `RepositoryContract` |
| Linux kandidat | 60/60 | Faktiske native metoder, produksjonens Harmony-prefixer/finalizers, .NET 8.0.28 |
| Windows native | 119/119 uten avvik | Faktisk Emby 4.10.1.0, native database, produksjonsgater og HTTP-skriver |
| Komponent | 46/46 | Produksjonens tilgangs-/lagringskode med SDK-bibliotekadapter |

Linux-proben bruker bevisst uinitialiserte native instanser, med ekte
repository-property og initialisert native SQLite-provider. En testprefix
med lavere prioritet observerer den aktive produksjonsskriveren og hopper
over native I/O. Hver av de 25 faktiske metodene prøves med normal retur og
injisert unntak: skriveren er aktiv før videre utførelse og frigjøres etterpå.
En faktisk native metode venter når en annen kontekst holder leselåsen,
fullfører etter frigivelse og ugyldiggjør gammel kildeversjon. Transaksjons-
skriving uten venting avvises ved aktiv leser. Fjerning av én produksjonsprefix
gir `PatchLost` og ugyldig gammel kildeversjon selv om andre patcher består.

Dette er **ikke** en kjørt Linux Emby-server eller et Linux DB-/HTTP-/
publiseringsbevis. Adapteren og I/O-hoppet er eksplisitte i
[CANDIDATE-RUNTIME.json](CANDIDATE-RUNTIME.json). Baseline og ukjent kontrakt
har egne prosesser og [separate](BASELINE-RUNTIME.json)
[bevis](UNSUPPORTED-RUNTIME.json).

Windows-matrisen bruker to syntetiske private eiere med bred native
mappepolicy og eksperimentell PrivacyGuard deaktivert. Den dekker eier/
fremmed, manipulerte UserId-er, metadata og native kildeendringer, SaveItems,
skriverunntak, leser/skriver-eksklusjon, bibliotekinnstillinger, offentlig
kontroll ved journalfeil, profilsletting og omstart. Se
[WINDOWS-NATIVE-EVIDENCE.json](WINDOWS-NATIVE-EVIDENCE.json).
Komponentbevisets `CandidateSafeToEnable=false` gjelder den gamle forkastede
stifilterprototypen som fortsatt skal avvises, ikke en godkjenning av dette
arbeidsbygget. [COMPONENT-EVIDENCE.json](COMPONENT-EVIDENCE.json) beholder
den opprinnelige, tydelige testbeskrivelsen.

De første runtime-forsøkene manglet SQLite-providerinitialisering i proben,
og et første komponentbygg inkluderte det nye underprosjektet feilaktig.
Probeoppsett og prosjektets Compile-eksklusjon er rettet. Disse forsøkene
regnes ikke som beståtte, og er ikke registrert som produksjonsfeil.

## Regenerering

Behold først den utgitte baseline-DLL-en som `bin/baseline.dll` i denne
mappen. De to native DLL-ene kan leses fra lokal image til `bin/system`;
hashene må stemme med tabellen før Lilflix-likhet hevdes. Fra repo-roten:

```powershell
dotnet run --project verification/FollowUp/PrivateInventory/NativeContract/Inspect.csproj -c Release -- . verification/WatchState/bin/emby-isolated/server/system verification/FollowUp/PrivateInventory/LinuxBarrier/bin/WINDOWS-CONTRACT.json
dotnet run --project verification/FollowUp/PrivateInventory/NativeContract/Inspect.csproj -c Release -- . verification/FollowUp/PrivateInventory/LinuxBarrier/bin/system verification/FollowUp/PrivateInventory/LinuxBarrier/bin/NATIVE-CONTRACT.json
python verification/FollowUp/PrivateInventory/LinuxBarrier/Compare-Contracts.py
dotnet build verification/PersonalChannels/PersonalChannels.csproj -c Release --no-restore
dotnet publish verification/FollowUp/PrivateInventory/LinuxBarrier/RuntimeProbe.csproj -c Release -r linux-x64 --self-contained true -p:RuntimeFrameworkVersion=8.0.28 -o verification/FollowUp/PrivateInventory/LinuxBarrier/bin/linux
powershell -NoProfile -File verification/FollowUp/PrivateInventory/LinuxBarrier/Run-Probe.ps1
powershell -NoProfile -File verification/PersonalChannels/Test-ProductionDiscoveryLists.ps1 -DiscoveryFamily Metadata -InspectSourceInventory -RequireIsolation
dotnet run --project verification/FollowUp/PrivateInventory/Probe.csproj -c Release
powershell -NoProfile -File verification/FollowUp/PrivateInventory/LinuxBarrier/Collect-Evidence.ps1
```

Kontraktsammenligningen krever også den lokale, ignorerte
`bin/remote-platform.json` fra MCP-hashavlesningen. Den portable
kontraktfilen erstatter ikke en ny avlesning hvis målserverens build endres.
Ingen regenereringskommando deployer eller endrer Lilflix.

## Opprydding og gjenstående arbeid

Begge navngitte lokale probe-/uttrekkscontainere er fjernet og fravær er lest
tilbake. Linux-proben hadde nettverk deaktivert, begrenset CPU/minne og bare
testbygget montert read-only; ingen serverdata ble montert. Windows-testens
brukere, biblioteker, medier, profiler og fixture-plugin er fjernet med
readback. Umiddelbar fixture-cleanup rapporterte prosessavslutning pågående;
separat sluttkontroll bekreftet stoppet Emby. Bygg og lokale hjelpefiler er
ignorert. Ingen ekte Google-transport eller privat brukerinnhold er brukt.

Native server-/database-/HTTP-prøve med eier/fremmed, cachegjenbruk,
kildevekst/sletting og skrivergrenser er nå gjennomført i den lenkede
oppfølgingsrapporten. Tidsavbruddet etter omstart er avklart og rettet i den
nyere kandidaten som beskrives i VIEW-READ-REPORT. Kandidaten er
ikke målt på Lilflix, og ingen ny Linux-ytelsesgaranti gis. Andre builds,
konkurrerende patcher som kan hoppe over kontrollkode selv om patchmetadata
består og nye flytte-/kildeendringsracer er fortsatt åpne. Avbrudd mellom
scope-JSON og integritetsmarkør er nå prøvd med fire faktiske Linux-containerdrap,
åtte etterfølgende oppstarter og 321/321 observasjoner;
[avgrensning og bevis](../CrashRecovery/LINUX-NATIVE-REPORT.md).
Automatisk reparasjon av skadet eller
ufullstendig klassifikasjonsautoritet er ikke implementert.
