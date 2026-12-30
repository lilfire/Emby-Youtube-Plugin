param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '../../PersonalChannels/NativeReadyHelpers.ps1')
if(-not $env:PERSONAL_YOUTUBE_TEST_ROOT -or (Test-Path $Output)){throw 'Owned fixture and fresh diagnostic output required'}
$results=[Collections.Generic.List[object]]::new()
try{
    Call 'PersonalChannelsFixture/ProductionServiceGate' $admin Post @{DisableExperimentalGuard=$true}|Out-Null
    $gate=Call 'FollowUpB/Global' $admin Post @{}
    if(-not $gate.DlnaInstalled){throw 'DLNA boundary missing'}
    $id=(Call 'System/Info/Public').Id
    $description=$client.GetStringAsync("$base/dlna/$id/description.xml").GetAwaiter().GetResult()
    $path=[regex]::Match($description,'<serviceType>urn:schemas-upnp-org:service:ContentDirectory:1</serviceType>[\s\S]*?<controlURL>([^<]+)</controlURL>').Groups[1].Value
    if(-not $path){throw 'Native description has no ContentDirectory'}
    $control="http://127.0.0.1:$IsolatedTestPort/"+$path.TrimStart('/')
    foreach($attempt in 1..3){
        $envelope='<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><u:Browse xmlns:u="urn:schemas-upnp-org:service:ContentDirectory:1"><ObjectID>0</ObjectID><BrowseFlag>BrowseDirectChildren</BrowseFlag><Filter>*</Filter><StartingIndex>0</StartingIndex><RequestedCount>200</RequestedCount><SortCriteria></SortCriteria></u:Browse></s:Body></s:Envelope>'
        $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post,$control)
        $message.Headers.TryAddWithoutValidation('SOAPAction','"urn:schemas-upnp-org:service:ContentDirectory:1#Browse"')|Out-Null
        $message.Content=[Net.Http.StringContent]::new($envelope,[Text.Encoding]::UTF8,'text/xml')
        $response=$null
        try{
            $response=$client.SendAsync($message).GetAwaiter().GetResult()
            $text=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            $results.Add(@{Attempt=$attempt;Status=[int]$response.StatusCode;BrowseResponse=$text.Contains('BrowseResponse');Fault=$text.Contains('Fault');Gate=(Call 'FollowUpB/Global')})
        }finally{if($response){$response.Dispose()};$message.Dispose()}
    }
}finally{
    $client.Dispose();$results.ToArray()|ConvertTo-Json -Depth 8|Set-Content $Output -Encoding UTF8
}
$results.ToArray()|ConvertTo-Json -Depth 8
