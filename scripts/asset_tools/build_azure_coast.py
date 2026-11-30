#!/usr/bin/env python3
"""Bake the supplied Azure Coast GLB into a terrain pack and a small mesh library."""

import argparse
from array import array
import json
from math import atan2
from pathlib import Path
import struct

TILES = 8
SIDE = 129
WIDTH = 16
SPACING = 0.125
LAND_RECORD = struct.Struct("<fBBBbbb")
PROP_RECORD = struct.Struct("<B7f")
GROUPS = ("Pines", "Palms", "Rocks", "Harbor", "Villages", "Lighthouse", "Boats")
LANDMARK_GROUPS = {"Harbor", "Villages", "Lighthouse"}


def read_source(path):
    with path.open("rb") as stream:
        magic, version, _, length, kind = struct.unpack("<4s4I", stream.read(20))
        if (magic, version, kind) != (b"glTF", 2, 0x4E4F534A):
            raise ValueError("Expected an Azure Coast GLB v2")
        doc = json.loads(stream.read(length))
        size, kind = struct.unpack("<2I", stream.read(8))
        if kind != 0x004E4942:
            raise ValueError("Expected an embedded GLB buffer")
        blob = stream.read(size)
    return doc, blob


def vectors(doc, blob, accessor_index):
    accessor = doc["accessors"][accessor_index]
    view = doc["bufferViews"][accessor["bufferView"]]
    if accessor["type"] != "VEC3" or accessor["componentType"] != 5126 or "byteStride" in view:
        raise ValueError("Expected tightly packed float VEC3 terrain attributes")
    offset = view.get("byteOffset", 0) + accessor.get("byteOffset", 0)
    result = array("f")
    result.frombytes(memoryview(blob)[offset:offset + 12 * accessor["count"]])
    return result


def terrain_tiles(doc, blob, indices):
    tiles = {}
    for node_index in indices:
        node = doc["nodes"][node_index]
        attrs = doc["meshes"][node["mesh"]]["primitives"][0]["attributes"]
        xyz, normals, colors = (vectors(doc, blob, attrs[key]) for key in ("POSITION", "NORMAL", "COLOR_0"))
        if len(xyz) != 3 * SIDE * SIDE:
            raise ValueError("Unexpected Azure Coast terrain resolution")
        tx = round((xyz[0] + 64) / WIDTH)
        tz = round((64 - xyz[-2]) / WIDTH)
        tile = bytearray(SIDE * SIDE * LAND_RECORD.size)
        for z in range(SIDE):
            for x in range(SIDE):
                p = ((SIDE - 1 - z) * SIDE + x) * 3
                if abs(xyz[p] - (-64 + tx * WIDTH + SPACING * x)) > 0.001 or abs(xyz[p + 1] - (64 - tz * WIDTH - SPACING * z)) > 0.001:
                    raise ValueError("Terrain vertices are out of grid order")
                color = [round(max(0, min(1, v)) * 255) for v in colors[p:p + 3]]
                nx, ny, nz = normals[p:p + 3]
                LAND_RECORD.pack_into(tile, (z * SIDE + x) * LAND_RECORD.size, xyz[p + 2] * 1000,
                                      *color, round(nx * 127), round(nz * 127), round(-ny * 127))
        tiles[(tx, tz)] = tile
    if set(tiles) != {(x, z) for z in range(TILES) for x in range(TILES)}:
        raise ValueError("Expected all 64 terrain tiles")
    return tiles


def write_mesh_library(path, doc, source, ids):
    """Keep only buffers used by the prop library. Terrain and dense pine meshes are omitted."""
    buffer = bytearray()
    views = []
    accessors = []
    view_map = {}
    accessor_map = {}

    def copy_accessor(index):
        if index not in accessor_map:
            accessor = dict(doc["accessors"][index])
            view_index = accessor["bufferView"]
            if view_index not in view_map:
                original = doc["bufferViews"][view_index]
                offset = original.get("byteOffset", 0)
                view_map[view_index] = len(views)
                views.append(dict(original, byteOffset=len(buffer)))
                buffer.extend(memoryview(source)[offset:offset + original["byteLength"]])
                buffer.extend(b"\0" * (-len(buffer) % 4))
            accessor["bufferView"] = view_map[view_index]
            accessor_map[index] = len(accessors)
            accessors.append(accessor)
        return accessor_map[index]

    meshes = []
    nodes = []
    for mesh_id in ids:
        mesh = doc["meshes"][mesh_id]
        primitives = []
        for original in mesh["primitives"]:
            primitive = dict(original, indices=copy_accessor(original["indices"]))
            primitive["attributes"] = {name: copy_accessor(i) for name, i in original["attributes"].items()}
            primitives.append(primitive)
        meshes.append(dict(mesh, primitives=primitives))
        nodes.append({"name": f"Prop_{mesh_id}", "mesh": len(meshes) - 1})
    data = {
        "asset": {"version": "2.0"},
        "scene": 0,
        "scenes": [{"nodes": list(range(len(nodes)))}],
        "nodes": nodes,
        "meshes": meshes,
        "materials": doc["materials"],
        "accessors": accessors,
        "bufferViews": views,
        "buffers": [{"byteLength": len(buffer)}],
    }
    key = json.dumps(data, separators=(",", ":")).encode()
    key += b" " * (-len(key) % 4)
    with path.open("wb") as output:
        output.write(struct.pack("<4s4I", b"glTF", 2, 28 + len(key) + len(buffer), len(key), 0x4E4F534A))
        output.write(key)
        output.write(struct.pack("<2I", len(buffer), 0x004E4942))
        output.write(buffer)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("output", type=Path)
    config = parser.parse_args()
    config.output.mkdir(parents=True, exist_ok=True)
    doc, blob = read_source(config.source)
    nodes = doc["nodes"]
    root = nodes[doc["scenes"][doc["scene"]]["nodes"][0]]
    groups = {nodes[i]["name"]: nodes[i]["children"] for i in root["children"]}
    tiles = terrain_tiles(doc, blob, groups["Terrain"])
    props = [[] for _ in range(TILES * TILES)]
    catalog = {nodes[i]["mesh"] for i in groups["Roads and rivers"]}
    counts = {}
    collision_meshes = set()
    for group in GROUPS:
        counts[group] = len(groups[group])
        for i in groups[group]:
            node = nodes[i]
            x, y, h = node["translation"]
            sx, sy, sz = node["scale"]
            rx, ry, rz, rw = node["rotation"]
            if abs(rx) + abs(ry) > 0.0001:
                raise ValueError(f"Unexpected prop rotation on {node['name']}")
            mesh = 0 if group == "Pines" else node["mesh"]
            if mesh:
                catalog.add(mesh)
            if group in LANDMARK_GROUPS:
                collision_meshes.add(mesh)
            tx = min(TILES - 1, max(0, int((x + 64) / WIDTH)))
            tz = min(TILES - 1, max(0, int((64 - y) / WIDTH)))
            props[tz * TILES + tx].append(PROP_RECORD.pack(mesh, x * 1000, h * 1000, -y * 1000,
                                                          sx * 1000, sy * 1000, sz * 1000, 2 * atan2(rz, rw)))
    with (config.output / "terrain.bin").open("wb") as output:
        output.write(b"AC01")
        for z in range(TILES):
            for x in range(TILES):
                output.write(tiles[(x, z)])
        for entries in props:
            output.write(struct.pack("<I", len(entries)))
            output.writelines(entries)
    write_mesh_library(config.output / "coast_props.glb", doc, blob, sorted(catalog))
    print(f"Baked {len(tiles)} terrain tiles and {sum(counts.values())} props. {counts}; structure meshes {sorted(collision_meshes)}")


if __name__ == "__main__":
    main()
