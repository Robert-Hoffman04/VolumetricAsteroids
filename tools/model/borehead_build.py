#!/usr/bin/env python3
"""The 5 m cutting head (RC-500), built new from the design of tools/model/Bore_Head.obj.

Every part of that design is built again here from its measured sizes and places: the plates and the slots between them,
the stepped teeth along the narrow wedges, the half-disc cutters and their saddles, the cutters round the edge, the fins and
blocks in the slots, the bucket pockets and lips, the hub with its four pockets, its bar and the centre bit.
The one difference: the round outline (the rim band and the plates' chamfered edge) has 48 sides, a corner every
7.5 degrees from 0, like ReStock's 5 m parts (every stock 24-sided corner is one of them), where the source has 20.

Measurements are in the source's units (rim 3.0005 across the corners), cutting face towards +z, back at z = 0; the
output is scaled so the rim is 5 m across.

    python3 tools/model/borehead_build.py --obj out.obj     # a preview copy (with out.mtl)
    python3 tools/model/borehead_build.py --mu              # the part's VABoreHead.mu and VABoreHead.png

The .mu is written with mu.py from taniwha's io_object_mu (GPL v2), not part of this repository:
    git clone https://github.com/taniwha/io_object_mu tools/vendor/io_object_mu
"""
import math, os, random, struct, sys, zlib
from collections import defaultdict

SIDES = 48
STEP = 2 * math.pi / SIDES
RIM = 3.0005                 # the rim band, z 0 to RIM_Z
RIM_Z = 0.35
TOP_R, TOP_Z = 2.788, 0.831  # the plates' top; the chamfer runs from (RIM, RIM_Z) up to (TOP_R, TOP_Z)
SCALE = 2.5 / RIM
TEX = 2048                   # texture size
BACK_CH = 0.1 / SCALE        # the head's back edge: a 10 cm chamfer
BASE_H = 0.2 / SCALE         # the base behind it, which stays still while the head turns: 10 cm straight, then a 10 cm chamfer
                             # meeting the head's, so the two make a V-groove where the head turns

PAINT, STEEL, DARK, BAND = "paint", "steel", "dark", "band"
D = math.radians


# ---------- vectors ----------

def add(a, b): return tuple(x + y for x, y in zip(a, b))
def sub(a, b): return tuple(x - y for x, y in zip(a, b))
def mul(a, k): return tuple(x * k for x in a)
def dot(a, b): return sum(x * y for x, y in zip(a, b))
def cross(a, b): return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])
def norm(a):
    l = math.sqrt(dot(a, a)) or 1
    return mul(a, 1 / l)
def mean(pts): return mul(tuple(map(sum, zip(*pts))), 1 / len(pts))
def polar(r, deg, z=0.0): return (r * math.cos(D(deg)), r * math.sin(D(deg)), z)
def up(p, z): return (p[0], p[1], z)


class Frame:
    """local (x, y, z) -> world"""
    def __init__(self, o, x, y, z):
        self.o, self.x, self.y, self.z = o, x, y, z

    def __call__(self, p):
        return add(self.o, add(mul(self.x, p[0]), add(mul(self.y, p[1]), mul(self.z, p[2]))))

    def dir(self, d):
        return add(mul(self.x, d[0]), add(mul(self.y, d[1]), mul(self.z, d[2])))


WORLD = Frame((0, 0, 0), (1, 0, 0), (0, 1, 0), (0, 0, 1))


def radial(deg, mirror=False):
    """x outwards along deg, y round the axis (the other way if mirror), z up."""
    c, s = math.cos(D(deg)), math.sin(D(deg))
    m = -1 if mirror else 1
    return Frame((0, 0, 0), (c, s, 0), (-s * m, c * m, 0), (0, 0, 1))


class Part:
    def __init__(self, name, frame=WORLD):
        self.name, self.frame = name, frame
        self.v, self.t = [], defaultdict(list)

    def tri(self, mat, a, b, c, out):
        n = cross(sub(b, a), sub(c, a))
        if dot(n, n) < 1e-16:
            return
        if dot(n, out) < 0:
            b, c = c, b
        i = len(self.v)
        self.v += [a, b, c]
        self.t[mat].append((i, i + 1, i + 2))

    def poly(self, mat, pts, out):
        """A convex polygon, as a fan."""
        for i in range(1, len(pts) - 1):
            self.tri(mat, pts[0], pts[i], pts[i + 1], out)

    def solid(self, mat, faces):
        """Faces of a convex solid, each turned to face away from its centre."""
        c = mean([p for f in faces for p in f])
        for f in faces:
            self.poly(mat, f, sub(mean(f), c))

    def hexa(self, mat, f, pts):
        """A six-sided solid from its eight corners in f's coordinates: pts[0:4] the bottom, pts[4:8] the top, in the same order."""
        p = [f(q) for q in pts]
        self.solid(mat, [p[0:4], p[4:8]] + [[p[i], p[(i + 1) % 4], p[(i + 1) % 4 + 4], p[i + 4]] for i in range(4)])

    def prism(self, mat, f, profile, y0, y1):
        """A convex profile in f's (x, z) plane, from y0 to y1 along f's y."""
        a = [f((x, y0, z)) for x, z in profile]
        b = [f((x, y1, z)) for x, z in profile]
        n = len(profile)
        self.solid(mat, [a, b] + [[a[i], a[(i + 1) % n], b[(i + 1) % n], b[i]] for i in range(n)])

    def revolve(self, mat, profile, sides, f=WORLD):
        """A (radius, height) profile turned about f's z, a corner on f's x; outside on the right of the walk."""
        for k in range(len(profile) - 1):
            (r0, h0), (r1, h1) = profile[k], profile[k + 1]
            nr, nh = h1 - h0, -(r1 - r0)
            for j in range(sides):
                a0, a1 = j * 2 * math.pi / sides, (j + 1) * 2 * math.pi / sides
                pt = lambda r, h, a: f((r * math.cos(a), r * math.sin(a), h))
                am = (a0 + a1) / 2
                self.poly(mat, [pt(r0, h0, a0), pt(r0, h0, a1), pt(r1, h1, a1), pt(r1, h1, a0)], f.dir((nr * math.cos(am), nr * math.sin(am), nh)))


# ---------- the 48-sided outline ----------

def corner(k, r, z=0.0):
    return (r * math.cos(k * STEP), r * math.sin(k * STEP), z)


def ring(r, z=0.0):
    return [corner(k, r, z) for k in range(SIDES)]


def chamfer_r(z):
    return RIM + (TOP_R - RIM) * (z - RIM_Z) / (TOP_Z - RIM_Z)


def chamfer_z(r):
    return RIM_Z + (TOP_Z - RIM_Z) * (r - RIM) / (TOP_R - RIM)


def ring_hit(p, d, r):
    """How far along d from p (inside) the 48-gon of circumradius r is."""
    best = None
    for k in range(SIDES):
        a, b = corner(k, r), corner(k + 1, r)
        e = sub(b, a)
        den = d[0] * e[1] - d[1] * e[0]
        if abs(den) < 1e-12:
            continue
        w = sub(a, p)
        s = (w[0] * e[1] - w[1] * e[0]) / den
        t = (w[0] * d[1] - w[1] * d[0]) / den
        if s > 1e-9 and -1e-9 <= t <= 1 + 1e-9 and (best is None or s < best):
            best = s
    return best


def surface_along(p, d, z_low):
    """The body's outer surface along the line from p (on the plates' top) out along d, down the chamfer to z_low:
    [(distance, z)], with a point wherever it crosses one of the chamfer's corner edges."""
    s_top, s_low = ring_hit(p, d, TOP_R), ring_hit(p, d, chamfer_r(z_low))
    pts = [(0.0, TOP_Z), (s_top, TOP_Z)]
    for k in range(SIDES):
        e = corner(k, 1.0)                      # the corner edge, seen from above: a radial line
        den = d[0] * e[1] - d[1] * e[0]
        if abs(den) < 1e-12:
            continue
        s = (-p[0] * e[1] + p[1] * e[0]) / den
        q = add(p, mul(d, s))
        if s_top + 1e-9 < s < s_low - 1e-9 and dot(q, e) > 0:
            pts.append((s, chamfer_z(math.hypot(q[0], q[1]))))
    pts.append((s_low, z_low))
    return sorted(pts)


# ---------- convex clipping ----------
# A half-plane is (a, b, c): a*x + b*y + c >= 0 is kept.

def clip(poly, h):
    a, b, c = h
    f = lambda p: a * p[0] + b * p[1] + c
    out = []
    for i, p in enumerate(poly):
        q = poly[(i + 1) % len(poly)]
        fp, fq = f(p), f(q)
        if fp >= 0:
            out.append(p)
        if (fp >= 0) != (fq >= 0):
            out.append(add(p, mul(sub(q, p), fp / (fp - fq))))
    return out if len(out) >= 3 else []


def flip(h):
    return (-h[0], -h[1], -h[2])


def inside(poly, cut):
    for h in cut:
        poly = clip(poly, h)
        if not poly:
            return []
    return poly


def outside(polys, cut):
    """The parts of the polygons outside the convex region cut (a list of half-planes)."""
    res = []
    for poly in polys:
        rest = poly
        for h in cut:
            o = clip(rest, flip(h))
            if o:
                res.append(o)
            rest = clip(rest, h)
            if not rest:
                break
    return res


def line_h(p, q):
    """Keep the left of p -> q."""
    return (-(q[1] - p[1]), q[0] - p[0], (q[1] - p[1]) * p[0] - (q[0] - p[0]) * p[1])


# ---------- the design ----------
# Four narrow wedges (36 degrees) centred on 0, 90, 180 and 270; four big plates (37 degrees) on the diagonals; an 8.5 degree
# slot between each. Each wedge is mirrored about its centre line; the rest repeats every 90 degrees.
WEDGES = (0, 90, 180, 270)


def slot_cut(c, side):
    """The slot beside the wedge centred on c: side +1 runs from c+18 to c+26.5, -1 from c-26.5 to c-18."""
    w, b = c + 18 * side, c + 26.5 * side           # the wedge's wall and the big plate's wall
    pw, pb = polar(0.833, w), polar(0.824, b)        # the slot's inner end: a straight line between these
    lo, hi = (w, b) if side > 0 else (b, w)
    plo, phi = (pw, pb) if side > 0 else (pb, pw)
    cut = [line_h((0, 0), polar(1, lo)), flip(line_h((0, 0), polar(1, hi))), flip(line_h(plo, phi))]
    return cut, w, b, pw, pb


POCKET_X, POCKET_W, POCKET_Z = 2.4255, 0.3665, 0.402   # bucket pockets at the big plates' outer ends


def pocket_cut(c):
    f = radial(c + 45)
    p = lambda x, y: f((x, y, 0))
    return [line_h(p(0, -POCKET_W), p(1, -POCKET_W)), flip(line_h(p(0, POCKET_W), p(1, POCKET_W))), flip(line_h(p(POCKET_X, -1), p(POCKET_X, 1)))]


# the hub's four pockets, floor at 0.528 (polar corners as measured)
HUB_Z = 0.528
HUB_POCKETS = [
    [(0.224, 50.6), (0.422, 24.2), (0.594, 51.0), (0.648, 58.5), (0.687, 65.4), (0.708, 72.0), (0.703, 78.3)],
    [(0.224, 129.4), (0.703, 101.7), (0.708, 108.0), (0.687, 114.6), (0.648, 121.5), (0.594, 129.0), (0.422, 155.8)],
    [(0.199, 224.5), (0.410, 199.9), (0.428, 209.3), (0.437, 219.2), (0.435, 228.9), (0.422, 238.8), (0.396, 249.0)],
    [(0.199, 315.5), (0.399, 290.9), (0.422, 301.2), (0.435, 311.1), (0.437, 320.8), (0.428, 330.7), (0.410, 340.1)],
]


def ccw(pts):
    a = sum(p[0] * q[1] - q[0] * p[1] for p, q in zip(pts, pts[1:] + pts[:1]))
    return pts if a > 0 else pts[::-1]


def hub_pockets():
    return [ccw([polar(r, a) for r, a in p]) for p in HUB_POCKETS]


def poly_cut(pts):
    return [line_h(pts[i], pts[(i + 1) % len(pts)]) for i in range(len(pts))]


def wall(part, p0, d, z_low, facing, mat=PAINT):
    """A vertical wall from the plates' top at p0 out along d, down to z_low, out to where it meets the chamfer."""
    prof = surface_along(p0, d, z_low)
    at = lambda s, z: (p0[0] + d[0] * s, p0[1] + d[1] * s, z)
    part.poly(mat, [at(0, z_low)] + [at(s, z) for s, z in reversed(prof)], facing)


def body():
    head = Part("head")
    slots = [slot_cut(c, s) for c in WEDGES for s in (1, -1)]
    pockets = [pocket_cut(c) for c in WEDGES]
    hubs = hub_pockets()

    # the chamfered back edge and the rim band (the back itself is against the base)
    for k in range(SIDES):
        a, b = corner(k, RIM - BACK_CH), corner(k + 1, RIM - BACK_CH)
        c, d = corner(k + 1, RIM, BACK_CH), corner(k, RIM, BACK_CH)
        head.poly(BAND, [a, b, c, d], up(corner(k + 0.5, 1), -1))
        head.poly(BAND, [d, c, up(c, RIM_Z), up(d, RIM_Z)], corner(k + 0.5, 1))

    # the plates' top, less the slots, pockets and hub pockets
    pieces = [ring(TOP_R, TOP_Z)]
    for cut in [s[0] for s in slots] + pockets + [poly_cut(h) for h in hubs]:
        pieces = outside(pieces, cut)
    for p in pieces:
        head.poly(PAINT, p, (0, 0, 1))

    # the chamfer: below the pockets' floor only the slots go through it; above, the pockets too
    lean = (RIM - TOP_R) / (TOP_Z - RIM_Z)
    for z0, z1, cuts in ((RIM_Z, POCKET_Z, [s[0] for s in slots]), (POCKET_Z, TOP_Z, [s[0] for s in slots] + pockets)):
        for k in range(SIDES):
            ps = [[corner(k, chamfer_r(z0), z0), corner(k + 1, chamfer_r(z0), z0), corner(k + 1, chamfer_r(z1), z1), corner(k, chamfer_r(z1), z1)]]
            for cut in cuts:
                ps = outside(ps, cut)
            for p in ps:
                head.poly(PAINT, p, up(corner(k + 0.5, 1), lean))

    # slots: the floor on the rim band's top, the inner end, the walls
    for cut, w, b, pw, pb in slots:
        head.poly(PAINT, inside(ring(RIM, RIM_Z), cut), (0, 0, 1))
        mid = polar(1.5, (w + b) / 2)
        head.poly(PAINT, [up(pw, RIM_Z), up(pb, RIM_Z), up(pb, TOP_Z), up(pw, TOP_Z)], sub(mid, pw))
        for p0, ang, other in ((pw, w, b), (pb, b, w)):
            wall(head, p0, polar(1, ang), RIM_Z, sub(polar(1, other), polar(1, ang)))

    # bucket pockets
    for c in WEDGES:
        f = radial(c + 45)
        head.poly(PAINT, inside(ring(chamfer_r(POCKET_Z), POCKET_Z), pocket_cut(c)), (0, 0, 1))
        a, b = f((POCKET_X, -POCKET_W, 0)), f((POCKET_X, POCKET_W, 0))
        head.poly(PAINT, [up(a, POCKET_Z), up(b, POCKET_Z), up(b, TOP_Z), up(a, TOP_Z)], f.x)
        for y in (-POCKET_W, POCKET_W):
            wall(head, f((POCKET_X, y, 0)), f.x, POCKET_Z, f.dir((0, -y, 0)))

    # hub pockets
    for h in hubs:
        head.poly(PAINT, [up(p, HUB_Z) for p in h], (0, 0, 1))
        c = mean(h)
        for i in range(len(h)):
            p, q = h[i], h[(i + 1) % len(h)]
            head.poly(PAINT, [up(p, HUB_Z), up(q, HUB_Z), up(q, TOP_Z), up(p, TOP_Z)], sub(c, p))
    return head


# ---------- the teeth along the wedges ----------
# polar corners (radius, degrees in from the wall), measured on the wall at 72 degrees
TEETH = [[(0.832, 0.0), (1.209, 0.0), (1.213, 6.5), (0.842, 8.7)],
         [(1.359, 0.0), (1.735, 0.0), (1.735, 4.9), (1.362, 5.9)],
         [(1.875, 0.0), (2.255, 0.0), (2.257, 4.1), (1.877, 4.6)]]
TOOTH_Z = 0.979
TOOTH4_WALL, TOOTH4_IN, TOOTH4_OUT = 2.398, (2.396, 3.9), (2.768, 3.7)   # the outermost tooth: it runs out over the edge
TOOTH4_DROP = 0.772                                                      # where its slope meets the rim's outline


def teeth(head):
    for c in WEDGES:
        for side in (1, -1):
            wall_deg = c + 18 * side
            into = -side                         # towards the wedge's centre
            at = lambda r, a, z: polar(r, wall_deg + into * a, z)
            for t in TEETH:
                bot = [at(r, a, TOP_Z) for r, a in t]
                top = [at(r, a, TOOTH_Z) for r, a in t]
                cen = mean(bot + top)
                for q in [top] + [[bot[i], bot[(i + 1) % 4], top[(i + 1) % 4], top[i]] for i in range(4)]:
                    head.poly(DARK, q, sub(mean(q), cen))
            tooth4(head, wall_deg, into)


def tooth4(head, wall_deg, into):
    """The outermost tooth: flat on top out to the plates' edge, a slope down to the rim's outline, and that outline below."""
    pw = polar(TOOTH4_WALL, wall_deg)
    pi = polar(TOOTH4_IN[0], wall_deg + into * TOOTH4_IN[1])
    dw = polar(1, wall_deg)
    di = norm(sub(polar(TOOTH4_OUT[0], wall_deg + into * TOOTH4_OUT[1]), pi))
    at = lambda p, d, s, z: (p[0] + d[0] * s, p[1] + d[1] * s, z)
    sw_t, sw_r = ring_hit(pw, dw, TOP_R), ring_hit(pw, dw, RIM)
    si_t, si_r = ring_hit(pi, di, TOP_R), ring_hit(pi, di, RIM)
    # the 48-gon's corners between the two side lines, in order from the wall side
    ang = lambda p: math.degrees(math.atan2(p[1], p[0])) % 360
    aw, ai = ang(at(pw, dw, sw_r, 0)), ang(at(pi, di, si_r, 0))
    diff = lambda a, b: (a - b + 180) % 360 - 180
    ks = sorted((k for k in range(SIDES) if 0 < diff(k * 7.5, aw) * into < abs(diff(ai, aw))), key=lambda k: abs(diff(k * 7.5, aw)))
    top_ring = [at(pw, dw, sw_t, TOOTH_Z)] + [corner(k, TOP_R, TOOTH_Z) for k in ks] + [at(pi, di, si_t, TOOTH_Z)]
    rim_ring = lambda z: [at(pw, dw, sw_r, z)] + [corner(k, RIM, z) for k in ks] + [at(pi, di, si_r, z)]
    cen = up(mean([pw, pi, polar(2.9, wall_deg + into * 2)]), 0.75)
    face = lambda q: head.poly(DARK, q, sub(mean(q), cen))
    face([up(pw, TOOTH_Z), up(pi, TOOTH_Z), top_ring[-1], top_ring[0]])                 # top
    face([up(pw, TOP_Z), up(pi, TOP_Z), up(pi, TOOTH_Z), up(pw, TOOTH_Z)])             # inner end
    lo, hi = rim_ring(TOOTH4_DROP), rim_ring(RIM_Z)
    for i in range(len(top_ring) - 1):
        face([top_ring[i], top_ring[i + 1], lo[i + 1], lo[i]])                          # slope
        face([lo[i], lo[i + 1], hi[i + 1], hi[i]])                                      # outside, on the rim's outline
    for p, d, s_t, s_r, other in ((pw, dw, sw_t, sw_r, pi), (pi, di, si_t, si_r, pw)):  # the two sides, down to the chamfer
        prof = surface_along(p, d, RIM_Z)                    # (s, z) from the inner end out and down to the rim band's top
        outline = [at(p, d, s, z) for s, z in prof] + [at(p, d, s_r, TOOTH4_DROP), at(p, d, s_t, TOOTH_Z), at(p, d, 0, TOOTH_Z)]
        facing = sub(p, other)
        facing = (facing[0], facing[1], 0)
        apex = at(p, d, s_t, TOOTH_Z)                        # the top's outer corner sees every point of this outline
        for j in range(len(outline) - 1):
            head.tri(DARK, apex, outline[j], outline[j + 1], facing)


# ---------- cutters, saddles and the small parts ----------

DISC_R, DISC_T = 0.21, 0.185


DISC_SIDES = 16                     # the source's discs have 12


def disc(name, f):
    """A disc cutter: a whole disc (it can roll in its saddle), its axle along f's x, a corner straight up."""
    p = Part(name, f)
    a = [(-DISC_T / 2, DISC_R * math.cos(2 * math.pi * k / DISC_SIDES), DISC_R * math.sin(2 * math.pi * k / DISC_SIDES)) for k in range(DISC_SIDES)]
    b = [(DISC_T / 2, y, z) for _, y, z in a]
    n = len(a)
    p.solid(STEEL, [a, b] + [[a[i], a[(i + 1) % n], b[(i + 1) % n], b[i]] for i in range(n)])
    return p


def saddle(part, f, mat, ext, slope, bottom, top_block=0.066, half=0.15, block=0.098, floor=-0.052, end_top=0.0, wide=0.212):
    """The saddle round a disc (f: origin at the disc's centre, x along its axle, z up): a rail either side holding the
    axle with a block over it, the floor under the disc between them, and the two ends out past the disc's rim."""
    for x0, x1 in ((-half, -block), (block, half)):
        part.hexa(mat, f, [(x0, -wide, bottom), (x1, -wide, bottom), (x1, wide, bottom), (x0, wide, bottom),
                           (x0, -wide, end_top), (x1, -wide, end_top), (x1, wide, end_top), (x0, wide, end_top)])
        part.hexa(mat, f, [(x0, -0.072, end_top), (x1, -0.072, end_top), (x1, 0.072, end_top), (x0, 0.072, end_top),
                           (x0, -0.072, top_block), (x1, -0.072, top_block), (x1, 0.072, top_block), (x0, 0.072, top_block)])
    part.hexa(mat, f, [(-block, -wide, bottom), (block, -wide, bottom), (block, wide, bottom), (-block, wide, bottom),
                       (-block, -wide, floor), (block, -wide, floor), (block, wide, floor), (-block, wide, floor)])
    for s in (-1, 1):
        prof = [(wide, bottom), (ext, bottom), (slope, end_top), (wide, end_top)] if slope < ext - 1e-6 else \
               [(wide, bottom), (ext, bottom), (ext, end_top), (wide, end_top)]
        part.prism(mat, Frame(f.o, f.dir((0, s, 0)), f.x, f.z), prof, -half, half)


def face_cutters(head, discs):
    for c in WEDGES:
        f = radial(c + 45)       # big plate: inner cutter, outer cutter over the bucket pocket, the bucket lip
        for x, ext, slope, bottom in ((1.6515, 0.406, 0.258, -0.089), (2.5395, 0.363, 0.259, -0.067)):
            g = Frame(f((x, 0, 0.868)), f.x, f.y, f.z)
            discs.append(g)
            saddle(head, g, DARK, ext, slope, bottom)
        head.prism(DARK, f, [(2.607, 0.838), (2.756, 0.860), (2.900, 0.809), (2.997, 0.690), (3.022, 0.542), (2.967, 0.402), (2.851, 0.298)], -0.118, 0.114)
        f = radial(c)            # narrow wedge: one cutter
        g = Frame(f((2.3735, 0, 0.877)), f.x, f.y, f.z)
        discs.append(g)
        saddle(head, g, DARK, 0.406, 0.256, -0.091, top_block=0.065)


GAUGE = [  # centre (radius, degrees from the big plate's centre, z); axes (axle, rolling, up) as (outwards, round, up) there
    ((2.8767, 12.939, 0.6634), (0.4205, 0.0244, -0.907), (-0.0844, 0.9964, -0.0123), (0.9034, 0.0817, 0.421)),
    ((2.9400, -13.016, 0.5261), (-0.4216, 0.0256, 0.9064), (-0.0823, -0.9966, -0.0102), (0.903, -0.0789, 0.4223)),
]


GAUGE_LIFT = 0.03   # out from the surface: on the 48-sided chamfer the saddles' ends would otherwise touch it in places


def gauge_cutters(head, discs):
    for c in WEDGES:
        for (r, da, z), ax, rl, uz in GAUGE:
            f = radial(c + 45 + da)
            g = Frame(add(f((r, 0, z)), mul(f.dir(uz), GAUGE_LIFT)), f.dir(ax), f.dir(rl), f.dir(uz))
            discs.append(g)
            saddle(head, g, STEEL, 0.239, 0.239, -0.092, floor=-0.053, end_top=-0.005)


def small_parts(head):
    for c in WEDGES:
        for side in (1, -1):
            m = side < 0
            # a fin across each slot near the wedge and one near the rim (tops below the plates), and the small block
            head.hexa(DARK, radial(c + 19.8 * side, m), [(1.619, -0.276, 0.298), (1.676, -0.271, 0.298), (1.649, 0.274, 0.298), (1.593, 0.269, 0.298),
                                                         (1.619, -0.276, 0.727), (1.676, -0.271, 0.727), (1.649, 0.274, 0.727), (1.593, 0.269, 0.727)])
            head.hexa(DARK, radial(c + 22.6 * side), [(2.646, -0.274, 0.298), (2.703, -0.272, 0.298), (2.703, 0.273, 0.298), (2.646, 0.272, 0.298),
                                                      (2.646, -0.274, 0.727), (2.703, -0.272, 0.727), (2.703, 0.273, 0.727), (2.646, 0.272, 0.727)])
            head.hexa(DARK, radial(c + 19.4 * side, m), [(1.880, -0.101, 0.520), (1.936, -0.099, 0.520), (1.927, 0.069, 0.520), (1.869, 0.068, 0.520),
                                                         (1.880, -0.101, 0.727), (1.936, -0.099, 0.727), (1.922, 0.139, 0.727), (1.867, 0.137, 0.727)])
    for c in (0, 180, 270):      # the lines along three of the wedges
        f = radial(c)
        head.prism(PAINT, Frame(f.o, f.y, f.x, f.z), [(-0.055, 0.809), (-0.024, 0.868), (0.024, 0.868), (0.055, 0.809)], 0.764, 2.132)
    # the hub's bar (along 90 / 270) and the centre bit
    head.prism(STEEL, radial(90), [(-0.316, 0.823), (0.786, 0.823), (0.786, 0.979), (0.137, 1.082), (-0.137, 1.082), (-0.316, 0.979)], -0.072, 0.072)
    head.revolve(STEEL, [(0.0, 0.794), (0.142, 0.794), (0.142, 1.134), (0.107, 1.186), (0.058, 1.215), (0.0, 1.230)], 12)


# ---------- texture layout ----------
# Four 1024 px squares: plate grey (top left), steel (top right), black (bottom left), the rim's band (bottom right).
# Paint, steel and dark are projected flat along the face's main axis, 6.6 m across a square; the band is unrolled round
# the rim. Each square keeps 2 % clear at its edges.
ORIGIN = {PAINT: (0.0, 0.5), STEEL: (0.5, 0.5), DARK: (0.0, 0.0), BAND: (0.5, 0.0)}
SPAN = 6.6
PAD = 0.02
BAND_H = (BASE_H + RIM_Z) * SCALE   # the base and the rim band, from the back


def to_square(kind, a, b):
    """(a, b) in 0..1 across the square -> uv."""
    ox, oy = ORIGIN[kind]
    return (ox + 0.5 * (PAD + (1 - 2 * PAD) * a), oy + 0.5 * (PAD + (1 - 2 * PAD) * b))


def smooth_normals(verts, tris, limit=30):
    """Normals worked out again from the faces: smooth across edges under `limit` degrees, hard edges elsewhere.
    Returns one normal per corner of each triangle."""
    fns = [face_normal(verts, t) for t in tris]
    areas = [area(verts, t) for t in tris]
    at = defaultdict(list)
    for f, t in enumerate(tris):
        for i in t:
            at[tuple(round(c, 5) for c in verts[i])].append(f)
    cos = math.cos(math.radians(limit))
    out = []
    for f, t in enumerate(tris):
        corner = []
        for i in t:
            n = [0.0, 0.0, 0.0]
            for g in at[tuple(round(c, 5) for c in verts[i])]:
                if sum(a * b for a, b in zip(fns[f], fns[g])) >= cos:
                    for k in range(3): n[k] += fns[g][k] * areas[g]
            l = math.sqrt(sum(x * x for x in n)) or 1
            corner.append(tuple(round(x / l, 4) for x in n))
        out.append(corner)
    return out


def build(verts, normals, tris, kinds):
    """Final mesh with uvs: vertices are split per face kind, projection and normal."""
    out_v, out_n, out_uv, out_t, key = [], [], [], [], {}
    corner_normals = smooth_normals(verts, tris)
    for t, kind, cn in zip(tris, kinds, corner_normals):
        fn = face_normal(verts, t)
        if kind == BAND:
            th = [math.atan2(verts[i][1], verts[i][0]) % (2 * math.pi) for i in t]
            if max(th) - min(th) > math.pi:
                th = [x + 2 * math.pi if x < math.pi else x for x in th]
            proj = "band"
        else:
            ax = max(range(3), key=lambda k: abs(fn[k]))
            proj = ax
        tri = []
        for j, i in enumerate(t):
            p = verts[i]
            if proj == "band":
                # around the rim once per 1.05 of the square, so a face across the seam stays inside
                uv = to_square(BAND, th[j] / (2 * math.pi) / 1.05, (0.01 - p[2]) / (BAND_H + 0.02))  # the rim runs from 0 down to -BAND_H
            else:
                a, b = [(1, 2), (0, 2), (0, 1)][proj]
                uv = to_square(kind, p[a] / SPAN + 0.5, p[b] / SPAN + 0.5)
            k = (i, round(uv[0], 6), round(uv[1], 6), cn[j])
            if k not in key:
                key[k] = len(out_v)
                out_v.append(p); out_n.append(cn[j]); out_uv.append(uv)
            tri.append(key[k])
        out_t.append(tuple(tri))
    return out_v, out_n, out_uv, out_t


# ---------- texture ----------

class Noise:
    def __init__(self, seed, cells):
        rnd = random.Random(seed)
        self.n = cells
        self.g = [[rnd.random() for _ in range(cells)] for _ in range(cells)]

    def at(self, x, y):
        """Smooth value noise, x and y in cells, wraps."""
        n = self.n
        xi, yi = int(math.floor(x)), int(math.floor(y))
        fx, fy = x - xi, y - yi
        fx, fy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
        g = self.g
        a = g[yi % n][xi % n]; b = g[yi % n][(xi + 1) % n]
        c = g[(yi + 1) % n][xi % n]; d = g[(yi + 1) % n][(xi + 1) % n]
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy


def texture():
    """RGBA rows, top row first. Alpha is the shine (KSP/Specular)."""
    big, mid, fine = Noise(1, 16), Noise(2, 64), Noise(3, 256)
    rows = []
    for y in range(TEX):
        v = 1 - (y + 0.5) / TEX
        row = bytearray()
        for x in range(TEX):
            u = (x + 0.5) / TEX
            sq_x, sq_y = (0 if u < 0.5 else 1), (0 if v < 0.5 else 1)
            a, b = (u * 2) % 1, (v * 2) % 1
            dirt = big.at(a * 4, b * 4) * 0.55 + mid.at(a * 16, b * 16) * 0.30 + fine.at(a * 64, b * 64) * 0.15
            brush = fine.at(a * 128, b * 8) - 0.5
            if sq_y == 1 and sq_x == 0:          # plates, hub and back: bolted industrial steel deck plating
                px, py = (a * 8) % 1, (b * 8) % 1
                seam = px < 0.025 or py < 0.025
                rivet = (0.06 < px < 0.10 or 0.90 < px < 0.94) and (abs((py * 4) % 1 - 0.5) < 0.14)
                k = (64 if seam else (150 if rivet else 118)) + 22 * (dirt - 0.5) + 10 * brush
                shine = 90 if seam else (210 if rivet else 165 - 35 * dirt)
                rgba = (k, k + 1, k + 5, shine)
            elif sq_y == 1:                      # cutters: machined tungsten-carbide steel with radial wear grooves
                groove = 0.5 + 0.5 * math.sin(b * math.pi * 32)
                k = 162 + 24 * groove + 16 * (dirt - 0.5) + 12 * brush
                rgba = (k + 2, k + 2, k + 6, 220 + 30 * groove)
            elif sq_x == 0:                      # mounts/blocks: dark cast gunmetal with heavy wear
                seam = ((a * 6) % 1) < 0.03 or ((b * 6) % 1) < 0.03
                k = (36 if seam else 64) + 16 * (dirt - 0.5) + 8 * brush
                rgba = (k, k + 1, k + 4, 110 if seam else 145)
            else:                                # outer rim: brushed steel with subtle yellow hazard accent strip
                if 0.42 < b < 0.58:
                    stripe = int((a * 16 + b * 16)) % 2 == 0
                    if stripe:
                        rgba = (218 + 18 * (dirt - 0.5), 168 + 14 * (dirt - 0.5), 34, 155)
                    else:
                        rgba = (38 + 10 * (dirt - 0.5), 38 + 10 * (dirt - 0.5), 42 + 10 * (dirt - 0.5), 120)
                else:
                    seam = ((a * 8) % 1) < 0.02
                    k = (82 if seam else 146) + 20 * (dirt - 0.5) + 12 * brush
                    rgba = (k, k + 1, k + 4, 185 - 25 * dirt)
            row += bytes(max(0, min(255, int(c))) for c in rgba)
        rows.append(bytes(row))
    return rows


def png(path, rows, w, h):
    raw = b"".join(b"\0" + r for r in rows)
    def chunk(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0))
                + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))



# ---------- the part: .mu, texture, collider ----------
# Final placement: turned over (x, -y, -z) so the cutting face points down (Blender -z is the part's down), rim 5 m across.
# The head is one object; each disc is a child of it with its own transform (centre at its middle, x along its axle), so the
# head can turn and each disc roll on its axle.

OUT = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), "GameData", "VolumetricAsteroids", "Parts", "BoreHead")
TIP = 1.230                     # the centre bit's tip


def turn(v):
    return (v[0], -v[1], -v[2])


def place(v):
    """Build coordinates -> the part's: the base's back at 0, turned over, scaled."""
    return turn(mul(add(v, (0, 0, BASE_H)), SCALE))


def quat(x, y, z):
    """(w, x, y, z) of the rotation whose columns are the axes x, y, z."""
    m = [[x[0], y[0], z[0]], [x[1], y[1], z[1]], [x[2], y[2], z[2]]]
    t = m[0][0] + m[1][1] + m[2][2]
    if t > 0:
        s = math.sqrt(t + 1) * 2
        return (0.25 * s, (m[2][1] - m[1][2]) / s, (m[0][2] - m[2][0]) / s, (m[1][0] - m[0][1]) / s)
    i = max(range(3), key=lambda k: m[k][k])
    j, k = (i + 1) % 3, (i + 2) % 3
    s = math.sqrt(1 + m[i][i] - m[j][j] - m[k][k]) * 2
    q = [0.0, 0.0, 0.0, 0.0]
    q[0] = (m[k][j] - m[j][k]) / s
    q[1 + i] = 0.25 * s
    q[1 + j] = (m[j][i] + m[i][j]) / s
    q[1 + k] = (m[k][i] + m[i][k]) / s
    return tuple(q)


def uv_mesh(part, place):
    """Vertices (placed by place), normals and uvs for one part, split where the uv projection changes."""
    import mu
    ns = normals(part)
    out_v, out_n, out_uv, out_t, key = [], [], [], [], {}
    tris = []
    for mat, ts in part.t.items():
        for t in ts:
            tris.append((mat, t))
    for mat, t in tris:
        P = [place(part.v[i]) for i in t]
        N = [norm(place(ns[i], True)) for i in t]
        fn = norm(cross(sub(P[1], P[0]), sub(P[2], P[0])))
        if mat == BAND:
            th = [math.atan2(p[1], p[0]) % (2 * math.pi) for p in P]
            if max(th) - min(th) > math.pi:
                th = [x + 2 * math.pi if x < math.pi else x for x in th]
            uvs = [to_square(BAND, th[j] / (2 * math.pi) / 1.05, (0.01 - P[j][2]) / (BAND_H + 0.02)) for j in range(3)]
        else:
            ax = max(range(3), key=lambda k: abs(fn[k]))
            a, b = [(1, 2), (0, 2), (0, 1)][ax]
            uvs = [to_square(mat, P[j][a] / SPAN + 0.5, P[j][b] / SPAN + 0.5) for j in range(3)]
        tri = []
        for j in range(3):
            k = (tuple(round(c, 5) for c in P[j]), tuple(round(c, 6) for c in uvs[j]), tuple(round(c, 3) for c in N[j]))
            if k not in key:
                key[k] = len(out_v)
                out_v.append(P[j]); out_n.append(N[j]); out_uv.append(uvs[j])
            tri.append(key[k])
        out_t.append(tuple(tri))
    m = mu.MuMesh()
    m.verts, m.normals, m.uvs, m.submeshes = out_v, out_n, out_uv, [out_t]
    return m


def hull():
    """A convex collider round the whole head, in final coordinates (back at the top, tip down)."""
    import mu
    s = SCALE
    profile = [(0.0, RIM), (-BASE_H - 0.394, 3.2), (-BASE_H - 1.09, 3.2)]     # out past the edge cutters (2.663 m)
    seg = SIDES
    verts = []
    for z, r in profile:
        verts += [(r * s * math.cos(k * STEP), r * s * math.sin(k * STEP), z * s) for k in range(seg)]
    verts += [(0, 0, -(TIP + BASE_H) * s), (0, 0, 0)]
    tip, top = len(verts) - 2, len(verts) - 1
    tris = []
    for k in range(len(profile) - 1):
        for i in range(seg):
            a, b = k * seg + i, k * seg + (i + 1) % seg
            tris += [(a, a + seg, b + seg), (a, b + seg, b)]
    last = (len(profile) - 1) * seg
    for i in range(seg):
        tris.append((last + i, tip, last + (i + 1) % seg))
        tris.append((top, i, (i + 1) % seg))
    m = mu.MuMesh()
    m.verts, m.submeshes = verts, [tris]
    return m


def mu_obj(name, pos=(0, 0, 0), rot=(1, 0, 0, 0)):
    import mu
    o = mu.MuObject(name)
    o.transform = mu.MuTransform()
    o.transform.name = name
    o.transform.localPosition = pos
    o.transform.localRotation = rot
    o.transform.localScale = (1, 1, 1)
    o.tag_and_layer = mu.MuTagLayer()
    o.tag_and_layer.tag, o.tag_and_layer.layer = "Untagged", 0
    return o


def write_mu(parts):
    sys.path.insert(0, os.path.join(os.path.dirname(OUT), "..", "..", "..", "tools", "vendor", "io_object_mu"))
    import mu
    os.makedirs(OUT, exist_ok=True)
    m = mu.Mu("VABoreHead")
    root = mu_obj("VABoreHead")
    head = mu_obj("head")          # turns about the part's axis; its origin is on the axis
    head.shared_mesh = uv_mesh(parts[0], lambda v, n=False: turn(v) if n else place(v))
    head.renderer = mu.MuRenderer(); head.renderer.materials = [0]
    head.children = []
    still = mu_obj("base")
    still.shared_mesh = uv_mesh(parts[1], lambda v, n=False: turn(v) if n else place(v))
    still.renderer = mu.MuRenderer(); still.renderer.materials = [0]
    for p in parts[2:]:
        f = p.frame
        o = mu_obj(p.name, place(f.o), quat(turn(f.x), turn(f.y), turn(f.z)))
        o.shared_mesh = uv_mesh(p, lambda v, n=False: v if n else mul(v, SCALE))
        o.renderer = mu.MuRenderer(); o.renderer.materials = [0]
        head.children.append(o)
    col = mu_obj("collider")
    col.collider = mu.MuColliderMesh(True)
    col.collider.isTrigger, col.collider.convex, col.collider.mesh = 0, 1, hull()
    tip = mu_obj("DrillHead", (0, 0, -(TIP + BASE_H) * SCALE))
    root.children = [still, head, col, tip]
    mat = mu.MuMaterial()
    mat.name, mat.shaderName = "VABoreHead", "KSP/Specular"
    mat.colorProperties = {"_Color": (1.0, 1.0, 1.0, 1.0), "_SpecColor": (0.6, 0.6, 0.6, 1.0)}
    mat.floatProperties3 = {"_Shininess": 0.35}
    tx = mu.MuMatTex(); tx.index, tx.scale, tx.offset = 0, (1.0, 1.0), (0.0, 0.0)
    mat.textureProperties = {"_MainTex": tx}
    tex = mu.MuTexture(); tex.name, tex.type = "VABoreHead.png", 0
    m.obj, m.materials, m.textures = root, [mat], [tex]
    path = os.path.join(OUT, "VABoreHead.mu")
    m.write(path)
    back = mu.Mu().read(path)
    print("wrote %s: %s; head has %d children" % (path, [c.transform.name for c in back.obj.children], len(back.obj.children[1].children)))


# ---------- normals and output ----------

def normals(part, limit=30):
    out = {}
    cos = math.cos(math.radians(limit))
    for mat, tris in part.t.items():
        fn, at = [], defaultdict(list)
        for f, (a, b, c) in enumerate(tris):
            n = cross(sub(part.v[b], part.v[a]), sub(part.v[c], part.v[a]))
            fn.append((norm(n), math.sqrt(dot(n, n))))
            for i in (a, b, c):
                at[tuple(round(x, 5) for x in part.v[i])].append(f)
        for f, t in enumerate(tris):
            for i in t:
                s = (0.0, 0.0, 0.0)
                for g in at[tuple(round(x, 5) for x in part.v[i])]:
                    if dot(fn[f][0], fn[g][0]) >= cos:
                        s = add(s, mul(fn[g][0], fn[g][1]))
                out[i] = norm(s)
    return out


def base():
    """The base: attaches to the stack; the head turns on it."""
    b = Part("base")
    b.poly(PAINT, ring(RIM, -BASE_H), (0, 0, -1))      # the flat back: plate grey, projected flat
    for k in range(SIDES):
        a, c = corner(k, RIM, -BASE_H), corner(k + 1, RIM, -BASE_H)
        d, e = corner(k, RIM, -BACK_CH), corner(k + 1, RIM, -BACK_CH)
        b.poly(BAND, [a, c, e, d], corner(k + 0.5, 1))
        b.poly(BAND, [d, e, corner(k + 1, RIM - BACK_CH), corner(k, RIM - BACK_CH)], up(corner(k + 0.5, 1), 1))
    return b


def build():
    head = body()
    teeth(head)
    discs = []
    face_cutters(head, discs)
    gauge_cutters(head, discs)
    small_parts(head)
    return [head, base()] + [disc("disc_%02d" % i, f) for i, f in enumerate(discs)]


def write_obj(path, parts):
    mtl = os.path.splitext(path)[0] + ".mtl"
    colours = {PAINT: (0.45, 0.46, 0.47), STEEL: (0.72, 0.73, 0.75), DARK: (0.12, 0.12, 0.13), BAND: (0.55, 0.56, 0.57)}
    with open(mtl, "w") as f:
        for m, c in colours.items():
            f.write("newmtl %s\nKd %.3f %.3f %.3f\n\n" % (m, *c))
    n_v = 1
    with open(path, "w") as f:
        f.write("mtllib %s\n" % os.path.basename(mtl))
        for p in parts:
            ns = normals(p)
            f.write("o %s\n" % p.name)
            for v in p.v:
                f.write("v %.5f %.5f %.5f\n" % mul(p.frame(v), SCALE))
            for i in range(len(p.v)):
                f.write("vn %.4f %.4f %.4f\n" % norm(p.frame.dir(ns[i])))
            for mat, tris in p.t.items():
                f.write("usemtl %s\n" % mat)
                for t in tris:
                    f.write("f %s\n" % " ".join("%d//%d" % (i + n_v, i + n_v) for i in t))
            n_v += len(p.v)


def report(parts):
    tris = sum(len(t) for p in parts for t in p.t.values())
    allv = [mul(add(p.frame(v), (0, 0, BASE_H)), SCALE) for p in parts for v in p.v]
    rim = sorted({round(math.degrees(math.atan2(v[1], v[0])) % 360, 3) for v in parts[1].v if abs(math.hypot(v[0], v[1]) - RIM) < 1e-6 and v[2] < -BASE_H + 1e-6})
    print("parts %d, triangles %d" % (len(parts), tris))
    print("rim corners: %d, first %s" % (len(rim), rim[:4]))
    print("reach: radius %.3f m, from the base's back %.3f m" % (max(math.hypot(v[0], v[1]) for v in allv), max(v[2] for v in allv)))


if __name__ == "__main__":
    parts = build()
    report(parts)
    if "--obj" in sys.argv:
        write_obj(sys.argv[sys.argv.index("--obj") + 1], parts)
    if "--mu" in sys.argv:
        write_mu(parts)
        if "--no-texture" not in sys.argv:
            png(os.path.join(OUT, "VABoreHead.png"), texture(), TEX, TEX)
