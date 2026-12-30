# Android TV og avspilling gjennom Emby

Undersøkt 29. desember 2026 med Emby Server 4.10.3.0 på Linux og samme
plugin som på Lilflix. DLL-en hadde SHA-256
`AC09B0105D054DF3A06F808D9281E01480DCD0E2DA0124AC472EB1FA92B5C041`.

## Hva er flaskehalsen?

Ved avspilling på stue-TV-en åpnet Emby AndroidTv 2.5.14g
`YTPlayerActivity`. Den vanlige avspilleren ble frigitt etter omtrent ett
sekund. I fem målinger fra 21.18.39 til 21.19.06 var under én prosent av
TV-ens prosessorkapasitet ledig. WebView sto for 42–63 prosent av samlet
kapasitet. Android registrerte ingen tom lydkø. Dette tyder på at lokal
belastning bidro til hakkingen. Loggen viser ikke YouTube-spillerens
bufferinnhold eller hvilken videodekoder den brukte.

## To separate forsøk

1. **MP4 gjennom Emby.** Den isolerte serveren brukte den gamle
   publiseringsrutinen, en simulert katalog og en åtte sekunder lang
   syntetisk video. En HTTP-klient med AndroidTv-profil fikk H.264 og AAC
   uten omkoding. FFmpeg dekodet hele svaret. Serveren støttet byteområder
   og avviste en annen bruker og anonyme forespørsler.
2. **Tidlig start med HLS.** I en separat container uten nettverk leste
   serverens FFmpeg en ti sekunders 1080p-prøve i sanntid. Den pakket om
   lyd og bilde uten omkoding. Første segment var ferdig dekodet etter
   2,19 sekunder. Hele spillelisten med fem segmenter var dekodet etter
   10,60 sekunder. Kilden hadde nøkkelbilder hvert andre sekund. Andre
   intervaller kan gi lengre ventetid. Dette måler lokal behandling.

Forsøkene dekker hverken en ekte YouTube-strøm gjennom Emby eller
avspilling på fysisk TV med denne løsningen. Ingen produksjonsendringer.

## Samme TV-spiller for felleskanaler og personlige kanaler

Servervalget `PersonalYouTubeTvHls` er av som standard og leses ved
oppstart. Når det er på, gjelder det alle brukeres Emby-apper for
Android TV, LG/webOS og Fire TV. Klientnavnet avgjør avspillingsformatet.
Begge kanaltypene bruker samme HLS-kilde i liste, kø, detaljside og
PlaybackInfo. TV-tjenesten starter med den personlige alfafunksjonen.
Fellesvideoer krever ingen personlig profil. Pluginen kontrollerer at
videoen tilhører YouTube-kanalen i Emby og at brukeren kan se den.
Personlige videoer krever en gyldig profil. Nettleser og mobil beholder
YouTube-lenken.

Med valget på og gyldige verktøystier bruker serveren yt-dlp og Node
først når spilleren ber om hovedspillelisten. Bare video-ID fra den
godkjente katalogen brukes. Serveren godtar to HTTPS-adresser under
googlevideo.com, uten omdirigering. Den leser MP4-indeksene, lager
HLS-spillelister og henter hvert etterspurt byteområde i minnet. Den
lagrer ingen videofil og omkoder hverken bilde eller lyd.

- Testversjonen krever H.264 opptil 720p og AAC med separate MP4-indekser.
  Den gir ingen adaptiv kvalitetsveksling. Direktesendinger og videoer
  over fem timer er utenfor forsøket. Utløpte eller avviste kildeadresser
  krever ny oppstart av videoen.
- Avspillingen er bundet til bruker, Emby-innlogging og video. Personlige
  videoer er også bundet til profilversjonen. Etter fem minutters
  inaktivitet utløper økten. HLS-lenkene
  bruker klientens Emby-legitimasjon som spørringsparameter. De må
  behandles som hemmelige, brukes over HTTPS og utelates fra logger.
- På Lilflix ga en separat måling av den aktuelle videoen 630 bildedeler
  og 327 lyddeler. Fire forespørsler om bildedeler fra begynnelsen og
  midten tok 0,07–1,01 sekund hver for 5,4–6,3 sekunder bilde. Dette
  inkluderer ikke oppslag av adressene, TV-ens nettverk eller dekoding.
- Testen med Emby 4.10.3.0 bruker en simulert katalog og resolver,
  genererte indekserte MP4-spor, en HTTP-klient med AndroidTv-profil og
  FFmpeg til dekoding. Den kjører ikke Android-appens grensesnitt.
- Etter installasjonen på Lilflix 29. desember kontrollerte vi at bare
  de to testinnstillingene var endret. For samme video svarte serveren
  med HTTP 200 på hovedspillelisten etter 4,61 sekunder. Spillelistene
  for H.264 og AAC inneholdt henholdsvis 630 og 327 deler. Målingen
  dekker ikke avspilling på TV-en.

### Krasj ved valg av video

På stue-TV-en krasjet Emby AndroidTv 2.5.14g kl. 21.53.26 og 21.54.28
i `MediaSelectorBar.getOptionStrings` på linje 124. Appen kaller
`String.replace` på `MediaStream.DisplayTitle` når den bygger sporvelgeren.
Begge spor manglet feltet i svaret fra Lilflix. Den oppdaterte kilden
angir H.264 og AAC som visningsnavn og velger lydspor 1 som standard.
Testen kontrollerer feltene i liste, detaljvisning, kø og PlaybackInfo.
Brukeren bekreftet jevn avspilling på stue-TV-en etter rettelsen.

### Flere TV-er og brukere

Den isolerte testen sender forespørsler fra to Android TV-innlogginger
for samme bruker og en LG-innlogging for en annen bruker. Alle tre får
uavhengige spillelister. Stopp på én TV påvirker ingen av de andre.
Ved sletting av den første profilen mister begge Android TV-ene
tilgangen mens LG-økten fortsatt virker. Testen sjekker også klientnavn
for webOS og Fire TV. Fysisk avspilling på disse plattformene er
ikke verifisert.

## Personlige kanalbilder på Android TV

29. desember 2026 registrerte Lilflix 23 svar med HTTP 404 på
stue-TV-ens forespørsler om de to personlige kanalbildene. TV-en sendte
tilbake `ImageTags.Primary` i parameteren `Tag`. Pluginen bruker nå
dette feltet til en signert kode som bare gjelder ett primærbilde,
samme nettverksadresse og samme profilversjon. Koden varer i 20–30
minutter. Serveren sjekker fortsatt den opprinnelige Emby-innloggingen
og brukerens tilgang. Behandle bildelenker som private. Nettleseren
bruker fortsatt informasjonskapselen sin.

DLL-en fra bildetesten har SHA-256
`759801D9711E78202307E4E31B073B77CAD58F751ACF07D42178539D656BBF1E`.
De isolerte testene med Emby 4.10.3.0 besto 65 kontroller i
`Test-Remote.py --linuxserver-4103 --web` og 59 i
`Test-AndroidTvHls.py --linuxserver-4103`. På Lilflix ble kanalene
lest med en AndroidTv-økt og bildene hentet separat uten informasjonskapsler
eller Emby-hoder. Begge kanalbilder gikk fra 404 til JPEG med HTTP 200.
Et videobilde per kanal ga også 200. Bare element-ID ga fremdeles 404.
Konfigurasjonen var uendret. Prøven dekker serverens svar, ikke
visuell kontroll av de nye bildene på TV-en.

## Avspillingsstatus i Emby

I AndroidTv 2.5.03g og 2.5.14g åpner `PlaybackController.startItem`
`YTPlayerActivity` når mediekilden inneholder `youtube.com`. Den ordinære
spilleren avsluttes og stopper rapporteringen. YouTube-spilleren følger
posisjonen lokalt. Den sender ingen egne meldinger om start, pause eller
stopp til Emby. En kortvarig startmelding fra den ordinære spilleren
kan forekomme.

Med HLS går begge kanaltypene gjennom den ordinære spilleren.
Fellesvideoen finnes i Embys bibliotek. For en personlig video kan
Emby motta både posisjon og pause uten å sette `NowPlayingItem` fordi
ID-en bare finnes i pluginens katalog. Etter kontroll av innlogging,
profilversjon, video og avspillingsøkt legger pluginen ved et
videoelement kalt «YouTube» i start- og fremdriftsmeldingene.
Det inneholder ingen personlig tittel, kanalnavn eller strømadresse.

`Test-AndroidTvHls.py` sender start, pause, fortsett og stopp fra en
HTTP-klient og kontrollerer `NowPlayingItem` og `PlayState.IsPaused`
i serverens øktliste for begge kanaltypene. Henting av spillelisten
alene utløser ingen simulert avspilling. Testen dekker ikke om en
fysisk TV sender meldingene eller om Home Assistant reagerer på dem.

29. desember 2026 besto det lokale bygget med SHA-256
`194F7A15E780AA781942B1F745CBF25326C27AD2B2DC20942DCF8405A3AEC74D`
89 kontroller i `Test-AndroidTvHls.py --linuxserver-4103` og 72 i
`Test-Remote.py --linuxserver-4103 --web`. FFmpeg dekodet lyd og bilde
for begge kanaltypene. Fellesvideoen kunne fremdeles spilles av etter
at brukeren slettet den personlige profilen. Testen brukte Emby 4.10.3.0
i Docker og simulerte mediekilder.

### Studiooppføringer og Home Assistant

På Lilflix meldte Raspberry Pi 5 fremdrift hvert tiende sekund for
en fellesvideo. Administratoren så avspillingen, men servernøklene til
Home Assistant fikk HTTP 200 uten økten. Videoen inneholdt en
studiooppføring. En servernøkkel har ingen bruker som kan gi innsyn
i studioindeksen. Filteret fjernet derfor hele økten.

Med en studiooppføring i testvideoen feilet den opprinnelige testen
av øktmeldinger over WebSocket. Filteret fjerner nå hele studiolisten
hvis mottakeren mangler tilgang til en oppføring. Begrensninger på
selve videoen eller køen skjuler fremdeles hele økten.

Bygget med SHA-256
`F5EA45F77A244714B48EEEEE476934DDED2C95E5CCF971413EA9CB8293F26694`
besto 91 kontroller i `Test-AndroidTvHls.py --linuxserver-4103` og 26 i
`verification/FollowUp/B/Outbound`. WebSocket-testen bruker samme
meldingsformat som EMBi 1.2.4 og en testklient med innlogging i
HTTP-hodet. Den trenger Python-pakken `websockets` med synkron klient.

Etter installasjonen på Lilflix 29. desember var konfigurasjonen
uendret. Alle tre HA-tilkoblingene fikk samme aktive Raspberry Pi-økt
som administratoren. Home Assistant registrerte `playing` kl. 23.47.59
og avbrøt nedtellingen for å slå av TV-en. Den gamle avspillingen sendte
stopp kl. 23.48.15 og HA registrerte `idle`. En omstart av Emby bryter
eksisterende HLS-økter fordi de ligger i minnet.

## Eldre videoer i felleskanaler med HLS avslått

AndroidTv 2.5.14g startet `YTPlayerActivity` ved valg av en video i en
felleskanal. Lilflix leverte en ren YouTube-lenke i PlaybackInfo. I
videolisten, køen og detaljsvaret hadde både `Path` og mediekilden fortsatt
`&playsinline=1&enablejsapi=1` etter video-ID-en. Disse feltene var
lagret før pluginen endret lenkene for nyopprettede videoer.

Pluginen kontrollerer at videoen har samsvarende YouTube-ID, ekstern ID
og lenke før den tilpasser svaret til Android TV. For detaljsiden må
tilpasningen skje før Emby serialiserer svaret. Mediekildene kopieres
slik at nettleseren beholder den opprinnelige lenken. Det gjøres ingen
endringer i biblioteket eller i avspillingshistorikken. Felleskanalene
bruker fremdeles YouTube-spilleren.

Med DLL-en `7BBB535202DAD85AF9AA2CFACCA1CAB64C6952CE8A742544F24A56AD182C519A`
besto 72 kontroller i `Test-Remote.py --linuxserver-4103 --web` og 59 i
`Test-AndroidTvHls.py --linuxserver-4103`. En lagret testvideo med de
gamle parameterne kontrolleres i liste, kø, detalj og PlaybackInfo
(GET og POST) og leses på nytt med en annen klient etter TV-kallene.

Etter installasjon på Lilflix 29. desember 2026 fikk den samme
AndroidTv-økten på Raspberry Pi 5 ren lenke i alle fire svarene for
den aktuelle videoen. Ingen aktive avspillinger ved omstart.
Konfigurasjonen var uendret. TV-en var av ved etterkontrollen, så
avspilling på skjermen er ikke bekreftet.

## Bakgrunn og vilkår

- [Katalogen med standardinnstillinger](../../../src/Emby/Discovery/PersonalYouTubeItemListGate.Remote.cs)
  sender en YouTube-lenke. AndroidTv velger da den innebygde nettspilleren.
  For å bruke Emby må både elementet og avspillingssvaret vise til en
  faktisk mediekilde gjennom serveren.
- [Den gamle rutinen](../../../src/Personal/Legacy/PersonalYouTubeInitialRefresh.cs) henter
  hele utvalget og publiserer det som et lokalt bibliotek. På Lilflix er de
  gamle grensene to videoer og 256 MiB per video. En lang video kan dermed
  falle utenfor allerede før avspilling.
- Den [eksisterende HLS-koden](../../../src/Emby/Transport/PersonalYouTubeHlsTransport.cs)
  krever en verifisert originalfil. For direkte levering av segmenter må
  serveren i stedet knytte kilden til en godkjent bruker, enhet, økt,
  video og gjeldende katalogversjon. Kontroller tilgang ved hvert segment,
  begrens mellomlagringen og stopp arbeidet når økten avsluttes. Test også
  spoling, avbrudd og tilbakekalling mens videoen spiller.
- [YouTube Data API](https://developers.google.com/youtube/data/reference/rest/v3/videos)
  gir ingen generell avspillingsadresse til en MP4- eller HLS-strøm.
  [YouTubes utviklervilkår](https://developers.google.com/youtube/terms/developer-policies)
  begrenser henting med andre verktøy og krever skriftlig forhåndsgodkjenning
  for nedlasting og mellomlagring. Den tidligere bruken av yt-dlp i
  testmiljøet dokumenterer ingen slik godkjenning. Avklar tillatelse fra
  YouTube før bruk av den alternative avspillingen med YouTube API.

## Gjenta lokalt

Bruk det eksisterende isolerte testoppsettet for J med Docker-bildet
festet i NativeVersions.py, testkontoer, FFmpeg, FFprobe og lokale
medieverktøy. Den andre kommandoen med Python trenger bare Docker-bildet
og testskriptene.

```powershell
dotnet build verification/FollowUp/D/Closure/Fixture/Fixture.csproj -c Release
python verification/FollowUp/J/Test-AndroidTvNative.py --linuxserver-4103
python verification/FollowUp/J/Test-AndroidTvNative.py --linuxserver-4103 --segments
python verification/FollowUp/J/Test-AndroidTvHls.py --linuxserver-4103
python verification/FollowUp/J/Test-Remote.py --linuxserver-4103 --web
```
