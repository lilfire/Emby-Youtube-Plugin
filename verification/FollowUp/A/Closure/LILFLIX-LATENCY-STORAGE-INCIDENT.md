# Observert I/O-hendelse under oppstart

2026-10-19: Full stoppet backup og arkivsammenligning bestod. Etter hashkontrollert
DLL-bytte ventet installasjonsarbeideren i `docker start emby_backup` fra
19:52:19 til omtrent 19:58 UTC. Emby fikk derfor lengre nedetid enn anslått.

HA-MCP svarte på helsekontroll og SSH-prøve. Enkelte SSH-statuslesinger fikk
tom service-response etter venting; dette var ikke bevis for feil HA-URL.
Prosesslesing viste installasjonsarbeideren ventende på Docker-start, og
containerlesing fikk tidsavbrudd mens denne operasjonen ventet.

Vertens kernel-logg viste gjentatte `WRITE FPDMA QUEUED`-tidsavbrudd, SATA
link-reset og `PHYRdyChg CommWake 10B8B` på ata6, som sysfs knytter til sdc.
md0-journalen og flere runc-/andre prosesser ventet på I/O. RAID1 md0 meldte
begge medlemmer i synk, ingen degradering og ingen aktiv resynkronisering.
SMART-status for sdc var bestått; dette opphever ikke de observerte feilene.
Fysisk årsak er ikke fastslått.

Senere disklesing viste at køen hadde tømt seg. Containeren startet, og
installasjonsarbeideren fullførte 19:58:05 UTC med alle gater og arbeider
bekreftet. Ingen RAID-, kødybde-, disk-, Docker- eller andre tjenesteinnstillinger
ble endret som tiltak. Hendelsen er observert og dokumentert; ingen varig
utbedring av SATA-/lagringsproblemet hevdes. Kapittel A-verifikasjonen gjelder
pluginens støtteomfang og faktisk prøve, ikke vertens maskinvarehelse.

[Prosess-/containerdiagnostikk](LILFLIX-LATENCY-STARTUP-DIAGNOSTIC.json),
[I/O-trykk](LILFLIX-LATENCY-HOST-DIAGNOSTIC.json),
[RAID og kernel-logg](LILFLIX-LATENCY-STORAGE-DIAGNOSTIC.json),
[diskstatus](LILFLIX-LATENCY-DISK-HEALTH.json),
[senere disklesing](LILFLIX-LATENCY-DISK-PROGRESS.json) og
[fullført installasjon](LILFLIX-LATENCY-INSTALL-STATUS.json) er bevart.
