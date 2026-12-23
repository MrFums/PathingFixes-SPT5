"""Remove polygons from one Unity Detour tile (m_MeshData bytes): keep only the given poly indices.
Verts and detail verts/tris stay as they are (unused ones are harmless); polys, their internal neighbour
indices and detail meshes are rewritten, and the BV tree is rebuilt from the old leaf boxes, Detour style."""
import struct


def strip(b, keep):
    keep = sorted(keep)
    npoly, nvert, ndm, ndv, ndt, nbv = struct.unpack_from("<6i", b, 20)
    poff = 72 + nvert * 12
    dmoff = poff + npoly * 32
    dvoff = dmoff + ndm * 12
    dtoff = dvoff + ndv * 12
    bvoff = dtoff + ndt * 8
    end = bvoff + nbv * 16
    assert ndm == npoly, (ndm, npoly)
    remap = {old: new for new, old in enumerate(keep)}
    polys = bytearray()
    for old in keep:
        q = poff + old * 32
        p = bytearray(b[q:q + 32])
        ne = list(struct.unpack_from("<6H", p, 12))
        for k in range(6):
            n = ne[k]
            if n and not n & 0x8000:
                ne[k] = remap[n - 1] + 1 if n - 1 in remap else 0
        struct.pack_into("<6H", p, 12, *ne)
        polys += p
    dms = b"".join(b[dmoff + old * 12: dmoff + old * 12 + 12] for old in keep)
    leaves = {}
    # Unity stores the 2n-1 tree nodes first, then zero padding nodes (index 0, empty box) up to 2n. Reading the padding
    # as a leaf overwrote polygon 0's real box with an empty one, so a kept polygon 0 could never be found by navmesh
    # queries (2026-12-17, Woods). Only the real tree is read, and each leaf once.
    for i in range(min(nbv, 2 * npoly - 1)):
        n = struct.unpack_from("<6Hi", b, bvoff + i * 16)
        if n[6] >= 0 and n[6] not in leaves:
            leaves[n[6]] = (list(n[0:3]), list(n[3:6]))
    items = [(leaves[old][0], leaves[old][1], remap[old]) for old in keep]
    nodes = []

    def sub(its):
        icur = len(nodes)
        nodes.append(None)
        if len(its) == 1:
            nodes[icur] = (its[0][0], its[0][1], its[0][2])
            return
        mn = [min(it[0][a] for it in its) for a in range(3)]
        mx = [max(it[1][a] for it in its) for a in range(3)]
        ext = [mx[a] - mn[a] for a in range(3)]
        axis = 0
        if ext[1] > ext[axis]:
            axis = 1
        if ext[2] > ext[axis]:
            axis = 2
        its = sorted(its, key=lambda it: it[0][axis])
        h = len(its) // 2
        sub(its[:h])
        sub(its[h:])
        nodes[icur] = (mn, mx, -(len(nodes) - icur))

    if items:
        sub(items)
    # Unity always stores 2 x polyCount BV nodes (Detour allocates polyCount*2; the 2n-1 used nodes come first, the rest
    # are zero). A stripped tile with fewer nodes than that is not found by navmesh queries in game when it is down to
    # one polygon (2026-12-17, Shoreline: 45 such tiles were dead, walk bots stopped at their borders), so pad to 2n.
    while len(nodes) < 2 * len(keep):
        nodes.append(([0, 0, 0], [0, 0, 0], 0))
    bv = b"".join(struct.pack("<6Hi", *n[0], *n[1], n[2]) for n in nodes)
    head = bytearray(b[:72])
    struct.pack_into("<i", head, 20, len(keep))
    struct.pack_into("<i", head, 28, len(keep))
    struct.pack_into("<i", head, 40, len(nodes))
    return bytes(head) + b[72:poff] + bytes(polys) + dms + b[dvoff:bvoff] + bv + b[end:]
