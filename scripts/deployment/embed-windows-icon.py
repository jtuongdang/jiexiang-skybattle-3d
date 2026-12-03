#!/usr/bin/env python3
"""
Embed a Windows .ico file into a PE (.exe) binary natively on macOS/Linux
without requiring Wine or rcedit.

Preserves all existing PE resources (version info, manifests, etc.) while
replacing RT_ICON (3) and RT_GROUP_ICON (14) with the entries from the .ico.
Appends a new .rsrc section so existing section RVAs and relocations remain
completely untouched.
"""

from __future__ import annotations

import struct
import sys
from pathlib import Path

RT_ICON = 3
RT_GROUP_ICON = 14
LANG_NEUTRAL = 0x0409  # en-US


def align_up(value: int, alignment: int) -> int:
    return ((value + alignment - 1) // alignment) * alignment


def parse_ico(ico_bytes: bytes) -> list[tuple[bytes, bytes]]:
    """Return list of (GRPICONDIRENTRY_14_bytes_with_id, raw_image_bytes)."""
    if len(ico_bytes) < 6:
        raise ValueError("Invalid ICO file: too short")
    reserved, img_type, count = struct.unpack_from("<HHH", ico_bytes, 0)
    if reserved != 0 or img_type != 1 or count == 0:
        raise ValueError(f"Invalid ICO header: reserved={reserved} type={img_type} count={count}")

    entries: list[tuple[bytes, bytes]] = []
    for idx in range(count):
        off = 6 + idx * 16
        w, h, color_count, res, planes, bit_count, bytes_in_res, img_off = struct.unpack_from(
            "<BBBBHHII", ico_bytes, off
        )
        img_data = ico_bytes[img_off : img_off + bytes_in_res]
        if len(img_data) != bytes_in_res:
            raise ValueError(f"Truncated ICO image entry #{idx + 1}")
        # Ensure planes / bit_count are sensible for PNG-compressed entries
        if planes == 0:
            planes = 1
        if bit_count == 0:
            bit_count = 32
        icon_id = idx + 1
        grp_entry = struct.pack(
            "<BBBBHHIH", w, h, color_count, 0, planes, bit_count, bytes_in_res, icon_id
        )
        entries.append((grp_entry, img_data))
    return entries


def rva_to_offset(rva: int, sections: list[dict]) -> int:
    for sec in sections:
        vstart = sec["vrva"]
        vend = vstart + max(sec["vsize"], sec["rsize"])
        if vstart <= rva < vend:
            return sec["rptr"] + (rva - vstart)
    raise ValueError(f"RVA {hex(rva)} not found in any section")


def parse_rsrc_tree(
    pe_data: bytes, rsrc_base_off: int, rsrc_rva: int, sections: list[dict]
) -> dict:
    """
    Parse a 3-level Win32 resource tree into nested dicts:
      tree[type_key][name_key][lang_key] = (raw_bytes, codepage)
    where keys are either int (ID) or str (name).
    """

    def read_name(rel_off: int) -> str:
        pos = rsrc_base_off + (rel_off & 0x7FFFFFFF)
        length = struct.unpack_from("<H", pe_data, pos)[0]
        return pe_data[pos + 2 : pos + 2 + length * 2].decode("utf-16-le")

    def walk(dir_rel_off: int, depth: int):
        pos = rsrc_base_off + (dir_rel_off & 0x7FFFFFFF)
        _chars, _ts, _maj, _min, num_named, num_id = struct.unpack_from("<IIHHHH", pe_data, pos)
        result = {}
        entry_pos = pos + 16
        for _ in range(num_named + num_id):
            name_or_id, data_or_subdir = struct.unpack_from("<II", pe_data, entry_pos)
            entry_pos += 8
            key = read_name(name_or_id) if (name_or_id & 0x80000000) else name_or_id
            if data_or_subdir & 0x80000000:
                result[key] = walk(data_or_subdir, depth + 1)
            else:
                leaf_pos = rsrc_base_off + data_or_subdir
                data_rva, data_size, codepage, _reserved = struct.unpack_from("<IIII", pe_data, leaf_pos)
                file_off = rva_to_offset(data_rva, sections)
                result[key] = (pe_data[file_off : file_off + data_size], codepage)
        return result

    return walk(0, 0)


def build_rsrc_section(tree: dict, base_rva: int) -> bytes:
    """Serialize a 3-level resource tree into a valid .rsrc section starting at base_rva."""

    def sort_keys(d: dict) -> tuple[list[str], list[int]]:
        named = sorted([k for k in d.keys() if isinstance(k, str)])
        ids = sorted([k for k in d.keys() if isinstance(k, int)])
        return named, ids

    # Collect all directories (BFS-like layout: dirs -> leaf headers -> unicode strings -> raw data)
    # First pass: assign offsets to all directory tables and leaf data entries.
    dir_entries: list[tuple[int, dict]] = []
    leaf_entries: list[tuple[int, bytes, int]] = []
    strings: dict[str, int] = {}

    def measure_dir(node: dict) -> int:
        named, ids = sort_keys(node)
        return 16 + 8 * (len(named) + len(ids))

    # Build flat list of directory nodes with offsets
    cursor = 0
    dir_offsets: dict[int, int] = {}

    def assign_dirs(node: dict):
        nonlocal cursor
        dir_offsets[id(node)] = cursor
        dir_entries.append((cursor, node))
        cursor += measure_dir(node)
        named, ids = sort_keys(node)
        for k in named:
            strings.setdefault(k, -1)
        for k in named + ids:
            child = node[k]
            if isinstance(child, dict):
                assign_dirs(child)

    assign_dirs(tree)

    # Assign leaf IMAGE_RESOURCE_DATA_ENTRY offsets
    leaf_offsets: dict[int, int] = {}

    def assign_leaves(node: dict):
        nonlocal cursor
        named, ids = sort_keys(node)
        for k in named + ids:
            child = node[k]
            if isinstance(child, dict):
                assign_leaves(child)
            else:
                leaf_offsets[id(child)] = cursor
                raw_bytes, codepage = child
                leaf_entries.append((cursor, raw_bytes, codepage))
                cursor += 16

    assign_leaves(tree)

    # Assign string offsets (2-byte aligned)
    cursor = align_up(cursor, 2)
    string_blob = bytearray()
    str_base = cursor
    for s in sorted(strings.keys()):
        strings[s] = str_base + len(string_blob)
        encoded = s.encode("utf-16-le")
        string_blob += struct.pack("<H", len(s)) + encoded
    cursor = str_base + len(string_blob)

    # Assign data payload offsets (4-byte aligned)
    cursor = align_up(cursor, 4)
    data_blob = bytearray()
    data_base = cursor
    leaf_data_rvas: list[int] = []
    for _loff, raw_bytes, _cp in leaf_entries:
        pad = align_up(len(data_blob), 4) - len(data_blob)
        if pad:
            data_blob += b"\x00" * pad
        leaf_data_rvas.append(base_rva + data_base + len(data_blob))
        data_blob += raw_bytes

    # Assemble final bytes
    out = bytearray()

    for _doff, node in dir_entries:
        named, ids = sort_keys(node)
        out += struct.pack("<IIHHHH", 0, 0, 0, 0, len(named), len(ids))
        for k in named:
            child = node[k]
            name_field = 0x80000000 | strings[k]
            if isinstance(child, dict):
                off_field = 0x80000000 | dir_offsets[id(child)]
            else:
                off_field = leaf_offsets[id(child)]
            out += struct.pack("<II", name_field, off_field)
        for k in ids:
            child = node[k]
            if isinstance(child, dict):
                off_field = 0x80000000 | dir_offsets[id(child)]
            else:
                off_field = leaf_offsets[id(child)]
            out += struct.pack("<II", k, off_field)

    for (loff, raw_bytes, codepage), data_rva in zip(leaf_entries, leaf_data_rvas):
        assert len(out) == loff
        out += struct.pack("<IIII", data_rva, len(raw_bytes), codepage, 0)

    if len(out) < str_base:
        out += b"\x00" * (str_base - len(out))
    out += string_blob

    if len(out) < data_base:
        out += b"\x00" * (data_base - len(out))
    out += data_blob

    return bytes(out)


def compute_pe_checksum(pe_bytes: bytearray, checksum_offset: int) -> int:
    """Standard Win32 ImageHlp PE checksum."""
    total = 0
    length = len(pe_bytes)
    # Zero out checksum field during calculation
    saved = bytes(pe_bytes[checksum_offset : checksum_offset + 4])
    pe_bytes[checksum_offset : checksum_offset + 4] = b"\x00\x00\x00\x00"
    try:
        limit = length - (length % 4)
        for i in range(0, limit, 4):
            val = struct.unpack_from("<I", pe_bytes, i)[0]
            total = (total & 0xFFFFFFFF) + val + (total >> 32)
            if total > 0xFFFFFFFF:
                total = (total & 0xFFFFFFFF) + (total >> 32)
        if length % 4:
            tail = pe_bytes[limit:] + b"\x00" * (4 - (length % 4))
            val = struct.unpack("<I", tail)[0]
            total = (total & 0xFFFFFFFF) + val + (total >> 32)
            if total > 0xFFFFFFFF:
                total = (total & 0xFFFFFFFF) + (total >> 32)
        total = (total & 0xFFFF) + (total >> 16)
        total = total + (total >> 16)
        return (total & 0xFFFF) + length
    finally:
        pe_bytes[checksum_offset : checksum_offset + 4] = saved


def embed_icon(exe_path: Path, ico_path: Path) -> None:
    pe = bytearray(exe_path.read_bytes())
    ico_entries = parse_ico(ico_path.read_bytes())

    pe_off = struct.unpack_from("<I", pe, 0x3C)[0]
    if pe[pe_off : pe_off + 4] != b"PE\x00\x00":
        raise ValueError(f"{exe_path} is not a valid PE executable")

    num_sec = struct.unpack_from("<H", pe, pe_off + 6)[0]
    opt_size = struct.unpack_from("<H", pe, pe_off + 20)[0]
    opt_off = pe_off + 24
    magic = struct.unpack_from("<H", pe, opt_off)[0]
    if magic not in (0x10B, 0x20B):
        raise ValueError(f"Unsupported PE optional header magic: {hex(magic)}")
    is_pe32p = magic == 0x20B

    sec_align, file_align = struct.unpack_from("<II", pe, opt_off + 32)
    size_of_headers = struct.unpack_from("<I", pe, opt_off + 60)[0]
    checksum_off = opt_off + 64
    dd_off = opt_off + (112 if is_pe32p else 96)
    rsrc_rva, rsrc_size = struct.unpack_from("<II", pe, dd_off + 2 * 8)

    sec_off = opt_off + opt_size
    sections: list[dict] = []
    for i in range(num_sec):
        s = sec_off + i * 40
        name = pe[s : s + 8].rstrip(b"\x00").decode("ascii", "replace")
        vsize, vrva, rsize, rptr, _, _, _, _, chars = struct.unpack_from("<IIIIIIHHI", pe, s + 8)
        sections.append(
            {
                "index": i,
                "offset": s,
                "name": name,
                "vsize": vsize,
                "vrva": vrva,
                "rsize": rsize,
                "rptr": rptr,
                "chars": chars,
            }
        )

    # Parse existing resource tree if present
    tree: dict = {}
    if rsrc_rva and rsrc_size:
        rsrc_file_off = rva_to_offset(rsrc_rva, sections)
        tree = parse_rsrc_tree(bytes(pe), rsrc_file_off, rsrc_rva, sections)

    # Preserve existing group icon ID/name if valid; fall back to "GODOT_ICON"
    # (Godot 4.7's built-in resource writer can leave an empty string "" key which Windows Explorer ignores).
    existing_group_keys = [
        k for k in tree.get(RT_GROUP_ICON, {}).keys()
        if (isinstance(k, int) and k > 0) or (isinstance(k, str) and len(k) > 0)
    ]
    group_key = existing_group_keys[0] if existing_group_keys else "GODOT_ICON"
    existing_lang = LANG_NEUTRAL
    raw_groups = tree.get(RT_GROUP_ICON, {})
    if raw_groups:
        first_group = next(iter(raw_groups.values()))
        langs = list(first_group.keys())
        if langs:
            existing_lang = langs[0]

    # Replace RT_ICON and RT_GROUP_ICON completely with new ICO entries
    rt_icon_dir: dict = {}
    grp_header = struct.pack("<HHH", 0, 1, len(ico_entries))
    grp_body = bytearray(grp_header)
    for idx, (grp_entry, img_data) in enumerate(ico_entries, start=1):
        rt_icon_dir[idx] = {existing_lang: (img_data, 0)}
        grp_body += grp_entry

    tree[RT_ICON] = rt_icon_dir
    tree[RT_GROUP_ICON] = {group_key: {existing_lang: (bytes(grp_body), 0)}}

    # Ensure there is space for a new 40-byte section header
    new_sec_hdr_off = sec_off + num_sec * 40
    if new_sec_hdr_off + 40 > size_of_headers:
        raise RuntimeError("No room in PE header table for a new .rsrc section")

    # Preserve any overlay data after the last raw section (if present)
    last_raw_end = max(sec["rptr"] + sec["rsize"] for sec in sections)
    overlay = bytes(pe[last_raw_end:]) if len(pe) > last_raw_end else b""
    if overlay:
        del pe[last_raw_end:]

    new_vrva = align_up(max(sec["vrva"] + max(sec["vsize"], sec["rsize"]) for sec in sections), sec_align)
    new_rptr = align_up(len(pe), file_align)
    if len(pe) < new_rptr:
        pe += b"\x00" * (new_rptr - len(pe))

    rsrc_bytes = build_rsrc_section(tree, new_vrva)
    new_vsize = len(rsrc_bytes)
    new_rsize = align_up(new_vsize, file_align)
    padded_rsrc = rsrc_bytes + b"\x00" * (new_rsize - new_vsize)
    pe += padded_rsrc
    if overlay:
        pe += overlay

    # Write new section header (.rsrc2)
    sec_name = b".rsrc2\x00\x00"
    sec_chars = 0x40000040  # IMAGE_SCN_CNT_INITIALIZED_DATA | IMAGE_SCN_MEM_READ
    struct.pack_into(
        "<8sIIIIIIHHI",
        pe,
        new_sec_hdr_off,
        sec_name,
        new_vsize,
        new_vrva,
        new_rsize,
        new_rptr,
        0,
        0,
        0,
        0,
        sec_chars,
    )

    # Update NumberOfSections, SizeOfImage, and Resource DataDirectory[2]
    struct.pack_into("<H", pe, pe_off + 6, num_sec + 1)
    new_size_of_image = align_up(new_vrva + new_vsize, sec_align)
    struct.pack_into("<I", pe, opt_off + 56, new_size_of_image)
    struct.pack_into("<II", pe, dd_off + 2 * 8, new_vrva, new_vsize)

    # Recompute PE checksum
    new_checksum = compute_pe_checksum(pe, checksum_off)
    struct.pack_into("<I", pe, checksum_off, new_checksum)

    # Verify by re-parsing the newly written resource tree before writing to disk
    verify_sections = sections + [
        {"vrva": new_vrva, "vsize": new_vsize, "rsize": new_rsize, "rptr": new_rptr}
    ]
    verified = parse_rsrc_tree(bytes(pe), new_rptr, new_vrva, verify_sections)
    if len(verified.get(RT_ICON, {})) != len(ico_entries):
        raise RuntimeError("Post-write verification failed: RT_ICON count mismatch")
    if group_key not in verified.get(RT_GROUP_ICON, {}):
        raise RuntimeError("Post-write verification failed: RT_GROUP_ICON missing")

    tmp_path = exe_path.with_suffix(exe_path.suffix + ".tmp")
    tmp_path.write_bytes(pe)
    tmp_path.replace(exe_path)
    print(
        f"Embedded {len(ico_entries)} icons from {ico_path.name} into {exe_path.name} "
        f"(group={group_key!r}, rsrc={new_vsize} bytes, checksum={hex(new_checksum)})"
    )


def main() -> int:
    if len(sys.argv) != 3:
        print(f"Usage: {sys.argv[0]} <target.exe> <icon.ico>", file=sys.stderr)
        return 2
    embed_icon(Path(sys.argv[1]), Path(sys.argv[2]))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
