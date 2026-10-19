# Sluttf?ring av fem TODO-punkter

Arbeidskopi fra 25515a35db945842b648aa06af6e9dd992088f2d; ingen ren
utgivelsescommit. Endringer som allerede l? i arbeidskopien er bevart.
Slutt-DLL: 8BB3D115A4CD629D41CDA251FDAE34954CF92F66B6B2B8720D2CB01D634C0103.
Dette inkluderer den samtidige profilvisningen av administratorens videokvoter.
Den f?rste kandidaten EFFB677A? bestod eier/fremmed p? Lilflix, men varme
Items tok 1,29?1,51 s. Denne feilpr?ven, installasjonen og oppryddingen
beholdes som FIRST-CANDIDATE-/LILFLIX-FIRST-CANDIDATE-evidens.
Sluttkandidaten bruker den eksisterende inventarordboken direkte og reserverer
de avgrensede s?kehintene for ?vrige metadatafamilier. Personkilder har egen
topologi og trenger ikke disse hintene. Alle native synlighets-/eier-/koblings-
kontroller kj?res fortsatt p? nytt; dette cacher ingen tillatelse.
SUMMARY.json binder sluttkontroller, kildefiler og verkt?y til eksakte hasher.

## 1. Kildeoversikt, skrivebarriere og koordinert gjenoppretting

St?tten gjelder de kontrollerte Windows/Linux Emby 4.10.1.0-kontraktene.
Fersk faktisk 4.10.0.40 avvises; dette beviser ikke karantene av en privat
produksjonsdatabase p? en ukjent build. Stopp serveren f?r bytte til en
ukjent build eller gjenoppretting med inkompatible kontrakter.

Faktiske Harmony-patcher fjernes og konkurrerende prefix settes inn p? den
native SaveItems-kjeden. Lister, ogs? offentlige, og en ventende HTTP-skriver
avvises; gjenopprettet kjede lager ny oversikt. Ingen nedgradering til gammel
eller uversjonert buffer tillates p? st?ttet native runtime. Forelder-/stibytter
f?r skriver er dekket i de tidligere NextFive2-pr?vene.

Faktisk NativePublisher og journal er pr?vd med aktive A/B-samlinger og
syntetisk kryptert profiln?kkel. Hele stoppede /config arkiveres og gjenopprettes
til nytt tomt volum. Alle inkluderte regul?re filer er byteidentiske f?r
oppstart; eier f?r eksakte mediebytes og fremmed avvises. En egen pr?ve
inkluderer Preparing-publisering for A og aktiv B: begge krypterte n?kler
bevares, uferdig A avvises, og B fungerer. Ikke bland gamle DLL-er med ny
klassifikasjonsautoritet. N?kler, journal, ledger, scope-par, native DB,
profiler og privat buffer/media m? f?lge samme stoppede snapshot.

Tidligere Windows-komponentdrap (32 observasjoner) og faktisk Linux/native
drap (321) er fortsatt avgrensede prosessavbruddsbevis. Str?mbrudd, native
Windows-serverdrap og atomiske snapshots av eksterne private mounts hevdes
ikke st?ttet. Ved privat mount utenfor /config m? alle slike mounts inng?
i samme stoppede backup; installasjonsverkt?yet avviser utilstrekkelig oppsett.

## 2. Store samlinger, kald oppbygging og langvarig last

Sluttpr?ven har 1 024 private Movies per eier, offentlige positivkontroller,
180,33 sekunders native publisering og seks parallelle Items/Views/Latest-kall.
22 nye filmer ble publisert. 774 lastkall ga 751 HTTP 200 og 23 lukkede 404.
Median: Items 1 346,55 ms, Views 808,76 ms, Latest 879,82 ms. Kald Items etter
bulkpublisering tok 685,50 ms; varme sekvensielle tok 584,74?596,83 ms.

M?leoppgaven er utf?rt. 404 og parallelle Items over ett sekund er et konkret
?pent tilgjengelighetsavvik, ikke en best?tt ytelsesgaranti. Last og stor
personoppretting overlappet p? samme lokale maskin, i separate isolerte
containere; dette er konservative m?linger, ingen maskinvareuavhengig benchmark.
Tidligere timeouter og feilede forventninger beholdes som diagnostikk.

Lilflix har 61 136 personer. Per-person-kildesp?rringer ble derfor erstattet
med en versjonert native person/kilde-topologi. Oppdatering av native people
invaliderer topologien. Brukerens synlige kilder og eierrettigheter beregnes
p? nytt for hvert kall; ingen tilgangsavgj?relse caches. En stor isolert
pr?ve har like mange faktiske personkoblinger, fordelt over offentlige filmer,
og 1 024 private filmer per eier. Alle 35 kontroller bestod: kaldt
19 736,02 ms, seks varme kall 285,86?358,19 ms (median 308,39 ms). Faktisk
UpdatePeople, ventende skriver og profiltilbakekalling pr?ves separat i
PERSON-MUTATION-EVIDENCE.json med en liten native Movie-indeks.

Et bredt Persons-s?k med totalantall traff 35 sekunders timeout i den f?rste
store pr?ven. PERSON-SCALE-FULL-COUNT-TIMEOUT-DIAGNOSTIC.json beholder feilen.
Et etterf?lgende unikt s?keord uten Movie-kildefilter ga null treff; ogs?
den feilpr?ven er beholdt. Den store sluttpr?ven avgrenses til hjemmekall
og faktisk topologigjenbruk. Persons-beviset gjelder eksplisitt native
Movie-kilder; ?vrige s?ke-/kilde-/tellerkombinasjoner hevdes ikke verifisert.

## 3. Lilflix

Se LILFLIX-PLAN.md, LILFLIX-BASELINE-EVIDENCE.json og
LILFLIX-BASELINE-CLEANUP.json. Gammel DLL ga korrekt eier/fremmed, men
1,86?2,09 sekunder for Items. Sluttinstallasjon, backup, faktisk m?ling og
opprydding dokumenteres separat n?r alle sluttkontroller har fullf?rt.

## 4. MovieRecommendations

Alle fire faktiske kategorier i den auditerte native implementasjonen er
pr?vd: SimilarToRecentlyPlayed, SimilarToLikedItem,
HasDirectorFromRecentlyPlayed og HasActorFromRecentlyPlayed. Ulike avspilt/
favoritt-fr? gir meningsfulle positive kategorier. Movie, Trailer og faktisk
LiveTvProgram (HTTP Type=Program) har private og offentlige positivkontroller.
Kilde-ID/navn, eier/fremmed, manipulert UserId, telling/paging, kildebytte,
profilsletting, omstart og endelig HTTP-skriver inng?r.

Den auditerte native handlerkjeden har ingen DTO-resultatcache. Gjentatte
kall er derfor ikke cachetreffbevis. En fixture lagrer et faktisk ikke-tomt
native RecommendationDto-svar og leverer det igjen uten nye kildesp?rringer.
Produksjonsgatene avviser fremmed og tilbakekalt innhold ogs? ved dette
p?viste shortcut-treffet; query-delta er null. Dette er en simulert cachevei
med native DTO-er, ikke en p?stand om skjult Emby-resultatcache.

## 5. Years, OfficialRatings, Persons, musikk og Credits

Rotkall til Years normaliseres til den auditerte rekursive SQL-aggregasjonen;
ellers returnerte native ikke-rekursiv rot null ?r fra view-mapper.
Konkrete foreldrekall beholder native semantikk. Positive ?r/rating/person-
verdier, navn/ID, filtre, telling/paging, UserId, tilbakekalling og omstart
inng?r. Artists, AlbumArtists, MusicGenres, artistprefixer og direkte navn
har meningsfulle private/offentlige kontroller. Alle kombinasjoner av ?vrige
musikkroller og filtre hevdes ikke verifisert.

Credits bruker faktisk native HTTP-handler og native gruppering av ikke-
tomme ActorCredit/DirectorCredit-resultater. Bare den eksterne provider-
transporten er syntetisk; ingen ekte kredittleverand?r hevdes pr?vd. Fremmed
utl?ser ikke provider, og profilsletting mens skriveren venter gir 404 uten
privat innhold. Direkte Person/Artist/MusicGenre og Credits reautoriseres
ogs? ved native factory og endelig skriver.

## Evidens og opprydding

NATIVE-EVIDENCE.json: 660 kontroller. WINDOWS-EVIDENCE.json: 128.
PERSON-MUTATION-EVIDENCE.json: 36, inkludert faktisk UpdatePeople og skriver.
PATCH-EVIDENCE.json: 43. RECOVERY-EVIDENCE.json: 47.
PENDING-RECOVERY-EVIDENCE.json: 49. Komponent: 46, scope: 9, metadata: 5.
Runtime-adapter: 7 + 2; adapteren er ikke native HTTP-bevis.

Hver pr?ve leser frav?r av egne containere, nettverk og volum tilbake.
Windows fjerner egne brukere, biblioteker, media, profiler og fixture og
stopper serveren. R? logger, tokens, n?kler og mediefiler ligger ikke i
portable leveranser. Historiske diagnostikker beholder sin egen feilstatus
og DLL-identitet; de regnes ikke som best?tte sluttkontroller.
