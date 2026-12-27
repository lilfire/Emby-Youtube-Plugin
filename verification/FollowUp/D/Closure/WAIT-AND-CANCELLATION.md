# D6. Venting, avbrudd og opprydding

Grensene nedenfor gjelder pluginens egne ventepunkter. En forespørsel kan passere flere punkter. Hver ventetid gjelder det aktuelle punktet. Ved utløp avvises ny adgang. En pågående operasjon i operativsystemet må returnere før pluginen kan kontrollere fristen igjen.

| Operasjon | Frist og avbrudd | Kontroll |
|---|---|---|
| Eierlås ved lagring, sletting og tilgang til originaler | Maksimalt 30 sekunder per opptak. HTTP-avbrudd avbryter køen. Profilendring får 503 `ProfileBusy` ved utløp. | `PersonalYouTubeTransferLease`, `PersonalYouTubeStore`, `PersonalYouTubeServiceReferenceGate` |
| Delt tilstand for profillagring, attest, journal og bindinger | Maksimalt 30 sekunder per monitoropptak. Med kanselleringssignal kontrolleres det minst ved hvert 50 ms ventesteg og etter opptak. Låsen slippes ved avbrudd. | `EnterMonitor`, `AdmissionChecks` |
| Oppstart av publisering og lagringsbudsjett | 30 sekunder per semafor med kanselleringssignal. Avbrudd etter opptak gir kapasiteten tilbake. En ny jobb venter på sin egen forgjenger i bakgrunnen. | `WaitForAdmission`, `PersonalYouTubeInitialRefresh`, `PersonalYouTubeStorageBudget`, `PersonalYouTubeJobs` |
| Endringer i native kilder og spillelister | Skriveren venter inntil 30 sekunder på lesere. Forespørsler om oppfriskning og opprettelse av spilleliste bruker gjenværende tid av 30 sekunder, med avbruddssjekk ved ventesteg på inntil 25 ms. | `PersonalYouTubeNativeSourceBarrier`, `PersonalYouTubeRefreshGate`, `PersonalYouTubePlaylistGate` |
| Opprettelse av avledede bilder og undertekster | 30 sekunder med forespørselens kanselleringssignal for produksjonslåsen. HLS-tekstkonvertering har 30 sekunder, deretter inntil 5 sekunder til å vente på prosessavslutning ved avbrudd. | `PersonalYouTubeAssetSourceGate`, `PersonalYouTubeHlsSubtitles` |
| Frysing, hashing og opprydding av mediefiler | 120 sekunder per budsjett. Kopiering og hashing sjekker frist og avbrudd rundt blokker på inntil 64 KiB. Opprydding har sitt eget budsjett. | `MediaBudget`, `PersonalYouTubeSyncInput`, `PersonalYouTubeSyncLedger` |
| Live-kilde, sluttføring av HTTP-kall og stopp | 30 sekunder for oppslag, vanlige servicekall, lukking og aktivt encoderstopp. Konverteringskall har 120 sekunder. En annen forespørsel som venter på samme adaptive HLS-koding har 30 sekunder. | `PersonalYouTubeLiveHttp`, `PersonalYouTubeLiveState`, `PersonalYouTubeEncodingStopGate`, `PersonalYouTubeFragmentedHls` |
| Native koding | Inntil 120 sekunder for ferdig koding med avbrudd og vanligvis 50 ms mellom kontroller. Før utlevering kontrolleres prosessresultat, ferdige filer, eier og attest. | `PersonalYouTubeLiveConversion`, `PersonalYouTubeHlsTransport` |
| Katalog og nedlasting | 30 sekunders HTTP-frist for katalogen. Nedlasteren har 15 minutters budsjett og kontrollerer profil og størrelse med inntil 250 ms mellom kontroller mens prosessen kjører. Avbrudd stopper prosesstreet og venter på avslutning. | `PersonalYouTubeCatalog`, `PersonalYouTubeVideoBuffer` |

## Aktiv overføring

Statisk video, lyd, nedlasting og live-lesere kontrollerer autorisasjon før og etter hver lesing på inntil 64 KiB. En endret profil, sesjon, enhet, legitimasjon, kilde eller generasjon kan stanse videre levering. Allerede godkjente byte i nettverksbuffere kan nå klienten etter tilbakekalling. Prøvene sammenligner hele det mottatte prefikset med riktig fil og kontrollerer lesegrensen. De måler faktisk TCP-mottrykk med ulesede svar, uten å pause leseren i pluginen.

En ferdig HLS-koding kan deles av flere forespørsler i samme autoriserte økt. Bare produsenten markerer produksjonen ferdig. Når en lease lukkes, mister den adgang med en gang. Ved tidsavbrudd i HTTP venter bakgrunnsoppryddingen på native avslutning og ferdig produksjon før filhåndtak frigjøres. En mislykket avslutning kan prøves igjen av oppryddingen. Dette skiller ventetid for klienten fra levetiden til en fil som en native prosess fortsatt bruker.

Oppryddingen registrerer karantene før flytting. Lange hashkontroller skjer uten den delte journalmonitoren. En ny kontroll etter opptak av monitoren hindrer at en tilbakekalt jobb blir aktiv igjen. En pågående bakgrunnsjobb kan vente på en tidligere jobb eller prosess uten egen tidsfrist for selve sammenkoblingen. Denne ventingen er utenfor HTTP-kallet.

## Målte kontroller

På Windows og Linux ble en ny profilendring satt i kø bak en reell eierlås. TCP-reset avbrøt køen etter henholdsvis 3,8 og 6,4 ms. Med åpen forbindelse kom 503 etter 30,012 og 30,006 sekunder. [Windows](FINAL-WINDOWS-OWNER-20261227.json) · [Linux](FINAL-LINUX-OWNER-20261227.json)

37 målrettede kontroller inkluderer reell venting på monitor og semafor, kansellert kopiering og sikker frigjøring. Lagringsprøven med 229 kontroller omfatter også en blokkert kanselleringsfunksjon mens B leser status. De to prøvene har 19 felles kontroller. [Opptak og avbrudd](FINAL-WINDOWS-ADMISSION-20261227.json) · [Lagring](FINAL-WINDOWS-STORE-20261227.json)

Belastningsprøven åpner to samtidige 64 MiB-svar per runde. Begge må ha egne aktive bindinger og en stabil leseposisjon. B leser sin egen fil og en ordinær fil og lagrer profilen. Prøven krever nye stabile posisjoner før avbrudd, tom eierkø og full opprydding før neste runde. Linux-broen kan ta imot flere byte i mellomtiden. Prøven registrerer alle tre posisjonene. Windows fullførte 53 runder på 305,049 sekunder og Linux 48 på 305,146 sekunder. Det gir 106 og 96 avbrutte overføringer. [Windows](FINAL-WINDOWS-PRESSURE-20261227.json) · [Linux](FINAL-LINUX-PRESSURE-20261227.json)

De fire konverterte transportene prøves med full dekoding, avbrudd og egne slettinger mens klienten holder tilbake lesing. Ved sletting sammenlignes prefikset med den bevarte, attesterte fullfilen. Grensen er observert leseposisjon pluss én blokk på 65 536 byte. [Windows](FINAL-WINDOWS-DERIVED-20261227.json) · [Linux](FINAL-LINUX-DERIVED-20261227.json)
