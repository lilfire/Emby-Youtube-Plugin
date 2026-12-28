# H – faktiske klienter

## Regresjon på main 28. desember 2026

`main` ble oppdatert til `98c119f` med fast-forward. Nytt Release-bygg
fra `G:/git/Emby-Youtube-Plugin` ga DLL med SHA-256
`DF759FD66015E997C000210C5DC7A9A8E8145E7E13E579091F89FE1B2B691A49`.
De tre H-kjøringene nedenfor ble gjentatt på denne DLL-en. Alle
**1 549 kontroller** i de fullførte regresjonskjøringene bestod.

| Omfang | Bestått |
|---|---:|
| H, Windows og Linux i Docker, pluss ekte Google → Docker → Edge | 133 + 133 + 35 |
| A, publiserte biblioteker, mappe- og hjemmeruter, oppgitt fremmed bruker, tellinger og omstart | 98 |
| E, ufullstendig oppsett på Windows og tap av fire kroker i Linux | 9 + 53 |
| F, fem serverkjøringer per plattform med sesjoner, jobber, backup, nøkkelrotasjon og sletting | 255 + 269 |
| F, lager på Windows og Linux | 44 + 41 |
| Profil og overføringslåser | 229 + 37 |
| E- og G-komponentprøver på Windows | 126 + 87 |

På Windows ble posisjonen lagret og gjenopptatt ved 11,60 s, på Linux
ved 11,26 s. Tilbakekalling stoppet overføringen etter 65 536 byte på
begge. Google-katalogen ga en annen video på 80,74 s. Edge viste 19
bilder ved 0,51 s avspilling, 48,69 s etter klikk. Dette er én måling
med en annen video enn i H-prøven nedenfor. Miniatyrkallet uten
legitimasjon fikk fortsatt 404.

Tre testoppsett krevde endringer før ny kjøring. Låsetesten bruker nå
`PersonalYouTubeStorage.For` etter at F fjernet det gamle feltet.
Backupprøven fikk HTTP 500 da testarbeideren og oppstarten verifiserte
samme gjenoppretting. Testen venter nå på at oppstarten har konsumert
`restore-media.request` før testarbeideren startes. A-prøven bruker
separat historikkvolum og publiserer de private bibliotekene med B sin
adapter. Den første prøven uten historikk ga 503, og en ren registrering
av ID-er ga ingen eiertreff. Den opprinnelige kanalpolicyen ble beholdt
for å kontrollere nøyaktig hvilke biblioteker som skulle vises.

De nye målingene ligger i lokale `bin`-mapper. Testenes DLL-kontroller
og opprydding ble lest tilbake. Ingen testservere, testvolumer eller
lyttende testporter gjenstod. Lilflix ble ikke endret.

## Integrert prøve 28. desember 2026

**H er lukket innenfor dokumentert klientomfang.** Alle 301 kontroller
bestod på én DLL. De to ordinære kontoene fikk riktig hjemmeside og
avspilling før og etter omstart. Etter sletting av A forble B sitt
bibliotek tilgjengelig for B. A og B fikk avslag på A sine gamle lenker.

| Kjøring | Kontroller | Måling |
|---|---:|---|
| [Windows](INTEGRATED-WINDOWS.json) | 133 | Lagret 11,61 s, gjenopptatt ved 11,61 s |
| [Linux i Docker](INTEGRATED-LINUX.json) | 133 | Lagret 10,99 s, gjenopptatt ved 10,99 s |
| [Ekte Google → Docker → Edge](INTEGRATED-GOOGLE.json) | 35 | 16 bilder ved 0,51 s i en 36 s video, 25,27 s fra klikk til måling |

Den [oppdaterte klientmatrisen](INTEGRATED-CLIENTS.csv) gjelder den nye
prøven. Den opprinnelige [matrisen](CLIENTS.csv) og oktoberresultatene
nedenfor dokumenterer den eldre DLL-en. H sin avgrensning er den prøvde
kombinasjonen av klient, server og transport. Uverifiserte kombinasjoner har
en konkret årsak i matrisen.

**Hjemmeside.** Den opprinnelige lekkasjen var borte på `3488dd1`. Etter
at arbeideren fysisk fjernet A sitt bibliotek, returnerte imidlertid
`HomeSections` 404 på begge serverne. Loggen viste `GetHomeSections` i
fasen `coverage`. Det skjedde også når klienten prøvde igjen i 45 sekunder.
Eierens gamle lenker var avvist, og B kunne fortsatt hente sin egen video.

Rettelsen i `PersonalYouTubeItemListGate.cs` tar med avviste registrerte ID-er
ved opprettelsen av filteret for mappe- og hjemmesidekilder. En slettet ID
kan fortsatt finnes i historikken etter at den er borte fra den native
inventarlisten. Filteret bruker samme sett for oppslag og dekning. Det
siste skriverleddet kontrollerer fortsatt aktuell tilgang før utsending.
Endringene i A sin modul og det delte oppstartspunktet ligger i H sin
arbeidskopi for gjennomgang ved integrasjon.

**Oppstart.** Etter den første rettelsen fikk begge brukerne igjen 200 på
hjemmesiden etter sletting. Den første forespørselen etter omstart viste
likevel navnet på B sitt bibliotek til A. I en egen reproduksjon var
telleverket for listeforespørsler fortsatt null etter det svaret. Neste
forespørsel ble telt og filtrert riktig. Referansekontrollen var klar før
listekontrollen. `PluginEntryPoint.Run` installerer nå listekontrollen
før referansekontrollen. Prøven sender første forespørsel så snart
referansekontrollen melder klar. Tidsrommet før pluginens oppstart
er uverifisert.

**Seksjoner.** Hver innlogget bruker fikk bare egne og offentlige
biblioteker. Fremmed `latestmedia` ga 404. På `smalllibrarytiles` ga
`Limit=1` hele den filtrerte listen også med `StartIndex=1` og med
startindeks lik antallet fliser. På `latestmedia` ga første side ett
element og neste side null. `TotalRecordCount` fulgte antall returnerte
elementer. `resume` hadde en positiv kontroll etter avspilling.
`resumeaudio` og `onnow` hadde ingen aktuelle lyd- eller TV-kilder.

**Bilder.** I Edge sendte Emby Web en forespørsel om eget primærbilde med
størrelse, tagg og kvalitet, uten autentiseringsheader, informasjonskapsel
eller token i URL-en. Den fikk 404. I samme nettleser hentet prøven nøyaktig
samme URL med eierens token i en header, dekodet bildet og leste en blå
piksel fra et lerret. Begge eiere fikk egne originaler og skalerte PNG-er
med 200. Fremmed og anonym tilgang ga 404. Den vanlige webklientens
miniatyrbilde mangler fortsatt. En klient som skal vise private bilder
må autentisere selve bildekallet.

**Prøveoppsett.** [Run-H.py](Run-H.py) bruker E sitt isolerte serveroppsett,
B sin publiseringsadapter og nedlastingsklient samt D sin leserobservatør.
Windows og Linux bruker egne testdata og Emby 4.10.1.0 på henholdsvis
18305 og 18303. Google-prøven bruker 18307. Edge kjører på Windows.
Begge testbrukerne har brede bibliotekrettigheter. Mediene er lokalt
genererte 120-sekunders MP4-filer
med to AAC-spor. Google-prøven bruker i stedet vanlig produksjonsarbeider,
ekte katalog og yt-dlp. Ingen endringer ble gjort på Lilflix.

**Avspilling og innstillinger.** Edge 159.0.4402.78 viste begge AAC-sporene
på detaljsiden. Tastaturprøven pauset, søkte frem og startet igjen. Etter
stopp ble posisjonen lest tilbake fra Emby. En ny Edge-prosess åpnet
samme detaljside etter serveromstart og valgte Resume. Den personlige
innstillingssiden `YouTubePersonalSettings-alpha1` viste A sin lagrede
kanal og tomt nøkkelfelt. Den tidligere menyprøven fant siden under
Preferences → YouTube. Sporbytte, fysisk lyd, ny SRT-prøve og native
appenes innstillingsmenyer er uverifisert. En tidligere Google-prøve med
en 293-sekunders video fikk tidsavbrudd ved 25 s på et direkte HTTP-kall.
En ny prøve med samme video manglet fremdrift etter 30 s i nettleseren.
Sluttprøven brukte en kortere video. Oppstartstiden er en observasjon
for denne videoen og denne maskinen.

**Tilbakekalling og Sync.** D sin observatør målte 65 536 leste byte da
profilen ble slettet. Begge klientene mottok akkurat disse 65 536 bytene,
identiske med starten av originalen, før overføringen stoppet. A sin
gamle detaljside viste `Item not found.` ved ny innlasting. B sin
[nedlastingsklient](../B/DownloadClient.py) lastet ned hele originalen,
bekreftet overføringen og sammenlignet SHA-256 med publisert fil.
Fremmed filtilgang og kvittering ble avvist. Etter sletting kunne
klienten lese den lokale kopien uten serverkontakt. Serveren avviste
ny levering også etter omstart. Dette gjelder testklienten og
originalformatet. Native TV-cache og offisielle nedlastingsapper er
uverifisert. ADB viste ingen enheter, og det var ingen ny avtalt TV-prøve.

**Bygg og opprydding.** Arbeidskopi `C:/Users/lilfire/.codex/worktrees/1eeb/Emby-Youtube-Plugin`,
grunnlag `3488dd13942b3d782699c01843d13f2f55a9af96` med de to endringene
ovenfor. Bygget brukte lokale `bin/Release/net6.0` og `obj` for hvert
prosjekt. Produksjons-DLL SHA-256
`295A8DF6E93CCED0411184A947713F0EBD1665DCEC21C1EB3858367A87CE8BBD`.
Hver kjøring sammenlignet installert DLL med bygget før og etter prøven.
Bevisfilene inneholder også kilde- og skripthasher fra arbeidskopien
med CRLF i C# og LF i `Run-H.py`. De midlertidige
servermappene, klientkopiene, containerne og volumene er borte.
Ingen av testportene lyttet etter opprydding.

Reproduksjon fra egen arbeidskopi med prosjektets stoppede testserver,
lokale Docker-verktøy, Python 3.13 med Playwright, Edge og FFmpeg.
Google-varianten krever `G_GOOGLE_KEY_A` i miljøet og bruker ekte kvote.

```powershell
dotnet build verification/PersonalChannels/PersonalChannels.csproj -c Release
dotnet build verification/FollowUp/D/Closure/Fixture/Fixture.csproj -c Release
python verification/FollowUp/H/Run-H.py --windows
python verification/FollowUp/H/Run-H.py
python verification/FollowUp/H/Run-H.py --google
```

## Historisk undersøkelse 14. oktober 2026

Faktisk Emby-web og stue-TV ble prøvd mot en egen Windows Emby 4.10.1.0-instans
på port 18108. En konkret web-lekkasje ble reprodusert gjennom nye
serverforespørsler. Dette var utgangspunktet for den integrerte prøven.

## Versjon og testinngang

Utgangspunkt: commit `e49dc06ec5edf4de3c966a4d49d9cb51419ecfe7`, plugin
2.0.10-alpha.1. Den testede produksjons-DLL-en har SHA-256
`AD5D3A3BC97308A085AD5BAB71911F54D25E2C37C7553E12FDA39DE449AEB0D8`.
Fixture-DLL:
`F890627BFB0BD1438536C7C4EF2D79A75CDFB5B195228C30F19D143C22EFD0FD`.
[ENVIRONMENT.json](ENVIRONMENT.json) registrerer de kopierte binærene og
klient-fixturescriptet. Arbeidskatalogen hadde eksisterende endringer;
commit alene identifiserer derfor ikke alle fixturekilder. Andre endringer
og en ny DLL kom til i hovedarbeidskatalogen under undersøkelsen. H sin
kopierte DLL var fast gjennom prøven; resultatene godkjenner ikke senere bygg.

[Prepare-H.ps1](Prepare-H.ps1) kopierer den stoppede portable testserveren
til H sin egen ignorerte `bin/workspace`, med egen data, media og port.
Eksisterende klientfixture gjenbrukes som kopi med endret port/servernavn.
[Bind-H.ps1](Bind-H.ps1) oppretter produksjonsprofiler og registrerer native
referanser gjennom eksisterende ProductionBindingBridge. Dette er en
**testadapter for publisering**, ikke en komplett NativePublisher-/Google-jobb.
Metadata-, kilde- og skriverkontrollene som behandler klientforespørslene
er produksjonskode. Eksperimentell PrivacyGuard er deaktivert og tilbakelest.
Begge vanlige A/B-kontoer har brede native bibliotekrettigheter, tilbakelest
etter registrering. [PREFLIGHT.json](PREFLIGHT.json) viser fungerende egne
detaljsider og 404 på fremmede detaljsider for begge kontoer.

A bruker en historisk bufret, ekte YouTube-prøvevideo, SHA-256
`104BADBFDAE1F8F6089DB3F9BDDFFD3EA3192CD323E77F1D22CB6192B43B7AA0`.
B bruker en seks sekunders rød syntetisk MP4 med stille AAC-spor. Bilder og
SRT er syntetiske. H gjør ingen Google-katalogforespørsel, bruker ingen ekte
API-nøkkel og prøver ingen ny Docker-kjede. Ingen kandidat installeres på Lilflix.

## Klientmatrise og faktiske observasjoner

[CLIENTS.csv](CLIENTS.csv) angir versjon, plattform, backend og konkret
grunn for alle uverifiserte kombinasjoner. [UI.json](UI.json) registrerer
de observerte UI-/avspillerverdiene; skjermbilder og rå logger er lokale og
inngår ikke i publiserbare filer.

| Prøve | Faktisk resultat | Begrensning |
|---|---|---|
| Web: eget bibliotek/detaljer | A-detalj viser H264 640×360, AAC stereo og English SRT | Hjemmesiden har avviket nedenfor |
| Web: video | Prøvevideo synlig; currentTime 4,730635; readyState 4; error null | Kort, statisk MP4; ingen HLS-/transkodingsgodkjenning |
| Web: seek/pause/gjenoppta | Slider 30 % gir 2,981 s; videre avspilling 2,99752 s og paused=false | Varig resume etter app-/serverrestart er uverifisert |
| Web: undertekst | PrivateSubtitle_a_native_media faktisk synlig over video | Ett eksternt SRT-spor; øvrige spor uverifisert |
| Web: bilder | Egen B-thumbnail og fremmed A-thumbnail gir 404 i backendloggen | Egen bildevisning kan ikke godkjennes fra et negativt svar |
| Web: kontobytte/gammel lenke | B er bekreftet innlogget; direkte A-detalj viser Item not found | Hjemmesiden viser likevel fremmede metadata |
| Web: personlig oppsett | Preferences → YouTube åpner personlig skjema | Alfaaktivering er false; ingen native app-side godkjennes |
| TV 1.8.54g/Android 12: eget innhold | A-video og A-undertekst faktisk synlige; serveren rapporterer DirectStream | Historisk bufret video og Windows-backend |
| TV: pause/gjenoppta | A-posisjon øker fra 10 170 000 til 32 520 000 ticks | Ikke full seek-/varig resume-matrise |
| TV: A → B | Ferdig lastet B-hjem viser B og ikke A; B sin røde video synlig, DirectStream ved 11 220 000 ticks | Avgrenset hjemme-/avspillingsprøve, ingen generell lagringsgaranti |
| TV: lyd | Aktiv stereo-track ved 44,1 kHz; speaker-device ved 48 kHz | Samplet track-gain er -inf; fysisk lyd er ikke hørt, B-sporet er stille |
| TV: tilbakekalling | Etter lagret A-profilsletting viser ny A-hjem bare Playlists, ingen private A/B-biblioteker | Gammel TV-detaljlenke og aktive overføringer ikke prøvd |

Pi-inventaret viser Android 16/Emby Android TV 2.5.03g. Brukeren avtalte
stue-TV, og Pi ble bare lest, ikke styrt eller prøvd. Android mobil,
iPhone/iPad, Apple TV og native Samsung/LG-klienter mangler en tilkoblet,
avtalt testenhet. Ingen av dem markeres som støttet eller ikke støttet på
basis av fraværet. Den lokale Docker-inventarprøven viste ingen kjørende
containere; den sier ingenting om tilgjengeligheten til den historiske
eksterne Docker-verten. Eldre ekte Google/Docker- og Windows/TV-bevis
forblir separate. Ingen faktisk Sync-/download-klient er prøvd sammen med B.

## Påvist feil: web bruker andre hjemmeruter enn TV

Webs nye hjemmesideforespørsler gikk til ContentService sine HomeSections
og Sections-ruter. Android TV brukte Views og Items/Latest. Hjemmeavviket
bestod etter ordinært kontobytte og full reload. Det er **ny serverutlevering**,
ikke bare gammel lokal klienthistorikk: [Probe-H.ps1](Probe-H.ps1) gjentar
de konkrete rutene med hver aktørs eget token og lagrer [HTTP.json](HTTP.json).

| Rute, autentisert som A eller B | Positiv/negativ kontroll |
|---|---|
| Users/SELF/HomeSections?displayMode=mobile,desktop | Fremmed biblioteksnavn i 200-svaret |
| Users/SELF/Sections/smalllibrarytiles/Items?Limit=12 | Fremmed biblioteksnavn i 200-svaret |
| Users/SELF/Sections/latestmedia_OWN/Items?Limit=12 | Egen videotittel i begge kontoers svar |
| Users/SELF/Sections/latestmedia_FOREIGN/Items?Limit=12 | Fremmed videotittel i begge kontoers 200-svar |
| Users/SELF/Views, også AllowDynamicChildren=true/false | Fremmed bibliotek filtreres bort |
| Users/SELF/Items/FOREIGN og Videos/FOREIGN/stream.mp4?Static=true | 404 for begge kontoer, med fungerende egne 200-kontroller |

A ble merket uavspilt med den native PlayedItems-mutasjonen før siste
latest-matrise, slik at egen A-video igjen var en meningsfull positivkontroll.
[WEB-AUTH.json](WEB-AUTH.json) kontrollerer header-/query-autentisering og
format=json på Views; alle variantene filtrerer fremmed bibliotek. Det er
ikke grunnlag for å kalle dette en tokenplassering-/JSON-formatfeil.

**Endringsforslag til A/koordinator:** bind GetHomeSections og GetSectionItems,
og deres native ContentService-kilder og skrivere, til autentisert eier og
aktiv generasjon. Filtrer seksjonsnavn, referanser og bibliotektiles før
seksjoner dannes; filtrer latest/resultater før telling og paging. Kontroller
resume/resumeaudio/onnow og øvrige SectionId-varianter separat. A sitt rutekart
inventariserer disse DTO-ene, men inventar er ikke tilgangsbevis. H endrer
ingen produksjonsgate eller en annen fileiers kode.

## Tilbakekalling og resterende arbeid

[REVOCATION.json](REVOCATION.json) registrerer fullført produksjons-
MyProfile/Delete med Deleted tilbakelest. Nye statiske A-forespørsler fra
både A og B får 404; B sitt eget medieinnhold får fortsatt 200/11 071 bytes.
Webs gamle A-detaljlenke gir Item not found etter tilbakebytte til A, med
A-identitet bekreftet fra menyen. TV sin nye A-hjem skjuler den slettede
samlingen. Dette beviser ikke sletting av eksisterende klientcache,
tilbakekalling midt i overføring eller øvrige audio-/HLS-/Sync-ruter.

Videre arbeid: lukk hjemmerutelekkasjen og undersøk egen thumbnail-404;
gjenta UI-kontrollene på integrert DLL. Avtal mobil/Pi/Apple-/TV-klienter,
og prøv en samlet ekte Google → isolert Docker → fysisk klient-kjede.
Prøv gamle native TV-referanser, mer omfattende seek/varig resume, spor,
feilstatus og fysisk lyd separat. Avklar native app-inngang til personlige
innstillinger med faktisk meny/skjema. Sync krever fungerende klient-
filoverføring sammen med B; allerede frakoblede filer har annet omfang.

## Sluttopprydding

Stue-TV ble tilbakeført til Lilflix/thomas og opprinnelig launcher;
de to disponibel-filene på TV-en ble slettet og fraværet lest tilbake.
Testserverens fem nettverksfelter ble gjenopprettet og lest tilbake identisk,
med remote access=false. H sin separate server ble så ryddet med
[Cleanup-H.ps1](Cleanup-H.ps1). Native brukere, biblioteker, fixture og
mediefiler er borte; prosessen er stoppet og port 18108 er lukket.
[CLEANUP.json](CLEANUP.json) bekrefter endelig status, inklusive at hele
H-workspace med kopierte databaser/rå logger og lokale aktørtokens er slettet.
Lokalt beholdes bare kort screenshot-evidens under ignorert bin.

Reproduksjon på tilgjengelig lokalt fixturemateriale:
Prepare-H.ps1 → Bind-H.ps1 → faktisk klientprøve → Probe-H.ps1 →
Probe-H.ps1 -RevokeA → tilbakefør klient/nettverk → Cleanup-H.ps1.
Prepare krever at kildeserveren er stoppet og et nytt H-workspace.
Ingen ny binærstøtte må utledes uten å sammenligne ENVIRONMENT-hashene.
