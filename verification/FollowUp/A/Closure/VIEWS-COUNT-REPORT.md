> Historisk delrapport. Gjeldende kandidat, sluttstatus og avgrensninger: [sluttrapporten](REPORT.md).

# Views: eksplisitte røtter og native tellersemantikk

Telleravviket er avklart for den prøvde native Emby 4.10.1.0-kontrakten.
Den tidligere forventningen om bare private fixture-views utelot det
offentlige Playlists-viewet. Den nye prøven binder både offentlig bibliotek
og Playlists til faktiske native identiteter, og sammenligner hele ID-settet.
Dette er en korrigert testforventning; ingen produksjonsrettelse var nødvendig.

`VIEWS-COUNT-EVIDENCE.json` og `VIEWS-COUNT-BASELINE-EVIDENCE.json` har
**113/113 kontroller hver**, på henholdsvis kandidat `32FE8FF6…` og frossen
gammel DLL `8BB3D115…`. Kontroller inkluderer felles oppsett og
Items/Views/Latest-positiv-/negativkontroller. Begge DLL-er gir samme
navn, rotroller og totalantall i den nye Views-matrisen.

| Tilstand | A sine Views | B sine Views |
|---|---|---|
| Aktiv | Offentlig bibliotek + A sitt private bibliotek + Playlists = 3 | Offentlig bibliotek + B sitt private bibliotek + Playlists = 3 |
| A-profil slettet | Offentlig bibliotek + Playlists = 2 | Offentlig bibliotek + B sitt private bibliotek + Playlists = 3 |
| Etter omstart | Samme 2 røtter | Samme 3 røtter |

Begge verdier av AllowDynamicChildren inngår. Påstand om den andres UserId
gir den autentiserte brukerens eget ID-sett og telling. Anonyme kall avvises.
Ingen fremmede eller slettede private rot-/video-ID-er inngår i svarene.
Offentlige spillelister opprettes gjennom native API for begge brukere,
slik at Playlists-viewet faktisk finnes og har en positiv kontroll.

## Paging er ikke støttet av denne ruten

Det inspiserte native GetUserViews-DTO-et deklarerer UserId,
IncludeExternalContent, IncludeHidden og AllowDynamicChildren.
`UserViewsService.Get(GetUserViews)` henter hele Folder-arrayet, konverterer
det til DTO-er og setter TotalRecordCount til arraylengden. Handleren bruker
ingen StartIndex eller Limit. Windows-metodens IL-hash er
`723A62E93BC41436CC15F3F4B1443DDF40A0C822BDC31C42557E2593424572AC`.
Full IL står i `VIEWS-NATIVE-AUDIT.json`.

Faktisk Linux-HTTP med Limit=1 og StartIndex 0, 1, 2 og 50 returnerer fortsatt
hele det forventede settet i samme rekkefølge og med samme totalantall,
for begge eiere, begge dynamikkvalg og alle tre livssyklusfaser.
Disse kontrollerer ignorerte pagingparametere; de er ikke positive bevis for
en paginert Views-funksjon.

De tidligere tolv Windows-avvikene og gamle testforventninger beholdes som
historisk feilevidens. Den nye eksplisitte prøven erstatter dem som
tellerkontrakt. Dette er Linux runtime-bevis og Windows IL-inspeksjon;
det påstår ingen ny Windows runtime-kjøring eller universell Views-støtte.
Kilde-/resultat-/skriver-racer og andre native builds vurderes separat.

## Reproduksjon og isolasjon

```powershell
python verification/FollowUp/A/Closure/Test-ViewsCounts.py --worktree C:/git/.codex-worktrees/emby-A-closure-20261016 --output verification/FollowUp/A/Closure/VIEWS-COUNT-EVIDENCE.json
python verification/FollowUp/A/Closure/Test-ViewsCounts.py --worktree C:/git/.codex-worktrees/emby-A-closure-20261016 --plugin verification/FollowUp/FinishFive/bin/candidate/Emby.YouTubePlugin.dll --output verification/FollowUp/A/Closure/VIEWS-COUNT-BASELINE-EVIDENCE.json
python verification/FollowUp/A/Closure/Collect-ViewsEvidence.py
```

Kjør sekvensielt. Egen worktree og egne byggutdata, låst lokalt Linux-image,
loopback-port 18127, ferske anonyme datavolum og ingen produksjonsmonteringer.
DLL-/fixture-hasher er lest tilbake før/etter, og container, relé, nettverk
og volum er fjernet med fraværskontroll. Ingen Lilflix-endring eller Google.
`VIEWS-COUNT-SUMMARY.json` binder kandidat, baseline, kilder, test og audit.
