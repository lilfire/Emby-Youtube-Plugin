"""Exercise each saved folder as its first video arrives on isolated Emby."""
import concurrent.futures
import importlib.util
import json
from pathlib import Path
import sys
import time

spec = importlib.util.spec_from_file_location('home', Path(__file__).with_name('Test-HomeInventory.py'))
home = importlib.util.module_from_spec(spec)
spec.loader.exec_module(home)
check = home.check


def exercise(fixture, users, call, request, read, restart, backup):
    public = json.loads((fixture / 'client-state.json').read_text())['Libraries'][0]
    source = int(public['VideoId'])

    def seed(stage):
        return call(home.load, body=dict(SourceId=source, ChannelStage=stage))['Ids']

    def listing(parent, expected, owners=('a', 'b')):
        for owner in owners:
            deadline = time.monotonic() + 6
            while True:
                result = call('Users/' + users[owner]['Id'] + '/Items?ParentId=' + ids[parent]
                              + '&SortBy=SortName&SortOrder=Ascending&Limit=10', owner)
                found = {str(row['Id']) for row in result['Items']}
                wanted = {ids[name] for name in expected}
                if found == wanted or found - wanted or time.monotonic() >= deadline:
                    break
                time.sleep(.15)
            if found != wanted or result['TotalRecordCount'] != len(expected):
                print('Returned', [k for k,v in ids.items() if v in found], len(found), result['TotalRecordCount'])
            check(owner + ' ' + parent + ' lists ' + str(expected), found == wanted and result['TotalRecordCount'] == len(expected))

    ids = seed(1)
    listing('ChannelTest', [])
    ids = seed(2)
    listing('ChannelTest', ['Direct'])
    listing('Direct', ['DirectVideo'])
    ids = seed(3)
    listing('ChannelTest', ['Direct', 'Grouped'])
    listing('Grouped', ['Videos'])
    listing('Videos', ['NestedVideo'])

    def fetch(route):
        order = 'Descending' if route == 'Years' else 'Ascending'
        return request(route + '?UserId=' + users['a']['Id'] + '&ParentId=' + ids['Direct']
                       + '&Recursive=true&SortBy=SortName&SortOrder=' + order + '&EnableImages=false&Limit=1', 'a')[0]

    routes = ('Genres', 'Studios', 'Tags', 'OfficialRatings', 'Containers', 'Years')
    with concurrent.futures.ThreadPoolExecutor(max_workers=len(routes)) as pool:
        for route, status in zip(routes, pool.map(fetch, routes)):
            check('Channel filter ' + route, status == 200)
    # A cached admin page can still submit the old flags. Neither may override a viewer.
    call('YouTubePlugin/SaveConfiguration', body=dict(ShowShorts=False, HideShorts=True))
    ids = seed(6)
    listing('Grouped', ['Videos', 'Shorts'])
    listing('Direct', ['DirectVideo', 'Reel'])
    profile = 'YouTubePlugin/MyProfile'
    check('No server override in profile limits', 'ShortsDisabled' not in call(profile, 'a')['Limits'])
    def toggle(hide):
        current = call(profile, 'a')
        saved = call(profile, 'a', dict(ExpectedRevision=current['Revision'], Channels=[], HideShorts=hide))
        check('Save Shorts setting without subscriptions', saved['HideShorts'] == hide and not saved['Channels'])
        check('Owner readback', call(profile, 'a')['HideShorts'] == hide and not call(profile, 'b')['HideShorts'])

    def filtered():
        listing('Grouped', ['Videos'], ('a',))
        listing('Grouped', ['Videos', 'Shorts'], ('b',))
        listing('Direct', ['DirectVideo'], ('a',))
        listing('Direct', ['DirectVideo', 'Reel'], ('b',))
        listing('Shorts', [], ('a',))
        listing('Shorts', ['ShortVideo'], ('b',))
        page = call('Users/' + users['a']['Id'] + '/Items?ParentId=' + ids['Direct']
                    + '&SortBy=SortName&SortOrder=Ascending&Limit=1', 'a')
        check('Shorts excluded before paging', page['TotalRecordCount'] == 1
              and str(page['Items'][0]['Id']) == ids['DirectVideo'])

    toggle(True)
    filtered()
    restart()
    filtered()
    toggle(False)
    listing('ChannelTest', ['Direct', 'Grouped'])
    listing('Direct', ['DirectVideo', 'Reel'])
    listing('Grouped', ['Videos', 'Shorts'])
    listing('Videos', ['NestedVideo'])


if __name__ == '__main__':
    if sys.argv[1:] != ['--linuxserver-4103']:
        raise SystemExit('Pass --linuxserver-4103 for the isolated Docker fixture')
    home.server.main(exercise=exercise, local_fixture_storage=True)
