# B: lukket 2026-10-26 innenfor den avklarte tilgangsmodellen

Alle ni B-punkter er fullført innenfor [tilgangsmodellen](SUPPORT-MODEL.md).
Sluttkandidaten bestod **1 430 native Windows-kontroller og 562 native
Linux-kontroller**, fordelt på 19 separate kjøringer. Gjentatte observasjoner
telles ikke som unike sikkerhetskrav. Alle kjøringene brukte samme
produksjons-DLL, SHA256:
`CD257796313534CC4130051DCEA6F3D17442EB3ED0D5967BB89CB096B6508D2A`.

[Sluttmanifestet](B-CLOSURE-MANIFEST.json) binder bevisfilene til normaliserte
produksjons-/fixturekilder og testskript. Les tilbake kontrollene etter checkout:

```powershell
python verification/FollowUp/B/Verify-Closure.py
```

## Dekning

| Punkt | Verifisert resultat | Sluttbevis |
|---|---|---|
| B1 | Eiermetadata, Original/MPEG4/HEVC, Ready, siste skriver, tilbakekalling og reparasjon av manglende/skadet provenienslager | OCT26TAIL-STORAGE (241), OCT26WIN-READY (158) |
| B2 | Oppretting/mutasjoner, fremmede kilder og brukerkrav, servermappe/cloud-avslag med offentlig provider-kontroll, faktisk nedlastingsprotokoll og ACK | STORAGE, PROVIDERS (28), CLIENT (22) |
| B3 | Nye native identiteter/generasjoner; gamle mappe-/Sync-referanser avvises og ny eier virker etter omstart | OCT26TAIL-REUSE (48) |
| B4 | Varig kilde-/mål-/generasjonsproveniens; journalstyrt opprydding uten jobbposter; fremmede/byttede filer bevares | STORAGE og historiske komponent-/avbruddsbevis |
| B5 | Original/MPEG4/HEVC, avbrudd, kansellering, omstart og eier-/profilsletting | STORAGE og historiske native Windows-/Linux-avbruddsbevis |
| B6 | Open/MediaInfo/Close bundet til faktisk legitimasjon og consumer; rå, fremmede og gamle referanser avvises | WINDOWS LIVE-RESTART (105), LIVE-CONTRACT (102), Linux live (62) |
| B7 | Native provider, eksakte HTTP-bytes/range, faktisk FFmpeg, aktiv leser-/encoder-tilbakekalling | WINDOWS LIVE-TRANSCODE (95), LIVE-REVOCATION (125), LIVE-ENCODER (100), Linux live (62) |
| B8 | Naturlige bibliotek-/jobb-/Ready-varsler, WebSocket, Sessions, JSON/XML, køer, fjernstyring, sene skrivere og native HTTP-kontrollere | Windows SESSIONS (165), READY (158), CREDENTIALS (142), PUSH (38); Linux 164/157/141/38 |
| B9 | Fungerende offentlig SSDP discovery, SOAP og ressurser; private DLNA-/globale varsel-/aktivitetsreferanser avvises | OCT26TAIL-GLOBAL (61) |

Linux-sluttprøvene kjørte på `linux/amd64`, Emby `4.10.1.0`, med pinnet image
`sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2`.
Windows bruker native Emby `4.10.1.0`. Komponentprøver er separate fra tallene.

## Rettelse og avgrensninger

Implementasjonen og sluttbevisene er integrert på lokal `main` i `c538995`.
Bygg fra hovedmappen, inkludert begge fixture-avhengighetene, bestod med null
feil og advarsler. De normaliserte kildehashene stemmer med sluttmanifestet.
[Main-prøven](MAIN-OCT26-LIVE-EVIDENCE.json) dokumenterer ytterligere 95
beståtte native kontroller av offentlig/privat provider, eierskap,
HTTP-bytes/range, faktisk FFmpeg og terminal opprydding på hovedmappens DLL:
`2DDBD4E1313E58880AA4BBA7DBF8E3C97950F9C9F9FC954856937EC48FADA172`.
Disse 95 kontrollene inngår ikke i sluttmanifestets 1 992 observasjoner.

Seks Linux-metoder hadde andre IL-bytehasher enn Windows, men identiske
oppløste instruksjoner, lokale variabler og unntaksregioner.
[Kontraktauditen](LINUX-CONTRACT-AUDIT.json) dokumenterer sammenligningen.
Produksjonen tillater nå bare disse konkrete tilleggshashene på Linux;
ukjente kontrakter avvises fortsatt. Windows-kontrollene er beholdt.

Docker startet etter maskinomstart. Testoppsettet fikk Linux-bootstrap og
stioversettelse, mens de samme event-/session-/controllerkontrollene ble brukt
på begge plattformer. SSDP-prøven sender nå multicast på loopback, som er
grensesnittet den isolerte Windows-serveren annonserer på.

Ett umiddelbart eierkall fikk 404 etter reparasjon av manglende Sync-lager.
Årsaken ble ikke gjentatt: en ny full kjøring av originalprøven bestod alle
241 kontroller uten retry. Den endelige prøven dokumenterer et avgrenset
gjenopprettingsvindu på ti sekunder og krever eksakte bytes. Alle åtte
reparasjonskontroller lyktes på første forsøk i sluttkjøringen. Et 200-svar
med feil bytes feiler straks. Dette er ingen garanti om at hvert kall i
oppstartsøyeblikket lykkes. [Diagnostikk](RECOVERY-DIAGNOSTICS-20261026.json)
bevarer avvik og oppsettsfeil uten å telle dem som beståtte sluttprøver.

Arbeidet brukte egen worktree `C:/git/.codex-worktrees/emby-B-closure-20261019`,
med egne bin/obj for hele byggkjeden. Windows-fixturer brukte 18170/18171;
Linux-containere publiserte bare `127.0.0.1:18172`. Testdata og rå logger er
beholdt under `D:/CodexFixtures/Emby-Youtube-Plugin-B-20261019`; tokens er ikke
lagt i Git. Det eldre `Emby-Youtube-Plugin-wt-B` er urørt.

Alle testservere fra sluttkjøringene er stoppet. [Docker-oppryddingen](DOCKER-CLEANUP-20261026.json)
fjernet 16 gamle testcontainere, ni containere fra denne runden og det ubrukte
Emby-imaget `4.10.0.40`. Alle 21 volumer og øvrige prosjekters images er beholdt.

Dette er verifisert servertilgang etter støtteavgrensningen, ikke en ny
produksjonsinstallasjon. Fysiske klienter, leverandørsky, tunere, uendelige
live-kilder og adaptiv HLS er ikke godkjent gjennom disse prøvene. Allerede
nedlastede frakoblede kopier ligger utenfor servergarantien. Kapittel D sine
øvrige transportkrav er separate. [Windows-statusen fra 21. oktober](WINDOWS-STATUS-20261021.md)
og eldre bevis beholdes som historikk.
