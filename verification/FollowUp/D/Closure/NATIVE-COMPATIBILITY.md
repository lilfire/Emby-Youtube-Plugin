# D7: andre native build og kontraktbinding

Sluttkandidaten er prøvd med Emby 4.10.1.0 på Windows og Linux samt 4.10.0.40 på Linux. På sistnevnte kontrollerte hver av de seks prøvene alle 73 metodebindingene med nøyaktig assembly-hash og signatur. De seks prøvene omfatter rutene, klientene, aktive kilder, TCP-mottrykk, byteområder og kildebytter. [Sluttmanifest](FINAL-20261227.json)
Det andre Linux-testbildet er uforanderlig identifisert som
`emby/embyserver@sha256:3aafff933d3f28d23ed0bc201022abe71c0aa80deb17177566c726b9bbc686c6`.
Faktisk serverversjon skal være 4.10.0.40. Den eksisterende testbuilden er
4.10.1.0 på Windows og Linux. Oppstart, transport og nedstenging kjøres i
egne fixtures. Ingen av bildene installeres på Lilflix.

Den komplette offline-inventeringen sammenligner 62 707 felles native
metodesignaturer. Av 715 utvalgte produksjonskontrakter er alle oppløste
instruksjoner, lokale variabler, unntaksregioner og deklarerte typestrukturer
identiske. 72 har ulike rå IL-hasher på grunn av metadatareferanser.
`NATIVE-4100040-COMPATIBILITY-AUDIT-20261226.json` registrerer hele utvalget.

`Generate-NativeContractAliases.py` genererer en etterprøvbar tabell med
eksakt assembly-filhash, full metodesignatur, faktisk gammel IL-hash og
tilsvarende 4.10.1.0 Linux-hash. Produksjonens Canonical-funksjon bruker
tabellen bare på Linux og når alle disse vilkårene stemmer. Ukjente
assemblies, signaturer og bodyer beholder sin faktiske hash; de eksisterende
native strukturelle kontrollene gjelder fortsatt. Windows følger sin
tidligere hashbane. Det finnes ingen global union av tillatte body-hasher.

Den separate kontrollen av hele Emby.Server.Sync.dll avviste korrekt første
oppstart på 4.10.0.40. Denne feilen er bevart i Failures/NativeSyncPin-20261226,
selv om den faktiske prosessen allerede bekreftet alle 72 metodealiaser.
Ingen transportgodkjenning utledes fra denne oppstarten.

Før den nye eksakte Sync-filpinnen ble lagt til, ble den administrerte
modulen re-emittert med Cecil. Alle seksjoner unntatt unmanaged .rsrc er
identiske etter eksplisitt normalisering av MVID, assembly-versjon,
file-/informational-version og versjoner på fire navngitte avhengigheter
(MediaBrowser.Controller, Model, Common og Emby.Sqlite). Typer, metode-/felt-
flagg, konstanter, andre attributter, referanseidentiteter og administrerte
ressurser inngår i sammenligningen. PE-headere, debug og ReadyToRun-maskinkode
er ikke likhetsbevist. Den fullstendige native DLL-en må likevel ha den
eksakte filhashen; normaliseringen brukes bare i offline-auditen.
Se NATIVE-4100040-SYNC-MANAGED-SECTIONS-AUDIT-20261226.json.

19 andre metoder har forskjellige oppløste instruksjoner. De mottar ingen
aliaser basert på denne sammenligningen. Gjennomgangen av forskjellene gir
følgende vurdering og behov for faktisk runtime-regresjon:

| Gruppe | Observert forskjell mellom gammel og nyere build | Relevans for verifisering |
|---|---|---|
| FFmpeg initialinfo | Tre ekstra logglinjer for brukerens lyd-/tekstvalg i nyere build | Faktisk progressive/universal/HLS-encoding og dekoding kreves |
| HTTP header-parser | Nyere build bruker ordinal søk og håndterer manglende avsluttende headerseparator | Native live-/providertransport må prøves; direkte IL-likhet beviser ikke transitive kall |
| Kestrel | Konfigurert tidsgrense endres fra tre til to minutter | D6s faktisk målte mottrykk, kansellering og last beholdes som eget krav |
| Bibliotek-SQL | SortParentIndexNumber-betingelse flyttes til helper; søk får endret closure-referanse | Native eier-/fremmed-/offentlige katalog- og publiseringskontroller beholdes |
| CanDelete | ShareLevel-utregning flyttes fra lokal variabel til argumentstakken | Profil/livssyklus og opprydding må verifiseres; ingen hashgodkjenning av denne metoden gis |
| Spillelister, sju metoder | Closure-/state-machine-numre endres; metadatarefresh samles i egen helper og tilføyes ved fjerning | Eksisterende native spilleliste-/referansevakter beholdes; positiv transport alene dekker ikke disse hendelsene |
| TV/provider, fire metoder | Ny kanselleringssjekk, kreditt-deduplisering, endret fingerprint-helper og sesongrefresh | Endrede metoder holdes utenfor aliaslisten; ikke påstått dekket av video-transportmatrisen |
| SMB | Direkte SMB2-store-kall erstattes med interface-kall | Lokale original-/I/O-prøver beviser ikke fjern-SMB-atferd |
| Lokalisering | En ekstra kulturkode | Ingen ny transportautoritet; native oppstart og ordinære API-kontroller beholdes |

Faktiske runtime-resultater registreres separat med DLL-/kildehash,
observert serverversjon, image-ID, full 72-metoders runtime-audit, mottatte
og dekodede medieartefakter og verifisert sluttopprydding. Dette dokumentet
og offline-likhetene alene lukker verken D7 eller hele D.

## Ny gjennomgang 27. desember 2026

`a5c81c5` binder også Emby-metoden `HlsGetCommandLineArguments` for
privat lyd-HLS uten videospor. Den kontrollerte varianten lar den native
kommandobyggeren behandle lyd uten å lese en kodek fra et manglende
videospor. Den gjelder bare når gjeldende privat lydforespørsel og
nøyaktig aktiv native tilstand stemmer. Ordinær video og offentlige
forespørsler går gjennom eksisterende kode.

[Oppdatert sammenligning](NATIVE-4100040-COMPATIBILITY-AUDIT-20261227.json)
bekrefter 716 av 716 valgte kontrakter, derav 73 med avvikende rå
IL-hash. Generert kode med råhashene for forrige versjon er eksplisitt
utelatt som kilde til nye forventninger. Før justeringen ga den gamle
GetAudioCodecs-oppføringen et ekstra treff på en annen metode i
4.10.1.0, LibraryManager.GetItemTypes. Det treffet gir ingen ny tillatelse.
De 72 tidligere oppføringene er uendret. Bare kommandobyggeren ble lagt
til, med fullt metodenavn, parametere og assembly-hash.

```powershell
$D = 'verification/FollowUp/D/Closure'
python "$D/Generate-NativeContractAliases.py" --audit "$D/NATIVE-4100040-COMPATIBILITY-AUDIT-20261227.json" --check
```

[Den isolerte Linux-kjøringen](GOAL-LINUX-4100040-ROUTES-20261227.json)
verifiserte alle 73 signaturene i prosessen og 1 167 rutekontroller på
4.10.0.40. Denne kjøringen har DLL-hash `4D4DE151…`.
