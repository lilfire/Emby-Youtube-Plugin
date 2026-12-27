# D7: suffix og flere byteområder

Sluttprøven 27. desember 2026 gir 397 kontroller på hver av tre servere. Det inkluderer 13 byteområder på sju innganger med fire identiteter, tre offentlige range-svar og øvrige tilgangs- og oppryddingskontroller. På alle tre gir privat `bytes=-128` de siste 128 bytene. Ordinær Emby-avspilling av samme fil gir 129 byte fra starten, med `Content-Range: bytes 0-128/11071`. [Windows](FINAL-WINDOWS-RANGES-20261227.json) · [Linux](FINAL-LINUX-RANGES-20261227.json) · [Linux 4.10.0.40](FINAL-LINUX-4100040-RANGES-20261227.json)

De fem nye tilfellene er suffix 128, første byte, avkuttet slutt og to kombinasjoner med ugyldig første område. Ved `bytes=11071-,32-47` returneres 32–47. Ved `bytes=-0,64-79` returneres 64–79. Alle private eierresultater er sammenlignet byte for byte med publiseringsattesten.

## Tidligere delprøve
Kandidat CA5237EA3D600A24C4675CD8CD185BA64E42BF0FB4ADCCF88CD1348CBEB5521C
har 254 beståtte kontroller på Windows 4.10.1.0, Linux 4.10.1.0 og Linux
4.10.0.40. Alle bruker samme produksjons-DLL. GOAL-*-RANGES-bevisene
registrerer 224 mottatte range-responser hver, med faktiske body-artefakter.
GOAL-WINDOWS-RANGE-TRANSPORT-REGRESSION har i tillegg 235 beståtte
original-/metadata-/HLS-kontroller på denne kandidaten.

Før rettelsen returnerte native FileWriter `bytes 0-1/N` og to første bytes
for `Range: bytes=-1` på begge plattformer. Korrekt respons er den siste
byten, `bytes N-1-N-1/N`. Begge mislykkede kjøringer er bevart under
Failures/SuffixRange-20261226 og teller ikke som godkjenning.

Produksjonsrettelsen oversetter et gyldig byteområde til eksplisitt start og
slutt etter at originalen er attestert og frosset. Lengden kommer bare fra
det frosne objektet, ikke ny pathname-metadata eller klientopplysninger.
Native factory beholder If-Range-/conditional-logikken og den eksisterende
tilbakekallbare leseren. Den interne headeroversettelsen tilbakeføres ved
både vellykket og feilende factory-resultat. Ingen ekstra native patch
eller alternativ tilgangsavgjørelse er innført.

| Tilfelle | Testet respons |
|---|---|
| `bytes=-1` | Siste byte |
| `bytes=-17` | Siste 17 bytes |
| `bytes=-4096` | Siste 4096 bytes |
| Suffix større enn originalen | Hele originalen med korrekt 206 og Content-Range |
| `bytes=0-15,32-47` | Første forespurte område: bytes 0–15 |
| `bytes=32-47,0-15` | Første forespurte område: bytes 32–47 |
| `bytes=-17,0-15` | Første forespurte område: siste 17 bytes |
| `bytes=32-` | Fra byte 32 til slutten |

Politikken for flere områder er én tilfredsstillbar forespurt del med
korrekt single-part Content-Range. Det påstås ikke multipart-støtte, og
adskilte deler sammenføyes ikke uten multipart-framing. Ugyldige og helt
utilfredsstillbare range-forespørsler er ikke godkjent av denne delmatrisen.

Alle åtte tilfeller kjøres gjennom sju statiske video-/audio-/download-
innganger for eier, fremmed eier, anonym og servernøkkel. Eier må få eksakte
bytes, 206, korrekt Content-Length, Content-Range og Accept-Ranges. De tre
andre aktørene avvises uten private entityheadere. Uavhengig B og ordinært
bibliotek kontrolleres, og produksjonens profiler/livssyklus og testserver
ryddes ved slutten.

Record-RangeEvidence.py kontrollerer de faktiske artefaktene mot den bevarte
SHA256-attesten fra NativePublisher. En komplett suffix-respons gir et
bevart originalobjekt også når Windows-fixturens opprydding fjerner den
syntetiske innfilen. Denne kopien må matche publiseringsattesten før noen
delområder godkjennes. DLL, produksjons-/fixture-/kontrollkilder, headere og
terminal Linux-eksport kontrolleres separat. Klientprøvene er beskrevet i [klientrapporten](CLIENTS-AND-PROVIDERS.md).
