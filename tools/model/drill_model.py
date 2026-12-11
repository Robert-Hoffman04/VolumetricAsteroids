#!/usr/bin/env python3
"""Makes the digging drill's model (VADrill.mu) and 512x512 RGBA specular texture (VADrill.png).

Run: python3 tools/model/drill_model.py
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
SEG = 32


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
        rim = [self.add(p, (0.5 + 0.04 * math.cos(2 * math.pi * k / seg), v), (0, 0, 1 if up else -1))
               for k, (p, _) in enumerate(self.ring(z, r, v, seg, ox, oy))]
        for i in range(seg):
            self.tris.append((c, rim[i], rim[i + 1]) if up else (c, rim[i + 1], rim[i]))

    def box_rot(self, r_in, r_out, half_w, z0, z1, ang, v0, v1):
        ca, sa = math.cos(ang), math.sin(ang)
        def pt(r, t, z):
            return (r * ca - t * sa, r * sa + t * ca, z)
        def nrm(rx, tx, zx):
            return (rx * ca - tx * sa, rx * sa + tx * ca, zx)
        faces = [
            (nrm(1, 0, 0), [pt(r_out, -half_w, z0), pt(r_out, half_w, z0), pt(r_out, half_w, z1), pt(r_out, -half_w, z1)]),
            (nrm(-1, 0, 0), [pt(r_in, half_w, z0), pt(r_in, -half_w, z0), pt(r_in, -half_w, z1), pt(r_in, half_w, z1)]),
            (nrm(0, 1, 0), [pt(r_out, half_w, z0), pt(r_in, half_w, z0), pt(r_in, half_w, z1), pt(r_out, half_w, z1)]),
            (nrm(0, -1, 0), [pt(r_in, -half_w, z0), pt(r_out, -half_w, z0), pt(r_out, -half_w, z1), pt(r_in, -half_w, z1)]),
            ((0, 0, 1), [pt(r_in, -half_w, z1), pt(r_out, -half_w, z1), pt(r_out, half_w, z1), pt(r_in, half_w, z1)]),
            ((0, 0, -1), [pt(r_out, -half_w, z0), pt(r_in, -half_w, z0), pt(r_in, half_w, z0), pt(r_out, half_w, z0)]),
        ]
        uvs = [(0.15, v0), (0.85, v0), (0.85, v1), (0.15, v1)]
        for n, pts in faces:
            idx = [self.add(p, uv, n) for p, uv in zip(pts, uvs)]
            self.tris.append((idx[0], idx[1], idx[2]))
            self.tris.append((idx[0], idx[2], idx[3]))

    def spiral_bit(self, z_top, r_top, z_tip, turns=2.5, flutes=3, v0=0.64, v1=0.99):
        """Helical 3-flute tapered rock auger with protruding carbide cutter ridges."""
        rings = 28
        seg = 36
        rows = []
        for j in range(rings + 1):
            t = j / rings
            z = z_top + (z_tip - z_top) * t
            base_r = r_top * (1.0 - t) ** 0.85
            v = v0 + (v1 - v0) * t
            row = []
            for i in range(seg + 1):
                a = 2 * math.pi * i / seg
                # Helical flute ridge modulation (tapers smoothly to 0 at tip)
                phase = flutes * (a - turns * 2 * math.pi * t)
                ridge = (0.5 + 0.5 * math.sin(phase)) ** 2
                r = base_r * (0.84 + 0.22 * ridge) if j < rings else 0.0
                p = (r * math.cos(a), r * math.sin(a), z)
                nx, ny = math.cos(a), math.sin(a)
                nz = -0.35
                l = math.hypot(1.0, nz)
                row.append(self.add(p, (i / seg, v), (nx / l, ny / l, nz / l)))
            rows.append(row)
        for j in range(rings):
            for i in range(seg):
                self.tris.append((rows[j][i], rows[j + 1][i], rows[j + 1][i + 1]))
                self.tris.append((rows[j][i], rows[j + 1][i + 1], rows[j][i + 1]))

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


def visible():
    b = Builder()
    # Top mounting plate & stepped collar
    b.cap(TOP + 0.05, R * 0.72, True, 0.08)
    b.band(TOP + 0.05, R * 0.72, TOP + 0.01, R * 0.86, 0.08, 0.16)
    b.band(TOP + 0.01, R * 0.86, TOP - 0.03, R * 1.0, 0.16, 0.24)
    # Main drive housing with recessed waist band
    b.band(TOP - 0.03, R * 1.0, 0.18, R * 1.0, 0.25, 0.34)
    b.band(0.18, R * 1.0, 0.14, R * 0.94, 0.34, 0.37)
    b.band(0.14, R * 0.94, -0.10, R * 0.94, 0.37, 0.47)
    b.band(-0.10, R * 0.94, -0.14, R * 1.0, 0.47, 0.50)
    # Hazard collar & lower chuck plate
    b.band(-0.14, R * 1.0, BOTTOM, R * 1.0, 0.50, 0.62)
    b.cap(BOTTOM, R * 1.0, False, 0.18)
    # 8 structural cooling ribs + mounting bolts around the housing
    for k in range(8):
        ang = 2 * math.pi * k / 8
        b.box_rot(R * 0.91, R * 1.015, 0.035, -0.11, 0.15, ang, 0.12, 0.22)
        b.band(TOP + 0.065, 0.032, TOP + 0.01, 0.032, 0.10, 0.15, seg=6,
               ox=R * 0.78 * math.cos(ang), oy=R * 0.78 * math.sin(ang))
        b.cap(TOP + 0.065, 0.032, True, 0.10, seg=6,
              ox=R * 0.78 * math.cos(ang), oy=R * 0.78 * math.sin(ang))
    # Heavy chuck hub + 3-flute helical carbide auger bit
    b.band(BOTTOM, R * 0.78, BOTTOM - 0.08, R * 0.70, 0.12, 0.22)
    b.spiral_bit(BOTTOM - 0.06, R * 0.72, TIP, turns=2.5, flutes=3, v0=0.64, v1=0.99)
    return b


def hull():
    seg = 12
    verts = []
    for z, r in ((TOP + 0.05, R * 0.72), (TOP, R), (BOTTOM, R), (BOTTOM, R * 0.78), (-0.8, R * 0.42)):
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


def png_rgba(path, w, h, pixel):
    raw = b"".join(b"\0" + bytes(c for x in range(w) for c in pixel(x, y)) for y in range(h))
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
                + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def hash2(x, y):
    n = (x * 374761393 + y * 668265263) & 0xffffffff
    n = ((n ^ (n >> 13)) * 1274126177) & 0xffffffff
    return ((n ^ (n >> 16)) & 0x7fffffff) / 0x7fffffff


def texel(x, y):
    N = 512
    v = 1 - (y + 0.5) / N
    u = (x + 0.5) / N
    grain = (hash2(x // 2, y // 2) - 0.5) * 14 + (hash2(x, y // 4) - 0.5) * 8
    if v < 0.24:  # heavy steel plates, ribs, bolts
        seam = (x % 64 < 2) or (y % 64 < 2)
        rivet = ((x % 32 - 16) ** 2 + (y % 32 - 16) ** 2) < 7
        g = 62 if seam else (142 if rivet else 118) + grain
        return (int(max(0, min(255, g))), int(max(0, min(255, g + 1))), int(max(0, min(255, g + 5))), 185 if rivet else 155)
    if v < 0.50:  # Kerbodyne white/light-grey industrial housing with dark seams & vent slots
        seam = (x % 64 < 2) or (y % 64 < 2)
        vent = (0.37 < v < 0.47) and ((x % 32) in range(6, 26)) and ((y % 8) < 3)
        g = 48 if vent else (74 if seam else 192 + grain * 0.7)
        return (int(max(0, min(255, g))), int(max(0, min(255, g + 1))), int(max(0, min(255, g + 4))), 80 if vent else 160)
    if v < 0.63:  # weathered yellow/black hazard band
        border = (v < 0.515 or v > 0.615)
        if border:
            return (40, 40, 44, 140)
        stripe = ((x + y) // 24) % 2 == 0
        if stripe:
            return (int(max(0, min(255, 224 + grain))), int(max(0, min(255, 172 + grain * 0.8))), int(max(0, min(255, 32 + grain * 0.4))), 145)
        return (int(max(0, min(255, 38 + grain * 0.5))), int(max(0, min(255, 38 + grain * 0.5))), int(max(0, min(255, 42 + grain * 0.5))), 120)
    # Tungsten-carbide spiral auger bit: machined metallic steel + wear sheen
    flute = abs(math.sin((u * 12 + v * 10) * math.pi))
    s = 82 + 58 * flute + grain
    shine = int(190 + 55 * flute)
    return (int(max(0, min(255, s))), int(max(0, min(255, s - 2))), int(max(0, min(255, s - 6))), min(255, shine))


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
    head = obj("DrillHead", (0, 0, TIP))
    root.children = [body, col, head]
    mat = mu.MuMaterial()
    mat.name, mat.shaderName = "VADrill", "KSP/Specular"
    mat.colorProperties = {"_Color": (1.0, 1.0, 1.0, 1.0), "_SpecColor": (0.45, 0.45, 0.45, 1.0)}
    mat.floatProperties = {"_Shininess": 0.45}
    t = mu.MuMatTex(); t.index, t.scale, t.offset = 0, (1.0, 1.0), (0.0, 0.0)
    mat.textureProperties = {"_MainTex": t}
    tex = mu.MuTexture(); tex.name, tex.type = "VADrill.png", 0
    m.obj, m.materials, m.textures = root, [mat], [tex]
    m.write(os.path.join(OUT, "VADrill.mu"))
    png_rgba(os.path.join(OUT, "VADrill.png"), 512, 512, texel)
    check = mu.Mu().read(os.path.join(OUT, "VADrill.mu"))
    print("wrote VADrill.mu:", len(body.shared_mesh.verts), "vertices,", len(body.shared_mesh.submeshes[0]), "triangles; read back:",
          [c.transform.name for c in check.obj.children])


if __name__ == "__main__":
    main()
