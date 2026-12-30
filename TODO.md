# Åpne oppgaver for personlig YouTube

Se [testoversikten](docs/verification.md) for
prøvd omfang og [testveiledningen](verification/README.md) for kjøring.

## Første lasting av store biblioteker

- Mål første runde med åtte samtidige forsidekall etter en større
  innlesing, før og etter omstart. Bruk samme datasett i begge forsøk.
- Mål ventetid på leselås og bygging av kildeoversikt hver for seg med
  [målepunktene i arkitekturbeskrivelsen](docs/architecture.md#list-performance-and-paging).
  Kontroller også at en avbrutt klient ikke stopper andre lesere.
- Prøv minst 13 800 videoer og 63 700 personposter. Registrer både
  samlet tid og tid per kall for å finne årsaken til treg første lasting.

## «Vis alle» i Emby Web

- Undersøk videre sidehenting fra utvidelser som allerede har delt
  resultatene inn i sider med `QueryResult<BaseItemDto>`.
- Prøv med mer enn 50 kort per konto. Sammenlign «Vis alle» med
  eksplisitt sidevalg når enkelte treff er skjult for brukeren.
- Kontroller at begge kontoer får alle sine synlige kort uten duplikater
  eller informasjon om skjulte treff. Behold dagens telling av synlige
  kort per side til en annen løsning er verifisert.

## Før bredere utprøving

Følg [utgivelsesplanen](verification/RELEASE.md) for den konkrete
pluginfilen. Bekreft klientstøtte, tilgang, omstart og gjenoppretting
for hver plattform som skal støttes.
