> Historisk delrapport. Gjeldende kandidat, sluttstatus og avgrensninger: [sluttrapporten](REPORT.md).

# GetItems: større blandede samlinger og sider

Utvidelsen i TODO A er utført. `PREPARATION-LARGE-ITEMS-EVIDENCE.json`
har **1 401/1 401 beståtte native kontroller** på Linux Emby 4.10.1.0,
DLL `D9386B3E1FA681381766CB8AC3F4B941545C6845342D81A83BCB97E1DEAF0A1E`.
De etterfølgende endringene i Refresh-/spillelisteautorisasjon er separate;
ny samlet sluttkandidat må fortsatt gjennom sin utgivelsesregresjon.

Prøven oppretter 512 native private Movies for hver av A og B, og 128
offentlige Movies. Originale, faktisk skannede Movie-filer kommer i tillegg.
Forventede ID-sett kommer fra seed-readback og de opprinnelige native
identitetene, ikke fra svaret som skal testes. Aktiv eier har 642 tillatte
filmer. Etter A sin profilsletting har A bare de 129 offentlige filmene;
B beholder 642. Native brukere har brede bibliotekrettigheter.

Begge rutealiaser, `/Items` og `/Users/{UserId}/Items`, er prøvd med
SortName og DateCreated, stigende og synkende. Hele tillatte ID-settet,
unikhet, native total og faktisk sortering verifiseres. Sidestørrelser 1,
31 og 127 dekker start, midte, siste element og forbi siste element.
Alle 127-sidene sammenlignes samlet for manglende/dupliserte rader.

IsPlayed, IsUnplayed og IsFavorite bruker faktisk lagret userdata med
private og offentlige markeringer for A og uavhengige B-kontroller.
Blandede eksplisitte A-/B-/offentlige ID-er og manipulert UserId prøves
før og etter tilbakekalling og etter native serveromstart.

## Native telling og beholdte feilprøver

Native returnerer total 0 når startposisjonen ligger forbi siste rad.
Dette er observert både med frossen gammel DLL `8BB3D115…` i
`LARGE-ITEMS-NATIVE-COUNT-BASELINE.json` og med den nye kandidaten i
`LARGE-ITEMS-MOVIE-ROOT-EVIDENCE.json`. Disse opprinnelige, feilede
forventningsprøvene beholdes. Den beståtte kontrakten krever korrekt
filtrert totaltall på ikke-tomme sider og native total 0 etter siste rad.
Ingen konsistent, uendret total på tomme sider hevdes levert.

De første seed-prøvene brukte homevideos-røtter med kunstige Movie-rader.
Native Movie-spørringer ga da null. Den beståtte prøven bruker faktisk
Movie-bibliotekoppsett, på samme måte som de tidligere Similar-prøvene.
Dette er et oppsettavvik, ikke en positiv personvern- eller rutekontroll.

`LARGE-ITEMS-FINAL-EVIDENCE.json` og
`LARGE-ITEMS-DIAGNOSTIC-EVIDENCE.json` bevarer senere sporadiske 404 ved
native metadataendring (`InventoryChanged`). Ingen avslag ble prøvd om
igjen. Den beståtte kandidaten reserverer en sammenhengende kilde-lesing
under beregning og en avgrenset overlevering til HTTP-skriveren.
Et svar som stopper før skriving, slipper reservasjonen og må validere
versjonen på nytt ved senere skriving. Full objektkontroll under endelig
leselås beholdes. Dette opphever ikke kravet om egen belastningsprøve.

## Omfang og gjentakelse

Dette lukker utvidelsesoppgaven for store GetItems-sider og de nevnte
sorteringene/filtrene. Det er ikke et bevis for alle mulige native filtre,
langvarig belastning, andre serverbuilds eller alle klienter. Slike krav
beholdes i de respektive øvrige oppgavene.

```powershell
python verification/FollowUp/A/Closure/Test-LargeItems.py --movies --worktree C:/git/.codex-worktrees/emby-A-closure-20261016 --output verification/FollowUp/A/Closure/PREPARATION-LARGE-ITEMS-EVIDENCE.json
```

Egne worktree-bygg, container, relé, nettverk, loopback-port 18131 og ferskt
anonymt datavolum. Alle egne Docker-ressurser er fjernet med fraværskontroll.
Produksjons-/fixture-DLL-er er lest tilbake som identiske før/etter.
Ingen Google eller Lilflix inngår i denne prøven.
