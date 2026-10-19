# Sluttm?ling av native last og oppdagelse

[RELEASE-LOAD.json](RELEASE-LOAD.json) gjelder slutt-DLL `353EDCC7?` p? isolert
Linux Emby 4.10.1.0. 1 040 kontrollobservasjoner bestod. Med 1 024 private
Movies per eier og offentlige positivkontroller kj?rte seks samtidige Items-,
Views- og Latest-kall med native publisering i 181 sekunder. Elleve nye Movies
ble publisert per eier. Alle 843 m?lte kall svarte HTTP 200: 810 under den
vedvarende publiseringen, 30 i parallellfasen og tre kald-/varmkall.
AvailabilityFailures var null; ingen feilrespons ble pr?vd om igjen.

Kald Items etter bulkpublisering: 580,47 ms. To varme Items: 552,05 og
523,76 ms. Parallelle rutemedianer: Items 897,93 ms, Views 897,38 ms og
Latest 1 053,39 ms. Dette dokumenterer ikke under ett sekund for all parallell
last eller for Lilflix, som har eget tidskrav.

[RELEASE-PERSONSCALE.json](RELEASE-PERSONSCALE.json) bestod 35 kontroller med
61 136 faktiske native personer og 1 024 private Movies per eier. Oppretting
av den syntetiske personindeksen tok 450,82 sekunder. F?rste Items tok
20 135 ms; seks varme tok 329,61 / 350,11 / 359,04 / 277,35 / 274,75 / 269,23 ms.
Varm median var 303,48 ms. Produksjonens native koblingsgraf ble gjenbrukt;
eiertillatelser ble fortsatt beregnet per foresp?rsel. Dette er en kaldgrense,
ikke en p?stand om at kald oppbygging er under ett sekund.

L?serekkef?lgen er rettet ved ? anskaffe eierl?s f?r kildelesing og overf?re
begge samlet til den faktiske skriveren. Stoppet overlevering slipper l?sene
etter en avgrenset frist; sen skriving m? reanskaffe dem og kontrollere den
opprinnelige versjonen. Token, profil og native objektsentineler beholdes.
Bare ? forlenge overleveringsfristen l?ste ikke den gamle konkurransen.

Tidligere `COHERENT-LOAD-EVIDENCE.json` (fire 404),
`COHERENT-LOAD-DIAGNOSTIC.json` (ett skriveavslag),
`ONE-SECOND-HANDOFF-LOAD.json` (ett 404), NextFive-timeouter og ?vrige
feilpr?ver er beholdt. `ORDERED-OWNER-SOURCE-LOAD.json` var en tidligere
best?tt kj?ring p? 80048664?; den nye release-kj?ringen binder resultatet til
samme DLL som de ?vrige sluttpr?vene.

Disse to sluttm?lingene kj?rte alene. Latency-data i funksjonelle aliaspr?ver
brukes ikke som ekstra ytelsesbevis. Ingen Google-transport eller
produksjonsmount inng?r. DLL-readback var identisk f?r/etter, og container,
relay, nettverk og volum ble fjernet med readback. Se
[sluttmanifestet](RELEASE-MANIFEST.json) og [st?tteomfanget](SUPPORT-CONTRACT.md).
