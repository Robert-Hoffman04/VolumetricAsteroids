#!/usr/bin/env python3
"""Makes the digging drill's model (VADrill.mu) and texture (VADrill.png).

The geometry is built here from numbers; the .mu file is written with mu.py from taniwha's io_object_mu
(GPL v2, https://github.com/taniwha/io_object_mu), which is not part of this repository. Fetch it first:

    git clone https://github.com/taniwha/io_object_mu tools/vendor/io_object_mu

then run: python3 tools/model/drill_model.py
Coordinates are written as mu.py expects them (Blender's: z up); it turns them into Unity's (y up).
"""
import math, os, struct, sys, zlib

REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path.insert(0, os.path.join(REPO, "tools", "vendor", "io_object_mu"))
import mu  # noqa: E402

OUT = os.path.join(REPO, "GameData", "VolumetricAsteroids", "Parts", "Drill")
R = 0.625          # body radius: a 1.25 m part
TOP, BOTTOM = 0.4, -0.4
TIP = -1.1         # point of the bit
SEG = 24


def ring(z, r, v, seg=SEG):
    """Vertices round the axis at height z; the last repeats the first for the texture seam."""
    out = []
    for i in range(seg + 1):
        a = 2 * math.pi * i / seg
        out.append(((r * math.cos(a), r * math.sin(a), z), (i / seg, v)))
    return out


class Builder:
    def __init__(self):
        self.verts, self.uvs, self.normals, self.tris = [], [], [], []

    def add(self, p, uv, n):
        self.verts.append(p); self.uvs.append(uv); self.normals.append(n)
        return len(self.verts) - 1

    def band(self, z0, r0, z1, r1, v0, v1):
        """Side between two rings, z0 above z1, normals smooth round the axis."""
        dz, dr = z0 - z1, r1 - r0
        l = math.hypot(dz, dr)
        nr, nz = dz / l, dr / l  # outward slope of the side
        a = [self.add(p, uv, (nr * p[0] / max(r0, 1e-6) if r0 else 0, 0, 0)) for p, uv in ring(z0, r0, v0)]
        b = [self.add(p, uv, (0, 0, 0)) for p, uv in ring(z1, r1, v1)]
        for i in range(SEG + 1):
            c = 2 * math.pi * i / SEG
            n = (nr * math.cos(c), nr * math.sin(c), nz)
            self.normals[a[i]] = n; self.normals[b[i]] = n
        for i in range(SEG):
            # counter-clockwise from outside (Blender's way); mu.py turns them for Unity
            self.tris.append((a[i], b[i], b[i + 1]))
            self.tris.append((a[i], b[i + 1], a[i + 1]))

    def cap(self, z, r, up, v):
        c = self.add((0, 0, z), (0.5, v), (0, 0, 1 if up else -1))
        rim = [self.add(p, (0.5 + 0.02 * math.cos(2 * math.pi * k / SEG), v), (0, 0, 1 if up else -1))
               for k, (p, _) in enumerate(ring(z, r, v))]
        for i in range(SEG):
            self.tris.append((c, rim[i], rim[i + 1]) if up else (c, rim[i + 1], rim[i]))

    def mesh(self):
        m = mu.MuMesh()
        m.verts, m.uvs, m.normals, m.submeshes = self.verts, self.uvs, self.normals, [self.tris]
        return m


def obj(name, pos=(0, 0, 0)):
    o = mu.MuObject(name)
    o.transform = mu.MuTransform()
    o.transform.name = name
    o.transform.localPosition = pos
    o.transform.localRotation = (1, 0, 0, 0)  # w, x, y, z
    o.transform.localScale = (1, 1, 1)
    o.tag_and_layer = mu.MuTagLayer()
    o.tag_and_layer.tag, o.tag_and_layer.layer = "Untagged", 0
    return o


def visible():
    b = Builder()
    # texture rows: 0.0-0.25 top plate, 0.25-0.5 housing, 0.5-0.625 hazard band, 0.625-1 bit
    b.cap(TOP + 0.05, R * 0.6, True, 0.1)
    b.band(TOP + 0.05, R * 0.6, TOP, R * 0.8, 0.2, 0.25)
    b.band(TOP, R * 0.8, TOP - 0.02, R, 0.25, 0.27)
    b.band(TOP - 0.02, R, -0.15, R, 0.27, 0.5)
    b.band(-0.15, R, BOTTOM, R, 0.5, 0.625)
    b.cap(BOTTOM, R, False, 0.3)
    # the bit: a stepped cone, cutter rings at each step
    steps = [(BOTTOM, R * 0.85), (-0.6, R * 0.62), (-0.8, R * 0.4), (-0.97, R * 0.18), (TIP, 0.0)]
    for k in range(len(steps) - 1):
        (z0, r0), (z1, r1) = steps[k], steps[k + 1]
        v0, v1 = 0.625 + 0.375 * k / 4, 0.625 + 0.375 * (k + 1) / 4
        b.band(z0, r0, z1 + 0.04 if r1 else z1, r1 + 0.04 if r1 else r1, v0, v1)
        if r1:
            b.band(z1 + 0.04, r1 + 0.04, z1, r1, v1, v1)
    return b


def hull():
    """Convex collider: the housing and the bit, a little simpler."""
    seg = 12
    verts = []
    for z, r in ((TOP + 0.05, R * 0.6), (TOP, R), (BOTTOM, R), (BOTTOM, R * 0.85), (-0.8, R * 0.4)):
        verts += [(r * math.cos(2 * math.pi * i / seg), r * math.sin(2 * math.pi * i / seg), z) for i in range(seg)]
    verts.append((0, 0, TIP))
    top = len(verts)
    verts.append((0, 0, TOP + 0.05))
    tris = []
    rings = 5
    for k in range(rings - 1):
        for i in range(seg):
            a, b2 = k * seg + i, k * seg + (i + 1) % seg
            c, d = a + seg, b2 + seg
            tris += [(a, c, d), (a, d, b2)]
    last = (rings - 1) * seg
    for i in range(seg):
        tris.append((last + i, top - 1, last + (i + 1) % seg))
        tris.append((top, i, (i + 1) % seg))
    m = mu.MuMesh()
    m.verts, m.submeshes = verts, [tris]
    return m


def png(path, w, h, pixel):
    raw = b"".join(b"\0" + bytes(c for x in range(w) for c in pixel(x, y)) for y in range(h))
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
                + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def texel(x, y):
    """y = 0 is the top row of the image, which is v = 1 in Unity."""
    v = 1 - (y + 0.5) / 128
    u = (x + 0.5) / 128
    if v < 0.25:      # plates: light grey with bolt marks
        g = 150 + (20 if (x // 16 + y // 16) % 2 else 0)
        return (g, g, g + 6)
    if v < 0.5:       # housing: light grey, panel lines
        g = 60 if x % 32 == 0 or (y % 32 == 0) else 175
        return (g, g, g + 8)
    if v < 0.625:     # hazard band
        return (230, 180, 30) if (x + y) // 8 % 2 else (35, 35, 35)
    s = 90 + int(40 * abs(math.sin(u * math.pi * 24)))  # the bit: dark steel with grooves
    return (s, s - 5, s - 12)


def main():
    os.makedirs(OUT, exist_ok=True)
    m = mu.Mu("VADrill")
    root = obj("VADrill")
    body = obj("body")
    body.shared_mesh = visible().mesh()
    body.renderer = mu.MuRenderer()
    body.renderer.materials = [0]
    col = obj("collider")
    col.collider = mu.MuColliderMesh(True)
    col.collider.isTrigger, col.collider.convex, col.collider.mesh = 0, 1, hull()
    head = obj("DrillHead", (0, 0, TIP))  # the module digs from here along the part's down axis
    root.children = [body, col, head]
    mat = mu.MuMaterial()
    mat.name, mat.shaderName = "VADrill", "KSP/Diffuse"
    mat.colorProperties = {"_Color": (1.0, 1.0, 1.0, 1.0)}
    t = mu.MuMatTex(); t.index, t.scale, t.offset = 0, (1.0, 1.0), (0.0, 0.0)
    mat.textureProperties = {"_MainTex": t}
    tex = mu.MuTexture(); tex.name, tex.type = "VADrill.png", 0
    m.obj, m.materials, m.textures = root, [mat], [tex]
    m.write(os.path.join(OUT, "VADrill.mu"))
    png(os.path.join(OUT, "VADrill.png"), 128, 128, texel)
    check = mu.Mu().read(os.path.join(OUT, "VADrill.mu"))
    print("wrote VADrill.mu:", len(body.shared_mesh.verts), "vertices,", len(body.shared_mesh.submeshes[0]), "triangles; read back:",
          [c.transform.name for c in check.obj.children])


if __name__ == "__main__":
    main()
