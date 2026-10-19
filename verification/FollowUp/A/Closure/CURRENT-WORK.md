# Pågående sluttføring – ikke sluttmanifest

Brukerens vedvarende mål er å lukke **alle** åpne punkter i TODO kapittel A.
Ikke avslutt med en ny delstatus. Brukeren har gjentatt «fortsett».
Ingen nye agenter skal startes uten eksplisitt forespørsel.

Bygg bare i `C:/git/.codex-worktrees/emby-A-closure-20261016`, også alle
ProjectReferences. Felles rot er svært skitten; bevar øvrige endringer.
Egne native servere/containere og egne mapper. Ingen DLL-overskriving under
aktiv prøve. Sammenlign installert/bygget DLL og sjekk faktisk opprydding.

Gjeldende produksjons-DLL 2026-10-16:
`353EDCC71ED3F5590354B496EC3D3AAFD1ED2EE9E043DFD9C151636869B8B984`.
Ingen ny installasjon på Lilflix. Produksjonen har fortsatt frossen `8BB3D115…`.
TODO A har fortsatt ni åpne bokser; rapportene fra tidlig sluttføring er
historiske og flere må oppdateres. Sluttmanifest og samlet regresjon mangler.

## Nye produksjonsendringer

* `PersonalYouTubeRefreshGate.cs`: ekte HTTP leaf-refresh kontrolleres før
  faktisk native køinnsetting. Privat rekursiv folder-refresh er eksplisitt
  ikke støttet; offentlig administrator-scan er bevart. Egen tidligere prøve
  dekker source-swap og mistet/konkurrerende køpatch.
* ServiceReferenceGate og PlaylistGate revaliderer aktivt token ved skriver.
* NativeSourceInventory bruker billig epoch-sjekk under mellomarbeid, men
  fulle objektsentineler ved gjenbruk og endelig skriver.
* ItemListGate holder sammenhengende kilde-lesing under beregning. **Eierlås
  tas før kildelås og begge overføres samlet til skriveren.** PendingRead
  inneholder begge. Ett sekund bounded handoff etter Ready; 30 s under
  beregning/cancellation. Ved sen skriver må eier/kildeversjon tas på nytt.
  Tidligere null-wait eierlås ved skriver slapp kilden ved to samtidige
  hjemmekall til samme konto og ga sjeldne 404; denne rekkefølgen retter det.
* Nye partial-filer `PersonalYouTubeFolderDiscoveryGate.cs` og
  `PersonalYouTubeDiscoveryQueryGate.cs` utvider liste-/skriverkontekst til
  HomeSections, MediaFolders, SelectableMediaFolders, Ancestors, Root,
  Resume, SectionItems, Containers, ItemTypes, Prefixes og seks stream-
  metadataaggregater. Ekte native home-tupler og GetChildren-arrays filtreres
  før DTO/telling, inkludert klonede lagrede section-definisjoner. Private
  QueryIds må ikke bli tomme og dermed ubegrensede filtre; slike rows utelates.
* Ny partial `PersonalYouTubeUnsupportedReferences.cs`: 32 eksplisitt ikke
  støttede private operasjoner avvises før dispatch (metadataredigering,
  deling, direkte sletting, remote-match, ancillary, original-file, bildeskriv).
  Offentlige referanser beholder native oppførsel. Dette er **ikke** påstand
  om implementert privat featurestøtte. Egne/forfalskede administratorer er
  faktisk prøvd. Home/save/delete/move og ClearRecentlySearched bruker
  autentisert subjekt og owner lease; alle fire native void-handlere har
  eksakt bodykontrakt. ClearRecentlySearched bruker feltet **Id**, ikke UserId.

## Beståtte nyere bevis

* `ORDERED-OWNER-SOURCE-LOAD.json`: 1 028 kontroller; 181 s, 1 024 private
  Movies per eier, elleve ekstra publiseringer per eier, 831/831 lastkall
  HTTP 200, null availability failures. Kald Items 708,64 ms, varme
  679,07/585,34 ms. Gjelder tidligere `80048664…`; **må bindes til slutt-DLL**.
  Alle tidligere lastfeil er bevart. `LOAD-REPORT.md` forklarer årsaken.
* `FOLDER-DISCOVERY-CONTRACT.json`: 100 kontroller av eksakte root-/folder-
  kilder og tellere, HomeSections/Ancestors, UserId, sletting/omstart.
* `FOLDER-SOURCE-ROUTE-SURFACE.json`: 268 diagnostiske forespørsler uten
  fremmede private referanser. Opprinnelig `REMAINING-ROUTE-SURFACE.json`
  hadde 14 lekkende rows i HomeSections, Ancestors og to biblioteklister.
  Disse feilene er bevart. Senere query-utvidelse bestod også 268 i
  `QUERY-SOURCE-ROUTE-SURFACE.json`.
* `DISTINCT-CODEC-DISCOVERY.json`: 147 kontroller, faktisk lagret
  MediaStreams2 med distinkte A/B/offentlig video-/audio-/subtitle-codecs,
  språk og layouts, eksakte verdier/tellere og UserId, sletting/omstart.
  Dette var før ExtendedVideoTypes ble lagt til testen; kjør ny utvidelse.
* `UNSUPPORTED-REFERENCES-VALID-PUBLIC.json`: **315** kontroller på gjeldende
  DLL; 140 faktiske guard-denials over 35 aliases/32 DTO-er, begge brukere
  var faktiske native administratorer. Uendret native metadata etter hvert
  avslag. Offentlig direkte element, byteidentisk `/File` og faktisk lagret/
  tilbakestilt tagg bestod. Tags er **NameIdPair[]** (`[{Name:…}]`), ikke
  string[]. Tidligere no-op forventningsfeil er bevart separat.
* `PLAYLIST-HOOK-FAILURES.json`: 90 kontroller, alle tre reelle playlist-
  hooks (AddListItems/CreateItem/GetChildFolder) ved både tap og konkurranse,
  ingen native sideeffekt, eksakt restore og actual Publisher-positive.
* `AUDIO-PLAYLIST-NATIVE-BINDINGS.json`: første 36 kontroller med ekte MP3/
  Audio og private native bindinger. Skriptet er siden utvidet med deletion/
  restart: kjør den nye varianten med env `A_CLOSURE_PLAYLIST_AUDIO_ONLY=1`.
  Må være `--movies` for fixture-kildene. Ikke bland legacy music-bindinger
  inn etter faktisk Publisher-journal har etablert streng rootautoritet;
  dette oppsettet avvises korrekt og er bevart som mislykket prøve. YouTube
  selv publiserer ikke privat Audio; ikke påstå at Audio er Publisher-støtte.

Alle de tidligere bevisene i samtalen (660 native, 1 401 store Items,
recovery47/pending49, userdata384 hver baseline/kandidat, ni mutasjons-
skriverprøver, tre session writer14, fem in-memory-sentineler, osv.) finnes
fortsatt. De må vurderes og relevante prøver kjøres på samme sluttkandidat.

## Native kontrakter og Windows

`Audit/RouteGraph.cs` produserte konservativ transitiv native graf på
13 270 noder i `NATIVE-TRANSITIVE-ROUTES.json` (43 MB). Alle opprinnelige
A-relevante ruter finnes; 159 manglende gamle rows gjelder andre kapitler.
Grafen inkluderer async/iterator og interface/virtual-kandidater; er **ikke**
runtimebevis. Rutekartets status må kobles til faktiske HTTP-bevis.

SQL-helper `GetMediaStreamValuesFromItemQuery` har ulik Windows/Linux
IL-hash, men instruksjoner med løste operandnavn, lokaler, stack og EH er
identiske: `CODEC-SQL-CONTRACT-COMPARISON.json`. Windows D834A395… og Linux
EFDA0A75… er nå eksplisitt akseptert. Alle tolv øvrige manager/repo-hasher
var identiske. Linux DLL-er ligger ignorert under
`bin/QUERY-CONTRACT-DIAGNOSTIC/native-assemblies`.

Windows-fixture er task-owned med `.A-closure-owner` under own worktree
`verification/WatchState/bin/emby-isolated`. Ingen Windows-server aktiv nå.
To nye startup-prøver på `80048664…` bestod både default heap og 512 MB,
25 s observasjon etter ready, faktisk sluttstopp:
`WINDOWS-DEFAULT-HEAP-STARTUP.json`, `WINDOWS-512-HEAP-CONTROL.json`.
Den gamle Windows playlist-prøven hadde 117 kontroller, men døde ved restart
med CLR-fatalerror; dette er fortsatt ikke full 129-proof.
**Ikke endre Harmony på grunnlag av den stacken:** denne turen feilet også
vanlig `dotnet build` uten Harmony med samme CLR-kode i LINQ/PDB/StackTrace.
Etterpå har egne bygg brukt process-only `DOTNET_TieredPGO=0`, `-m:1`,
`-nr:false`, `-p:UseSharedCompilation=false`, med env fjernet før Linux-
tester. Ingen globale miljø-/WSL-/Dockerinnstillinger er endret. Bygg går
uten advarsler. Native start- og Harmony-årsak er ikke bevist.

Windows-dataene har fortsatt A-deleted/B-active fra gammel contract. En ny
full Windows-prøve må først rydde/reset **hele egen fixture konsistent**,
inkludert DB + privat autoritet sammen, ikke bare Profile.json. Original
lokal isolated WatchState-database som tidligere ble kopiert var 43 rows og
uten youtube-personal-mappe. Les kilde/guard på nytt før ev. reset/kopi.
Ikke kontroller eller rydd andre prosesser/mapper. Eget serverkontrollskript
ligger i own worktree `verification/EmbyFixture/Start-IsolatedServer.ps1`.

## Akkurat nå / neste steg

`HOME-SETTINGS-SUBJECTS.json` bestod **68** kontroller på gjeldende DLL:
faktisk lagrede home rows, raw searched userdata, save/delete/move/clear
forged subjects, private/public SectionItems, profilesletting og restart.
Ny fixture `AHomeState` i DiscoveryStreams.cs er kompilert.
Aktiv Python-prøve nå: `Test-CodecDiscovery.py`, utvidet med HDR enumtyper,
output `EXTENDED-CODEC-DISCOVERY.json`. Poll før annen prøve på samme port.

Etter dette: utvidet codec-test med ExtendedVideoTypes, Audio deletion/restart,
session writers18 for logout/disabled/profile, full native660, store Items1401,
Recovery47/Pending49/Patches43/OtherBuild/PersonScale, playlist129+legacy145 og
komponent46/scope9 på samme ferdige kandidat. Rekkefølge og tester må tilpasses
eventuelle faktiske nye feil. Samtidige benchmarks kjøres alene.

Lilflix: ny begrenset prøve med ekte Google publiserte 2/2 videoer hver og
bestod egne/fremmede kontroller på gammel 8BB3D115. Seks varme Items tok
1035,18/1119,15/1081,91/1053,56/1033,30/983,26 ms; fem av seks feilet kravet
under ett sekund. Alt er ryddet med faktisk native lifecycle/readback; eget
MCP-svar var vellykket. Ikke påstå kvoteblokkering nå. Eksisterende HA-config
og Remote.py brukes uten å vise tokens/URL-er. Ny kandidat er ikke deployet.
TODO forbyr ny installasjon som del av undersøkelsen; tidligere autorisasjon
gjaldt frossen gammel DLL. Gjør alt annet konkret/ferdig før eventuell siste
forespørsel om akkurat den ferdige kandidatens installasjon og avgrenset prøve.
