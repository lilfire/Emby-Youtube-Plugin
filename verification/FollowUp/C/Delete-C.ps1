# Replaces the lifecycle's A profile deletion: delete while A's large original
# is being sent; the body must stop once the deletion is stored.
if($cEmbedded){
    $deleted=Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$subjects.a.Profile.Revision}
}else{
    $script:cDeleted=$null
    $deletionTransfer=CStream 'a' $subjects.a.Headers {$script:cDeleted=Call 'YouTubePlugin/MyProfile/Delete' $subjects.a.Headers Post @{ExpectedRevision=$subjects.a.Profile.Revision}}
    $deleted=$script:cDeleted
    CRow 'C profile deleted during large A transfer stops the body' ($deletionTransfer.Status -eq 200 -and $deletionTransfer.Received -lt $deletionTransfer.Length -and $deleted.State -eq 'Deleted') @{Received=$deletionTransfer.Received;Length=$deletionTransfer.Length;Failed=$deletionTransfer.Failed;State=$deleted.State}
}
