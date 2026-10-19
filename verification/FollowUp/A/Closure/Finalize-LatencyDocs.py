"""Update current A status only after the strict actual-production closure validator."""
import pathlib,json,hashlib
HERE=pathlib.Path(__file__).resolve().parent;ROOT=HERE.parents[3]
e=json.loads((HERE/'A-CLOSURE-FINAL-MANIFEST.json').read_text(encoding='utf-8'))
assert e['ChapterAClosed'] and len(e['ActualWarmItemsMilliseconds'])==6 and max(e['ActualWarmItemsMilliseconds'])<1000
times=' / '.join(f'{v:.2f}'.replace('.',',') for v in e['ActualWarmItemsMilliseconds'])
cold=f"{e['FirstColdItemsMilliseconds']:.2f}".replace('.',',')
text=f'''# Kapittel A er lukket innenfor dokumentert støtteomfang

Verifisert på Lilflix 2026-10-19. Godkjent DLL `F62C10A8…` er installert etter
full backup av stoppet config og vellykket arkivsammenligning. Samme container,
byteidentisk plugin-XML, DLL/rettigheter, gater, kildebarriere og arbeider er
lest tilbake. Backupen beholdes. Ingen globale runtime-innstillinger er endret.

To midlertidige ordinære kontoer publiserte {e['ActualGoogleVideosPerOwner'][0]}/{e['ActualGoogleVideosPerOwner'][1]} faktiske
Google-videoer. Eierinnhold og fremmed avslag bestod. Alle seks sekvensielle
varme `Items?Limit=12`-kall bestod samme ende-til-ende-krav som tidligere:
**{times} ms**. Første kalde oppslag, registrert separat, tok {cold} ms.
Curl-tid er ekstra diagnostikk; den erstatter ikke ende-til-ende-kravet.

Den beståtte prøven bruker [separat godkjent oppsett med pause](LILFLIX-LATENCY-STAGED-PLAN.md):
A fullførte før B fikk sin første jobb etter minst 60 sekunder. Ingen jobb
ble forsøkt på nytt i denne prøven. Vertens I/O-/SATA-forutsetninger ble lest
tilbake før start, B-start, kaldmåling og varm sekvens.

Første F62-prøve feilet én av seks varme tider (1271,87 ms); den feilen
[beholdes](LILFLIX-LATENCY-FIRST-OUTCOME.json). En mellomliggende godkjent
kontrollprøve stoppet ved B-nedlastingsfeil før Items-måling og ble ryddet.
Nedlastingsfeilene er ikke fremstilt som reparert. Den beståtte serien er
en ny, separat prøve; tidligere forsøk er ikke omklassifisert.

Begge prøvekontoene og bibliotekene er fjernet. Fravær av alle deres media-/
bufferfiler og sensitiv kjøretilstand er lest tilbake. Utgåtte private
referanser avvises. Autoritetstombstones og samlet backup beholdes.

[Sluttmanifest](A-CLOSURE-FINAL-MANIFEST.json),
[installasjon og verifisert backup](LILFLIX-LATENCY-INSTALL-STATUS.json),
[faktiske innholds-/tidsmålinger](LILFLIX-LATENCY-STAGED-EVIDENCE.json),
[opprydding](LILFLIX-LATENCY-STAGED-CLEANUP.json) og
[serverkontroll etterpå](LILFLIX-LATENCY-STAGED-FINAL-READBACK.json) binder resultatet
til eksakt DLL `{e['CandidateSHA256']}`.

Den frosne lokale [rapporten](LATENCY-REPORT.md),
[manifestet](LATENCY-RELEASE-MANIFEST.json) og
[reviewpakken](LATENCY-REVIEW-PACKAGE-EVIDENCE.json) dokumenterer 6 404 native
observasjoner i 39 kjøringer, 46 komponent- og 9 lagringskontroller. Statusfelt
om ventende godkjenning/prøve i disse reviewdokumentene er historiske;
[senere eksplisitt godkjenning](LILFLIX-LATENCY-APPROVAL.json) og sluttbevisene
over dokumenterer gjennomføringen.

Audio-beviset gjelder initialisert native spillelisteinfrastruktur; kalde
native opprettingsfeil er bevart og ikke fremstilt som reparert. Privat
YouTube-publisering av Audio inngår ikke. Windows-beviset har særskilte
prosessinnstillinger; standard Windows-stabilitet er ikke fastslått. Se
[prøvevilkår og bevarte feil](LATENCY-REPORT.md),
[587 klassifiserte ruter](LATENCY-ROUTE-CLOSURE.csv) og
[støtte-/restorekontrakt](SUPPORT-CONTRACT.md).

Under oppstart ventet Docker i flere minutter samtidig med observerte
SATA-skrivetidsavbrudd på verten. Oppstarten fullførte uten endring av lagring
eller Docker. [Hendelsen er dokumentert](LILFLIX-LATENCY-STORAGE-INCIDENT.md);
varig utbedring av SATA-/lagringsproblemet er ikke fastslått.

Det er ingen åpne punkter igjen i kapittel A. Andre kapitler og bred
alpha-/klientgodkjenning følger ikke av dette resultatet. Tidligere
353EDCC7-prøve feilet alle seks varme tidsmålinger; historikken beholdes i
[forrige statusrapport](REPORT-BEFORE-F62-INSTALL.md) og
[353-manifestet](RELEASE-MANIFEST-353-BEFORE-INTEGRATION.json).
'''
old=HERE/'REPORT-BEFORE-F62-INSTALL.md';assert old.exists()
prior=HERE/'REPORT-FIRST-F62-RESULT.md';assert not prior.exists();prior.write_bytes((HERE/'REPORT.md').read_bytes())
(HERE/'LILFLIX-LATENCY-RESULT.md').write_text(text,encoding='utf-8')
(HERE/'REPORT.md').write_text(text,encoding='utf-8')
p=ROOT/'TODO.md';s=p.read_text(encoding='utf-8');start=s.index('## A. API-dekning, oppdagelse og mutasjoner');end=s.index('## B.',start)
section=f'''## A. API-dekning, oppdagelse og mutasjoner — lukket

Status 2026-10-19: Alle A-punkter er lukket innenfor
[støtte-/restorekontrakten](verification/FollowUp/A/Closure/SUPPORT-CONTRACT.md).
Godkjent F62C10A8 er installert på Lilflix etter samlet stoppet og verifisert
backup. Faktisk Google-prøve publiserte {e['ActualGoogleVideosPerOwner'][0]}/{e['ActualGoogleVideosPerOwner'][1]} videoer per eier og bestod
eier-/fremmedkontroller. Seks varme Items-kall tok {times} ms;
alle var under ett sekund i samme ende-til-ende-måling som tidligere.
Prøvekontoer, biblioteker, media/buffer og sensitiv tilstand er ryddet med readback.

[Rapport](verification/FollowUp/A/Closure/REPORT.md),
[sluttmanifest](verification/FollowUp/A/Closure/A-CLOSURE-FINAL-MANIFEST.json),
[6 404 native observasjoner + 46/9 komponentkontroller](verification/FollowUp/A/Closure/LATENCY-RELEASE-MANIFEST.json)
og [587 klassifiserte runtime-aliaser](verification/FollowUp/A/Closure/LATENCY-ROUTE-CLOSURE.csv).
Bevarte feil og eksplisitte Audio-/Windows-vilkår finnes i rapporten;
lukket A innebærer ingen godkjenning av øvrige kapitler eller bred alpha.

'''
p.write_text(s[:start]+section+s[end:],encoding='utf-8')
p=HERE.parent/'REPORT.md';s=p.read_text(encoding='utf-8');a=s.index('> Historisk');b=s.index('Undersøkt ',a)
s=s[:a]+'> Historisk første undersøkelse. Kapittel A er nå lukket innenfor dokumentert\n> støtteomfang etter installasjon av F62C10A8 og bestått faktisk Lilflix-prøve.\n> Se [gjeldende rapport og sluttbevis](Closure/REPORT.md).\n\n'+s[b:]
p.write_text(s,encoding='utf-8')
paths=[ROOT/'TODO.md',HERE/'REPORT.md',HERE/'LILFLIX-LATENCY-RESULT.md',HERE.parent/'REPORT.md']
receipt={str(p.relative_to(ROOT)).replace('\\','/'):hashlib.sha256(p.read_bytes()).hexdigest().upper() for p in paths}
assert '- [ ]' not in (ROOT/'TODO.md').read_text(encoding='utf-8').split('## A.',1)[1].split('## B.',1)[0]
(HERE/'A-CLOSURE-DOCUMENTATION.json').write_text(json.dumps(dict(ChapterAOpenPoints=0,Files=receipt,ReadbackVerified=True),indent=2),encoding='utf-8')
print(json.dumps(dict(ChapterAOpenPoints=0,ActualWarmItemsMilliseconds=e['ActualWarmItemsMilliseconds'],DocumentationReadbackVerified=True)))
