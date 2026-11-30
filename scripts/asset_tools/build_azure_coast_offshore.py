#!/usr/bin/env python3
"""Bake the offshore extension on the existing Azure Coast terrain grid."""

from math import cos, floor, hypot, sin, sqrt
from pathlib import Path
from random import Random
from struct import Struct

from build_azure_coast import LAND_RECORD, PROP_RECORD, SIDE, SPACING, TILES, WIDTH

ROOT = Path(__file__).resolve().parents[2] / "assets/world/azure_coast"
CELLS = tuple((x, z) for z in (7, 8) for x in (5, 6, 7))
TILE_BYTES = SIDE * SIDE * LAND_RECORD.size
COUNT = Struct("<I")
# Centers, radii and elevations in kilometers. The two main islands leave room
# for a north/south flight channel at x=35.5 km.
ISLANDS = (
    (33.4, 52.3, 1.65, 1.15, .32), (30.3, 57.6, 1.25, .83, .22),
    (38.7, 58.9, 2.20, 1.52, .43), (43.4, 62.0, 1.08, .93, .21),
    (29.15, 71.25, 5.52, 5.02, 1.84), (27.55, 72.45, 3.85, 3.70, 2.32),
    (41.7, 71.65, 5.56, 4.50, 1.70), (43.3, 73.00, 4.0, 3.65, 2.05),
    (53.0, 73.55, 5.55, 4.60, 1.77), (54.1, 74.80, 4.0, 3.35, 2.12),
    (48.5, 65.2, 1.6, 1.12, .37), (58.6, 68.0, 1.80, 1.45, .43),
    (22.0, 74.6, 1.28, 1.05, .34), (25.8, 64.9, 1.3, .72, .18),
)


def fade(start, end, value):
    t = min(1, max(0, (value - start) / (end - start)))
    return t * t * (3 - 2 * t)


def authored_height(x, z):
    coast = -5.5
    for cx, cz, rx, rz, top in ISLANDS:
        u, v = (x - cx) / rx, (z - cz) / rz
        if abs(u) > 1.8 or abs(v) > 1.8:
            continue
        distance = hypot(u + .10 * v, v)
        distance += (.065 * sin(x * 3.2 + z * .7)
                     + .035 * cos(z * 5.2 - x * 2.1)) * fade(.3, .9, distance)
        rock = 1 - fade(.07, 1, distance)
        ridge = .87 + .12 * sin(5.2 * u + 4.1 * v) + .10 * cos(8.8 * v - u * 2.9)
        gullies = .105 * abs(sin(u * 18.0 + v * 6.0 + 1.1 * sin(v * 8.0)))
        inland = (top * (rock ** 1.36) * (ridge - gullies)
                  + .082 * sin(x * 9.8 + z * 6.7) * cos(z * 10.6 - x * 1.8) * rock)
        shore = (.04 * rock - .028) - 5.47 * fade(1.02, 1.62, distance)
        coast = max(coast, inland + shore)
    # Rocky bridge abutments and graded approaches at the two ends.
    for cx, inner in ((33.65, 34.24), (37.35, 36.76)):
        shelf = (1 - fade(.65, 1.25, abs(x - cx))) * (1 - fade(.15, .65, abs(z - 71.0)))
        shelf *= 1 - fade(0, .27, (x - inner) * (1 if cx < inner else -1))
        coast = max(coast, .144 - 5.644 * (1 - shelf))
    harbor = (1 - fade(.22, .65, abs(x - 31.2))) * (1 - fade(.11, .37, abs(z - 67.42)))
    coast += harbor * (.020 - coast)
    return coast * 1000


def terrain_offset(x, z, tile):
    return 4 + (tile * SIDE * SIDE + z * SIDE + x) * LAND_RECORD.size


def make_extension(source):
    props = []
    offset = 4 + TILES * TILES * TILE_BYTES
    for _ in range(TILES * TILES):
        count = COUNT.unpack_from(source, offset)[0]
        offset += COUNT.size
        props.append(source[offset:offset + PROP_RECORD.size * count])
        offset += PROP_RECORD.size * count
    if source[:4] != b"AC01" or offset != len(source):
        raise ValueError("Unexpected Azure Coast base pack")

    def base_height(x, z):
        if z > 64:
            return -5500.0
        x = min(64, x)
        tx, tz = min(7, int((x + 64) // WIDTH)), min(7, int((z + 64) // WIDTH))
        u = round((x + 64 - tx * WIDTH) / SPACING)
        v = round((z + 64 - tz * WIDTH) / SPACING)
        return LAND_RECORD.unpack_from(source, terrain_offset(u, v, tz * TILES + tx))[0]

    def height(x, z):
        base = base_height(x, z)
        edge = fade(16, 17.5, x) * (1 - fade(62.5, 64, x))
        edge *= fade(48, 49.2, z) * (1 - fade(78.5, 80, z))
        return base + max(0, authored_height(x, z) - base) * edge

    land = bytearray(b"ACO1")
    objects = bytearray()
    for tx, tz in CELLS:
        x0, z0 = tx * WIDTH - 64, tz * WIDTH - 64
        for j in range(SIDE):
            for i in range(SIDE):
                x, z = x0 + i * SPACING, z0 + j * SPACING
                if z <= 64 and (x in (16, 64) or z == 48):
                    tx_old, tz_old = min(7, int((x + 64) // WIDTH)), min(7, int((z + 64) // WIDTH))
                    u = round((x + 64 - tx_old * WIDTH) / SPACING)
                    v = round((z + 64 - tz_old * WIDTH) / SPACING)
                    start = terrain_offset(u, v, tz_old * TILES + tx_old)
                    land.extend(source[start:start + LAND_RECORD.size])
                    continue
                h = height(x, z)
                dx = (height(x + SPACING, z) - height(x - SPACING, z)) / 250
                dz = (height(x, z + SPACING) - height(x, z - SPACING)) / 250
                length = sqrt(dx * dx + dz * dz + 1)
                patch = .5 + .25 * sin(x * 7.3 + z * 3.7) + .25 * cos(z * 6.1 - x)
                grass = (round(55 + 23 * patch), round(93 + 30 * patch), round(47 + 14 * patch))
                rock = (111, 113, 104)
                cliffs = fade(.31, 1.33, hypot(dx, dz)) * fade(25, 145, h)
                sand = (1 - fade(6, 58, h)) * fade(-7, 1, h)
                color = tuple(round((a * (1 - cliffs) + b * cliffs) * (1 - sand) + c * sand)
                              for a, b, c in zip(grass, rock, (181, 171, 133)))
                land.extend(LAND_RECORD.pack(h, *color, round(-127 * dx / length),
                                             round(127 / length), round(-127 * dz / length)))

        records = bytearray()
        if tz < TILES:
            for record in PROP_RECORD.iter_unpack(props[tz * TILES + tx]):
                # Preserve existing offshore props that remain over water.
                if height(record[1] / 1000, record[3] / 1000) < 0:
                    records.extend(PROP_RECORD.pack(*record))
        random = Random(tz * TILES + tx + 7308)
        for _ in range(4100):
            x, z = x0 + random.uniform(0, WIDTH), z0 + random.uniform(0, WIDTH)
            # Match the same heightfield triangles as Godot so tree bases do not float.
            x_lower, z_lower = floor(x / SPACING) * SPACING, floor(z / SPACING) * SPACING
            u, v = (x - x_lower) / SPACING, (z - z_lower) / SPACING
            east = height(x_lower + SPACING, z_lower)
            south = height(x_lower, z_lower + SPACING)
            if u + v <= 1:
                h = height(x_lower, z_lower) * (1 - u - v) + east * u + south * v
            else:
                h = height(x_lower + SPACING, z_lower + SPACING) * (u + v - 1) + east * (1 - v) + south * (1 - u)
            if not 48 < h < 1550:
                continue
            if abs(z - 71) < .31 and 32.9 < x < 38.1:
                continue
            if 30.8 < x < 32.2 and 66 < z < 68.4:
                continue
            slope = abs(height(x + SPACING, z) - height(x - SPACING, z))
            if slope > 220 or random.random() > .64 + .24 * sin(x * 2.3 + z * 3.3):
                continue
            size = random.uniform(22, 65)
            records.extend(PROP_RECORD.pack(0, x * 1000, h, z * 1000, size, size, size,
                                            random.uniform(0, 6.283185)))
        objects.extend(COUNT.pack(len(records) // PROP_RECORD.size))
        objects.extend(records)
    return land + objects


if __name__ == "__main__":
    result = make_extension((ROOT / "terrain.bin").read_bytes())
    (ROOT / "offshore.bin").write_bytes(result)
    print(f"Baked {len(CELLS)} tiles ({len(result):,} bytes)")
