# D1, D2, D6 og D7 – klienter og live-avspilling

Prøvene 27. desember 2026 brukte DLL `5BA6E405E8A481C5E1DA38F7EBEFE4F711602A13A9A28D2D4BD70420B9C00543`.
Avspillingsprøvene brukte tre isolerte servere og samme pluginfil.

## Klienter

VLC 3.0.24 via libVLC og Windows MediaPlayer 8.0.2225.52802 via WPF kjørte på Windows
mot private testservere. Avspillingen skjedde direkte fra hver Emby-server
uten mellomtjener. Begge klientene viste riktig farge, søkte fra under to
sekunder til fire sekunder og viste nye bilder etter søket. Ved avslag
krevde prøven både en avvist HTTP-forespørsel og en ny klientprosess
uten bilder, varighet eller fremdrift. VLC kan rapportere avsluttet ved 404.
`Ended` alene beviser derfor ingenting.

VLC spilte dessuten av dynamisk MPEG-4/AAC, VP8/Vorbis og adaptiv HLS
med H.264/AAC. For dynamiske strømmer målte vi faktisk visning over tid.
VLCs tidsfelt for slike strømmer var upålitelig. Søking er målt på
originalfilene. Fire konverterte HTTP-svar per kjøring ble også dekodet
med både serverens FFmpeg og uavhengig FFmpeg på verten, inkludert MP3 og
FLAC. Kildene er syntetiske med stille lydspor. Dette er ingen test av
hørbar lyd, fjernklienter over Internett eller spesifikke TV-apper.

| Isolert server | Bevis |
|---|---|
| Windows 4.10.1.0 | [87 kontroller](FINAL-WINDOWS-CLIENTS-20261227.json) |
| Linux 4.10.1.0 | [87 kontroller](FINAL-LINUX-CLIENTS-20261227.json) |
| Linux 4.10.0.40 | [87 kontroller](FINAL-LINUX-4100040-CLIENTS-20261227.json) |

VLC nådde slutten av tre sekssekundersklipp på hver server. Klienten viste 148 bilder fra TS og 150 fra hver av MP4-variantene med ett og to segmenter. Prøven kontrollerte startfil, alle mediesegmenter, avslag for andre identiteter og forsøk med de samme lenkene etter sletting. En uavhengig FFmpeg-kjøring dekodet den sammenhengende strømmen fra de mottatte bytene.

De tidlige kjøringene `player01`–`player04` er bevart som feilprøver.
Segmentet manglet autentisering ved avspilling via URL, og Emby leverte
en komprimert spilleliste til kode som forventet UTF-8. Det første
delgrepet ga komplett HTTP-kjede mens VLC fortsatt feilet. Begge feilene
var rettet i `player05` og `playerold05`.

Ved pålogging i URL får bare validerte, lokale HLS-lenker med samme
opprinnelse med seg den allerede oppgitte legitimasjonen. En slik URL må
behandles som en hemmelighet. Ikke del den eller logg spørringsstrengen.
En klient som bruker HTTP-header må sende den på hvert kall. Pluginen
overfører aldri headerens innhold til URL-en. Manglende eller motstridende
identitet, endret mål og tilbakekalt profil skal avvises. Private
spillelister behandles ukomprimert med `no-store, private`.

## Native provider og stopp

Alle tre serverne besto 185 kontroller hver. [Windows](FINAL-WINDOWS-PROVIDERS-20261227.json) · [Linux](FINAL-LINUX-PROVIDERS-20261227.json) · [Linux 4.10.0.40](FINAL-LINUX-4100040-PROVIDERS-20261227.json)
Et konkret testtillegg registrerte en filbasert provider i Embys native
register. Tilgang, registrering, åpning, lesing, konvertering og lukking
gikk gjennom reell server- og plugin-kode. Prøven omfatter filbaserte
publiserte originaler. Den gir ingen generell tillatelse for en vilkårlig
ekstern nettverkskilde.

Begge stoppmetodene DELETE og POST avsluttet den identifiserte
FFmpeg-prosessen for eier og vanlig bibliotek. Manglende, forfalskede og
kopierte velgere hos andre kunne ikke stoppe eierens prosess. Med en
aktiv koder og leseren stanset etter 65 536 byte tok sletting av profilen
7 ms på Windows, 17 ms på Linux 4.10.1.0 og 16 ms på Linux 4.10.0.40. Leserens mottatte prefiks var eksakt,
og resten ble brutt. B og vanlig bibliotek beholdt riktige byte. Alle ti
live-oppføringer ble ryddet per plattform. Tidene beskriver målingene,
ikke en garantert øvre grense.

En egen serie med 63 kontroller på hver server målte TCP-mottrykk ved to avbrudd med påfølgende nøyaktige range-svar, lukking og profilsletting. Hver prøve kontrollerte eierens mottatte prefiks og antall åpninger og lukkinger. [Windows](FINAL-WINDOWS-PROVIDERIO-20261227.json) · [Linux](FINAL-LINUX-PROVIDERIO-20261227.json) · [Linux 4.10.0.40](FINAL-LINUX-4100040-PROVIDERIO-20261227.json)

## Reproduksjon

Bygg kandidaten og D-fixturen. Bygg deretter
`dotnet build verification/FollowUp/D/Closure/WindowsPlayer/WindowsPlayer.csproj -c Release`.
Bruk `Run-Windows.ps1` eller `Run-Linux.ps1` med en ubrukt `-Suffix` og
`-Matrix clients` eller `-Matrix providers`. Den andre Linux-versjonen
velges med `-Image` og den låste referansen i `NativeVersions.py`.
`Record-Matrix.py --fixture <mappe> --output <ny-json-i-Closure>` validerer
kilder, DLL-er, kontrollsett, video- og livejournalene, opprydding og
mottatte mediefiler. Rådata ligger under arbeidsgrenens ignorerte
`bin/d`. Autentiseringsdata og serverlogger skal bli der.
