# D4: native identitet, feilisolasjon og gjenoppretting

Sluttprøvene 27. desember 2026 omfatter 204 kontroller på hver plattform. Serverne kjørte Emby 4.10.1.0. [Windows](FINAL-WINDOWS-RECOVERY-20261227.json) · [Linux](FINAL-LINUX-RECOVERY-20261227.json)

| Endring | Privat A | Uavhengig privat B / vanlig bibliotek | Gjenoppretting |
|---|---|---|---|
| Native Path, video-Parent eller fysisk Parent endres | Gammel referanse avvises; påbegynt body stopper ved neste beskyttede lesing | Eksakte originalbytes fortsetter å virke | Eksakt native restore når identiteten fortsatt finnes |
| Hele A-katalogen og alle konfigurerte kildestier flyttes | Gammel referanse avvises; native indeksering kan fjerne elementet | B og vanlig bibliotek virker | Eksakt sti-restore, faktisk profil-/livssyklusretur, ny generasjon og ny native publisering |
| Gyldig A-journalpost settes til Preparing eller fjernes | A avvises; en aktiv body stopper etter allerede godkjent prefiks | B og vanlig bibliotek virker | Eksakt bevarte journalbytes tilbakeføres |
| A-banen erstattes med en hardlink til like langt, forskjellig B-innhold | Ny åpning avvises; allerede frosset objekt kan bare levere originale A-bytes | B og vanlig bibliotek virker | Originalfilen tilbakeføres; native identitet undersøkes før positiv kontroll |
| Native skanning fjerner A-elementet mens filen midlertidig mangler | Tilbakeført fil gjenoppliver ikke gammel referanse | B og vanlig bibliotek virker | Ny generasjon gjennom ekte profil/livssyklus og NativePublisher; gammel referanse forblir avvist |
| Global binding, journal eller originalattest er korrupt | Begge private eiere avvises | Vanlig bibliotek virker | Eksakt bevarte dokumentbytes gjenopprettes og faktisk server restartes |

Preparing må være en gyldig uferdig journalpost: `Root=null`, med reservert
rotidentitet bevart. En Preparing-post med ferdig `Root` er ugyldig og utløser
global karantene. Det feilaktige første testinnslaget er bevart under
`Failures/PreparingShape-20261226` og teller ikke som godkjenning.

En skadet global fil innebærer global privat karantene. Det er ikke
per-samling-feilisolasjon. Separate, gyldige A-journalendringer berører bare
A. Et bibliotek bevisst konfigurert over B sine faktiske kildefiler gir
konflikt om samme kilde; B er da ikke en uavhengig kontroll.

Native indeksering kan fjerne gammel item-ID under et kort filbytte. I den
bevarte mislykkede Linux-kjøringen skjedde native sletting før både feilende
eierkontroll og sluttopprydding. Ny test tvinger en ekte RefreshMetadata /
ValidateChildren mens originalen ligger i den særskilte sikkerhetskopien.
Den krever at native item-ID faktisk forsvinner, tilbakefører de eksakte
originalbytene og beviser at gammel ID fortsatt avvises. Deretter slettes
profilen gjennom produksjonens API, faktisk Retire kjøres, og en ny generasjon
publiseres. Ingen tombstone eller eierbinding omskrives for å gjenopplive ID.
Et eksisterende item som avvises, prøves ikke på nytt for å skjule en feil.

Later-I/O-testene sender ekte HTTP-bodyer fra to forskjellige syntetiske
MP4-filer på 2 MiB. De pauser produksjonens leser etter minst 64 KiB og
kontrollerer de faktisk mottatte bytene mot A-originalen. Endret autoritet
skal stoppe bodyen; rent inode-bytte etter frysing kan levere resten av det
allerede godkjente A-objektet. I begge sluttprøvene kom nøyaktig 65 536 godkjente byte frem ved hver av fire native endringer og to journalendringer. Ved hardlink-bytte etter åpning kom alle 2 097 152 byte fra den frosne A-filen frem. Sammenligningen brukte begge originale filer og den faktisk mottatte kroppen.

Seks faktiske prosessbytter per plattform tester tre skadede dokumenter og
tre eksakte restores. Linux beholder samme eide, vedvarende private volume;
terminalfilene eksporteres med uavhengig hashkontroll. Prototypevakten skal
være deaktivert og produksjonsvaktene installert allerede ved oppstart,
før en testmodul eventuelt kunne reparert oppsettet. Native plugin-DLL-er
skal forbli identiske. Alle syntetiske profiler og biblioteker ryddes og
testserverne stoppes. Stoppede beholdere og råbevis bevares for etterprøving.

Den historiske 188-kontrollmatrisen finnes i
`GOAL-WINDOWS-D4-COMBINED-20261226-EVIDENCE.json` og Linux-motstykket.
Den utvidede matrisen med tvungen native identitetsretur registreres separat
med `NativeRescanRecovery=true`, mottatte body-artefakter og bevis for både
gammel og ny generasjon. Sluttprøvene inkluderer den utvidede matrisen og kontroll av råbytene etter opprydding.
