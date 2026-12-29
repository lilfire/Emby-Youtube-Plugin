# Installasjon og utgivelse for personlig YouTube

Planen gjelder lukkede prøver på x64. Se [J-rapporten](REPORT.md) for
prøvde serverbygg og [K-indeksen](../K/INDEX.md) for forskjellen mellom
lukket alfa og bredere støtte. [Installasjonsveiledningen](../../PersonalChannels/alpha-package/INSTALL.md)
og [begrensningene](../../PersonalChannels/alpha-package/KNOWN-LIMITS.md)
følger med i pakken.

## Bygg og kontroll

Kjør i en egen arbeidsmappe med .NET SDK, PowerShell, Git og Python.
Bruk samme SDK og kildecommit i begge bygg. Skriptet oppretter en ren
arbeidskopi for hvert bygg og skriver til `verification/FollowUp/J/bin/release-packages`.

```powershell
$j = 'verification/FollowUp/J'
$commit = (git rev-parse HEAD).Trim()
& "$j/Build-Release.ps1" -Commit $commit -Output "$j/bin/build.json"
$result = Get-Content "$j/bin/build.json" -Raw | ConvertFrom-Json
$zip = Join-Path "$j/bin/release-packages" $result.Archive
python "$j/test_package.py" $zip "$j/bin/package-checks.json"
if ($LASTEXITCODE) { throw 'Pakkekontroll feilet' }
```

Standardstatus er `candidate-not-approved`. ZIP-en inneholder bare
plugin, bilde, lisens, installasjon, begrensninger og manifest. Sammenlign
arkivet med en separat betrodd SHA-256 ved overføring. En lokal kontrollsum
alene bekrefter ikke hvem som ga ut pakken.

## Isolert førprøve

1. Hold prøveserveren utilgjengelig for ordinære klienter. Bruk to
   syntetiske kontoer og eget innhold. Verifiser lagring og historikk før
   oppstart. Eldre lokale biblioteker må beholde all tilgangskontroll.
2. Bruk nøyaktig DLL fra arkivet. Kontroller SHA-256 på serveren både
   før start og etter stopp. Les serverversjon, `DispatchVerified` og
   alle tilgangskontrollene i administratorstatus. Verifiser offentlig
   innhold, eget innhold, fremmed konto og anonyme forespørsler.
3. Ved oppgradering på Linux må den nye containeren få samme datastier,
   serverkonto, private volumer og separat historikk. Prøv omstart,
   kontosletting, eldre referanser og avbrutt jobb. Kontroller at en annen
   OS-bruker ikke kan lese database, profil, nøkkel, mediefiler eller backup.
4. Ved ukjent serverkontrakt, bortfall av tilgangskontroll eller uavklart
   inventar skal serveren forbli isolert eller stoppet. Den ekstra sperren på
   `ServiceController.Execute` kan avvise også ordinære kall ved konflikt.
   En ukjent eller helt fjernet tjenestemetode kan ikke beskyttes fra samme
   metode. Fjern konflikten, start rent og gjenta alle tilgangsprøvene.

### Eldre lokale medier og verktøy

Dagens brukerflyt henter katalogmetadata og spiller av direkte hos YouTube.
Bare de lokale testjobbene bruker yt-dlp, Node, FFmpeg og ffprobe.
FFprobe skal ligge ved siden av FFmpeg. Prøven kjører versjonskommandoene
som serverkonto, med 15 sekunder per verktøy. Ved versjonsbytte under
kjøring krever testjobben ny oppstart. Versjonskontrollen kan ikke bekrefte
avsender eller filintegritet. Kontroller også kilden og filhashene.

I det prøvde offisielle imaget for 4.10.1.0 mangler standardlasteren under
`/lib64`. Bruk ett oppstartsskript per verktøy med riktig navn og målfil.
PyInstaller trenger også `LD_LIBRARY_PATH` ved ny oppstart av prosessen.

```sh
#!/bin/sh
LD_LIBRARY_PATH=/lib exec /lib/ld-linux-x86-64.so.2 --library-path /lib /d-tools/yt-dlp "$@"
```

### Tilbakeføring

Stopp Emby og gjenopprett én sammenhengende kopi under samme verifiserte
tilgangskontroll. Behold siste eksterne tilbakekallingshistorikk og prøv
slettede kontoer, rot, medier, staging, Sync, live og mellomlager før
gjenåpning. Se [F](../F/REPORT.md) for kontrollert gjenoppretting og
[E](../E/RECOVERY-INTEGRATION.md) for journalen. Nedgradering på samme
datarot til en eldre DLL uten disse kontrollene er ikke støttet. En slik
[prøve med 2.0.9.3](FOLLOWUP-REPORT.md) ga en annen bruker private data.
Deaktivering eller `Deleted` alene gir ikke grunnlag for å fjerne kontrollene.
La ukjente data ligge og behold serveren stoppet ved uavklart opprydding.

## Godkjenning av lukket alfa

En ansvarlig gjennomgår originalresultatene mot K-kravene og oppretter
én JSON-fil per rad i [kontrollmatrisen](release_evidence.py).
Hver fil har nøyaktig disse feltene.

| Felt | Krav |
| --- | --- |
| Suite | Én av de seks nøklene i `REQUIRED`, uten duplikater |
| Commit, PluginSHA256 | Full kildecommit og SHA-256 i store bokstaver for samme DLL |
| Completed, CleanupVerified | Begge må være boolsk `true` |
| Checks | Objekt med kontrollnavnene fra matrisen. Alle verdier må være boolsk `true` |
| Evidence | Referanse til gjennomgåtte råresultater eller rapport, uten hemmeligheter |

De tre serverrapportene omfatter Windows 4.10.1.0 og Linux 4.10.1.0 og
4.10.3.0. De tre øvrige dekker direkteavspilling, gjenoppretting og
samlet gjennomgang. Manglende eller mislykkede prøver stopper godkjenning.
En oppsummering er en attest fra den som gjennomgår bevisene. Skriptet
validerer format og binding til binærfilen. Det autentiserer ikke utsteder.

```powershell
$reports = @(Get-ChildItem -LiteralPath $reviewDirectory -Filter '*.json' -File | Select-Object -ExpandProperty FullName)
& "$j/Build-Release.ps1" -Commit $commit -Status closed-alpha-ready -ApprovalEvidence $reports -Output "$j/bin/approved.json"
```

Kontroller også godkjent ZIP mot egen SHA-256 og gjenta pakkekontrollene.
Arkivhash kan endre seg selv om DLL-en er identisk. Den gamle pakkebyggeren
under PersonalChannels kan bare lage en lokal kandidat.

## Publisering

Det finnes ingen automatisk utgivelsesjobb i `.github/workflows`.
Publisering er et eget manuelt steg med eksplisitt godkjenning. Kontroller
at versjonen og taggen er ledige. Opprett en annotert tag
`v<Version>` på nøyaktig godkjent commit. Opprett en GitHub-utgivelse
som utkast med `prerelease=true`, og legg ved den kontrollerte ZIP-filen
og dens separate `.zip.sha256`. Oppgi serverbygg, plattformer, begrensninger
og gjenopprettingsplan. Last ned utkastet igjen og kontroller tagg,
commit, manifest, arkiv- og DLL-hash før publisering som forhåndsversjon.
Ingen av bygg- eller testskriptene publiserer noe.
