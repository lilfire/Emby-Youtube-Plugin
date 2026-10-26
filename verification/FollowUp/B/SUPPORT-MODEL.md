# Tilgangsmodell for B

Kontrollene installeres ved vanlig pluginstart. Administratorstatusen
`YouTubePlugin/PersonalServerStatus` viser Sync, varsler, Sessions, globale
utganger og live hver for seg. Nye private forespørsler krever verifiserte
native kontrakter og aktive kontroller. Test-fixturens gamle, konkurrerende
Sync-observatører er fjernet fra kjeden under produksjonsprøvene.

| Inngang | Privat støtte og avgrensning |
|---|---|
| Sync/app-nedlasting | Autentisert eier, aktiv samling/generasjon, gyldig native mål og varig kilde-/utdataattest. Original og native konverterte filer leveres gjennom kontrollerte HTTP-skrivere. |
| Servermappe/cloud-Sync | Private kilder avvises. Offentlige kontrollfiler sendes og slettes gjennom faktiske native provider-kjeder. |
| Live Open/MediaInfo/Close | Kilden må være en publisert, innholdsattestert lokal fil. Tilfeldige referanser bindes til nøyaktig native bruker, token, enhet, session, consumer og generasjon. Deling mellom private consumers tillates ikke. |
| Live-bytes | Endelige, lokale filer fryses før native bruk. Native HTTP leverer kontrollerte bytes og områder. Privat progressiv konvertering bruker Embys faktiske FFmpeg-kjede og et separat, eid utdatakatalogsett. Resultatet ferdigstilles, fryses og attesteres før bytes sendes. |
| Andre live-former | Ingen privat transporttillatelse for uendelige eller eksterne provider-kilder eller adaptiv HLS. Rå private live-ID-er kan ikke brukes som alternativ tilgang gjennom audio-/HLS-oppslag. Dette lukker ikke hele kapittel D. |
| Sessions/køer/fjernstyring | Eier-/kildekontroll gjelder både forespørsel, beregnet JSON/XML-snapshot og faktisk skriver. En tidligere offentlig session må kontrolleres igjen hvis den blir privat før utsending. |
| Varsler/controllers | Mottaker og native legitimasjon kontrolleres ved faktiske WebSocket- og controller-utganger. Naturlige bibliotek-/jobbvarsler og Ready-mål har samme eier-/generasjonskrav. |
| Globale varsler, aktivitet og DLNA | Utganger uten entydig autentisert eier får ikke private elementer. En konfigurert DLNA-standardbruker eller administrator gir ingen privat tillatelse. Offentlig discovery, SOAP og ressursutlevering har positive kontroller. |

En server-API-nøkkel er ikke en personlig eieridentitet. En oppgitt `UserId`,
enhets-ID eller consumer kan ikke erstatte faktisk autentisering.

Tilbakekalling gjelder nye serverutleveringer og neste kontrollerte leseblokk.
En allerede startet HTTP-respons avbrytes; bytes som allerede er mottatt kan
ikke tas tilbake. Kopier som en klient allerede har lastet ned og bruker uten
serverkontakt, er utenfor servergarantien.

Sync-/live-opprydding sletter egne, journalførte utdata og midlertidige innfiler.
Den sletter ikke den publiserte originalen. Opprydding av publikasjonen tilhører
profilens produksjonslivssyklus. Testens terminale opprydding etter kontosletting
utfører dette uttrykkelig og er ikke bevis for automatisk originalsletting ved
native kontosletting.

Manglende eller skadet påkrevd Sync-lager gir avslag på beholdte metadata og
filreferanser etter restart. HTTP-kontrollen installeres før lageret leses.
Uverifiserte eksisterende filer bevares til lageret kan repareres; de gjøres
ikke tilgjengelige og får ingen ny innholdsattest ved selvhashing.

Prøvene bruker Emby 4.10.1.0 og pinnede native kontrakter. Windows har faktiske
provider-, FFmpeg-, HTTP-, varsel-, session- og DLNA-prøver. Linux/amd64 har nå
også beståtte live/provider-/FFmpeg-/HTTP-/restart-, varsel-, session- og
controller-sluttprøver. Historiske native Sync-/avbruddsbevis beholdes separat.
Se [sluttstatus](FINAL-STATUS.md) og [manifest](B-CLOSURE-MANIFEST.json).
Et installert kontrollsett garanterer ikke umiddelbar referansetilgjengelighet
under oppstart/gjenoppretting; den endelige lagerprøven krever eksakte eierbytes
innen ti sekunder. Ett tidligere umiddelbart 404 er bevart i diagnostikken.
Ingen fysisk offisiell klient, push-leverandørsky, radio-/tunerhardware eller
produksjonsserver er brukt.
