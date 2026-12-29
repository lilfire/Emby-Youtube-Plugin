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

    def listing(parent, expected):
        for owner in ('a', 'b'):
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
    restart()
    listing('ChannelTest', ['Direct', 'Grouped'])
    listing('Direct', ['DirectVideo'])
    listing('Grouped', ['Videos'])
    listing('Videos', ['NestedVideo'])


if __name__ == '__main__':
    if sys.argv[1:] != ['--linuxserver-4103']:
        raise SystemExit('Pass --linuxserver-4103 for the isolated Docker fixture')
    home.server.main(exercise=exercise, local_fixture_storage=True)
