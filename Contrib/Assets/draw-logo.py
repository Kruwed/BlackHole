#!/usr/bin/env python3
"""Draws the icon of Black Hole: a black core with an orange corona that flares like the sun in a total eclipse.

It needs nothing but Python's standard library. Run it without arguments to write the icon files of the repository again:
the PNG files of every size here and in BlackHole.Fluent.Desktop/Assets, and BlackHoleLogo.ico for the window and the tray.
"""
import math
import os
import struct
import zlib

ORANGE = (247, 147, 26)   # the body of the corona
HOT = (255, 226, 170)     # the corona right at the edge of the core
DEEP = (226, 104, 8)      # the faint ends of the streamers

# Streamers of the corona: (direction in degrees, length of the fall-off, angular width in degrees at the core).
# A streamer gets narrower towards its tip, like the streamers of the sun in an eclipse.
STREAMERS = [
    (12, 0.086, 13),
    (47, 0.046, 9),
    (78, 0.066, 11),
    (112, 0.040, 8),
    (139, 0.058, 10),
    (176, 0.090, 14),
    (207, 0.044, 9),
    (238, 0.070, 11),
    (271, 0.048, 8),
    (301, 0.062, 10),
    (334, 0.042, 9),
]

# What changes with the size of the picture. The small sizes get a bigger core and a wider, denser corona, so that they stay readable.
PARAMETERS = {
    256: dict(),
    # The window and the tray show this one, scaled down by the desktop: it is a little bolder than the large picture.
    128: dict(core=0.46, inner=0.072, rim=0.018, opacity=0.66),
    48: dict(core=0.45, inner=0.072, rim=0.018, length_gain=1.25, opacity=0.68),
    32: dict(core=0.47, inner=0.076, rim=0.024, length_gain=1.30, opacity=0.62),
    24: dict(core=0.48, inner=0.080, rim=0.030, length_gain=1.30, opacity=0.58),
    16: dict(core=0.50, inner=0.086, rim=0.036, length_gain=1.30, opacity=0.54),
}


def mix(c1, c2, t):
    return tuple(a + (b - a) * t for a, b in zip(c1, c2))


def smoothstep(e0, e1, x):
    t = min(1.0, max(0.0, (x - e0) / (e1 - e0)))
    return t * t * (3 - 2 * t)


class Corona:
    def __init__(self, core=0.45, inner=0.066, rim=0.014, length_gain=1.2, opacity=0.70, bins=3600):
        # All lengths are fractions of the width of the picture.
        self.core, self.rim, self.length_gain, self.opacity, self.bins = core / 2, rim, length_gain, opacity, bins
        # The inner corona: a band of light around the core, with fine rays in it so that its edge is not a plain circle.
        self.inner = []
        for i in range(bins):
            theta = 360.0 * i / bins
            fine = 0.5 + 0.5 * math.sin(math.radians(theta * 29 + 40)) * math.sin(math.radians(theta * 11 + 115))
            self.inner.append(inner * (0.82 + 0.36 * fine))

    def sample(self, x, y):
        """Colour of the point (x, y) as RGBA from 0 to 1, with the colours already multiplied by the alpha.
        Both coordinates go from -0.5 to 0.5 around the centre."""
        r = math.hypot(x, y)
        if r <= self.core:
            return (0.0, 0.0, 0.0, 1.0)
        theta = math.degrees(math.atan2(-y, x)) % 360.0
        rho = r - self.core
        band = math.exp(-(rho / self.inner[int(theta / 360.0 * self.bins) % self.bins]) ** 2)
        ring = math.exp(-rho / self.rim)
        dark = (1.0 - 0.86 * band) * (1.0 - 0.70 * ring)
        for direction, length, width in STREAMERS:
            d = abs((theta - direction + 180.0) % 360.0 - 180.0)
            if d > 3.0 * width:
                continue
            length *= self.length_gain
            w = width * (1.0 - 0.72 * min(1.0, rho / (3.4 * length)))
            dark *= 1.0 - math.exp(-rho / length) * math.exp(-(d / w) ** 2)
        brightness = 1.0 - dark
        # Nothing reaches the border of the picture.
        brightness *= 1.0 - smoothstep(0.47, 0.5, r)
        alpha = brightness ** self.opacity
        colour = mix(DEEP, ORANGE, smoothstep(0.0, 0.35, brightness))
        colour = mix(colour, HOT, smoothstep(0.88, 1.0, brightness))
        return (colour[0] / 255 * alpha, colour[1] / 255 * alpha, colour[2] / 255 * alpha, alpha)


def render(size):
    """The picture as rows of RGBA bytes. Every pixel is the average of a grid of samples."""
    corona = Corona(**PARAMETERS[size])
    grid = 8 if size < 128 else 4
    rows = []
    for py in range(size):
        row = bytearray(size * 4)
        for px in range(size):
            r = g = b = a = 0.0
            for sy in range(grid):
                y = (py + (sy + 0.5) / grid) / size - 0.5
                for sx in range(grid):
                    x = (px + (sx + 0.5) / grid) / size - 0.5
                    s = corona.sample(x, y)
                    r += s[0]
                    g += s[1]
                    b += s[2]
                    a += s[3]
            if a > 0:
                row[px * 4 + 0] = min(255, round(r / a * 255))
                row[px * 4 + 1] = min(255, round(g / a * 255))
                row[px * 4 + 2] = min(255, round(b / a * 255))
                row[px * 4 + 3] = min(255, round(a / (grid * grid) * 255))
        rows.append(bytes(row))
    return rows


def png(size, rows):
    def chunk(kind, body):
        return struct.pack('>I', len(body)) + kind + body + struct.pack('>I', zlib.crc32(kind + body) & 0xffffffff)

    pixels = b''.join(b'\x00' + row for row in rows)
    return (b'\x89PNG\r\n\x1a\n'
            + chunk(b'IHDR', struct.pack('>IIBBBBB', size, size, 8, 6, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(pixels, 9))
            + chunk(b'IEND', b''))


def ico(size, rows):
    """One 32-bit picture, stored the way icon files store bitmaps: the bottom row first, BGRA, then a mask that hides nothing."""
    pixels = b''.join(
        bytes(c for x in range(size) for c in (row[x * 4 + 2], row[x * 4 + 1], row[x * 4], row[x * 4 + 3]))
        for row in reversed(rows))
    mask = b'\x00' * (((size + 31) // 32) * 4) * size
    image = struct.pack('<IiiHHIIiiII', 40, size, size * 2, 1, 32, 0, len(pixels) + len(mask), 0, 0, 0, 0) + pixels + mask
    return struct.pack('<HHH', 0, 1, 1) + struct.pack('<BBBBHHII', size % 256, size % 256, 0, 0, 1, 32, len(image), 22) + image


def write(folder, name, content):
    path = os.path.join(folder, name)
    with open(path, 'wb') as file:
        file.write(content)
    print(os.path.normpath(path))


def main():
    here = os.path.dirname(os.path.abspath(__file__))
    repository = os.path.join(here, '..', '..')
    desktop_assets = os.path.join(repository, 'BlackHole.Fluent.Desktop', 'Assets')
    fluent_assets = os.path.join(repository, 'BlackHole.Fluent', 'Assets')

    for size in (16, 24, 32, 48, 256):
        content = png(size, render(size))
        write(here, f'BlackHoleLogo{size}.png', content)
        write(desktop_assets, f'BlackHoleLogo{size}.png', content)

    content = ico(128, render(128))
    write(desktop_assets, 'BlackHoleLogo.ico', content)
    write(fluent_assets, 'BlackHoleLogo.ico', content)


if __name__ == '__main__':
    main()
