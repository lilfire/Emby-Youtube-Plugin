Historisk A-seksjon fra TODO f?r sluttmanifestet. Lenker er opprinnelig relative til repo-roten.

## A. API-dekning, oppdagelse og mutasjoner — P0

Ny sluttføringsavlesning 2026-10-16:
[status, native mutasjonskjeder og gjenstående ferdigkrav](verification/FollowUp/A/Closure/REPORT.md).
Tidligere installasjon av `8BB3D115…` er lest som fullført med verifisert
backup. Den avgrensede private Lilflix-prøven traff `YouTubeQuotaExceeded`
for begge kontoer før publisering; den gir derfor ikke nytt eier-/fremmed-
eller tidsbevis. Begge prøvekontoer, biblioteker og private mediefiler er
ryddet med readback. Rating-handlerens manglende skriveoperasjon er forklart
ved native IL-inspeksjon; øvrige mutasjonsspørsmål står fortsatt åpne.

### Utgivelsesblokker: item-list-gate gir 404

[Feilrapport](docs/BUG-2026-10-14-item-list-gate-404.md) og
[undersøkelse](docs/INVESTIGATION-2026-10-14-item-list-gate-and-todos.md).
Historisk utrulling av DLL `2DE94E0F…` på Lilflix: HA `embymedia` var `loaded`.
Utvalgte servernøkkelkall og en ordinær brukers Items/Views/Latest ga HTTP 200,
med brukerlistene på 1,53–1,78 s. Dette er enkeltmålinger etter omstart.
Da var `SourceBarrierInstalled=false`: kildebufferen var ikke aktiv på Linux;
full skanning ble brukt som reserve. Se [utrullingsrapporten](verification/PersonalChannels/LILFLIX-ALPHA-DEPLOYMENT.md).
Alfa-innstillingen deaktiverer ikke tilgangsgatene.

Oppfølging av innloggede brukeres 404 er utført 2026-10-15:
[rapport](verification/FollowUp/ItemListGate404/LOGGED-IN-REPORT.md).
126 isolerte native kontroller bestod med tomme kilder, gjenbrukt kildeoversikt,
Views-rotkilder uten ny query, eier/fremmed, profilsletting og omstart.
Åtte lesekall på Lilflix ga 200 på 1,33–1,51 s; gjeldende logg hadde ingen
treff på de undersøkte 404-/gatefeilmønstrene. Andre native resultatcacher,
roterte logger og generell feilfrihet er ikke bevist.

Oppfølging av de fem neste punktene er samlet i
[rapporten](verification/FollowUp/NextFive/REPORT.md). Lokal kandidat
`E91B5784…` retter Similar for de prøvde native inngangene og forkaster
konkurrerende kildepatcher uten å gjenopplive gamle oversikter. Windows-regresjon:
128 native kontroller; komponent: 46/46; runtime: 7 + 2 kontroller.
Samlet offline restore til nytt Linux-volum og et fullstendig serverstopp som
midlertidig tiltak er prøvd. Kandidaten er ikke installert på Lilflix.

- [ ] Fullfør støtte- og gjenopprettingsbevis for den implementerte
  [private kildeoversikten og skrivebarrieren](verification/FollowUp/PrivateInventory/IMPLEMENTATION.md):
  prøv andre builds, nye mappe-/kildeendringsracer, tap/konkurranse om patcher
  og avklar koordinert backup/gjenoppretting av klassifikasjonsautoriteten.
  Windows-prosessdrap er prøvd ved første migrering, aliasoppdatering og
  migreringsfullføring: 32/32 samleobservasjoner og 46/46 regresjonskontroller
  bestod. To ferske prosesser per scenario bekrefter lukket avslag også for
  offentlig innhold ved inkonsistens; ferdigskrevet par beholder eier/fremmed-
  kontrollene. Se [avbruddsrapporten](verification/FollowUp/PrivateInventory/CrashRecovery/REPORT.md).
  Faktisk Linux/native prosessdrap ved de samme fire grensene er også prøvd:
  321/321 observasjoner, fire containerdrap og åtte etterfølgende oppstarter.
  [Linux/native-rapporten](verification/FollowUp/PrivateInventory/CrashRecovery/LINUX-NATIVE-REPORT.md)
  dokumenterer HTTP-kontroller, uendret filpar og opprydding. Strømbrudd og
  Windows native-serverdrap dekkes ikke. Tapt eller skadet klassifikasjonsautoritet
  feiler lukket; automatisk reparasjon er ikke levert.
  Kontrakt-/Linux-bevis finnes i [rapporten](verification/FollowUp/PrivateInventory/LinuxBarrier/REPORT.md).
  Omstartslåsingen er rettet i lokal kandidat `69A4DC67…`;
  [rettelse, regresjon og begrensninger](verification/FollowUp/PrivateInventory/LinuxBarrier/VIEW-READ-REPORT.md).
  Kandidaten er ikke installert på Lilflix.
  Ny oppfølging prøver konkurrerende/tapte patcher, avslag på faktisk
  4.10.0.40-runtime og samlet offline restore av syntetisk Linux-state til
  tomt volum med byteidentisk readback og eier/fremmed etter oppstart.
  Ny [oppfølging av neste fem punkter](verification/FollowUp/NextFive2/REPORT.md)
  prøver faktisk NativePublisher/journal, syntetisk kryptert nøkkel og samlet
  offline restore til tomt volum, med byteidentisk readback av alle filer og
  eierbytes/fremmedavslag etter oppstart. Faktiske native forelder-/stibytter
  før fire ulike HTTP-skrivere avvises også. Støtte på andre serverbuilds,
  avbrutt publisering, eksterne mounts, strømbrudd og øvrige restoregrenser
  er fortsatt åpne.
- [ ] Utvid målingene til større private A/B-samlinger, kald oppbygging,
  langvarig native scan-/publiseringslast og parallelle hjemmekall. Kandidat
  `D062C89B…` har varme sekvensielle Items på 0,56–0,57 s og Tags på 0,80–0,86 s
  ved 62 566 syntetiske elementer; seks parallelle kall gir medianer på
  0,65–1,11 s. Under ett sekund er ikke dokumentert for all parallell last.
  Ny kandidat er målt med 512 private filmer per eier og offentlige
  positivkontroller: første Items etter bulkpublisering 370 ms, varme Items
  372–545 ms. Parallelle rutemedianer var 1,21–1,23 s; 9/33 lastkall ga
  lukkede 404-avslag. Videre last med samtidige native publiseringer traff
  35 sekunders timeout; dette er et åpent stabilitetsavvik, ikke bestått støtte.
  En senere 120-sekunders lastfase fullførte 14 publiseringer og 603 kall
  (554 HTTP 200, 49 lukkede 404); en feil Latest-etterforventning er bevart
  som mislykket kontroll. Korrigert separat 40-sekunders prøve fullførte
  398 sikkerhets-/kontrollobservasjoner og eier/fremmed etter last, men 22
  tilgjengelighetsavvik. Tidligere timeouter er fortsatt uavklarte.
  [Målinger, korrigert prøve og bevart feilevidens](verification/FollowUp/NextFive/REPORT.md).
  Ny kandidat `8AE28D19…` retter kvadratisk aliasfletting og nestet native
  lesing som kunne låse seg mot en ventende skriver. Med 1 024 private Movies
  per eier fullførte 180,83 s last, 22 native publiseringer og 942 lastkall:
  882 HTTP 200 og 60 lukkede 404. Items-medianen var 1,15 s. Kaldt og to
  varme oppstartskall etter bulkpublisering fikk også 404. Dette er ikke
  bestått tilgjengelighet eller en generell rettelse av alle tidligere timeouter.
  [Stakker, rettelser og beholdte feilprøver](verification/FollowUp/NextFive2/REPORT.md).
- [ ] Etter separat avtalt test: bekreft privat eierkontroll og fremmedskjerming
  på Lilflix, samt Items?Limit=12 under ett sekund. Oppstart/utvalgte offentlige
  brukerlister er verifisert, men hovedserveren har ikke nye private prøvesamlinger.
  Den senere avgrensede sluttprøven er dokumentert i
  [planen](verification/FollowUp/FinishFive/LILFLIX-PLAN.md). Nytt forsøk
  2026-10-16 stoppet på Google-kvote før publisering og ble ryddet; nødvendig
  privat innholds- og tidsbevis mangler fortsatt. Ingen belastningsprøve er kjørt.
Det midlertidige alternativet er avklart med J sin rollback-kontrakt:
fullstendig stopp av Emby stanser ny serverutlevering, med full nedetid.
Eierbytes før stopp, avslag under stopp og eksakte eierbytes/fremmedavslag
etter restore er prøvd isolert. Tiltaket er ikke aktivert på Lilflix og
innebærer ingen godkjenning av videre drift eller DLL-rollback med private
rester. Se [prosedyre og begrensninger](verification/FollowUp/NextFive/REPORT.md).

Undersøkelse utført 2026-10-14: [rapport](verification/FollowUp/A/REPORT.md),
[587 deklarerte ruter](verification/FollowUp/A/ROUTES.csv) og portable
HTTP-/state-/race-bevis i samme mappe. Produksjonskode og Lilflix er uendret.
Kapittelet er fortsatt åpent: matrisene påviser hull, ikke full skjerming.
Ferdige undersøkelser og deres begrensninger er flyttet til rapporten.

Similar er rettet i den lokale kandidaten: alle sju native rutealiaser er
prøvd med Movie-frø, eier/fremmed, offentlig innhold, UserId-manipulasjon,
paging, frøbytte ved query, profilsletting, restore/omstart og faktisk skriver.
Artist-/albumfrø avvises som ikke støttet; andre medietyper har ikke eget
positivt støttebevis. [Rettelse og nøyaktig omfang](verification/FollowUp/NextFive/REPORT.md).

MovieRecommendations og metadata er rettet i lokal kandidat `8AE28D19…`
innenfor prøvd omfang: 427 native kontroller av Years/OfficialRatings
(rekursive Movie-kilder), Persons og direkte personnavn, samt faktiske
skuespiller-/regissørkategorier med kilde-ID/navn, telling/paging, UserId-
manipulasjon, kildebytte før skriver, profilsletting og omstart. Offentlig
innhold og delt person har positive kontroller. Kandidaten er ikke installert
på Lilflix. [Omfang og begrensninger](verification/FollowUp/NextFive2/REPORT.md).

- [ ] Fullfør MovieRecommendations-bevis for øvrige kategorier/medietyper,
  påviste native resultatcachetreff og øvrige kilde-/cachegrenser før bredere
  støtteerklæring. Gjentatte kall alene beviser ikke cacheproveniens.
- [ ] Fullfør resterende navn-/ID-familier og Credits med meningsfullt
  positivt og negativt innholdsbevis. Ikke-rekursive Years ga native null-års-
  feil og lukket 404 i den nye prøven; det er ikke positiv rutestøtte.
  Musikkfamiliene, øvrige filter-/tellerkombinasjoner og Credits står åpne;
  tomme svar er ikke nok.
- [ ] Lukk påvist fremmed kildebruk og metadatautlevering via oppretting,
  tillegg og lesing av spillelister. Prøv removal, avledet eierskap,
  tilbakekalling, omstart, manipulerte referanser og native persisted state.
  Ny lokal kandidat `7B01B4F4…` har kildekontroll ved API og faktisk native
  commit, SQL-filtrering før telling/paging og varig privat klassifisering
  av avledede lister/mapper. 129 native-/HTTP-kontroller og 46 + 9
  komponent-/scope-kontroller bestod. Faktisk NativePublisher/journal,
  source-swap, Move, DELETE-/POST-removal, tømt liste, offentlig kilde i
  privat mål, ventende HTTP-skriver med profilsletting, eksplisitt lifecycle-
  opprydding og omstart inngår. Kandidaten er ikke installert på Lilflix.
  Senere kandidat `32FE8FF6…` har også faktisk offline oppgradering fra gammel
  DLL med private/blandede lister, feil native eier, fremmed administrator,
  fysisk foreldermappe, oppdagelsestelling, removal og omstart: 145 kontroller.
  Samme DLL bestod 129 nye-listeregresjoner og 46 + 9 komponent-/scope-kontroller.
  [Oppgraderingsrapporten](verification/FollowUp/A/Closure/LEGACY-REPORT.md)
  skiller dette fra fortsatt lukket 404 under native metadataarbeid etter removal.
  Tapt historikk før første klassifisering, øvrige medietyper/skriveveier,
  patchtap, last og native Windows-bevis mangler fortsatt. Se
  [spillelisterapport og beholdte feilprøver](verification/FollowUp/A/Closure/PLAYLIST-REPORT.md)
  og [sju avgrenset prøvde ruter](verification/FollowUp/A/Closure/PLAYLIST-ROUTES.csv).
- [ ] Avklar rating-set som gir 200 uten native Rating-endring, offentlig
  userdata-mutasjon med manipulert UserId, og Refresh som aksepteres også
  anonymt. Skill native baseline og faktisk bivirkning fra bare HTTP-status.
  Ny baseline-/kandidatprøve leser faktisk userdata og observerer provider-
  køen: rating-set er native no-op; de prøvde offentlige favorittaliasene
  endrer autentisert brukers tilstand selv med fremmed URL-UserId. Gyldige
  anonyme Refresh-kall gir 401 uten køinnsetting, men autentisert B kan
  faktisk køsette Refresh av A sin private video. Dette hullet er fortsatt
  åpent. [Native bivirkninger og avgrensning](verification/FollowUp/A/Closure/MUTATION-REPORT.md).
- [ ] Fullfør rutekartets åpne bevis: transitive native datakilder, faktiske
  factory-/skriverkjeder, runtime-aliaser og ikke prøvde ruter. Deklarert
  inventar/IL er ikke et fullstendig rutebevis.
- [x] Utvidet beståtte GetItems-prøver til større flersidige blandede samlinger
  og øvrige sorteringer/filtre. Behold offentlige og private positivkontroller
  og filtrering før telling/paginering.
  1 401 native kontroller bestod med 512 private Movies per eier, 128
  offentlige seed-filmer, begge rutealiaser, SortName/DateCreated i begge
  retninger, sidegrenser og sammenhengende sider, faktisk played/favorite-
  filtrering, blandede ID-er, UserId, profilsletting og omstart. Native
  total 0 etter siste rad er skilt fra fulle tellinger på ikke-tomme sider.
  [Omfang, readback og beholdte feilprøver](verification/FollowUp/A/Closure/LARGE-ITEMS-REPORT.md).
- [x] Avklart Views-testens tellerforventning når den isolerte databasen har
  et ekstra Playlists-view. Ny eksplisitt prøve binder offentlig bibliotek,
  privat eierrot og native Playlists-identitet: gammel og ny DLL bestod
  113/113 kontroller hver på Linux 4.10.1.0, også etter profilsletting/omstart.
  Views bruker hele arraylengden som total og støtter ikke paging; Limit=1
  og StartIndex 0/1/2/50 er prøvd som ignorerte parametere. Se
  [ny tellekontrakt og avgrensning](verification/FollowUp/A/Closure/VIEWS-COUNT-REPORT.md).
  Tidligere tolv Windows-avvik beholdes som feilevidens i
  [baseline-/kandidatsammenligningen](verification/FollowUp/PrivateInventory/LinuxBarrier/VIEW-READ-REPORT.md).
- [ ] Utvid beståtte query-/resultat-/skriver-racer til nye rute-/metadata-
  familier og faktiske mutasjons-/kildeendringer. Verifiser avslag uten
  private navn, ID-er, tellere og entity-headere i alle støttede forløp.

Ferdig når hver aktuell rute har eksplisitt status: prøvd, ikke relevant,
ikke støttet eller åpent hull, med eget positivt/negativt bevis.
Startkilder: PRODUCTION-SUGGESTIONS, PRODUCTION-ITEM-COUNTS,
PRODUCTION-METADATA-LISTS, PRODUCTION-METADATA-REFERENCES,
PRODUCTION-SEARCH og PRODUCTION-SEARCH-MUTATION-RACES i verification/PersonalChannels.
