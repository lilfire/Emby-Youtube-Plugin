# B: verifisert Windows-kandidat, Linux-sluttprøver gjenstår

Produksjonsimplementasjonen er ferdig for den beskrevne
[tilgangsmodellen](SUPPORT-MODEL.md). Vanlig pluginstart installerer kontrollene.
Alle 13 scenarier i `Run-FinalWindows.ps1 -Prefix final2` og den separate
Sync-lagringsfeilprøven bestod på samme uendrede DLL:
`5E0299E7B0C7F9100B7ACD4FD02AB7E35A24498A2615237569F1CFD96334C8A2`.
Samlet er dette **1 430 native Windows-kontroller**. Gjentatte kontroller i
separate scenarier telles som observasjoner, ikke som unike krav. Separate
komponentkontroller er ikke lagt til dette tallet.

`WINDOWS-FINAL-MANIFEST.json` binder de 14 bevisfilene og produksjons-/fixture-
kildene. `python verification/FollowUp/B/Verify-FinalWindows.py` leser bindingene
tilbake. Etter Git-checkout brukes `--checkout` for kildekontroll med normaliserte
linjeskift; dette hevder ikke at et nytt bygg har samme binærhash.

| Punkt | Verifisert funksjon på Windows | Sluttbevis |
|---|---|---|
| B1 | Eiermetadata, Original og to native konverteringsprofiler; avslag ved siste skriver, Ready og tilbakekalling; manglende/skadet lager og reparasjon | SYNC-STORAGE-FAILURE (241), FINAL2-READY (158) |
| B2 | Oppretting, mutasjoner, bruker-/kildemanipulering, private eksportavslag med offentlig provider-kontroll; faktisk nedlastingsklient og ACK | SYNC-STORAGE-FAILURE, FINAL2-PROVIDERS (28), FINAL2-CLIENT (22) |
| B3 | Faktiske nye generasjoner og native identiteter; gamle mappe-/Sync-referanser avvises, ny eier virker etter restart | FINAL2-REUSE (48) |
| B4 | Varig proveniens, attestert original og egne utdata, opprydding uten jobbposter, beholdte fremmed-/byttefiler | SYNC-STORAGE-FAILURE, PROVENANCE-COMPONENT-EVIDENCE; historiske native avbruddsprøver |
| B5 | Original, MPEG4 og HEVC; native avbrudd, kansellering, prosessdrap, restart og konto-/profilsletting | SYNC-STORAGE-FAILURE; historiske Windows/Linux native avbruddsprøver |
| B6 | Open/MediaInfo/Close bundet til faktisk legitimasjon og consumer; rå, fremmede, gamle og forfalskede referanser avvises før/etter restart | FINAL2-LIVE-RESTART (105), LIVE-CONTRACT (102) |
| B7 | Faktisk native provider, eksakte HTTP-bytes/range og progressiv FFmpeg; aktiv leser og encoder stoppes ved tilbakekalling | FINAL2-LIVE-TRANSCODE (95), LIVE-REVOCATION (125), LIVE-ENCODER (100) |
| B8 | Naturlige bibliotek-/Ready-varsler, WebSocket, native HTTP-pushkontrollere, Sessions/formater/køer/fjernstyring og sene skriverracer | FINAL2-SESSIONS (165), READY (158), CREDENTIALS (142), PUSH (38) |
| B9 | Offentlig DLNA discovery, SOAP og ressurser virker; private elementer avvises i DLNA, globale varsler og aktivitet | FINAL2-GLOBAL (61) |

Hver FINAL2-bevisfil har kilde-/artefakthasher, beståtte observasjoner og
bekreftet terminal opprydding. Servere og loopback-pushlytteren er stoppet.
Historiske komponent- og Linux-Sync-/avbruddsbevis beholdes med sine opprinnelige
kandidathasher. De er ikke nye Linux-sluttprøver. Feltet `Remaining` i enkeltfiler
beskriver hva akkurat den kjøringen ikke prøvde; tabellen over samler Windows-
kjøringene uten å omskrive historiske bevis.

## Integrering og kontroll fra main

Implementasjonen og Windows-sluttbevisene er integrert på lokal `main` i
`42f8736` (etter proveniens-/Sync-commit `9d81323`). Bygg fra hovedmappen
bestod med null feil/advarsler. Kildekontrollen med normaliserte linjeskift
stemte mot worktreens sluttkandidat.

`MAIN-LIVE-EVIDENCE.json` dokumenterer ytterligere 95 beståtte native kontroller
fra main-bygget `FE1EB8268B92BF13CE11A324D1DF339E437CF8BF9A5BD214578AC0996B62F5E4`:
offentlig og privat provider, eier-/fremmedkontroll, faktiske progressive
FFmpeg-resultater, HTTP-bytes/range og terminal opprydding. Byggested og
linjeskift kan endre binærhash; hovedmappens artefakt har eget native bevis.

Første main-prøve (`bin/main-live-001.json`) stoppet med 404 på privat
discovery. Hovedmappen hadde en foreldet, ignorert `PersonalChannelsFixture.dll`.
Kun denne testavhengigheten ble bygget på nytt før en ny, separat prøve med
samme produksjons-DLL og baseline bestod (002). Begge forsøk er bevart.
`Build-Candidate.py --fixture` bygger nå også denne avhengigheten og gjenoppretter
pakker ved behov, slik at en checkout ikke gjenbruker gamle test-DLL-er.

## Nøyaktig restarbeid før hele B kan krysses av

1. Kjør native Linux live/provider/FFmpeg/HTTP/restart på sluttkandidaten.
   `Run-FinalLinux.ps1 -Suffix <unik-verdi>` og driver/recorder er klargjort,
   men har ikke bestått. Den prøver forseglede Linux-innfiler, native konvertering,
   positive eierbytes, avslag, restart og fysisk opprydding.
2. Prøv native Linux varsel-/session-/controllerlevering på sluttkandidaten.
   Windows-levering og portable komponentprøver erstatter ikke denne prøven.
3. Oppdater samlet manifest og B-avkryssinger etter beståtte Linux-prøver.

Begge native Linux-prøvene venter på samme eksterne hindring: den lokale Docker-
motoren starter ikke. Docker/WSL-bootstrap avslutter med `0xc00000fd`.
Reversible omstarter av testmotoren og WSL er forsøkt. Ingen VM-reset,
avregistrering eller maskinrestart er utført. Linux-støtte er ikke fjernet for
å endre akseptansekriteriene. **Hele B er fortsatt åpent**, selv om Windows-
implementasjonen og sluttrunden er ferdig. Kapittel D sine øvrige audio-/HLS-
og dynamiske transportkrav er også fortsatt separate, åpne oppgaver.
