#!/usr/bin/env python3
"""Draws the icons of the tiles of the settings that the application draws itself: the four tiles that connect, to
Tor, to a node, to Nostr and to a coordinator, and the tile that runs a node.

  tile_connect_tor           an onion: the bulb, a layer inside it, and its heart
  tile_connect_node          a coin with the sign of Bitcoin
  tile_connect_nostr         a note in a speech bubble
  tile_connect_coordinator   two coins that are joined
  tile_run_node              blocks on a chain: three blocks, each joined to the next

The other tiles that run something show a picture, the logo of what they run (WalletWasabi.Fluent/Assets/Tiles), and
the tiles of the Wallet column have icons that were there before.

Every icon is drawn with lines of one width in a box of 24 by 24, like the other icons of the application, and
reaches about 20 units in its longer direction: a tile stretches the bounds of an icon to its size, so that is what
makes the lines of all of them equally thick.

An icon of the application is a filled shape, so the lines are written as their outlines. A line with round ends is
a capsule, and a piece of a circle with round ends is a bent capsule. A drawing is the union of such pieces: they
are all written in the same direction, and the nonzero fill rule ("F1") makes one shape of what overlaps. The hole
of a ring is written in the other direction. Nothing but lines and circular arcs is needed, so the outlines are
exact and short.

Usage: generate-tile-icons.py --xaml     prints the icons as they stand in WalletWasabi.Fluent/Icons/Icons.axaml
"""
import math
import sys

WIDTH = 1.5                   # The width of every line.
HALF = WIDTH / 2


def number(value):
    """A coordinate with three decimals at most, without needless zeros."""
    text = f"{value:.3f}".rstrip("0").rstrip(".")
    return "0" if text in ("-0", "") else text


def point(x, y):
    return f"{number(x)},{number(y)}"


def on_circle(cx, cy, radius, degrees):
    """The point of a circle at an angle. Angles grow clockwise on the screen, and 0 points to the right."""
    angle = math.radians(degrees)
    return cx + radius * math.cos(angle), cy + radius * math.sin(angle)


def arc_to(radius, large, sweep, x, y):
    return f"A{number(radius)},{number(radius)} 0 {int(large)} {int(sweep)} {point(x, y)}"


def dot(cx, cy, radius):
    """A filled circle."""
    return (f"M{point(cx + radius, cy)} {arc_to(radius, 1, 0, cx - radius, cy)} "
            f"{arc_to(radius, 1, 0, cx + radius, cy)} Z")


def hole(cx, cy, radius):
    """What a ring leaves open: a circle in the other direction."""
    return (f"M{point(cx + radius, cy)} {arc_to(radius, 1, 1, cx - radius, cy)} "
            f"{arc_to(radius, 1, 1, cx + radius, cy)} Z")


def ring(cx, cy, radius):
    """The line of a whole circle."""
    return [dot(cx, cy, radius + HALF), hole(cx, cy, radius - HALF)]


def line(x0, y0, x1, y1):
    """A straight line with round ends."""
    length = math.hypot(x1 - x0, y1 - y0)
    nx, ny = -(y1 - y0) / length * HALF, (x1 - x0) / length * HALF

    return [f"M{point(x0 + nx, y0 + ny)} L{point(x1 + nx, y1 + ny)} {arc_to(HALF, 0, 0, x1 - nx, y1 - ny)} "
            f"L{point(x0 - nx, y0 - ny)} {arc_to(HALF, 0, 0, x0 + nx, y0 + ny)} Z"]


def arc(cx, cy, radius, start, end):
    """A piece of a circle with round ends, clockwise from one angle to the other."""
    large = end - start > 180
    outer, inner = radius + HALF, radius - HALF

    return [f"M{point(*on_circle(cx, cy, outer, end))} {arc_to(outer, large, 0, *on_circle(cx, cy, outer, start))} "
            f"{arc_to(HALF, 0, 0, *on_circle(cx, cy, inner, start))} "
            f"{arc_to(inner, large, 1, *on_circle(cx, cy, inner, end))} "
            f"{arc_to(HALF, 0, 0, *on_circle(cx, cy, outer, end))} Z"]


def path(*points):
    """Straight lines from point to point."""
    return [piece for start, end in zip(points, points[1:]) for piece in line(*start, *end)]


def rounded_rectangle(left, top, right, bottom, radius):
    """The line of a rectangle with round corners."""
    return (line(left + radius, top, right - radius, top)
            + arc(right - radius, top + radius, radius, -90, 0)
            + line(right, top + radius, right, bottom - radius)
            + arc(right - radius, bottom - radius, radius, 0, 90)
            + line(right - radius, bottom, left + radius, bottom)
            + arc(left + radius, bottom - radius, radius, 90, 180)
            + line(left, bottom - radius, left, top + radius)
            + arc(left + radius, top + radius, radius, 180, 270))


def teardrop(cx, cy, radius, tip):
    """
    The line of a bulb that ends in a point above it: a circle whose upper part gives way to two arcs that bend the
    other way and meet at the tip, where both stand upright. The arcs leave the circle without a kink.
    """
    height = cy - tip
    neck = (height * height - radius * radius) / (2 * radius)
    lean = math.degrees(math.asin(neck / (radius + neck)))

    return (arc(cx, cy, radius, -90 + lean, 270 - lean)
            + arc(cx - neck, tip, neck, 0, 90 - lean)
            + arc(cx + neck, tip, neck, 90 + lean, 180))


def tor():
    return teardrop(12, 13.25, 8, 2.75) + teardrop(12, 13.75, 4.25, 7.25) + line(12, 12.25, 12, 15.25)


def node():
    return (ring(12, 12, 9.25)
            + line(9.5, 7.75, 9.5, 16.25)
            + line(9.5, 7.75, 12.4, 7.75) + arc(12.4, 9.875, 2.125, -90, 90) + line(12.4, 12, 9.5, 12)
            + line(9.5, 12, 13, 12) + arc(13, 14.125, 2.125, -90, 90) + line(13, 16.25, 9.5, 16.25)
            + line(10.5, 5.9, 10.5, 7.75) + line(12.5, 5.9, 12.5, 7.75)
            + line(10.5, 16.25, 10.5, 18.1) + line(12.5, 16.25, 12.5, 18.1))


def run_node():
    # The blocks stand on a diagonal, so that the chain is as high as it is wide and fills a tile like the other icons.
    side, step = 5, 6.75
    pieces = []

    for index in range(3):
        corner = 2.75 + index * step
        pieces += rounded_rectangle(corner, corner, corner + side, corner + side, 1)

        if index > 0:
            pieces += line(corner - step + side, corner - step + side, corner, corner)

    return pieces


def nostr():
    return (line(6, 3.75, 18, 3.75) + arc(18, 6.75, 3, -90, 0) + line(21, 6.75, 21, 13.25) + arc(18, 13.25, 3, 0, 90)
            + path((18, 16.25), (11.5, 16.25), (7.25, 20.25), (7.25, 16.25), (6, 16.25))
            + arc(6, 13.25, 3, 90, 180) + line(3, 13.25, 3, 6.75) + arc(6, 6.75, 3, 180, 270)
            + line(7.5, 8.25, 16.5, 8.25) + line(7.5, 11.75, 13.5, 11.75))


def coordinator():
    return ring(8.75, 12, 5.75) + ring(15.25, 12, 5.75)


ICONS = {
    "tile_connect_tor": tor,
    "tile_connect_node": node,
    "tile_connect_nostr": nostr,
    "tile_connect_coordinator": coordinator,
    "tile_run_node": run_node,
}


def main():
    if sys.argv[1:] != ["--xaml"]:
        sys.exit(__doc__)

    for name, draw in ICONS.items():
        print(f'      <StreamGeometry x:Key="{name}">F1 {" ".join(draw())}</StreamGeometry>')


if __name__ == "__main__":
    main()
