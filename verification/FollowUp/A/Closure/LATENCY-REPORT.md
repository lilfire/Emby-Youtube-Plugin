# Kandidat F62C10A8 – verifisert lokalt, Lilflix-prøve gjenstår

Kandidaten reduserer gjentatte metadata-kildelesinger i Items. Den caches ikke
tillatelser: native synlighet, aktiv eier og faktiske metadata-linker prøves
fortsatt ved bruk. Alle 80 produksjonsinnganger i arbeidsområdet er identiske
med inngangene til den frosne, testede DLL-en.

DLL SHA256: `F62C10A87AD0F93149F6DB1638D6B926F29947DDA278F34BF907489FA9DDF46A`.

[Manifestet](LATENCY-RELEASE-MANIFEST.json) binder 6 404 beståtte native
observasjoner i 39 kjøringer, samt 46 komponent- og 9 lagringskontroller.
DLL og fixture er lest tilbake før installasjon, etter kjøring og fra
byggeområdet. Linux-containerne, relayene, nettverkene og volumene er fjernet.
Windows-testens samlede private tilstand er fjernet mens serveren var stoppet;
originaldatabasen er byteidentisk.

Den isolerte sammenligningen med 11 301 offentlige filmer beholdt samtlige
1 100 distinkte verdier per metadatafamilie for begge kontoer, og fersk
mappepolicy tilbakekalte også allerede oppvarmede metadata. Seks varme
Items-oppslag tok 285,03–356,21 ms. Linklesinger falt fra 11 300 til 3 301.
Dette er lokale observasjoner, uten kontroll over all bakgrunnslast på PC-en.
Første kalde globale oppslag tok 1461,33 ms. Ingen generell kaldgrense hevdes.

Prøven med 61 136 personer og 1 024 private filmer per eier bestod alle 35
kontroller, med varm median 277,16 ms. Belastningsprøven bestod 1 196
kontroller. Disse prøvene erstatter ikke det faktiske tidskravet på Lilflix.

## Bevarte feil og presist prøveomfang

De første Linux-/Windows-prøvene av spillelistesletting feilet. Diagnostikken
er bevart. Native sletting starter også asynkron metadataoppdatering. Den
rettede prøven henter gjeldende entry-ID-er etter hver mutasjon, venter på ro
i kildebarrieren og kontrollerer eksakt innhold etter hver sletting. Ingen
feilet HTTP-forespørsel gjentas som om den opprinnelig bestod. Linux bestod
133 kontroller og Windows 130. Universell umiddelbar konsistens hevdes ikke.

To vanlige Audio-prøver feilet ved første native oppretting. En separat
observatør fanget SQLite-kode 19/787 inne i Embys egen SaveItemsInTranscation,
fra CreatePlaylist/UpdateToRepository før medlemslisten ble lagret.
Testdatabasens MediaItems har fremmednøkler; hvilken nøkkel som sviktet i
transaksjonen er ikke fastslått. En observerprøve bestod 52 kontroller, men
den telles ikke som vanlig regresjonsbevis. Andre observerforsøk og ett
mislykket forsøk på SQL-instrumentering er bevart og ryddet.

[Audio-prøven med initialisert native spillelisteinfrastruktur](LATENCY-AUDIO-INITIALIZED.json)
bruker den uendrede hoved-fixturen og DLL-en. Før lydoppsettet oppretter den
én offentlig Video-spilleliste, kontrollerer faktisk innhold og venter på ro.
Deretter bestod alle Audio-kontroller, inklusive fremmed avslag,
profiltilbakekalling og restart: 53 observasjoner totalt. Ingen feilrespons
ble forsøkt på nytt. Dette er et eksplisitt prøvevilkår, ingen påstand om
reparert kald native Audio-oppretting. Privat YouTube-publisering av Audio
inngår fortsatt ikke i støtteomfanget.

Windows-beviset gjelder egen .NET 8.0.31-prosess med 256 MiB heap og deaktivert
tiered compilation/PGO. Standard Windows-stabilitet er ikke fastslått.
Ingen av disse runtime-innstillingene endres på Lilflix.

## Det gjenstående A-punktet

Lilflix kjører fortsatt godkjent `353EDCC7…`, med fungerende gater og arbeider.
Den tidligere faktiske prøven bestod eier-/fremmedkontroller, men samtlige seks
varme Items-oppslag feilet tidskravet: 1053,31–1178,14 ms. Prøvedata er ryddet.
Fersk HA-MCP-readback bekrefter riktig gammel DLL og tilstrekkelig diskplass.

F62C10A8 er ikke godkjent eller installert på Lilflix. Den konkrete
[installasjons- og prøveplanen](LILFLIX-LATENCY-PLAN.md) krever full verifisert
backup mens Emby er stoppet, to midlertidige kontoer, høyst to Google-videoer
per eier, seks varme Items-kall og full opprydding med readback. Alle seks
ende-til-ende-målinger må være under 1000 ms før A-punktet kan lukkes.
