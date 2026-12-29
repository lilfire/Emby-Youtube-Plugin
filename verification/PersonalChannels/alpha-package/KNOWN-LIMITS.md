# Avgrensninger for lukket alfa

- J dekker isolerte prøver på x64 med Emby 4.10.1.0 på Windows og Linux
  og 4.10.3.0 i LinuxServer på Linux. En annen serverbinær med samme
  versjonsnummer kan ha en annen kontrakt. Fysisk ARM64, macOS, andre
  libc-varianter og egen Windows-tjenestekonto inngår ikke.
- Aktuell avspilling åpner YouTube hos klienten. Den personlige listen
  gir ingen lokal videokopi, global indeksering, offline Sync eller garanti
  om at alle klienter kan spille av videoen. Nettleserprøven bruker
  simulert katalog og stopper ved kallet til YouTube-spilleren.
- Eldre biblioteker kan finnes etter en oppgradering. En konflikt på
  den verifiserte tjenestemetoden kan gi HTTP 404 også for ordinære kall.
  Hold serveren isolert, fjern konflikten og kontroller en ren omstart.
  Serverkontoen, administrator og øvrige utvidelser må være betrodd.
  Dersom selve kontrollen mangler, kan ikke pluginen garantere karantene.
- En tilbakekalling gjelder videre levering fra serveren. Kopier som
  klienten allerede har lastet ned og eksterne YouTube-lenker blir ikke
  slettet. Tilbakeføring til en eldre DLL med svakere kontroller støttes
  ikke. Se INSTALL.md om gjenoppretting med separat historikk.
- En tom YouTube-mappe kan svare sent med enkelte tilgangsbegrensninger.
  Enkeltkall kan bli avvist mens serveren gjenoppretter tilgangskontroller.
  Resultater fra en isolert prøve gjelder den prøvde pakken og konfigurasjonen.
