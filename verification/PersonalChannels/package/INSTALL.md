# Emby YouTube Plugin 1.0.0

Kontroller at SHA-256 for ZIP-filen stemmer med verdien fra utgiver.
For 1.0.0 betyr `candidate-not-approved` i manifestet at pakken mangler
den fullstendige manuelle gjennomgangen av servere, avspilling og
gjenoppretting. Les også KNOWN-LIMITS.md.

## Førstegangsinstallasjon

1. Prøv den nøyaktige kombinasjonen av server, plugin og eventuelle andre
   utvidelser i et isolert miljø. Hold serveren adskilt fra brukerne til
   kontrollene nedenfor består. Bruk bare testkontoer og prøveinnhold.
2. Stopp den nye Emby-serveren. I Docker må `EMBY_YOUTUBE_HISTORY_ROOT`
   peke på et eget varig volum fra første oppstart. Hold historikken for
   tilbakekallinger adskilt fra profildata og sikkerhetskopier.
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

## Valgfri Google-innlogging

Åpne **YouTube → Oppsettsguide** i brukerinnstillingene. Bruk egen OAuth-klient
eller serverens klient hvis administratoren tilbyr den. Tilkobling starter
synkronisering av seerhistorikk for denne profilen. Med API-nøkkel alene
lagres seerstatus bare i Emby.

## Kontroll med to kontoer

Velg en kanal som ikke er delt på serveren. Legg den til i brukermenyen
under YouTube, velg «Lagre og oppdater» og prøv avspilling. En personlig
API-nøkkel har forrang. Uten egen nøkkel brukes servernøkkelen.

Kontroller at den andre kontoen hverken ser kanalen eller får tilgang til
eierens personlige elementer via direkte lenker i Emby. Prøv begge kontoene
igjen etter omstart. Stopp testen og hold serveren isolert ved avvik.
