"""Create display and gameplay GLBs by sharing byte-identical embedded images.

Geometry, UVs, transforms, materials, sampler settings, and texture slot assignments stay intact.
The source archive and its extracted originals are never written by this utility.
"""

from hashlib import sha256
import json
from pathlib import Path
import struct


PROJECT = Path(__file__).resolve().parents[2]
SOURCE = PROJECT / "artwork/titanclaw"
RUNTIME = PROJECT / "assets/aircraft/titanclaw"
MODEL_NAMES = ("Titanclaw_Magma_Crown", "Titanclaw_Magma_Crown_Game")


def encode_chunk(payload, kind, padding):
    payload += padding * (-len(payload) % 4)
    return struct.pack("<I4s", len(payload), kind) + payload


def share_identical_images(source):
    glb = source.read_bytes()
    assert glb[:8] == b"glTF\x02\0\0\0"
    length, kind = struct.unpack_from("<I4s", glb, 12)
    assert kind == b"JSON"
    document = json.loads(glb[20:20 + length])
    binary_length, binary_kind = struct.unpack_from("<I4s", glb, 20 + length)
    assert binary_kind == b"BIN\0" and len(document["buffers"]) == 1
    binary = glb[28 + length:28 + length + binary_length]

    def original_view(view):
        start = view.get("byteOffset", 0)
        return binary[start:start + view["byteLength"]]

    images = document["images"]
    views = document["bufferViews"]
    view_payloads = [original_view(view) for view in views]
    unique_images = []
    image_by_hash = {}
    image_remap = {}
    shared_views = {}
    for index, image in enumerate(images):
        view_index = image["bufferView"]
        signature = (image["mimeType"], sha256(view_payloads[view_index]).digest())
        if signature not in image_by_hash:
            image_by_hash[signature] = len(unique_images)
            unique_images.append(image)
        image_remap[index] = image_by_hash[signature]
        shared_views[view_index] = unique_images[image_remap[index]]["bufferView"]
        assert view_payloads[view_index] == view_payloads[shared_views[view_index]]

    document["images"] = unique_images
    for texture in document["textures"]:
        assert not any("source" in extension for extension in texture.get("extensions", {}).values())
        texture["source"] = image_remap[texture["source"]]

    runtime_buffer = bytearray()
    offsets = {}
    for index, payload in enumerate(view_payloads):
        canonical = shared_views.get(index, index)
        if canonical not in offsets:
            runtime_buffer.extend(b"\0" * (-len(runtime_buffer) % 4))
            offsets[canonical] = len(runtime_buffer)
            runtime_buffer.extend(payload)
        views[index]["byteOffset"] = offsets[canonical]
        start = offsets[canonical]
        assert runtime_buffer[start:start + len(payload)] == payload

    document["buffers"][0]["byteLength"] = len(runtime_buffer)
    json_chunk = encode_chunk(json.dumps(document, separators=(",", ":")).encode(), b"JSON", b" ")
    binary_chunk = encode_chunk(bytes(runtime_buffer), b"BIN\0", b"\0")
    output = struct.pack("<4sII", b"glTF", 2, 12 + len(json_chunk) + len(binary_chunk)) + json_chunk + binary_chunk
    print(f"{source.name}: {len(images)} images → {len(unique_images)}, {len(glb):,} → {len(output):,} bytes")
    return output


if __name__ == "__main__":
    for name in MODEL_NAMES:
        result = share_identical_images(SOURCE / f"{name}.glb")
        (RUNTIME / f"{name}_Runtime.glb").write_bytes(result)
