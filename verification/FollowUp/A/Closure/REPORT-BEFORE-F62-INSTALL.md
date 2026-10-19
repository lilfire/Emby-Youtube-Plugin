# Kapittel A: installert kandidat, åpent tidskrav

**Ny kandidat klar og godkjent 2026-10-19:** [F62C10A8-rapport](LATENCY-REPORT.md), [manifest](LATENCY-RELEASE-MANIFEST.json) og [reviewpakke](LATENCY-REVIEW-PACKAGE-EVIDENCE.json). 6 404 beståtte native observasjoner samt 55 komponent-/lagringskontroller, med presise Audio-/Windows-vilkår og bevarte feil. Brukeren har godkjent [den nye installasjons- og prøveplanen](LILFLIX-LATENCY-PLAN.md); installasjon og prøve pågår. A er fortsatt åpent til seks faktiske varme Items-målinger består. Planens og reviewmanifestets statusfelt er frosne før godkjenningen; [godkjenningskvitteringen](LILFLIX-LATENCY-APPROVAL.json) dokumenterer den senere tillatelsen.

**Gjeldende status 2026-10-19 etter godkjent produksjonsprøve:** DLL `353EDCC7…`
er installert på Lilflix etter full stoppet backup og vellykket arkivsammenligning.
Samme container, uendret plugin-XML, DLL/rettigheter, gater, kildebarriere og
arbeider er lest tilbake. To ordinære kontoer publiserte to ekte Google-videoer
hver. Alle eier-/fremmedkontroller bestod. **Tidskravet feilet i alle seks varme
Items-kall:** 1053,31 / 1117,39 / 1092,90 / 1113,81 / 1111,11 / 1178,14 ms.
Første separate kalde oppslag tok 1428,04 ms. A er derfor fortsatt åpent.

[Installasjonsbevis](LILFLIX-CANDIDATE-INSTALL-STATUS.json),
[rettigheter og container](LILFLIX-CANDIDATE-INSTALL-READBACK.json),
[faktiske målinger og innholdskontroller](LILFLIX-CANDIDATE-PRIVATE-EVIDENCE.json),
[full prøvespesifikk opprydding](LILFLIX-CANDIDATE-PRIVATE-CLEANUP.json) og
[serverkontroll etterpå](LILFLIX-CANDIDATE-FINAL-READBACK.json) er lagret.
Ingen ekstra Items-prøve er kjørt på hovedserveren. Videre ytelsesarbeid skjer
isolert i `C:/git/.codex-worktrees/emby-A-latency-20261019`; den installerte og
tidligere isolert prøvde kandidaten beholdes uendret.

[Ytelsesoppfølgingen](LATENCY-FOLLOWUP.md) dokumenterer den isolerte
reproduksjonen, rettelsen og pågående regresjoner på en ny kandidat.

Teksten nedenfor dokumenterer den isolerte kandidaten **før** installasjonen.
Utsagn der om manglende installasjon er historiske; statusen over og det
oppdaterte [manifestet](RELEASE-MANIFEST.json) gjelder nå. En urørt kopi av
før-installasjonsrapporten finnes i [arkivet](REPORT-PRE-DEPLOYMENT.md).

Oppdatert 2026-10-19. De isolerte A-kravene er avklart innenfor det eksplisitte
[st?tteomfanget](SUPPORT-CONTRACT.md). **?n A-oppgave gjenst?r:** separat avtalt
installasjon av denne kandidaten og den avgrensede private innholds-/tidspr?ven
p? Lilflix. Kandidaten er ikke installert der. Dette er ingen godkjenning av
hele alfaen, andre kapitler eller generell feilfrihet.

## Eksakt kandidat og verifikasjon

Produksjons-DLL SHA256:
`353EDCC71ED3F5590354B496EC3D3AAFD1ED2EE9E043DFD9C151636869B8B984`.
Fixture SHA256:
`EF8900AFA3DAD2686F776CE6F9B3F6A7F0CE7E0D3024158ED9EC115EB5DA2868`.

[Sluttmanifestet](RELEASE-MANIFEST.json) validerer **6 238 best?tte native
kontrollobservasjoner i 39 kj?ringer**, samt **46 komponent- og 9 scope-kontroller**.
Observasjoner er innholds-/state-/grensekontroller, ikke 6 238 forskjellige
ruter eller en statistisk garanti. Bygget, installert test-DLL og readback
etter hver native kj?ring har samme hash. SDK-adapterkontroller telles separat.

Alle produksjons-CS-filer i den delte arbeidsmappen er byteidentiske med
kildene i `C:/git/.codex-worktrees/emby-A-closure-20261016`. Basiscommit er
`25515a35db945842b648aa06af6e9dd992088f2d`; arbeidskopien er endret, ikke en
ren utgivelsescommit. Manifestet binder faktiske kilde- og evidenshasher.
Alle byggkjeder og ProjectReferences har egne bin/obj i dette worktreeet.
Audit-verkt?yet har egne mapper i Closure og ingen produksjonsreferanse.
Sluttbyggene hadde null feil og advarsler. Felles bin/obj er ikke brukt.

Linux: ekte Emby 4.10.1.0, .NET 8.0.28, image
`sha256:997e8c1ea1fde7d303eb455143e7be77dc4f20cb06acb11ffdcbcfaa87186ec2`.
Eksperimentell fixture-gate er deaktivert; produksjonsgatene brukes. Mediene og
metadataene er syntetiske native kilder. Google inng?r bare i den separate
Lilflix-pr?ven, ikke i de isolerte bevisene.

## Endret atferd

* Spillelistekilder kontrolleres ved API og faktisk native commit. Nye og gamle
  private/blandede lister f?r varig avledet klassifisering; t?mming gj?r dem
  ikke offentlige. Eierskap vurderes ogs? mot native eier og fysiske foreldre.
* Refresh kontrollerer den faktiske kilden ved QueueRefresh. Et bytte til en
  fremmed kilde etter API-autorisasjon avvises. Privat rekursiv folder-refresh
  er eksplisitt ikke st?ttet.
* Eierl?s anskaffes f?r kildelesing og overf?res samlet til HTTP-skriveren.
  Dette retter l?serekkef?lgen bak de tidligere 404-avvikene under publisering.
  Endelig skriving validerer fortsatt token, konto, profil, kildeversjon og
  objektsentineler. Det lagres ingen gjenbrukbar eiertillatelse i kildeoversikten.
* HomeSections, Ancestors, root og biblioteklister filtrerer faktiske native
  kilder f?r DTO/telling. Query-fasetter og codec-aggregater bruker samme
  kildegrense. Autentisert bruker bestemmer subjektet.
* Metadata-/delings-/sletteoperasjoner uten en privat commit-/produsentkontrakt
  avvises f?r native dispatch, ogs? for eier og administrator. Offentlig native
  fil og faktisk lagret/tilbakestilt tagg har positive kontroller. Avslag er
  eksplisitt manglende privat st?tte, ikke en implementert redigeringsfunksjon.
* Rating-set p? den auditerte native builden er en dokumentert native no-op.
  Det hevdes ikke at HTTP 200 lagrer Rating. De ?vrige userdata-aliasene er
  kontrollert mot faktisk lagret tilstand og autentisert subjekt.

## Beslutninger for de tidligere A-punktene

| Omr?de | Sluttbevis og beslutning |
|---|---|
| Kildeautoritet, patcher og restore | [43 patchkontroller](RELEASE-PATCHES.json), [47 samlet restore](RELEASE-RECOVERY.json), [49 Preparing/Active-restore](RELEASE-PENDING-RECOVERY.json), [36 personmutasjoner](RELEASE-PERSONMUTATION.json), [40 direkte objektsentineler](RELEASE-EPOCH-SENTINELS.json). Faktisk NativePublisher/journal og syntetisk kryptert n?kkel, tomt volum, byteidentisk readback f?r oppstart og eier/fremmed etterp?. [Annen build 4.10.0.40](RELEASE-OTHERBUILD.json) avvises som ikke st?ttet. Fysisk str?mbrudd, vilk?rlige eksterne mounts og automatisk reparasjon har ingen st?tteerkl?ring; konsistent prosedyre er skrevet. |
| Stor, kald og samtidig last | [1 040 kontroller](RELEASE-LOAD.json): 181 s, 1 024 private Movies per eier, elleve nye per eier, 843/843 m?lte kall HTTP 200, null availability failures. [35 personindekskontroller](RELEASE-PERSONSCALE.json): 61 136 faktiske personer, kald Items 20 135 ms, varm median 303,48 ms. Se [m?lerapporten](LOAD-REPORT.md). |
| Recommendations og ?vrige metadata | [660 native kontroller](RELEASE-NATIVE.json), [156 distinkte core-kontroller](RELEASE-CORE-DISCOVERY.json), [182 fasett-/alias-kontroller](RELEASE-DISCOVERY-FACETS.json), [171 streammetadata-kontroller](EXTENDED-CODEC-DISCOVERY.json), [281 Similar-kontroller](RELEASE-SIMILAR.json). Fire faktisk produserte anbefalingskategorier, Movie/Trailer/Program, reelle navn/ID/Credits og Audio-metadata. Cacheadapterens shortcut avvises uten ny query; dette er ikke et organisk cachetreffbevis. |
| Spillelister | [129 nye-listekontroller](RELEASE-PLAYLIST-CONTRACT.json), [145 gamle/oppgraderte](RELEASE-LEGACY-PLAYLISTS.json), [90 faktiske hooktap/-konkurranser](RELEASE-PLAYLIST-HOOKS.json), [52 Audio-kontroller](AUDIO-CREATE-READBACK.json) og [50 med opprinnelig kaldt oppsett](AUDIO-COLD-CREATE-DIAGNOSTIC.json). [Windows](RELEASE-WINDOWS-PLAYLISTS.json): 126 kontroller i angitt prosesskonfigurasjon. Audio-kaldavvik og Windows-avvik er bevart og begrenser tilgjengelighets-/plattformp?standene. Tapt historikk krever konsistent backup; uverifiserte importveier st?ttes ikke. |
| Rating, UserId og Refresh | [384 lagrede userdata-kontroller](RELEASE-USERDATA-SUBJECTS.json), ni kj?ringer ? 28 mutasjonsskriverkontroller og [57 refresh-kontroller](RELEASE-REFRESH-SECURITY.json). Se manifestets eksakte ni filer; native baseline er beholdt i [baselinebeviset](USERDATA-SUBJECT-BASELINE-EVIDENCE.json). |
| Rutekart | [587 runtime-aliaser med eksplisitt status](ROUTE-CLOSURE.csv): 74 pr?vd, 35 privat ikke st?ttet, 478 utenfor A/irrelevante etter angitt begrunnelse. De opprinnelige 125 A-rowene er avklart; Suggestions og Move er ogs? tatt med. [Grafbevis](ROUTE-GRAPH-EVIDENCE.json): 13 758 native noder og 172 separate dispatcher-/factory-/skriverrotmetoder. [Komprimert transitiv graf](NATIVE-TRANSITIVE-ROUTES.json.gz) er statisk potensial, ikke runtimebevis. [268 ruteobservasjoner](RELEASE-ROUTE-SURFACE.json) hadde ingen fremmede mark?rer; tomme svar gir ikke positiv st?tte. [315 unsupported-kontroller](UNSUPPORTED-REFERENCES-VALID-PUBLIC.json) pr?ver alle 35 aktuelle aliaser med begge faktiske administratorer. |
| GetItems og Views | [1 401 store Items-kontroller](RELEASE-LARGE-ITEMS.json) og [113 Views-kontroller](RELEASE-VIEWS-COUNTS.json), samme slutt-DLL, blandede sider, native telling, UserId, sletting og omstart. Views ignorerer paging. |
| Racer og tilbakekalling | 18 meningsfulle native resultatfamilier ved faktisk registrert skriver: [utlogging](FINAL-18-WRITERS-LOGOUT.json), [deaktivert konto](FINAL-18-WRITERS-DISABLED.json), [profilsletting](FINAL-18-WRITERS-PROFILE.json). Uavhengig B fungerer mens A venter; generic 404 uten private entity-headere etter tilbakekalling. Dette suppleres av query-/resultat-/kildeskift i ?vrige pr?ver. |
| Lilflix | **?pent.** Ny kandidat er ikke installert. En fersk [lesekontroll](LILFLIX-CURRENT-READBACK.json) 2026-10-19 bekrefter gammel 8BB3D115?, fungerende gater/arbeider og native assemblyer som matcher Linux-bevisene. |

## Lilflix: konkret siste steg

Den tidligere kvoteblokkeringen er ikke gjeldende sluttstatus. Senere faktisk
Google-pr?ve p? gammel `8BB3D115?` publiserte to videoer for hver av to ordin?re
pr?vekontoer. Eier/fremmed bestod. Fem av seks varme Items-kall feilet kravet
under ett sekund: 1 035,18 / 1 119,15 / 1 081,91 / 1 053,56 / 1 033,30 / 983,26 ms.
[Bevis](LILFLIX-PRIVATE-RETRY-EVIDENCE.json) og
[verifisert opprydding](LILFLIX-PRIVATE-RETRY-CLEANUP.json) er bevart.

[Den konkrete planen](LILFLIX-CANDIDATE-PLAN.md) l?ser installasjonen til
353EDCC7?, krever samlet stoppet backup med readback, samme container/image,
uendret plugin-XML, h?yest to virkelige Google-videoer per eier, seks sekvensielle
Items-kall og eier/fremmed. Ingen last eller feilinjeksjon p? hovedserveren.
Pr?vekontoer og media ryddes med produksjonens lifecycle og readback.
Installasjon og denne private pr?ven gjenst?r; rapporten kaller dem ikke best?tt.

## Begrensninger og opprydding

Windows-pr?ven bruker .NET 8.0.31, 256 MiB heap, TieredPGO=0 og
TieredCompilation=0 bare lokalt i den portable prosessen. Tidligere Windows
CLR-/setupavvik og ett manglende offentlig tillegg st?r som diagnostikk.
Etter restart lagret det offentlige tillegget ?n faktisk rad, og den siste
fulle pr?ven bestod. Ingen av disse funnene beviser ?rsaken til tidligere
avvik eller generell stabilitet med standardinnstillinger.

Ett kaldt Audio-create ga 404 etter at en privat klassifisert mappe var opprettet,
f?r native spilleliste og ListItems-commit. Feilen er bevart i
[AUDIO-CREATE-FAILURE-DIAGNOSTIC.json](AUDIO-CREATE-FAILURE-DIAGNOSTIC.json).
Begge p?f?lgende oppsett bestod; ?rsaken er ikke bevist. Generell kald
Audio-tilgjengelighet og YouTube-publisering av Audio er ikke godkjent.

En ny Similar-restartkontroll hadde en feil Latest-forventning etter at 512
nyere filmer var lagt til. HTTP var 200 uten fremmed innhold; den gamle filmen
l? ikke i topp tolv. [Feilforventningen](SIMILAR-RESTART-LATEST-EXPECTATION-DIAGNOSTIC.json)
er bevart. Den m?lrettede Similar-pr?ven er rettet og bestod 281 kontroller.

Alle native Linux-kj?ringer har bekreftet fjerning av container, relay, nettverk
og tilh?rende anonyme volumer. Hele det stoppede Windows-testmilj?ets programdata,
kopierte autoritet/database, gamle isolerte kj?ringer, pr?vefiler og authkopi
ble fjernet samlet. [Readback](WINDOWS-RELEASE-CLEANUP.json) bekrefter ogs? at
originalens database er byteidentisk. Native binaries beholdes til statisk audit;
den delte originalfixturen og Lilflix er ikke endret av denne oppryddingen.

Historiske delrapporter, mislykkede pr?ver og [tidligere sluttrapport](REPORT-BEFORE-RELEASE.md)
er beholdt. Sluttmanifestet angir hvilke konkrete best?tte pr?ver som gjelder
kandidaten. St?tte utenfor [kontrakten](SUPPORT-CONTRACT.md) skal ikke utledes fra
antall kontroller eller fra frav?r av fremmede mark?rer i et diagnostisk svar.
