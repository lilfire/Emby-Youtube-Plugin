# D1, D2, D6 og D7 – klienter og live-avspilling

Prøvene 27. desember 2026 brukte DLL `6CFF024EB6A34F64C1724ECE6C9B6BC96274E2ACADA7819299363E9D0CAA0E31`.
En ny sluttkandidat må prøves på nytt. Produksjonsserveren inngår ikke.

## Klienter

VLC 3.0.24 via libVLC og Windows MediaPlayer via WPF kjørte på Windows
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
| Windows 4.10.1.0 | [45 kontroller](GOAL-WINDOWS-CLIENTS-20261227.json) |
| Linux 4.10.1.0 | [45 kontroller](GOAL-LINUX-CLIENTS-20261227.json) |
| Linux 4.10.0.40 | [45 kontroller](GOAL-LINUX-4100040-CLIENTS-20261227.json) |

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

[Windows](GOAL-WINDOWS-PROVIDERS-20261227.json) og
[Linux](GOAL-LINUX-PROVIDERS-20261227.json) besto hver 185 kontroller.
Et konkret testtillegg registrerte en filbasert provider i Embys native
register. Tilgang, registrering, åpning, lesing, konvertering og lukking
gikk gjennom reell server- og plugin-kode. Prøven omfatter filbaserte
publiserte originaler. Den gir ingen generell tillatelse for en vilkårlig
ekstern nettverkskilde.

Begge stoppmetodene DELETE og POST avsluttet den identifiserte
FFmpeg-prosessen for eier og vanlig bibliotek. Manglende, forfalskede og
kopierte velgere hos andre kunne ikke stoppe eierens prosess. Med en
aktiv koder og leseren stanset etter 65 536 byte tok sletting av profilen
6 ms på Windows og 23 ms på Linux. Leserens mottatte prefiks var eksakt,
og resten ble brutt. B og vanlig bibliotek beholdt riktige byte. Alle ti
live-oppføringer ble ryddet per plattform. Tidene beskriver målingene,
ikke en garantert øvre grense.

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
