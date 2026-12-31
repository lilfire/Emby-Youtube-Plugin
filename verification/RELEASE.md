# Installasjon og utgivelse for personlig YouTube

Planen gjelder `1.0.0` på x64. Se [testoversikten](../docs/verification.md)
for testomfang. [Installasjonsveiledningen](PersonalChannels/package/INSTALL.md)
og [begrensningene](PersonalChannels/package/KNOWN-LIMITS.md)
følger med i pakken.

## Opprett utkast i GitHub Actions

1. Kontroller `Version` og `AssemblyVersion` i [prosjektfilen](../Emby.YouTubePlugin.csproj).
   Oppdater også versjonen i veiledningene som følger pakken.
2. Åpne [Draft release](https://github.com/lilfire/Emby-Youtube-Plugin/actions/workflows/release.yml),
   velg **Run workflow**, velg `main` og start kjøringen.
3. Vent til begge CI-jobbene og utkastjobben er grønne. Arbeidsflyten
   stopper hvis `main` har flyttet seg eller versjonen allerede har en
   tagg, en utgivelse eller et utkast.
4. Følg lenken i sammendraget til det upubliserte utkastet. Det har en
   frittstående `Emby.YouTubePlugin.dll`, en ZIP med samme DLL og en
   `.sha256` for hver fil. Jobben laster ned alle fire filer og sammenligner
   dem med testresultatet. Ved feil må du kontrollere om et delvis utkast
   ligger igjen før du kjører på nytt.

Bare versjoner med `-preview.N` merkes som forhåndsutgave. ZIP-en har status
`candidate-not-approved`. Behold utkastet upublisert mens pakken testes.
Arbeidsflyten publiserer aldri og installerer ingenting på Emby.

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
   syntetiske kontoer og eget innhold. Følg installasjonsveiledningen
   for et tomt dataområde og separat historikk.
2. Bruk nøyaktig DLL fra arkivet. Kontroller SHA-256 på serveren både
   før start og etter stopp. Les serverversjon, `DispatchVerified` og
   alle tilgangskontrollene i administratorstatus. Verifiser offentlig
   innhold, eget innhold, fremmed konto og anonyme forespørsler.
3. Prøv omstart, kontosletting, avbrutt jobb og tilbakekalling. Kontroller
   at en annen OS-bruker ikke kan lese database, profil, nøkkel eller backup.
4. Ved ukjent serverkontrakt, bortfall av tilgangskontroll eller uavklart
   inventar skal serveren forbli isolert eller stoppet. Den ekstra sperren på
   `ServiceController.Execute` kan avvise også ordinære kall ved konflikt.
   En ukjent eller helt fjernet tjenestemetode kan ikke beskyttes fra samme
   metode. Fjern konflikten, start rent og gjenta alle tilgangsprøvene.

## Full manuell godkjenning

En ansvarlig gjennomgår originalresultatene og oppretter
én JSON-fil per rad i [kontrollmatrisen](FollowUp/J/release_evidence.py).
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
& "$j/Build-Release.ps1" -Commit $commit -Status release-ready -ApprovalEvidence $reports -Output "$j/bin/approved.json"
```

Bruk `preview-ready` for versjoner med `-preview.N`.
Kontroller også godkjent ZIP mot egen SHA-256 og gjenta pakkekontrollene.
Arkivhash kan endre seg selv om DLL-en er identisk.

## Publisering

Publisering er et eget manuelt steg med eksplisitt godkjenning.
For **1.0.0** er det gitt et eget unntak for publisering etter bestått
CI på Linux og Windows. Bruk de uendrede CI-filene, behold status
`candidate-not-approved` og opplys om manglende manuell gjennomgang og
kjente begrensninger i utgivelsesnotatene.

Ved full manuell godkjenning brukes
samme SDK, operativsystem og linjeskift som i Windows-jobben. Kontroller
at godkjent DLL har samme SHA-256 som DLL-en i utkastet. Erstatt ZIP-en
og dens kontrollsum med den kontrollerte pakken med status `release-ready`
eller `preview-ready`.
Oppdater utkastteksten med serverbygg, plattformer, begrensninger og
gjenopprettingsplan. Knytt taggen `v<Version>` til den godkjente commiten.
Last ned alle vedlegg igjen og kontroller tagg, commit, manifest, arkiv-
og DLL-hash før manuell publisering.
