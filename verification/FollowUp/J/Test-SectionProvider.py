"""Isolated provider serving its own typed page outside native Emby queries."""
import importlib.util
import json
from pathlib import Path
import sys

spec = importlib.util.spec_from_file_location('home', Path(__file__).with_name('Test-HomeInventory.py'))
home = importlib.util.module_from_spec(spec)
spec.loader.exec_module(home)
check = home.check


def exercise(fixture, users, call, request, read, restart, backup):
    state = json.loads((fixture / 'client-state.json').read_text())
    library = next(row for row in state['Libraries'] if row['Owner'] == 'a')
    public = str(library['VideoId'])
    call('YouTubePlugin/MyProfile', 'a', dict(ExpectedRevision=0, Channels=['UC' + 'a' * 22]))
    source = call('FollowUpB/Publish', body=dict(OwnerUserId=users['a']['Id'],
                  Source=library['Folder'] + '/PrivateNativeVideo_a_client.mp4', VideoId='JSectionAA1'))
    private = str(source['VideoId'])
    check('Published private source', source['ContentProofRecorded'])

    seed = dict(PublicId=public, PrivateId=private)

    def install():
        response = call('FollowUpD/SectionProvider', body=seed)
        check('Installed independent provider', response['Ready'])
        seed.update(PrivateGuid=response['PrivateGuid'], PrivatePath=response['PrivatePath'])

    def page(label, actor, case, expected, claimed=None):
        route = 'Users/' + users[claimed or actor]['Id'] + '/Sections/provider_' + case + '/Items?Limit=12'
        status, raw = request(route, actor)
        body = json.loads(raw) if status == 200 else {}
        ids = [str(item['Id']) for item in body.get('Items', [])]
        check(f'{label} {actor} {case} status {status} count {len(ids)}', status == 200 and ids == expected
              and body.get('TotalRecordCount') == len(expected)
              and (private in expected or b'Private' not in raw))

    install()
    visible = [public, '-750001']
    complete = [public, private, '-750001', '-750002']
    page('owner', 'a', 'mixed', complete)
    page('foreign', 'b', 'mixed', visible)
    page('forged subject', 'b', 'mixed', visible, 'a')
    page('unmodified shared page', 'a', 'mixed', complete)
    page('private only', 'b', 'only', [])
    page('alias and nested private path', 'b', 'references', ['-750001'])
    page('empty', 'b', 'empty', [])
    page('unknown total', 'b', 'paged', ['-750001'])
    for phase in ['deleted', 'restart']:
        if phase == 'deleted':
            profile = call('YouTubePlugin/MyProfile', 'a')
            call('YouTubePlugin/MyProfile/Delete', 'a', dict(ExpectedRevision=profile['Revision']))
        else:
            restart()
            install()
        page(phase, 'a', 'mixed', visible)
        page(phase, 'b', 'mixed', visible)
        page(phase, 'a', 'only', [])
        page(phase, 'a', 'references', ['-750001'])


if __name__ == '__main__':
    if sys.argv[1:] != ['--linuxserver-4103']:
        raise SystemExit('Pass --linuxserver-4103 for the isolated Docker fixture')
    home.server.main(exercise=exercise, local_fixture_storage=True)
