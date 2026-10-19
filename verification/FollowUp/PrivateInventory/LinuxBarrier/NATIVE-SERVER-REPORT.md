# Linux native database og HTTP — 2026-10-15

Neste del av første åpne A-punkt er undersøkt i en faktisk, isolert Linux
Emby-server. To komplette matriser bestod: **103/103** før skriverautorisasjon
og **105/105** etter skriverautorisasjon. **En ekstra gjentakelse fikk HTTP-
tidsavbrudd på første Items-kall etter omstart. Årsaken er ikke avklart.**
Oppfølging: Avviket er senere gjenskapt og rettet i kandidat `69A4DC67…`.
Se [rettelsen og nye bevis](VIEW-READ-REPORT.md). Denne rapporten bevarer
resultatene for den tidligere kandidaten og lukker ikke hele TODO-punktet.

## Identitet og avgrensning

- Lokal kandidat, assembly `2.0.11.0`, SHA256
  `AA29FAFA04DA6662D988476F308BCE38A05FD73A9DFD07DD03774C0793F9B333`.
  Bygg av plugin og fixture: 0 feil, 0 advarsler. Ingen produksjonskode er
  endret i denne oppfølgingen; den eksisterende lokale kandidaten er prøvd.
- Arbeidstre basert på `25515a35db945842b648aa06af6e9dd992088f2d`.
  Bevisene lagrer kildehasher, fixture-hash og installert DLL-readback.
- Emby **4.10.1.0**, Linux x64, .NET **8.0.28**, lokal image-ID
  `sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2`.
  Begge native kontrakt-DLL-ene er hashet fra den kjørte containeren.
- Faktisk Emby-prosess, faktisk SQLite-bibliotekdatabase, faktiske HTTP-
  tjenester og native StreamWriter. I/O hoppes ikke over. Kun fault-varianten
  injiserer et skriverunntak før SaveItems-kroppen for å prøve finalizeren.
- Fixture oppretter syntetiske brukere/biblioteker og registrerer referanser
  med produksjonens NativeBindings gjennom den eksisterende testadapteren.
  Dette er ikke en full NativePublisher-/jobb-/Google-publiseringsprøve.
  Eksperimentell PrivacyGuard er deaktivert under tilgangsmatrisene.
- Ingen Lilflix-, HA-, TV-, ekte Google- eller produksjonsdata er brukt.
  Ingen kandidat er installert på Lilflix. Ingen ytelsesgaranti måles her.

## Faktiske prøver

Begge ordinære brukere har brede native mapperettigheter. A- og B-eiernes
egne private videoer og views er positivkontroller; fremmed eier, manipulert
UserId og anonym bruker er negativkontroller. Items kontrollerer også telling
og returantall. Svarene kontrolleres for fremmede navn og identitetsreferanser.
Offentlig native video kontrolleres for begge brukere gjennom alle fasene.
Gatens teller og aktiv kildebarriere leses rundt hvert autentiserte listekall.

Matrisene dekker Items, Views og Latest i fem faser: aktiv, etter native
skriving, etter kildevekst, etter profilsletting og etter faktisk container-
omstart. Native prøver bekrefter også:

- Kildeoversikten bygges og gjenbrukes; faktisk SaveItems og oppdatering av
  CollectionFolder-innstillinger endrer kildeversjonen og utløser ny oppbygging.
- Produksjonens skriverlease er aktiv før native SaveItems. Både normal
  database-retur og injisert feil frigir den og endrer versjonen.
- En native skriver i annen kontekst venter på en kilde-leselease og fullfører
  etter frigivelse. Transaksjonsskriving avvises uten venting ved aktiv leser.
- En ekstra A-fil skannes inn og observeres i native biblioteket gjennom
  fixture-proben. Den mangler bevisst binding og returneres derfor ikke til
  noen av brukerne; tellingen er null. Eksisterende eierinnhold og offentlig
  video fungerer fortsatt. Faktisk native sletting bekreftes med både
  item- og fil-readback. Dette dekker vekst/sletting, ikke vilkårlig flytting.
- Før skriverkontroll: profilsletting lagres mens faktisk HTTP-skriver er
  pauset. Svaret blir 404, nøyaktig `Items not found.`, 16 bytes og uten de
  undersøkte entity-headerne.
- Etter skriverkontroll: profilslettingen venter på eierleasen. En uavhengig
  B-profiloppdatering fullfører. A-svaret fullfører med eget privat innhold,
  deretter lagres slettingen og leasen er frigitt.

[Før skriverkontroll](NATIVE-SERVER-EVIDENCE.json) og
[etter skriverkontroll](NATIVE-SERVER-WRITE-LEASE-EVIDENCE.json) er separate,
komplette løp. Observasjoner er verktøyets kontroller, ikke et antall unike
produksjonsruter eller uavhengige serverbuilds.

## Åpent avvik ved gjentakelse

[Tidsavbruddsbeviset](RESTART-TIMEOUT-EVIDENCE.json) beholder det ufullførte
løpet: 86 beståtte observasjoner, deretter `TimeoutError` etter 35 sekunder
på første A-Items-kall i Restarted-fasen. Barrieren og listen var nettopp lest
tilbake som installert. Ingen mislykket listeobservasjon ble telt som bestått.
Den påfølgende komplette matrisen bestod, men opphever ikke avviket.

Den opprinnelige feilkjøringen hadde ingen ekstra statusdiagnostikk ved
tidsavbrudd. Det er derfor ikke avgjort om ventingen oppstod i HTTP-reléet,
native oppstart/database, kildeoversikten eller en annen serverkjede. Det er
ikke påvist personvernlekkasje av dette tidsavbruddet. Verktøyet lagrer nå
feiltype, rutefamilie og separat listestatus ved nye feil, uten rå svar/tokens.
Denne årsaken er nå avklart i den lenkede oppfølgingen; beskrivelsen her gjelder
det opprinnelige forsøket før ny diagnostikk og rettelse.

De første oppsettforsøkene avdekket også manglende porttilgang på Docker
Desktop sitt interne nettverk, tidlig lesing før plugininstallasjon var ferdig,
og en readiness-query som traff pågående skanning. Disse er rettet i
testoppsettet. Bare readiness kan gjenta 404; selve tilgangsmatrisen gjentar
aldri en feil. Ingen av oppsettforsøkene regnes som komplett verifikasjon.

## Regenerering og opprydding

Fra repo-roten, sekvensielt, med de to lokale imagene tilgjengelige:

```powershell
dotnet build verification/PersonalChannels/PersonalChannels.csproj -c Release --no-restore
python verification/FollowUp/PrivateInventory/LinuxBarrier/Test-NativeServer.py
python verification/FollowUp/PrivateInventory/LinuxBarrier/Test-NativeServer.py --after-write-check
```

Verktøyet krever fravær av sin egen container og sitt nettverk. Emby får
internnett uten ekstern ruting, begrenset CPU/minne og et nytt anonymt
datavolum. Docker Desktop-tilgang går gjennom et eget HTTP-relé på
`127.0.0.1:18099`; reléet har IP-forwarding deaktivert og videresender bare
HTTP til testserveren. Ingen produksjonsmapper monteres.

Server, relé, nettverk og hele det anonyme datavolumet slettes i finally.
Bevisene bekrefter fravær ved separate Docker-oppslag, også etter timeout-
løpet. Syntetiske brukere, profiler, bindinger, native data og medier ligger
kun på dette volumet og forsvinner med det. Rå logger ligger i ignorert
`bin/native-server/`; portable bevis inneholder ingen autentiseringsdata.

Andre builds, konkurrerende patcher, øvrige mappe-/kilderacer og prosessavbrudd
mellom scope-JSON og integritetsmarkør gjenstår fra det opprinnelige punktet.
Automatisk gjenoppretting av skadet klassifikasjonsautoritet er ikke levert.
