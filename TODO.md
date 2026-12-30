# Åpne oppgaver for personlig YouTube

Oppdatert 30. desember 2026. Se [testoversikten](docs/verification.md) for
prøvd omfang og [testveiledningen](verification/README.md) for kjøring.

## Første lasting av store biblioteker

- Mål første runde med åtte samtidige forsidekall etter en større
  innlesing, før og etter omstart. Bruk samme datasett i begge forsøk.
- Mål ventetid på leselås og bygging av kildeoversikt hver for seg med
  [målepunktene i arkitekturbeskrivelsen](docs/architecture.md#list-performance-and-paging).
  Kontroller også at en avbrutt klient ikke stopper andre lesere.
- Sammenlign med tidligere målinger. Etter 13 800 videoer og 63 700
  personposter tok første runde 13,58 sekunder. Ett kall brukte 10,08
  sekunder i skanningsfasen. Etter omstart tok rundene 3,45–5,77 sekunder.

## «Vis alle» i Emby Web

- Undersøk videre sidehenting fra utvidelser som allerede har delt
  resultatene inn i sider med `QueryResult<BaseItemDto>`.
- I forrige prøve stoppet klienten etter 50 eller 49 kort. Eksplisitt
  sidevalg ga eieren 156 kort og den andre brukeren 153.
- Kontroller at begge kontoer får alle sine synlige kort uten duplikater
  eller informasjon om skjulte treff. Behold dagens telling av synlige
  kort per side til en annen løsning er verifisert.

## Før bredere utprøving

Følg [utgivelsesplanen](verification/RELEASE.md) for den konkrete
pluginfilen. Bekreft klientstøtte, tilgang, oppgradering og gjenoppretting
for hver plattform som skal støttes.
