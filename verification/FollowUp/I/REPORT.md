# I — YouTube-innstillinger og kanalsøk, 29. desember 2026

## Oppgradering og personlig kvote 29. desember

I isolert Emby Web på Edge ga skjemaet fra `37b8815` sammen med
JavaScript fra `282e443` en TypeError før henting av profilen.
Kanaltelleren manglet og søkefeltet forble deaktivert. Begge versjonene
brukte `remote1`. De nye menyene og skriptene bruker `settings2`.
Både gammel og ny sidelenke hentet riktig skript, viste én kanal og
aktiverte søk i en profil med én lagret kanal. Forsøket viser en mulig
årsak til det innrapporterte skjermbildet. Nettleserens faktiske
mellomlager på klienten er ikke undersøkt.

Brukere med lagret personlig nøkkel ser estimert dagsforbruk i Emby og
antall søk. Andre klienter og annen bruk av samme Google-prosjekt kan
påvirke den reelle kvoten. Målingen begynner med denne oppdateringen.
Søk og andre kall telles separat ved utsending. Profilen beholder
målingen ved kanalendringer og omstart. Bytte til en annen nøkkel,
fjerning av nøkkel og sletting av profilen nullstiller den. Døgnet
følger samme stillehavstid som administratorens teller.

Prøver i eget worktree med syntetiske kontoer og simulerte Google-svar
dekket blant annet følgende.

- 68 av 68 DOM-kontroller og 241 av 241 kontroller i
  `verification/PersonalYouTubeStore/PersonalYouTubeVerification.csproj`.
- Isolert Emby 4.10.1.0 og Edge på mobil og PC i lyst og mørkt tema.
  Personlig bruk overlevde omstart. Et navnesøk og ett kanalabonnement
  ga ett søk og tre øvrige kall. Et kvotestoppet søk uten utgående
  forespørsel endret ingen teller.
- En egen prøvenøkkel med oppbrukt kvote ble holdt adskilt fra testen
  for avvist nøkkel. Før delingen stoppet døgnsperren også det neste
  forsøket med samme nøkkel før forespørselen ble sendt.

I prøven med 100 kanaler og simulert feil ved videohenting svarte
Emby én gang med 404 på brukerens `Views`. Det var et separat kall fra
Emby Web. Prøven av de to kanaloppslagene, listen med 100 kanaler og
deaktivert «Legg til» besto. Testen lukker nå det forrige vinduet før
måling og venter på feilstaten for riktig profilrevisjon.

## Integrasjon på main 29. desember

Etter at G kom inn på `ac6a1ce`, ble I integrert og prøvd på nytt på
`bcdab501d182ce020f7aaa075c30f92e095a2345`. Kanalsøket bruker nå
`YouTubeRequestPolicy` for kø, ventetid og kvoter. Kall med servernøkkel
telles når de sendes. Testen bekreftet at et nytt søk fra en annen bruker
med samme nøkkel etter oppbrukt søkekvote verken økte telleren eller sendte
et nytt søk eller kontrolloppslag. Et direkte kanaloppslag fungerte fortsatt.
Hver kombinasjon av tema og skjermstørrelse fikk en egen syntetisk servernøkkel
fordi kvotestoppen nå består resten av dagen.

I samme worktree og byggmapper som nedenfor besto Release-bygget uten
advarsler eller feil. Alle 60 DOM-kontroller på port 58078 og hele
Emby-prøven nedenfor besto på nytt. Emby 4.10.1.0 kjørte i
`emby-i-settings-1f558abf` på loopback-port 58070 før og 58179 etter
omstart. Google-svar var simulert i `emby-i-settings-1f558abf-api`, og
utgående RSS-kall var sperret i testcontaineren. Bygget og installert DLL
hadde SHA256 `F4ADC50066FC992B7446E7502A20C436346C940CDC58B5813F7170889F1D4B77`
før start, ved omstart og etter testen. Begge containere, nettverk,
testvolumer, sertifikater og innloggingsfil er fjernet.

## Opprinnelig I-prøve før integrasjonen med G

De to nye punktene i I gjelder administratorsiden og den personlige kanallisten.
Oppgaveteksten og skissene lå i den andre arbeidskopiens lokale TODO og
`docs/design-youtube-settings.md` og `docs/design-personal-youtube-settings.md`.
De ble lest der. Koordinatoren eier TODO og integrasjonen på main.

I utgangspunktet viste administratorens skjema to separate innholdslister og
sendte hele konfigurasjonen med nøkkelfeltet ved automatisk lagring. Brukerens
skjema krevde at man visste kanal-ID-en. Dette er funksjonelle endringer i
grensesnittet. Profilformatet og utgivelsesstatusen er uendret.

- `Configuration/YouTubeConfiguration.html` og `.js` viser én liste, nøkkelstatus
  og to kvotetellere. Vanlige endringer lagres som delvise oppdateringer.
  Bare **Save key** sender en ny servernøkkel. Listeendringer sender begge
  feltene samlet. Andre innstillinger berører ingen av dem. En eldre ID i
  begge feltene vises én gang med automatisk oppdatering.
- `YouTubeConfigSaveService.cs` henter kjente navn fra indekserte mapper
  direkte under serverens YouTube-kanal for administratoren. Uten et kjent
  navn vises den lagrede verdien. Dette bruker ingen Google-kvote.
- `Configuration/YouTubePersonalSettings.html` og `.js` skiller søketreff fra
  valgte kanaler. **Fjern** kan angres fram til lagring. **Slett samlingen**
  krever bekreftelse. Revisjonskonflikt sperrer nye mutasjoner og lar brukeren
  se utkastet frem til bekreftet ny innlasting.
- `Configuration/YouTubeChannelSearchService.cs` gir en autentisert
  `POST /YouTubePlugin/MyProfile/ChannelSearch` med `ExpectedRevision` og
  enten `Query` med valgfri `PageToken` eller `ResolveSaved: true`. Serveren
  utleder eieren fra aktiv økt, kontrollerer kanaltilgang og sjekker eier og
  revisjon igjen før svaret. Én forespørsel per eier kan være aktiv. Oppslag
  bruker katalogens transport med tidsgrense, eksisterende personlige nøkkel
  eller servernøkkel, og bare faste feilkoder. Søketekst sendes i POST-kroppen
  til pluginen. Navnesøk bruker `search.list` med kanalfilter og fem treff.
  Identifikatorer og brukernavn går til `channels.list`. En eksplisitt
  kvotefeil på navnesøk gir ett oppslag av det offentlige YouTube-brukernavnet
  med samme nøkkel for å avklare om direkte oppslag kan anbefales.
- **Diagnostics** viser kontrollene fra J, inkludert `DispatchVerified`.
  Innstillingsnavnene `PersonalYouTubeAlphaEnabled` og `AlphaEnabled`
  er beholdt internt. Lagret valg og kjørende tjeneste vises separat.

## Isolasjon og testgrunnlag

| Felt | Verdi |
| --- | --- |
| Worktree | `G:/git/.codex-worktrees/emby-I-282e443` på `i-closure-20261229` |
| Kilde | Startet fra `282e443`, oppdatert mot J på `7bc2b97`. Kildecommit for sluttprøven er `3b0952a37c5554bb06b9c60fbb73dc8fef2bf7e2`. |
| Bygg | Windows, .NET SDK 8.0.416, Release net6.0, 0 advarsler og 0 feil |
| Byggmapper | Worktreets `bin/Release/net6.0` og `obj`, samt egne `bin/Release/net6.0` og `obj` under `RuntimeAdapters/PersonalYouTubeEventAdapter`. Kontrollerte MSBuild-stiene før bygg. |
| SHA256 | `770E8D955317774B20E2D01863D17CF4459E32994312DB779637CB888FCA8BB6` |
| Server | Emby 4.10.1.0, Linux x64, `emby/embyserver:4.10.1.0`, egen container og nettverk `emby-i-settings-83657fac`. Kun loopback, port 57126 før og 57241 etter omstart. |
| Testdata | `/config` med egen pluginmappe, data og logger, separat `/history` i containeren. Lokale testfiler under `verification/FollowUp/I/bin/settings`. |
| Nettleser | Microsoft Edge 159.0.4402.78 headless på Windows, Emby-web med ekte innlogging, skjemaer, kontroller og HTTP. PC 1366 × 768 og mobilvisning med berøring 390 × 844. Testen valgte Embys installerte lyse og mørke stilark eksplisitt. |
| Simulering | `settings-google.cjs` svarte via HTTPS på testnettverket i `emby-i-settings-83657fac-api`. Syntetiske kanaler, bilder, nøkler og videometadata. Testsertifikatet fantes bare i dette miljøet. Ingen ekte Google-konto, avspilling eller fysisk telefon ble testet. |

## Slik gjentas prøven

Kjør fra en separat arbeidskopi på kildeversjonen med testfilene tilgjengelige.
Prøven krever lokalt Emby-image, Node 22 Alpine, Docker, OpenSSL, Python med
Playwright og Edge. Bruk en ny fixture hver gang. Ta ned bare egen fixture
også om en kontroll feiler.

```powershell
dotnet build Emby.YouTubePlugin.csproj -c Release -p:NuGetAudit=false
node verification/FollowUp/I/Run-Browser.mjs
python verification/FollowUp/I/settings_server.py create
try {
    python verification/FollowUp/I/settings_web.py first restart admin prepare personal extra
} finally {
    python verification/FollowUp/I/settings_server.py verify
    python verification/FollowUp/I/settings_server.py remove
}
```

## Resultater

Den separate DOM-prøven `Run-Browser.mjs` kjørte **60 av 60 kontroller** i
Edge på lokal port 57151. Den brukte ekte HTML og kontrollere og simulerte
BaseView og svarrekkefølge. Det dekker blant annet 401/403, sene svar, bytte
av server, parallelle faner, feilkoder og sletting. Den historiske
`--baseline`-prøven gjenskapte de tre opprinnelige feilene på `e49dc06`.
Den er adskilt fra prøven av dagens skjema.

| Prøve mot Emby | Resultat |
| --- | --- |
| Oppsett, 4 kombinasjoner | Nøkkelfelt og guide synlige på tom server. Uferdig nøkkel ble ikke automatisk lagret. Kontrollert HTTP 503 viste feil. Nytt forsøk lagret nøkkelen. Avbrutt bytte beholdt den. |
| Administrator, 4 kombinasjoner | **Add** synlig med tre oppføringer. Tastatur, blandede formater, ugyldige lenker, private lister, redigering og begge flytteretninger for automatisk sjekk prøvd. Gammel dobbeltregistrering forble uendret frem til eksplisitt valg. |
| Visning og lagring | Alle fire kombinasjoner av Trending og Categories, skjult region/kategori, rask tallendring, ugyldig grense, avvist lagring og nytt forsøk prøvd med HTTP-avlesning og ny innlasting. |
| Tjenestestatus | Bryteren ga omstartsmelding også i lukket seksjon. Simulert statusfeil viste **Status unavailable**. Reell containeromstart aktiverte jobben. Etter ny kontroll viste raden **On** og diagnostikken verifiserte tilgangskontrollene. Ingen synlig alfamerking. |
| Personlig side | En tom profil fikk fem treff på navn. To kanaler med likt navn og ulike ID-er ble valgt, lagret og åpnet i Emby med hver sin testvideo. Den andre kontoen manglet disse mappene. Gjentatt valg via brukernavn, lenke og ID ga ingen dublett. Søket overlevde feil, og fjern/angre og konflikt med annen økt beholdt utkastet. |
| Forsinkede svar | Eldre søk fikk ikke erstatte det nyeste. Ved bytte under søk endret testen aktiv identitet i API-klienten før svaret kom. Privat visning ble tømt. Separat innlogging som bruker B viste bare B sine kanaler. Selve byttet midt i forespørselen var simulert. |
| Tilgang og kvote | Serveren avviste anonyme kall, brukere uten kanaltilgang og ekstra eierfelt. Manipulert UserId i URL-en endret ikke eier. Samtidige oppslag for samme eier ga Busy, mens annen eier kunne søke. Ett søk med servernøkkel økte søketelleren med én. Avvist personlig nøkkel ga bare ett personlig kall. Oppbrukt søkekvote med og uten tilgjengelig direkteoppslag og et tidsavbrudd på 15 sekunder ble prøvd. |
| Profiler | Ingen profil- eller jobbendring ved søk. Manglende og avvist nøkkel, beholdt nøkkel ved fjerning av siste kanal og bekreftet sletting ble prøvd. 100 lagrede ID-er uten katalog ble slått opp i to grupper. En utilgjengelig kanal beholdt plass og ID ved lagring av andre kanaler. **Legg til** ble sperret ved grensen. |

Oppsett, administratorside og personlig brukerflyt besto i alle fire
kombinasjoner av skjermstørrelse og tema. De ekstra API-, nøkkel- og
grenseprøvene kjørte én gang. Søkeordmarkøren og de personlige
testnøklene var fraværende i de kontrollerte Emby- og pluginloggene.
Dette dekker ikke eventuell logging i en ekstern proxy.

## Oppfølging og opprydding

Første mobilprøve viste at bunnavigasjonen kunne dekke lagreknappen.
Avstanden til navigasjonen ble økt. Avkryssingsboksene på administratorsiden
fikk rekkefølgen Embys stilark krever. Testen kontrollerer at knappen kan
trykkes på og at valgt tilstand faktisk tegnes. Ved ny kjøring venter testen
på at oppryddingsjobben er ferdig før den sammenligner jobbstatus før og etter søk.

Bygget og installert DLL hadde samme SHA256 før start, ved omstart og etter
sluttprøven. Containerne, testvolumene, nettverket, innloggingsfilen,
sertifikatene og den installerte testkopien er fjernet. Docker og filsystem
ble lest tilbake. Bygg og skjermbilder ligger lokalt i ignorerte mapper.
Ingen endringer på Lilflix, ingen publisering og ingen blanding av byggmapper.

Ved en senere endring av tilgangskrav bør F og I samle
øktkontrollene fra MyProfile og ChannelSearch i én felles funksjon.
Historiske prøver som skriver direkte i `#ytPersonalChannels` gjelder det
gamle skjemaet. Bruk `settings_web.py` for nåværende brukerflyt.

---

## Historikk fra oktober 2026

Utført 2026-10-14. Kapittelet er undersøkt, med rettelser og isolerte regresjonsprøver. Det er **ikke ferdig godkjent**: native serveravlesning etter lagring/omstart og fysisk Android TV-gjengivelse gjenstår.

## Miljø og faktisk testinngang

- Utgangspunkt: commit `e49dc06ec5edf4de3c966a4d49d9cb51419ecfe7`, `2.0.10-alpha.1`. Endringene ligger i arbeidskopien, uten ny commit eller installasjon på Lilflix. Eksisterende endringer i andre kapitlers fixture-filer ble ikke endret av dette arbeidet.
- Windows, .NET SDK 8.0.416, produksjonsmål net6.0. Bygg: Release, null advarsler/feil. DLL SHA256: `ECCB1B92D991886551DD462B8E99FE1ED31F23C82861910BE234E792BD8E55B0`.
- Microsoft Edge 155.0.4283.45, headless, lokal HTTP-inngang på loopback port 18217. Produksjonens HTML, JavaScript-kontrollere og nettleserens ekte DOM brukes. Emby-komponenter/BaseView og API-transport er testadaptere; promises gir kontrollerte svar, feil og svarrekkefølger.
- Ingen Emby-server ble startet eller endret i denne prøven. Emby 4.10.1.0 er versjonen i de historiske startkildene, **ikke en ny integrasjonsprøve her**. Ingen Google, downloader, fysisk klient eller HA-tilkobling ble brukt.
- C#-prøven kompilerer den samme nye valideringsklassen som produksjonsbygget. Metadataobservasjonene reproduserer det inspeksjonsbekreftede publisher-uttrykket, ikke hele native publiseringskjeden.

## Funn, reproduksjon og rettelser

| Område | Status og bevis | Endring / begrensning |
|---|---|---|
| Sene jobbstatussvar | Tre reproduserte feil på originalkontrolleren: svar etter kontobytte ble vist; eldre svar overskrev nyere; status ble beholdt ved pause. `BASELINE-EVIDENCE.json` inneholder tre vellykkede reproduksjoner. | Svar bindes til forespørselens konto, API-klient, visningssekvens og egen jobbsekvens. Profilen bindes også til klienten. Private felt tømmes ved ugyldig kontekst; gamle svar brukes ikke. |
| Feilkoder | Alle produksjonskodene fra Jobs, Service, Catalog, JobRuntime og StorageBudget er kartlagt. 11 feilvisninger, inkludert ukjent kode, prøves med syntetisk privat detaljfelt. | Egne meldinger for CleanupFailed, RefreshFailed og StatusUnavailable. Kun faste tekster og textContent; rå detaljer vises ikke. Kvotemeldingen antar ikke lenger personlig kvotescope. |
| Faner og mutasjoner | To separate DOM-visninger sender samme revisjon; kontrollert transport gir én vinner og én 409-konflikt. Dobbel lagring/sletting, slettingsbekreftelse/avbrudd, blank/eksplisitt slettet nøkkel og serveravlesning av returnert profil prøves. | Ny innlasting ignoreres mens mutasjon pågår. Konflikt sperrer lagring/sletting til ny innlasting. Dette prøver kontrollerens reaksjon; ekte servers samtidighet og diskpersistens er ikke prøvd her. |
| Navigasjon og sesjon | Positive eierkontroller, fremmed profilsvar, konto-/serverbytte, gamle svar, endret jobbrevisjon og 401/403 prøves. | Polling stoppes ved navigasjon, ugyldig identitet og 401/403. Felt og eksisterende jobbstatus tømmes. Ekte tidsutløpt Emby-token er fortsatt uprøvd her. |
| Administratorvalidering | 14 C#-kontroller: gyldige eksisterende filer, deaktivert/blankt oppsett, relativ/manglende sti, mappe, kontrolltegn, antall, størrelser, relasjoner og øvre grenser. Nettleseren prøver tomme/ugyldige tall og størrelsesrelasjoner. | `Configuration/PersonalYouTubeConfigurationValidation.cs` validerer effektivt DTO + eksisterende konfigurasjon under SaveLock, før noen felt muteres. Hele MiB, video ≤ samling ≤ totalbudsjett. Absolutte eksisterende filer kreves ved aktivering; utførbarhet/versjon er ikke attestert av File.Exists. |
| Administratorstatus | Kontrollert respons viser stoppet arbeider, manglende kontrollkroker og medieverktøy, uten rå detaljer. Svar etter pause ignoreres. | Ny sjekkeknapp leser den eksisterende administratorruten PersonalServerStatus. Viser lagret alfa-innstilling, arbeider, Creation/References/Lists og verktøyfiler; minner om omstart. Installed-feltene er ikke fullstendig bevis for alle runtime-/skriverkroker. |
| Brukerens grenser/nøkkel | Skjemaet forklarer metadata-nøkkel, lokal buffer, manuell oppdatering, administratorens utvalg/lagring og delt totalbudsjett. Retain/clear prøves med riktig returnert nøkkelstatus. | Brukeren får ikke sette administratorgrenser. Administratoren informeres om staging og faktisk lavere tilgjengelig budsjett. Eksakte effektive grenser per bruker returneres ennå ikke av MyProfile/MyJob. |

Minimal reproduksjon av svarfeil: start MyJob for A; bytt klientens aktive konto til B før promise fullføres; svar med B-eid Ready-status. Originalen sammenligner bare dagens konto med svarets eier og viser svaret i A-profilvisningen. Rettelsen avviser fordi forespørselens fangede identitet er endret. Separate positive A-kontroller viser fortsatt Ready og lagret profil. Fremmed profilsvar og serverbytte avvises uten gamle kanalverdier.

`YouTubeConfigSaveService` returnerer også en fast melding ved malformed JSON i stedet for parserens rå feiltekst. Rutenes eksisterende admin-autorisasjon er beholdt; HTTP-status for ny validering og persistens etter avslag må bekreftes i ekte Emby.

## Metadata: HTML-entiteter og forslag til G/E/H

Inspeksjon viser at Catalog tar `snippet.description` som streng. NativePublisher lagrer `WebUtility.HtmlEncode(metadata.Description)` som Overview. Det gir:

| Input | Nåværende Overview |
|---|---|
| `Rock & roll` | `Rock &amp; roll` |
| `Rock &amp; roll` | `Rock &amp;amp; roll` |
| `<script>alert('synthetic')</script>` | `&lt;script&gt;alert(&#39;synthetic&#39;)&lt;/script&gt;` |

Dette forklarer en **mulig** entitetsvisning i en klient som gjengir Overview som ren tekst, og dobbel koding av allerede kodet input. Det beviser ikke den gamle Android TV-appens renderer. Den historiske TV-rapporten dokumenterer avspilling på AndroidTv 1.8.54g, men ingen paret beskrivelses-/entitetsprøve.

Forslag til G/E som eier Catalog/NativePublisher: definer først om Overview-kontrakten er ren tekst eller HTML, og prøv begge klientrenderere med vanlig ampersand, allerede kodet ampersand, numeriske entiteter, vinkelparenteser, bokstavelig script og kodet script. Normaliser høyst én gang ved den avklarte kildegrensen; ikke erstatt dagens HTML-koding med ukritisk HtmlDecode eller ukodet markup. HTML-rendering må fortsatt kode/sanitere ved riktig grense. Dersom TV krever ren tekst og Emby-web krever HTML, må klient-/DTO-grensen undersøkes fremfor å velge én uverifisert global konvertering. Ingen endring er gjort i andre kapitlers metadatafiler.

## Kontroller og reproduksjon

Kjør fra prosjektroten, sekvensielt; port 18217 og nettleserprofilen må være ledig:

```powershell
node verification/FollowUp/I/Run-Browser.mjs --baseline
node verification/FollowUp/I/Run-Browser.mjs
dotnet run --project verification/FollowUp/I/Validation.csproj -c Release -p:CheckEolTargetFramework=false
dotnet build Emby.YouTubePlugin.csproj -c Release --no-restore
```

- Baseline: 3/3 reproduksjoner på HEAD-kontrolleren.
- Endret produksjonskontroller/DOM: 60/60 nettleserkontroller, inkludert alle 12 jobbtilstander. `BROWSER-EVIDENCE.json`: Completed=true.
- `VALIDATION-EVIDENCE.json`: 14 beståtte valideringskontroller, tre avgrensede metadataobservasjoner og bekreftet slettet midlertidig verktøyfil. Metadataobservasjonene telles ikke som TV-/integrasjonskontroller. TXT-filen er tidligere kommandoutdata med SDK-varsel; JSON er endelig evidens.
- Produksjonsbygget og diff-whitespacekontroll passerer. Kildehashene ligger i `SOURCE-HASHES.json`.

## Gjenstående arbeid og sluttopprydding

I er fortsatt åpent for virkelig Emby-nettleserintegrasjon: fremprovoser jobbfeil isolert, kontroller serverens lagrede konfigurasjon etter gyldig/ugyldig POST og omstart, prøv tidsutløpt sesjon og samtidige faner med native profilpersistens. Kartlegg produktvalg for synlige effektive grenser per bruker med F/G. En fysisk Android TV-beskrivelsesprøve må avtales med H og sammenlignes med Emby-web før metadataendring integreres.

Ingen hovedserverinnstillinger, testkontoer, biblioteker, mediefiler eller Google-nøkler ble opprettet. Browser-prosessen avsluttet; readback bekrefter null prosesser med denne testprofilen og ingen lytter på 18217. C#-prøvens midlertidige fil er slettet. `FINAL-CLEANUP.json` dokumenterer resttilstanden. Automatisk kjøringskontroll avviste rekursiv sletting av den isolerte nettleserprofilen med «blocked by policy»; profilen ligger derfor igjen i den Git-ignorerte `bin/followup-i-edge`. Ingen alternative slettemekanismer ble brukt.

Leveransen endrer bare Configuration-filer, YouTubeConfigSaveService, denne I-mappen og I-kapittelet i TODO. Ingen commit, utrulling eller generell støtteerklæring er utført.
