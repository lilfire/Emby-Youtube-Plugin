function SyncStorageFailureControls {
    $storePath=Join-Path $root 'data/data/youtube-personal/sync-provenance.json'
    foreach($failureMode in @('Corrupt','Missing')){
        & $control -Stop|Out-Null
        $savedStore=[IO.File]::ReadAllBytes($storePath)
        try{
            if($failureMode -eq 'Corrupt'){[IO.File]::WriteAllText($storePath,'{',[Text.UTF8Encoding]::new($false))}
            else{Remove-Item -LiteralPath $storePath}
            & $control|Out-Null
            WaitBServer
            $deadline=[DateTime]::UtcNow.AddSeconds(45)
            do{
                try{
                    $references=Call 'PersonalChannelsFixture/ProductionServiceGate'
                    $sync=Call 'FollowUpB/Gate'
                    if($references.Error -eq 'UnsupportedSyncContract' -and $sync.Error -ne 'NotInitialized'){break}
                }catch{}
                Start-Sleep -Milliseconds 150
            }while([DateTime]::UtcNow -lt $deadline)
            Row @{Label="$failureMode required Sync store prevents private readiness after actual restart";Pass=-not $references.Installed -and -not $sync.Installed -and $references.Error -eq 'UnsupportedSyncContract';ReferenceGate=$references;SyncGate=$sync}
            foreach($actor in @('a','b','serverkey','anonymous')){
                $headers=if($actor -eq 'serverkey'){$admin}elseif($actor -eq 'anonymous'){@{}}else{$subjects[$actor].Headers}
                foreach($job in $jobs){
                    foreach($family in @('metadata','bytes')){
                        $path=if($family -eq 'metadata'){"Sync/Jobs/$($job.Id)"}else{"Sync/JobItems/$($job.ItemId)/File"}
                        $r=Request $path $headers
                        Row @{Label="$failureMode Sync store: $actor receives no retained $($job.Owner) $($job.Quality) $family";Status=$r.Status;Pass=$r.Status -in @(401,403,404) -and (Hash $r.Bytes) -ne $job.Hash -and -not $r.Text.Contains([string]$published[$job.Owner].Name)}
                    }
                }
            }
            foreach($job in $jobs){
                Row @{Label="$failureMode store does not delete or alter a retained $($job.Owner) $($job.Quality) output";Pass=(Test-Path -LiteralPath $job.OutputPath) -and (Get-FileHash -LiteralPath $job.OutputPath).Hash -eq $job.Hash}
            }
        }finally{
            & $control -Stop|Out-Null
            [IO.File]::WriteAllBytes($storePath,$savedStore)
            & $control|Out-Null
            WaitBServer
            $deadline=[DateTime]::UtcNow.AddSeconds(45)
            do{try{$guard=Call 'PersonalChannelsFixture/Guard';if($guard.Ready){break}}catch{};Start-Sleep -Milliseconds 150}while([DateTime]::UtcNow -lt $deadline)
            Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
            $deadline=[DateTime]::UtcNow.AddSeconds(30)
            do{try{$references=Call 'PersonalChannelsFixture/ProductionServiceGate';if($references.Installed){break}}catch{};Start-Sleep -Milliseconds 150}while([DateTime]::UtcNow -lt $deadline)
            Row @{Label="$failureMode store restored bytes recover all private controls after restart";Pass=[bool]$references.Installed}
        }
        foreach($job in $jobs){
            # Installation readiness is earlier than a coherent native source
            # snapshot after restart. Bound recovery time; a successful response
            # with incorrect bytes must fail immediately, never be retried away.
            $repairAttempts=[Collections.Generic.List[object]]::new()
            $repairDeadline=[DateTime]::UtcNow.AddSeconds(10)
            do{
                $r=Request "Sync/JobItems/$($job.ItemId)/File" $subjects[$job.Owner].Headers
                $matches=(Hash $r.Bytes) -eq $job.Hash
                $repairAttempts.Add(@{Status=$r.Status;MatchesExpectedBytes=$matches})
                if($r.Status -ne 404 -or [DateTime]::UtcNow -ge $repairDeadline){break}
                Start-Sleep -Milliseconds 100
            }while($true)
            if($r.Status -ne 200){
                @{Mode=$failureMode;Owner=$job.Owner;Quality=$job.Quality;Status=$r.Status;
                  SyncGate=(Call 'FollowUpB/Gate');ReferenceGate=(Call 'PersonalChannelsFixture/ProductionServiceGate');
                  NativeJob=(JobData $job.Id)}|ConvertTo-Json -Depth 12|Set-Content (Join-Path $root 'sync-repair-diagnostic.json') -Encoding UTF8
            }
            Row @{Label="$failureMode store repair restores exact $($job.Owner) $($job.Quality) owner bytes";Status=$r.Status;Pass=$r.Status -eq 200 -and $matches;RecoveryAttempts=$repairAttempts.ToArray();RecoveryDeadlineSeconds=10}
        }
    }
}
