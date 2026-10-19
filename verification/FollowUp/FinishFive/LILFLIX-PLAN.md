# Avgrenset Lilflix-sluttkontroll

Brukerens ?Fortsett? 2026-10-15 godkjenner den beskrevne installasjonen med
samlet stoppet backup og avgrenset eier-/fremmedpr?ve. Ingen last eller
feilinjeksjon kj?res p? hovedserveren. Kandidaten l?ses til hash f?r installasjon;
alle native kontrakter og den faktiske installerte filen leses tilbake.

Baseline med gammel DLL 2DE94E0F?: to midlertidige ordin?re kontoer,
to ekte Google-videoer per eier, eier/fremmed korrekt. Seks Items-kall tok
1,86?2,09 sekunder. Kontoer, biblioteker, privat buffer og media er ryddet
og frav?ret lest tilbake. Se BASELINE-EVIDENCE og BASELINE-CLEANUP.

1. Bekreft at DLL og native assemblies samsvarer med sluttkontrollene.
2. Stopp samme Emby-container. Arkiver hele /config mens stoppet og sammenlign
   alle inkluderte filer med arkivet f?r installasjon. Gamle backupmapper
   utelates. Autoritet, profiler, n?kler, journal, ledger, scope-par, native
   databaser, privat buffer og media inng?r. Offentlig /Media endres ikke.
3. Installer eksakt kontrollert DLL. Start samme container/image. Bekreft
   autentisert API, alle tre gater, aktiv kildebarriere og uendret plugin-XML.
4. Opprett to midlertidige ordin?re kontoer og h?yst to videoer per eier.
   Pr?v eier/fremmed og seks sekvensielle Items-kall. Registrer faktisk
   svartid; containeroppstart alene oppfyller ikke kravet om ett sekund.
5. Slett profilene gjennom produksjons-API og vent p? native opprydding.
   Fjern bare pr?vekontoene, les frav?r tilbake og behold autoritetstombstones.

Ved oppstartsfeil gjenopprettes det samlede verifiserte snapshotet mens Emby
er stoppet. Endret config beholdes separat; DLL alene er ingen rollback.

Store isolerte pr?ver viser rundt 20 sekunders kald oppbygging og rundt
0,3 sekunders varme hjemmekall med 61 136 faktiske personkoblinger. Et bredt
persons?k med totalantall traff 35 sekunders timeout; denne begrensningen
rapporteres s?rskilt og regnes ikke som en best?tt tilgjengelighetskontroll.
