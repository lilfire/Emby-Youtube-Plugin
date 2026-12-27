# Native innganger for private medier

Sluttprøvene dekker alle 38 deklarerte par på hver server. Av de 38 er 36 prøvd i rutematrisen og to under aktiv FFmpeg-koding. Rutematrisen har 1 174 kontroller på Windows og 1 167 på hver Linux-versjon. [Windows](FINAL-WINDOWS-ROUTES-20261227.json) · [Linux](FINAL-LINUX-ROUTES-20261227.json) · [Linux 4.10.0.40](FINAL-LINUX-4100040-ROUTES-20261227.json)
Rutekartet bygger på [de 38 deklarasjonene](../ROUTES.csv) og sender
forespørsler mot isolerte Emby-servere. `NativeRoutes.py` leser selve
deklarasjonene og krever likhet med mengden prøvde rute- og metodepar,
med unntak av de to stoppmetodene som krever aktive kodere.
`NativeProviders.py` prøver disse metodene med faktisk FFmpeg.
`Record-Matrix.py` leser opptakene, beregner hasher på nytt, kontrollerer
plattform og opprydding og kjører en separat dekoding med `ffmpeg -xerror`.

| Inngang | Positiv kontroll | Tilgang og tilbakekalling |
|---|---|---|
| Videos og Audio, stream med og uten container, original og original.mp4 | Numerisk ID og GUID, GET har alle publiserte bytes, deklarert HEAD har korrekt lengde og tom kropp | Annen konto, anonym, servernøkkel, uriktige bruker- og enhetsopplysninger, feil mediekilde og gammel generasjon |
| PlaybackInfo og Download | GET og POST gir riktig mediekilde, som brukes videre til eieravspilling. Nedlasting gir publiserte bytes | Ingen ny kilde eller private headere ved avslag |
| Items/File | Registrert original og faktiske stialiaser, inkludert egen lokal forespørsel i Linux-containeren. Siste 128 bytes må stemme | Samme identitetskontroll som statisk transport, i tillegg til serverens lokale begrensning |
| Universal audio | Begge URL-former gir dekodbar MP3 og korrekt HEAD | Underliggende medie-ID må være gyldig og tilhøre eier |
| Adaptive og eldre HLS, video og lyd | Begge containerne TS og fragmentert MP4. Hver komplett strøm dekodes. Video har H.264 og AAC, lyd har AAC. Parallelle forespørsler i omvendt rekkefølge sammenlignes med etterfølgende lesing | Private referanser kontrolleres på hvert nivå. Endret spørring og manglende referanse avvises også for eier |
| Undertekster og live-undertekster | Innkapslet mov_text blir WebVTT med begge kontrolltekstene. HEAD har samme lengde som GET og ingen kropp | Ikke-undertekstspor og ubundet avspillingsøkt avvises |
| ActiveEncodings DELETE og ActiveEncodings/Delete POST | Eier stopper egen aktiv jobb med observert prosessavslutning | Fremmede og ugyldige stopp kontrolleres mens den riktige jobben kjører |

## Kontrollpunkt 27. desember 2026

Kandidat `81D97B5E59BBE4BA64D638663421209489EF7BD5F2DF5B98153507AB0CB7E1E7`
ga [1 174 kontroller på Windows](GOAL-WINDOWS-ROUTES-20261227.json) og
[1 167 på Linux](GOAL-LINUX-ROUTES-20261227.json) med Emby 4.10.1.0.
Linux har en ekstra kontroll av avslag utenfra på den lokale filruten.
På Windows prøves også utvidet sti. Korte 8.3-navn prøves når volumet
faktisk returnerer en annen sti.

To tidligere forsøk i de lokale mappene med endelsene `routes01` og
`routes02` beholdes separat. Første forsøk viste at native DTO kunne
ignorere innsendt UserId og at HEAD sendte tekstbytes. I andre forsøk
fullførte den ordinære Windows-dekoderen, men streng dekoding avslørte
brudd i TS-strømmen. På Linux sviktet også enkelte segmenter. Samme
adaptive spilleliste deler nå én ferdig, attestert koding. Alle segmenter
kontrolleres mot den aktuelle økten før nye lesere åpnes.

Sluttprøven bruker samme DLL i rutekart, stoppmetoder og klientprøver. For hvert rute- og metodepar viser kartet indeksene i resultatfilens Observations, med første rad på indeks 0. [Rutekart](FINAL-ROUTES-MAP-20261227.json)
