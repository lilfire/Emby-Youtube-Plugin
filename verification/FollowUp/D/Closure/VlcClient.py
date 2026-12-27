"""Play an isolated localhost resource via the installed libVLC player, headless."""
import ctypes as c
import hashlib
import json
import os
from pathlib import Path
import sys
import time
from urllib.parse import urlsplit

def play(url, seek, to_end):
    uri = urlsplit(url)
    assert (uri.scheme, uri.hostname, uri.port) in [('http', '127.0.0.1', port) for port in (18180, 18182)]
    assert uri.path.lower().startswith('/emby/') and not uri.username and not uri.password
    directory = Path(os.environ['ProgramFiles'])/'VideoLAN/VLC'
    library = directory/'libvlc.dll'
    dll_dir = os.add_dll_directory(str(directory))
    vlc = c.CDLL(str(library))
    ptr, num, string, ticks = c.c_void_p, c.c_int, c.c_char_p, c.c_int64

    def bind(name, result, *args):
        function = getattr(vlc, 'libvlc_'+name)
        function.argtypes = args
        function.restype = result
        return function

    args = [b'--verbose=2', b'--ignore-config', b'--no-video-title-show', b'--avcodec-hw=none',
            b'--aout=dummy', b'--vout=dummy', b'--network-caching=250']
    instance = bind('new', ptr, num, c.POINTER(string))(len(args), (string*len(args))(*args))
    assert instance
    media = bind('media_new_location', ptr, ptr, string)(instance, url.encode())
    assert media
    player = bind('media_player_new_from_media', ptr, ptr)(media)
    assert player
    bind('media_release', None, ptr)(media)
    position = bind('media_player_get_time', ticks, ptr)
    duration = bind('media_player_get_length', ticks, ptr)
    state = bind('media_player_get_state', num, ptr)
    seekable = bind('media_player_is_seekable', num, ptr)
    set_time = bind('media_player_set_time', None, ptr, ticks)
    width, height = 160, 90
    pixels = (c.c_uint8*(width*height*4))()
    colors = []
    frames = []

    @c.CFUNCTYPE(ptr, ptr, c.POINTER(ptr))
    def lock(_, planes):
        planes[0] = c.addressof(pixels)
        return 1

    @c.CFUNCTYPE(None, ptr, ptr)
    def display(_, picture):
        frames.append(time.monotonic())
        offset = 4*((height//2)*width+width//2)
        b, g, r = pixels[offset:offset+3]
        colors.append('blue' if b > 180 and max(g,r) < 75 else 'red' if r > 180 and max(b,g) < 75 else 'other')

    bind('video_set_callbacks', None, ptr, ptr, ptr, ptr, ptr)(player, lock, None, display, None)
    bind('video_set_format', None, ptr, string, num, num, num)(player, b'RV32', width, height, width*4)
    outcome = dict(Engine='VLC', Version=bind('get_version', string)().decode(),
                   EngineSHA256=hashlib.sha256(library.read_bytes()).hexdigest().upper())
    try:
        assert bind('media_player_play', num, ptr)(player) == 0
        started = time.monotonic()
        before = None
        count = 0
        seek_clock = None
        maximum = 0
        length = 0
        statuses = []
        while time.monotonic() - started < 14:
            current = state(player)
            if not statuses or current != statuses[-1]:
                statuses.append(current)
            now = position(player)
            length = max(length, duration(player))
            if 0 <= now <= 7000:
                maximum = max(maximum, now)
            if current in (5,6,7):
                break
            if seek and before is None and 250 <= now <= 1800 and len(colors) >= 4 and seekable(player):
                before = now
                count = len(colors)
                seek_clock = time.monotonic()
                set_time(player, 4000)
            if before is not None and now >= 4200 and len(colors) >= count+4:
                break
            if not seek and not to_end and len(frames) >= 15 and frames[-1]-frames[0] >= .65:
                break
            time.sleep(.02)
        outcome.update(States=statuses, Frames=len(colors), Colors={k:colors.count(k) for k in sorted(set(colors))},
                       DisplaySpanMs=int(1000*(frames[-1]-frames[0])) if frames else 0,
                       LengthMs=length, ProgressMs=maximum, BeforeSeekMs=before, FramesAfterSeek=len(colors)-count if before is not None else 0,
                       SeekElapsedMs=int(1000*(time.monotonic()-seek_clock)) if seek_clock else None,
                       ElapsedMs=int(1000*(time.monotonic()-started)))
    finally:
        bind('media_player_stop', None, ptr)(player)
        bind('media_player_release', None, ptr)(player)
        bind('release', None, ptr)(instance)
        dll_dir.close()
    return outcome

if __name__ == '__main__':
    # Never put account credentials in a process command line or diagnostic.
    request = json.load(sys.stdin)
    print(json.dumps(play(request['Url'], request['Seek'],request.get('ToEnd',False))))
