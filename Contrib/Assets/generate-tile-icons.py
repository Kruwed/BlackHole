#!/usr/bin/env python3
"""Draws the icons of the tiles of the settings: Tor, Node, Nostr and Coordinator, each with a tile that connects
and a tile that runs one's own. The tiles of the Wallet column have icons that were there before.

  tile_connect_tor           an onion: the bulb, a layer inside it, and its heart
  tile_run_tor_relay         three hops of a circuit, of which the one in the middle is this relay
  tile_connect_node          a coin with the sign of Bitcoin
  tile_run_node              a server: two units, each with a light and a slot
  tile_connect_nostr         a note in a speech bubble
  tile_run_nostr_relay       a mast that sends to both sides
  tile_connect_coordinator   two coins that are joined
  tile_run_coordinator       a hub, and around it those that take part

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


def tor_relay():
    first, middle, last = (4.75, 18.75), (12, 12), (19.25, 5.25)
    length = math.hypot(last[0] - first[0], last[1] - first[1])
    dx, dy = (last[0] - first[0]) / length * 2.25, (last[1] - first[1]) / length * 2.25

    # The lines start on the rings of the hops at the ends, and meet in the hop in the middle.
    return (ring(*first, 2.25) + ring(*last, 2.25) + [dot(*middle, 2.75)]
            + line(first[0] + dx, first[1] + dy, *middle)
            + line(*middle, last[0] - dx, last[1] - dy))


def node():
    return (ring(12, 12, 9.25)
            + line(9.5, 7.75, 9.5, 16.25)
            + line(9.5, 7.75, 12.4, 7.75) + arc(12.4, 9.875, 2.125, -90, 90) + line(12.4, 12, 9.5, 12)
            + line(9.5, 12, 13, 12) + arc(13, 14.125, 2.125, -90, 90) + line(13, 16.25, 9.5, 16.25)
            + line(10.5, 5.9, 10.5, 7.75) + line(12.5, 5.9, 12.5, 7.75)
            + line(10.5, 16.25, 10.5, 18.1) + line(12.5, 16.25, 12.5, 18.1))


def run_node():
    pieces = []

    for top in (3.75, 13.25):
        middle = top + 3.5
        pieces += rounded_rectangle(3, top, 21, top + 7, 2)
        pieces += [dot(6.75, middle, 1)]
        pieces += line(13.5, middle, 17.5, middle)

    return pieces


def nostr():
    return (line(6, 3.75, 18, 3.75) + arc(18, 6.75, 3, -90, 0) + line(21, 6.75, 21, 13.25) + arc(18, 13.25, 3, 0, 90)
            + path((18, 16.25), (11.5, 16.25), (7.25, 20.25), (7.25, 16.25), (6, 16.25))
            + arc(6, 13.25, 3, 90, 180) + line(3, 13.25, 3, 6.75) + arc(6, 6.75, 3, 180, 270)
            + line(7.5, 8.25, 16.5, 8.25) + line(7.5, 11.75, 13.5, 11.75))


def nostr_relay():
    return ([dot(12, 8, 1.75)]
            + line(12, 9.75, 8, 21.25) + line(12, 9.75, 16, 21.25) + line(9.7, 16.5, 14.3, 16.5)
            + arc(12, 8, 4.25, 135, 225) + arc(12, 8, 4.25, -45, 45)
            + arc(12, 8, 7.5, 135, 225) + arc(12, 8, 7.5, -45, 45))


def coordinator():
    return ring(8.75, 12, 5.75) + ring(15.25, 12, 5.75)


def run_coordinator():
    pieces = ring(12, 12, 2.75)

    for degrees in range(-90, 270, 60):
        pieces += [dot(*on_circle(12, 12, 8.4, degrees), 1.6)]
        pieces += line(*on_circle(12, 12, 2.75, degrees), *on_circle(12, 12, 8.4, degrees))

    return pieces


ICONS = {
    "tile_connect_tor": tor,
    "tile_run_tor_relay": tor_relay,
    "tile_connect_node": node,
    "tile_run_node": run_node,
    "tile_connect_nostr": nostr,
    "tile_run_nostr_relay": nostr_relay,
    "tile_connect_coordinator": coordinator,
    "tile_run_coordinator": run_coordinator,
}


def main():
    if sys.argv[1:] != ["--xaml"]:
        sys.exit(__doc__)

    for name, draw in ICONS.items():
        print(f'      <StreamGeometry x:Key="{name}">F1 {" ".join(draw())}</StreamGeometry>')


if __name__ == "__main__":
    main()
