# C – oppfølging: alle seks åpne punkter (2026-10-15)

Kapittel C i [TODO](../../../TODO.md). Utgangspunktet er
[REPORT.md](REPORT.md) fra 14.10. Der er to cacheinnholdshull påvist, og
kontrakten i [PROVENANCE.md](PROVENANCE.md) er foreslått.

Denne oppfølgingen implementerer kontrakten og prøver den på faktisk isolert
Windows Emby 4.10.1.0 og Linux Emby 4.10.1.0 (Docker). Lilflix, Google og
fysiske klienter er ikke brukt. Ingenting er committet eller installert.

## Isolasjon og testinngang

Prøvene fulgte de nye reglene i kapittel 0:

- **Egen worktree.** `C:\git\Emby-Youtube-Plugin-wt-C`, gren `followup-c-20261015`.
  Den ble laget fra HEAD `25515a3` pluss et øyeblikksbilde av arbeidskopien,
  og har egne `bin`/`obj` for alle prosjekter.
- **Egen testserver.** En kopi av den portable serveren på port 18130/18131.
  Linux-prøven kjørte i egen container og eget internt nettverk, med relay
  på port 18132.
- **Baseline.** En egen worktree, `-wt-Cbase`, uten C-endringene ble brukt
  som sammenligningsgrunnlag i regresjonen.
- **DLL-er.** Kandidat-DLL `AC84BB39…7E12E1`, samme i alle de ni Windows-løpene
  og i Linux-løpet. Testfixturer: `PersonalChannelsFixture AC8E5E51…` og den
  nye `FollowUpCFixture 0B96C977…`.
- **Integrering.** Kildene er kopiert inn i hovedarbeidskopien etter at det
  var kontrollert at ingen av filene var endret der siden øyeblikksbildet.
  Produksjonsfilene i hovedkopien er nå identiske med de prøvde.

Testadaptere, alle i C sin egen mappe:

- `FollowUpCFixture` holder eierlåsen som en lang produsent, justerer
  låsetidsgrensen, endrer en bildesti og har en armerbar test-enhancer som
  skriver B sine bytes.
- `Make-Pgs.py` lager en gyldig PGS-fil.
- `Followup-C.ps1`, `Delete-C.ps1` og `Purge-C.ps1` injiseres i den
  eksisterende produksjons-assetsyklusen.
- `Test-LinuxAssets.py` bygger på Linux-harnessen.

Alt annet er produksjonskode og ekte native kjeder.

## Produksjonsendring

| Fil (eier) | Endring |
|---|---|
| `PersonalYouTubeAssetAttestations.cs` (C, ny) | Attestlager i den private profilmappa: sti, rot, eier, generasjon, element, lengde, SHA-256 og fingeravtrykk av kilden. Atomisk skriving. Sletting bare under registrert native cacherot, bare uten reparse point og bare når bytene fortsatt er de attesterte. |
| `PersonalYouTubeAssetSourceGate.cs` (C) | Uavhengig oppskrift også for undertekst (`GetSubtitleCachePath`, IL-hash `888C8D9D…`). En eksisterende cachefil uten gyldig attest slettes før Emby sin `FileExists`-sjekk, så den produseres på nytt. Attest skrives rett etter produksjonen. Chunked undertekst slås av for private elementer. Utlevering skjer fra ett åpnet håndtak inn i minnet: avledet fil kontrolleres mot attesten, original mot det som nå ligger på stien. Bodyen kontrollerer tilgang per lesebit (64 KB). Faste avslagskoder registreres. |
| `PersonalYouTubeStaticSourceGate.cs` (D) | Valgfri verifisert leser per scope; video er uendret. |
| `PersonalYouTubeServiceReferenceGate.cs` (A) | Eier, element og katalog sendes til asset-scopet. Leseren sjekker tokenet. Eierlåsen tas med tidsgrense (`LeaseTimeout`, 30 s). |
| `PersonalYouTubeItemListGate.cs` (A) | `UserTokenActive` (aktivt token for samme konto). Skriverlåsen tas med tidsgrense. For verifiserte asset-bodyer slippes låsen etter kontrollen, så en treg klient ikke holder slettingen tilbake. |
| `PersonalYouTubeNativeAccess.cs` (koordinator) | En privat bildeoriginal må ligge i elementets egen metadatamappe eller ved elementets egne medier. URL-er avvises. |
| `PersonalYouTubeTransferLease.cs` (koordinator) | `TryEnter` med tidsgrense. |
| `PersonalYouTubeLifecycle.cs` (E) | Attesterte cachefiler slettes når en generasjon pensjoneres, og alle eierens attesterte filer slettes når profilen er slettet. |

## Resultat per TODO-punkt

Sammendrag: [SUMMARY.json](SUMMARY.json). Ni Windows-moduser gir 1 682
observasjoner med 0 avvik. Linux gir 39 observasjoner med 0 avvik.

| Punkt | Bevis | Resultat |
|---|---|---|
| C1 innholdshull bilde/undertekst | [Content](Content-EVIDENCE.json), [Embedded](Embedded-EVIDENCE.json) | **Lukket.** De to påviste hullene fra 14.10 gir nå A sitt eget innhold. Den forgiftede fila blir fjernet og regenerert (`Regenerated=1`), og ingen B-bytes leveres. Det gjelder PNG og WEBVTT, eksternt og innebygd spor. |
| C2 undertekstproveniens | [Followup](Followup-EVIDENCE.json), [EmbeddedFollowup](EmbeddedFollowup-EVIDENCE.json) | **Lukket.** Uavhengig oppskrift og attest. JSON via SRT, også med forgiftet JSON-cache. SRT, VTT, ASS og SSA. Forgiftning av innebygd `mov_text`-ekstraksjon. PGS-bitmap: originalen er byte-eksakt for eieren og gir 404 for fremmed, og tekstkonvertering gir en tom WEBVTT uten lekkasje. |
| C3 `GetCachedImage` og øvrige kjeder | Followup, dekompilering under | **Lukket.** Se avsnittet om native kjeder. |
| C4 byte av original/metadata og Linux rename/inode | [LINUX-ASSETS](LINUX-ASSETS-EVIDENCE.json), Content, Followup | **Lukket.** Se avsnittet om filbytter. |
| C5 tilbakekalling under lange overføringer og låsetidsgrense | Followup, [ImageLease](ImageLease-EVIDENCE.json)/[SubtitleLease](SubtitleLease-EVIDENCE.json) | **Lukket.** Se avsnittet om tilbakekalling. |
| C6 eiersikker fysisk cacheopprydding | Followup, EmbeddedFollowup | **Lukket.** Se avsnittet om opprydding. |

### C3 – native kjeder

`GetCachedImage` er dekompilert. For en original utenfor data- og
metadatastiene returnerer den en `imagecache`-kopi i elementets metadatamappe,
og ellers originalen. `GetSupportedImage` returnerer en konvertert cache, og
enhancere produserer en «enhanced» cache.

Alle tre gir en annen sti enn den registrerte originalen, og oppskriftskontrollen
krever at kilden er nettopp den. Prøvene viser dette:

- Original ved egne medier: fungerer for eieren.
- Fremmed `imagecache`-kopi: 404.
- Test-enhancer som skriver B sine bytes: 404, og enhanceren ble faktisk kalt.
- Metadata som peker A på B sin fil: 404, både for original og avledet bilde.
- Ekstern URL-original («lokalisering» via `ConvertImageToLocal`): 404 før nedlasting.
- Innformater: TIFF, WebP og BMP gir 200 med eget innhold og 404 for fremmed.
  TGA, PCX og ICO avvises allerede ved Emby-opplasting.
- Utformater: PNG, JPEG og GIF.
- Sammensatte bilder: de prøvde bibliotekrøttene har ikke bilde, og fremmed får 404.

Konverteringskjeden (`GetSupportedImage`) ble ikke utløst med disse
innformatene, fordi Skia leser dem direkte. Kjeden er stengt fordi den har
samme kildekrav, som er bevist på `imagecache` og enhancer.

### C4 – filbytter

**Etter produksjon.** Overskriving på stedet og rename (ny inode) av en
cachefil med B sine bytes, både før og etter skriverkontrollen, gir aldri
B-bytes. Neste forespørsel regenererer. Dette er prøvd på Windows og Linux.

**Under overføring.** På Linux ble A sin store original (9,6 MB) renamet midt
i overføringen. Bodyen var nøyaktig den opprinnelige fila: ett håndtak, én
inode.

**Original.** Utlevert original må være lik det som ligger på den registrerte
stien, og stien må tilhøre elementet. Dette avgrenses eksplisitt: endrer en
lokal aktør innholdet i eierens *egen* originalfil, er det fortsatt eierens
eget innhold. Innholdsproveniens fra publisering er E/F sitt ansvar.

### C5 – tilbakekalling og låsetidsgrense

| Situasjon | Observasjon |
|---|---|
| Komplett overføring på 13,9 MB | Kontroll, byte-eksakt. |
| Klienten avbryter | Låsen frigis, og neste overføring blir komplett. |
| Tokenet tilbakekalles midt i overføringen | Bodyen stopper etter 256 KB av 13,9 MB. |
| Profilen slettes midt i overføringen | Slettingen lagres straks, og bodyen stopper etter 192 KB. |
| A sin eierlås holdes forbi tidsgrensen | A får 404 uten entity-headere etter 5,0 s (testverdi; produksjon 30 s). B påvirkes ikke. |

Lease-prøvene er endret: slettingen venter ikke lenger på en pauset skriver,
og etter slettingen leveres ingen private bytes.

### C6 – opprydding

Før produksjonsarbeiderens opprydding er filene fortsatt på disk. Etter
oppryddingen:

| Kjøring | A-filer slettet | Igjen | B |
|---|---|---|---|
| Followup | 7 | 0 | 6 filer uendret |
| EmbeddedFollowup | 4 | 0 | uendret |

Overgang fra eldre versjoner: cachefiler som ble laget før denne versjonen
har ingen attest. De blir aldri utlevert, fordi de slettes og regenereres ved
neste forespørsel. Men de kan ikke ryddes per eier. Etter oppgradering bør
administrator tømme Emby sin bilde- og undertekstcache én gang.

## Regresjon

[REGRESSION.json](REGRESSION.json) sammenligner baseline uten C-endringer
(`B2C1AB75…`) med kandidaten:

| Prøve | Resultat |
|---|---|
| Linux-matrisen i PrivateInventory | Identisk: 27/0, samme etiketter. Begge stopper på et eksisterende 500-svar i fixture-auditen. |
| Videostrøm `-StreamWriteRace Full` | 76 observasjoner, består. |
| ItemLists (fire varianter) og ServiceGate (WriteRace, PlaybackWriteRace, DownloadWriteRace) | Består. ItemLists feilet først fordi to varianter ble kombinert i én kjøring. A kjører dem hver for seg. ServiceGate hadde en utdatert forventning (18 i stedet for 22 auditerte DTO-er), også i baseline, og den er rettet. |

Produksjonsbygget har 0 advarsler og 0 feil.

## Grenkandidat `c-content-attestation` (2026-10-16)

Committen inneholder **bare C**: HEAD `25515a3` pluss C-diffen. Andre kapitlers
ucommittede arbeid er ikke med. Kandidaten er prøvd på nytt fra en ren
worktree (`-wt-C2`) med egne `bin`/`obj` og egen serverkopi på port 18140.
Bevisfilene i denne mappa er fra denne kjøringen.

| Prøve | Resultat |
|---|---|
| C-matrisen, 9 moduser ([SUMMARY.json](SUMMARY.json)) | 1 682 observasjoner, 0 avvik. DLL `A54B1F30…E7E824` i alle løp, opprydding verifisert. |
| Linux ([LINUX-ASSETS](LINUX-ASSETS-EVIDENCE.json)) | 23 observasjoner, 0 avvik. Container, relay, nettverk og volum er fjernet. |
| Fileiernes regresjon ([REGRESSION.json](REGRESSION.json)) | Alle åtte består: ItemLists (4), ServiceGate (3) og VideoStreams. |

Avvik fra kjøringen på hele arbeidskopien:

- Linux-prøven hopper over den delte listematrisen, som andre kapitler eier.
  Kildebarrieren finnes ikke på HEAD og registreres i stedet for å kreves.
- ServiceGate beholder HEAD sin forventning om 18 auditerte DTO-er. Endringen
  til 22 hører sammen med et annet kapittels DTO-utvidelse.
- `OwnImageLocation` bruker typesjekk (`is Folder`) i stedet for den foreldede
  `IsFolder`. Bygget har 0 advarsler.

Gjennomgangen av de delte filene er beskrevet i [REVIEW.md](REVIEW.md).

## Grenser og overlevering

- Innholdet i eierens egen originalfil og publiseringsproveniens (E/F).
- Videooverføringer og live-strømmer (D). Bare asset-bodyer er gjort
  revocable.
- Selve konverteringskjeden (`GetSupportedImage`) er ikke utløst. Den er
  stengt fordi den har samme kildekrav.
- Delte fixture-skript: oppryddingslistene er utvidet med
  `asset-attestations.json` og `private-source-scopes.*`. Den siste fila kommer
  fra et annet kapittels ucommittede arbeid.

**Opprydding.** Alle testservere er stoppet. Profiler, kontoer, biblioteker,
fixture-DLL-er og ny cache er slettet og kontrollert i `*-cleanup.json`.
Linux-container, relay, nettverk og volum er fjernet. Worktree-ene `-wt-C` og
`-wt-Cbase` beholdes for gjennomgang og kan fjernes med `git worktree remove`.

**Reproduksjon** fra `verification/FollowUp/C` i en isolert worktree:

```
Run-C.ps1 -Mode <Content|Embedded|Public|ImageRace|SubtitleRace|ImageLease|SubtitleLease|Followup|EmbeddedFollowup>
Collect-C.ps1
python -I Test-LinuxAssets.py
```
