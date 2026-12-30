"""Explicit per-route chapter A decisions; reject any unclassified A DTO."""
import pathlib,csv,json,re,hashlib,gzip,collections
HERE=pathlib.Path(__file__).resolve().parent
ROOT=HERE.parents[3]
original=list(csv.DictReader((HERE.parent/'ROUTES.csv').open(encoding='utf-8-sig')))
graph_path=HERE/'NATIVE-TRANSITIVE-ROUTES.json'
graph=json.loads(graph_path.read_text(encoding='utf-8-sig'))
runtime=json.loads((HERE/'bin/RELEASE-ROUTE-SURFACE/runtime-audit.json').read_text(encoding='utf-8-sig'))
runtime_by_key={(x['Request'],x['Path'],x.get('Verbs') or 'ANY (attribute default)'):x for x in runtime['Routes']}
static_by_key={(x['DTO'],x['Route'],x['Verbs']):x for x in graph['Routes']}
surface=json.loads((HERE/'RELEASE-ROUTE-SURFACE.json').read_text())
surface_by_route=collections.Counter(x['Route'] for x in surface['SurfaceObservations'])
rules={}
def rule(names,status,scope,evidence):
    for name in names.split():
        assert name not in rules,name
        rules[name]=(status,scope,evidence)
rule('GetItems','prøvd','Native kilder før count/paging; blandede Movie-sider, sortering/played/favorite; autentisert subjekt, sletting/omstart.','RELEASE-LARGE-ITEMS.json;RELEASE-NATIVE.json')
rule('GetItem','prøvd','Begge native direkte metadataaliaser; faktisk eierinnhold, fremmed/revoked avslag uten entity-headere.','RELEASE-DISCOVERY-FACETS.json')
rule('GetSuggestedItems','prøvd','Native forslag med eksakte eier/offentlige kilder/count, fremmed negativ, UserId/sletting/omstart.','RELEASE-CORE-DISCOVERY.json')
rule('MoveItem','prøvd','Native spilleliste-Move med kilde-/eierkontroll og persisted state.','RELEASE-PLAYLIST-CONTRACT.json')
rule('GetLatestMedia GetItemCounts','prøvd','Native eier/offentlig positiv, fremmed negativ, faktisk query/result/skriver.','RELEASE-NATIVE.json;RELEASE-CORE-DISCOVERY.json;RELEASE-LOAD.json')
rule('GetUserViews','prøvd','Eksakte native røtter/Playlists, arraytotal; paging ignoreres.','RELEASE-VIEWS-COUNTS.json;RELEASE-LOAD.json')
rule('GetHomeSections GetSectionItems GetRootFolder GetResumeItems GetAncestors GetMediaFolders GetSelectableMediaFolders','prøvd','Native eier/offentlig kilde, fremmed referanse, autentisert subjekt; konkrete familier i bevisene.','RELEASE-FOLDER-DISCOVERY.json;HOME-SETTINGS-SUBJECTS.json;FINAL-18-WRITERS-PROFILE.json;FINAL-18-WRITERS-LOGOUT.json;FINAL-18-WRITERS-DISABLED.json')
rule('GetVirtualFolders GetVirtualFoldersResult','prøvd','Ordinær oppdagelse filtreres før native count/paging. Ekte administrator beholder native administrasjonsinventar.','RELEASE-DISCOVERY-FACETS.json;RELEASE-ROUTE-SURFACE.json')
rule('GetGenres GetGenre GetStudios GetStudio GetTags GetPersons GetPerson GetArtists GetAlbumArtists GetArtist GetMusicGenres GetMusicGenre GetArtistPrefixes GetPersonCredits','prøvd','Native navn/ID/Credits med meningsfulle Movie/Audio-kilder, eier/offentlig positiv, fremmed negativ; ikke universell medietypestøtte.','RELEASE-NATIVE.json;RELEASE-CORE-DISCOVERY.json;RELEASE-PERSONSCALE.json;RELEASE-PERSONMUTATION.json')
rule('GetYears GetOfficialRatings','prøvd','Rekursive native Movie-kilder; ikke-rekursiv Years med null-årsfeil har ikke positiv støtte.','RELEASE-NATIVE.json')
rule('GetMovieRecommendations','prøvd','Fire faktisk produserte native kategorier; Movie/Trailer/Program; cacheadapter uten ny query avvises, ikke organisk cachetreffbevis.','RELEASE-NATIVE.json;RECOMMENDATION-NATIVE-IL.json')
rule('GetSimilarItems','prøvd','Alle sju aliaser med Movie-frø; artist-/albumfrø eksplisitt ikke støttet.','RELEASE-SIMILAR.json;RELEASE-NATIVE.json')
rule('CreatePlaylist AddToPlaylist RemoveFromPlaylist GetPlaylistItems GetAddToPlaylistInfo','prøvd','Native Video og avgrenset legacy Audio; nye/gamle lister, avledet klassifisering, commit, removal, sletting/omstart. Øvrige importer har ingen privat støtteerklæring. Kald Audio hadde ett bevart 404 før native commit; generell kald Audio-tilgjengelighet er ikke godkjent.','RELEASE-PLAYLIST-CONTRACT.json;RELEASE-LEGACY-PLAYLISTS.json;AUDIO-CREATE-READBACK.json;AUDIO-COLD-CREATE-DIAGNOSTIC.json;AUDIO-CREATE-FAILURE-DIAGNOSTIC.json;RELEASE-PLAYLIST-HOOKS.json;RELEASE-WINDOWS-PLAYLISTS.json')
rule('MarkPlayedItem MarkUnplayedItem MarkFavoriteItem UnmarkFavoriteItem UpdateUserItemRating DeleteUserItemRating UpdateUserData','prøvd','Faktisk lagret userdata og autentisert subjekt; native rating-set er no-op. Tilbakekalling ved faktisk skriver.','RELEASE-USERDATA-SUBJECTS.json;MUTATION-CONTRACT-BASELINE-EVIDENCE.json;USERDATA-SUBJECT-BASELINE-EVIDENCE.json;RELEASE-USERDATA-WRITER-*.json')
rule('RefreshItem','prøvd','Privat blad: kildekontroll ved faktisk QueueRefresh. Privat rekursiv folder-refresh eksplisitt ikke støttet.','RELEASE-REFRESH-SECURITY.json')
rule('SaveHomeSection DeleteHomeSections MoveHomeSections ClearRecentlySearched ReportItemsSearched','prøvd','Autentisert subjekt, faktisk native home-/searched-state; fremmede private referanser avvises. Void-handler har ingen privat response entity.','HOME-SETTINGS-SUBJECTS.json;RELEASE-DISCOVERY-FACETS.json')
rule('GetContainers GetItemTypes GetPrefixes','prøvd','Native eier/offentlig source-positive; blandet svar lik allowed-only, foreign-only uten verdier/count, UserId/sletting/omstart.','RELEASE-DISCOVERY-FACETS.json')
rule('GetAudioCodecs GetAudioLayouts GetStreamLanguages GetExtendedVideoTypes GetVideoCodecs GetSubtitleCodecs','prøvd','Distinkte faktiske MediaStreams2-metadata og native SQL-aggregater; ingen decoder-/playbackpåstand.','EXTENDED-CODEC-DISCOVERY.json;CODEC-SQL-CONTRACT-COMPARISON.json')
source=(ROOT/'src/Emby/AccessControl/PersonalYouTubeUnsupportedReferences.cs').read_text(encoding='utf-8-sig')
unsupported=re.findall(r'"([^"]+)"',source.split('UnsupportedReferenceDtos={',1)[1].split('};',1)[0])
rule(' '.join(x.rsplit('.',1)[-1] for x in unsupported),'ikke støttet','Personlig referanse avvises før native dispatch også for eier/admin; offentlig native fil/tagg har faktiske positivkontroller.','UNSUPPORTED-REFERENCES-VALID-PUBLIC.json')
rule('GetGameGenre GetGameGenres','ikke relevant for A','Native GameGenre krever Game-kilder; YouTube publiserer Video/Movie, ingen GameGenre-relasjon. Tom liste/ugyldig navn er ikke positiv privat Game-støtte.','RELEASE-ROUTE-SURFACE.json;NATIVE-TRANSITIVE-ROUTES.json.gz')
rule('GetSearchHints GetGroupingOptions','ikke relevant for A','Auditerte obsolete/native handlere returnerer konstant Array.Empty; ingen item-kilde. Native HTTP 200 med [] er kontrollert.','RELEASE-ROUTE-SURFACE.json;NATIVE-TRANSITIVE-ROUTES.json.gz')
rule('GetIntrosDebugInfo GetPhyscialPaths','ikke relevant for A','Native serveradministrasjon; ordinære kontoer avvises 403. Ingen påstand om å skjule serveradministrasjon for ekte admin.','RELEASE-ROUTE-SURFACE.json;NATIVE-TRANSITIVE-ROUTES.json.gz')
rule('GetLibraryOptionsInfo','ikke relevant for A','Globale provider-/bibliotekvalg etter content type, ingen privat item-kilde.','RELEASE-ROUTE-SURFACE.json;NATIVE-TRANSITIVE-ROUTES.json.gz')
rule('GetMasterHlsVideoPlaylist GetMasterHlsAudioPlaylist GetVariantHlsVideoPlaylist GetLiveSubtitlePlaylist GetSubtitlePlaylist GetDownload','ikke relevant for A','Transport/bytes eies av kapittel D (HLS/Download); A alene gir ingen transportgodkjenning.','../../D/REPORT.md')
rule('SearchRemoteSubtitles GetRemoteSearchImage','ikke relevant for A','Ekstern bilde-/underteksttransport eies av kapittel C; ingen privat støtteerklæring fra A.','../../C/REPORT.md')
rows=[]
for old in original:
    row=dict(old);short=old['DTO'].rsplit('.',1)[-1]
    relevant=not old['Status'].startswith('ikke relevant') or short in ('GetSuggestedItems','MoveItem')
    if relevant:
        status,scope,evidence=rules[short]
        row.update(Status=status,Limitation=scope,Evidence=evidence)
    else:row['Evidence']='../ROUTES.csv'
    key=(old['DTO'],old['Route'],old['Verbs'])
    actual=runtime_by_key.get(key)
    if not actual:raise AssertionError('Runtime alias missing: '+str(key))
    row['RuntimeMethodHashes']=' | '.join(x.get('BodyHash','') for x in actual['Methods'])
    roots=static_by_key.get(key,{}).get('Handlers',[])
    if relevant and not roots:raise AssertionError('A route graph missing: '+str(key))
    row['TransitiveGraphRoots']=' | '.join(roots)
    row['NativePipelineRoots']='NATIVE-TRANSITIVE-ROUTES.json.gz:PipelineRoots (dispatcher, factory, StreamWriter/FileWriter/EmptyHttpResult and NetCoreResponse; static graph, separate runtime evidence)'
    row['RuntimeSurfaceRequests']=surface_by_route[old['Route']]
    row['EvidenceRows']='See named evidence; source tests and runtime surface are separate'
    row['FailedAssertions']='Historical failures preserved; release manifest validates passing candidate only'
    rows.append(row)
with (HERE/'ROUTE-CLOSURE.csv').open('w',encoding='utf-8-sig',newline='') as f:
    writer=csv.DictWriter(f,fieldnames=list(rows[0]));writer.writeheader();writer.writerows(rows)
with gzip.GzipFile(str(HERE/'NATIVE-TRANSITIVE-ROUTES.json.gz'),'wb',mtime=0) as stream:stream.write(graph_path.read_bytes())
print(json.dumps(dict(Routes=len(rows),OriginallyRelevant=sum(not r['Status'].startswith('ikke relevant') for r in original),Decisions=dict(collections.Counter(x['Status'] for x in rows))),ensure_ascii=False))
