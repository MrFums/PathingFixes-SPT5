"""Connected components of a NavMeshData (Unity Detour tiles), no game needed.
usage: comp.py <asset or bundle> [more ...]   prints component areas per file."""
import struct
import sys
from collections import defaultdict

import UnityPy

CLIMB = 0.38


def load(path):
    o = next(o for o in UnityPy.load(path).objects if o.type.name == "NavMeshData")
    return [bytes(t["m_MeshData"]) for t in o.read_typetree()["m_NavMeshTiles"]]


def analyse(tiles):
    parent = []

    def find(a):
        while parent[a] != a:
            parent[a] = parent[parent[a]]
            a = parent[a]
        return a

    def union(a, b):
        a, b = find(a), find(b)
        if a != b:
            parent[a] = b

    area = []
    owner = []
    global POLYPTS
    POLYPTS = []
    polyy = []
    portals = defaultdict(list)  # (tx, ty, side) -> [(gid, a0, a1, y)]  a = coordinate along the border
    for b in tiles:
        tx, ty, layer, npoly, nvert = struct.unpack_from("<5i", b, 8)
        if npoly <= 0:
            continue
        v = struct.unpack_from(f"<{nvert * 3}f", b, 72)
        off = 72 + nvert * 12
        base = len(parent)
        for p in range(npoly):
            parent.append(base + p); owner.append((tx, ty))
        for p in range(npoly):
            q = off + p * 32
            vi = struct.unpack_from("<6H", b, q)
            ne = struct.unpack_from("<6H", b, q + 12)
            vc, at = struct.unpack_from("<BB", b, q + 28)
            pts = [(v[vi[k] * 3], v[vi[k] * 3 + 1], v[vi[k] * 3 + 2]) for k in range(vc)]
            a = 0.0
            for k in range(1, vc - 1):
                (x0, _, z0), (x1, _, z1), (x2, _, z2) = pts[0], pts[k], pts[k + 1]
                a += abs((x1 - x0) * (z2 - z0) - (x2 - x0) * (z1 - z0)) * 0.5
            POLYPTS.append(pts); area.append(a if (at >> 6) == 0 else 0.0); polyy.append(sum(pp[1] for pp in pts) / max(vc, 1))
            for k in range(vc):
                n = ne[k]
                if n == 0:
                    continue
                if n & 0x8000:
                    side = n & 0xFF
                    p0, p1 = pts[k], pts[(k + 1) % vc]
                    along = (p0[2], p1[2]) if side in (0, 4) else (p0[0], p1[0])
                    portals[(tx, ty, side)].append((base + p, min(along), max(along), (p0[1] + p1[1]) / 2))
                elif n - 1 < npoly:
                    union(base + p, base + n - 1)
    # side 0: +x, 2: +z, 4: -x, 6: -z (Detour); opposite tile and side
    nb = {0: (1, 0, 4), 2: (0, 1, 6), 4: (-1, 0, 0), 6: (0, -1, 2)}
    links = 0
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
                    union(g, h); links += 1
    comp = defaultdict(float)
    tilesof = defaultdict(set)
    for i, a in enumerate(area):
        comp[find(i)] += a
        tilesof[find(i)].add(owner[i])
    global LAST, FIND
    FIND = find
    ys = defaultdict(list)
    for i in range(len(area)):
        ys[find(i)].append(polyy[i])
    global TILEAREA
    TILEAREA = defaultdict(lambda: defaultdict(float))
    for i, a in enumerate(area):
        TILEAREA[find(i)][owner[i]] += a
    LAST = (comp, tilesof, ys)
    sizes = sorted(comp.values(), reverse=True)
    total = sum(sizes)
    return total, sizes, links


if __name__ == '__main__':
  for path in sys.argv[1:]:
    total, sizes, links = analyse(load(path))
    big = [s for s in sizes if s >= 100]
    print(f"{path.split('/')[-1]}: {total:.0f} m2, {len(sizes)} comps, {len(big)} >=100 m2; top {[round(s) for s in sizes[:6]]}; largest {sizes[0] / total:.1%}; cross-tile links {links}")
