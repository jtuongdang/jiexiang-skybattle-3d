#!/usr/bin/env python3
"""Bake the approved dry coast, sinkholes and volcanic archipelago into Azure Coast tiles."""

from functools import lru_cache
from math import atan2, cos, hypot, sin, sqrt
from pathlib import Path
from struct import Struct

from build_azure_coast import LAND_RECORD, PROP_RECORD, SIDE, SPACING, TILES, WIDTH
from build_azure_coast_offshore import fade, terrain_offset

ROOT = Path(__file__).resolve().parents[2] / "assets/world/azure_coast"
CELLS = tuple((x, z) for z in range(2, 9) for x in range(4))
COUNT = Struct("<I")
OCEAN_RECORD = LAND_RECORD.pack(-5500, 38, 62, 66, 0, 127, 0)

# Centers, horizontal radii and relief are in kilometers.
PITS = ((-43.8, 4.5, 3.8, 3.05, 2.0), (-51.0, 14.3, 2.75, 2.35, 1.52),
        (-34.8, 18.3, 3.1, 2.45, 1.62))
ISLANDS = ((-44.1, 64.7, 9.0, 8.4, 2.7), (-56.7, 51.9, 4.8, 3.7, 1.0),
           (-57.0, 72.0, 3.9, 3.6, .74), (-27.2, 71.4, 5.4, 4.5, 1.48),
           (-18.7, 59.8, 4.5, 3.7, 1.03), (-33.5, 54.0, 2.4, 1.6, .37))
GORGES = (((-51.0, 14.3), (-48.8, 9.4), (-43.8, 4.5)),
          ((-43.8, 4.5), (-38.4, 10.0), (-34.8, 18.3)))


def mix(first, second, weight):
    return first + (second - first) * weight


def mix_color(first, second, weight):
    return tuple(mix(a, b, weight) for a, b in zip(first, second))


def segment_distance(x, z, start, end):
    dx, dz = end[0] - start[0], end[1] - start[1]
    progress = min(1, max(0, ((x - start[0]) * dx + (z - start[1]) * dz) / (dx * dx + dz * dz)))
    return hypot(x - start[0] - dx * progress, z - start[1] - dz * progress)


def badlands(x, z, existing):
    u, v = (x + 43.5 - .30 * z) / 19.0, (z - 1.0) / 32.0
    edge = hypot(u, v) + .068 * sin(x * 1.8 + z * .7) + .045 * cos(z * 2.25 - x * 1.4)
    relief = 2.49 + .24 * sin(x * .51 + z * .19) + .15 * cos(z * .94 - x * .25)
    relief += .090 * sin(x * 3.1 + z * 1.8) * cos(z * 2.5 - x * .6)
    relief += .075 * cos(x * 8.3 + z * 1.1) * sin(z * 6.7 - x * 4.3)
    relief -= .13 * abs(sin(x * 2.1 - z * 2.7 + 1.4 * cos(z * .94))) ** 5
    # Let the plateau terminate in coastal cliffs, scree and submerged shelves.
    authored = relief * (1 - fade(.73, 1.035, edge)) - 5.5 * fade(1.02, 1.30, edge)
    desert = 1 - fade(.77, 1.17, edge)
    coast = mix(existing, max(existing, authored), 1 - fade(1.12, 1.42, edge))
    coast = mix(coast, authored, desert * (1 - fade(.83, 1.01, edge)) * .87)

    for cx, cz, rx, rz, depth in PITS:
        px, pz = (x - cx) / rx, (z - cz) / rz
        angle = atan2(pz, px)
        radius = hypot(px + .11 * pz, pz) + .07 * sin(5 * angle) + .052 * cos(8 * angle)
        radius += .023 * sin(x * 5.8 + z * 3.1) * cos(z * 5.5 - x * 1.4)
        cut = (.44 * (1 - fade(.74, 1.03, radius)) + .32 * (1 - fade(.43, .71, radius))
               + .24 * (1 - fade(.17, .40, radius)))
        coast = mix(coast, max(.21, coast - depth), cut * desert)

    canyon = min(segment_distance(x, z, a, b) for route in GORGES for a, b in zip(route, route[1:]))
    canyon += .15 * sin(x * .85 + z * .52)
    coast -= max(0, coast - 1.23) * (1 - fade(.31, 1.18, canyon)) * desert
    return coast, desert


def volcanic(x, z):
    top, lava = -5.5, 0.0
    for index, (cx, cz, rx, rz, summit) in enumerate(ISLANDS):
        u, v = (x - cx) / rx, (z - cz) / rz
        distance = hypot(u + .18 * v, v)
        if distance > 1.4:
            continue
        angle = atan2(v, u)
        edge = distance * (1 + .10 * sin(5 * angle + index) + .046 * cos(9 * angle))
        ridge = .92 + .14 * cos(7 * angle + 3.0 * distance) + .08 * sin(11 * angle - 5.0 * distance)
        ridge -= .18 * abs(sin(8 * angle + 4.4 * distance)) ** 7 * fade(.27, .52, distance)
        slope = summit * max(0, 1 - edge) ** (1.45 if index == 0 else .95) * ridge
        rubble = .062 * sin(x * 5.7 - z * 4.6) * cos(z * 3.8 + x * 2.9) * (1 - fade(.68, .97, edge))
        island = slope + rubble + .066 * (1 - fade(.73, .98, edge)) - .012 - 5.488 * fade(1.01, 1.38, edge)
        hotspot = 0.0
        if index == 0:
            crater = distance * (1 + .1 * sin(4 * angle))
            rim = fade(.135, .23, crater) * (1 - fade(.24, .33, crater))
            island += .30 * rim - 1.61 * (1 - fade(.15, .295, crater))
            hotspot = 1 - fade(.115, .205, crater)
            vents = max(0, cos(3 * angle + 2.3 * distance + .18 * sin(distance * 17)))
            hotspot = max(hotspot, fade(.985, 1, vents) * fade(.235, .36, distance)
                          * (1 - fade(.64, .84, distance)))
        if island > top:
            top, lava = island, hotspot
    return top, lava


def bake(source):
    tile_count = TILES * TILES
    props = []
    offset = 4 + tile_count * SIDE * SIDE * LAND_RECORD.size
    for _ in range(tile_count):
        count = COUNT.unpack_from(source, offset)[0]
        offset += COUNT.size
        end = offset + count * PROP_RECORD.size
        props.append(source[offset:end])
        offset = end
    if source[:4] != b"AC01" or offset != len(source):
        raise ValueError("Unexpected Azure Coast base pack")

    def base_record(x, z):
        if not (-64 <= x <= 64 and -64 <= z <= 64):
            return OCEAN_RECORD
        cx = min(TILES - 1, int((x + 64) // WIDTH))
        cz = min(TILES - 1, int((z + 64) // WIDTH))
        i = round((x + 64 - cx * WIDTH) / SPACING)
        j = round((z + 64 - cz * WIDTH) / SPACING)
        start = terrain_offset(i, j, cz * TILES + cx)
        return source[start:start + LAND_RECORD.size]

    @lru_cache(maxsize=8192)
    def design(x, z):
        original = LAND_RECORD.unpack(base_record(x, z))[0]
        influence = fade(-64, -59, x) * (1 - fade(-12, 0, x))
        influence *= fade(-32, -26, z) * (1 - fade(77.0, 80.0, z))
        if influence == 0:
            return original, 0, 0, 0

        coast, desert = badlands(x, z, original / 1000) if z < 40 and x < -13 else (original / 1000, 0)
        island, lava = volcanic(x, z) if z > 43 else (-5.5, 0)
        basalt = fade(-.38, .04, island) if island > coast else 0
        return mix(original, max(coast, island) * 1000, influence), desert * influence, basalt * influence, lava * basalt * influence

    land, objects = bytearray(b"ACS1"), bytearray()
    for cx, cz in CELLS:
        x0, z0 = cx * WIDTH - 64, cz * WIDTH - 64
        for j in range(SIDE):
            z = z0 + j * SPACING
            for i in range(SIDE):
                x = x0 + i * SPACING
                original = base_record(x, z)
                h, desert, basalt, lava = design(x, z)
                original_h, *channels = LAND_RECORD.unpack(original)
                if abs(h - original_h) < .0001 and max(desert, basalt) < .0001:
                    land.extend(original)
                    continue
                dx = (design(x + SPACING, z)[0] - design(x - SPACING, z)[0]) / 250
                dz = (design(x, z + SPACING)[0] - design(x, z - SPACING)[0]) / 250
                length = sqrt(dx * dx + dz * dz + 1)
                cliff = fade(.38, 1.95, hypot(dx, dz))
                band = .5 + .5 * sin(h * .014 + .7 * sin(x * 2 + z))
                dry = mix_color((207, 144, 75), mix_color((137, 61, 30), (198, 120, 60), band), cliff)
                rock = mix_color((51, 48, 48), (108, 93, 84), .55 * band + .35 * cliff)
                color = mix_color(channels[:3], dry, desert * fade(-16, 50, h))
                color = mix_color(color, rock, basalt)
                color = mix_color(color, (255, 89, 16), lava)
                land.extend(LAND_RECORD.pack(h, *(round(channel) for channel in color),
                                             round(-127 * dx / length), round(127 / length), round(-127 * dz / length)))

        entries = bytearray()
        if cz < TILES:
            for record in PROP_RECORD.iter_unpack(props[cz * TILES + cx]):
                _, x, _, z, *_ = record
                sample_x = round(x / (1000 * SPACING)) * SPACING
                sample_z = round(z / (1000 * SPACING)) * SPACING
                height, desert, basalt, _ = design(sample_x, sample_z)
                base_height = LAND_RECORD.unpack(base_record(sample_x, sample_z))[0]
                if max(desert, basalt) < .28 and abs(height - base_height) < 60:
                    entries.extend(PROP_RECORD.pack(*record))
        objects.extend(COUNT.pack(len(entries) // PROP_RECORD.size))
        objects.extend(entries)
    return land + objects


if __name__ == "__main__":
    payload = bake((ROOT / "terrain.bin").read_bytes())
    (ROOT / "southwest.bin").write_bytes(payload)
    print(f"Baked {len(CELLS)} southwest tiles ({len(payload):,} bytes)")
