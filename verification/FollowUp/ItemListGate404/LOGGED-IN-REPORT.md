# Oppfølging av innloggede brukeres 404 — 2026-10-15

De tidligere 404-feilene ble ikke reprodusert i denne avgrensede oppfølgingen.
126 isolerte native HTTP-kontroller bestod med eier-/fremmedkontroll,
tomme kilder, gjenbrukt kildeoversikt, rotkilder uten nytt native søk,
profilsletting og omstart. Åtte etterfølgende lesekall på Lilflix ga også 200.
Dette avslutter det konkrete oppfølgingspunktet, uten å bevise at alle
404-årsaker eller andre tilgangshull er borte.

## Identitet og faktisk testinngang

Produksjonskode og installasjon er uendret: `2.0.11-alpha.1`, assembly
`2.0.11.0`, kildecommit `6759f86`, dokumentasjons-HEAD ved testen `25515a3`.
SHA256 lest fra lokal Release, isolert servers pluginmappe og Lilflix:
`2DE94E0F869D303F6E6C2870285B44FCA81852A125EFAE8B3B974C65609C1F66`.
Fixture-hash og full kildecommit finnes i [native bevis](LOGGED-IN-EVIDENCE.json).

Isolert miljø: faktisk Emby 4.10.1.0 på Windows, port 18096. Testen bruker
produksjonens service-, query- og skriverkontroller med den eksperimentelle
PrivacyGuard deaktivert. To vanlige brukere har hver sin syntetiske private
native Video. Native bibliotekstilgang er åpnet for begge og lest tilbake,
slik at vanlig Emby-mappepolicy ikke kan forklare fremmedskjermingen.
Profil-API og bindingskode er produksjonskode; opprettelse og binding av de
syntetiske bibliotekene er eksisterende testadapter, ikke Google-publisering.

## Isolerte resultater

Tre identiske runder per bruker, i hver av fasene aktiv profil, lagret sletting
av A-profil og faktisk serveromstart: 42 kall per fase, 126 totalt.
Hver av følgende sju varianter har 18 kontroller:

| Variant | Kontroll |
|---|---|
| Items | Eget innhold tilgjengelig, fremmede navn/referanser borte |
| Users/{annen}/Items | Autentisert eiers innhold beholdes ved manipulert UserId |
| Tomt søk | 200, null treff og totalantall null |
| Søk etter fremmed video | 200 uten fremmed innhold eller referanser |
| Side langt etter siste treff | 200, tom side; native total er null eller eget totalantall |
| Views | Egen privat rot tilgjengelig; fremmed/tilbakekalt rot borte; total stemmer med listen |
| Latest | Egen video tilgjengelig, fremmed/tilbakekalt video borte |

Etter sletting og omstart er A-innhold borte også for A, mens B fortsatt har
fungerende positiv kontroll. Views kan dessuten inneholde testmiljøets vanlige
offentlige kilder; testen krever korrekt privat medlemskap og konsistent
totalantall, ikke et fast globalt antall views.

Alle 126 kall ga 200 og passerte fersk produksjonskontroll: én serviceinngang,
én faktisk skriver og minst én query-/rotkilde per kall. 125 kall gjenbrukte
produksjonens kildeoversikt. Alle 18 Views-kall hadde null nye query-kall,
men én registrert rotkilde og vellykket skriverkontroll. Dette prøver den
konkrete rotkildeinngangen som også brukes for cachede røtter. Gjentakelse
alene beviser ikke treff i en separat native resultatcache. Andre cachetyper
og andre Emby-builds er ikke godkjent av dette løpet.

HTTP-tidene i dette lille biblioteket var 38–200 ms. Dette er ikke en
ytelsestest med produksjonsstørrelse eller parallelle hjemmekall.

Kjør fra repo-roten med eksisterende lokal testinstallasjon og bygget fixture:

```powershell
powershell -NoProfile -File verification/FollowUp/ItemListGate404/Run-LoggedIn.ps1
```

Testens første forsøk krevde feilaktig at Views bare hadde én rad, selv om
offentlige kilder også er gyldige. Den forventningen ble rettet før sluttløpet.
Det første forsøket regnes ikke som bestått og påviste ingen produksjonsfeil.

## Lesekontroll på Lilflix

[Sanitert bevis](LILFLIX-LOGGED-IN-EVIDENCE.json), kl. 05:25 UTC. Tilkoblingen
brukte eksisterende `mcp_servers.ha` fra lokal Codex-konfigurasjon, med
vellykkede MCP JSON-RPC-svar. Eksisterende HA SSH-tjeneste kjørte lesekontrollen
på tidligere verifisert mål; ingen ny bruker, nøkkel eller privat samling ble
opprettet. En eksisterende aktiv, ordinær og ikke deaktivert brukers sesjon ble
brukt. Tokens, brukernavn, bruker-ID-er, titler, stier og rå logger er ikke med
i de portable bevisene.

| Rute | Første / andre kall | Resultat |
|---|---:|---|
| Items?Limit=12 | 1509 / 1406 ms | 200, 12 treff |
| Views | 1335 / 1427 ms | 200, fire views |
| Latest?Limit=12 | 1457 / 1371 ms | 200, 12 treff |
| Items med søk uten treff | 1328 / 1384 ms | 200, null treff |

HA `embymedia` for Lilflix var `loaded`. Produksjonslisten var installert uten
rapportert feil. `SourceBarrierInstalled=false`, 0 inventory builds/hits:
Linux bruker fortsatt fullskanningsfallback. Under ett sekund er ikke oppnådd
i disse målingene. Nåværende `embyserver.txt` hadde ingen diagnostikklinjer fra
item-list-gaten, `Items not found.`, `ResourceNotFoundException` eller eksplisitt
HTTP 404 i de undersøkte mønstrene. Dette er et øyeblikksbilde av gjeldende logg,
ikke korrelert dekning av alle forespørsler eller roterte historiske logger.
En tidligere prøving av samme lesekontroll ga også åtte 200-svar; tabellen
og bevisfilen viser siste, komplette status-/loggavlesning.

Ingen ny DLL, konfigurasjonsendring, omstart eller feilinjeksjon ble gjort på
Lilflix. Privat eier-/fremmedkontroll gjelder den isolerte testen; den er ikke
utført på hovedserveren. Ekte Google, klientavspilling og øvrige A–K-hull er
utenfor denne oppfølgingen.

## Sluttopprydding

Fixturens API-readback bekreftet slettede testbrukere og biblioteker;
mediefiler, profiler og fixture-plugin ble fjernet. Umiddelbar cleanup-status
hadde `ServerStopped=false` under prosessavslutning. Separat avsluttende
prosesskontroll i runneren bekreftet `ServerStopped=true`, og profiler/fixture
var borte. De tre pluginhashene er identiske. Bare ignorerte lokale
hjelpefiler og bygg ligger igjen. Lilflix ble ikke stoppet.
