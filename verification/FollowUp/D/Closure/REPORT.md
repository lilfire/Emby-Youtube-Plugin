# D: arbeid pågår — alle sju krav beholdes

Målet er hele TODO/D. Dette er en delstatus, ikke en lukking eller en endret
støtteavgrensning. Arbeidet skjer på `d-closure-20261026`, fra main `e716ea1`.
Krav og beviskrav står i [PLAN.md](PLAN.md).

## Nåværende verifiserte del

En ny native baseline med faktiske NativePublisher-kilder bekreftet audio-
bytes og HLS-referanser til fremmed bruker/servernøkkel. Den historiske
baseline-DLL-en er ikke brukt som bevis for dagens kode.

Statisk video og de tre audio-originalinngangene er nå bundet til originalens
publiseringsattest. Leseren bruker en frosset innfil (Windows låst fil; Linux
forseglet memfd), kontrollerer faktisk token og kilde på nytt per blokk og har
journalført opprydding av egne innfiler. Video holder ikke eierlåsen gjennom
native produsent/klientoverføring. Et avslag under lesing rydder entityheadere
og gir kontrollert avslag, ikke generell 500.

Samme produksjonskandidat
`3478C4E7AA9347634D77830B9B0C8688CBCA9D9B1BA5F209BC57E74227330846`
har 48 verifiserte Windows-observasjoner og 52 Linux-observasjoner i denne
delen. Dette er gjentatte kontroller, ikke 100 unike sikkerhetskrav.

- [Windows](WINDOWS-SOURCE-EVIDENCE.json): seks native statiske video-/audio-
  innganger, eier-/fremmed-/anonym-/servernøkkelkontroller, filbytte før kall,
  etter autorisering og etter innfrysing, faktisk credential-revokering og
  produksjonsprofilsletting mens native leser er pauset, og fungerende B.
- [Linux](LINUX-SOURCE-EVIDENCE.json): samme matrise, pluss faktisk rename
  med endret inode og symlink til B. Private originaler ligger på Linux tmpfs.
  Dette er ikke et bevis for krasjvarighet. Metadata er eksportert fra den
  kjørende prosessens mount namespace før serveren stoppes.

Alle registrerte innfiler er Purged (25 Windows, 28 Linux), private kilder er
bekreftet borte før serverstopp, og de to beståtte kjøringene har verifisert
opprydding. Bevisene inneholder egne kilde-/fixture-/DLL-hasher og bekreftet
uendret kandidat/testskript. Fixture-kroker endrer bare tidspunkt; de leverer
ingen alternativ tilgangsavgjørelse eller byte-leser.

## Fortsatt påvist / gjenstående

HLS-spillelister utleverer fortsatt fremmede referanser. Native dynamisk video
og universal audio har fremdeles manglende eiertransport. Disse inngangene
regnes ikke som bestått i de 100 observasjonene over.

Alle øvrige punkter i PLAN/TODO må fortsatt fullføres: native dynamisk/HLS/
universal audio/live-kjede, HEAD/conditional originalkontroll, aktive journal-
og native metadata-/bibliotekracer, korrupt bindingsfil og feilisolasjon,
virkelig SaveForRefresh/NativePublisher ved kanal-/nøkkelendring, maksimal
ventetid og alle avbrudd/TCP-mottrykk/langvarig belastning, codecs, klienter,
suffix/multiple range og flere builds. Ingen TODO-punkter er krysset av.

## Praktisk gjenopptakelse

Binær- og serverdata ligger under `Closure/bin/`; rå auth-/profildata er ikke
lagt i Git. Alle bygg og avhengigheter bruker denne worktreens egne bin/obj.
Windows-port er 18180/18181, Linux-port 18182. Serveren som allerede finnes på
8096 er urørt. Main og Lilflix er ikke endret av dette pågående D-arbeidet.

Startskript: `Run-Baseline.ps1 -Fixture <ny-fixture> -SourceBoundaries` og
`Run-Linux.ps1 -Suffix <unik-verdi>`. Bygg produksjon, PersonalChannels,
EmbyFixture og `Closure/Fixture/Fixture.csproj` før ny kjøring. Kopier aldri
en ny DLL inn i en aktiv fixture. `Record-SourceEvidence.py` verifiserer den
avgrensede delmatrisen og markerer fortsatt D som åpent.
