# Integrering på main 2026-10-19

Koordinator integrerer A med de ferdige kildeoversikt-, barriere-, restore-
og discovery-leveransene i PrivateInventory, NextFive, NextFive2 og FinishFive.
Disse er nødvendige for A sitt dokumenterte støtteomfang, ikke en erklæring
om at kapitlene B eller D–J dermed er lukket. De opprinnelige delrapportene
og mislykkede prøvebevisene beholdes som historikk.

Alle 80 produksjonsinnganger i LATENCY-RELEASE-MANIFEST.json samsvarer byte
for byte med arbeidskopien før commit. Alle 104 fil-/SHA256-referanser i
det lokale release-manifestet og sluttmanifestet er lest og kontrollert uten
avvik. Dette binder integreringen til F62-kandidatens prøvde kildegrunnlag.
I-endringene er først integrert som 5de7754.

Et nytt snapshot i `bin/coordinator-main-20261019` har egne bin/obj for
produksjonsprosjektet og alle bygde testprosjekter. Pluginen og
PersonalChannelsFixture bygger i Release med null feil og advarsler.
Nettleserprøvene består 60/60, I-valideringen består, og J-pakkeverifikatoren
består 14/14 mot den eksisterende commitbundne prøvepakken.

INTEGRATION-READBACK.json registrerer kilde- og evidenssammenligningen og den
nye lokale byggartefakten. Det nye bygget er ikke en ny produksjonsprøve;
de 6 404 native observasjonene og Lilflix-prøven er de tidligere, hashbundne
kjøringene i sluttrapporten. Ingen ny installasjon, serverendring eller push
er utført ved integreringen.

Git normaliserer tekstlinjeslutt i dette prosjektet. Frosne manifester
beholder sine opprinnelige bytehasher; INTEGRATION-READBACK.json registrerer
også LF-normaliserte produksjonshasher for sammenligning med Git-objektene.
Den transitive rutegrafen lagres komprimert; den store, identiske
JSON-utpakkingen ignoreres som lokalt generert materiale.
