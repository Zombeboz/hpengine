#!/usr/bin/env python3
"""Synthetic .dds files for the texture override checks (D-94). Every 4x4 block has one colour; no game data.

make_dds.py OUTDIR KIND:PATH ... [--side N]
  writes OUTDIR/PATH.dds for each argument. KIND: dxt1, dxt3, dxt5, dxt5mask (vertical transparent stripes), bgra,
  rgba, bc7 (DX10 header), truncated (a dxt1 cut in the middle of its first mip), ati2 (a format that is not read).
The picture is four coloured quadrants with a dark grid, the same in texture coordinates at every side and mip, so a
frame drawn with --side 64 and with --side 512 shows the same surfaces (the replacement's size never enters a UV).
The colours are a function of PATH, so different textures are told apart.
"""
import struct
import sys
import zlib
from pathlib import Path

PALETTE = [(255, 0, 255), (0, 255, 255), (0, 255, 0), (0, 64, 255), (255, 255, 0), (255, 64, 0), (255, 255, 255), (128, 0, 255)]


def colour(path, u, v):
    k = zlib.crc32(path.lower().encode()) % len(PALETTE)
    q = (u >= 0.5) + 2 * (v >= 0.5)
    r, g, b = PALETTE[(k + q * 3) % len(PALETTE)]
    if (u * 4) % 1 < 0.125 or (v * 4) % 1 < 0.125:
        r, g, b = r // 4, g // 4, b // 4
    return r, g, b


def rgb565(r, g, b):
    return (r >> 3) << 11 | (g >> 2) << 5 | b >> 3


def colour_block(rgb):
    return struct.pack('<HHI', rgb565(*rgb), rgb565(*rgb), 0)


def bc7_block(rgb):
    # mode 6: 7-bit endpoints + one p-bit each; both endpoints the colour, all indices 0.
    bits, at = 1 << 6, 7
    for c in (rgb[0], rgb[1], rgb[2], 255):
        for _ in range(2):
            bits |= (c >> 1) << at
            at += 7
    bits |= 3 << at
    return bits.to_bytes(16, 'little')


def mip_sizes(side):
    while True:
        yield side
        if side == 1:
            return
        side //= 2


def mip(kind, path, w):
    out = bytearray()
    if kind in ('bgra', 'rgba'):
        for y in range(w):
            for x in range(w):
                r, g, b = colour(path, (x + 0.5) / w, (y + 0.5) / w)
                out += bytes((b, g, r, 255) if kind == 'bgra' else (r, g, b, 255))
        return bytes(out)
    n = (w + 3) // 4
    for by in range(n):
        for bx in range(n):
            u, v = (bx + 0.5) / n, (by + 0.5) / n
            rgb = colour(path, u, v)
            if kind in ('dxt1', 'truncated'):
                out += colour_block(rgb)
            elif kind == 'dxt3':
                out += b'\xff' * 8 + colour_block(rgb)
            elif kind in ('dxt5', 'ati2'):
                out += b'\xff\xff' + b'\x00' * 6 + colour_block(rgb)
            elif kind == 'dxt5mask':
                a = 0 if int(u * 8) % 2 else 255
                out += bytes((a, a)) + b'\x00' * 6 + colour_block(rgb)
            elif kind == 'bc7':
                out += bc7_block(rgb)
    return bytes(out)


def header(kind, side, levels):
    compressed = kind not in ('bgra', 'rgba')
    four = {'dxt1': b'DXT1', 'truncated': b'DXT1', 'dxt3': b'DXT3', 'dxt5': b'DXT5', 'dxt5mask': b'DXT5', 'ati2': b'ATI2', 'bc7': b'DX10'}
    if compressed:
        pf = struct.pack('<II4sIIIII', 32, 4, four[kind], 0, 0, 0, 0, 0)
    else:
        red, blue = (0x00ff0000, 0x000000ff) if kind == 'bgra' else (0x000000ff, 0x00ff0000)
        pf = struct.pack('<II4sIIIII', 32, 0x41, b'\0\0\0\0', 32, red, 0x0000ff00, blue, 0xff000000)
    flags = 0x1007 | (0x20000 if levels > 1 else 0)
    head = b'DDS ' + struct.pack('<IIIIIII', 124, flags, side, side, 0, 0, levels) + b'\0' * 44 + pf
    head += struct.pack('<IIIII', 0x401008 if levels > 1 else 0x1000, 0, 0, 0, 0)
    if kind == 'bc7':
        head += struct.pack('<IIIII', 98, 3, 0, 1, 0)
    return head


def dds(kind, path, side):
    sizes = list(mip_sizes(side))
    data = header(kind, side, len(sizes)) + b''.join(mip(kind, path, w) for w in sizes)
    return data[:128 + len(mip(kind, path, side)) // 2] if kind == 'truncated' else data


def main(args):
    side = 256
    if '--side' in args:
        at = args.index('--side')
        side = int(args[at + 1])
        del args[at:at + 2]
    out = Path(args[0])
    for spec in args[1:]:
        kind, path = spec.split(':', 1)
        target = out / (path + '.dds')
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(dds(kind, path, side))


if __name__ == '__main__':
    main(sys.argv[1:])
