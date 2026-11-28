"""Build the editable, deterministic GLB models for Vành Đai Hắc Thạch."""
import json
import math
import random
import struct
from collections import defaultdict
from pathlib import Path

OUTPUT = Path(__file__).resolve().parents[2] / "assets/world/orbital"
TAU = math.tau

PALETTE = {
    "Armour": ((.16, .22, .31), .43, .56),
    "Trim": ((.26, .32, .40), .62, .42),
    "Frame": ((.075, .095, .128), .52, .67),
    "Cables": ((.25, .13, .078), .56, .62),
    "Panel": ((.065, .105, .18), .34, .60),
    "Basalt": ((.17, .22, .30), .08, .86),
    "Iron": ((.27, .22, .22), .24, .83),
    "Cyan": ((.04, .62, .78), .18, .43, (.04, .57, .78), 3.0),
    "Amber": ((.92, .43, .095), .18, .62, (1., .43, .08), 2.5),
    "Red": ((.88, .16, .10), .1, .45, (.90, .10, .05), 2.5),
}


def add(a, b):
    return tuple(x + y for x, y in zip(a, b))


def sub(a, b):
    return tuple(x - y for x, y in zip(a, b))


def scale(a, factor):
    return tuple(x * factor for x in a)


def dot(a, b):
    return sum(x * y for x, y in zip(a, b))


def cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def unit(v):
    return scale(v, 1 / math.sqrt(dot(v, v)))


class Model:
    def __init__(self, seed):
        self.rng = random.Random(seed)
        self.surfaces = defaultdict(list)

    def triangle(self, group, material, a, b, c, shade=1., outward=None):
        normal = unit(cross(sub(b, a), sub(c, a)))
        if outward is not None and dot(normal, outward) < 0:
            b, c = c, b
            normal = scale(normal, -1)
        points = [(p, normal, (shade, shade, shade)) for p in (a, b, c)]
        self.surfaces[group, material].extend(points)

    def quad(self, group, material, corners, outward, shade=1.):
        a, b, c, d = corners
        self.triangle(group, material, a, b, c, shade, outward)
        self.triangle(group, material, a, c, d, shade, outward)

    def box(self, group, material, center, dims, along=(1., 0., 0.), tall=(0., 1., 0.)):
        across = unit(cross(along, tall))
        axes = [unit(along), unit(cross(across, along)), across]
        for axis, direction in ((a, d) for a in range(3) for d in (-1, 1)):
            rest = [(axis + 1) % 3, (axis + 2) % 3]
            normal = scale(axes[axis], direction)
            face = add(center, scale(normal, dims[axis] / 2))
            u, v = (scale(axes[j], dims[j] / 2) for j in rest)
            corners = [add(add(face, scale(u, s)), scale(v, t)) for s, t in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
            self.quad(group, material, corners, normal, self.rng.uniform(.76, 1.15))

    def bar(self, group, material, a, b, width):
        delta = sub(b, a)
        along = unit(delta)
        up = (0, 1, 0) if abs(along[1]) < .95 else (0, 0, 1)
        self.box(group, material, scale(add(a, b), .5), (math.sqrt(dot(delta, delta)), width, width), along, up)

    def arc(self, group, material, r_inner, r_outer, thick, u, v, *, x=0., sections=12):
        def point(radius, angle, d):
            return (x + d * thick / 2, radius * math.sin(angle), radius * math.cos(angle))

        for i in range(sections):
            t0 = u + (v - u) * i / sections
            t1 = u + (v - u) * (i + 1) / sections
            mid = (t1 + t0) / 2
            radial = (0, math.sin(mid), math.cos(mid))
            for depth in (-1, 1):
                self.quad(group, material, [point(radius, t, depth) for radius, t in
                    ((r_inner, t0), (r_outer, t0), (r_outer, t1), (r_inner, t1))],
                    (depth, 0, 0), self.rng.uniform(.74, 1.08))
            for radius, outward in ((r_inner, -1), (r_outer, 1)):
                self.quad(group, material, [point(radius, t, d) for t, d in
                    ((t0, -1), (t0, 1), (t1, 1), (t1, -1))],
                    scale(radial, outward), self.rng.uniform(.74, 1.08))
        for angle, sign in ((u, -1), (v, 1)):
            self.quad(group, material, [point(radius, angle, depth) for radius, depth in
                ((r_inner, -1), (r_outer, -1), (r_outer, 1), (r_inner, 1))],
                scale((0, math.cos(angle), -math.sin(angle)), sign))

    def rock(self, group, material, center, radii, *, steps=15, layers=9, lean=(0., 0.), crystals=None):
        rx, ry, rz = radii
        rings = []
        for j in range(layers + 1):
            t = -1 + 2 * j / layers
            profile = math.sqrt(max(.055, 1 - t * t))
            ring = []
            for k in range(steps):
                a = k / steps * TAU
                jagged = 1 + .19 * math.sin(3 * a + t * 1.4) + .09 * math.cos(7 * a - t * 3) + self.rng.uniform(-.10, .10)
                ring.append(add(center, (rx * math.cos(a) * profile * jagged + lean[0] * t,
                                         ry * (t + self.rng.uniform(-.054, .054)),
                                         rz * math.sin(a) * profile * jagged + lean[1] * t)))
            rings.append(ring)

        for j, (lower, upper) in enumerate(zip(rings, rings[1:])):
            for k in range(steps):
                n = (k + 1) % steps
                a, b, c, d = lower[k], lower[n], upper[n], upper[k]
                radial = sub(scale(add(add(a, b), add(c, d)), .25), center)
                self.triangle(group, material, a, b, c, self.rng.uniform(.63, 1.14), radial)
                self.triangle(group, material, a, c, d, self.rng.uniform(.71, 1.17), radial)

        for end, normal in ((-1, (0, 1, 0)), (0, (0, -1, 0))):
            rim = rings[end]
            tip = add(center, (lean[0] * normal[1], ry * normal[1] * 1.04, lean[1] * normal[1]))
            for k in range(steps):
                self.triangle(group, material, tip, rim[k], rim[(k + 1) % steps], .73, normal)

        if crystals:
            for face in (steps // 2, 0):
                ridge = []
                for j in range(1, layers):
                    edge = rings[j][(face + (j // 2) % 2) % steps]
                    radial = unit((edge[0] - center[0], 0, edge[2] - center[2]))
                    ridge.append(add(edge, scale(radial, .62)))
                for j, (a, b) in enumerate(zip(ridge, ridge[1:])):
                    branch = add(scale(add(a, b), .5), (0, 4, (-1) ** j * 3.4))
                    self.bar("Details", crystals, a, branch, .54 + (j % 3) * .19)
                    self.bar("Details", crystals, branch, b, .69 + (j % 3) * .27)
                    if j % 3 == 1:
                        self.bar("Details", crystals, branch, add(branch, (-2, 11, 7)), .36)

    def write(self, name):
        data = bytearray()
        accessors, views, meshes, nodes, materials = [], [], [], [], []

        def attribute(items, extrema=False):
            start = len(data)
            for item in items:
                data.extend(struct.pack("<3f", *item))
            view = len(views)
            views.append({"buffer": 0, "byteOffset": start, "byteLength": len(data) - start, "target": 34962})
            accessor = {"bufferView": view, "componentType": 5126, "count": len(items), "type": "VEC3"}
            if extrema:
                accessor["min"] = [min(values) for values in zip(*items)]
                accessor["max"] = [max(values) for values in zip(*items)]
            accessors.append(accessor)
            return len(accessors) - 1

        for name_, (color, metal, rough, *emission) in PALETTE.items():
            material = {"name": name_, "pbrMetallicRoughness": {"baseColorFactor": [*color, 1],
                        "metallicFactor": metal, "roughnessFactor": rough}}
            if emission:
                material.update(emissiveFactor=emission[0],
                                extensions={"KHR_materials_emissive_strength": {"emissiveStrength": emission[1]}})
            materials.append(material)
        groups = defaultdict(list)
        for (group, material), vertices in self.surfaces.items():
            position, normal, colors = zip(*vertices)
            groups[group].append({"attributes": {"POSITION": attribute(position, True), "NORMAL": attribute(normal),
                                  "COLOR_0": attribute(colors)}, "material": list(PALETTE).index(material)})
        for group, primitives in groups.items():
            meshes.append({"name": group, "primitives": primitives})
            nodes.append({"name": group, "mesh": len(meshes) - 1})
        model = {"asset": {"version": "2.0", "generator": "SkyBattle 3D orbital asset builder"},
                 "scene": 0, "scenes": [{"nodes": list(range(len(nodes)))}],
                 "nodes": nodes, "meshes": meshes, "materials": materials,
                 "buffers": [{"byteLength": len(data)}], "bufferViews": views, "accessors": accessors,
                 "extensionsUsed": ["KHR_materials_emissive_strength"]}
        manifest = json.dumps(model, separators=(",", ":")).encode()
        manifest += b" " * (-len(manifest) % 4)
        glb = struct.pack("<4sII", b"glTF", 2, 28 + len(manifest) + len(data))
        glb += struct.pack("<I4s", len(manifest), b"JSON") + manifest
        glb += struct.pack("<I4s", len(data), b"BIN\x00") + data
        (OUTPUT / f"{name}.glb").write_bytes(glb)


def station():
    model = Model(44)
    sections = [(-.40, .74), (.9, 2.5), (2.63, 3.61), (4.01, 4.71), (5.08, 5.64)]
    for i, (start, end) in enumerate(sections):
        x = (0., 8., -8., 16., -14.)[i]
        model.arc("SolidStation", "Frame", 166, 231, 39, start, end, x=x, sections=15)
        model.arc("Details", "Trim", 156, 164, 45, start + .035, end - .03, x=x, sections=13)
        model.arc("Details", "Frame", 236, 249, 19, start + .025, end - .035, x=x + 5, sections=13)
        count = max(5, int((end - start) * 12))
        for k in range(count):
            a = start + (end - start) * (k + .5) / count
            radial = (0, math.sin(a), math.cos(a))
            tangent = (0, math.cos(a), -math.sin(a))
            plate_center = add((x, 0, 0), scale(radial, 200))
            for side in (-1, 1):
                panel_center = add(plate_center, (side * (24 + k % 3), 0, 0))
                model.box("Details", "Armour", panel_center, (17, 45 - k % 4 * 3, 10), tangent, radial)
                stripe = add(add(panel_center, (side * 5.2, 0, 0)), scale(radial, -12))
                model.box("Details", "Cyan" if k % 5 == 0 else "Amber", stripe, (4.2, 8, 2.4), tangent, radial)
            model.box("Details", "Trim", add(plate_center, scale(radial, 35)), (6.5, 34, 31), tangent, radial)
            if k % 4 == 0:
                tip = add(add(plate_center, (13, 0, 0)), scale(radial, 64))
                model.bar("Details", "Panel", add(plate_center, scale(radial, 39)), tip, 2.5)
                model.box("Details", "Cyan", tip, (3.8, 5.5, 3.8))
        for tip in (start, end):
            for k in range(10):
                a = tip + (-.16 if tip == start else .16) * model.rng.random()
                radius = model.rng.uniform(169, 227)
                velocity = model.rng.uniform(-15, 15)
                model.bar("Details", "Cables", (x + velocity, radius * math.sin(tip), radius * math.cos(tip)),
                          (x + velocity * 1.8, radius * math.sin(a), radius * math.cos(a)), model.rng.uniform(.7, 2.2))
    for y, z in ((-103, 221), (117, -201), (-205, -103)):
        model.box("SolidStation", "Armour", (-36, y, z), (112, 27, 62))
        model.box("Details", "Panel", (-66, y + 17, z), (74, 6, 50))
        for dz in (-22, 22):
            model.box("Details", "Cyan", (-81, y + 21, z + dz), (41, 1.5, 2.9))
        model.box("Details", "Trim", (6, y + 29, z), (23, 39, 21))
        model.bar("Details", "Frame", (6, y + 42, z), (8, y + 69, z + 4), 2.7)
    model.write("broken_station")


def pillars():
    for name, seed, radii, lean in (("basalt_spire_a", 610, (84, 271, 110), (45, 25)),
                                      ("basalt_spire_b", 792, (73, 212, 94), (-28, -41))):
        model = Model(seed)
        model.rock("SolidRock", "Basalt", (0, 0, 0), radii, steps=24, layers=16, lean=lean, crystals="Cyan")
        for i in range(7):
            scale_ = model.rng.uniform(5, 18)
            model.rock("Details", "Basalt", (model.rng.uniform(-155, 145), model.rng.uniform(-190, 165),
                       model.rng.uniform(-115, 115)), (scale_, scale_ * 1.5, scale_ * .75), steps=7, layers=4)
        model.write(name)


def amber_arch():
    model = Model(735)
    # A continuous natural arch, with a clear low channel between the two feet.
    columns, sides = 36, 19
    rings = []
    for i in range(columns + 1):
        t = i * math.pi / columns
        y, z = 258 * math.sin(t), 267 * math.cos(t)
        thickness = 61 + 23 * math.sin(t * 2.7) + 32 * math.sin(t) + 7 * math.sin(t * 8)
        ring = []
        for k in range(sides):
            angle = k * TAU / sides
            size = thickness * model.rng.uniform(.81, 1.21)
            radial = math.sin(angle) * size
            x = math.cos(angle) * size * 1.30 + 28 * math.sin(2 * t)
            ring.append((x, y + radial * math.sin(t), z + radial * math.cos(t)))
        rings.append(ring)
    for i, (first, second) in enumerate(zip(rings, rings[1:])):
        t = (i + .5) * math.pi / columns
        center = (28 * math.sin(2 * t), 258 * math.sin(t), 267 * math.cos(t))
        for k in range(sides):
            n = (k + 1) % sides
            verts = (first[k], first[n], second[n], second[k])
            mid = scale(add(add(verts[0], verts[1]), add(verts[2], verts[3])), .25)
            model.quad("SolidRock", "Iron", verts, sub(mid, center), model.rng.uniform(.61, 1.15))
            if 7 <= i <= 30 and k in (8, 9, 10, 11) and (i * 7 + k) % 6 == 0:
                visible = add(mid, scale(unit(sub(mid, center)), 5))
                model.rock("Details", "Amber", visible, (3, model.rng.uniform(3, 9), model.rng.uniform(3, 7)),
                           steps=5, layers=4, lean=(3, 1))
    for index, z in ((0, 272), (-1, -272)):
        ring = rings[index]
        tip = (0, -54, z)
        for k in range(sides):
            model.triangle("SolidRock", "Iron", tip, ring[k], ring[(k + 1) % sides], .8, (0, -1, 0))
        model.rock("SolidRock", "Iron", (-7, -38, z), (77, 94, 89), steps=12, layers=6, lean=(14, 18))
    for i in range(6, columns - 5):
        side_a = 9 + (i // 2) % 2
        side_b = 9 + ((i + 1) // 2) % 2
        a = add(rings[i][side_a], (-1.8, 0, 0))
        b = add(rings[i + 1][side_b], (-1.8, 0, 0))
        crack = add(scale(add(a, b), .5), (-4., (-1) ** i * 5., 7.))
        model.bar("Details", "Amber", a, crack, model.rng.uniform(.95, 2.9))
        model.bar("Details", "Amber", crack, b, model.rng.uniform(.95, 2.9))
    model.write("amber_arch")


def details():
    for index in range(3):
        model = Model(27 + index)
        model.rock("SolidRock", "Basalt" if index % 2 == 0 else "Iron", (0, 0, 0),
                   (1.0, .85 + index * .12, 1.1), steps=8, layers=5, lean=(.07, .1))
        model.write(f"debris_{index + 1}")


if __name__ == "__main__":
    OUTPUT.mkdir(parents=True, exist_ok=True)
    station()
    pillars()
    amber_arch()
    details()
