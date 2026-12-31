# Begrensninger i 1.0.0-preview.2

- Bruk testkontoer på en isolert server. Kontroller kombinasjonen av
  Emby-bygg, operativsystem, klient og utvidelser før bruk. To serverbygg
  med samme versjonsnummer kan ha ulike interne grensesnitt.
- Personlige lister lagrer metadata. Videoene spilles av hos YouTube.
  Klientstøtte varierer. Frakoblet avspilling via Sync støttes ikke.
- Google-innlogging aktiverer eksperimentell historikksynk via udokumenterte
  YouTube-grensesnitt. Avspilling kan påvirke anbefalinger og seerhistorikk.
  «Usett» på én video i en personlig kanal ber YouTube fjerne den fra
  seerhistorikken. Markering av hele kanaler gjelder bare i Emby.
- Serverkontoen, administratorer og øvrige utvidelser må være betrodd.
  Konflikter mellom utvidelser kan gi HTTP 404 også for ordinære kall.
  Følg kontrollene i INSTALL.md og hold serveren isolert ved feil.
- Tilbakekalling begrenser videre levering fra Emby. Kopier hos klienten
  og eksterne YouTube-lenker påvirkes ikke.
- Store biblioteker kan bruke tid på første lasting. «Vis alle» i Emby Web
  kan stoppe etter første side når tilgangskontrollen filtrerer treff.
