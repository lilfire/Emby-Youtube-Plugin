# A – API, oppdagelse og mutasjoner

## Ventetid med mange spillelister, 29. desember 2026

Lokal reproduksjon i LinuxServer Emby 4.10.3.0 på Linux x64 med to CPU-er,
2 GiB minne og normalt 384 MiB som grense for .NET-heap per testserver. Alle mediefiler
og kontoer var syntetiske. Ingen test mot Lilflix, Google eller ekstern proxy.

### Hva som tok tid

I den første prøven med uendret produksjonskode fra `5aa1f1f` tok åtte
samtidige kall 1,36 s uten testlister, 6,37 s med 1 057 lister og 6,87 s
etter omstart. Vi brukte 1 500 videoer og 1 000 personposter. Med
tidsmålingen i `df1f78b` brukte ett kall 4 431 av 4 464 ms av den innledende
fasen på spillelister. Høyeste `ScanMs` i samme runde var 4 590 ms på et
annet kall. `PlaylistMs` er inkludert i `ScanMs`.

Hvert forsidekall hentet medlemmene i hver liste enkeltvis og leste
tilgangsgrunnlaget på nytt for hvert medlem. `078c7b3` sjekker inntil 128
lister samtidig. I første runde etter masseoppretting via Emby ble én måling
likevel dårligere, 17,19 s mot 8,07 s. Neste runde tok 2,29 s mot 6,15 s.
`f90bfab` henter også identitetene til overordnede mapper samlet.

En ny prøve i `f90bfab` viste at den første runden fremdeles kunne ta
14,93 s. I `befa70d` måtte pluginen kontrollere opptil 640 lister
enkeltvis under samtidige endringer. I `42e1333` får hver gruppe
vente opptil 250 ms på en ferdig skriving før den bruker den eksisterende
leselåsen. Denne grensen gjelder ventetiden før lesing.
Skrivere i kø får forrang mellom gruppene. Låsen slippes før enkeltvis
klassifisering eller tildeling til eier. Ved uteblitt lås brukes den
opprinnelige kontrollen for hele gruppen.

Gruppekontrollen kan bare fastslå at ingen av kildene trenger privat
klassifisering. Ved private kilder, nestede lister, manglende mappeidentiteter
eller uklar tilhørighet deles gruppen opp. Den opprinnelige kontrollen
avgjør de gjenværende listene enkeltvis. Det gis ingen rettigheter via
gruppekontrollen, og ingen beslutninger gjenbrukes på tvers av kall.

### Målinger

Tiden løper fra åtte samtidige HTTP-kall startes til alle svar er lest og
kontrollert. Før hver ordinære runde med spillelister hentes `HomeSections` og `Views` parallelt og måles
separat. Ett kall henter spillelister, ett henter samlinger, to henter
`Items?Limit=12` og fire henter samme offentlige `latestmedia`-rad med
12 kort. Dette etterligner belastningen fra skjermbildet. Det finnes ingen
komplett nettverkslogg for de enkelte radene i nettleseren.

Tabellen viser sekunder for alle åtte kall på tvers av to separate servere
per versjon med 500 videoer og 1 057 brukerlister opprettet gjennom Emby.
Hver prøve inneholdt 2 965 koblinger til 248 ulike videoer.

| Versjon (lokal port) | Etter oppretting | Gjentakelse 1 | Gjentakelse 2 | Etter omstart |
| --- | ---: | ---: | ---: | ---: |
| Før, `df1f78b` (55865) | 8,07 | 6,15 | – | 9,00 |
| Før, `df1f78b` (64791) | 6,13 | 7,11 | 6,48 | 9,41 |
| Etter, `42e1333` (57884) | 8,26 | 3,69 | 2,94 | 4,31 |
| Etter, `42e1333` (60026) | 6,15 | 3,18 | 2,49 | 4,87 |

Medianen for gjentakelsene mellom første lasting og omstart gikk fra
6,48 s (3 målinger) til 3,06 s (4 målinger). Vi fant ingen tilsvarende
forbedring rett etter masseoppretting. Med 13 800 videoer, 1 000
personposter og 1 057 filbaserte lister tok første runde, gjentakelsen
og omstarten henholdsvis 7,22 / 7,06 / 9,38 s før og 4,02 / 2,42 / 4,77 s
etter endringen.

Med `--updates` skriver Emby metadata til en offentlig video med 100 ms
pause mellom forsøkene. Vi bekreftet at skriveren gjorde fremgang under
kallene og at den stoppet uten feil. Tabellen viser hva som gjenstår.

| Samtidige oppdateringer i `42e1333` | Under skriving | Etter skriving | Flest lister kontrollert enkeltvis per kall under skriving |
| --- | ---: | ---: | ---: |
| 500 videoer, filbasert | 8,43 s | 2,34 s | 33 |
| 500 videoer, brukerlister | 7,98 s | 3,11 s | 384 |
| 13 800 videoer, filbasert | 10,12 s | 3,38 s | 417 |

Den første raden hadde maks 2,03 s i selve spillelistekontrollen. For
siste rad var tallet 9,03 s. Tid utenfor kontrollen er også merkbar.
Ingen av disse målingene forklarer hele ventetiden på 30–35 s i nettleseren.

### Stort personregister

Ved 13 800 videoer, 63 700 personposter og 384 MiB .NET-heap fikk testverktøyet
HTTP 500 og tidsavbrudd under oppretting eller kontroll av lister. I ett av
forsøkene på referansen bekreftet serverloggen `OutOfMemoryException`.
En fullført prøve med første rettelse `078c7b3` tok 9,31 og 23,71 s med
spillelister og 3,57 s etter omstart. Dette er ikke en før/etter-måling
av den endelige kandidaten.

Med 768 MiB .NET-heap og samme containergrense på 2 GiB fullførte
både referansen og den siste varianten. Tallene gjelder 1 057 filbaserte
lister, 13 800 videoer og 63 700 personposter. Hver celle er én
måling av åtte kall i sekunder.

| Versjon | Første runde med lister | Gjentakelse | Etter omstart |
| --- | ---: | ---: | ---: |
| Referanse `df1f78b` | 17,72 | 7,39 | 10,76 |
| Lokal kandidat `42e1333` | 4,48 | 3,90 | 3,73 |

I mellomversjonen `f90bfab` tok første runde 17,56 s. Neste runde hadde
sju svar på 24,18–24,88 s og ett tidsavbrudd ved 25 s. Den ble ikke
regnet som bestått. Med 384 MiB og den siste varianten fikk selve
opprettingen av testlistene tidsavbrudd etter 240 bekreftede lister.
Vi kan derfor ikke isolere effekten av minnegrensen på ferdig forside.
Både før og etter endringen viste serverloggen konflikter mellom skriving
og aktive listesvar under masseinnlesing. Vi har ikke verifisert om alle
bakgrunnsskrivingene ble forsøkt på nytt.

### Hva må til for å gjenbruke en indeks

Emby lagrer medlemskap i databasen. Pluginen har en kildeoversikt i minnet
og en vedvarende oversikt over kjente private identiteter. De svarer ikke
på hvilke lister en nylig omklassifisert kilde påvirker.
`ClassifyLegacyPlaylists` kjøres før `AcquireSourceInventory` for hver
forespørsel. Den vanlige kildeoversikten kan gjenbruke data ved skriv til
bildekolonnen og avgrense noen endringer til kjente video-ID-er. Det hjelper
ikke kontrollen som allerede er gjort før den hentes.

I to nye miljøer med 500 videoer ble skriveforsøkene gjentatt med
`--updates --image-updates --repeat 1 --verify-after`. Med `--count 0`
tok de åtte kallene 2,14 s under videooppdateringer og 1,68 s under rene
bildeoppdateringer. Med `--count 1057` var tallene 3,39 og 3,44 s. I
bildeprøven med lister falt opptil 128 lister tilbake til enkeltvis kontroll.
Dette viser variasjonen fra kjøring til kjøring.

Vi la til `--membership-probe` i tilgangstesten. Etter minst ett sekund
med stabil bibliotekstilstand la testadapteren til én offentlig video via
Embys faktiske `AddListItems`. Før og etter denne operasjonen var
`PersonalYouTubeNativeSourceBarrier.Snapshot().Version` lik i begge
prøvene, selv om listen gikk fra tre til fire medlemmer. En innledende
prøve med bare databaseendring mistet den ekstra raden ved senere lesing.
I de to gjentakelsene ble M3U-filen også oppdatert etter versjonsmålingen.
Etter at videoen ble markert privat, skjermet pluginen 2 av 8 og 3 av 129
lister, inkludert den nylig endrede listen. Tilgangskontrollene og
medlemskapene holdt også etter omstart og tilbakekalling.

Bibliotekets versjonsnummer alene er dermed utilstrekkelig som nøkkel
for en hurtigbuffer. En egen indeks fra kilde til liste må følge innlegging,
fjerning, import, overordnede mapper og nestede lister. Ved endret
privatstatus må berørte lister kontrolleres før neste lesing. Rettigheter
og tilbakekalling må fremdeles sjekkes for den aktuelle brukeren. Ved
manglende endringssignaler trengs ny validering. Denne kandidaten bruker
gruppering per kall og har ingen ny hurtigbuffer mellom forespørsler.

### Tilgang og regresjon

I `42e1333` opprettet testbruker B 129 lister via Emby. A hadde i tillegg
en offentlig liste og en blandet liste. Testadapteren markerte én
tidligere offentlig kilde som historisk privat for A. Før direkte oppslag
fant den vanlige listeforespørselen begge berørte lister. B så nøyaktig
127 lister. B fikk heller ikke lese innholdet via direkte oppslag i egen
liste med privat kilde. A kunne lese sin blandede liste. Andre brukere,
anonym tilgang og forfalsket bruker-ID ble avvist. Eieren kunne fortsatt åpne
listen etter omstart. Da testprofilen ble
slettet, mistet eieren tilgangen.
Den offentlige listen var fremdeles lesbar.

De 16 fullførte kjøringene med produksjonskode fra `42e1333` omfattet
816 kontrollpunkter, inkludert gjentatte oppstartsjekker. Alle de 582
tidsmålte HTTP-kallene i spillelisteprøvene svarte 200.
Avvisningskontroller er egne forespørsler utenfor dette tallet.
Fem av kjøringene dekket tom kanal, filtre, lagrede rader, sidevalg i
Emby Web på mobil og skrivebord, uavhengig seksjonsleverandør, mapper og
simulert fjernkatalog. Alle 53 komponentkontroller for tilgang og lagring
på Windows bestod. Testdataene ble fjernet. Dette utvider ikke den
tidligere avgrensningen for «Vis alle».

### Gjentakelse og avgrensninger

Kjør `python verification/FollowUp/A/Test-PlaylistLoad.py --linuxserver-4103`
med argumentene i tabellen etter isolert Release-bygg av plugin, D/Closure-
og A-fixture. Testserveren bruker de samme isolerte forberedelsene som
`Test-Lists.py`. Standardstørrelsen er 1 500 videoer og 1 000 personposter.

| Prøve | Ekstra argumenter |
| --- | --- |
| Brukerens spillelister | `--videos 500 --people 0 --native-lists --repeat 4 --restart --verify-after` |
| Tilgang | `--videos 500 --people 0 --count 129 --repeat 1 --privacy --verify-after` |
| Filbaserte lister | `--videos 13800 --people 1000 --repeat 3 --restart --verify-after` |
| Største bibliotek | `--videos 13800 --people 63700 --repeat 3 --restart --verify-after` |

Legg til `--heap-mib 768` for gjentakelsen med økt minnegrense og
`--updates` for endringer under lasting. Referansen bruker produksjonskode
fra `df1f78b` med den nyere testadapteren. Kjøringer under utvikling kan ha
eldre utgaver av testskriptet. To forsøk på masseoppretting via API
stoppet med HTTP 404 fra `POST /Playlists`, ett på referansen og ett i
mellomversjonen `61e02b8`. De er utelatt fra tidsmålingene.

Med `--native-lists` oppretter en vanlig konto spillelistene via Emby
`POST /Playlists`. Uten dette valget lager testadapteren egne M3U-filer og
native rader med samme koblinger i en offentlig mediemappe. De to tilfellene
har ulik mappestruktur. Hver prøve har egne porter, datamapper og volumer.
Noen prøver kjørte samtidig på samme vert. Tallene er sammenligninger fra
lokale prøver, ikke et anslag for responstiden på Lilflix. Første runde
inkluderer eventuelt samtidig bakgrunnsarbeid fra masseopprettingen.

De første forsøkene med syntetiske rader og senere opprettelse av ekte
brukerlister mistet testrader underveis. Også med filer på disk kunne vi
se at radene forsvant fra testdatabasen. Tilgangsprøvene bruker derfor
Emby-opprettede lister. To innledende prøver med numeriske navn traff
1 056 av 1 057 lister og ble forkastet. Med alfanumeriske navn ble 1 057
distinkte ID-er og 1 057 M3U-rader bekreftet. Årsaken til avviket i de to
første prøvene er ikke fastslått.

[Maskinlesbare målinger](PLAYLISTS-20261229.json) viser runder, versjoner,
DLL-hasher, lokale porter, containere, forkastede forsøk og opprydding.
Arbeidstrærne lå separat under `G:/git/.codex-worktrees/` med egne
`bin/Release` og `obj` per prosjekt, inkludert adapteren. Kilde og installert
test-DLL hadde samme SHA256 før og etter hver kjøring. Ingen rålogger,
mediefiler eller innloggingsdata er inkludert.

## Tom YouTube-rot, førstegangsinnlesing og lagrede rader, 29. desember 2026

### Tom rot med begrenset mappetilgang

En vanlig bruker uten personlige kanaler åpnet den tomme YouTube-roten via
`Users/{bruker}/Items?ParentId={YouTube}&Limit=150`. Vi varierte mappetilgang
og en blokkert testtagg uavhengig, leste tilbake hver policy og hentet
`Channels` én gang og samme rot tre ganger per kombinasjon. Tabellen viser klienttid
i ms fra første forespørsel til hele svaret var lest på lokal HTTP.
Alle rotkall ga HTTP 200 med null elementer og totaltall 0.

| Begrensning | Før, 2 000 videoer og 10 000 personer | Etter, samme størrelse | Etter, 13 800 videoer og 63 700 personer |
|---|---:|---:|---:|
| Ingen | 127–216 | 118–180 | 338–594 |
| Bare mapper | 9 477–9 740 | 171–187 | 367–605 |
| Bare tagg | 1 500–2 337 | 185–197 | 325–568 |
| Begge | 11 578–11 774 | 174–250 | 388–497 |

Med begge begrensningene brukte listekontrollen først 108–191 ms på
forberedelser med 10 000 personposter. Emby brukte deretter 11 245–11 501 ms med 10 007–10 010
ekskluderte ID-er. Av dette gikk 7–35 ms til pluginens kontroll av selve
spørringen. Sluttkontrollen frem til skriving tok 83–105 ms, og skrivingen
tok under 1 ms. Med rettelsen tok de samme fasene 68–95 ms, 13–27 ms,
68–103 ms og under 1 ms. Bare fire ID-er ble sendt som unntak.
Målingen isolerer en flaskehals ved store mengder person-ID-er. Den kan
ikke fastslå årsaken til tidligere 68 s venting eller 404 på Lilflix.

Direkte, ikke-rekursive sider fra den verifiserte YouTube-kanalen kan
inneholde mapper og videoer. Pluginen utelukker `Person` som type før
telling og paginering på disse sidene. Den kan også bruke typefilteret
når alle personpostene uansett er avvist for brukeren. Eksplisitte
person- og ID-oppslag følger fortsatt vanlig tilgangskontroll.
Testen kontrollerte også et tillatt bibliotek og tilgang til en privat
video for eieren og en annen bruker.

### Filtre under første innlesing

Sju samtidige HTTP-kall mot en kanalmappe ble startet mens Emby opprettet
poster. Ved 10 000 personer brukte `GetPrefixes` først 24,88 s. Studioer og
aldersgrenser overskred 25 s. Med rettelsen brukte `GetPrefixes` 4,05 s
og alle sju svarte innen 5,88 s. Ved 63 700 personer målte vi følgende svartider.

| Filter | Under innlesing, ms | Etter innlesing, ms |
|---|---:|---:|
| `Items/Prefixes` | 2 570 | 5 088 |
| `Genres` | 2 501 | 4 808 |
| `Studios` | 4 098 | 4 794 |
| `Tags` | 2 504 | 4 586 |
| `OfficialRatings` | 4 195 | 4 977 |
| `Containers` | 2 478 | 5 092 |
| `Years` | 2 505 | 4 777 |

`GetPrefixes` deler nå brukerens leselås med de andre filtrene. Når
listekall har ventet 500 ms, kan lesere som ikke trenger full personindeks
eller en egen mappeoversikt vente på signal ved slutten av en skriveøkt.
Det reduserer risikoen for å gå glipp av korte pauser mellom oppdateringer.
Ventingen er begrenset til 250 ms per forsøk innenfor eksisterende frist.
Skrivere i kø har prioritet, og gamle unntak forkastes ved endret versjon.

### Lagrede rader og «Vis alle»

Vi lagret en utvidelsesrad i `HomeSections` for hver av to brukere. Fire
hentinger per bruker av forsiden, den lagrede raden og en vanlig
`latestmedia`-rad ga forventet innhold hver gang. Testutvidelsen leverte
`QueryResult<BaseItemDto>` med 156 kort, deriblant tre private kort på
indeks 4, 57 og 120. Med `Limit=50` og `StartIndex=0,50,100,150,200`
mottok eieren 50, 50, 50, 6 og 0 kort. Den andre brukeren mottok
49, 49, 49, 6 og 0. Også én privat post alene og en forespørsel med
en annen brukers ID ga riktig synlighet.

I Emby Web åpnet vi raden og rullet til siste kort og videre i Edge på
skrivebordet og i emulert mobilvisning. I alle fire tilfeller ba klienten
bare om første side, `StartIndex=0&Limit=50`. Eieren så 50 kort og den
andre brukeren 49. **«Vis alle» stopper dermed etter første side hos
denne utvidelsen.** Vi beholder antallet kontrollerte synlige kort på
mottatt side. Et større totaltall krever en måte å bekrefte tilgang til
resten av utvidelsens resultater. Dette gjelder ferdig paginerte svar
fra utvidelser. Andre klienter og fysiske mobiler er ikke undersøkt.

### Minnebruk og de fire omstartene

`Test-HomeInventory.py` kjørte mot 13 800 videoer med henholdsvis 1 500
og 63 700 personposter. Hver ordinære runde sendte 15 samtidige kall for
to brukere til `HomeSections`, `Views`, `Items`, `Items` med `ParentId`
og `SectionItems`. Under mappeoppdateringer ble også spillelister og
samlebokser hentet, totalt 21 kall.

Referansen `37b8815` fikk to HTTP 404 i den store testen med pauset
personlesing. Mellomversjonen `47725dc` fikk fem HTTP 404 i den samme
fasen. Begge kjøringene stoppet før første omstart. Fire logghendelser
på mellomversjonen viste `OutOfMemoryException` ved behandling av
metadata og i Emby-tjenesten. Det er ikke fastslått at samtlige 404
skyldtes minne. Grensen for .NET-heapen var 384 MiB.

I `c469659` avviste en separat kontroll av den lagrede raden
`SectionItems` mens personindeksen var uferdig. Kontrollen bekreftet
bare individuelle unntak. Det ga tre HTTP 404 med 1 500 personer ved pauset
personlesing og tre med 63 700 personer allerede i den første vanlige
flisrunden. Loggen viste avvisning i `coverage`. Den endelige versjonen
kontrollerer både tall og GUID mot begge settene og registrerer
typefilteret for raden før innholdet hentes.

Ved uferdig personindeks bruker listekall nå ett felles sett person-ID-er
fra den verifiserte katalogversjonen. Hver spørring må dekke hele settet
med typefilter eller individuelle unntak. Den vanlige kontrollen av alle
andre ID-er og nye tilbakekallinger består. Ved ferdig indeks beregnes
tilgangen fortsatt separat for hver bruker. Listekall lagrer bare
oppslagshjelp for andre typer metadata.

I [komponentprøven](Coverage/Program.cs) bestod 11 kontroller. Den målte
45 271 528 byte med eksplisitte ID-er og 12 360 byte med delt typefilter
for 15 spørringer over 63 700 personer. Dette er allokeringer i
`PersonalYouTubeQueryCoverage` alene, målt på Windows med .NET 8.
Én spørring med manglende filtrering avviste hele resultatet også ved
samtidige kall.

| Flisrunde i sekunder | 1 500 personer | 63 700 personer |
|---|---:|---:|
| Varm katalog | 4,21 | 6,21 |
| Pauset personlesing | 3,94 | 5,50 |
| Skriving til video | 2,78 | 6,48 |
| Bildeskriving | 4,78 | 4,68 |
| Mappeoppdatering | 7,23 | 9,90 |
| Omstart 1 | 5,79 | 3,90 |
| Omstart 2 | 3,75 | 3,45 |
| Omstart 3 | 4,32 | 5,77 |
| Omstart 4 | 5,44 | 3,77 |
| Biblioteksskanning | 3,51 | 5,04 |

I første forsøk med den endelige DLL-en og 63 700 personer svarte alle
15 ordinære fliskall 200 på 4,04 s. Testadapteren fikk deretter ikke
bekreftet pause i personlesingen innen 12 s. Testen stoppet før
feilprøven og omstartene. Ved ny kjøring med uendret
skript, samme minnegrense og samme produksjons-DLL bestod alle 104
kontroller ved hver av de to katalogstørrelsene. Alle 156 fliskall
per katalog ga HTTP 200. Testen med 63 700 personer fullførte under
pausen på 5,50 s, lot en vanlig video være synlig og skjulte begge
private personposter. Også tilbakekalling og tilgangen til personposter
etterpå ble kontrollert. Alle relative tidsmål for skriv, skanning og
omstart bestod. Tidsgrensen var den største av dobbel varm tid og
varm tid pluss to sekunder, altså 12,42 s for store flisrunder.

For å måle omstartene uavhengig av den kunstige pausen brukte vi også
[Test-Cold.py](Test-Cold.py) fra `3d09d8d`. Den oppretter en egen katalog,
oppdaterer mapper med 100 ms mellom skriv, bekrefter at skrivingen
fortsetter og starter Emby på nytt fire ganger. Hver runde henter
15 fliser med kontroll av private og offentlige resultater. I begge
størrelser ga alle 90 kall HTTP 200. Første omstart følger skriverunden
direkte. De neste tre bruker den samme katalogen uten nye testskriv.

| Omstart | 1 500 personer, s | 63 700 personer, s | Lengste forberedelse, ms | Lengste skanningsfase, ms | Lengste tjenestekall, ms | Lengste sluttkontroll, ms | Lengste skriving, ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| 1 | 3,76 | 3,87 | 869 | 568 | 578 | 993 | 46 |
| 2 | 3,55 | 5,20 | 1 644 | 1 402 | 1 050 | 1 804 | 111 |
| 3 | 4,63 | 5,29 | 2 113 | 1 170 | 3 306 | 1 412 | 374 |
| 4 | 4,02 | 3,76 | 598 | 416 | 1 265 | 663 | 101 |

Fasetidene er høyeste enkeltverdi i hver runde med 63 700 personer.
Maksima kan komme fra forskjellige kall og skal ikke summeres.
Skanningsfasen inngår i forberedelsen og omfatter også venting på leselås.

Med 63 700 personer tok første omstart 3,90 s i den ordinære prøven og 3,87 s i den
separate målingen. Tidligere 13,23–21,51 s etter omstart ble ikke
gjenskapt. Ved hver omstart viste telleren én ny kildeoversikt, én
personindeks og ingen ekstra venting på katalogjobben.

**Første lasting etter masseinnlesing kan fortsatt være treg.** I den
separate testen med 63 700 personer tok første runde etter opprettelse,
før mappeoppdatering og omstart, 13,58 s. Runden heter
`Warm browser tiles` i målefilen selv om dette var første flisrunde.
Lengste forberedelse var 10,78 s, hvorav 10,08 s i skanningsfasen.
Tilsvarende maksimum for selve Emby-kallet var 2,87 s og for
skriving av svaret 91 ms. Etter runden var det registrert 12 bygg av
kildeoversikten og sju ekstra ventinger siden oppstart. Dette peker
på arbeidet med å få en stabil katalog etter endringer. Det viser
ikke hvilken del av skanningsfasen som tok mest tid, eller at de
tidligere trege omstartene skyldtes samme mekanisme.

### Testgrunnlag og opprydding

Koden bygger på `37b8815`. Målepunktene i `PersonalYouTubeItemListGate`
tilsvarer `ee0b3d8`, og endringene i `ItemListGate.Remote`, `NativeAccess`,
`NativeSourceBarrier`, `NativeSourceInventory`, `QueryCoverage` og
`FolderDiscoveryGate` er samlet i `48eef1d`. Alle filene har prefikset `PersonalYouTube`.
Kandidatens produksjons-DLL hadde SHA-256
`47F3B69BDC3E475AA7DAC0C5A9234381E82CE0B6BD9FFBDA13DBF6CAE61A5165`.
[Resultatene](LISTS-20261229.json) inneholder målingene, versjonene,
portene, containerne, SHA-256 for hver DLL og kontrollene av oppryddingen.

Det ble brukt separate arbeidskopier i `G:/git/.codex-worktrees/` med
navnene `emby-A-37b8815` (uendret referanse),
`emby-A-measure-37b8815` (målepunkter og mellomversjoner) og
`emby-A-verify-37b8815` (sluttprøve). Hvert prosjekt
brukte sin egen `obj/` og `bin/Release/net6.0/`, inkludert hendelsesadapteren
og testutvidelsene under A og D. Komponentprosjektene under
`PrivateInventory` og `A/Coverage` brukte `bin/Release/net8.0/` og egne
`obj/`. Alle bygg lå i den aktuelle arbeidskopien.

Hver HTTP-prøve fikk egen LinuxServer Emby 4.10.3.0 på Linux x64 med to
CPU-er og 2 GiB minne, egne volumer og lokal port. Flere testinstanser
delte vertsmaskin i deler av kjøringen. Absolutte tider kan variere med
belastningen. `Test-Lists.py` bruker Emby og den ordinære pluginen med
syntetiske data. [Testutvidelsen](Fixture/ListProbe.cs) måler kallene
og kan levere ferdige kort for registrerte testrader. Den bruker testkode fra B og D. [Klienttesten](SectionPages.py) bruker Playwright med Edge.
Google-trafikk i `Test-Remote.py` er simulert. Ingen installasjon,
brukerkall eller belastning på Lilflix.

Målet `PrepareMs` inkluderer `ScanMs` og `MetadataMs`. `NativeMs` går fra
avsluttet forberedelse til tjenesteresultatet foreligger og inkluderer
`QueryGateMs`. Det er ingen egen SQL-profilering. `FinalMs` går frem til
skriveren starter, og `DeliveryMs` dekker fullføring av skriveren.
Klientens tid inkluderer også HTTP og venting utenfor disse fasene.
Målepunktene aktiveres bare med en abonnent i prosessen. Ingen
brukeridentifikatorer, spørringsinnhold eller svar inngår i hendelsene.

For å gjenta kjøringene i en isolert arbeidskopi med eksisterende
Emby-testgrunnlag, LinuxServer-imaget og testverktøyene tilgjengelig
brukes disse kommandoene fra roten.

```powershell
dotnet build verification/FollowUp/D/Closure/Fixture/Fixture.csproj -c Release
dotnet build verification/FollowUp/A/Fixture/Fixture.csproj -c Release
dotnet run --project verification/FollowUp/PrivateInventory/Probe.csproj -c Release
dotnet run --project verification/FollowUp/A/Coverage/Coverage.csproj -c Release
python verification/FollowUp/A/Test-Lists.py --linuxserver-4103 --videos 2000 --people 10000
python verification/FollowUp/A/Test-Lists.py --linuxserver-4103 --videos 13800 --people 63700
python verification/FollowUp/A/Test-Lists.py --linuxserver-4103 --pages
python verification/FollowUp/J/Test-HomeInventory.py --linuxserver-4103 --videos 13800 --people 1500 --restarts 4
python verification/FollowUp/J/Test-HomeInventory.py --linuxserver-4103 --videos 13800 --people 63700 --restarts 4
python verification/FollowUp/A/Test-Cold.py --linuxserver-4103 --videos 13800 --people 1500 --restarts 4
python verification/FollowUp/A/Test-Cold.py --linuxserver-4103 --videos 13800 --people 63700 --restarts 4
python verification/FollowUp/J/Test-SectionProvider.py --linuxserver-4103
python verification/FollowUp/J/Test-ChannelFolders.py --linuxserver-4103
python verification/FollowUp/J/Test-Remote.py --linuxserver-4103
```

De ti fullførte HTTP-prøvene på sluttversjonen ga 587 godkjente
observasjoner. Alle 492 fliskall i de fire fullførte forsidetestene ga
HTTP 200. De tidligere avbrutte forsøkene er beholdt separat i målefilen.

I sluttprøven bestod alle 53 kontroller med Windows-adapteren
`PrivateInventory`, 35 i `Test-SectionProvider.py`, 42 i
`Test-ChannelFolders.py`, 43 i `Test-Remote.py` og 77 i
`Test-Lists.py --pages`. Begge størrelsene av mappetesten bestod
49 kontroller hver. Ingen endringer ble gjort i J-skriptene.
Oppstarts- og sluttkontrollene viste uendret SHA-256 for byggartefakten
og installert test-DLL. Vi bekreftet at containere, volumer og midlertidige
servermapper var fjernet for alle 36 lokale forsøk, også de avbrutte.
Rålogger, brukerdata, medier og nøkler inngår ikke i resultatfilen.

## Fliskall på Lilflix, 29. desember 2026

Test-DLL-en `10353B21C4B413CBD70AFE4370A101784E8434DC9FD788093033FBF2536DAB4A`
ga 404 på fliskall fra Emby Web. `HomeSections` svarte, men `Views` og
`Items` ble stående til pluginens ventetid utløp. Serverloggen viste
`InvalidDataException` i `scan`-fasen og omtrent 77 500 katalograder,
inkludert 63 700 metadataposter. Etter tilbakeføring bestod
`HomeSections`, `Views` og ordinære `Items` for to kontoer på Lilflix.
`Items` returnerte 12 elementer per kall. De målte kallene tok 91–395 ms.

I en isolert reproduksjon på Emby 4.10.3.0 holdt testadapteren igjen en
native personlenkespørring i produksjonens katalogjobb. På `56a8621`
svarte tre `HomeSections`-kall med 200, mens alle tolv samtidige kall til
`Views`, `Items`, `Items` med `ParentId` og `SectionItems` nådde
testklientens ventetid på 25 sekunder. Forsøket brukte 1 500 ordinære
videoer og 1 000 personposter. Container `emby-j-home-348e5159a8e9`
brukte lokal port `62720` og DLL med SHA-256
`69252D44D7C9C3769606ADC59146869912C95EA791A9A4116D589CF8853DE116`.

Rettelsen publiserer en verifisert kildeoversikt før personlenkene er
ferdige. `Views` bruker bibliotekrøttene. Fliskall kan bruke en
kildeoversikt med avgrensede endrede kilder utelatt, og de kan dele
eierens leselås. Mens personlenkene verifiseres, filtrerer ordinære
native elementspørringer på typen `Person`, slik at SQL-spørringen ikke
trenger tusenvis av individuelle person-ID-er. Personoppslag venter på
verifiserbare lenker. Testadapteren som kan pause native lesing ligger
bare i testprosjektet. [Testskript](../J/Test-HomeInventory.py)

Kandidaten ble bygget fra `56a8621` med endringene i denne rapporten i
`G:/git/.codex-worktrees/emby-home-tiles-final`. Bygg og mellomfiler lå i
`bin` og `obj` for hvert prosjekt i arbeidskopien. Produksjons-DLL-en
hadde SHA-256 `6D22E8DD2F0E9F518E7D58B0106A915C5CF45F668E979645058DEE187D98CA26`.
Den bestod 46 komponentkontroller for kildeoversikt og tilgang på Windows.
De native HTTP-prøvene brukte LinuxServer Emby 4.10.3.0 og syntetiske
medier med to private samlinger.

Med 1 500 videoer og 1 000 personposter svarte alle 15 samtidige
forsidekall 200 i løpet av 2,01 s mens personlesingen fortsatt var pauset.
Et direkte `Items`-kall etterspurte de to private personpostene og en
ordinær video. Bare videoen ble returnert. Etter at personlesingen var
sluppet, bestod eier-, fremmed- og tilbakekallingskontrollene for både
personposter og medier. Kallene svarte også 200 under ordinære skriv,
bildeskriv, omstart og skanning. Alle responstider var innenfor de relative
grensene for denne kjøringen. Container `emby-j-home-7f8717146528` på
port `65035`, volum og midlertidig fixture ble fjernet. SHA-256 samsvarte
før og etter kjøringen og ved omstart.

Med 13 800 videoer og 63 700 personposter svarte alle 90 fliskall 200.
Tabellen viser tiden til siste svar i hver bølge på 15 samtidige kall.

| Situasjon | Tid |
|---|---:|
| Varm kildeoversikt | 11,81 s |
| Pauset lesing av personlenker | 3,32 s |
| Samtidige ordinære skriv | 2,90 s |
| Samtidige bildeskriv | 2,47 s |
| Første bølge etter omstart | 3,99 s |
| Native biblioteksskanning | 3,75 s |

Alle 78 kontroller bestod, inkludert eier- og fremmedtilgang, tilbakekalling
og at de ordinære fliskallene fullførte før personlesingen ble sluppet.
Container `emby-j-home-e93a7efa1ed8` på port `63220`, alle tre volumene og
midlertidig fixture ble bekreftet fjernet. Den installerte test-DLL-en og
byggartefakten hadde samme SHA-256 før og etter kjøringen og ved omstart.

### Ny prøve på Lilflix

`d1a3f89` ble pushet til GitHub og DLL-en fra den isolerte prøven ble
installert på Lilflix, Emby 4.10.3.0. SHA-256 samsvarte etter oppstart,
og kildebarrieren og listekontrollen var aktive. Den verifiserte backupen
fra forrige forsøk ble beholdt. Det ble ikke tatt en ny backup.

For to ordinære kontoer svarte `HomeSections` og `Views` 200 på
0,70–2,15 s. Alle seks kall til `Items`, `Items` med `ParentId` og
`SectionItems` svarte 404 etter 30,09–30,35 s. Den planlagte
biblioteksskanningen rapporterte `Idle` ved prøvestart. Loggen viste
`InvalidDataException` i `scan`-fasen for `GetItems` og `GetSectionItems`.
Dermed er ventingen på kildeoversikten også påvist med personindeksen
flyttet ut av katalogjobben. Årsaken til at oversikten ikke ble klar
på Lilflix er fortsatt åpen.

Før tilbakeføring ble det bekreftet at det ikke var aktive private eiere,
tilknyttede private bibliotekrøtter eller native rader med private stier.
Test-DLL-en ble tatt ut, og Emby ble startet i tilstanden fra før testen.
Etterpå svarte `HomeSections`, `Views` og ordinære `Items` 200 for begge
kontoene på 88–330 ms. Begge `Items`-kallene returnerte 12 elementer.
Gjennom lilflix.no svarte alle tolv målte kall 200 på 127–364 ms. Det
omfattet også `Items` filtrert på `Playlist` og `BoxSet`, samt `Items`
med `ParentId` og `SectionItems` for én av kontoene.

### Mappeoppdateringer på en isolert kopi av Lilflix

Vi gjenskapte ventingen med DLL-en fra `d1a3f89` og katalogen fra den
eksisterende backupen. Når Emby endret en mappe, måtte pluginen sjekke
alle kildene på nytt fordi også underliggende stier kunne ha endret seg.
En ny mappeendring før jobben var ferdig gjorde resultatet ugyldig.
Listekallene nådde da grensen på 30 s uten en godkjent kildeoversikt.
Pluginen avviste kallene med 404 i `scan` før selve elementspørringen.
Den tidligere testen dekket enkeltskriv på video og bilder. Begge kan
håndteres uten å lese hele katalogen på nytt.

Loggen fra den mislykkede Lilflix-prøven viste 25 `GetChannelItems`-kall
mens den planlagte skanningen var inaktiv. Loggen identifiserer ikke
den konkrete skriveoperasjonen på hovedserveren. Testen under viser en
mekanisme som gjenskaper samme feil, tidsforløp og berørte ruter.

**Endring i pluginen.** Etter 500 ms uten en brukbar oversikt kan
listekall holde den vanlige leselåsen mens én felles bakgrunnsjobb lager
en stabil oversikt. Ekstra venting under lås er begrenset til 5 s per
forsøk innenfor den opprinnelige fristen. Ventingen kan avbrytes. Nye
lesere viker for skrivere i kø. Jobben kan fullføre en påbegynt kontroll
for lesere som allerede har låsen. Den forkaster også en ugyldig
kataloglesing før den bruker tid på å slå opp alle stier og foreldre.
Versjon, objekter, eierskap og rettigheter kontrolleres fortsatt før svar.
`Lists.SourceInventoryWaits` teller hvor ofte denne ventingen blir brukt.

**Testmiljø.** Egen Linux-container `emby-youtube-catalog-check-d1a3f89`,
Emby 4.10.3.0 med samme image som Lilflix, tre CPU-er, `--network none`,
kun intern port 8096. Katalogen i testinstansen hadde ca. 77 300 rader,
hvorav ca. 63 700 metadataposter. Den hadde ingen tilgang til mediefilene,
ekstern Google-trafikk eller skrivbare produksjonsmapper. En separat
testutvidelse kalte `ILibraryManager.UpdateItem` på en mappe med
`MetadataEdit` og ventet 300 ms mellom oppdateringene. SQL, HTTP,
kildeoversikt og tilgangskontroller kjørte i Emby med den målte DLL-en.

Hver runde målte 14 samtidige HTTP-kall fra to ordinære innloggede
kontoer. Begge hentet `HomeSections`, `Views`, ordinære `Items`, `Items`
med `ParentId`, `Playlist` og `BoxSet` hver for seg og innhold fra en
faktisk `latestmedia_`-seksjon. To innledende kall for å finne seksjonene
er utelatt. Tidene omfatter klienten i testmiljøet.

| DLL og situasjon | HTTP 200 | HTTP 404 | Lengste kall | Ekstra ventinger |
|---|---:|---:|---:|---:|
| `6D22E8DD2F0E`, mappeoppdateringer | 4 | 10 | 30,674 s | – |
| `6D22E8DD2F0E`, også aktiv bakgrunnsjobb | 4 | 10 | 30,790 s | – |
| `8357811BE034`, oppdateringer og jobb, runde 1 | 14 | 0 | 7,207 s | 10 |
| Samme, runde 2 | 14 | 0 | 5,921 s | 10 |
| Samme, runde 3 | 14 | 0 | 6,254 s | 10 |
| Varm katalog uten oppdateringer | 14 | 0 | 1,532 s | 0 |
| Etter omstart, oppdateringer og jobb | 14 | 0 | 6,022 s | 10 |

De seks ordinære kallene til elementer, foreldre og seksjoner returnerte
12 elementer hver i alle fem rundene med ny DLL. Etter omstart gikk
skrivetelleren fra 13 etter målingen til 34 før stopp. Ingen lesere,
skrivere eller ventende stod igjen. Testcontaineren og det midlertidige
dataområdet ble fjernet og kontrollert. Lilflix kjørte fortsatt uten
testpluginen. Ingen ny backup eller installasjon på hovedserveren.

### Regresjonstest med mappeoppdateringer

Kildegrunnlag `d1a3f89` med rettelsen i
`G:/git/.codex-worktrees/emby-lilflix-source-repro`. Bygg og mellomfiler
lå i hvert prosjekts egne `bin` og `obj` der. SHA-256 for den nye
produksjons-DLL-en var
`8357811BE0347D98071D5C2FC2FA768DE0BEABDA464FE08AFE4E1C5D883B6072`.
Hashen samsvarte ved installasjon i testmiljøene og ved avslutning.
På Windows bestod 53 av 53 kontroller i [komponenttesten](../PrivateInventory/Program.cs)
i tre kjøringer. Testen bruker en SDK-adapter. De sju nye kontrollene
simulerer en aktiv skrivebarriere og pauser biblioteklesingen. Én av tre
klienter avbryter mens en skriver står i kø. Den klienten slipper
leselåsen, de to andre får samme verifiserte oversikt, og skriveren får
fortsette før nye lesere. I en separat prøve med stanset lesing slapp
skriveren gjennom etter 5,006 s. Testdata ble bekreftet fjernet.

[Testskriptet](../J/Test-HomeInventory.py) bruker [testutvidelsen](../D/Closure/Fixture/InventoryLoad.cs)
til å oppdatere en mappe med 100 ms pause mellom skrivingene. Dette
skjer mens 21 samtidige kall henter innhold for to brukere i LinuxServer
Emby 4.10.3.0. Testen kontrollerer også at nye skriv slipper gjennom,
at en ny oversikt publiseres, og at eieren får riktig privat innhold.
Testmedier og personlenker er syntetiske.

```powershell
dotnet build verification/FollowUp/D/Closure/Fixture/Fixture.csproj -c Release
python -u verification/FollowUp/J/Test-HomeInventory.py --linuxserver-4103 --videos 13800 --people 1500
python -u verification/FollowUp/J/Test-HomeInventory.py --linuxserver-4103 --videos 13800 --people 63700
```

En mellomversjon (`7F786A32A6E1`, `emby-j-home-5dd4af950c6f`, port
`51160`) svarte 200 på alle fliskall, men overskred to relative
tidsgrenser ved omstart og ved skanning. Etter at jobben begynte å
forkaste ugyldige kataloglesinger tidligere, bestod alle 81 kontroller
med `8357811BE034` (`emby-j-home-7d0757dab022`, port `51695`).
Alle 111 fliskall svarte 200. De 21 kallene under mappeoppdateringer
tok samlet 7,44 s. 15 brukte den nye ventingen. Varm runde tok 1,81 s,
første runde etter omstart 2,67 s og runden under skanning 2,32 s.
Tilgang for eier, avvisning av fremmed bruker og tilbakekalling av
medier og personlenker bestod. Tidsgrensene var uendret.

**Større katalog.** Med 13 800 videoer og 63 700 personposter svarte
alle 111 fliskall 200 (`emby-j-home-2cb3c410ebfb`, port `52268`).
Under mappeoppdateringer tok de 21 kallene 11,401 s. 15 brukte den nye
ventingen. Både publisering av en ny oversikt og videre skriving ble
bekreftet. Tilgang og tilbakekalling bestod.

Testen som helhet feilet på ett tidsmål. Første lasting etter omstart tok
13,233 s mot en grense på 7,062 s. Tilsvarende varm runde tok 3,531 s.
Under skanning tok de 15 kallene 3,792 s. Tidsmålet er det høyeste av
dobbel varm tid og varm tid pluss to sekunder.

**Gjentatte omstarter.** I to separate kjøringer gjentok vi omstarten
fire ganger i samme syntetiske katalog. Den første omstarten kom rett
etter opprettelse av katalogen og samtidige mappeoppdateringer. Det var
ingen tilsvarende serie med endringer mellom de øvrige omstartene.
Testskriptet har nå `--restarts 4` for å gjenta målingen.

| Personposter | 1. omstart | 2. omstart | 3. omstart | 4. omstart | Tidsmål |
|---|---:|---:|---:|---:|---:|
| 1 500 | 3,256 s | 2,880 s | 2,919 s | 2,933 s | 3,617 s |
| 63 700 | 21,507 s | 3,498 s | 3,397 s | 4,034 s | 5,771 s |

Med 1 500 personposter (`emby-j-home-5a469bbf7389`, port `55201`,
`--skip-scan`) bestod alle 91 kontroller, med 141 fliskall som svarte 200.
Med 63 700 personposter (`emby-j-home-a612bfe2af4f`, port `55726`) svarte
alle 156 fliskall 200. Under mappeoppdateringene tok de 21 kallene
12,111 s. Alle tilgangs- og tilbakekallingskontroller bestod. Fire
tidsmål ble overskredet. I tillegg til første omstart gjaldt det
`HomeSections` for to brukere under ordinær skriving (4,113 mot 4,072 s),
én bruker under skanning (3,998 mot 3,504 s) og fliskall under skanning
(9,314 mot 5,771 s).

Ved den trege omstarten registrerte pluginen sju ekstra ventinger.
Et `HomeSections`-kall brukte 10,269 s frem til rotoversikten var klar
selv om den bare hadde fem rader. Et `GetItems`-kall brukte 3,589 s
frem til kildeoversikten var klar. Disse målingene gjelder forskjellige
kall og forklarer ikke hele tiden frem til siste svar. Det er fortsatt
åpent hvorfor første lasting kan ta så lang tid. Ingen av kjøringene
med den nye DLL-en gjenskapte 30-sekundersfeilen.

Etter at omstartsløkken ble lagt inn i skriptet, kjørte vi også
`--videos 13800 --people 1500 --restarts 2` med skanning
(`emby-j-home-950677529c39`, port `58539`). Alle 89 kontroller bestod.
De 126 fliskallene svarte 200. Totalt svarte 645 av 645 fliskall med
200 i de fem syntetiske kjøringene med `8357811BE034`. Begge kjøringene
med 63 700 personposter feilet på tid. Alle lokale testcontainere,
volumer og midlertidige servermapper ble bekreftet fjernet.

## Kanalmapper og filtre på Lilflix

29. desember 2026. Kode `0d77607`, Emby 4.10.3.0, DLL med SHA-256
`ADAD8DDFF91014325E891140527FBFC808CE6E1B5F664652A3479E25B599D3D1`.

På `65f823e` kunne en ny kanalmappe vises før Emby hadde lagret noen
videoer. Et vellykket `Items`-kall ga da null treff. Under innlesingen
fikk filterkall også 404, og proxyen svarte senere 504 på `Views` og
`HomeSections`. Kall med servernøkkel ble stående i flere minutter.

Emby oppdaterer kanalene etter tur. Pluginen utelater nå uferdige
YouTube-mapper fra resultatet før telling og sideinndeling. En lagret
video direkte i mappen eller under en video-, Shorts- eller Live-mappe
gjør kanalen synlig. Avgrensningen gjelder klientlister, slik at Emby
fortsatt kan finne og oppdatere alle kanalene. Filtrene kan lese
samtidig for samme bruker. Når alle personposter er utilgjengelige,
utelukker spørringen typen `Person` i stedet for å sende titusenvis av
person-ID-er til databasen. Eksplisitte typevalg håndteres separat.

### Isolerte prøver før installasjon

- Komponenttesten på Windows bestod 53 av 53 kontroller. Bygget ga
  ingen feil eller advarsler.
- [Kanaltesten](../J/Test-ChannelFolders.py) bestod 41 av 41 kontroller
  med to kontoer på LinuxServer Emby 4.10.3.0 (`emby-j-home-b82f3aa92c92`,
  port 59893). [Testadapteren](../D/Closure/Fixture/InventoryLoad.cs)
  opprettet mapper og videoer trinnvis i Emby. Testen sjekket direkte
  og grupperte videoer, tomme undermapper, antall, seks filtre og omstart.
- En isolert katalogkopi på Linux med 77 322 rader, uten tilkobling
  til produksjonsmedier eller Google, kjørte samme Emby-bilde som
  Lilflix (`emby-youtube-filters-check-65f823e`, intern port 8096).
  En testadapter oppdaterte en mappe med 300 ms pause. Forrige DLL
  `8357811BE034` ga seks vellykkede filtersvar i ro. Under skriving
  kom fem 404 etter ca. 31 s og klienten avbrøt det siste etter 115 s.
  Med `0d77607` svarte alle tolv filterkall i to runder 200 på 5,40 og
  4,49 s per runde. Skrivingen fortsatte. Åtte kall med servernøkkel ga
  200 og riktige treff og antall, også ved blandede ID-er, eksplisitte
  typevalg og forespørsler om bare utilgjengelige personer.
- [Forsidetesten](../J/Test-HomeInventory.py) med `--linuxserver-4103`
  brukte syntetiske data. Med 1 500 videoer og 1 000 personer
  (`emby-j-home-83468179ccd2`, port 59986) og 13 800 videoer og 1 500
  personer (`emby-j-home-bb827674122f`, port 60373) svarte alle 222
  fliskall 200. Tilgangskontrollene bestod. Begge kjøringene feilet på
  tre relative tidsmål hver. De 21 samtidige kallene under
  mappeoppdateringer tok henholdsvis 5,89 og 7,28 s.

Testcontainere, volumer og midlertidige serverdata ble fjernet og
oppryddingen kontrollert. Ingen isolert prøve brukte ekte Google.

### Kontroll gjennom lilflix.no

Etter én omstart ble DLL-hashen, uendret konfigurasjon og aktive
tilgangskontroller bekreftet. Det ble ikke tatt ny backup. På to
innloggede kontoer svarte alle 14 standardkall ved oppstart og alle 14
i neste runde 200. Settet omfattet `Views`, `HomeSections`, `Items`,
spillelister, samlinger, `ParentId` og `Sections/latestmedia_…/Items`.
`HomeSections` tok 0,98–1,08 s og `Views` 0,49–4,67 s. I andre runde
var `SourceInventoryBuilds` 58 og `SourceInventoryWaits` 117. Begge
feilfeltene for katalog og personlenker var tomme.

En separat prøve brukte fire lagrede `items`-rader fra `HomeSections`.
De tre med valgte `TagIds` svarte 200 med 7, 12 og 12 elementer.
Raden med `Monitor` satt og tomme ID-lister svarte 404 etter 2–3 s.
Loggen viser avvisning i `coverage`. Én senere serie på samme bygg
ga først 200 med to treff, så 404 to ganger på den samme raden.

Under kanaloppdateringen viste Emby 67 mapper med innhold og ingen
tomme. «3D Printing Nerd» ga 50 episoder. Alle seks filterkall på den
kanalen ga 200 etter 3,71–11,67 s. To tidligere kall på en annen
kanal ble avbrutt etter testklientens 18 s. `GetPrefixes` brukte
22 s i ett tilfelle. Ved en automatisk oppdatering brukte
`GetLatestMedia` 21 s, og serveren logget enkelte avbrutte forespørsler.
Alle 123 kanalene fikk innhold før administrator fjernet kanalene.
Etter oppryddingen var ingen kanalmapper igjen.

Byggene brukte egen worktree `emby-channel-filters-65f823e` med lokale
`bin`- og `obj`-mapper per prosjekt. Bygget og installert hash ble kontrollert.

## Ferdige rader fra andre utvidelser

29. desember 2026. Kode `1416f71`, Emby 4.10.3.0, DLL med SHA-256
`081CF82B2737E017D37A1F491547C14199139244127A1BD87E8DF315DF1EEAF0`.
En utvidelse kan besvare `GetSectionItems` direkte med en
`QueryResult<BaseItemDto>`. Uten en observert bibliotekspørring manglet
YouTube-pluginen bevis på at kilden var filtrert. Nå tar den en kopi
av hvert kort, kontrollerer ID-er, underliggende referanser og private
stier mot brukerens katalog og registrerer resultatet før den vanlige
sluttkontrollen. Ingen utvidelser er unntatt. Bare den verifiserte
siden teller når kilden selv leverer en ferdig side.

Den frakoblede katalogkopien med tredjepartsutvidelsene kunne ikke
hente den faktiske Requested-listen. Den returnerte null treff selv
uten YouTube-pluginen. Testcontaineren `emby-youtube-lucid-check-0d77607`
med intern port 8096, volumene og kopien ble fjernet og dette ble bekreftet.

[Den isolerte testen](../J/Test-SectionProvider.py) bruker en
[uavhengig leverandør](../D/Closure/Fixture/SectionProvider.cs) som
returnerer samme lagrede side til to brukere uten bibliotekskall.
Med koden fra `0d77607` fikk også eieren 404 (`0B616E7350FD`,
`emby-j-home-5e9d39fd1c73`, port 61571). En mellomversjon bestod
31 kontroller (`418E32E1C1C8`, `emby-j-home-11f28a9fd938`, port 61646).
På sluttbygget bestod alle 34 kontroller, inkludert offentlig og
virtuelt innhold, private treff, feil bruker-ID, GUID, privat filsti i
mediekilden, sletting og omstart (`emby-j-home-e7e2e0c31c91`, port
61770). [Kanaltesten](../J/Test-ChannelFolders.py) bestod 41 av 41
(`emby-j-home-79824213a8e3`, port 61872). LinuxServer-testene brukte
syntetiske medier uten Google. Alle containere og volumer ble bekreftet
fjernet. Windows-testene bestod 53 katalog- og 22 nyttelastkontroller.
Worktree `emby-lucid-0d77607` hadde separate `bin`- og `obj`-mapper per
prosjekt. Test-DLL-ene ble kontrollert før og etter kjøring.

På Lilflix ble den samme slutt-DLL-en bekreftet etter omstart.
Innstillingene var byteidentiske og eksisterende backup ble beholdt.
Tre kall til LucidCore Requested gjennom lilflix.no svarte alle 200 med
to treff, på 6,50, 0,70 og 0,63 s. Før oppdateringen svarte samme serie
200, 404 og 404. Alle 14 standardkall på to kontoer ga 200, med
`HomeSections` på 440–452 ms og `Views` på 194–452 ms. Etter at
administrator hadde fjernet kanalene, svarte mappen 200 med null treff
for begge kontoene. Lastetid med full kanalliste må måles separat.

## Forside under bibliotekskriving, 29. desember 2026

På `37cfb2d` gjorde hver native bibliotekskriving hele kildeoversikten
ugyldig. Neste listekall bygde den på nytt mens det holdt leselåsen.
Samtidige kall fra samme bruker ventet også på hverandres eierlås.

Bakgrunnsjobben bygger og validerer oversikten uten en leselås over
biblioteksskanningen. Native skriv med kjente, avgrensede element-ID-er
oppdaterer de berørte kildene. Operasjoner som kan endre avledede rader,
forfedre eller bibliotekstier utløser større gjenoppbygging. I mellomtiden
kan seksjonskall bruke en kontrollert oversikt med de berørte ID-ene
utelatt. Skrivegrensen sjekker fortsatt kildeversjon, publiseringsjournal
og innlogging før svar blir sendt.

`HomeSections` kan bruke en egen oversikt over bibliotekrøttene mens den
store oversikten bygges. Spesialkonfigurerte seksjoner får eksplisitte
referanser kontrollert individuelt. Samtidige forsidekall kan dele
eierens leselås, og en eiermutasjon får eksklusiv tilgang.

### Prøve med 40 000 videoer

Kandidaten med den avgrensede rotoversikten ble prøvd på isolert
LinuxServer Emby 4.10.3.0 med 40 000 ordinære videoer, 2 000
personposter og to private samlinger. Kilden var `37cfb2d` med lokale
endringer, bygget i `G:/git/.codex-worktrees/emby-A-home-verify`.
Stiene for bygg og mellomfiler lå under denne arbeidskopiens `bin`
og `obj` for hvert prosjekt. Produksjons-DLL-en hadde SHA-256
`10353B21C4B413CBD70AFE4370A101784E8434DC9FD788093033FBF2536DAB4A`.

| Situasjon | Seks kall fra én bruker | Tolv kall fra to brukere |
|---|---:|---:|
| Varm oversikt | 5,18 s | 1,76 s |
| Én ordinær skriving i sekundet | 1,06 s | 2,75 s |
| Embys biblioteksskanning | 1,62 s | 3,09 s |
| Første bølge etter omstart | | 2,81 s |

Kallene gikk til Embys native `HomeSections` og `SectionItems`. Alle
forsidekall svarte 200. Eierne fikk egne seksjoner og videoer, begge så
den ordinære videokilden, og fremmedtilgang ble avvist. Neste forside-
og videokall etter profilsletting bekreftet tilbakekalling. Testadapteren
opprettet ordinære Emby-rader og publiserte syntetiske medier gjennom
produksjonens publiseringsvei. Ingen Google-transport ble brukt.
[Testskript](../J/Test-HomeInventory.py)

Kjøringen brukte container `emby-j-home-e40f31448c41` på lokal port
`50638`. SHA-256 samsvarte før og etter kjøring og omstart. Container,
privat volum og midlertidig fixture ble bekreftet fjernet. Tallene
sammenlignes med den varme kontrollen i samme kjøring. Den opprinnelige
prøven med `37cfb2d`, 40 000 videoer og 60 000 personer målte 5,9 s
etter omstart, 2,9 s varm, 18 s ved én skriving i sekundet og 20–22 s
under skanning for seks samtidige kall. Tolv kall fra to brukere brukte 35 s under skanning,
og noen ga 404. Skrivekilden på Lilflix ble ikke undersøkt.

En foregående kandidat i `G:/git/.codex-worktrees/emby-A-home-latency`
bestod samme store prøve med 1,96 s under skriving og 2,78 s under
skanning for seks samtidige kall. SHA-256 var
`B103EB4A7CF4F0817F9096E1377AE8F1E766EB6AA7A269904C3131BA9FAC6FF4`.
Container `emby-j-home-c566afe9a7e9`, volum og fixture på port
`49849` ble fjernet. Den første varianten med bare en stor
bakgrunnsoversikt tidsavbrøt ved 40 000 videoer. Det førte til at
`HomeSections` fikk den avgrensede rotoversikten.

### Gjentakelse med 1 500 videoer

Samme valgte DLL bestod omstart, ordinære skriv, skanning og tilgang på
1 500 videoer og 1 000 personposter. Tolv kall fra to brukere tok
2,25 s på første bølge etter omstart og 2,82 s under skanning.
I foregående kjøring svarte alle tolv også 200 under skanning, men
bølgen tok 3,70 s mot målegrensen på 3,49 s. Prøven ble gjentatt med
samme grense. Container `emby-j-home-ca54eb314102` på port `55218`,
volum og fixture ble bekreftet fjernet, og DLL-hashen samsvarte etterpå.

Den valgte DLL-en bestod også 46 av 46 komponentkontroller for
kildeoversikt og tilgang. Komponentprøven `NextFive2/MetadataChecks`
feilet i «Visible owner metadata survives actual source/parent
resolution» både ved prøve av bakgrunnsrettelsen og på ren
`37cfb2d`.

## Historisk første undersøkelse

> Historisk første undersøkelse. Kapittel A er nå lukket innenfor dokumentert
> støtteomfang etter installasjon av F62C10A8 og bestått faktisk Lilflix-prøve.
> Se [gjeldende rapport og sluttbevis](Closure/REPORT.md).

Undersøkt 2026-10-14 på **isolert Windows Emby Server 4.10.1.0**, plugin
**2.0.10-alpha.1**. Produksjons-DLL SHA-256:
`AD5D3A3BC97308A085AD5BAB71911F54D25E2C37C7553E12FDA39DE449AEB0D8`.
Utgangspunkt: `e49dc06ec5edf4de3c966a4d49d9cb51419ecfe7`, med nye lokale
testfiler. Produksjonsmodulene er uendret. Lilflix og klientene er ikke endret.

**Konklusjon:** undersøkelsen påviser åpne P0-hull i Similar,
filmanbefalinger, metadatafamilier og spillelister. Dagens produksjonskontroller
er ikke full API-skjerming. Utvidet GetItems-paging og de fire undersøkte
tilbakekallingsgrensene fungerer innenfor prøvd scope. Kapittelets samlede
ferdigkrav er fortsatt ikke oppfylt; uverifiserte ruter og nye rettelser står
åpne i TODO. Avvikstallene i SUMMARY er testassertions, ikke antall sårbarheter.

## Testinngang og faktisk kode

`Run-A.ps1` bruker den eksisterende produksjons-/native-fixturens oppsett,
profilbinding, sletting, omstart og opprydding. To vanlige testkontoer har
`EnableAllFolders=true`, lest tilbake, og hver sin syntetiske native Movie
med privat binding til produksjonens `PersonalYouTubeNativeBindings`.
Den eksperimentelle privacy-guarden er eksplisitt deaktivert; produksjonens
service- og listekontroller må være installert før matrisen starter.

HTTP-kallene går til faktiske Emby-ruter. Binding av syntetiske native røtter
er en testadapter, og er ikke hele Google → buffer → publiseringskjeden.
Ingen Google-transport, yt-dlp, nøkler eller ekte privat innhold brukes.
`ApiAudit.cs` er bare kompilert inn i **PersonalChannelsFixture.dll**.
Den leser deklarerte ruter, servicemetoder, IL-hash og direkte kilde-/factory-
referanser, gir avgrenset readback av native userdata, og rydder bare
navngitte A-prøvespillelister innenfor fixturens `userplaylists`.

Privatløpet har både A og B privat. Offentligløpet lar A-roten være ubundet,
mens B fortsatt er privat. Begge kjører aktiv profil, lagret sletting av A
og faktisk serveromstart. Det offentlige innholdet består dermed av samme
native type og metadata som den private kontrollen. Dette er en vanlig
native offentlig bibliotekskontroll, ikke regresjon for alle medietyper.

## Rutekart og evidens

[ROUTES.csv](ROUTES.csv) inneholder alle **587 deklarerte ruter** i det
innlastede inventaret: rute/verb, faktisk DTO, identitetsfelt, servicemetode,
IL-hash, direkte native kildehenvisninger, returtype, factoryhenvisninger,
teststatus og evidensantall. Flere alternative HTTP-ruter deler samme DTO.
Manglende verb i RouteAttribute er merket ANY; det er ikke bevist at hvert
mulig HTTP-verb er registrert eller akseptert av serveren.

Dette er et deklarert inventar, ikke bevis for alle runtime-aliaser eller
hele transitive kilde-/skriverkjeder. «Prøvd» betyr den oppgitte matrisen,
ikke universal støtte. «Åpent hull: manglende rutebevis» er manglende bevis,
ikke påvist lekkasje. «Ikke relevant for A» flytter ikke andre kapitlers
ansvar og godkjenner ikke dem. Positive og negative innholdskontroller
forklares nedenfor; tomme svar regnes ikke som positiv innholdskontroll.

[SUMMARY.json](SUMMARY.json), [privat evidens](PRIVATE-EVIDENCE.json) og
[offentlig evidens](PUBLIC-EVIDENCE.json) er portable avlesninger. Rå, lokale
JSON-svar og full IL-inspeksjon ligger i ignorert `bin/`. Regenerering:

Begge sluttmatrisene fullførte **495 observasjoner**. Privatløpet har 121
og offentligløpet 127 mislykkede assertions, fordelt på de beskrevne hullene,
HTTP-/identitetsavvikene og manglende positive rating-kontrollene. Rutekartet
har 25 ruter med observerte avvik, 92 A-relevante ruter med manglende
rutebevis, 8 med avgrenset prøvd matrise og 462 utenfor A. De 84 eksplisitte
count/page-kontrollene i hvert løp bestod. Privatløpets native readback
bekrefter at alle tillatte egenmutasjoner beholdt de andre userdata-
tilstandene uendret.

```powershell
dotnet build verification/PersonalChannels/PersonalChannels.csproj -c Release --no-restore
powershell -NoProfile -File verification/FollowUp/A/Run-A.ps1
powershell -NoProfile -File verification/FollowUp/A/Run-A.ps1 -PublicSource
powershell -NoProfile -File verification/FollowUp/A/Run-Races.ps1
python verification/FollowUp/A/Build-RouteMap.py
```

Fixturen bruker den eksisterende isolerte porten 18096 og starter bare når
ingen Emby-prosess eller lytter på den porten er aktiv. Løpene er sekvensielle.
Delte fixture-journaler gjenbrukes bare etter verifisert opprydding.

## Påviste feil og minimale reproduksjoner

| Familie | Faktisk kontroll | Funn / status |
|---|---|---|
| Similar | `GET /Items/{ownVideo}/Similar?UserId={actualUser}` | Returnerer den andre kontoens private videotittel og ID. Det offentlige A-innholdet kan også returneres legitimt til B. |
| Alternative Similar | `/Movies`, `/Shows`, `/Trailers`, `/Albums`, `/Artists`, `/Games/{Id}/Similar` | Alle sju ruteformer bruker `Emby.Api.Library.GetSimilarItems` og returnerer samme fremmede native Movie i privatløpet. Ruteprefikset er ikke en medietypegaranti. |
| Filmanbefalinger | `GET /Movies/Recommendations?UserId={actualOrOther}` | Returnerer begge private videotitler/ID-er. Egne treff er positiv kontroll; fremmede treff er negativt moteksempel. |
| År | `GET /Years?UserId={actualOrOther}` | Begge kontoer får både 2001 og 2002, selv om hvert år bare finnes i én privat kilde. Offentlig A-år er legitimt for B. |
| Klassifisering | `GET /OfficialRatings?UserId=…` | Begge får `PrivateNativeRating_a` og `_b`. Dette er metadataoversikt, forskjellig fra brukerens like/rating-mutasjon. |
| Personer | `GET /Persons?UserId=…`, `/Persons/PrivateNativePerson_{a|b}?UserId=…` | Oversikt og direkte navn gir den andre kildens private personnavn/metadata. Eget navn returneres også. |
| Spillelisteoppretting | `POST /Playlists`, body med egen `UserId`, egen/fremmed/blandet `Ids` | Fremmede og blandede kilder aksepteres, og faktiske playlist-items gir fremmede titler/ID-er. |
| Spillelistetillegg | `POST /Playlists/{ownPlaylist}/Items?UserId={actual}&Ids={foreignVideo}` | Native tillegg aksepteres; etterfølgende `GET …/Items` viser fremmed video. Egen B-video gir positiv innholdskontroll. |

Similar-kallene øker verken service- eller query-tellerne for
`PersonalYouTubeItemListGate`. Faktisk handler er
`LibraryService.Get(GetSimilarItems)` med IL-hash
`0400230C308E1B7CAB29D8AEBE805809308502069BA78811E919219CB1D9C384`. Den bygger resultat via `GetSimilarItemsResult` etter
native itemoppslag. MovieRecommendations går gjennom
`MoviesService.Get(GetMovieRecommendations)` og
`GetRecommendationCategories`, med handlerhash
`DF0B862FB49E0DCACFEE281D84BACA421A975391EA3EA203F579BE84033A2ACE`.
Disse DTO-ene finnes ikke i produksjonslistens scope-tabell.

Metadata-/anbefalingsmoteksemplene består etter A-profilsletting og omstart:
ny serverutlevering skjer fortsatt gjennom de ubeskyttede familiene.
Spillelisteprøvene kjøres mens profilene er aktive, med faktisk native
tillegg og resultatreadback. Avledede spillelister etter profilsletting,
removal, innholdsracer og omstart har ennå ikke eget bevis.

Første egen A-spilleliste ble midlertidig lest som tom rett etter oppretting.
Den tomme responsen brukes ikke som positiv innholdskontroll. Fremmed tillegg,
blandet oppretting og B sin egen innholdsrespons ga reelle metadata.

## Fungerende og avgrensede kontroller

**GetItems:** begge native ruteformer (`Items` og `Users/{UserId}/Items`)
prøves med første/siste tilgjengelige side, side etter slutten, Limit=0,
SortName/descending, DateCreated/ascending, IsUnplayed, blandede batch-ID-er
og fremmed privat ParentId. Privat aktiv eier får eget treff/count=1;
batch-ID-er med begge kilder returnerer bare egen kilde; privat fremmed
ParentId gir tomt resultat/count=0. Limit=0 gir tom side med count=1.
Native side etter slutten gir count=0; dette må ikke feilaktig kreves lik
totalen fra en full side. Offentlig A og privat B prøves i samme matrise.
Dette er to kilder, ikke stor datamengde, alle filtre eller alle sorteringer.

**Favoritt, played-state og rating:** POST, DELETE og alternative
`/Delete`-POST former prøves med eget/fremmed element og eget/manipulert
UserId. Native userdata for begge kontoer og begge kilder leses før/etter.
Privat eier kan sette/nullstille egen favoritt/played-state; fremmed kilde og manipulert
UserId avvises uten endring av de fire tilstandene. `Likes`-DTO-en må
observeres gjennom faktisk native **Rating**; UserItemData har ikke et
Likes-medlem på denne builden. Tidlig testadapter antok Likes; den er rettet
til Rating før sluttevidensen. Likevel gir egen rating-set HTTP 200 uten
observerbar Rating-verdi i native readback. Rating-ruten har dermed
**manglende positivt mutasjonsbevis**, og godkjennes ikke som fungerende.
De to private rating-set-avvikene er ikke påvist personvernlekkasje.

Ved offentlig A-kilde aksepterer native mutasjoner også manipulert UserId.
Readback viser endring av den oppgitte andre kontoens favoritt/played-
tilstand. Produksjonsgaten lar offentlig innhold gå til native behandling.
Dette er et dokumentert identitets-/mutasjonsspørsmål for offentlig innhold,
ikke bevis på fremmed privat tilgang. Det krever eksplisitt kontraktvalg og
sammenligning med native baseline før en generell identitetsrettelse.

**Anonym:** Similar, anbefalinger, Years og Persons gir autentiseringsavslag.
Dette retter ikke lekkasjene mellom innloggede brukere. Refresh med kjent
privat ID aksepteres derimot med HTTP 200 fra også anonym forespørsel.
Handler-IL går til `QueueRefresh`; fullført metadata-/filendring er ikke
instrumentert. Status er åpen autentiserings-/bivirkningsundersøkelse, ikke
en påstand om bevist skade. UpdateItem-prøven med gyldig body avvises.

**Manglende positive innholdskontroller:** Artist/AlbumArtists/Prefixes og
MusicGenres er prøvd, men de syntetiske Movie-kildene gir ikke meningsfullt
positivt musikkinnhold. Person Credits gir ingen positiv credits-nyttelast.
`/Items/{personId}` gir 404 og brukes ikke som bevis for den egentlige
`/Users/{UserId}/Items/{Id}`-detaljruten. Disse er uttrykkelig uverifisert,
ikke godkjent ut fra tom respons. Øvrige navn-/ID-familier står i rutekartet.

## Samtidighet ved faktiske grenser

[RACE-EVIDENCE.json](RACE-EVIDENCE.json) dokumenterer fire nye sekvensielle
løp av eksisterende produksjonsprøver, alle Completed=true og exit 0:

| Grense | Observasjoner | Resultat |
|---|---:|---|
| Etter inventory, før native query | 41 | Sletting fullføres; oppdatert native query gir tomt autorisert svar/count=0. |
| Native task ferdig, før resultatwrapper | 42 | Tidligere resultat avvises med 404 etter sletting. |
| Faktisk `WriteToAsync`, før skriverkontroll | 42 | Tidligere resultat avvises med 404, uten privat innhold/entityheadere. |
| Etter skriverkontroll med eierlås | 44 | A-sletting venter; B-profilendring lykkes; godkjent A-svar skrives før sletting fullføres. Held=false/Waiting=0 etterpå. |

Pauser er timing-adaptere ved faktiske native metoder/tasks/writers, ikke
erstatning av HTTP-responsen. Query-/resultat-/skriverkontrollene er reell
produksjonskode. Prøvene omfatter ikke alle ubeskyttede nye familier,
favoritt-/rating-/played-mutasjoners I/O-racer, nye medlemmer eller alle
native metadata-/providerendringer. Request-scope alene godkjennes ikke.

Fixture-DLL for disse fire løpene hadde SHA-256
`EFB58F2EB800971C583B5E95DC1B87907ECF3ED2D1DC18998B82BFE99656797F`;
produksjons-DLL-en var den samme som oppgitt øverst. Sluttmatrisenes
fixturehash og source-commit er lagret separat i SUMMARY.

## Rettelsesforslag og avhengigheter

1. **A:** inkluder den verifiserte Similar-DTO-en i både kilde/listescope
   og frøreferansekontroll. Resultatfiltrering alene stopper ikke private
   frø, global telling/paging eller kildeendringer. Verifiser faktisk
   `GetSimilarItemsResult` og factory/skriver før allowlist utvides.
2. **A:** auditer anbefalingskategorienes samtlige kilder og eventuell
   cache før DTO/filtering integreres. Returnert kategori/etikett/teller
   kan lekke selv om videoarrayen filtreres.
3. **A:** bind Years, OfficialRatings og Persons til synlige autoriserte
   native kilder, inkludert shared/public metadata og direkte navn/ID.
   Indeks-ID-er trenger selvstendig kildeproveniens, slik Tags allerede har.
4. **A/E/F:** autoriser alle spillelistekilder før native oppretting/tillegg,
   bind avledede referanser til eier/generasjon, og prøv native persisted
   readback, removal, omstart og sletting. En spilleliste med privat kilde
   kan ikke uten videre behandles som offentlig bare fordi roten er ubundet.
5. **A/F:** avklar offentlig userdata-mutasjon med manipulert UserId og
   Refresh-autentisering. Ikke hev et observert 200 til bevist filendring.
6. **B/C/D/H:** bruk rutekartets faktiske DTO-er og kildehenvisninger, men
   ikke anta at A inventaret beviser Sync, asset/video-bytes eller klientstøtte.

Ingen allowlist eller produksjonshook er utvidet i denne undersøkelsen.
En rettelse må følges av positiv eier/offentlig kontroll, negativ fremmed/
slettet kontroll, telling/paging og de faktiske resultat-/skrivergrensene.

## Sluttopprydding og begrensninger

Begge sluttmatrisene har readback av slettede testbrukere og biblioteker,
fjernet testplugin/guard, slettede prøvefiler og fjernet profilmappe.
Prøvespillelister slettes native, etter kontroll av eksakte navn og sti
innenfor isolert `userplaylists`, og native oversikt leses tilbake.
Ingen A-spillelistemapper står igjen. Prosessstatus leses igjen etter at
stoppkallet har avsluttet: ServerStopped=true. Den eldre umiddelbare
native-cleanup-avlesningen med ServerStopped=false bevares som historikk;
SUMMARY og race-beviset inneholder den påfølgende sluttkontrollen.

Tidlige avbrutte spillelisteløp skyldtes API-sletteavslag og deretter en
feil antakelse om `playlists` versus faktisk `userplaylists`-sti. De brukes
ikke som komplette matriser. Alt deres syntetiske prøveinnhold ble ryddet
før de fullførte sluttløpene.

Bygg av plugin og fixture bestod uten feil/advarsler. Ingen tokens, API-
nøkler, mediefiler eller rå serverlogger er lagt til leveransen. Rute-/IL-
inventar og portable prøver inneholder syntetiske navn, ingen maskinlokale
mediestier. Full skjerming og kapittel A sin samlede støttegodkjenning
står fortsatt åpne.
