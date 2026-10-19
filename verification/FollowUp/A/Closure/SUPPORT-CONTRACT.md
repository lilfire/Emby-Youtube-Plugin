# Støtteomfang for kapittel A

Kandidaten identifiseres av SHA256 i sluttmanifestet. Bevisene gjelder
produksjonsgatene med den eksperimentelle fixture-gaten deaktivert. Native
syntetiske filmer, musikk og metadata er testkilder; de er ikke Google-bevis.
Lilflix har en egen avgrenset prøve og eget tidskrav.

## Native kontrakt og kildeautoritet

Støtte er avgrenset til de auditerte Emby 4.10.1.0-kontraktene på Linux x64
og Windows x64. Eksakte metodehashkontroller er del av installasjonen.
4.10.0.40 er prøvd som en annen faktisk runtime og avvises lukket; dette er
ikke støtte for denne versjonen. Nye builds må auditeres og prøves før bruk.
Windows-prøven bruker .NET 8.0.31, 256 MiB managed heap, TieredPGO=0 og
TieredCompilation=0 bare i den portable testprosessen. 126 kontroller bestod
inkludert restart. En tidligere offentlig add svarte vellykket uten den
forventede native raden; readback etter restart og den siste fulle prøven
lagret raden. En annen setup-prosess avsluttet uten fanget feilkode/stderr.
Årsakene til disse avvikene er ikke bevist. Standard Windows-runtime eller
generell Windows-stabilitet er derfor ikke godkjent av denne prøven.

Klassifikasjonsautoriteten, native bindinger, publiseringsjournal, profiler og
krypterte nøkler hører sammen med native database og mediefiler. Manglende,
skadet eller identitetsstridig autoritet gir avslag. Automatisk rekonstruksjon
fra filnavn, stier, nåværende spillelistemedlemmer eller tom journal støttes ikke.
Tapt privat historikk skal gjenopprettes fra konsistent backup; den skal ikke
omklassifiseres til offentlig innhold.

Tap av eller konkurrerende patcher ugyldiggjør kontrakten. Eksakt gjenoppretting
må etterfølges av ny kildevalidering; gamle oversikter skal ikke gjenbrukes.
Native forelder-/stibytter, personrelasjoner og in-memory endringer kontrolleres
ved kildebruk og endelig HTTP-skriving. Eierlås anskaffes før kildelesing og
overføres samlet til skriveren. Token, konto og profil kontrolleres på nytt.

## Privat funksjonsomfang

* Items, Views, Latest, Resume, HomeSections, SectionItems, Root, Ancestors og
  bibliotekoppdagelse bruker autentisert subjekt. Telling og paging utføres
  på tillatte native kilder. Views har native arraytotal og ignorerer paging.
* Metadatafamilier, direkte navn/ID og Credits har meningsfulle positive
  eier-/offentlige kontroller. Years/OfficialRatings-støtten gjelder rekursive
  Movie-kilder. Ikke-rekursiv Years med native null-årsfeil er ikke positiv støtte.
  GameGenre-relasjoner inngår ikke i YouTube Video/Movie-publisering.
* Recommendations har de fire kategoriene som den auditerte native handleren
  faktisk produserer: to SimilarTo-kategorier, regissør og skuespiller. Enumverdiene
  HasLikedDirector/HasLikedActor produseres ikke av denne handleren. Prøvde
  ekstra kilder er Movie, Trailer og Program. Similar støttes for Movie-frø
  gjennom de auditerte aliasene; artist-/albumfrø avvises som ikke støttet.
* Et bevisst testadapterinnført gjenbruk av native DTO-resultat uten ny query
  avvises. Dette er et cachefeilscenario, ikke dokumentasjon av et organisk
  cachetreff i en uidentifisert native cache.
* Nye og gamle native Video-spillelister, avledet eierskap, blandede kilder,
  tillegg, removal og Move inngår i de konkrete prøvene. Privat klassifisering
  beholdes når listen tømmes. Native Audio-spillelister prøves med ekte MP3
  og eldre native bindinger før Publisher-journalen etablerer rootautoritet.
  YouTube Publisher publiserer ikke Audio. Import eller eksterne skriveveier
  uten den auditerte native commitkjeden har ingen privat støtteerklæring.
  Kald Audio-oppretting hadde ett bevart 404 før native spilleliste/commit,
  etterfulgt av beståtte 52 og 50 kontroller med og uten ekstra offentlig
  DTO-lesing. Årsaken til det første avviket er ikke bevist; generell kald
  Audio-tilgjengelighet er ikke godkjent. Dette er ikke en YouTube Audio-feature.
* Favoritt, played og UserData følger native semantikk og faktisk autentisert
  bruker. Native rating-set på denne builden lagrer ingen Rating; HTTP 200 er
  ikke bevis på en lagret rating. Denne native semantikken endres ikke.
* Refresh av privat blad støttes med kildekontroll ved faktisk QueueRefresh.
  Privat rekursiv folder-refresh avvises eksplisitt. Dette endrer ikke den
  betrodde bakgrunnsoppfriskningen.
* Privat metadataredigering, tagg-/bildemutasjon, deling, native sletting,
  RemoteSearch og ancillary-familiene oppført i UnsupportedReferenceDtos
  avvises før native dispatch, også for eier/administrator. Produksjonens
  profil-/livssyklusopprydding er den støttede sletteveien. Offentlige native
  referanser beholder native semantikk; faktisk offentlig fil og lagret/
  tilbakestilt tagg inngår i positivprøvene.

Bibliotekadministrasjon med ekte administrator er en eksplisitt native
administrasjonsgrense. Administratorens VirtualFolders-inventar beholdes for
administrasjon og opprydding. Ordinær oppdagelse filtreres. Dette er ingen
påstand om å skjule serveradministrasjon for en serveradministrator.
HLS, Sync, bilder, undertekster, DLNA og klientstøtte må vurderes i sine
respektive kapitler; kapittel A alene godkjenner ikke disse transportene.

## Konsistent backup og restore

1. Stopp Emby helt og bekreft at prosessen/containeren har avsluttet. Ta ikke
   fil-for-fil backup mens publisering, migrering eller opprydding kjører.
2. Ta ett samlet, stoppet snapshot av hele Emby-programdata, plugin-DLL og
   konfigurasjon, native database, youtube-personal med autoritet/bindinger/
   journal/profiler/nøkler og alle refererte private media-/bufferfiler.
   Registrer versjon, DLL-hash og filmanifest uten å publisere hemmeligheter.
3. Restore hele settet til et stoppet, tomt mål. Behold filrettigheter og
   konsistente native stier. Les alle filhashene tilbake før første oppstart.
   Ikke bland database fra ett tidspunkt med journal/autoritet fra et annet.
4. Start den samme auditerte builden. Bekreft installerte gater og kildebarriere,
   fungerende offentlig innhold, meningsfulle eierbytes og fremmedavslag.
   En journal med Preparing skal fortsatt feile lukket for den uferdige eieren;
   en uavhengig Active-eier skal fortsatt fungere.
5. Ved inkonsistens: stopp igjen og gjenopprett et komplett kjent godt sett.
   Ikke slett autoriteten eller rull bare DLL tilbake med private rester.

De konkrete restore-prøvene bruker faktisk NativePublisher/journal og en
syntetisk kryptert nøkkel, nytt isolert Linux-volum, full readback før oppstart
og eierbytes/fremmedavslag etterpå. Fysisk strømbrudd og vilkårlige eksterne
mount-/stirelokeringer er utenfor støtteomfanget. Eksterne private mounts må
inngå i samme stoppede snapshot og være tilgjengelige med samme identitet/sti;
inkonsistente eller tapte eksterne kilder har ingen automatisk reparasjon.

Full stopp av Emby stanser ny serverutlevering og er det prøvde midlertidige
tiltaket ved et uavklart skjermingsproblem. Allerede mottatte klientbytes
tilbakekalles ikke ved serverstopp.
