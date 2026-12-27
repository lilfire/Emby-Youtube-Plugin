# D1–D7. Sluttkontroll 27. desember 2026

Kildeversjon `415f08fa59968e8c206dcc03e49b03abee53ae04` ble bygget én gang for alle sluttprøvene. Hver testserver brukte pluginfilen med SHA-256 `5BA6E405E8A481C5E1DA38F7EBEFE4F711602A13A9A28D2D4BD70420B9C00543`. Testmodulen hadde SHA-256 `3F728DD53F92F09F0277B46D4B7AEC132BBAB34BC6BC81228C5FF70930B12717`. Manifestet binder 112 produksjonsfiler, testskriptene, de 32 resultatfilene og alle 40 rå resultatfiler til denne versjonen. [Sluttmanifest](FINAL-20261227.json)

| Krav | Resultat og bevis |
|---|---|
| D1 | Alle 38 rute- og metodepar er prøvd på alle tre servere. Eier får sine byte, riktig metadata eller bekreftet stopp. Fremmede, anonyme, servernøkkel, feil identitet og utgåtte referanser prøves per medieinngang. De to stoppmetodene krever en aktiv koder og riktig enhets- og øktpar. Avslag kontrolleres for private referanser, innhold og headere. [Rutekart](FINAL-ROUTES-MAP-20261227.json) · [Ruter](ROUTE-COVERAGE.md) |
| D2 | Dynamisk video, universal audio, adaptiv og eldre HLS, filbasert live-kilde, stopp og tilbakekalling er prøvd med faktisk Emby og FFmpeg. Alle åtte HLS-varianter er dekodet i sin helhet. Segmentene er også hentet i omvendt rekkefølge og parallelt for de fire adaptive variantene. Begge undertittelrutene er prøvd med innebygget tekst og mottatt WebVTT. [Klienter og live-kilder](CLIENTS-AND-PROVIDERS.md) |
| D3 | Originalen spores fra VideoBuffer til NativePublisher, attest, frosset fil og mottatt svar. Ved bytte til like langt B-innhold før frysing avvises A. Etter frysing kan bare den godkjente A-filen leveres. HEAD, 304, nedlasting og direkte filrute prøves også. [Windows](FINAL-WINDOWS-SOURCES-20261227.json) · [Linux](FINAL-LINUX-SOURCES-20261227.json) · [Windows-filrute](FINAL-WINDOWS-FILE-20261227.json) · [Linux-filrute](FINAL-LINUX-FILE-20261227.json) |
| D4 | 204 kontroller på hver plattform dekker journal, Path, begge Parent-nivåer, hel bibliotekflytting, hardlink, identitetstap og gjenoppretting. Linux-prøven omfatter også rename, inode og symlink. Skade på et felles dokument stanser begge private samlinger. Seks omstarter på hvert system bekrefter karantene og eksakt gjenoppretting. [Gjenoppretting](RECOVERY-CONTRACT.md) |
| D5 | Fem publiseringer per system. En ny kanal og en ny nøkkel avløser hver sin pågående publisering. Tre runder med 13 gamle referanser gir 39 avslag. Ny generasjon, B og vanlig bibliotek leverer innhold. [Windows](FINAL-WINDOWS-REFRESH-20261227.json) · [Linux](FINAL-LINUX-REFRESH-20261227.json) |
| D6 | Venting, kansellering og avbrudd er prøvd med aktiv eierlås, statiske filer, fire konverterte transporter, live-leser og aktiv koder. To samtidige klienter belaster hvert system i minst fem minutter. B beholder tilgang og kan lagre profil. [Frister og målinger](WAIT-AND-CANCELLATION.md) |
| D7 | 397 range- og tilgangskontroller og 87 klientkontroller per server. VLC og Windows MediaPlayer viser faktiske bilder og søker i originalen. HLS, MPEG-4, VP8, Vorbis, AAC, H.264, FLAC og MP3 er prøvd. [Byteområder](RANGE-CONTRACT.md) · [Klienter](CLIENTS-AND-PROVIDERS.md) · [Versjoner](NATIVE-COMPATIBILITY.md) |

## Resultater per server

| Server | Ruter | Klienter | Live-kilder | TCP med live-kilde | Byteområder | Kildebytte og HLS | Øvrige prøver | Sum |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Windows 4.10.1.0 | 1 174 | 87 | 185 | 63 | 397 | 235 | 942 | 3 083 |
| Linux 4.10.1.0 | 1 167 | 87 | 185 | 63 | 397 | 239 | 625 | 2 763 |
| Linux 4.10.0.40 | 1 167 | 87 | 185 | 63 | 397 | 239 | 0 | 2 138 |

**7 984 observasjoner** er kontrollert på nytt mot de lokale rådataene. De øvrige prøvene omfatter direkte filrute, eierkø, gjenoppretting, publisering, statisk belastning og fire konverterte transporter. Windows-tallet inkluderer også 266 komponentkontroller. Hver resultatfil beskriver sitt eget omfang. Feltet DClosed i de enkelte opptakene gjelder den isolerte delprøven. Sluttmanifestet fastslår samlet status.

## Omfang og etterprøving

Alle prøver brukte isolerte servere. Windows brukte 18180/18181 og Linux 18182. På Linux ble 4.10.1.0 verifisert mot bildets lag og 4.10.0.40 mot fast bildedigest og 73 metodebindinger. Klientene kjørte på Windows mot alle tre servere. Alle testprofiler og biblioteker ble ryddet, testserverne stoppet og terminaltilstanden kontrollert. Det vedvarende Linux-volumet fra gjenopprettingsprøven er bevart med eksport og hashkontroll.

En observasjon er én registrert kontroll. Den samme handlingen kan inngå i flere prøver. Lagringsprøven og opptaksprøven deler 19 kontroller. De to versjonene av Emby er prøvd i det oppgitte omfanget. Andre serverversjoner, eksterne nettverkskilder og TV-apper ligger utenfor prøvene.

I denne worktreen kan hele dokumentasjonen kontrolleres fra rotmappen med følgende kommandoer.

```powershell
$D = 'verification/FollowUp/D/Closure'
python "$D/Verify-Final.py"
python "$D/Verify-Final.py" --replay
```

Første kommando kontrollerer den versjonerte dokumentasjonen, kildefilene og rutekartet. Den andre kjører alle kontrollskriptene mot de lokale rådataene, kontrollsummer for installerte DLL-er og bevarte medieartefakter. Den krever den opprinnelige D-worktreen med bygg, originalfiler, FFmpeg og ffprobe. Rådataene finnes i `bin/d` og `verification/FollowUp/D/Closure/bin`. Hver prøve har egen mappe. `FinalMatrix.py` viser inngangene og `Verify-Final.py` viser hvilke suffikser sluttprøvene brukte.

Testskriptene krever en stoppet, isolert grunninstallasjon, testmodulene og lokalt verifiserte verktøy. For ny kjøring brukes et ledig nummer i hver serie. Kjør én serie per plattform om gangen. Hver serie starter og stopper sine egne servere.

```powershell
python "$D/FinalMatrix.py" WINDOWS --number 60
python "$D/FinalMatrix.py" LINUX --number 60
python "$D/FinalMatrix.py" LINUX-4100040 --number 60
```

Til ny bygging hører `verification/FollowUp/B/Build-Candidate.py --fixture`, D-fixturen, EmbyFixture og WindowsPlayer i Release. Ny byggmetadata kan endre DLL-hashen. Resultater med ny hash krever et eget manifest. Originale måledata, feilede forsøk og kontrollskript er bevart lokalt.

## Historiske delprøver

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

## Bevarte testdata

Ti avsluttede egenopprettede Windows-kjøringer er flyttet fra D: til
`G:/git/.codex-fixture-archives/emby-D-goal-20261226` for å frigjøre plass.
`relocation-manifest.json` dokumenterer innholdshash og filantall før/etter.
Disse arkivene bevarer også rå, lokale testdata og skal ikke committes.
Restore til den opprinnelige D:-banen kreves før et gammelt path-bundet
fixture-resultat kan kjøres gjennom sin opprinnelige recorder igjen.
Ytterligere tre avsluttede senere-I/O-kjøringer er flyttet samme sted med
egen `relocation-later-io-20261226.json`, innholdshash og filantall før/etter.
