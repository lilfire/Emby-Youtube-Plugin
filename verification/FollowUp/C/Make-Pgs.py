"""Writes a minimal valid PGS (HDMV presentation graphics) subtitle file.

Two display sets: one 16x4 bitmap shown at 0.5 s, cleared at 3 s. The bitmap
colour differs per owner so the bytes are owner-specific. Synthetic test data.
"""
import struct
import sys


def segment(kind, pts, data):
    return b"PG" + struct.pack(">IIBH", pts, 0, kind, len(data)) + data


def display_set(pts, show, luma):
    width, height = 1280, 720
    objects = struct.pack(">HBBHH", 0, 0, 0, 100, 600) if show else b""
    pcs = struct.pack(">HHBHBBBB", width, height, 0x10, 1 if show else 2, 0x80 if show else 0x00, 0, 0, 1 if show else 0) + objects
    wds = struct.pack(">BBHHHH", 1, 0, 100, 600, 16, 4)
    out = segment(0x16, pts, pcs) + segment(0x17, pts, wds)
    if show:
        palette = struct.pack(">BB", 0, 0) + bytes([0, 16, 128, 128, 0]) + bytes([1, luma, 128, 128, 255])
        rle = b"".join(bytes([1]) * 16 + b"\x00\x00" for _ in range(4))
        ods = struct.pack(">HBB", 0, 0, 0xC0) + (len(rle) + 4).to_bytes(3, "big") + struct.pack(">HH", 16, 4) + rle
        out += segment(0x14, pts, palette) + segment(0x15, pts, ods)
    return out + segment(0x80, pts, b"")


owner = sys.argv[2]
luma = 200 if owner == "a" else 90
with open(sys.argv[1], "wb") as handle:
    handle.write(display_set(45000, True, luma) + display_set(270000, False, luma))
