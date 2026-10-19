# J – oppfølging av de fem siste TODO-punktene (2026-10-15)

Kapittel J, punktene J3–J7 i [TODO](../../../TODO.md). Alle prøver er isolerte.
Lilflix, HA, ADB og ekte Google API er ikke brukt. Ingen produksjonskode er endret.
Ingen tag, push eller GitHub-utgivelse er laget.

Testet kandidat: arbeidskopiens DLL `7883403A…F8ED02` (samme som
FinishFive), Emby 4.10.1.0. HEAD er `25515a3`. Fixture-endring:
`RecoveryPublish` har fått et testpunkt for pause før publisering og bruker nå
produksjonens staginglayout `generasjon/<oppgave-GUID>/<id>.mp4`.

| Punkt | Bevis | Observasjoner | Resultat |
|---|---|---|---|
| J7 commitbundet bygg | [RELEASE-EVIDENCE](RELEASE-EVIDENCE.json), [PACKAGE-EVIDENCE](PACKAGE-EVIDENCE.json) | 4 + 14 | levert |
| J3 Linux Preparing-KILL | [LINUX-PREPARING-KILL-EVIDENCE](LINUX-PREPARING-KILL-EVIDENCE.json) | 51/51 | bestått |
| J3 Windows KILL under Buffering | [uten staging](WINDOWS-BUFFERING-KILL-EVIDENCE.json), [med staging](WINDOWS-BUFFERING-KILL-STAGED-EVIDENCE.json) | 14 + 14 | bestått |
| J4/J5 tjenestekonto, verktøy, recreate | [LINUX-PLATFORM-EVIDENCE](LINUX-PLATFORM-EVIDENCE.json) | 50/50 | bestått, med påviste hull |
| J4 ARM64 (qemu) | [LINUX-ARM64-EVIDENCE](LINUX-ARM64-EVIDENCE.json) | 31/31 | bestått (emulert) |
| J6 installasjon/rollback | [LINUX-ROLLBACK-EVIDENCE](LINUX-ROLLBACK-EVIDENCE.json) | 52/52 | kjeden er prøvd, med påviste hull |

Alle containere, nettverk, relayer og volumer er fjernet og lest tilbake.
Ingen EmbyServer- eller verktøyprosess kjører etter Windows-prøvene, og de
isolerte profilene er slettet. Diagnosefilene (`*-DIAGNOSTIC.json`) er
mislykkede eller korrigerte harnessforsøk. De er ikke bestått bevis.

## J7 – commit-/versjonsbundet bygg

[Build-Release.ps1](Build-Release.ps1) lager et midlertidig, rent `git worktree`
fra en full commit-SHA og bygger aldri fra arbeidskopien. Bygget bruker
`ContinuousIntegrationBuild`. Skriptet krever at InformationalVersion er
`<Version>+<commit>`, at AssemblyVersion stemmer med prerelease-versjonen og
at csproj har alfaversjon. Manifestet lagrer commit, SDK, Harmony-versjon og
godkjenningsrader. Pakken verifiseres automatisk, og worktreet fjernes.

* Tre bygg av `25515a3` fra ulike mapper ga samme DLL `44DA7522…`
  (reproduserbart). ZIP-hashen varierer med tidsstempel.
* `closed-alpha-ready` avvises uten bevis. Den avvises også med faktisk
  Linux-native bevis for samme DLL, fordi HEAD 2.0.11-alpha.1 har
  `SourceBarrierInstalled=false` (kjent). Bevis med `PluginSHA256` lik
  DLL-en, `Completed` og null feil godtas. Godkjent-veien er bare prøvd med
  syntetisk bevis, og den pakken er slettet.
* [verify_package.py](verify_package.py) leser nå versjonen fra manifestet
  og krever commit og InformationalVersion. Den leser `ProductVersion` fra
  DLL-ens egen ressurs (siste forekomst, fordi innebygd Harmony har sin egen).
  `closed-alpha-ready` uten bundet bevis avvises. Den gamle verifikatoren
  hardkodet 2.0.10. [test_package.py](test_package.py) har 14 kontroller,
  blant annet manglende eller fremmed commit, DLL-/manifestavvik og tre
  ugyldige godkjenningsvarianter.

Åpent: K må bestemme hvilket bevissett som kreves for `closed-alpha-ready`.
Publisering (tag, GitHub-prerelease, separat SHA256-kanal) er ikke kjørt.
`.github/workflows` er fortsatt ignorert.

## J3 – avbrudd på siste bygg

**Linux Preparing.** Den faktiske NativePublisher pauses etter
`CreatePreparingLibrary`. Da er journalen `Preparing` med reservert rot-GUID,
native rot og mediemappe finnes, og staged media ligger i oppgavemappa. Roten
nektes eier og fremmed. Docker SIGKILL ga exit 137, og HTTP-kallet endte med
502. Etter oppstart (alfa på, verktøy bevisst fraværende) roterte
`RepairInterrupted` generasjonen. `CleanupAsync` fjernet native rot,
mediemappe og staging, og jobben endte `Failed/MediaToolsUnavailable`.
Gamle rot-ID-er og søk gir ingen treff for eier eller fremmed. B sin aktive
publisering er uberørt (eierbytes, fremmed 404, jobb Ready), også etter en
ny omstart. Journalposten blir stående som `Preparing`-tombstone.

Fixturefunn (bevart som diagnostikk): med flat staging direkte i
generasjonsmappa godtar publisereren filen, men oppryddingen avviser layouten.
Da feiler den lukket med `RefreshFailed`: roten og mediene fjernes, men den
stagede filen blir liggende. Produksjonens VideoBuffer lager alltid
oppgavemappe, så dette er ikke påvist i produksjonsflyt. Strengere
layoutkontroll i publisereren foreslås for E/G.

**Windows Buffering.** Dette er en faktisk isolert Windows-Emby med
produksjonens JobRuntime/VideoBuffer, ekte yt-dlp/FFmpeg/Node, en offentlig
testvideo og kontrollert katalogtransport. EmbyServer ble drept med
`Stop-Process -Force` mens jobben var `Buffering` og yt-dlp kjørte som barn
av serveren. I varianten med staging lå en delvis nedlasting i staging ved
drapet. Én yt-dlp-prosess overlevde forelderen og avsluttet seg selv etter
0,2–1 s. To stagingfiler (≈560 kB) ble liggende til omstart. Etter omstart
publiserte jobben samme generasjon på nytt, fjernet stagingen, og ga ett
bibliotek. Eier fikk 200, B fikk 404, B sine medier var uendret, og sletting
tilbakekalte. Prosessene ble ikke drept med prosesstre. At orphanen
avsluttet seg er observert, ikke garantert, for eksempel ved nettverksheng.

Åpent: drap under kopiering/native indeksering og under Linux-Buffering med
ekte verktøy, orphan-levetid ved blokkert nettverk, og G sitt pipe-heng.

## J4 – tjenestekonto, annen OS-bruker, backup og ARM64

Emby kjørte som UID/GID 1000 (lest fra `/proc`). Alle personlige filer eies av
tjenestekontoen, men har **0644, og mappene 0755**. **Påvist:** en annen
OS-bruker (UID 2000) i samme container leste `encryption.key`, profil,
journal, `library.db`, `users.db` og private medier. Med umask 0022 blir en
backup laget av tjenestekontoen 0644 og lesbar for den andre brukeren. Dette
bekrefter F sin måling som faktisk lesetilgang. Forslag til F/G (fileiere):
opprett `youtube-personal` med 0700 og filer med 0600 (`UnixCreateMode`),
og dokumenter backup med `umask 077`. Native DB-er styres av Emby og krever
driftsrettigheter på `/config`.

ARM64 ble prøvd med `--platform linux/arm64` under qemu på samme
multi-arch-image 4.10.1.0. Native assemblyer har andre hasher enn amd64
(`4C3ED677…`/`E43B1B58…`), men gates og kildebarriere installeres. 31/31
eier-, fremmed-, anonym- og offentlige kontroller bestod som UID 1000, og
lesefunnet er det samme. Dette er emulering, ikke ARM-maskinvare, og
verktøy er ikke prøvd på ARM64.

Åpent: rettighetsrettelse og ny prøve, ARM64-maskinvare med verktøy, Windows
tjenestekonto/ACL, macOS og andre libc-varianter.

## J5 – verktøy og container-recreate med faktisk Emby-state

Verktøyene er offisielle og SHA256-verifisert ([Fetch-Tools.py](Fetch-Tools.py)):
yt-dlp 2026.08.19 og 2026.07.04, aarch64-build, Node v24.22.0 og
FFmpeg/ffprobe N-127541.

**Påvist:** glibc-verktøy starter ikke direkte i det offisielle
`emby/embyserver`-imaget. Det har `/lib/ld-linux-x86-64.so.2`, men ingen
`/lib64`-interpreter (exit 127). En eksplisitt loader alene feiler etter
produksjonens miljøstripping (`libdl.so.2`). yt-dlp (PyInstaller) starter
seg selv på nytt og trenger i tillegg `LD_LIBRARY_PATH`. En vedvarende
administratorwrapper fungerer:
`LD_LIBRARY_PATH=/lib exec /lib/ld-linux-x86-64.so.2 --library-path /lib <bin> "$@"`.
Med den kjører alle fire verktøyene som tjenestekonto, og ffprobe leser
faktisk mp4/h264.

**Påvist:** produksjonsstatusen kontrollerer bare at filene finnes.
`MediaToolsAvailable=true` både for aarch64-nedlaster (exit 255), ikke-kjørbar
wrapper (126) og manglende ffprobe. Nedgradering og oppdatering av yt-dlp
endrer faktisk versjon uten at statusen endres. Det finnes ingen
versjonskontrakt. Forslag til G/I: en begrenset `--version`-probe i
serverkontoen, ffprobe-kontroll og manifest over versjon/hash.

Recreate fjernet containeren og opprettet en ny ID på samme vedvarende volum.
Server-ID, brukere, native biblioteker, profilgenerasjoner og plugin-hash
var like. Den krypterte nøkkelen dekrypteres likt. Eier fikk B-bytes og
fremmed 404. Forfalsket UserId avslører ikke fremmede elementer. Verktøyene
kjører uendret, og en midlertidig fil i containeren er borte. Ekte nedlasting
i Linux-containeren er ikke kjørt (internt nettverk uten internett).

## J6 – installasjon, oppgradering og tilbakeføring

Kjeden: kandidat → to faktiske NativePublisher-samlinger → B sin
**Emby-konto** slettes via native API mens samlingen finnes → A sletter
profilen → arbeider rydder → inventar → rollback/fram → opprydding →
verifisert rollback til 2.0.9.3 (`f96f2ee`, før personlige kontroller,
`BE2C33CB…`).

* A sin profilsletting fjernet A sin rot og medier (jobb `Deleted`).
* **Påvist:** slettet konto etterlater rot, media og staging. Jobben stopper
  før opprydding fordi kontoen mangler. Inventaret oppdager restobjektet,
  så stoppkriteriet utløses.
* Kandidaten nekter fortsatt gjenværende `EnableAllFolders`-bruker, og
  admin får 404.
* **Påvist:** for tidlig rollback til 2.0.9.3 lot gjenværende bruker A
  strømme B sine private bytes (200, eksakt hash) og liste dem.
  Stoppkriteriet i installasjonsplanen er nødvendig.
* Ny oppgradering til kandidaten over eksisterende personlig state
  beskytter restobjektet igjen (404), og offentlig innhold virker.
* Native `POST Library/VirtualFolders/Delete?Id=` fjernet den foreldreløse
  roten (204), men **mediefilen ble liggende**. Native fjerning er ikke
  full opprydding. Etter at arbeideren var deaktivert og serveren startet på
  nytt, ble `media` og `buffer` fjernet manuelt.
* Readback før rollback: ingen personlige røtter, mediefiler, staging eller
  native personlige videoer. Etter rollback: gamle A/B-referanser ga ingen
  private bytes til gjenværende bruker eller admin (500 fra native oppslag).
  Ingen native personlige elementer, offentlig innhold OK, likt etter omstart.
* Beholdt historikk: profiler (også for den slettede kontoen), nøkkel,
  journal, bindinger og scope-par. Disse er lesbare for andre OS-brukere,
  jf. J4.

Åpent: produksjonsopprydding for slettede kontoer (E/F) og
Sync/live/cache-avledninger (ikke med i denne prøven). Det samme gjelder
Windows-kjeden, arbeiderpubliserte samlinger med ekte Google og en
støttet, ikke-manuell fjerning av mediefiler.

## Reproduksjon

```
python verification/FollowUp/J/Fetch-Tools.py
python verification/FollowUp/J/Test-LinuxPreparingKill.py
powershell -NoProfile -File verification/FollowUp/J/Test-WindowsBufferingKill.ps1 [-RequireStagedFile]
python verification/FollowUp/J/Test-LinuxPlatform.py [--platform linux/arm64 --matrix-only]
python verification/FollowUp/J/Test-LinuxRollback.py
powershell -NoProfile -File verification/FollowUp/J/Build-Release.ps1 [-Status closed-alpha-ready -ApprovalEvidence <json>]
python verification/FollowUp/J/test_package.py <zip>
```

Forutsetninger: bygget `PersonalChannels.csproj` i Release, et lokalt image
`emby/embyserver:4.10.1.0` (multi-arch), og den isolerte Windows-Emby under
`verification/WatchState/bin/emby-isolated`. J6 krever også 2.0.9.3-DLL-en i
`bin/old-plugin` (bygget fra `f96f2ee` med ContinuousIntegrationBuild).
