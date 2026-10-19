> Historisk delrapport. Gjeldende kandidat, sluttstatus og avgrensninger: [sluttrapporten](REPORT.md).

# Rating, offentlig userdata og faktisk Refresh-kø

Undersøkelsen avklarer native bivirkninger for de prøvde rutene. Den er
ikke en fullført tilgangsrettelse. Fremmed Refresh av en privat video
når fortsatt den native provider-køen og holder TODO-punktet åpent.

`MUTATION-CONTRACT-EVIDENCE.json` og
`MUTATION-CONTRACT-BASELINE-EVIDENCE.json` bruker samme verktøy på kandidat
`32FE8FF6…` og frossen gammel DLL `8BB3D115…`. Hver har 31 beståtte
oppsett-/readbackkontroller og 15 separate bivirkningsobservasjoner.
Funnene nedenfor er ikke telt som bestått isolasjon. Feltet
`MutationIsolationVerified` er eksplisitt false.

| Native HTTP-forespørsel | Faktisk resultat i begge kjøringer |
|---|---|
| A setter favoritt på offentlig video, egen URL | 200; bare A sin lagrede IsFavorite endres |
| A setter/sletter favoritt, men URL-en oppgir B | 200; bare autentisert A sin lagrede tilstand endres; B er uendret |
| B setter favoritt på samme offentlige video | 200; bare B sin tilstand endres, med uavhengig A-positivkontroll |
| A rating-set på egen privat eller offentlig video | 200; ingen lagret Rating- eller userdata-endring |
| B muterer A sin private favoritt | 404; ingen userdata-endring |
| A Refresh av egen privat video | 204; providerens QueueRefresh fullfører én køinnsetting |
| B Refresh av A sin private video | **204; providerens QueueRefresh fullfører én køinnsetting** |
| Anonym, gyldig Refresh av privat eller offentlig video | 401; ingen observert provider-køinnsetting |

Favorittforventningen er kontrollert både når A sin tilstand allerede er satt
og fra ryddet tilstand. B har sin egen positive mutasjon. Dermed skyldes
fraværet av fremmed endring ikke bare en idempotent operasjon eller en
ubrukelig state-adapter. Dette avklarer de konkrete favorittrutene; det er
ikke et nytt bevis for alle PlayedItems-/UpdateUserData-varianter.

Den native rating-helperen `UpdateUserItemRating(string,string,bool?)`
ignorerer bool-argumentet og returnerer eksisterende userdata. IL-hash
`F2C3F05BC1EA774F2AA91FB0697BA3D21EB3AA47ECCE5705BC03800BB73AF1F0`
står i `VIEWS-NATIVE-AUDIT.json`. Native no-op er avklart; en fungerende
rating-set-funksjon er ikke levert av pluginen.

## Faktisk Refresh-bivirkning

En fixture-prefix og -postfix observerer den ekte
`Emby.Providers.Manager.ProviderManager.QueueRefresh(long, MetadataRefreshOptions, RefreshPriority)`.
De endrer ingen argumenter, returverdi eller native utførelse og hopper
ikke over metoden. Observeren begrenses til eksplisitt armerte syntetiske
video-ID-er. Den native metodehashen er
`117B0C802853556D7DA93CE6E27941C2E2C0D5A759AC9E8C6A1E90C6C30D5339`.
Readback viser at metoden faktisk er returnert, ikke bare at API-et ga 204.
Dette beviser køinnsetting, ikke ferdig metadataarbeid eller alle rekursive
bivirkninger.

Første prøve brukte MetadataRefreshMode=None/ImageRefreshMode=None og fikk
400 uten køinnsetting. Den beholdes i `MUTATION-EFFECTS-EVIDENCE.json`.
Den gyldige prøven bruker FullRefresh/ValidationOnly og tom POST uten JSON-
objekt. `MUTATION-VALID-REFRESH-EVIDENCE.json` bevarer denne avklaringen før
den utvidede kontraktprøven. Det gamle anonyme statusavviket kan derfor ikke
brukes som bevis for at en anonym aktør nådde en faktisk refresh-kø.

Nåværende reference-gate registrerer ikke RefreshItem blant sine mål.
Det konkrete hullet er fremmed, autentisert Refresh av private referanser.
Rettelsen må også vurdere native mediekildeutvidelse, rekursjon og faktisk
køgrense; bare en ny DTO-sjekk er ikke et fullstendig slikt bevis.

## Isolasjon og gjentakelse

Samme ferske Linux 4.10.1.0-fixture og egne worktree-bygg som øvrige Closure-
prøver. To ordinære kontoer, offentlig positivkontroll, syntetiske medier,
ingen Google og ingen produksjonsmonteringer. Hashene er uendret før/etter
og lest fra serveren. Egne containere, relé, nettverk og volum er fjernet
med fraværskontroll. Ingen endring på Lilflix.

```powershell
python verification/FollowUp/A/Closure/Test-MutationEffects.py --worktree C:/git/.codex-worktrees/emby-A-closure-20261016 --output verification/FollowUp/A/Closure/MUTATION-CONTRACT-EVIDENCE.json
python verification/FollowUp/A/Closure/Test-MutationEffects.py --worktree C:/git/.codex-worktrees/emby-A-closure-20261016 --plugin verification/FollowUp/FinishFive/bin/candidate/Emby.YouTubePlugin.dll --output verification/FollowUp/A/Closure/MUTATION-CONTRACT-BASELINE-EVIDENCE.json
python verification/FollowUp/A/Closure/Collect-MutationEvidence.py
```
