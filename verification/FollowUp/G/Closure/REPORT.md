# G – lukking av jobber, Google, videobuffer og lagringsgrenser

Utført 2026-12-26/27 på grenen `g-closure-20261226`, slått sammen med
ferdig D (`4cd35c2`). **Alle syv punkter er rettet og prøvd.**

## Bevis

| Prøve | Inngang | Resultat |
|---|---|---|
| [NATIVE-EVIDENCE.json](NATIVE-EVIDENCE.json) | Emby 4.10.1.0 i Linux-container, offentlige HTTP-ruter, uendret plugin og faktisk JobRuntime | 39 bestått |
| [WINDOWS-NATIVE-EVIDENCE.json](WINDOWS-NATIVE-EVIDENCE.json) | Emby 4.10.1.0 på Windows, samme plugin, ekte verktøy og nedlasting, syntetisk Google | 24 bestått |
| [WINDOWS-COMPONENT-EVIDENCE.json](WINDOWS-COMPONENT-EVIDENCE.json) | Produksjonsmodulene direkte, ekte FFmpeg, yt-dlp, Node og YouTube | 96 bestått |
| [LINUX-COMPONENT-EVIDENCE.json](LINUX-COMPONENT-EVIDENCE.json) | Samme pakke i Linux | 94 bestått |
| `FollowUp/I/Run-Browser.mjs` | Ekte brukerside i Edge, syntetisk transport | 75 bestått |
| `PersonalYouTubeStore` | Regresjon | 229 bestått |
| [WINDOWS-D-REFRESH.json](WINDOWS-D-REFRESH.json) | Ds egen prøve av hele oppdateringskjeden i Emby på Windows | 112 bestått |
| `FollowUp/F/StoreChecks.csproj` | Regresjon | 21 bestått |

Plugin-DLL i serverprøven, likt før og etter:
`0266684FEBBA202469976C84CC4337A434DBB065DEE6EC4B4FAE57B5AD48A002`.

I serverprøven er `www.googleapis.com` en syntetisk TLS-server. Nedlastingene er
ekte YouTube, unntatt i belastningsfasen, der en ferdig MP4 brukes.

## Hva som er rettet

1. **Katalog.** 30 s per forsøk for hele svaret, tre forsøk ved forbigående feil,
   15 min for hele katalogen, uten å holde serverens felles tur. Et svar som aldri
   slutter ga `YouTubeUnavailable` etter 95 s; en annen eier ble ferdig på 3 s.
2. **Verktøyprosesser.** Hele prosesstreet avsluttes ved avbrudd, tidsgrense og
   profilendring. Etter KILL av serveren fjernes gjenlevende verktøy ved start.
3. **Utvalg.** Duplikater, motstridende metadata og sider uten framdrift stopper
   ikke jobben. Kanaler deler plassene; små kanaler gir plass til andre.
4. **Validering.** FFmpeg leser hele filen før publisering: MP4, én H.264-video,
   eventuelt AAC-lyd. Faste feilkoder med egen norsk tekst. HTTP 403 på
   videodata, observert fra YouTube under prøvene, gir inntil to nye forsøk.
5. **Lagring.** Plass til både staging og native kopi reserveres. Disk som ble
   full etter 128 KiB av 65 MB native kopi ga `StorageFull` og ingen synlig video;
   neste lagring ryddet. Manglende volum gir `StorageUnavailable`, og samlingen
   kom uendret tilbake med volumet.
6. **Kø.** Én tur per nedlasting, i ankomstrekkefølge. 25 eiere med seks videoer
   var ferdige etter 31–193 s, eieren med 100 etter 234 s. Serverminnet gikk fra
   269 til høyst 310 MB. Høyst én ventende jobb per eier.
7. **Eierskap.** Sent svar for gammel nøkkel publiserte ingenting. Kvotefeil
   nådde bare egen eier. Aktive samlinger overlevde omstart uten Google-kall.
   Teksten til bruker og administrator forklarer kvote per prosjekt.

## Feil i G-koden som prøvene avdekket, nå rettet

- Reservasjonen opprettet `media` før første publisering, og journalen ville da
  avvist alle jobber på en ny installasjon.
- En `lock` skrevet direkte i en `try` med `or` i `catch`-filteret ble ikke
  sluppet etter unntak i Release-bygg (SDK 8.0.416, også med
  `DOTNET_JITMinOpts=1`). Jobber hang da på `Queued` når volumet manglet. Låsen
  har nå egen metode. Årsaken i verktøykjeden er ikke undersøkt.

## Begrensninger

- **Ekte Google er prøvd 2026-12-27 med to ulike nøkler** (`--real-google`, nøkler
  bare fra miljøet). To eiere leste samtidig 50 videoer hver, med egen eier og
  samling. En ugyldig nøkkel ga `YouTubeKeyRejected`. Prøven besto også på
  den sammenslåtte koden. Eieren har bekreftet at nøklene er fra samme prosjekt;
  Googles svar viser det ikke. Ekte oppbrukt kvote er ikke fremprovosert, bare simulert.
- **Oppstart på Windows krever mye virtuelt minne.** Med 10 GB ledig besto hele
  `Test-Windows.py`. Et [tidligere forsøk](WINDOWS-NATIVE-PARTIAL.txt) med rundt
  2–2,5 GB ledig stoppet ved en omstart med `OutOfMemoryException`, og 4 av 10
  målte starter ga feilen. Oppstart med pluginen reserverte 2,2–2,8 GB (cirka
  270 MB fysisk). Oppstart uten pluginen ble ikke målt. Testen krever 4 GB ledig.
- Full disk og manglende volum er prøvd i Linux-serveren, ikke i Windows-serveren.
- Serverprøven låser imagets egen `Emby.Dlna.dll`. Med den automatisk oppdaterte
  1.6.3.0 startet ikke den personlige arbeideren (`UnsupportedOutboundContract`).
- Imaget stopper hele containeren når serveren dør. KILL-prøven overstyrer dette
  for å etterligne Linux uten container.
- Én valgt video som ikke kan hentes, stopper fortsatt hele jobben.
- [Den tidligere G-testen](https://github.com/lilfire/Emby-Youtube-Plugin/tree/184ddab/verification/FollowUp/G) forutsatte feil som senere er rettet. Kjøring med dagens kode bruker [Closure](Program.cs).

## Sammenslåing med D

Begge endret `InitialRefresh`, `JobRuntime`, `Jobs`, `StorageBudget` og
`VideoBuffer`. Gs kø, budsjett og prosesskontroll er beholdt, med dette fra D:

- Avbrudd av en jobb kjøres utenfor den felles jobblåsen. Neste jobb for samme
  eier venter på det. En feilet statusskriving avslutter ikke lenger eierens kø.
- Ventegrensen på 30 s gjelder eierens lås og statuslåsen, men ikke Gs kø for tur,
  der en eier kan måtte vente lenger. Overskredet grense gir `StorageBusy` med
  egen norsk tekst.
- `DownloadCommand` er beholdt, og går gjennom `PersonalYouTubeToolProcess`.
- `CreatePreparingLibraryCancellable`, `ReadActiveCancellable` og
  `EnterCancellable` brukes der D brukte dem.

Av Ds serverprøver er bare oppdateringskjeden på Windows kjørt på nytt.

## Kjør på nytt

```
dotnet build Emby.YouTubePlugin.csproj -c Release
python verification/FollowUp/G/Closure/Test-Native.py --tools <mappe med Linux-verktøy>
```

Containere, volumer og nettverk er fjernet og lest tilbake som borte.
