# D1–D7: aktiv godkjenningsmatrise

Oppdatert 2026-12-26. Hele opprinnelige PLAN.md gjelder. Ingen krav lukkes
ved å erklære manglende støtte eller bare måle avslag. D5 er eneste helt
lukkede punkt. Produksjonsinstallasjon på Lilflix inngår ikke.

| Krav | Nåværende bevis | Arbeid før lukking |
|---|---|---|
| D1 | Fungerende eiertransport og negative kontroller i flere GET-/HEAD-/OPTIONS-matriser; rå filrute og encoder-stop er delvis prøvd | Samlet ajourført rutekart for alle 38 deklarerte rute/metode-par, alternative aliases, forfalskede claims, gamle referanser og Linux encoder-stop |
| D2 | Native dynamisk MPEG4/AAC, universal MP3, adaptive/legacy video-/audio-HLS, native file-backed live-provider og reell FFmpeg | Fullføre provider-/formatmatrisen, herunder fMP4, og samlet tilbakekalling på sluttkandidaten |
| D3 | Betrodd buffer-/publisher-digest; frosne originaler; like langt fremmed innhold; byte-/metadata-/native-åpningsgrenser på begge plattformer | Samlet sluttgjennomgang av original- og avledet I/O på én slutt-DLL, med uendrede artefakter og eksplisitt kravkobling |
| D4 | 204 kontroller per plattform: native Path/Parent/hel bibliotekflytting, gyldige aktive journalendringer, hardlink/inode etter minst 64 KiB, tvungen native identitetssletting og ny generasjon, tre skadede dokumenter gjennom seks omstarter; eksakt A/B/offentlig kontroll og opprydding | Samlet sluttregresjon med D3s rename/symlink-matrise på slutt-DLL. Recovery-kontrakten er dokumentert i RECOVERY-CONTRACT.md |
| D5 | Ekte JobRuntime/SaveForRefresh/VideoBuffer/NativePublisher, kanal-/nøkkelbytte i aktiv publisering, gamle referanser avvist og ny eiertransport; Windows/Linux | Lukket. Behold regresjon på slutt-DLL |
| D6 | 30 sekunders eierkø, kansellering og historiske native TCP-/femminutters belastningsmatriser; utvidede avledede transportprøver | Full gjeldende statisk/dynamisk/HLS/provider-matrise, aktive encoder-/stop-racer, øvrige monitor-/I/O-grenser og sluttkandidatens belastning |
| D7 | To faktiske native builds på samme DLL; mottatt/dekodet media og full runtime-aliasaudit. Suffix-/multiple-range-rettelse har 254 kontroller på Windows og begge Linux-buildene, med 224 bevarte responser per kjøring | Flere codecs, faktisk klientavspilling og samlet sluttregresjon. Build- og de dokumenterte range-kravene har positivt runtime-bevis; se RANGE-CONTRACT.md |

## Verifiserte kandidater etter gjenopptakelse

- `9DACE051...`: 235/239 original-/metadata-/HLS-kontroller, 105/105
  full-refresh-kontroller og 72/72 native metadata-/lagerfeilkontroller.
- `C0F1119D...`: 94/94 hel-biblioteksmutasjon og eiergjenoppretting;
  105/105 lagerfeil og faktisk native restart. Seks omstarter per plattform.
  Linux bruker et eget vedvarende Docker-volume, ikke tmpfs, i restartmatrisen.
- `C9073F26...`: 179/179 senere-I/O, 188/188 kombinert med restart og
  204/204 utvidet med tvungen native identitetssletting og ny publisering.
  De kombinerte prøvene bevarer mottatte body-bytes for uavhengig kontroll.
- Produksjonskildene er uendret mellom de tre ovenstående byggene; ulik commit-identitet
  inngår i DLL-ens byggmetadata. Dette er ikke én uendret DLL på tvers av alle
  historiske kjøringer. En samlet sluttkandidat skal fortsatt prøves.
- `9FB95167...`: native kompatibilitetsendring med eksakte assembly- og
  metodesignaturpinner. 235/239 transportkontroller på 4.10.1.0 Windows/Linux
  og 239 på Linux 4.10.0.40. Alle tre matriser bruker samme DLL. D4s
  restart-/identitetsmatrise har også bestått 204/204 på denne kandidaten.
  GOAL-NATIVE-COMPATIBILITY-REGRESSION-20261226.json kobler alle fem
  matriser til samme DLL og samme produksjonskilder.
- `CA5237EA...`: retter feil suffix-fortolkning for frosne private originaler.
  254 range-kontroller på Windows og begge Linux-buildene; 235 Windows-
  transport-/metadata-/HLS-regresjoner. Se RANGE-CONTRACT.md.

GOAL-*-STORE-RECOVERY-bevisene kontrollerer også at native plugin-DLL-er
forblir byte-identiske gjennom kjøringen. Fixture-only SoftwareFixture
undertrykker de to eksakt auditerte native oppdateringsoppgavene bare i
markerte isolerte testservere. Produksjonspluginens installasjon og tilgangs-
avgjørelser erstattes ikke. Uten dette hentet Emby nyere DLNA i bakgrunnen,
og neste restart hadde en annen kontrakt. Slike mislykkede kjøringer er
bevart og regnes ikke som godkjenning.

## Neste kjøringer

1. Behold den dokumenterte D4-matrisen og RECOVERY-CONTRACT.md i samlet
   sluttregresjon, inkludert eksplisitt ny generasjon ved native identitetstap.
2. Fullfør D1/D2-rutekart og transport-/provider-/encoder-stop-matrisen.
3. Utvid D6 med den ferdige transportkoden; verifiser kø-/I/O-grenser og last.
4. Fullfør D7s klient-/codec-prøver og videre range-grenser. Andre Linux-build 4.10.0.40
   har nå positiv native transport og full runtime-kontroll av 72 eksakt
   bundne aliaser. Se NATIVE-COMPATIBILITY.md, offline-audit av 715/715
   produksjonskontrakter og bevis for hele den pinnede Sync-assemblyen.
   Forskjellige øvrige metoder og utestede flyter gir fortsatt ikke generell
   godkjenning av alle serverfunksjoner.
5. Bygg og prøv én samlet kandidat, oppdater TODO/rapport/manifest, integrer
   lokalt på main og kjør nødvendige regresjoner. Ikke installer på Lilflix.

## Bevarte testdata

Ti avsluttede egenopprettede Windows-kjøringer er flyttet fra D: til
`G:/git/.codex-fixture-archives/emby-D-goal-20261226` for å frigjøre plass.
`relocation-manifest.json` dokumenterer innholdshash og filantall før/etter.
Disse arkivene bevarer også rå, lokale testdata og skal ikke committes.
Restore til den opprinnelige D:-banen kreves før et gammelt path-bundet
fixture-resultat kan kjøres gjennom sin opprinnelige recorder igjen.
Ytterligere tre avsluttede senere-I/O-kjøringer er flyttet samme sted med
egen `relocation-later-io-20261226.json`, innholdshash og filantall før/etter.
