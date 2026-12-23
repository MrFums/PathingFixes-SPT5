"""Vault candidates from a NavMeshData (Unity Detour tiles), no game needed.

A candidate is a navmesh border edge with walkable navmesh at about the same height a short gap beyond it
(0.35-1.6 m), where walking round is long (> max(10 m, 6x the gap)) or impossible. Railings, crates, low walls and
car bonnets leave exactly that gap in the bake. The game check (obstacle height, headroom, a bot really vaulting)
is RaidTest's VaultProbe; this only finds where to look.

usage: vaultcand.py <navmesh asset or bundle> <out.json>
"""
import heapq
import json
import math
import struct
import sys
from collections import defaultdict

import UnityPy

CLIMB = 0.38
STEP = 1.0           # sample spacing along border edges, m
MIN_GAP, MAX_GAP = 0.35, 1.6
MAX_DY = 0.5         # far side within this height of the near side (a vault, not a climb or a drop)
MIN_COMP = 30.0      # m2: both sides' connected areas at least this big
CELL = 2.0


def load(path):
    o = next(o for o in UnityPy.load(path).objects if o.type.name == "NavMeshData")
    return [bytes(t["m_MeshData"]) for t in o.read_typetree()["m_NavMeshTiles"]]


def build(tiles):
    pts, nbr, border = [], [], []
    portals = defaultdict(list)
    for b in tiles:
        tx, ty, layer, npoly, nvert = struct.unpack_from("<5i", b, 8)
        if npoly <= 0:
            continue
        v = struct.unpack_from(f"<{nvert * 3}f", b, 72)
        off = 72 + nvert * 12
        base = len(pts)
        for p in range(npoly):
            q = off + p * 32
            vi = struct.unpack_from("<6H", b, q)
            ne = struct.unpack_from("<6H", b, q + 12)
            vc, at = struct.unpack_from("<BB", b, q + 28)
            pp = [(v[vi[k] * 3], v[vi[k] * 3 + 1], v[vi[k] * 3 + 2]) for k in range(vc)]
            pts.append(pp if (at >> 6) == 0 else [])
            nbr.append([])
            if (at >> 6) != 0:
                continue
            for k in range(vc):
                n = ne[k]
                if n == 0:
                    border.append((base + p, pp[k], pp[(k + 1) % vc]))
                elif n & 0x8000:
                    side = n & 0xFF
                    p0, p1 = pp[k], pp[(k + 1) % vc]
                    along = (p0[2], p1[2]) if side in (0, 4) else (p0[0], p1[0])
                    portals[(tx, ty, side)].append((base + p, min(along), max(along), (p0[1] + p1[1]) / 2))
                elif n - 1 < npoly:
                    nbr[base + p].append(base + n - 1)
    nb = {0: (1, 0, 4), 2: (0, 1, 6), 4: (-1, 0, 0), 6: (0, -1, 2)}
    for (tx, ty, side), edges in portals.items():
        if side not in nb:
            continue
        dx, dy, opp = nb[side]
        other = portals.get((tx + dx, ty + dy, opp))
        if not other:
            continue
        for g, a0, a1, y in edges:
            for h, b0, b1, yb in other:
                if min(a1, b1) - max(a0, b0) > 0.01 and abs(y - yb) <= CLIMB + 0.5:
                    nbr[g].append(h)
                    nbr[h].append(g)
    return pts, nbr, border


def centroid(pp):
    n = len(pp)
    return (sum(p[0] for p in pp) / n, sum(p[1] for p in pp) / n, sum(p[2] for p in pp) / n)


def height_at(pp, x, z):
    """Polygon height at (x, z) if (x, z) is inside the convex polygon, else None."""
    n = len(pp)
    sign = 0
    for k in range(n):
        x0, _, z0 = pp[k]
        x1, _, z1 = pp[(k + 1) % n]
        c = (x1 - x0) * (z - z0) - (z1 - z0) * (x - x0)
        if abs(c) < 1e-9:
            continue
        s = 1 if c > 0 else -1
        if sign == 0:
            sign = s
        elif s != sign:
            return None
    # triangle fan barycentric
    x0, y0, z0 = pp[0]
    for k in range(1, n - 1):
        x1, y1, z1 = pp[k]
        x2, y2, z2 = pp[k + 1]
        d = (z1 - z2) * (x0 - x2) + (x2 - x1) * (z0 - z2)
        if abs(d) < 1e-12:
            continue
        a = ((z1 - z2) * (x - x2) + (x2 - x1) * (z - z2)) / d
        bb = ((z2 - z0) * (x - x2) + (x0 - x2) * (z - z2)) / d
        c = 1 - a - bb
        if a >= -1e-4 and bb >= -1e-4 and c >= -1e-4:
            return a * y0 + bb * y1 + c * y2
    return sum(p[1] for p in pp) / n


def main(src, out):
    pts, nbr, border = build(load(src))
    cen = [centroid(pp) if pp else None for pp in pts]
    grid = defaultdict(list)
    for i, pp in enumerate(pts):
        if not pp:
            continue
        xs = [p[0] for p in pp]
        zs = [p[2] for p in pp]
        for gx in range(int(math.floor(min(xs) / CELL)), int(math.floor(max(xs) / CELL)) + 1):
            for gz in range(int(math.floor(min(zs) / CELL)), int(math.floor(max(zs) / CELL)) + 1):
                grid[(gx, gz)].append(i)
    # components
    comp = [-1] * len(pts)
    area = []
    for i in range(len(pts)):
        if comp[i] >= 0 or not pts[i]:
            continue
        c = len(area)
        a = 0.0
        stack = [i]
        comp[i] = c
        while stack:
            j = stack.pop()
            pp = pts[j]
            for k in range(1, len(pp) - 1):
                (x0, _, z0), (x1, _, z1), (x2, _, z2) = pp[0], pp[k], pp[k + 1]
                a += abs((x1 - x0) * (z2 - z0) - (x2 - x0) * (z1 - z0)) * 0.5
            for n in nbr[j]:
                if comp[n] < 0:
                    comp[n] = c
                    stack.append(n)
        area.append(a)

    def poly_at(x, y, z):
        best, bdy = None, MAX_DY
        for i in grid.get((int(math.floor(x / CELL)), int(math.floor(z / CELL))), ()):
            h = height_at(pts[i], x, z)
            if h is not None and abs(h - y) <= bdy:
                best, bdy = (i, h), abs(h - y)
        return best

    def walk(a, b, limit):
        if comp[a] != comp[b]:
            return math.inf
        dist = {a: 0.0}
        heap = [(0.0, a)]
        while heap:
            d, i = heapq.heappop(heap)
            if i == b:
                return d
            if d > limit or d > dist.get(i, math.inf):
                continue
            ci = cen[i]
            for n in nbr[i]:
                cn = cen[n]
                nd = d + math.dist(ci, cn)
                if nd < dist.get(n, math.inf):
                    dist[n] = nd
                    heapq.heappush(heap, (nd, n))
        return math.inf

    cands = []
    samples = 0
    for poly, p0, p1 in border:
        ex, ez = p1[0] - p0[0], p1[2] - p0[2]
        length = math.hypot(ex, ez)
        if length < 0.3:
            continue
        nx, nz = ez / length, -ex / length
        cx, _, cz = cen[poly]
        mx, mz = (p0[0] + p1[0]) / 2, (p0[2] + p1[2]) / 2
        if nx * (cx - mx) + nz * (cz - mz) > 0:
            nx, nz = -nx, -nz
        count = max(1, round(length / STEP))
        for s in range(count):
            t = (s + 0.5) / count
            sx, sy, sz = p0[0] + ex * t, p0[1] + (p1[1] - p0[1]) * t, p0[2] + ez * t
            samples += 1
            hit = None
            d = 0.15
            while d <= MAX_GAP + 1e-6:
                hit = poly_at(sx + nx * d, sy, sz + nz * d)
                if hit:
                    break
                d += 0.1
            if not hit or d < MIN_GAP or hit[0] == poly:
                continue
            target, ty = hit
            if area[comp[poly]] < MIN_COMP or area[comp[target]] < MIN_COMP:
                continue
            limit = max(10.0, 6 * d)
            w = walk(poly, target, limit)
            if w <= limit:
                continue
            a = (sx - nx * 0.3, sy, sz - nz * 0.3)
            b = (sx + nx * (d + 0.3), ty, sz + nz * (d + 0.3))
            if not poly_at(*a) or not poly_at(*b):
                continue
            cands.append({"a": [round(v, 2) for v in a], "b": [round(v, 2) for v in b], "gap": round(d, 2),
                          "walk": None if math.isinf(w) else round(w, 1), "joins": comp[poly] != comp[target]})
    # one per 2.5 m, either direction
    cands.sort(key=lambda c: c["gap"])
    kept = []
    for c in cands:
        a, b = c["a"], c["b"]
        if any((math.dist(a, k["a"]) < 2.5 and math.dist(b, k["b"]) < 2.5) or (math.dist(a, k["b"]) < 2.5 and math.dist(b, k["a"]) < 2.5) for k in kept):
            continue
        kept.append(c)
    with open(out, "w") as f:
        json.dump(kept, f, separators=(",", ":"))
    print(f"{src.split('/')[-1]}: {samples} border samples, {len(cands)} raw, {len(kept)} candidates "
          f"({sum(1 for k in kept if k['joins'])} join separate areas) -> {out}")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
