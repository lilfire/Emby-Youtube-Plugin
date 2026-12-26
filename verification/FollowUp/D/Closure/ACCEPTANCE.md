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
| D7 | Historiske konkrete byte-range-/codec-observasjoner; fungerende mottatt/dekodet media | Suffix/multiple ranges med presise bytes/headere, flere codecs, faktisk klientavspilling og minst to native Emby-builds |

## Verifiserte kandidater etter gjenopptakelse

- `9DACE051...`: 235/239 original-/metadata-/HLS-kontroller, 105/105
  full-refresh-kontroller og 72/72 native metadata-/lagerfeilkontroller.
- `C0F1119D...`: 94/94 hel-biblioteksmutasjon og eiergjenoppretting;
  105/105 lagerfeil og faktisk native restart. Seks omstarter per plattform.
  Linux bruker et eget vedvarende Docker-volume, ikke tmpfs, i restartmatrisen.
- `C9073F26...`: 179/179 senere-I/O, 188/188 kombinert med restart og
  204/204 utvidet med tvungen native identitetssletting og ny publisering.
  De kombinerte prøvene bevarer mottatte body-bytes for uavhengig kontroll.
- Produksjonskildene er uendret mellom disse byggene; ulik commit-identitet
  inngår i DLL-ens byggmetadata. Dette er ikke én uendret DLL på tvers av alle
  historiske kjøringer. En samlet sluttkandidat skal fortsatt prøves.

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
4. Fullfør D7. Pinner for den andre Linux-builden 4.10.0.40 er hentet.
   En full offline audit verifiserer 715/715 valgte produksjonskontrakter:
   identiske oppløste instruksjoner, lokale variabler, unntaksregioner og
   deklarerte typestrukturer. 72 har forskjellige IL-bytehasher; eventuelle
   aliaser må bindes til eksakt assembly-filhash og full metodesignatur.
   19 andre endrede metoder krever vurdering og runtime-regresjon. Dette
   er ikke en runtime-støttegodkjenning.
5. Bygg og prøv én samlet kandidat, oppdater TODO/rapport/manifest, integrer
   lokalt på main og kjør nødvendige regresjoner. Ikke installer på Lilflix.

## Bevarte testdata

Ti avsluttede egenopprettede Windows-kjøringer er flyttet fra D: til
`G:/git/.codex-fixture-archives/emby-D-goal-20261226` for å frigjøre plass.
`relocation-manifest.json` dokumenterer innholdshash og filantall før/etter.
Disse arkivene bevarer også rå, lokale testdata og skal ikke committes.
Restore til den opprinnelige D:-banen kreves før et gammelt path-bundet
fixture-resultat kan kjøres gjennom sin opprinnelige recorder igjen.
