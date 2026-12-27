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
autoritet til markøren før versjon 2. En uleselig gammel journal krever
gjenoppretting av en konsistent kopi før migrering. Etter overgangen
kan eldre bygg som bare leser `publication-journal.json` ikke brukes
direkte på den oppgraderte datamappen.

Før en integrasjon må verktøy som leser gammel journal oppdateres.
Dette gjelder særlig `verification/FollowUp/D/Closure/Probe-NativeRaces.py`,
`Probe-Refresh.py`, `verification/FollowUp/J/Test-LinuxPreparingKill.py`
og `Test-LinuxPlatform.py`. Tidligere dokumenterte D4-kontroller av
manglende fellesjournal gjelder format 1. I format 2 gjelder samme
sperre for felles markerings- og identitetsdata. Eierfeil prøves separat.

## Resterende beslutninger

Full gjenoppretting av en gammel kopi kan gjenåpne tilbakekalte data.
Tillatelse etter gjenoppretting må baseres på en separat historikk
eller ny godkjenning. Nøkkeltap stopper nye katalogjobber. Om dette også
skal sperre lokale videoer er et eget produktvalg. Uten en avtale med
F og J kan man ikke erklære en utgivelse sikker mot full tilbakerulling.
