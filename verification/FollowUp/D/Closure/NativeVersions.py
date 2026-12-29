"""Explicit isolated native build inventory; no floating second-build tag."""
OLD_IMAGE = 'emby/embyserver@sha256:3aafff933d3f28d23ed0bc201022abe71c0aa80deb17177566c726b9bbc686c6'
LINUXSERVER_4103 = 'lscr.io/linuxserver/emby@sha256:c4a09b0defcf0cab1a08021d22dbb64004f6b4140b131604ab56c7f5b2cdd6db'
IMAGES = {LINUXSERVER_4103: '4.10.3.0', 'emby/embyserver:4.10.1.0': '4.10.1.0',
    'codex-emby-d-verified:4.10.1.0': '4.10.1.0', OLD_IMAGE: '4.10.0.40'}

def version_for_image(image):
    assert image in IMAGES, 'Unreviewed native test image'
    return IMAGES[image]
