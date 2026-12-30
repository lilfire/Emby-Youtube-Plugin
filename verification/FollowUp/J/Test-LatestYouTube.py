"""One combined Home row on isolated Emby, with simulated YouTube responses."""
import importlib.util
import json
from pathlib import Path
import sys
import time

spec = importlib.util.spec_from_file_location('home', Path(__file__).with_name('Test-HomeInventory.py'))
home = importlib.util.module_from_spec(spec)
spec.loader.exec_module(home)
check = home.check


def browser(state, server_id):
    from playwright.sync_api import sync_playwright
    origin = 'http://127.0.0.1:' + str(home.server.PORT)
    name = next(account['Name'] for account in state['Users'] if account['Owner'] == 'a')
    with sync_playwright() as runner:
        edge = runner.chromium.launch(channel='msedge', headless=True,
            args=['--host-resolver-rules=MAP * ~NOTFOUND,EXCLUDE 127.0.0.1'])
        try:
            page = edge.new_page()
            page.route('**/*', lambda route: route.continue_() if route.request.url.startswith(origin + '/') else route.abort())
            page.set_default_timeout(15000)
            page.goto(origin + '/web/index.html#!/home')
            page.get_by_text(name, exact=True).first.click()
            page.get_by_text('My Media', exact=True).first.wait_for()
            page.get_by_text('Latest YouTube', exact=True).first.wait_for()
            page.get_by_text('Remote PRemotea002', exact=True).first.wait_for()
            check('Emby Web shows one combined Home row', page.get_by_text('Latest YouTube', exact=True).count() == 1
                  and 'Legacy shared TV' in page.locator('body').inner_text()
                  and 'PRemoteb' not in page.locator('body').inner_text())
            check('Emby Web skips the played video between two unplayed uploads',
                  'Remote PRemotea003' not in page.locator('body').inner_text()
                  and 'Remote PRemotea004' in page.locator('body').inner_text())
            page.close()
            common = Path(home.server.run('git', 'rev-parse', '--path-format=absolute', '--git-common-dir').decode().strip())
            admin = json.loads((common.parent / 'verification/WatchState/bin/emby-isolated/test-credentials.json')
                               .read_text(encoding='utf-8-sig'))
            page = edge.new_page()
            page.route('**/*', lambda route: route.continue_() if route.request.url.startswith(origin + '/') else route.abort())
            page.set_default_timeout(15000)
            web = origin + '/web/index.html#!/'
            page.goto(web + 'startup/manuallogin.html?serverId=' + server_id)
            user = page.locator('form input[type=text]:visible').first
            user.fill(admin['Name'])
            form = user.locator('xpath=ancestor::form')
            form.locator('input[type=password]').fill(admin['Password'])
            form.locator('button[type=submit]').click()
            page.get_by_text('My Media', exact=True).first.wait_for()
            page.goto(web + 'configurationpage?name=YouTubeConfiguration-settings7')
            page.locator('#chkShowLatestYouTubeOnHome:checked').wait_for(state='attached')
            check('Server settings distinguish combined and separate rows',
                  page.locator('#homeRowsDescription').is_visible()
                  and 'personal channels' in page.locator('#homeRowsDescription').inner_text()
                  and 'each shared channel' in page.locator('#channelRowsLabel').inner_text()
                  and not page.locator('#chkShowRootFoldersAtTopLevel').is_checked())
        finally:
            edge.close()


def exercise(fixture, users, call, request, read, restart, backup):
    runtime = 'FollowUpD/RefreshRuntime'
    call(runtime, body=dict(Action='StartRemote', SyntheticServerKey=True))
    save = 'YouTubePlugin/SaveConfiguration'
    check('Enable only Latest', call(save, body=dict(ShowLatestYouTubeOnHome=True,
          ShowRootFoldersAtTopLevel=False, SavedItems=''))['Saved'])

    def subscribe(owner):
        channels = ['UC' + key * 22 for key in ('ad' if owner == 'a' else 'b')]
        saved = call('YouTubePlugin/MyProfile', owner, dict(ExpectedRevision=0, Channels=channels))
        for _ in range(100):
            if call('YouTubePlugin/MyJob', owner)['State'] == 'Ready':
                return saved['Revision']
            time.sleep(.15)
        raise TimeoutError('personal videos')

    def route(owner):
        return 'Users/' + users[owner]['Id'] + '/'

    def rows(owner):
        sections = call(route(owner) + 'HomeSections?displayMode=mobile,desktop', owner)
        return [s for s in sections if s.get('Name') == 'Latest YouTube']

    def latest(owner):
        for _ in range(15):
            found = rows(owner)
            if found:
                check('One Latest YouTube row for ' + owner, len(found) == 1)
                return found[0]['Id']
            time.sleep(.3)
        raise AssertionError('Missing Latest YouTube for ' + owner)

    revision = subscribe('a')
    section = 'Sections/' + latest('a') + '/Items'

    def page(owner, start=0, limit=4):
        return call(route(owner) + section + f'?Limit={limit}&StartIndex={start}', owner)['Items']

    first = page('a')
    check('Personal-only row on cold Home', len(first) == 4 and all('PRemotea' in v['Name'] for v in first))
    check('Both personal channels', {v['Name'][:-3] for v in page('a', 0, 100)} == {'Remote PRemotea', 'Remote PRemoted'})
    check('No personal Home row on unrelated account', not rows('b'))
    # B uses a saved Home layout, A keeps the implicit default.
    call(route('b') + 'HomeSections', 'b', dict(SectionType='playlists', CustomName='Test playlists'))
    subscribe('b')
    check('Same title and ID for both users', section == 'Sections/' + latest('b') + '/Items')
    check('Different content by owner', all('PRemoteb' in v['Name'] for v in page('b')))
    for viewer in ('b', None):
        code, raw = request(route('a') + section, viewer)
        check('Forged or anonymous section denied', code in (401, 403, 404) and b'PRemotea' not in raw)
    check('Paged after sorting', page('a', 2, 2) == first[2:])
    check('Video detail without opening channel', call(route('a') + 'Items/' + first[0]['Id'], 'a')['Name'] == first[0]['Name'])
    for owner in ('a', 'b'):
        before = page(owner, limit=5)
        watched = before[0]['Id']
        mark = route(owner) + 'PlayedItems/' + watched
        call(mark, owner, {})
        check('Hide played personal video and fill the page by default ' + owner,
              [v['Id'] for v in page(owner)] == [v['Id'] for v in before[1:]])
        check('Mark unplayed restores personal video ' + owner,
              request(mark, owner, method='DELETE')[0] == 200 and page(owner)[0]['Id'] == watched)

    row = rows('b')[0]
    def save_playstate(query):
        call(route('b') + 'HomeSections', 'b', dict(Id=row['Id'], SectionType='latestmedia', Name=row['Name'],
             ParentId=row['ParentId'], CustomName=row['Name'], Query=query))

    watched = page('b')[0]['Id']
    call(route('b') + 'PlayedItems/' + watched, 'b', {})
    save_playstate(dict(IsPlayed=True))
    check('Explicit Played setting preserved', [v['Id'] for v in page('b')] == [watched])
    save_playstate({})  # Layout saved by the previous release without a playstate.
    check('Existing saved row also defaults to unplayed',
          rows('b')[0]['Query']['IsPlayed'] is False and watched not in [v['Id'] for v in page('b')])
    check('Enable shared channel', call(save, body=dict(SavedItems='UC' + 'c' * 22))['Saved'])
    state = json.loads((fixture / 'client-state.json').read_text())
    shared = call(home.load, body=dict(SourceId=int(state['Libraries'][0]['VideoId']), ChannelStage=7))
    for owner in ('a', 'b'):
        mixed = page(owner)
        check('Shared first, then own personal uploads ' + owner, len(mixed) == 4
              and mixed[0]['Id'] == shared['Id'] and all('PRemote' + owner in v['Name'] for v in mixed[1:]))
        check('Stable mixed paging ' + owner, page(owner, 1, 3) == mixed[1:])
    if '--web' in sys.argv:
        call(route('a') + 'PlayedItems/' + first[1]['Id'], 'a', {})
        browser(state, call('System/Info/Public')['Id'])
    mark = route('a') + 'PlayedItems/' + shared['Id']
    call(mark, 'a', {})
    check('Shared video hidden only for the viewer who watched it',
          len(page('a')) == 4 and all(v['Id'] != shared['Id'] for v in page('a'))
          and page('b')[0]['Id'] == shared['Id'])
    check('Mark unplayed restores shared video',
          request(mark, 'a', method='DELETE')[0] == 200 and page('a')[0]['Id'] == shared['Id'])
    call('YouTubePlugin/MyProfile/Delete', 'a', dict(ExpectedRevision=revision))
    check('Removing profile leaves shared row', [item['Id'] for item in page('a')] == [shared['Id']])
    check('Other account unchanged', len(page('b')) == 4)
    check('Disable Latest', call(save, body=dict(ShowLatestYouTubeOnHome=False))['Saved'])
    for _ in range(20):
        if not rows('b'):
            break
        time.sleep(.25)
    check('No managed rows after disabling', not rows('b') and not rows('a'))
    check('Saved layout preserved', any(s.get('Name') == 'Test playlists' for s in call(route('b') + 'HomeSections', 'b')))
    call(runtime, body=dict(Action='Stop'))


if __name__ == '__main__':
    if sys.argv[1:] not in (['--linuxserver-4103'], ['--linuxserver-4103', '--web']):
        raise SystemExit('Pass --linuxserver-4103 for the isolated Docker fixture')
    home.server.JOBS = True
    home.server.main(exercise=exercise, local_fixture_storage=True)
