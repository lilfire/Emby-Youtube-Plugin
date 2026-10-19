> Historisk delrapport. Gjeldende kandidat, sluttstatus og avgrensninger: [sluttrapporten](REPORT.md).

# Gamle native spillelister: oppgradering og karantene

Den lokale kandidaten `32FE8FF685C012F80FF11AC7C5493E1BF3FC907C882A4307C090AF157F83EA19`
skjermer gamle spillelister med fortsatt lagrede private referanser i de
prøvde forløpene. Kapittel A og spillelistepunktet er fortsatt åpne.
Kandidaten er ikke installert på Lilflix.

## Reproduksjon og rettelse

Testen oppretter faktisk persisted state gjennom den frosne gamle DLL-en
`8BB3D115A4CD629D41CDA251FDAE34954CF92F66B6B2B8720D2CB01D634C0103`.
Serveren stoppes før hvert DLL-bytte; samme database og datavolum beholdes.
Begge installerte DLL-er leses tilbake med SHA256. Ingen test skriver
klassifikasjons- eller bindingstabellene direkte.

`LEGACY-SETTLED-BASELINE-EVIDENCE.json` viser at den forrige lokale rettelsen
for nye lister fortsatt leverte navn og ChildCount for gamle private eller
blandede lister til fremmede. Filtrerte innholdsrader alene skjermet ikke
selve spillelistemetadataene.

`PersonalYouTubeLegacyPlaylists.cs` finner private opprinnelser fra native
medlemmer og deres faktiske foreldre. Historiske opprinnelser for både liste
og fysisk foreldermappe lagres i den eksisterende klassifikasjonsautoriteten.
Klassifikasjon gir ingen tillatelse. En avledet generasjonsbinding krever én
opprinnelse, samme aktive profil/journal, tillatte medlemmer og en eksplisitt
native Owner-share for den autentiserte brukeren. Administratortilgang er
ikke tilstrekkelig til å bli eier. Klassifikasjon med motstridende historiske
opprinnelser avvises også når en binding finnes.

Blandede lister og lister med feil native eier settes i varig karantene.
Den faktiske native eieren kan fjerne kjente oppføringsreferanser uten å få
lesetilgang. Denne grenen gjelder bare klassifiserte lister uten binding;
den omgår ikke tilbakekalling av en allerede bundet liste. Tømming av en
klassifisert liste fjerner ikke historikken.

## Verifisert omfang

`LEGACY-ADMIN-BOUND-EVIDENCE.json`: **145/145** native-/HTTP-kontroller,
inkludert felles oppsett og Items/Views/Latest-kontroller. To private eiere,
en fremmed administrator, to offentlige lister, blandede opprinnelser og
feil listeeier inngår. Kontroller dekker direkte metadata, listeinnhold,
fysisk foreldermappe, oppdagelse med telling, removal, tømt liste,
containeromstart og profilsletting etterfulgt av omstart.

Native oppdagelse fra gammel DLL lagres før oppgraderingen. Forventet
oppdagelsesresultat er denne native synligheten minus de private avslagene;
hver bruker har en egen offentlig positivkontroll. Emby utelater A sin
offentlige liste fra B sin oppdagelse selv om direkte oppslag er tillatt.
`LEGACY-ADMIN-EVIDENCE.json` og `LEGACY-DISCOVERY-DIAGNOSTIC.json` bevarer
den tidligere feilaktige forventningen om at også den skulle listes.

Samme produksjons-DLL bestod nye-listeregresjonen med **129/129** kontroller
i `PLAYLIST-LEGACY-REGRESSION-EVIDENCE.json`, komponentregresjonen med
**46/46** i `LEGACY-COMPONENT-EVIDENCE.json` og scope-regresjonen med **9/9**
i `LEGACY-SCOPE-EVIDENCE.json`. De siste to bruker produksjonskomponenter
med syntetisk lagring/SDK-adapter; de er ikke native HTTP-bevis.

## Beholdte begrensninger

Umiddelbar lesing etter removal kan fortsatt gi lukket 404 når asynkront
native metadataarbeid endrer kildeoversikten. Dette er bevart blant annet i
`LEGACY-STABILITY-DIAGNOSTIC.json` som `InventoryChanged`. Den beståtte
livssyklusprøven venter før observasjonene på null native skrivere og en
uendret barriereversjon i et halvt sekund. Ingen mislykket HTTP-observasjon
gjentas. Testen beviser tilgang i ro, ikke feilfri tilgjengelighet under
metadataarbeid.

Lister tømt før første klassifisering kan mangle gjenfinnbar privat
opprinnelse. Prøven beviser ikke automatisk rekonstruksjon av slik tapt
historikk. Andre medietyper, import-/skriveveier, patchtap, samtidige
mutasjoner og native Windows-kjøring gjenstår. Den globale klassifiseringen
og dens kostnad ved mange spillelister har ikke et nytt lastbevis.

## Isolasjon og gjentakelse

Linux x64 Emby 4.10.1.0 i låst lokalt image, syntetiske medier, faktiske
NativePublisher/journal-kall og SQLite. Byggene ligger utelukkende under
`C:/git/.codex-worktrees/emby-A-closure-20261016`; alle ProjectReferences har
egne utdata der. Container, HTTP-relé, internt nettverk og nytt anonymt volum
ryddes også ved feil. Fravær og uendrede DLL-hasher er lest tilbake.

```powershell
python verification/FollowUp/A/Closure/Test-LegacyPlaylists.py --worktree C:/git/.codex-worktrees/emby-A-closure-20261016 --output verification/FollowUp/A/Closure/LEGACY-ADMIN-BOUND-EVIDENCE.json
python verification/FollowUp/A/Closure/Test-PlaylistContract.py --worktree C:/git/.codex-worktrees/emby-A-closure-20261016 --output verification/FollowUp/A/Closure/PLAYLIST-LEGACY-REGRESSION-EVIDENCE.json
python verification/FollowUp/A/Closure/Collect-LegacyEvidence.py
```

Kjør sekvensielt med ledig loopback-port 18127. Rålogger og diagnostisk
database ligger under ignorert `bin`. Ingen Google-transport eller
produksjonsmonteringer inngår.
