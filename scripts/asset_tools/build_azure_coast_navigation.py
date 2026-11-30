"""Bake the north-up navigation texture from the same terrain packs used by Godot."""
import binascii
import struct
import zlib
from pathlib import Path

ASSET_DIRECTORY = Path(__file__).resolve().parents[2] / "assets/world/azure_coast"
WIDTH, HEIGHT = 1024, 1152
SAMPLE = struct.Struct("<fBBBbbb")
REGIONS = (
    ("terrain.bin", 0, 0, 8, 8),
    ("offshore.bin", 5, 7, 3, 2),
    ("southwest.bin", 0, 2, 4, 7),
)


def png_chunk(kind, data):
    checksum = binascii.crc32(kind + data) & 0xFFFFFFFF
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", checksum)


def build():
    pixels = bytearray(bytes((17, 53, 72)) * WIDTH * HEIGHT)
    for filename, origin_x, origin_z, columns, rows in REGIONS:
        data = (ASSET_DIRECTORY / filename).read_bytes()
        for tile in range(columns * rows):
            for z in range(128):
                for x in range(128):
                    offset = 4 + (tile * 129 * 129 + z * 129 + x) * SAMPLE.size
                    height, red, green, blue, normal_x, normal_y, normal_z = SAMPLE.unpack_from(data, offset)
                    if height < 0:
                        shallowness = max(0, 1 + height / 1800)
                        color = (int(17 + 10 * shallowness), int(53 + 50 * shallowness), int(72 + 39 * shallowness))
                    else:
                        shade = .68 + .32 * max(0, normal_y / 127) - .12 * (normal_x + normal_z) / 127
                        color = tuple(min(255, int(channel * shade)) for channel in (red, green, blue))
                    pixel_x = (origin_x + tile % columns) * 128 + x
                    pixel_z = (origin_z + tile // columns) * 128 + z
                    destination = (pixel_z * WIDTH + pixel_x) * 3
                    pixels[destination:destination + 3] = bytes(color)
    scanlines = b"".join(b"\0" + pixels[row * WIDTH * 3:(row + 1) * WIDTH * 3] for row in range(HEIGHT))
    header = struct.pack(">IIBBBBB", WIDTH, HEIGHT, 8, 2, 0, 0, 0)
    png = b"\x89PNG\r\n\x1a\n" + png_chunk(b"IHDR", header)
    png += png_chunk(b"IDAT", zlib.compress(scanlines)) + png_chunk(b"IEND", b"")
    (ASSET_DIRECTORY / "navigation.png").write_bytes(png)


if __name__ == "__main__":
    build()
