# C – gjennomgang av endringer i delte filer (2026-10-15)

Kapittel 0 krever at endringer i delte filer kontrolleres av fileier eller
koordinator. Brukeren ba om at C skulle lukkes helt, så gjennomgangen er gjort
her i koordinatorrollen.

**Grunnlag:**

- Linje-for-linje-diff mot baseline-worktree-en (`-wt-Cbase`, uten C-endringer).
- Hele C-matrisen, Windows og Linux.
- Fileiernes egne regresjonsprøver, kjørt med kandidat-DLL `AC84BB39…`:

| Prøve (eier) | Observasjoner | Resultat |
|---|---|---|
| ItemLists InventoryRace (A) | 41 | bestått |
| ItemLists ResultRace (A) | 42 | bestått |
| ItemLists WriteRace (A) | 42 | bestått |
| ItemLists AfterWriteCheckRace (A) | 44 | bestått |
| ServiceGate WriteRace | 73 | bestått |
| ServiceGate PlaybackWriteRace | 75 | bestått |
| ServiceGate DownloadWriteRace | 76 | bestått |
| VideoStreams Full (D) | 76 | bestått |
| C-lease-prøvene | se SUMMARY.json | bestått |

## Fil for fil

| Fil (eier) | Vurdering |
|---|---|
| `PersonalYouTubeServiceReferenceGate.cs` (A) | Eierlåsen tas med `TryEnter(30 s)`, og hvis det ikke lykkes avvises forespørselen generisk. Tokenet hentes fra den samme autoriseringen som brukeren. Asset-scopet får eier, element og katalog. Writeren registreres som revocable bare når forespørselen har et asset-scope. Videosporet er uendret. **Godkjent.** |
| `PersonalYouTubeItemListGate.cs` (A) | `UserTokenActive` krever ett aktivt treff med samme token og samme konto. Skriverlåsen tas med tidsgrense. En revocable body (bare asset, uten kildelås) kontrolleres under låsen, og låsen slippes før skriving. Bodyen kontrollerer deretter selv per lesebit, og en avvisning går gjennom samme `Diagnose`/`DiscardPrivateResult`-sti som før. Lister og metadata holder låsen som før. **Godkjent.** |
| `PersonalYouTubeStaticSourceGate.cs` (D) | Valgfri verifisert leser. `Stable`-kontrollen før og etter er beholdt. Uten leser (video) er koden byte-identisk med før. **Godkjent.** |
| `PersonalYouTubeLifecycle.cs` (E) | Sletting av attesterte filer under den eksisterende eierlåsen, etter `DeleteMedia`/`DeleteStaging`. Slettingen gjelder bare attesterte filer under registrert rot, bare uten reparse point og bare når bytene stemmer. **Godkjent.** |
| `PersonalYouTubeNativeAccess.cs` (koordinator) | `ResolveInternalId` (lesing). `OwnImageLocation` er en ekstra avvisning, aldri en ekstra tillatelse. **Godkjent.** |
| `PersonalYouTubeTransferLease.cs` (koordinator) | `TryEnter` med samme semafor og samme `Waiting`-telling. `Enter` er uendret. **Godkjent.** |

## Kjent atferd

| Område | Atferd |
|---|---|
| Tidsgrense | 30 s gjelder nå alle gatede private forespørsler, også lister og metadata. Ved en svært lang native opprydding gir de 404 i stedet for å henge. |
| Ødelagt attestlager | Asset-forespørslene avvises (lukket ved feil). Oppryddingen ender som `CleanupFailed` og prøves igjen. Mediene er da allerede slettet. |
| Bildeplassering | Et privat bilde utenfor elementets metadatamappe eller mediemappe gir 404 også for eieren. |
| Tokensjekk | Én spørring mot autentiseringslageret per 64 KB i private asset-bodyer. |

Ingen av disse krever endring før commit.

Grenkandidaten `c-content-attestation` (bare C på HEAD, DLL `A54B1F30…`) er prøvd med de samme åtte
regresjonsprøvene fra fileierne, og alle består (se REGRESSION.json).
