# G – jobber, Google, videobuffer og lagringsgrenser

## Gjenoppretting, RSS og kvoter, 29. desember 2026

Alle tre punktene fra oppfølgingen av 2.1.2.3 er lukket. Kildecommit
`0c6986753ae95f2985cdc7dec35c1af62d50cf6e` bygger på `7bc2b97`.
Produksjons-DLL-en har SHA-256
`0BCFFF61389E5ABDF27B2E0733B151FAABED224108A13BD9A0ED4441D946FB2A`.
[Kontroller, versjoner og opprydding](UPLOADS-20261229.json) dekker
204 beståtte kontroller inkludert oppstart og regresjoner.

### Resultater

| Kjøring | Miljø | Bestått |
| --- | --- | ---: |
| [Test-Uploads.py](Test-Uploads.py) med `--linuxserver-4103` | Emby 4.10.3.0, Linux x64, `emby-g-uploads-45180cdbbe9c`, port 57524 | 46 |
| [Test-Remote.py](../J/Test-Remote.py) med `--linuxserver-4103` | Emby 4.10.3.0, Linux x64, `emby-j-home-0e2147111e0f`, port 57525 | 43 |
| [Uploads](Uploads/Program.cs) | Windows x64, .NET 8, samtidige HTTP-kall og Atom | 15 |
| [WatchState](../../WatchState/Program.cs) | Windows x64, .NET 8, sett-status | 25 |
| [Closure](Closure/Program.cs) uten nett og eksterne medieverktøy | Windows x64, .NET 8, jobber, lagring og prosesser | 75 |

**Ufullstendige lister.** Emby får avbrutt mappeinnlesingen før serveren
sammenligner innhold og sletter manglende elementer. En eldre diskside
kan ikke fullføre en ellers ny liste. Ved feil tømmes berørte listesider
slik at neste forsøk starter på nytt. To Emby-kontoer hadde sett henholdsvis
begge videoene og bare den første. Etter tidsavbrudd, HTTP 503 på side to og
oppbrukt dagskvote beholdt begge ID-er og individuell historikk. Ved komplett
oppdatering kom en ny video inn, den slettede forsvant og gjenværende video
beholdt begge brukernes historikk. Begge mapper ble usett. Etter avspilling
av den nye videoen var bare den første brukerens mappe sett.

**RSS.** Første gyldige Atom-svar danner utgangspunktet. Inntil 64 kilder
leses per intervall i rotasjon, med inntil 128 video-ID-er per kilde i minnet.
En ny video avgrenser Emby-oppdateringen til riktig toppmappe. Emby ber også
om roten. En komplett rot fra samme oppsett gjenbrukes når den finnes.
Kanalnavn med @ blir tilgjengelige etter at ordinær skanning har funnet
kanal-ID-en. Spillelister med egen automatisk oppdatering beholder kontrollen
av innhold og rekkefølge og oppdaterer bare endret spilleliste.

Gjentatte varsler for delt kanal, lagret spilleliste og personlig kanal ga
ingen ekstra Data API-kall. Ved feil på andre side beholdt eieren sin
personlige liste. Neste varsel oppdaterte bare den berørte kanalen.
En annen bruker så fortsatt delt innhold, fikk ingen personlig mappe i
roten og ble avvist ved direkte oppslag. Ordinær skanning etter simulert
utløp av hurtigbufferen fanget opp en video uten RSS-varsel. Personlige
mapper bruker den eksisterende visningen i minnet. Testen av individuell
sett-status gjelder Emby-indekserte videoer.

**API-kall.** Samme nøkkel samordner venting og nye forsøk på tvers av
delte og personlige kanaler. Seks samtidige kall under vedvarende 429 eller
503 utløste til sammen tre forsøk per prøve. Både sekunder og HTTP-dato
i `Retry-After` ble respektert. Fire samtidige kall ved tom dagskvote
utløste én forespørsel. Sperren varer til neste midnatt i stillehavstid
og følger eksisterende skille mellom søk og øvrige kall. En annen nøkkel
virket samtidig. En avvist personlig nøkkel ga ingen bruk av servernøkkelen.
Ventetider, kvotesperrer og RSS-historikk er prosesslokale.

### Testgrense og opprydding

Før Release-byggingen ble faktiske mål og mellommapper kontrollert med
`dotnet msbuild -getProperty` i `G:/git/.codex-worktrees/emby-G-7bc2b97`.
Hvert prosjekt brukte egne `obj/` og `bin/Release/net6.0/` eller
`bin/Release/net8.0/`. Dette omfattet pluginen, hendelsesadapteren,
testtilleggene for D og G og alle tre komponentprosjektene.

De isolerte serverne kjørte produksjons-DLL-en med Emby-database,
kanalbehandler, brukerhistorikk, jobbkø og tilgangskontroller.
[Testtillegget](Fixture/Uploads.cs) leverte syntetiske YouTube-svar,
utløste skanning og RSS-lesing, simulerte utløpt diskbuffer og forkortet
ventingen etter en skanning. HTTP-prøvene brukte blant annet
`Users/{id}/Items`, `PlayedItems`, `MyProfile` og `MyJob`.
Ingen ekte Google-konto eller direktetrafikk til Google inngikk i
feilprøvene. Gjenopprettingen etter kvotefeil brukte en ny syntetisk
nøkkel. Vi kontrollerte beregnet nullstillingstid uten å vente til midnatt.

SHA-256 var lik i bygg, komponentprøver og installerte kopier før og etter
serverprøvene. Begge containere, datavolumer og midlertidige servermapper
ble fjernet. Komponentprøvens underprosesser var avsluttet. Ingen endring
ble installert på Lilflix.

## Personlige kanaler med direkte avspilling, 29. desember 2026

Kode `9a8d05f`. Testet DLL med SHA-256
`2B2534A700A19377EC556B482E4E96E876EBD466DBB2F838596E8DC4E968C9A0`.
Bygg og tester brukte `emby-personal-remote-212882b` med egne mapper for
`bin` og `obj`. På Windows besto 232 profil- og lagringskontroller, 19
valideringskontroller og 60 nettleserkontroller av innstillingene i Edge.
Kontrollene av nedlastingsgrenser i brukergrensesnittet utgikk med feltene.
LinuxServer Emby 4.10.3.0 kjørte følgende prøver.

| Prøve | Container | Port | Bestått |
| --- | --- | --- | --- |
| [Personlig visning og avspilling](../J/Test-Remote.py) med `--linuxserver-4103 --web` | `emby-j-home-d65ffc3f9b0e` | 64031 | 44/44 |
| [Kanalmapper](../J/Test-ChannelFolders.py) | `emby-j-home-be12744b9b90` | 64192 | 41/41 |
| [Pluginrader](../J/Test-SectionProvider.py) | `emby-j-home-9a3ee4dd4586` | 64286 | 34/34 |

Testadapteren startet produksjonsjobben med simulerte Google-svar og
miniatyrbilder. En bruker uten personlig nøkkel fikk 50 videoer fra to
sider etter filtrering av privat og ikke-innbyggbart innhold. En annen
konto brukte egen nøkkel og byttet tilbake til servernøkkelen. Prøven
sjekket avvisning av fremmed konto, anonym forespørsel, manipulert
bruker-ID og slettet oppføring. Emby Web i Edge åpnet kanalen, viste
miniatyrbilde og detaljer og ba om YouTubes iframe-API ved avspilling.
Testen sperret eksterne nettverkskall før videostrømmen. Containerne,
volumene og serverdataene ble fjernet. DLL-hashen var uendret.

På Lilflix ble identisk DLL bekreftet etter én omstart. Konfigurasjonen
var byteidentisk. Ingen ny backup ble tatt. Alle oppstartskontrollene
var aktive. Med ekte Google-data, én lagret kanal og serverens nøkkel
ble jobben `Ready` med 50 av 50 videoer. De tre øverste titlene i
referansebildet var med. Alle 50 hadde YouTube-lenker og bildehenvisninger.
Kanalbilde, et videobilde, detaljoppslag og avspillingsinformasjon ga HTTP
200. Den kontrollerte avspillingskilden var ekstern med direkte avspilling
aktivert og transkoding deaktivert. Det fantes ingen personlige mediefiler
i Emby-indeksen. Videostrøm, TV-klient og sett-status ble ikke testet.
Den personlige listen finnes i kanalvisningen. Den legges ikke i Emby-søk,
Sync eller den delte kanalkatalogen.

To målinger av eierens YouTube-visning tok 723 og 778 ms. Videolisten
tok 280 og 179 ms. En annen konto fikk 404 ved direkte oppslag av videoen
og avspillingsinformasjonen. Dens ordinære YouTube-rot svarte ikke innen
68 sekunder. En tredje konto fikk en tom liste med HTTP 200 etter 870 ms.
Tidligere logger viste også et tregt kall til samme rot. Se åpent punkt A
i [TODO](../../../TODO.md). Alle 12 startsidekall for to vanlige kontoer
ga HTTP 200 ved fullført måling, og Requested viste to elementer.

## Valgfri personlig nøkkel, 29. desember 2026

Kode `8172610`. DLL med SHA-256
`3CACB1986EDC8871E5751362E28C8AC25D3AF1A8FB133162B9BA0653E5EEBB51`.
Jobben bruker den lagrede personlige nøkkelen når den finnes. Ellers
leser katalogen servernøkkelen fra konfigurasjonen ved forespørselen.
En avvist personlig nøkkel gir feil uten å bruke av serverens kvote.
Klienten får bare vite om hver nøkkel finnes. Ingen servernøkkel
kopieres til brukerprofilen eller jobbstatusen.

Bygg og tester kjørte i `emby-personal-key-050f644` med separate
`bin`- og `obj`-mapper for hvert prosjekt. Windows-kontrollene bestod
232 av 232 profil- og lagringstester, samt 79 av 79 nettleserkontroller
i Edge med syntetiske svar. LinuxServer Emby 4.10.3.0 kjørte følgende
prøver med uendret DLL-hash før og etter hver prøve.

| Prøve | Container | Port | Bestått |
| --- | --- | --- | --- |
| [Nøkkelvalg og oppstart](../J/Test-ServerKey.py) | `emby-j-home-9495f4bcda9d` | 62338 | 29/29 |
| [Ferdige pluginrader](../J/Test-SectionProvider.py) | `emby-j-home-97d9fa966abb` | 62475 | 34/34 |
| [Kanalmapper](../J/Test-ChannelFolders.py) | `emby-j-home-c9c50d52a8c0` | 62474 | 41/41 |

Den isolerte nøkkelprøven brukte simulert Google-transport og lokalt
genererte medier. En lagret kanal ventet uten nøkler, og ble publisert
ved omstart med servernøkkel. En annen bruker fikk egen nøkkel, slettet
den og fikk deretter servernøkkelen. Begge forespørslene per kanal og
tilgang for eier og fremmed bruker ble kontrollert. Containere, volumer
og serverdata ble bekreftet fjernet.

På Lilflix gikk en eksisterende profil uten personlig nøkkel fra
`WaitingForSettings` til `Buffering` med to videoer fra ekte Google.
Valgt format overskred grensen i videobufferen. Jobben endte med
`VideoTooLarge` uten å publisere et bibliotek. Grensene var 256 MiB per
video og 512 MiB totalt. To forespørsler til Requested og alle tolv
standardkall for to kontoer ga HTTP 200. Installasjonen beholdt
konfigurasjonen og eksisterende backup.

## Tidligere undersøkelse

**Funnene er fulgt opp i [sluttrapporten](Closure/REPORT.md).**

Undersøkt 2026-10-14 med HEAD `e49dc06ec5edf4de3c966a4d49d9cb51419ecfe7`,
plugin `2.0.10-alpha.1`. **44 observasjoner er reprodusert; G sitt samlede
ferdigkrav er fortsatt åpent.** Syv observasjoner har `RequirementMet=false`;
det er ikke syv separate feil eller HTTP-lekkasjer.

## Miljø og faktisk testinngang

[Den opprinnelige testen](https://github.com/lilfire/Emby-Youtube-Plugin/blob/184ddab/verification/FollowUp/G/Program.cs) kaller produksjonsimplementasjonene Catalog,
VideoBuffer, StorageBudget, InitialRefresh og Jobs direkte via eksisterende
InternalsVisibleTo. Store brukes til virkelige profiler, kryptering,
generasjonsendringer og readback. JobRuntime, Service, Lifecycle, Publisher,
QuotaTracker og konfigurasjon er i tillegg lest som integrasjonskode.

Windows `10.0.19045`, .NET `8.0.22`; produksjonsprosjektet bygger for net6.0,
testassembly for net8.0. SDK-pakkene er `MediaBrowser.Common` og
`MediaBrowser.Server.Core` `4.9.1.90`. **Ingen Emby-server ble startet**; det er
derfor ingen ny målt serverversjon. Tidligere alfaens `4.10.1.0` er historisk
serverbevis, ikke miljøet for disse komponentprøvene.

[WINDOWS-EVIDENCE.json](WINDOWS-EVIDENCE.json) inneholder faktiske DLL-hasher,
kildehasher, observasjoner og sluttopprydding. DLL-hashen gjelder dette bygget
av arbeidskopien, ikke en ren HEAD eller installert Lilflix-DLL. Andre kapitler
har samtidige endringer i blant annet konfigurasjon/service/testfiler; G har
ikke endret dem. De seks undersøkte G-modulenes kildehasher er registrert.

Google-transport er en **syntetisk HttpMessageHandler**, ikke ekte Google.
Nedlastertransport er samme testprogram som ekstern executable med en ekte
syntetisk underprosess. Filene har MP4-navn og syntetiske bytes, og beviser
ikke avspilling. Jobs sin execute-delegate er en eksplisitt testadapter;
JobRuntime og native publisering kjøres ikke gjennom serveren. Duplicate-
og paginationprøvene stopper før native publisher, med null-adapter som aldri
skal nås i det dokumenterte feilforløpet. Ingen nye produksjonsrettelser,
installasjon, serverendringer, HA-kall eller bruk av andre aktive fixturer.

Den [historiske kjøringen](https://github.com/lilfire/Emby-Youtube-Plugin/blob/184ddab/verification/FollowUp/G/Run-G.ps1) gjelder den gamle implementasjonen. Dagens `Run-G.ps1` kjører [regresjonstestene](Closure/Program.cs). Den gamle kjøringen feiler
dersom en forventet observasjon ikke reproduseres eller opprydding ikke består.
`RequirementMet=false` er tilsiktet evidens om et hull, ikke bestått ferdigkrav.

## G1 – kvote per prosjekt, nøkkel og bruker

Googles [Data API-oversikt](https://developers.google.com/youtube/v3/getting-started)
beskriver kvote på **prosjektnivå**. Nøkler fra samme prosjekt gir dermed ikke
uavhengige dagsbudsjetter for pluginbrukere. Kvote og andre begrensninger
kontrolleres hos Google; personlig profil/eier er pluginens modell.
[playlistItems.list](https://developers.google.com/youtube/v3/docs/playlistItems/list)
koster én enhet og har opptil 50 elementer per side. Kildene ble kontrollert
2026-10-14; faktisk tildeling må leses i prosjektets Cloud Console.

Catalog bruker utelukkende nøkkelen i Prepared og kaller ikke QuotaTracker.
QuotaTracker registreres i den eldre YouTubeApi-transporten og har global
statisk tilstand uten eier-/prosjekt-ID. Administratorens globale kvotestatus
er derfor **ikke personlig kvoteregnskap**, og teller ikke disse katalogkallene.
Ingen fallback til global nøkkel, delt katalogcache eller in-flight sammenslåing
finnes i Catalog. A/B med samme syntetiske nøkkel ga fire separate forespørsler
og egne samlings-/generasjonsreferanser. En kopiert A-snapshot med B som eier
ble avvist før transport. Ekte delt Google-prosjekt og rate-limit er ikke prøvd.

Forslag til F/I: skill global diagnostikk fra personlig status og dokumenter
delt prosjektkvote. Eventuelt personlig bruksestimat må merkes som lokalt
estimat; API-nøkkelen alene beviser ikke hvilket prosjekt eller restbudsjett
Google har. Ikke lagre rå nøkler som kvotebøtte-ID.

## G2 – providerfeil, timeout og status

Syntetiske quotaExceeded/rateLimitExceeded gir YouTubeQuotaExceeded;
keyInvalid/API_KEY_INVALID gir YouTubeKeyRejected; ukjent reason gir
YouTubeRequestFailed. HTML, nettverksfeil, timeout, tom kanalliste og >4 MiB
respons avvises. Providerdetaljer og syntetiske hemmeligheter er utelatt fra
prøvd exception/status. Jobs lagrer forskjellige feilkoder for A og B og
readback gir riktig eier; statusfilene inneholder ikke nøkkel eller kanal-ID.
Dette er komponentbevis, ikke nettleser-/HTTP-statuskontroll (F/I).

**Påvist timeout-gap:** Catalog bruker ResponseHeadersRead. Et svar med mottatte
headere og body som aldri avsluttes lever videre etter HttpClient.Timeout
(100 ms i adapterprøven, observert fortsatt ventende etter 350 ms). Eksplisitt
kansellering avslutter lesingen. Standardklientens 30 sekunder gir derfor ikke
en samlet body-deadline. JobRuntime har heller ingen samlet katalogfrist og
holder global lagringslease under lesingen. En slik body kan blokkere alle
eiere til profilkansellering/serverstopp. Forslag: linked deadline som omfatter
headere og alle body-lesinger, samt avgrenset retry/backoff for aktuelle feil.

Nedlasterens exit != 0 og oversize avvises med generiske, saniterte feil og
staging fjernes. Det skilles ikke mellom slettet/privat video, login-krav,
formatfeil og providerfeil: de ender normalt som RefreshFailed i Jobs.
Disse faktiske yt-dlp-feiltypene og visningen i klienten gjenstår.

**Påvist valideringsgap:** buffer godtar 1024 nullbytes med `.mp4`-navn ved exit
0. Det finnes hash-/størrelseskontroll, men ingen container-/sporvalidering.
Formatvalget ønsker AVC MP4 + M4A, med `best[ext=mp4]` som fallback; dette alene
beviser ikke støttede spor. Se [yt-dlp-dokumentasjonen](https://github.com/yt-dlp/yt-dlp/blob/master/README.md).
Forslag: begrenset media-probe før publisering med eksplisitt spor-/kodekstøtte.

## G3 – kansellering og prosesslivssyklus

Mens syntetisk parent fortsatt kjører, dreper produksjonens Kill(true) parent
og child ved cancellation eller nøkkelbytte; staging fjernes, og PID-readback
bekrefter avsluttede prosesser. Positive A/B-bufferkontroller består; B nektes
A sin Page, A-release lar B sin fil ligge, og B kan fortsatt hente katalog
etter A sitt nøkkelbytte. SHA-256 stemmer med faktisk produsert fil.

**Påvist heng:** syntetisk downloader avslutter mens child beholder arvede
stdout/stderr-handles. Produksjonen venter da i `Task.WhenAll(drainOut,
drainError)` uten kansellering. Etter cancellation var parent borte, child
levende og DownloadAsync fortsatt ventende etter 500 ms. Fixturen måtte drepe
child eksplisitt for å avslutte. 15-minutters timeout kontrolleres i exit-loop,
ikke i denne dreneringsventingen. Forslag: avgrenset drenering, sikker håndtering
av process tree også etter parent-exit, og OS-livssyklusinnramming for crash.

Det er **ikke** nytt bevis for faktiske yt-dlp/Node/FFmpeg, den faktiske
15-minutters timeouten, Linux eller serverprosess-KILL. Dispose kansellerer,
men venter ikke selv på drain; ingen varig prosessledger binder verktøy til
omstart. Samordne faktisk restart-/kill-test med E/J i eget miljø.

## G4 – fysisk lagring og budsjett

DownloadAllowance teller `media` + `buffer`, avviser utilstrekkelig logisk
budsjett og deler ledig kvote på to for staging/native dobbeltkopi. Baseline
8192 bytes ga allowance 4096; ekstern vekst på 4096 **inne i media** ga 2048;
8192 brukt ga StorageBudgetExceeded. Ventende lease kan kanselleres.

**Begrensning reprodusert:** filvekst utenfor media/buffer teller ikke; forsvunnet
media-katalog tolkes som null brukt. Ingen fysisk free-space-reservasjon eller
volumidentitetskontroll finnes. Dette er ikke et utført ENOSPC-/volume-detach-
eksperiment; pluginbudsjett er en logisk grense og kan ikke garantere at andre
prosesser lar volumplassen være tilgjengelig. Allowance leses én gang før hele
refresh; senere ekstern vekst kan gjøre dette øyeblikksbildet foreldet.

Windows-fil med FileShare.None fikk release til å feile med IOException;
B-filen ble beholdt, og retry etter unlock fjernet A. InitialRefresh sin
finally har én foreach uten per-fil feilisolasjon: første release-feil kan
stanse opprydding av resten og overskygge opprinnelig feil (kodefunn, ikke
multifil-integrasjonsprøve). Forslag: varig cleanup-retry/journal sammen med E,
per-fil opprydding og sanitert StorageUnavailable. Ikke slett ukjente filer
eller annet Emby-innhold for å kompensere for plassmangel.

Fullt/forsvinnende faktisk volum, diskfeil under native kopi/flush, runtime-
opprydding og ekstern vekst mellom allowance/publisering gjenstår med E/J.

## G5/G6 – rettferdighet, samtidighet og cache

32 ventende leases fullførte i en avgrenset prøve. Dette beviser ikke FIFO,
produksjonsrettferdighet eller lasttoleranse. JobRuntime holder én global lease
gjennom cleanup, Google, samtlige downloads, publisering og policyendring.
Én eier kan derfor holde andre i Queued svært lenge; body-/pipe-hengene over
kan gjøre ventingen ubundet. SemaphoreSlim-kontrakten gir ingen egen maksimal
ventetid. Forslag: endelige jobbfaser/deadlines og eksplisitt eierkø før større
laststøtte; budsjettert reservasjon krever en samlet modell med E.

Jobs-prøven reproduserer at A sin nye jobb venter på forgjengeren, B sin
test-executor kan gå videre, og gammel fremdrift ikke overskriver ny
ProfileRevision/status. B sin uavhengige executor er ikke bevis for at B går
forbi A i faktisk JobRuntime: den globale budget-lease er utenfor denne adapteren.

Catalog har ingen cache å invalidere. InitialRefresh samler video-ID-er per
jobb; Snapshot/keyrevision revalideres før transport og etter respons.
Forsinket A-svar avvises etter nøkkelbytte, med fungerende B-positivkontroll.
Reell native cache/ReadActive og samtidige Google-prosjekter er ikke prøvd her.

Kildeinspeksjon viser permanente dictionary-oppføringer per eier i Jobs/
InitialRefresh, og ventekjeder ved gjentatt Notify. Status er én aktuell slot
per eier, ikke en hard grense på antall tidligere ventende tasks. Målt CPU- og
minnelast ved mange eiere/100 kanaler/10 000 videoer er fortsatt uverifisert.

## G7/G8 – oppdateringsmodell og utvalg

Service kaller SaveForRefresh og Notify ved manuell lagring. Recover starter
jobber når status ikke er gyldig Ready; ReadActive gjenbruker aktiv samling for
samme generasjon. PollTimer i PluginEntryPoint gjelder eldre Watch Later-
funksjon, ikke periodisk personlig katalogoppdatering. Periodisk personlig
oppdatering er et **produktvalg**. Ingen slik scheduler er innført.

Utvalgsmodellen er et nylig upload-vindu per konfigurert kanal: opptil 100
kanaler, maxVideos 1–10 000 (default 50), og minst én plass per kanal kreves.
Per-channel grense er floor(maxVideos / channels); restplasser omfordeles ikke.
API-sider har maxResults=50, og channels.list gjentas for hver side. En stor
kanal fyller dermed ikke normalt hele historikken. Én utilgjengelig valgt
video stopper hele jobben; ingen prøvd skip-/erstatningspolicy.

**Påvist duplikatfeil:** Catalog godtar to oppføringer med samme video-ID på én
side. Selection dedupliserer ID, men metadata hentes senere med `Single` fra
hele siden, som kaster «more than one». Prøven brukte maxVideos=1, lastet én
syntetisk fil og reproduserte feilen før native publisher. Staging ble ryddet.
Forslag: bind én entydig Video til valgt ID ved innlesing og definer policy ved
motstridende metadata. Deduplisering mellom kanaler kan dessuten gi færre
videoer enn kvoten uten refill.

**Påvist manglende request-grense:** 150 tomme sider med forskjellige tokens
ble hentet ved maxVideos=1 før eksplisitt cancellation. Repeated-token-
kontrollen beskytter ikke mot nye tokens/duplikatfylte sider uten framdrift.
Forslag: maksimalt antall sider/forespørsler og fremdriftsgrense per kanal,
valider returned nextPageToken og total deadline. Token-settet kan ellers
fortsette å vokse. Nye videoer blir valgt ved ny manuell generasjon, ikke ved
automatisk løpende oppdagelse. Større samlinger støttes ikke av denne evidensen.

## Opprydding, readback og leveranser

Alle 44 forventede observasjoner ble lest tilbake fra evidensfilen. Eget
tilfeldig fixture-root under OS temp er fysisk fjernet; alle sporede parent/
child-prosesser er bekreftet avsluttet. Ingen container, konto, bibliotek eller
server ble opprettet. Underprosess i hengprøven ble eksplisitt drept før
sluttkontroll. Testmiljøvariabler ryddes. Build-output ligger i ignorerte bin/obj;
ingen rå logger, tokens, API-nøkler eller mediafiler er lagt til leveransen.

Nye leveranser er G.csproj, Program.cs, Run-G.ps1, denne rapporten og sanitert
WINDOWS-EVIDENCE.json. TODO G er oppdatert med åpne tiltak og begrensninger;
ferdige komponentundersøkelser er flyttet hit. E/F/J-avhengighetene og faktisk
Google/native/OS-prosess-/volumbevis gjenstår. G er ikke en ny støtteerklæring.
