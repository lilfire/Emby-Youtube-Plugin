# Personlig YouTube i Emby

Pakken er beregnet på isolert utprøving. Kontroller at SHA-256 for ZIP-filen
stemmer med verdien fra utgiver og les feltet `Status` i manifestet.
`candidate-not-approved` er et testbygg. Les også KNOWN-LIMITS.md.

## Installasjon og oppdatering

1. Prøv den nøyaktige kombinasjonen av server, plugin og eventuelle andre
   utvidelser i et isolert miljø. Hold serveren adskilt fra brukerne til
   kontrollene nedenfor består. Bruk bare testkontoer og prøveinnhold.
2. Stopp Emby. Ta en samlet kopi av konfigurasjon, plugin, databaser,
   `data/youtube-personal`, eventuelle eldre biblioteker, Sync og avledede
   filer. Behold nyeste tilbakekallingshistorikk separat. I Docker må
   `EMBY_YOUTUBE_HISTORY_ROOT` peke på et eget varig volum fra første
   oppstart. På eksisterende installasjoner må den etablerte historikken
   og datastien bevares.
3. Begrens tilgangen til hele dataroten, historikken og sikkerhetskopien.
   På Linux brukes en egen serverkonto, private mapper med modus 0700,
   private filer med 0600 og `umask 077` under sikkerhetskopiering. Kontroller
   effektiv tilgang som en annen bruker. Bruk tilsvarende tilgangslister
   på Windows. Pluginen styrer ikke rettighetene til Embys øvrige databaser.
4. Kopier bare `Emby.YouTubePlugin.dll` og `thumb.png` til `plugins`.
   Start Emby, aktiver Personal YouTube under YouTube-innstillingene og
   start serveren på nytt. Direkteavspilling trenger ingen eksterne verktøy.
5. Les `GET /YouTubePlugin/PersonalServerStatus` som administrator.
   Krev `DispatchVerified`, `WorkerRunning`, `RemotePlayback` og
   `Installed` for Creation, References, Lists, Sync, Events, Sessions,
   GlobalOutput og Live. Verifiser også `GlobalOutput.DlnaInstalled`.
   Hold serveren isolert ved avvik. En ukjent serverversjon eller
   konkurrerende Harmony-utvidelse kan gjøre tilgangskontrollen utilgjengelig.

## Kontroll med to kontoer

Legg til en kanal-ID under YouTube i brukermenyen. Bruk «Lagre og oppdater».
Brukerens egen API-nøkkel har forrang. Servernøkkelen kan brukes når ingen
egen nøkkel er lagret. Kontroller at eieren kan åpne kanalen og starte
avspilling, at den andre brukeren ikke ser kanalen, og at direkte lenker til
metadata og bilder avvises for andre. Prøv også etter sletting og omstart.

## Gjenoppretting

Hold Emby stoppet mens du legger tilbake én sammenhengende kopi med samme
tilgangskontroller, tjenestekonto og datasti. Behold den nyeste separate
historikken. Ved gjenoppretting av eldre lokale medier må den personlige
funksjonen være deaktivert ved første oppstart. Legg en tom
`restore-media.request` i `data/youtube-personal` før oppstart og bekreft
at forespørselen blir behandlet før funksjonen aktiveres. Gjenta kontrollene
med begge kontoene, inkludert gamle videolenker og slettede profiler.

Ikke nedgrader til en eldre plugin uten tilsvarende tilgangskontroll eller
fjern pluginen på en server med private biblioteker. En slettet profil alene
utelukker ikke rester i native databaser, Sync, live, mellomlager eller
sikkerhetskopier. Hold serveren isolert ved uavklart tilgang.
