# Integrasjon og kontroll av E

Utgangspunktet er G på `fb02270`. Endringene er prøvd i E-arbeidsmappen.
Følgende filer berører andre kapitler og må følge kandidaten ved integrasjon.

- `PersonalYouTubeJobs.cs` isolerer feil ved lesing av én profil og ved
  dekryptering under gjenopptakelse. Tidligere ble alle jobber stoppet.
  `PersonalYouTubeStorageBudget.cs` behandler ukjent eierstatus som en
  mulig aktiv samling ved kontroll av medievolumet.
- `PersonalYouTubeStore.cs` eksponerer validerte, pensjonerte generasjoner
  for opprydding og bruker eierens journal ved ny publisering.
- `PluginEntryPoint.cs` kobler historikk til Emby-hendelser. En allerede
  bundet video beholder sitt opprinnelige eierskap ved flytting.
  `PersonalYouTubeSourceAuthorityStamp.cs` inkluderer eierfiler i
  kontrollen av tidligere tilgangsavgjørelser.
- `PersonalYouTubeDirectoryIdentity.cs` håndterer lange Windows-stier
  gjennom den eksisterende identitetskontrollen.

## Overgang fra gammel journal

Ved oppstart med aktiv personlig jobbtjeneste utfører E migrering før
jobber gjenopptas. En ny installasjon bruker samme format. Når jobbtjenesten
er deaktivert kan gammel journal fortsatt leses. Den gamle journalen er
autoritet til markøren får versjon 2. En uleselig gammel journal krever
gjenoppretting av en konsistent kopi før migrering. Etter overgangen
kan eldre bygg som bare leser `publication-journal.json` ikke brukes
direkte på den oppgraderte datamappen.

Tidligere dokumenterte D4-kontroller av manglende fellesjournal gjelder
format 1. I format 2 gjelder samme sperre for felles markerings- og
identitetsdata. Eierfeil prøves separat. E-prøven leser journalen under
`publication-owners/<eier>.json` og kontrollerer `Journal.Entries`.

## Tilbakekalling ved gjenoppretting

`PersonalYouTubeRecoveryHistory` lagrer siste godkjente eier, samling,
generasjon, revisjon og tilstand i en egen katalog utenfor Emby. Standard
er tjenestekontoens lokale programdata under
`Emby.YouTubePlugin/recovery-history`. Bruk en vedvarende separat
plassering med `EMBY_YOUTUBE_HISTORY_ROOT` når serveren kjører i en
container. Katalogen skal være privat for tjenestekontoen. Hold den
utenfor tilbakeføringen av Emby-data og behold den ved containerbytte.
En underkatalog per absolutt datasti skiller serverinstallasjoner.

Sikkerhetskopien inneholder `recovery-history.id`, som kobler den til
den eksterne historikken. Før en profil erstattes oppdateres historikken
med den nye tilstanden. Et avbrudd mellom de to skrivingene sperrer
den gamle profilen. En gammel kopi med feil revisjon eller generasjon
leses som slettet. Ny godkjenning via profilskjemaet gir ny generasjon.
En manglende eierfil sperrer eieren. En manglende eller avvikende
installasjonsmarkør sperrer private samlinger. Ved første oppgradering
registreres eksisterende gyldige profiler én gang.

Behold den siste historikken når en eldre sikkerhetskopi av Emby
gjenopprettes. En samtidig tilbakeføring av begge lagrene kan ikke
avsløres fra de tilbakeførte filene alene. Ved nøkkeltap stanser nye
katalogjobber. Allerede publiserte lokale videoer kan spilles av så
lenge eier, profil, historikk, journal og kilde fortsatt stemmer.
