# F — profiler, nøkler og brukeridentitet

## Sluttkontroll 28. desember 2026

**Alle sju punkter er lukket.** [Sluttmanifestet](FINAL-20261228.json) viser
kontrollene, oppryddingen og SHA-256 for én produksjons-DLL bygget på
`fc6f716` med F-endringene. De ti isolerte serverkjøringene brukte Emby
4.10.1.0, port 18285 på Windows og 18283 på Linux. Arbeidsmappen var
`C:/Users/lilfire/.codex/worktrees/f883/Emby-Youtube-Plugin`. Byggene lå i
`bin/Release/net6.0` og testprosjektenes egne `bin` og `obj`.
Hver kjøring hadde egne serverdata, medier og ekstern historikk.

| Kontroll | Windows | Linux |
|---|---:|---:|
| Profil- og diagnostikkruter | 159 | 159 |
| Forsinket transport, deaktivering og sletting | 33 | 36 |
| Samlet sikkerhetskopi og gjenoppretting | 27 | 32 |
| Servernøkkelrotasjon | 16 | 19 |
| Kontosletting med nedlasting avslått | 19 | 22 |
| Lager og katalog | 44 | 41 |

**522 serverkontroller og 85 lagerkontroller besto.** I tillegg besto 229
profilkontroller, 126 E-kontroller og 75 G-kontroller i Windows.
Oppryddingen bekreftet at testserverne, volumene og de midlertidige
servermappene var borte. Testene brukte syntetiske Google-svar og lokalt
generert video med yt-dlp, Node og FFmpeg. HTTP-autentisering, kontoer,
profil, arbeider, publisering, bibliotek og avspilling var produksjonskode.
Testadapteren styrte transportpauser og tidspunktet for en sesjons utstedelse.

### Resultater og driftsgrenser

1. **Kontosletting.** `UserDeleted` trekker tilbake profilen og varsler
   eierens kø. Oppstart finner også manglende kontoer. Oppryddingen fjerner
   kryptert API-nøkkel, kanaler, bibliotekrot, medier, staging og attesterte
   avledede filer. En slettet profil beholder identitetene som trengs for
   å sperre gamle referanser. Oppryddingen virker også med nedlasting avslått.
   En ny konto med samme navn fikk egen GUID, tom profil og 404 på A-videoen.
2. **Gjenoppretting.** En stoppet kopi omfattet kontoer, policy, native
   bibliotek, profil, nøkkel, journal, bindinger og medier. Etter sletting
   og tilbakeføring med samme GUID forble A slettet, også etter ny omstart.
   B beholdt ID, profil og videobyter. En endret fil med samme lengde og en
   feil rot-GUID ble avvist i komponentprøvene.
3. **Samtidighet.** Forsinkede svar fra `playlistItems` ble holdt mens
   A ble deaktivert og senere slettet. Arbeideren kansellerte A. B fullførte
   sin egen pågående jobb. En lagt inn stagingfil ble fjernet sammen med
   sin generasjonsmappe. Etter reaktivering startet A med et nytt lagringskall.
4. **Filrettigheter.** Emby kjørte som UID 1001 i Docker med egne
   private volumer. Alle undersøkte mapper og filer hadde 0700 og 0600.
   UID 2000 ble nektet innsyn i profilen, nøkkelen, mediene og backupen.
   På Windows ble tilgangslisten kontrollert mot tjenestens SID og et
   begrenset token fra samme konto fikk avslag ved lesing. J dekker
   øvrige Emby-databaser, tjenestekontoer og tilbakeføring til eldre plugin.
5. **Nøkler.** Lageret autentiserer tidligere profiler før det oppretter
   `encryption.key.id`. Feil eller manglende nøkkel sperrer nye skriveroperasjoner
   med hemmeligheter. Sletting kan fortsatt fjerne nøkkelmaterialet. Prøvene
   dekket avbrudd ved klargjøring og ferdigstilling ved å legge tilbake de
   respektive mellomtilstandene. Rotasjon bevarte begge eiernes revisjoner,
   generasjoner og avspilling. En ny jobb brukte den omkrypterte nøkkelen.
6. **Prosessgrense.** Serveren holder `.writer.lock` gjennom hele levetiden.
   En annen prosess ble avvist under `PublishIfCurrent` og mellom jobber,
   og kunne skrive etter frigjøring. Kravet er én server per datamappe på
   et filsystem med fungerende eksklusive fillåser.
7. **Sesjon og body.** Alle fem rutene kontrollerer aktuell konto og aktivt
   token. Testene brukte anonyme, gyldige, tidsutløpte, deaktiverte,
   tilbakekalte og slettede sesjoner. Rå ugyldige og for store forespørsler
   ga 400 og 413 ved gyldig sesjon, og 401 ved avvist sesjon. Fremmed
   identitet i body ble avvist. Spørringsparametre endret ikke eieren.
   Administrator fikk 200 på diagnostikk og vanlig bruker 403.

### Vedlikehold

- **Sikkerhetskopi.** Stopp Emby og bruk en dedikert, adgangsbegrenset
  mappe. På Windows kjøres [Protect-Backup.ps1](Protect-Backup.ps1) mot
  backupmappen under riktig konto før kopiering. På Linux brukes
  `umask 077` og en privat mappe med 0700. Kontroller 0600 på arkivet.
  Utelat `.writer.lock`. Behold den nyeste eksterne historikken i
  `EMBY_YOUTUBE_HISTORY_ROOT` eller den etablerte standardplasseringen.
  En tilbakeføring av historikken sammen med en eldre kopi kan oppheve
  tilbakekallinger. Behold samme datasti og tjenestekonto.
- **Gjenoppretting.** Legg tilbake én sammenhengende kopi med serveren
  stoppet. Opprett en tom `restore-media.request` i `data/youtube-personal`
  når kopieringen har gitt mediemappene ny identitet. Ved oppstart
  kontrolleres native rot, bindinger, kildestier, lengder og SHA-256 før
  nye katalogidentiteter registreres. Ved avvik beholdes forespørselen.
  Kontroller at den er fjernet før ordinær drift.
- **Rotasjon.** Stopp serveren, ta en privat kopi og opprett en tom
  `rotate-encryption-key.request` i samme mappe. Ved oppstart verifiseres
  profilene, nye krypterte verdier klargjøres og servernøkkelen erstattes
  atomisk. Ved avbrudd beholdes forespørselen for videre behandling.
  Kontroller at den er fjernet og at begge eierne kan starte en oppdatering.
  En eldre nøkkel må bare gjenopprettes sammen med de tilhørende profilene.
- **Sesjonsalder.** `PersonalYouTubeProfileSessionMaxAgeDays` i pluginens
  XML er valgfri. Standardverdien 0 følger Emby. Testserveren brukte 30
  dager og et aktivt token med utstedelsesdato 31 dager tilbake. Grensen
  gjelder de fem rutene. Emby kan gjenbruke et eldre token ved innlogging
  fra samme enhet. Bruk et nytt token etter utløp.

### Reproduksjon

Bygg `verification/PersonalChannels/PersonalChannels.csproj` og
`verification/FollowUp/F/Fixture/Fixture.csproj` i Release. Kjør
`python verification/FollowUp/F/Run-Closure.py --windows` og samme
kommando uten `--windows` for Linux. Disse bruker den eksisterende
stoppede WatchState-fixturen, D-verktøyene og Docker-imaget
`codex-emby-d-verified:4.10.1.0`. Kjør `StoreChecks.csproj` i Release på
Windows og publiser den som selvstendig linux-x64 for en isolert .NET 8
container med UID 1001, `umask 022` og uten nettverk. Sluttprøven brukte
samme produksjons-DLL i begge miljøer.

## Historisk undersøkelse 14. oktober 2026

Undersøkt 2026-10-14. Produksjonskode og Lilflix er uendret. Undersøkelsen er
utført; full godkjenning av F er fortsatt åpen for punktene nedenfor.

## Miljø og faktisk testinngang

- Commit `e49dc06ec5edf4de3c966a4d49d9cb51419ecfe7`, versjon `2.0.10-alpha.1`.
  Produksjons-DLL SHA256
  `AD5D3A3BC97308A085AD5BAB71911F54D25E2C37C7553E12FDA39DE449AEB0D8`.
  Lokale endringer fra andre kapitler i testfixture var allerede til stede;
  dette er ikke en påstand om et rent checkout.
- Native integrasjon: Windows x64, isolert Emby **4.10.1.0**, to faktiske vanlige
  kontoer, faktisk HTTP-autentisering, produksjonens `PersonalYouTubeService`,
  `Store`, `Jobs`, `JobRuntime`, `Catalog`, buffer, native publisering og tilgangskroker.
  Fixture-DLL SHA256
  `F890627BFB0BD1438536C7C4EF2D79A75CDFB5B195228C30F19D143C22EFD0FD`.
- Testadapter: eksisterende `ProductionBufferedPublication` starter produksjons-
  arbeideren med syntetiske Google-katalogsvar og begrenser utvalget til én video.
  Faktisk yt-dlp/Node/FFmpeg-medieuthenting og native avspilling kjøres.
  Dette er **ikke ekte Google Data API**, en fysisk klienttest eller normal
  automatisk arbeideroppstart fra plugin-konfigurasjonen.
- Lager/katalog: eget kjørbart testprogram refererer samme produksjons-DLL,
  uten kopiert lagerimplementasjon. Windows .NET 8 og Linux x64 self-contained
  .NET 8 i lokal Emby-containerimage, nettverk deaktivert, UID 0, umask `0022`.
  Linux kjører **ikke Emby-serveren**. Testcontaineren får kun testprogrammets
  publiserte filer som skrivebeskyttet mount; ingen serverdata eller nøkler.
  Image-ID og hashes finnes i [STORE-METADATA.json](STORE-METADATA.json).
  Image har loader i `/lib`; testcontaineren får en `/lib64`-symlink for apphost.

## Resultater

| Område | Resultat | Bevis og begrensning |
|---|---|---|
| Identisk nøkkel og kanal, to eiere | Bestått i komplett prøvd kjede | Separate samlinger, generasjoner, jobber og native røtter. Begge eierstrømmer ga 200 og 565499 bytes; fremmedstrømmer 404. |
| Deaktivert konto | Bestått for nye forespørsler | Policy lest tilbake. Alle fem profil-/diagnostikkruter ga 401, også gyldige og ugyldige skrivebodyer. B-strømmen virket mens A var deaktivert. Reaktivert A fikk positiv avspilling. |
| Native tokenrevokering | Bestått for prøvd sesjon | Faktisk `Auth/Keys`-sletting. Alle rutene avviste gammel token med 401. Ny A-token ga fungerende eieravspilling. |
| Kontosletting, samme navn med ny GUID | Tilgangsprøver bestått; fysisk oppbevaring påvist | Gammel konto fraværende ved native readback. Gamle sesjoner ga 401. Ny konto fikk Absent/revisjon 0/ingen nøkkel; gammel video ga 404. B beholdt profilhash og avspilling. Gammel A-profil og mediemappe ble liggende. |
| Manipulert identitet | Bestått for fem deklarerte ruter | GET MyProfile/MyJob med B-identitet returnerte autentisert A. Fremmed eierfelt i begge POST-bodyer ga 400. Vanlig bruker fikk 403 på PersonalServerStatus; administrator fikk 200. Anonym fikk 401. B-profilhash uendret. |
| Profil-/nøkkelendring under native publisering | Bestått i prøvd interleaving | Testens timingkrok pauset faktisk native root-insert. Samtidig HTTP-save med nye kanaler og nøkkeloppdatering ventet på eierlease. B-avspilling fungerte. Etter frigjøring publiserte siste revisjon; mellomgenerasjonens rot og mediemappe ble fjernet. Nøkkeloppdateringen bruker samme syntetiske nøkkelverdi, men øker nøkkelrevisjonen. |
| Sent katalogsvar | Bestått på produksjonslager/katalog | Handleren pauser et faktisk katalogkall ved playlistItems. Separat lagerinstans roterer nøkkelverdi, endrer kanaler eller sletter profil. Det frigitte svaret avvises, og PublishIfCurrent kaller ikke publiseringscallback. B beholder nøkkel og fil. Dette er en komponentprøve, ikke forsinket transport gjennom native serverarbeider. |
| Korrupt kryptert data | Bestått på lageret | Endret GCM-ciphertext kan ikke dekrypteres; B virker. Tom eller tilfeldig 32-byte servernøkkel gir avslag. Ingen hemmeligheter i portable bevis. |
| Nøkkeltap og gjenoppretting | Avslag og restore-grense bekreftet | Manglende nøkkel gir avslag og regenereres ikke ved eksisterende profiler. Matchende nøkkelbackup gjenoppretter dekryptering. Tilbakelegging av gammel profil og riktig nøkkel gjør gammelt snapshot gyldig igjen i lageret. Ingen varig beskyttelse mot slik rollback er bevist. |
| Prosess-/instansgrenser | Flerprosessbegrensning reprodusert | En separat prosess lagrer A mens forelderen holder PublishIfCurrent-låsen inne i callback. Forelderens publisering returnerer true selv om snapshot deretter er foreldet. B-filen er uendret. Låsen beskytter bare instanser i samme prosess; unik tempfil/rename er ikke en flerprosesstransaksjon. |
| Filrettigheter | Ingen eksplisitt hardening; brede lokale rettigheter målt | Linux-lageret opprettet mappe 0755 og nøkkel/profiler 0644 ved umask 0022. Windows-produksjonsnøkkelen arvet BuiltinUsers ReadAndExecute og AuthenticatedUsers Modify fra testmiljøet. Ingen faktisk annen OS-kontos leseforsøk ble kjørt. |

[INTEGRATION-EVIDENCE.json](INTEGRATION-EVIDENCE.json) har 58 observasjoner,
Completed=true. Alle observasjoner med eksplisitt Passed er true; tallet
inkluderer baselineobservasjoner og målinger av oppbevaring, ikke 58 bevis for
universell skjerming. [WINDOWS-STORE-EVIDENCE.json](WINDOWS-STORE-EVIDENCE.json)
har 21 beståtte lager/katalogkontroller. [LINUX-STORE-EVIDENCE.json](LINUX-STORE-EVIDENCE.json)
har de samme 21 beståtte kontrollene og én filmodusmåling. Begge har
Completed=true og TestDataGone=true. [WINDOWS-PERMISSIONS.json](WINDOWS-PERMISSIONS.json)
inneholder sanitert ACL-måling uten lokale kontonavn eller SID-er.

Eksisterende `PersonalYouTubeVerification`-regresjon fullførte 213 kontroller
på aktuell produksjonskode. Bygg av plugin og eksisterende fixture fullførte
uten feil eller advarsler. Summene er ikke et samlet sikkerhetssertifikat.

## Påviste grenser og konkrete integrasjonsforslag

1. **E/G: fysisk opprydding etter kontosletting.** Profilen beholder kryptert
   nøkkel, og mediefiler blir liggende etter native kontosletting. Nye HTTP-kall
   avvises i prøven. Legg til varig kontolivssyklusbehandling som trekker tilbake
   generasjoner og rydder bare den slettede eierens journal, jobber, staging og
   native data. Prøv omstart/recovery og B-kontroll. Testopprydding er ikke
   produktets opprydding.
2. **F/J: lagringsrettigheter og backup.** Store bruker vanlige CreateDirectory/
   FileStream og arvede rettigheter. Linux 0644 betyr ikke OS-eierisolering når
   foreldrestien er traverserbar. Windows-funn gjelder testmaskinens arvede ACL,
   ikke alle installasjoner. Bestem støttet serverkonto og håndhev/valider
   privat profilmappe og nøkkel (typisk 0700/0600 på Unix og eksplisitt begrenset
   ACL på Windows), også for eksisterende installasjoner og backup. Gjør det
   sammen med J før en driftsgaranti gis. Ikke bytt global nøkkel i eksisterende
   profiler uten versjonert migrering og kontrollert rollback.
3. **E/F: samlet restore-kontrakt.** Lagerets revisjon er inne i den gjenopprettede
   JSON-filen, uten ekstern anti-rollback-epoke. Et gammelt profil-/nøkkelpar kan
   derfor ikke avvises ut fra lageret alene. Prøv profil, nøkkel, journal,
   bindingsdata og native bibliotek samlet; definer mismatch og samme GUID
   gjenopprettet. Dagens test av ny GUID beviser ikke dette.
4. **F/G/J: én skriver per datamappe.** To serverprosesser over samme lagring er
   ikke støttet av dokumenterte låser. Enten håndhev én prosess, eller innfør
   plattformprøvd eksklusiv prosesslås/transaksjonslager for alle berørte lagre.
   Bare å låse profilfilen vil ikke gjøre journal/native-publisering atomisk.
5. **F/G: videre timingbevis.** Kombiner forsinket katalogtransport og native
   arbeider i én test, prøv kontosletting/deaktivering mens arbeidet kjører,
   tilbakekalling av A mens B har pågående arbeid og gamle svar etter omstart.
   En 300 ms uferdig HTTP-oppgave ved faktisk oppnådd native pause dokumenterer
   dette interleavinget; den er ikke full race-dekning.
6. **F/I: autentiseringens tidsgrense.** Revokert og slettet konto er prøvd.
   Tidsutløpt native sesjon er ikke konstruert eller bevist. Utvid gyldig/ugyldig
   bodymatrise med rå malformed/oversized JSON under alle relevante
   autentiseringstilstander. Tidligere profileruteprøver er historisk støtte,
   ikke en ny full matrise for siste integrasjon.

Ingen produksjonsrettelse ble integrert på grunnlag av undersøkelsen. F sine
eierfiler `PersonalYouTubeStore.cs` og `PersonalYouTubeService.cs` er lest;
avhengige produksjonsmoduler er undersøkt for kontrakter. Forslag til andre
fileiere står ovenfor. Det er fortsatt ingen generell godkjenning av restore,
flerprosess, OS-brukerisolering eller ekte Google gjennom hele kjeden.

## Reproduksjon og opprydding

Fra repositoriets rot, når delt fixture/server/port er ledig:

```powershell
dotnet build verification/PersonalChannels/PersonalChannels.csproj -c Release --no-restore
powershell -NoProfile -File verification/FollowUp/F/Run-F.ps1
powershell -NoProfile -File verification/FollowUp/F/Run-Store-F.ps1
dotnet run --project verification/PersonalYouTubeStore/PersonalYouTubeVerification.csproj -c Release --no-restore
```

Native skript bruker den eksisterende fixture med guarded tekstsøm; ingen annen
agents kildefiler er endret. Det krever eksisterende isolert Emby-oppsett og
medieverktøy. Run-Store-F trenger lokalt Dockerimage og .NET SDK; bare native
medieuthentingen i Run-F bruker faktisk nettverk.

To tidlige harnessfeil ble korrigert: deaktivert fremmed sesjon gir 401, ikke
404; testens biblioteksjournal brukte feil oppslagsnavn for `a-pending/a-latest`.
Journalens eksakte syntetiske eiersti ble reparert før kontrollert opprydding.
Etterpå fullførte ny native kjøring med readback. Første Linux-apphost brukte
feil libc/loader; endelig test bruker glibc og dokumentert symlink i egen
container. Ingen av de ufullførte forsøkene regnes som bestått evidens.

[FINAL-CLEANUP.json](FINAL-CLEANUP.json) bekrefter UsersGone, LibrariesGone,
MediaGone, FixtureGone og GuardGone. Det tidlige fixture-resultatet hadde
ServerStopped=false; en senere kontroll bekrefter **ServerStopped=true**,
JournalGone=true og ProfilesGone=true. Lagerets midlertidige data ble slettet
med readback på begge plattformer. Docker-testcontaineren er fjernet, bekreftet
i STORE-METADATA. Ingen hovedserver eller eksisterende Dockercontainer ble
endret. Nye portable filer inneholder bare syntetiske resultatdata og hashes;
tokens, nøkkelmateriale, rå server-/providerlogger og mediefiler ligger ikke i
leveransen.
