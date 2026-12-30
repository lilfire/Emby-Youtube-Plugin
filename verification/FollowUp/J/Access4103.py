"""Native user, device, event and delivery checks for the LinuxServer image."""
import html
import json
import time
import urllib.error
import urllib.request
import uuid
from contextlib import ExitStack

DENIED = (401, 403, 404)


def check_access(port, state, users, published, request, call, check):
    base = f'http://127.0.0.1:{port}/emby/'
    for owner, account in users.items():
        other = 'b' if owner == 'a' else 'a'
        own, foreign = published[owner], published[other]
        for claim in (owner, other):
            path = 'Library/VirtualFolders/Query?UserId=' + users[claim]['Id'] + '&Limit=100'
            status, raw = request(path, owner)
            if status in DENIED and claim == other:
                check(owner + ' foreign library claim denied', True)
                continue
            result = json.loads(raw)
            roots = {str(folder['ItemId']) for folder in result['Items']}
            public = {lib['LibraryId'] for lib in state['Libraries']}
            check(owner + ' folder visibility, claim ' + claim, status == 200 and public <= roots
                  and own['RootId'] in roots and foreign['RootId'] not in roots
                  and result['TotalRecordCount'] == len(roots))
        for path in ('Sync/Jobs', 'Sync/Targets'):
            check(owner + ' ' + path + ' own', request(path + '?UserId=' + account['Id'], owner)[0] == 200)
            check(owner + ' ' + path + ' foreign', request(path + '?UserId=' + users[other]['Id'], owner)[0] in DENIED)
        for viewer in (owner, other, None):
            headers = {'Range': 'bytes=-64'}
            if viewer:
                headers['X-Emby-Token'] = users[viewer]['Token']
            url = base + 'Videos/' + own['VideoId'] + '/stream.mp4?Static=true'
            try:
                with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=20) as response:
                    status, data = response.status, response.read()
            except urllib.error.HTTPError as error:
                status, data = error.code, error.read()
            expected = account['Content'][-64:]
            check(owner + ' suffix range ' + str(viewer), (status == 206 and data == expected)
                  if viewer == owner else status in DENIED and expected not in data)
        outcome = call('FollowUpB/GlobalControl', body=dict(Stamp=uuid.uuid4().hex, ItemId=int(own['VideoId'])))
        check(owner + ' private notification suppressed', outcome['NotificationDeliveries'] == 0)
    public = state['Libraries'][0]
    outcome = call('FollowUpB/GlobalControl', body=dict(Stamp=uuid.uuid4().hex, ItemId=int(public['VideoId'])))
    check('Public notification delivered', outcome['NotificationDeliveries'] == 1)
    check_websockets(port, state, users, published, call, check)
    config = call('System/Configuration/dlna')
    try:
        call('System/Configuration/dlna', body=dict(config, EnableServer=True, EnablePlayTo=False,
                                                    DefaultUserId=users['a']['Id']))
        check_dlna(base, public, published, call, check)
    finally:
        call('System/Configuration/dlna', body=config)


def check_websockets(port, state, users, published, call, check):
    from websockets.sync.client import connect
    with ExitStack() as stack:
        sockets = {}
        for account in state['Users']:
            owner = account['Owner']
            login = call('Users/AuthenticateByName', None, dict(Username=account['Name'], Pw=''))
            device = login['SessionInfo']['DeviceId']
            url = f"ws://127.0.0.1:{port}/embywebsocket?api_key={login['AccessToken']}&deviceId={device}"
            sockets[owner] = stack.enter_context(connect(url, open_timeout=10, close_timeout=1))
        stamp = uuid.uuid4().hex
        call('FollowUpB/Emit', body=dict(UserIds=[user['Id'] for user in users.values()],
             ItemIds=[int(item['VideoId']) for item in published.values()], Stamp=stamp))
        for owner, socket in sockets.items():
            deadline = time.monotonic() + 15
            while True:
                message = json.loads(socket.recv(timeout=max(0, deadline - time.monotonic())))
                if message.get('MessageType') == 'LibraryChanged' and message['Data'].get('FixtureControlStamp') == stamp:
                    break
            data = message['Data']
            ids = {str(value) for value in data.get('ItemsAdded', []) + data.get('ItemsUpdated', [])}
            check(owner + ' WebSocket receives only its private item', ids == {published[owner]['VideoId']})


def check_dlna(base, public, published, call, check):
    server = call('System/Info/Public')['Id']
    url = base + 'dlna/' + server + '/contentdirectory/control'
    service = 'urn:schemas-upnp-org:service:ContentDirectory:1'

    def soap(action, arguments):
        data = (f'<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body>'
                f'<u:{action} xmlns:u="{service}">{arguments}<Filter>*</Filter><StartingIndex>0</StartingIndex>'
                f'<RequestedCount>200</RequestedCount><SortCriteria></SortCriteria>'
                f'</u:{action}></s:Body></s:Envelope>')
        req = urllib.request.Request(url, data.encode(), {'SOAPAction': f'"{service}#{action}"', 'Content-Type': 'text/xml'})
        try:
            with urllib.request.urlopen(req, timeout=20) as response:
                return response.status, html.unescape(response.read().decode())
        except urllib.error.HTTPError as error:
            return error.code, html.unescape(error.read().decode())

    name = call('Items?ParentId=' + public['LibraryId'] + '&IncludeItemTypes=Video&Recursive=true')['Items'][0]['Name']
    status, text = soap('Browse', '<ObjectID>0</ObjectID><BrowseFlag>BrowseDirectChildren</BrowseFlag>')
    check('DLNA root browse', status == 200 and 'BrowseResponse' in text)
    criteria = '<SearchCriteria>upnp:class derivedfrom "object.item.videoItem"</SearchCriteria>'
    status, text = soap('Search', '<ContainerID>0</ContainerID>' + criteria)
    check('DLNA search returns public video only', status == 200 and 'SearchResponse' in text and name in text
          and all(item['Name'] not in text for item in published.values()))
    status, text = soap('Browse', f"<ObjectID>{public['VideoId']}</ObjectID><BrowseFlag>BrowseMetadata</BrowseFlag>")
    check('DLNA public metadata and resource', status == 200 and name in text and '<res ' in text)
    # Non-numeric IDs resolve to the native user root. Compare to an unknown
    # GUID because the special ObjectID 0 uses a different parent ID.
    status, root = soap('Browse', f'<ObjectID>{uuid.uuid4().hex}</ObjectID><BrowseFlag>BrowseMetadata</BrowseFlag>')
    check('DLNA unknown object fallback', status == 200 and 'BrowseResponse' in root and '<res ' not in root
          and all(item['Name'] not in root for item in published.values()))
    for owner, item in published.items():
        for key in ('VideoId', 'VideoGuid'):
            status, text = soap('Browse', f"<ObjectID>{item[key]}</ObjectID><BrowseFlag>BrowseMetadata</BrowseFlag>")
            check(owner + ' DLNA private ' + key + ' denied', item['Name'] not in text and '<res ' not in text
                  and item[key] not in text and (status in DENIED or 'Fault' in text
                  or (key == 'VideoGuid' and status == 200 and text == root)))
