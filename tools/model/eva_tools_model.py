#!/usr/bin/env python3
"""Generates EVA tool models and textures:
  - GameData/VolumetricAsteroids/Parts/HandDrill/VAHandDrill.{mu,png}
  - GameData/VolumetricAsteroids/Parts/Dynamite/VADynamite.{mu,png}
"""
import math, os, struct, sys, zlib

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path.insert(0, os.path.join(REPO, "tools", "vendor", "io_object_mu"))
import mu  # noqa: E402

SEG = 20


class Builder:
    def __init__(self):
        self.verts, self.uvs, self.normals, self.tris = [], [], [], []

    def add(self, p, uv, n):
        self.verts.append(p); self.uvs.append(uv); self.normals.append(n)
        return len(self.verts) - 1

    def ring(self, z, r, v, seg=SEG, ox=0.0, oy=0.0):
        out = []
        for i in range(seg + 1):
            a = 2 * math.pi * i / seg
            out.append(((ox + r * math.cos(a), oy + r * math.sin(a), z), (i / seg, v)))
        return out

    def band(self, z0, r0, z1, r1, v0, v1, seg=SEG, ox=0.0, oy=0.0):
        dz, dr = z0 - z1, r1 - r0
        l = max(1e-6, math.hypot(dz, dr))
        nr, nz = dz / l, dr / l
        a = [self.add(p, uv, (0, 0, 0)) for p, uv in self.ring(z0, r0, v0, seg, ox, oy)]
        b = [self.add(p, uv, (0, 0, 0)) for p, uv in self.ring(z1, r1, v1, seg, ox, oy)]
        for i in range(seg + 1):
            c = 2 * math.pi * i / seg
            n = (nr * math.cos(c), nr * math.sin(c), nz)
            self.normals[a[i]] = n; self.normals[b[i]] = n
        for i in range(seg):
            self.tris.append((a[i], b[i], b[i + 1]))
            self.tris.append((a[i], b[i + 1], a[i + 1]))

    def cap(self, z, r, up, v, seg=SEG, ox=0.0, oy=0.0):
        c = self.add((ox, oy, z), (0.5, v), (0, 0, 1 if up else -1))
        rim = [self.add(p, (0.5 + 0.02 * math.cos(2 * math.pi * k / seg), v), (0, 0, 1 if up else -1))
               for k, (p, _) in enumerate(self.ring(z, r, v, seg, ox, oy))]
        for i in range(seg):
            self.tris.append((c, rim[i], rim[i + 1]) if up else (c, rim[i + 1], rim[i]))

    def box(self, x0, x1, y0, y1, z0, z1, v0, v1):
        faces = [
            ((0, 0, 1), [(x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)]),
            ((0, 0, -1), [(x0, y1, z0), (x1, y1, z0), (x1, y0, z0), (x0, y0, z0)]),
            ((1, 0, 0), [(x1, y0, z0), (x1, y1, z0), (x1, y1, z1), (x1, y0, z1)]),
            ((-1, 0, 0), [(x0, y1, z0), (x0, y0, z0), (x0, y0, z1), (x0, y1, z1)]),
            ((0, 1, 0), [(x1, y1, z0), (x0, y1, z0), (x0, y1, z1), (x1, y1, z1)]),
            ((0, -1, 0), [(x0, y0, z0), (x1, y0, z0), (x1, y0, z1), (x0, y0, z1)]),
        ]
        uvs = [(0.1, v0), (0.9, v0), (0.9, v1), (0.1, v1)]
        for n, pts in faces:
            idx = [self.add(p, uv, n) for p, uv in zip(pts, uvs)]
            self.tris.append((idx[0], idx[1], idx[2]))
            self.tris.append((idx[0], idx[2], idx[3]))

    def mesh(self):
        m = mu.MuMesh()
        m.verts, m.uvs, m.normals, m.submeshes = self.verts, self.uvs, self.normals, [self.tris]
        return m


def obj(name, pos=(0, 0, 0)):
    o = mu.MuObject(name)
    o.transform = mu.MuTransform()
    o.transform.name = name
    o.transform.localPosition = pos
    o.transform.localRotation = (1, 0, 0, 0)
    o.transform.localScale = (1, 1, 1)
    o.tag_and_layer = mu.MuTagLayer()
    o.tag_and_layer.tag, o.tag_and_layer.layer = "Untagged", 0
    return o


def png(path, w, h, pixel):
    raw = b"".join(b"\0" + bytes(c for x in range(w) for c in pixel(x, y)) for y in range(h))
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
                + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def box_collider(x, y, z):
    b = Builder()
    b.box(-x, x, -y, y, -z, z, 0, 1)
    m = mu.MuMesh()
    m.verts, m.submeshes = b.verts, [b.tris]
    return m


def write_part(folder, name, builder, col_mesh, tex_fn):
    os.makedirs(folder, exist_ok=True)
    m = mu.Mu(name)
    root = obj(name)
    body = obj("body")
    body.shared_mesh = builder.mesh()
    body.renderer = mu.MuRenderer()
    body.renderer.materials = [0]
    col = obj("collider")
    col.collider = mu.MuColliderMesh(True)
    col.collider.isTrigger, col.collider.convex, col.collider.mesh = 0, 1, col_mesh
    root.children = [body, col]
    mat = mu.MuMaterial()
    mat.name, mat.shaderName = name, "KSP/Diffuse"
    mat.colorProperties = {"_Color": (1.0, 1.0, 1.0, 1.0)}
    t = mu.MuMatTex(); t.index, t.scale, t.offset = 0, (1.0, 1.0), (0.0, 0.0)
    mat.textureProperties = {"_MainTex": t}
    tex = mu.MuTexture(); tex.name, tex.type = name + ".png", 0
    m.obj, m.materials, m.textures = root, [mat], [tex]
    m.write(os.path.join(folder, name + ".mu"))
    png(os.path.join(folder, name + ".png"), 128, 128, tex_fn)
    print(f"wrote {name}.mu: {len(body.shared_mesh.verts)} verts, {len(body.shared_mesh.submeshes[0])} tris")


def build_hand_drill():
    b = Builder()
    # Motor body (vertical cylinder), handle & battery pack on the side, tapered auger bit downward
    b.cap(0.18, 0.08, True, 0.1)
    b.band(0.18, 0.08, 0.02, 0.09, 0.25, 0.45)
    b.band(0.02, 0.09, -0.04, 0.09, 0.50, 0.62)  # hazard collar
    b.cap(-0.04, 0.09, False, 0.3)
    # Tapered rotary bit
    b.band(-0.04, 0.055, -0.18, 0.042, 0.65, 0.80)
    b.band(-0.18, 0.042, -0.32, 0.024, 0.80, 0.92)
    b.band(-0.32, 0.024, -0.40, 0.0, 0.92, 0.99)
    # Grip & battery pack
    b.box(0.07, 0.18, -0.035, 0.035, 0.04, 0.15, 0.15, 0.24)
    b.box(0.14, 0.21, -0.055, 0.055, -0.01, 0.17, 0.28, 0.44)

    def tex(x, y):
        v = 1 - (y + 0.5) / 128
        u = (x + 0.5) / 128
        if v < 0.25:  # dark rubber grip
            return (45, 48, 52)
        if v < 0.48:  # yellow/orange industrial housing
            return (225, 155, 28) if y % 16 > 1 else (110, 75, 15)
        if v < 0.63:  # hazard stripe
            return (235, 190, 30) if (x + y) // 8 % 2 else (30, 30, 30)
        s = 95 + int(45 * abs(math.sin((u * 8 + v * 6) * math.pi)))
        return (s, s, s + 8)

    write_part(os.path.join(REPO, "GameData", "VolumetricAsteroids", "Parts", "HandDrill"),
               "VAHandDrill", b, box_collider(0.18, 0.09, 0.30), tex)


def build_dynamite():
    b = Builder()
    # Base plate (sits at z=0, sticks up to z=+0.28)
    b.cap(0.0, 0.18, False, 0.1)
    b.band(0.04, 0.18, 0.0, 0.18, 0.1, 0.22)
    b.cap(0.04, 0.18, True, 0.15)
    # 7 bundled red charge sticks (1 center + 6 ring)
    offsets = [(0.0, 0.0)] + [(0.085 * math.cos(a), 0.085 * math.sin(a)) for a in [i * math.pi / 3 for i in range(6)]]
    for ox, oy in offsets:
        b.band(0.24, 0.04, 0.04, 0.04, 0.28, 0.62, seg=12, ox=ox, oy=oy)
        b.cap(0.24, 0.04, True, 0.35, seg=12, ox=ox, oy=oy)
    # Hazard strap around bundle
    b.band(0.17, 0.132, 0.11, 0.132, 0.66, 0.78)
    # Detonator box + short antenna on top
    b.box(-0.07, 0.07, -0.05, 0.05, 0.24, 0.30, 0.80, 0.90)
    b.band(0.39, 0.008, 0.30, 0.010, 0.92, 0.99, seg=8, ox=0.04, oy=0.0)
    b.cap(0.39, 0.008, True, 0.95, seg=8, ox=0.04, oy=0.0)

    def tex(x, y):
        v = 1 - (y + 0.5) / 128
        if v < 0.24:  # heavy steel base plate
            g = 90 + (15 if (x // 16 + y // 16) % 2 else 0)
            return (g, g, g + 5)
        if v < 0.64:  # red demolition sticks with subtle paper wrap lines
            r = 185 if y % 20 > 1 else 130
            return (r, 34, 28)
        if v < 0.79:  # hazard tape
            return (235, 190, 30) if (x + y) // 8 % 2 else (28, 28, 28)
        if v < 0.91:  # dark grey detonator timer box with red LED patch
            if 52 < x < 76 and 16 < y < 28:
                return (245, 50, 40)
            return (55, 58, 64)
        return (190, 195, 200)  # antenna

    write_part(os.path.join(REPO, "GameData", "VolumetricAsteroids", "Parts", "Dynamite"),
               "VADynamite", b, box_collider(0.18, 0.18, 0.20), tex)


if __name__ == "__main__":
    build_hand_drill()
    build_dynamite()
