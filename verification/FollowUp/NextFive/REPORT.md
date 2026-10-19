# Neste fem TODO-punkter — 2026-10-15

Denne oppfølgingen gjelder de fire første åpne punktene under A sin
utgivelsesblokker og det påfølgende Similar-punktet. Ingen kandidat er
installert på Lilflix. Tidligere lokale endringer er beholdt.

## Produksjonsendringer

`PersonalYouTubeItemListGate` inkluderer nå native `GetSimilarItems` etter
kontroll av handler- og kildehandler-IL. Alle sju rutealiaser bruker denne
DTO-en. Autentisert bruker overstyrer påstått UserId; et fremmed eller slettet
privat frø avvises før query. Den faktiske `InternalItemsQuery.SimilarTo` må
matche frøets kopierte identitet/type/forelder/sti. Dermed avvises også et frø
byttet mellom tjenesteautorisasjonen og native query.

Kildeeksklusjoner settes før native paging og telling. Native QueryResult går
via den eksisterende HTTP-resultatfabrikken og produksjonens skriverkontroll,
eierlease og kildeversjon. Tilbakekalling før faktisk skriving avviser resultatet
uten private navn, ID-er eller entity-headere. Native Similar sin
`TotalRecordCount` er sidelengden, ikke en separat total for hele treffsettet.
`Limit=0` returnerer ett element på den prøvde native inngangen; testen krever
ikke GetItems sin annerledes Limit=0-kontrakt.

Artist-/albumfrø avvises uttrykkelig: deres egne `GetArtists`/`GetMusicAlbums`
og metadata-/linkproveniens er ikke åpnet som støttet Similar-transport.
Prøvde positive frø er faktiske native Movies. Alle sju URL-ruter er prøvd med
denne typen; dette godkjenner ikke hver annen medietype eller klient.

`PersonalYouTubeNativeSourceBarrier` forkaster nå cachekontrakten hvis andre
prefixer/finalizers eller noen postfix/transpiler finnes på de 25 auditerte
metodene. En observert overgang til ugyldig patchkjede øker kildeversjonen.
Å fjerne konfliktpatchen kan dermed ikke gjenopplive en tidligere oversikt.
Dette er ingen sikkerhetsgrense mot vilkårlig kode i samme prosess, og fanger
ikke en patch som legges til og fjernes helt mellom kontrollene.

## 1. Støtte og gjenoppretting — delvis utført

[Runtime-bevis på kjent build](KNOWN-RUNTIME.json) prøver konkurrerende bool-
prefix, fortsatt tilstedeværende produksjonspatcher, utgått kildeversjon,
fjernet konflikt og tapt produksjonsprefix. [Annen faktisk build](OTHER-BUILD-RUNTIME.json)
bruker Emby 4.10.0.40 sine ekte native typer: produksjonens Install avviser
kontrakten. Runtime-prøven er en uinitialisert adapter uten native I/O.
En separat [faktisk serveroppstart](OTHER-BUILD-NATIVE-EVIDENCE.json) på
4.10.0.40 bekrefter `UnverifiedListContract` og inaktiv barriere. Den prøven
har ingen gamle private data: avvist plugin-kontrakt er ikke bevis for at
native HTTP-innganger karantenerer tidligere private biblioteker. Image ble hentet fra
[Embys offisielle Docker-repository](https://hub.docker.com/r/emby/embyserver/tags).

Den faktiske Linux-serverprøven stopper Emby og tar en samlet kopi av hele
syntetiske `/config`, inkludert native DB, brukere, profiler,
bindingsfil, scope-par og mediefiler. Disse syntetiske profilene har ingen
API-nøkkel; gjenoppretting av kryptert nøkkel er ikke bevist. Den opprinnelige containeren og volumet
fjernes; arkivet gjenopprettes til et nytt, tomt volum. Fem kritiske filer leses
byteidentisk tilbake før oppstart. Etter oppstart fungerer begge eiere,
fremmedavslag, Similar og eksakte opprinnelige videobytes igjen. Det lokale
arkivet slettes og fraværet leses tilbake.

For drift: stopp alle skrivere før snapshot, ta alle konfigurerte medie- og
datamounts ved samme stoppgrense, behold kompatibel plugin/native build, og
restore samlet til tomt mål. Ikke bland profiler, nøkler, journal, ledger,
scope-JSON/marker eller native DB fra ulike tidspunkt. Et eldre samlet snapshot
ruller også tilbake senere slettinger/revokeringer; det er ikke en selektiv
personverngjenoppretting. Ved manglende/inkonsistent autoritet skal serveren
holdes utilgjengelig frem til konsistent restore er verifisert.

Den syntetiske fixturen bruker direkte produksjonsbindinger. Den har ikke en
aktiv produksjons-PublicationJournal/NativePublisher eller eksterne mediemounts.
Den beviser derfor ikke gjenoppretting av en avbrutt ekte publisering, andre
native serverbuilds, Windows native prosessdrap, backuprettigheter under annen
konto eller strømbrudd. Første TODO-punkt står fortsatt åpent.

## 2. Større private samlinger og last — utvidet, fortsatt åpne grenser

Fixturen har 512 private native Movies per eier og fire delte offentlige
Movies, i tillegg til opprinnelige kontrollfiler. Native bibliotek, SQLite,
produksjonsgater og HTTP-skrivere er ekte. Syntetiske profiler/bindinger og
kontrollerte media opprettes gjennom fixture-adaptere; ingen Google-transport
eller faktisk yt-dlp/arbeiderkjede er prøvd. Den felles fixturens oppsett er
uttrykkelig tilpasset til movies-røtter/Movie-query i `Test-Native.py`.

[Avgrenset måling](BASELINE-EVIDENCE.json) har 33 lastkall, hvor ni fikk 404.
Første Items-kall etter bulkpublisering tok 370 ms; to varme sekvensielle
Items tok 372–545 ms. Seks samtidige hjemmekall ga rutemedianer på
1209–1228 ms, med både 200 og 404. Dette er ikke en bestått tilgjengelighets-
eller under-ett-sekund-garanti. 265 sikkerhets-/kontrollobservasjoner fullførte;
404 regnes bare som bestått lukket avslag når nyttelast/headere er rene.

[Den tidligere feilmålingen](PARALLEL-MUTATION-DIAGNOSTIC.json) beholdes som
Completed=false. Den viste kildeendring/ugyldig oversikt under parallelle kall.
Ingen av disse avvikene er fjernet fra historikken eller regnet som HTTP 200.

[Første langløp](LOAD-TIMEOUT-EVIDENCE.json) forsøkte to minutter med
samtidige hjemmekall og native CreateItems/UpdateItem-/bindingspubliseringer.
338 lastkall fikk 200 og 35 fikk lukkede 404-avslag før B sin femte
publisering traff 35 sekunders timeout. Ni publiseringer var bekreftet før
feilen. Løpet er Completed=false og oppryddingen er lest tilbake.
[En diagnostisk gjentakelse](LOAD-DIAGNOSTIC-EVIDENCE.json) fikk samme timeout
allerede ved B sin første publisering. Den eldre diagnostikkadapteren feilet
på en hardkodet relayport før stakker ble samlet; dette beviser ingen feil
på produksjonsnettverket.
[En kortere diagnostisk prøve](POSTLOAD-TIMING-DIAGNOSTIC-EVIDENCE.json)
fullførte 40,82 sekunder native last og fire publiseringer, men den separate
skriverpausen ble ikke nådd etter last. Den er også Completed=false og er
ikke et godkjent fullstendig regresjonsløp. Testen er nå delt slik at
langlast og den allerede fullførte skriver-/livssyklusmatrisen ikke deler
krav om å armere timing-adapteren etter last.
[120-sekunders gjentakelsen](LOAD-120-POSTCHECK-DIAGNOSTIC-EVIDENCE.json)
fullførte selve lastfasen på 120,13 s med 14 native publiseringer og 603
lastkall: 554 HTTP 200 og 49 lukkede 404-avslag. Medianene under vedvarende
publisering var Items 1279 ms, Views 964 ms og Latest 1165 ms. Hele løpet er
Completed=false fordi etterkontrollen feilaktig krevde den opprinnelige
kontrollfilen i Latest etter at hundrevis av nyere filmer var opprettet.
Den siste observasjonen er bevart som mislykket; den er ikke omskrevet til
et bestått resultat eller tolket som en påvist lekkasje.

[Den korrigerte, separate lastprøven](SUSTAINED-EVIDENCE.json) fullførte
40,55 s vedvarende last, fire native publiseringer og direkte eier-/fremmed-
readback etter last. 398 sikkerhets-/kontrollobservasjoner bestod; 22 av
lastkallene hadde AvailabilityPass=false med lukket 404. Hele dette løpet
har Completed=true og full opprydding. Dette er et bestått avgrenset
sikkerhetsløp, ikke en tilgjengelighetsgodkjenning.

Den rettede stack-innsamleren er med i `Test-Native.py`; ingen forespørsel i
disse to siste gjentakelsene utløste stack-grensen. Ingen faktisk ventestakk
ble dermed fanget. Årsaken til de to tidligere 35-sekunders tidsavbruddene er
fortsatt uavklart. De er ikke erklært løst eller tilskrevet produksjonskode
uten videre reproduksjon. Støtte-/stabilitetspunktene beholdes åpne. Dette erstatter ikke langvarig full skanning av titusener
private elementer, kjøring av den ekte arbeideren eller produksjonsytelse.

## 3. Lilflix — avventer separat avtalt test

TODO krever «Etter separat avtalt test». Avtale om midlertidige private A/B-
samlinger ble etterspurt; ingen slik godkjenning foreligger i denne arbeidsøkten.
Ingen nye private hovedserversamlinger, installasjon, omstart eller belastning
på Lilflix er utført. Punktet er ikke krysset av.

## 4. Midlertidig tiltak — konkret avgrenset løsning

Et fullstendig stopp av Emby-containeren stanser ny serverutlevering også når
Sync/live/cache/native private rester finnes. Den faktiske isolerte prøven
har positiv eiertransport og negativ fremmedkontroll før stopp; kjent gammel
videoreferanse gir 502 fra testens relay mens serveren er stoppet. Etter samlet
restore virker de opprinnelige eierbytes og fremmedavslag igjen.

Dette tiltaket gir full Emby-nedetid. Det sletter ikke nedlastede kopier og
fjerner ikke private data. Hold hele tjenesten stoppet til en prøvd kandidat
eller konsistent gjenoppretting er klar. På produksjonen skal rett container
og alle eksponerte innganger kontrolleres før og etter stopp. Tidligere
[utrullingsrapport](../../PersonalChannels/LILFLIX-ALPHA-DEPLOYMENT.md) identifiserer
`emby_backup`; den er ikke stoppet som del av denne oppgaven.

Dette er den prøvde midlertidige muligheten. Alfa av stopper bare arbeidere,
og en DLL-rollback beviser ikke sletting av Sync/cache/live/private objekter.
Kravene i [J sin installasjonsplan](../J/INSTALLATION-PLAN.md) om full opprydding
før eldre tilgangskontroll består. Videre drift uten nedetid er ikke godkjent
som personverntrygg av disse prøvene.

## 5. Similar — rettet innen uttrykkelig støttet omfang

Native kontroller dekker alle sju alternative ruter, begge eiere, fremmed frø,
påstått annet UserId, offentlig frø med reelt innhold, anonym forespørsel,
paging, profilsletting, omstart via samlet restore, frøbytte ved faktisk query
og revokering før faktisk skriver. Tomme negative svar brukes ikke som
positivt innholdsbevis. Se native bevis og støttebegrensningene over.

## Identitet, regresjon og opprydding

Slutt-DLL: `E91B57848F3BFEF155333A346E969A94C77CD3ABE8586FC0F5CD7C75E64F0F92`.
Emby 4.10.1.0 Linux x64/.NET 8.0.28 og Windows x64. Lokal arbeidskopi fra
commit `25515a35db945842b648aa06af6e9dd992088f2d`, ikke en ny ren utgivelsescommit.
Bygg av plugin/fixture: null feil og null advarsler.

[Windows-regresjon](WINDOWS-EVIDENCE.json): 128 native observasjoner, ingen
isolasjonsavvik, med separate kontroller av slettede brukere/biblioteker/media,
fjernet fixture/profiler og faktisk stoppet prosess. Native cleanup sitt tidlige
ServerStopped=false ble etterfulgt av separat ServerStopped=true.
[Komponentregresjon](COMPONENT-EVIDENCE.json): 46/46 produksjonskontroller med
SDK-adapter og TestDataGone=true. Runtime-prøvene har 7 og 2 kontroller; den andre native serveroppstarten har fire.

`SUMMARY.json` binder slutt-DLL, sluttfiler, kilde-/testhasher og opprydding.
Baseline-evidensen ble laget før last-/diagnostikkharnessen ble utvidet;
sluttharnessens hash er ikke tilbakeført som bevis for en eldre harnessversjon.
De registrerte produksjons-DLL-/kildehashene er uendret mellom disse løpene.
Native testcontainere, nettverk og anonyme volum fjernes også ved feil.
Portable evidens inneholder syntetiske observasjoner og hasher; tokens,
krypteringsnøkler, arkivet, mediefiler og rå logger ligger ikke i leveransen.

Reproduser fra repo-roten:

```powershell
dotnet build verification/PersonalChannels/PersonalChannels.csproj -c Release
python verification/FollowUp/NextFive/Test-Native.py
python verification/FollowUp/NextFive/Test-Native.py --load-seconds 120 --diagnose
python verification/FollowUp/NextFive/Test-OtherBuild.py
powershell -NoProfile -File verification/FollowUp/NextFive/Run-Windows.ps1
dotnet publish verification/FollowUp/NextFive/Runtime/Runtime.csproj -c Release -r linux-x64 --self-contained true -o verification/FollowUp/NextFive/bin/runtime
powershell -NoProfile -File verification/FollowUp/NextFive/Run-Runtime.ps1
```

Windows-runneren bruker port 18096 og nekter å starte dersom en annen
Emby-prosess finnes. Linux bruker eget internt nettverk, egne anonyme volum,
navn `emby-youtube-next-five` og loopback-port 18119. De to native runnerne
skal kjøres sekvensielt ved reproduksjon; runtime-proben har eget navn og portfri
kjøring uten nettverk. Ingen rå backup skal tas fra eller restore utføres på
hovedserveren gjennom disse verktøyene.
