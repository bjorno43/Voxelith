"""Rebuild Voxelith's original, tileable 32x32 opaque sRGB assets (uncompressed TGA)."""
from math import cos, floor, hypot, pi, sin
from pathlib import Path
import struct

SIZE = 32


def noise(x, y, seed):
    n = ((x * 374761393 + y * 668265263 + seed * 144269) & 0xffffffff)
    n = ((n ^ (n >> 13)) * 1274126177) & 0xffffffff
    return (n >> 12) / 1048575 - 0.5


def field(x, y, size, seed):
    # Periodic bilinear value noise crosses each edge with the same slope as its neighbor.
    u, v = x / size, y / size
    ix, iy = floor(u), floor(v)
    return sum(noise((ix + i) % (SIZE // size), (iy + j) % (SIZE // size), seed)
               * (1 - abs(u - ix - i)) * (1 - abs(v - iy - j)) for i in range(2) for j in range(2))


def pixel(name, x, y):
    grain = noise(x, y, 13)
    patch = field(x, y, 8, 41)
    if name == 'diagnostic':
        if x < 8 and y < 8: return (238, 42, 38)
        if x >= 24 and y < 8: return (33, 224, 53)
        if x < 8 and y >= 24: return (54, 85, 235)
        if x >= 24 and y >= 24: return (245, 204, 42)
        arrow = (14 <= x < 18 and 10 <= y < 25) or (6 <= y < 14 and abs(x - 15.5) <= y - 5)
        return (235, 240, 244) if arrow else (51, 53, 62)
    if name == 'grass_side':
        name = 'grass' if y < 6 + int(4 * field(x, 0, 4, 17)) + (x % 7 == 2) else 'soil'
    if name == 'grass':
        base, d = (110, 161, 67), 38 * patch + 20 * grain + (18 if (x + y // 3) % 8 == 3 else 0)
    elif name == 'soil':
        base, d = (139, 101, 69), 52 * patch + 35 * grain + 27 * field(x, y, 2, 3)
    elif name == 'stone':
        base, d = (153, 153, 161), 54 * patch + 24 * field(x, y, 4, 7) + 10 * grain
    elif name == 'slate':
        base, d = (112, 121, 142), 29 * patch + 20 * cos(2 * pi * (y / 8 + x / 32)) + 8 * grain
    elif name == 'snow':
        base, d = (227, 234, 239), 22 * patch + 7 * grain + 5 * sin(2 * pi * (x + 2 * y) / 32)
    elif name == 'bark':
        base, d = (118, 79, 47), 22 * sin(2 * pi * x / 8 + 4 * patch) + 30 * field(x, y // 4, 2, 31) + 9 * grain
    elif name == 'rings':
        base, d = (161, 119, 72), 18 * cos(1.7 * hypot(x - 15.5, y - 15.5) + patch) + 14 * grain
    elif name == 'leaves':
        base, d = (76, 144, 84), 47 * field(x, y, 4, 23) + 33 * field(x, y, 2, 9) + 15 * grain
    elif name == 'copper':
        base, d = (198, 129, 83), 47 * patch + 19 * grain + 14 * sin(2 * pi * (x - y) / 16)
    else:
        raise ValueError(name)
    return tuple(min(255, max(0, round(c + d))) for c in base)


for tile in 'grass grass_side soil stone slate snow bark rings leaves copper diagnostic'.split():
    header = struct.pack('<BBB5x4xHHBB', 0, 0, 2, SIZE, SIZE, 24, 0x20)
    data = bytes(c for y in range(SIZE) for x in range(SIZE) for c in reversed(pixel(tile, x, y)))
    Path(__file__).with_name(tile + '.tga').write_bytes(header + data)
