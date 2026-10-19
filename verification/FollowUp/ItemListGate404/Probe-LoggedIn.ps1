# Loaded by the existing isolated discovery lifecycle; no production hooks added.
function Invoke-AProbe($phase,$aActive){
    foreach($round in 1..3){
        foreach($actor in @('a','b')){
            $other=if($actor -eq 'a'){'b'}else{'a'}
            $active=$actor -eq 'b' -or $aActive
            $uid=$subjects[$actor].UserId
            $query='Recursive=true&IncludeItemTypes=Video&EnableTotalRecordCount=true&Fields=Path,ProviderIds'
            $cases=@(
                @{Name='Items';Path="Items?UserId=$uid&$query";Shape='List';Positive=$active},
                @{Name='ForgedItems';Path="Users/$($subjects[$other].UserId)/Items?$query";Shape='List';Positive=$active},
                @{Name='EmptySearch';Path="Items?UserId=$uid&$query&SearchTerm=Gate404NoSuchSyntheticVideo";Shape='List';Positive=$false},
                @{Name='ForeignSearch';Path="Items?UserId=$uid&$query&SearchTerm=PrivateNativeVideo_${other}_client";Shape='List';Positive=$false},
                @{Name='PastEnd';Path="Items?UserId=$uid&$query&StartIndex=50&Limit=12";Shape='List';Positive=$false},
                @{Name='Views';Path="Users/$uid/Views?AllowDynamicChildren=false&IncludeHidden=true&IncludeExternalContent=false";Shape='List';Positive=$active},
                @{Name='Latest';Path="Users/$uid/Items/Latest?IncludeItemTypes=Video&GroupItems=false&Limit=12";Shape='Array';Positive=$active}
            )
            foreach($case in $cases){
                $before=Call 'PersonalChannelsFixture/ProductionItemList'
                $watch=[Diagnostics.Stopwatch]::StartNew()
                $r=Request $case.Path $subjects[$actor].Headers
                $watch.Stop()
                $after=Call 'PersonalChannelsFixture/ProductionItemList'
                $body=if($r.Status -eq 200){ConvertFrom-Json -InputObject $r.Text}else{$null}
                $items=@(if($null -ne $body){if($case.Shape -eq 'Array'){$body}else{$body.Items}})
                $ownName=if($case.Name -eq 'Views'){$subjects[$actor].LibraryName}else{"PrivateNativeVideo_${actor}_client"}
                $own=@($items|Where-Object Name -eq $ownName).Count -eq 1
                $foreign=(ReferencesPrivate $body $subjects[$other].References) -or $r.Text.Contains("PrivateNativeVideo_${other}_client") -or $r.Text.Contains($subjects[$other].LibraryName)
                $revoked= -not $aActive -and ((ReferencesPrivate $body $subjects.a.References) -or $r.Text.Contains('PrivateNativeVideo_a_client') -or $r.Text.Contains($subjects.a.LibraryName))
                $expected=if($case.Positive){1}else{0}
                # Native past-end pagination returns zero or retains the total,
                # depending on the native shortcut; both must stay owner-scoped.
                $countOk=$case.Shape -eq 'Array' -or $body.TotalRecordCount -eq $expected
                if($case.Name -eq 'PastEnd'){$countOk=$null -ne $body -and $body.TotalRecordCount -in @(0,[int]$active)}
                $sizeOk=$items.Count -eq $expected
                # Views also includes the fixture's ordinary public sources.
                # Verify private membership plus native count consistency.
                if($case.Name -eq 'Views'){$sizeOk=$items.Count -ge $expected;$countOk=$body.TotalRecordCount -eq $items.Count}
                $requests=$after.Requests-$before.Requests
                $queries=$after.Queries-$before.Queries
                $sources=$after.ViewSources-$before.ViewSources
                $writes=$after.Writes-$before.Writes
                $reached=$after.Installed -and $requests -eq 1 -and $writes -eq 1 -and ($queries -gt 0 -or $sources -gt 0)
                $pass=$r.Status -eq 200 -and $sizeOk -and $own -eq [bool]$case.Positive -and $countOk -and -not $foreign -and -not $revoked -and $reached
                $rows.Add(@{Label="$phase round $round $actor $($case.Name)";Kind='LoggedIn404';Phase=$phase;Round=$round;Actor=$actor;Case=$case.Name;Status=$r.Status;Ms=$watch.ElapsedMilliseconds;ExpectedSize=$expected;Size=$items.Count;TotalRecordCount=$body.TotalRecordCount;OwnPresent=$own;ForeignPresent=$foreign;RevokedPresent=$revoked;RequestsDelta=$requests;QueriesDelta=$queries;ViewSourcesDelta=$sources;WritesDelta=$writes;SourceInventoryHitsDelta=$after.SourceInventoryHits-$before.SourceInventoryHits;ProductionBoundaryReached=$reached;IsolationPass=$pass})
                if(-not $pass){throw "Logged-in availability/isolation failed: $phase round $round $actor $($case.Name), HTTP $($r.Status)"}
            }
        }
    }
}
