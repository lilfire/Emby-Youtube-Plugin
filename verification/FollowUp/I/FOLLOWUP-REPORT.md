# I – oppfølging av de fem åpne punktene (2026-10-15)

Kapittel I, punktene I1–I5 i [TODO](../../../TODO.md). Alle serverprøver er
gjort på den isolerte, portable Windows-serveren Emby 4.10.1.0 (port 18096).
Lilflix og ekte Google API er ikke brukt. Stue-TV-en ble brukt to ganger i
ca. fem minutter til I3 (før og etter rettelsen) og er tilbakeført. Ingenting
er committet, tagget eller utrullet.

Runde 2 (samme kveld, etter godkjenning): Overview-rettelsen er integrert og
prøvd på web og TV. De fire gjenværende feilvisningene er fremprovosert i ekte
server, og det avdekket og rettet en statusfilfeil i `PersonalYouTubeJobs.cs`.

**Testinngang.** Produksjons-DLL `42332529…D0C` (arbeidskopi på HEAD
`25515a3` med endringene nedenfor). Klienten er den ekte Emby-webklienten
i headless Edge 155, styrt via DevTools-protokollen ([cdp.mjs](cdp.mjs)).
HTTP-kallene går mot ekte Emby-ruter, og lagret tilstand leses fra disk.

Den eneste testadapteren er [FollowUpIFixture](Fixture/FollowUpIFixture.cs).
Den starter produksjonens `PersonalYouTubeJobRuntime` med pluginens lagrede
`Plugin.Instance.Options` og en kontrollert katalogtransport. Transporten gir
syntetiske nøkkel-, kvote- og providersvar og kan holde et svar. Medieuttrekket
bruker ekte yt-dlp, FFmpeg og Node mot en offentlig testvideo. Fixturen kan
også fremprovosere feil:

- en blokkerende fil der publisereren må lage mediemappen,
- syntetiske stagingbytes som bruker opp det felles budsjettet,
- en ekte Harmony-unpatch av produksjonens creation-prefiks,
- et åpent filhåndtak uten delt sletting på publisert media (som antivirus/backup),
- en junction i staging og en håndredigert plugin-XML (kjørt av testen selv).

| Punkt | Bevis | Kontroller | Resultat |
|---|---|---|---|
| I4 admin via HTTP, persistens, restart | [ADMIN](INTEGRATION-ADMIN-EVIDENCE.json) | 26/26 | bestått, to funn |
| I1 feilvisning med ekte arbeider | [ERRORS](INTEGRATION-ERRORS-EVIDENCE.json) | 19/19 | bestått |
| I2 faner, konflikt, dobbel mutasjon, sesjon | [CONCURRENCY](INTEGRATION-CONCURRENCY-EVIDENCE.json) | 8/8 | bestått etter én UI-rettelse |
| I3 Overview på web og Android TV | [METADATA](INTEGRATION-METADATA-EVIDENCE.json), [TV før/etter](ANDROIDTV-OVERVIEW-EVIDENCE.json), [web-sanitering](WEB-OVERVIEW-PROBE.json) | 4/4 + TV + probe | rettet og prøvd på web og TV |
| I1 resterende feil | [FAULTS](INTEGRATION-FAULTS-EVIDENCE.json) | 12/12 | bestått etter én rettelse |
| I5 effektive grenser | ADMIN/ERRORS (readback i UI) | inngår over | avklart og implementert |
| Opprydding | [CLEANUP](INTEGRATION-CLEANUP-EVIDENCE.json) | 2/2 | lest tilbake |

Sum: 71/71 kontroller i den siste sammenhengende kjøringen.

Fasene ble kjørt i én sammenhengende kjede fra ren server med
[Run-All.sh](Run-All.sh). Tidligere mislykkede harnessforsøk er ikke bevis.
De skyldtes selektorfeil, arvet stdout-rør ved omstart, en hold-nøkkel som
holdt to kall, og venting som traff gammel tekst. Alle er rettet i harnessen.

## I4 – administratorvalidering, persistens og restart

- Admin-skjemaet avviser video > samling lokalt, og ingen POST sendes.
  Plugin-XML-ens hash er uendret.
- Ni ugyldige `SaveConfiguration`-varianter gir **400** uten mutasjon:
  relativ sti, manglende fil, mappe, kontrolltegn, aktivering uten verktøy,
  video > samling, 0 videoer, for stort budsjett, og gyldige verktøy med
  ugyldig grense (atomisk). Dette er kontrollert både mot XML-hash og mot
  `Plugins/{id}/Configuration`. Malformed JSON gir 400 med fast melding.
- En vanlig bruker får 403 og en anonym 401, både på lagring og på
  `PersonalServerStatus`. XML-en er uendret.
- Gyldig lagring gjennom det ekte admin-skjemaet (autolagring) skriver
  verktøy, grenser og alfaflagg til XML-en. Verdiene overlever omstart.
- Med alfa på og ingen profiler starter produksjonsarbeideren ved omstart.
  Admin-UI viser enabled, running, installed og available. Vanlig bruker får `Idle`.
- **Funn (kosmetisk):** `PersonalServerStatus` svarer `WorkerRunning=false`
  ca. 0,27 s etter at HTTP er tilgjengelig, før `Run()` har startet arbeideren.
  UI-et ber allerede om ny sjekk etter omstart.
- **Funn (bekrefter J):** en eksisterende, ikke-kjørbar tekstfil godtas som
  yt-dlp og rapporteres som `MediaToolsAvailable=true`. Ingen verktøyversjon
  rapporteres. Rettelsen ligger fortsatt i J-punktet om faktisk probe.
- Med alfa av og omstart er arbeideren stoppet og kontrollene installert.
  Brukersiden viser «Personlige biblioteker er ikke aktivert på serveren».
- **Manglende kroker:** med en faktisk Harmony-unpatch rapporterer status
  `Creation.Installed=false/PatchLost`, og admin-UI viser «Required controls:
  unavailable». Jobben feiler lukket med `RefreshFailed`, og omstart
  gjenoppretter kroken.

## I1 – feilvisning gjennom ekte arbeider og nettleser

Hver feil ble lagret gjennom skjemaet. Testen ventet på jobben for nøyaktig
den nye revisjonen og sjekket deretter teksten i DOM-en. Ingen side eller
MyJob-JSON inneholdt nøkkel, providertekst (`synthetic provider detail
key=…`), `googleapis`, verktøy- eller profilstier. Nøkkelfeltet var tomt.

| Tilstand | Faktisk årsak | ErrorCode |
|---|---|---|
| Nøkkelavslag | 400 `keyInvalid` | YouTubeKeyRejected |
| Kvote | 403 `quotaExceeded` | YouTubeQuotaExceeded |
| Provider | 503 `backendError` | YouTubeRequestFailed |
| Verktøy | lagret ffmpeg-kopi slettet etterpå; status viser missing | MediaToolsUnavailable |
| Budsjett | 16 MiB syntetisk staging mot 16 MiB budsjett | StorageBudgetExceeded |
| Publisering | IOException i `CreatePreparingLibrary` i tilstanden *Publishing* (plugin-logg) | RefreshFailed |
| Manglende kontroll | PatchLost | RefreshFailed |

Positive kontroller:

- Etter hver feil når et nytt forsøk `Ready` med én video.
- Omstart etter PatchLost gjenoppretter: jobben republiseres, og en åpen fane
  viser «klar» uten ny innlasting.
- Hard kill under *Fetching*: fanen viser «Kunne ikke hente jobbstatus.» og
  beholder skjemaet. Etter oppstart gjenopptar arbeideren jobben, og fanen
  når «Biblioteket er klart» av seg selv.
- B ser ikke A sitt bibliotek i Views, og B sin MyJob er B-eid og `Idle`.

### De fire resterende feilene (runde 2, [FAULTS](INTEGRATION-FAULTS-EVIDENCE.json))

| Tilstand | Fremprovosert med | Resultat |
|---|---|---|
| StatusUnavailable | statusfil med fremmed eier; deretter avkuttet JSON | fast melding, svaret har egen eier og ingen parserdetalj |
| StorageUnavailable | junction i `buffer/` mot en mappe utenfor | fast melding; målet utenfor er urørt; junction fjernet |
| InvalidServerSettings | `MaxVideoBytes` 8 MiB > samling 4 MiB i XML, redigert mens serveren var stoppet | XML lastes uten normalisering; fast melding; validert admin-lagring reparerer og neste forsøk når Ready |
| CleanupFailed | publisert mp4 holdt åpen uten delt sletting under sletting av samlingen | fast melding; profilen er Deleted, biblioteket fjernet, én mp4 igjen; B ser ingenting; etter frigjøring og omstart fullføres oppryddingen og filen er borte |

**Funn rettet (G sin fil `PersonalYouTubeJobs.cs`):** en statusfil som ikke kan
tolkes (avkuttet JSON eller ugyldig GUID) ga **HTTP 500 med parserens melding**
(`Path: $.OwnerUserId | LineNumber … BytePositionInLine …`) i stedet for
`StatusUnavailable`. Den samme feilen ville fått `Recover()` til å kaste ved
oppstart, så arbeideren startet ikke for noen bruker. Nå oversetter `Read()`
`JsonException` til `InvalidDataException`, og `Recover()` starter en ny jobb
for eieren med ødelagt fil i stedet for å avbryte. Prøven viser fast melding
uten detalj, og etter omstart med ødelagt fil starter arbeideren og skriver
filen på nytt (Ready). Endringen må godkjennes av G.

Merk: med håndredigerte, ugyldige grenser viser brukerens grensetekst
«høyst 4 MiB per video» (begrenset av samlingen), mens jobben feiler med
`InvalidServerSettings`. Det er akseptabelt fordi feilen ber brukeren kontakte
administrator.

## I2 – samtidighet og sesjon med native persistens

- **To faner, samme konto og revisjon:** den første lagringen vinner. Den
  andre får en ekte **409**: lagre-knappen sperres, nøkkelfeltet tømmes,
  og den lagrede nøkkelen beholdes. Et direkte HTTP-kall med gammel revisjon
  gir 409 uten mutasjon.
- **Funn rettet:** den foreldede fanen beholdt «Biblioteket er klart …» etter
  409. `YouTubePersonalSettings.js` tømmer nå jobbstatus ved 409, både ved
  lagring og sletting, og kontrollen består.
- **Dobbel lagring** (klikk, tvungen ny aktivering og requestSubmit) ga
  nøyaktig én ny revisjon. En foreldet fane som prøver å slette får 409, og
  profilen slettes ikke. Sletting med bekreftelse og et ekstra klikk ga
  nøyaktig én revisjon (opprydding).
- **Tilbakekalt sesjon:** admin sletter nettleserens enhet, og tokenet blir
  faktisk ugyldig (401). Siden viser «Økten er utløpt …», kanaler og nøkkel
  er tømt fra DOM-en, og Emby-web blir stående på siden. Dette er
  tilbakekalling, ikke tidsbasert utløp. Emby 4.10 har ingen kort
  tokenlevetid å vente ut.
- **Kontobytte i samme nettleser:** B sin side har ingen A-kanaler og ingen
  A-jobb. Revisjon, kanaler, `HasApiKey` og `KeyRevision` er identiske etter omstart.

## I3 – Overview-kontrakt: web og Android TV

Katalogbeskrivelsen inneholdt `&`, ferdig kodet `&amp;`, numeriske entiteter,
`<b>`, `<script>`, kodet script og anførselstegn. Før rettelsen lagret
NativePublisher `WebUtility.HtmlEncode(description)`, og API-et returnerte nøyaktig det.

- **Emby-web** setter Overview som HTML og saniterer det. Synlig tekst er
  identisk med katalogteksten. Saniteringsproben på et ikke-personlig
  fixtureelement (tilbakestilt) viste at `<script>`, `onerror` og
  `javascript:`-lenker fjernes, mens `<b>` og `<img>` beholdes.
- **Android TV 1.8.54g** (stue-TV, Android 12) viser Overview som **ren
  tekst**. Detaljsiden viste bokstavelig `Rock &amp; roll`,
  `&lt;b&gt;bold&lt;/b&gt;`, `&quot;q&quot;` og `&#39;s&#39;`. Dette er lest
  med uiautomator, og vist tekst er lik lagret Overview.

**Kontrakt:** Overview er sanitert HTML for web og ren tekst for TV.
Dagens fulle HtmlEncode er riktig for web, men gir synlige entiteter på TV
for helt vanlige tegn (`&`, `'`, `"`). Ukodet tekst ville gjort YouTube-tekst
som `<img src=…>` til et ekte bilde på web, altså en sporingspiksel. Det vil
vi ikke ha.

**Rettelse (runde 2, E/G sin fil `PersonalYouTubeNativePublisher.cs`):**
`WebUtility.HtmlEncode(metadata.Description)` er erstattet med en minimal koding
som bare gjør `<` til `&lt;` og `>` til `&gt;`. `&`, `'` og `"` beholdes.
Endringen må godkjennes av E/G.

- **Web etter rettelsen:** Overview inneholder ingen elementer. Synlig tekst er
  den HTML-dekodede Overview, og `Rock & roll`, `"q"`, `'s'`, `<b>bold</b>` og
  `<script>alert(1)</script>` vises som tekst. En bokstavelig `&amp;` eller
  `&#169;` i kilden vises dekodet (`&`, `©`). Det er sjeldent i YouTube-tekst.
- **TV etter rettelsen** (samme app, ny generasjon): `Rock & roll`, `"q"` og
  `'s'` vises riktig. Bare bokstavelige vinkelparenteser og entiteter som
  allerede sto i kilden vises kodet (`&lt;b&gt;`, `&amp;`). Vist tekst er lik
  lagret Overview.
- Allerede publiserte samlinger får ny Overview først ved neste generasjon.

## I5 – effektive grenser i brukerflyten

**Produktvalg:** brukeren ser administratorens grenser slik de gjelder for
neste oppdatering:

- totalt antall videoer, og videoer per kanal (`MaxVideos / kanaler`, minst 1,
  som i `InitialRefresh`),
- maks per video (begrenset av samlingen) og maks per samling.

Gjenværende felles budsjett vises **ikke**. Det beskriver andre kontoers
forbruk og ville vært en sidekanal på tvers av brukere. Teksten sier at det
felles budsjettet kan gi en lavere grense.

**Endringer:**

- `PersonalYouTubeService.cs` returnerer `Limits` i MyProfile (GET/POST/Delete).
- `YouTubePersonalSettings.html/js` viser grensene og tømmer dem med resten
  av den private visningen.
- Hvis brukeren har flere kanaler enn videogrensen, vises en advarsel og
  lagringen stoppes i klienten. Uten dette ville jobben feilet som `RefreshFailed`.
- Readback er bekreftet i ekte web: «opptil 5 videoer totalt og 5 per kanal,
  høyst 2 MiB per video og 4 MiB for samlingen».

Merk: `PersonalYouTubeService.cs` er F sin fil. Endringen er additiv og
read-only, men må godkjennes av F/koordinator ved integrering.

## Regresjon og opprydding

- Produksjonsbygget har null advarsler og null feil. Eksisterende
  DOM-prøver: 60/60 (`Run-Browser.mjs`). C#-valideringen: 14/14 pluss fire
  kontroller av det nye Overview-uttrykket.
- Opprydding er lest tilbake:
  - A sin samling er slettet (i `faults`-fasen), og ingen personlige native biblioteker gjenstår.
  - followup-i-brukerne er slettet, og fixture-DLL-en er fjernet.
  - `youtube-personal` er slettet, og plugin-XML er byte-identisk med
    utgangspunktet (SHA `5E46F7A6…`).
  - Ingen EmbyServer, ingen lytter på 18096 og ingen Edge med I-profil
    kjører. Edge-profilene er slettet.
- Stue-TV er tilbake på Lilflix/thomas, og launcheren er i forgrunnen som
  ved start. Dumpfilen er slettet. Testserverens fem nettverksfelt er
  gjenopprettet og lest tilbake. I runde 2 svarte Lilflix ikke en kort stund
  da TV-en skulle tilbake (også utilgjengelig fra PC-en). Dialogen ble lukket
  uten å fjerne serveren, og TV-en ble koblet til igjen da Lilflix svarte.

Kjøres sekvensielt fra `verification/FollowUp/I`: `./Run-All.sh` (krever
stoppet isolert server, ledig port 9333 og nettverk for yt-dlp). For TV-prøven
kjøres fasene enkeltvis (`node Run-Integration.mjs <fase>`), og TV-en styres
mellom `metadata` og `faults` med `Network-TV.mjs Enable/Restore`.
