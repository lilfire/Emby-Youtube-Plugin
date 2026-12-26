"""Restart only the exact owned native test server, preserving its private store."""
import os, pathlib, subprocess, time


def restart(fixture, linux, container, docker_command, inspect_container, ready):
    fixture = pathlib.Path(fixture).resolve(strict=True)
    if linux:
        before = inspect_container()
        assert before['State']['Running'] and before['Name'] == '/'+container
        mounts = [m for m in before['Mounts'] if m['Destination'] == '/config/data/youtube-personal']
        assert len(mounts) == 1 and mounts[0]['Type'] == 'volume'
        volume = mounts[0]['Name']
        assert volume.startswith('codex-emby-d-private-')
        subprocess.run(docker_command(['restart', '--time', '10', container]), check=True,
                       stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, timeout=45)
        after = inspect_container()
        assert after['Id'] == before['Id'] and after['State']['Running']
        assert any(m['Type'] == 'volume' and m['Name'] == volume and m['Destination'] == mounts[0]['Destination'] for m in after['Mounts'])
        assert after['State']['StartedAt'] != before['State']['StartedAt'] and after['State']['Pid'] != before['State']['Pid']
        proof = dict(SameOwnedContainer=True, PersistentVolume=volume, NativeProcessReplaced=True,
                     BeforeStartedAt=before['State']['StartedAt'], AfterStartedAt=after['State']['StartedAt'])
    else:
        assert pathlib.Path(os.environ['PERSONAL_YOUTUBE_TEST_ROOT']).resolve() == fixture
        repo = pathlib.Path(__file__).resolve().parents[4]
        control = repo/'verification/EmbyFixture/Start-IsolatedServer.ps1'
        before = int((fixture/'server.pid').read_text(encoding='utf-8-sig').strip())
        for flags in (['-Stop'], []):
            # Start-Process can pass an inherited pipe handle to Emby. Waiting
            # for pipe EOF then outlives PowerShell and even its timeout kill.
            # A task-local file keeps control completion independent of the
            # long-running native child's inherited handles.
            with (fixture/'native-recovery-control.stderr.txt').open('ab') as errors:
                subprocess.run(['powershell.exe', '-NoProfile', '-File', str(control), *flags], check=True,
                               stdout=subprocess.DEVNULL, stderr=errors, timeout=45)
        after = int((fixture/'server.pid').read_text(encoding='utf-8-sig').strip())
        assert after != before
        proof = dict(SameOwnedFixture=True, NativeProcessReplaced=True, PreviousPID=before, CurrentPID=after)
    deadline = time.monotonic()+75
    while time.monotonic() < deadline:
        try:
            if ready(): return proof
        except Exception:
            pass
        time.sleep(.25)
    raise RuntimeError('Owned native restart did not restore public/API readiness')
