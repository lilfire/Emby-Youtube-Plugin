# Prosessavbrudd ved scope-lagring — 2026-10-15

Windows-prøven av prosessavbrudd mellom scope-JSON og integritetsmarkør er
fullført. **32/32 samleobservasjoner bestod**, sammen med **46/46 eksisterende
komponentkontroller**. Ingen produksjonskode er endret i denne oppfølgingen.
Lilflix og klienter er uendret; ingen kandidat er installert.

## Identitet og faktisk testinngang

Arbeidstreet bygger på `25515a35db945842b648aa06af6e9dd992088f2d` og inneholder
tidligere lokale rettelser. Kandidatens DLL SHA256 er
`69A4DC67C60F500C6C5C8356D3B2C0149D4E5B1FBEC196DF04667EE11BD3AE5B`.
[EVIDENCE.json](EVIDENCE.json) binder prøve og relevante produksjonsfiler med
SHA256. Plattform: Windows 10.0.19045, .NET 8; SDK-adapter 4.9.1.90.
Dette er ingen kjørende Emby-server, native database eller HTTP-test.

Produksjonens `PersonalYouTubePrivateScopes.Persist` utfører begge faktiske
filskrivingene med `Flush(true)` og `File.Move`. En testlokal Harmony-transpiler
setter inn en venting umiddelbart etter de to eksisterende Move-kallene;
den krever at nøyaktig to slike kall finnes. Ingen filoperasjon erstattes.
Foreldreprosessen venter på et signal fra valgt grense, dreper skriveprosessen
med `Process.Kill(true)` og leser de virkelige filene tilbake. Kallet har ikke
returnert til sin innkaller. Testen bruker ikke et kastet unntak som erstatning
for prosessavbrudd, og produksjonens finally får ikke rydde opp.

Før hvert avbrudd prøves produksjonens tilgangsresolver med aktiv eier,
fremmed bruker, anonym og vanlig offentlig element. Journal, bindinger og
profiler opprettes gjennom produksjonslagringen; biblioteket er en eksplisitt
SDK-adapter med tre syntetiske elementer. Ingen ekte Google-transport brukes.

## Resultater

| Avbruddsgrense | Tilstand etter kill | To ferske verifikasjonsprosesser |
|---|---|---|
| Første migrering fra intakt journal/bindinger, etter JSON | JSON med uferdig førstegangsmarkør | Alle fem resolverkontroller kaster InvalidDataException |
| Ny historisk aliasregistrering, etter JSON | Ny JSON og gammel hashmarkør | Samme lukkede avslag |
| Fullføring av migrering, etter JSON | Complete=true og gammel hashmarkør | Samme lukkede avslag |
| Ny aliasregistrering, etter begge erstatninger | JSON og hashmarkør stemmer | Eier Allowed, fremmed/anonym Denied, offentlig Unknown |

De to ferske prosessene per scenario utfører til sammen 40 resolverkontroller;
de 20 førkontrollene kommer i tillegg. De er samlet i de 32 rapporterte
livssyklus-/kontrollobservasjonene, og skal ikke telles som 32 HTTP-kall.
I det ferdigskrevne tilfellet kontrolleres også at den nye aliasen er bevart
i scope-oversikten og at oppslag på den fraværende native referansen avvises.
Begge filenes SHA256 er uendret etter hvert verifikasjonsløp: ingen automatisk
reparasjon eller tilbakerulling skjuler tilstanden.

Avslag ved skadet klassifikasjonsautoritet gjelder også vanlig offentlig
innhold. Dette er forventet fail-closed-oppførsel i dagens kode, og en konkret
tilgjengelighetsbegrensning. Det er ikke bevis for at avslag bare berører den
private samlingen som ble avbrutt.

[REGRESSION.json](REGRESSION.json) er en ny kjøring av den eksisterende
46-kontrollers komponentprøven på samme DLL. Begge prosjekter bygger uten
advarsler eller feil. Den gamle prototypens `CandidateSafeToEnable=false`
i regresjonsfilen er fortsatt et avslag på den prototypen.

## Regenerering, opprydding og begrensninger

Kjør fra repo-roten:

```powershell
dotnet run --project verification/FollowUp/PrivateInventory/CrashRecovery/CrashRecovery.csproj -c Release
dotnet run --project verification/FollowUp/PrivateInventory/Probe.csproj -c Release --no-restore
Copy-Item verification/FollowUp/PrivateInventory/bin/Release/net8.0/IMPLEMENTATION-EVIDENCE.json verification/FollowUp/PrivateInventory/CrashRecovery/REGRESSION.json
```

Alle fire skriveprosesser er avsluttet og ventet inn. Oppsett- og
verifikasjonsprosessene avsluttes normalt; testens midlertidige datarot er
fjernet og fravær lest tilbake (`TestDataGone=true`). Bygg beholdes bare under
ignorert bin/obj. Ingen tokens, medier eller rå serverlogger inngår i bevisene.

Prøven dekker Windows-prosessdrap, ikke strømbrudd, diskkorrupsjon, Linux
fil-/katalogsynkronisering eller faktisk Emby HTTP-avslag etter prosessdrap.
Den stanser etter JSON-erstatning og etter markørerstatning, ikke ved alle
enkeltinstruksjoner under skriving. Linux/native kill-prøve er nå utført med
321/321 observasjoner i en faktisk Emby-server;
[separat rapport](LINUX-NATIVE-REPORT.md) og evidens binder dette testlaget.
Andre builds, konkurrerende patcher og øvrige kildeendringsracer gjenstår.
Automatisk reparasjon av inkonsistent autoritet er fortsatt ikke implementert;
denne testen endrer ingen gjenopprettingskontrakt. Sletting av markøren er
ikke en dokumentert reparasjon. Koordinert backup/gjenoppretting av journal,
bindinger, profiler, scope-par og native data må fortsatt avklares separat.
