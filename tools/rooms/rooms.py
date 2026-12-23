"""Room patches: rebaked floor the stock navmesh lacks, behind a doorway, with loot in it.

usage: rooms.py <map> <stock level index> <rebake n_full bundle> <out dir> [--bundles]
Writes <out>/<map>-rooms.json (every candidate, with the reason it was kept or dropped) and, with --bundles,
one bundle per kept room (<map>-room-<n>.bundle: the rebake's NavMeshData cut down to that room's polygons)."""
import sys, os, json, math, struct
from collections import defaultdict
# Navmesh tools (Detour tile reader, tile stripper): NAVTOOLS, or tools/navmesh in this repo
sys.path.insert(0, os.environ.get("NAVTOOLS", os.path.join(os.path.dirname(os.path.realpath(__file__)), "..", "navmesh")))
import UnityPy, vaultcand as vc, tilestrip

ROOT = os.environ["SPT_ROOT"]
m, lvl, rebake, out = sys.argv[1], int(sys.argv[2]), sys.argv[3], sys.argv[4]
want_bundles = "--bundles" in sys.argv
os.makedirs(out, exist_ok=True)

MAX_AREA, MAX_GATE_W, MAX_GATES, MAX_YSPAN = 300.0, 3.2, 3, 5.0


def area2(pp):
    a = 0.0
    for i in range(len(pp)):
        x0, _, z0 = pp[i]; x1, _, z1 = pp[(i + 1) % len(pp)]
        a += x0 * z1 - x1 * z0
    return abs(a) / 2


def inside(pp, x, z):
    s = 0
    for i in range(len(pp)):
        x0, _, z0 = pp[i]; x1, _, z1 = pp[(i + 1) % len(pp)]
        c = (x1 - x0) * (z - z0) - (z1 - z0) * (x - x0)
        if c > 1e-6:
            if s < 0: return False
            s = 1
        elif c < -1e-6:
            if s > 0: return False
            s = -1
    return True


def components(pts, nbr, allowed=None):
    comp = [-1] * len(pts); sizes = []
    for s in range(len(pts)):
        if not pts[s] or comp[s] >= 0 or (allowed is not None and s not in allowed): continue
        cid = len(sizes); stack = [s]; comp[s] = cid; members = []
        while stack:
            p = stack.pop(); members.append(p)
            for q in nbr[p]:
                if comp[q] < 0 and pts[q] and (allowed is None or q in allowed):
                    comp[q] = cid; stack.append(q)
        sizes.append(members)
    return comp, sizes


def tiles_of(path, biggest=False):
    env = UnityPy.load(path)
    objs = [o for o in env.objects if o.type.name == "NavMeshData"]
    o = max(objs, key=lambda o: len(o.read_typetree()["m_NavMeshTiles"])) if biggest else objs[0]
    return env, o, o.read_typetree()


# stock: main component polygons, gridded by bounding box
_, _, st = tiles_of(f"{ROOT}/EscapeFromTarkov_Data/sharedassets{lvl}.assets", biggest=True)
spts, snbr, _ = vc.build([bytes(x["m_MeshData"]) for x in st["m_NavMeshTiles"]])
_, scomps = components(spts, snbr)
smain = max(scomps, key=len)
sgrid = defaultdict(list)
for i in smain:
    pp = spts[i]
    xs = [v[0] for v in pp]; zs = [v[2] for v in pp]
    for gx in range(int(min(xs) // 2), int(max(xs) // 2) + 1):
        for gz in range(int(min(zs) // 2), int(max(zs) // 2) + 1):
            sgrid[(gx, gz)].append(i)


def stock_y(p, tol=0.6):
    for i in sgrid.get((int(p[0] // 2), int(p[2] // 2)), ()):
        pp = spts[i]
        y = sum(v[1] for v in pp) / len(pp)
        if abs(y - p[1]) < tol and inside(pp, p[0], p[2]):
            return y
    return None


def covered(p, tol=1.0):
    for i in sgrid.get((int(p[0] // 2), int(p[2] // 2)), ()):
        pp = spts[i]
        if abs(sum(v[1] for v in pp) / len(pp) - p[1]) < tol and inside(pp, p[0], p[2]):
            return True
    return False


# rebake: main play component (largest that is not a flat junk plane)
renv, robj, rt = tiles_of(rebake)
RB = [bytes(x["m_MeshData"]) for x in rt["m_NavMeshTiles"]]
rpts, rnbr, _ = vc.build(RB)
_, rcomps = components(rpts, rnbr)
rmain = max((c for c in rcomps if max(v[1] for i in c for v in rpts[i]) - min(v[1] for i in c for v in rpts[i]) > 2.0), key=len)
# poly index -> (tile index, local poly index)
owner = []
for ti, b in enumerate(RB):
    npoly = struct.unpack_from("<i", b, 20)[0]
    if npoly > 0:
        owner += [(ti, p) for p in range(npoly)]
assert len(owner) == len(rpts)

new = {i for i in rmain if not covered(vc.centroid(rpts[i]))}
_, ncomps = components(rpts, rnbr, new)

ll = json.load(open(f"{ROOT}/SPT_Runtime/SPT_Data/database/locations/{m}/looseLoot.json"))
loot = [(s["template"]["Position"]["x"], s["template"]["Position"]["y"], s["template"]["Position"]["z"])
        for s in ll.get("spawnpoints", []) + ll.get("spawnpointsForced", [])]


def shared_edge(a, b):
    A = {(round(v[0], 2), round(v[1], 1), round(v[2], 2)) for v in rpts[a]}
    common = [v for v in rpts[b] if (round(v[0], 2), round(v[1], 1), round(v[2], 2)) in A]
    if len(common) >= 2:
        return common[0], common[1]
    ca, cb = vc.centroid(rpts[a]), vc.centroid(rpts[b])
    mid = tuple((ca[k] + cb[k]) / 2 for k in range(3))
    return mid, mid


rooms = []
for members in ncomps:
    mem = set(members)
    area = sum(area2(rpts[i]) for i in members)
    if area < 2.0:
        continue
    ys = [v[1] for i in members for v in rpts[i]]
    xs = [v[0] for i in members for v in rpts[i]]
    zs = [v[2] for i in members for v in rpts[i]]
    # loot on this floor: inside a room polygon (or within 0.6 m of one's centroid), 0.6 m below to 2 m above
    nloot = 0
    lsum = [0.0, 0.0, 0.0]
    for p in loot:
        if not (min(xs) - 1 <= p[0] <= max(xs) + 1 and min(zs) - 1 <= p[2] <= max(zs) + 1):
            continue
        for i in members:
            pp = rpts[i]; c = vc.centroid(pp)
            if -0.6 <= p[1] - c[1] <= 2.0 and (inside(pp, p[0], p[2]) or math.hypot(c[0] - p[0], c[2] - p[2]) < 0.6):
                nloot += 1; lsum = [lsum[k] + p[k] for k in range(3)]; break
    # gates: edges from a room polygon to rebake floor that stock also has
    edges = []
    for a in members:
        for b in rnbr[a]:
            if b not in mem and b in rmain and b not in new:
                e0, e1 = shared_edge(a, b)
                edges.append((a, b, e0, e1))
    gates = []
    for a, b, e0, e1 in edges:
        mid = tuple((e0[k] + e1[k]) / 2 for k in range(3))
        for g in gates:
            if math.hypot(g["mid"][0] - mid[0], g["mid"][2] - mid[2]) < 2.0 and abs(g["mid"][1] - mid[1]) < 1.0:
                g["e"] += [e0, e1]; g["pairs"].append((a, b)); break
        else:
            gates.append({"mid": mid, "e": [e0, e1], "pairs": [(a, b)]})
    gout = []
    for g in gates:
        e = g["e"]
        w = max(math.hypot(p[0] - q[0], p[2] - q[2]) for p in e for q in e)
        mid = tuple(sum(p[k] for p in e) / len(e) for k in range(3))
        ca = [vc.centroid(rpts[a]) for a, _ in g["pairs"]]
        cb = [vc.centroid(rpts[b]) for _, b in g["pairs"]]
        din = tuple(sum(c[k] for c in ca) / len(ca) - mid[k] for k in range(3))
        dout = tuple(sum(c[k] for c in cb) / len(cb) - mid[k] for k in range(3))
        dx, dz = din[0] - dout[0], din[2] - dout[2]
        n = math.hypot(dx, dz) or 1.0
        dx, dz = dx / n, dz / n
        # link ends: "in" on a room polygon about 1.2 m from the doorway, "out" on stock floor about 1.2 m the other way
        best_in = None
        for i in members:
            c = vc.centroid(rpts[i])
            d = math.hypot(c[0] - mid[0], c[2] - mid[2])
            if abs(c[1] - mid[1]) < 0.8:
                score = abs(d - 1.2)
                if best_in is None or score < best_in[0]:
                    best_in = (score, c)
        pin = best_in[1] if best_in else (mid[0] + dx, mid[1], mid[2] + dz)
        ix, iz = pin[0] - mid[0], pin[2] - mid[2]
        n2 = math.hypot(ix, iz) or 1.0
        ix, iz = ix / n2, iz / n2
        best_out = None
        for k in range(36):
            a = k * math.pi / 18
            for r in (1.2, 0.9, 1.6):
                q = (mid[0] + r * math.cos(a), mid[1], mid[2] + r * math.sin(a))
                y = stock_y(q)
                if y is None:
                    continue
                score = (math.cos(a) * ix + math.sin(a) * iz)  # most opposite to "in" wins
                if best_out is None or score < best_out[0]:
                    best_out = (score, (q[0], y, q[2]))
                break
        pout = best_out[1] if best_out and best_out[0] < 0 else None
        gout.append({"mid": [round(v, 3) for v in mid], "width": round(w, 2), "dir": [round(ix, 3), 0, round(iz, 3)],
                     "in": [round(v, 3) for v in pin], "out": [round(v, 3) for v in pout] if pout else None})
    reason = None
    if nloot == 0: reason = "no loot"
    elif area > MAX_AREA: reason = f"area {area:.0f}"
    elif not gout: reason = "no gate"
    elif any(g["out"] is None for g in gout): reason = "gate without stock floor"
    elif len(gout) > MAX_GATES: reason = f"{len(gout)} gates"
    elif max(g["width"] for g in gout) > MAX_GATE_W: reason = f"gate width {max(g['width'] for g in gout):.1f}"
    elif max(ys) - min(ys) > MAX_YSPAN: reason = f"y span {max(ys) - min(ys):.1f}"
    cx = sum(vc.centroid(rpts[i])[0] for i in members) / len(members)
    cz = sum(vc.centroid(rpts[i])[2] for i in members) / len(members)
    goal = None
    if nloot:
        lm = [v / nloot for v in lsum]
        goal = min((vc.centroid(rpts[i]) for i in members), key=lambda c: math.hypot(c[0] - lm[0], c[2] - lm[2]) + abs(c[1] - lm[1] + 0.5))
    rooms.append({"area": round(area, 1), "loot": nloot, "goal": [round(v, 3) for v in goal] if goal else None, "center": [round(cx, 2), round(sum(ys) / len(ys), 2), round(cz, 2)],
                  "min": [round(min(xs), 2), round(min(ys), 2), round(min(zs), 2)], "max": [round(max(xs), 2), round(max(ys), 2), round(max(zs), 2)],
                  "gates": gout, "kept": reason is None, "reason": reason or "", "_members": members})

kept = [r for r in rooms if r["kept"]]
kept.sort(key=lambda r: -r["loot"])
for n, r in enumerate(kept):
    r["id"] = f"{m}-room-{n}"
    if want_bundles:
        bytile = defaultdict(list)
        for i in r["_members"]:
            ti, p = owner[i]; bytile[ti].append(p)
        t = dict(rt)
        tiles = []
        for ti, keep in bytile.items():
            t2 = dict(rt["m_NavMeshTiles"][ti]); t2["m_MeshData"] = list(tilestrip.strip(RB[ti], keep)); tiles.append(t2)
        t["m_NavMeshTiles"] = tiles
        t["m_OffMeshLinks"] = []
        t["m_Heightmaps"] = []
        t["m_NavMeshBuildSettings"] = st["m_NavMeshBuildSettings"]
        t["m_AgentTypeID"] = st["m_AgentTypeID"]
        t["m_Position"] = st["m_Position"]; t["m_Rotation"] = st["m_Rotation"]
        # small bounds and our own name: mods that pick "the largest NavMeshData" as the map's must never pick this
        t["m_SourceBounds"] = {"m_Center": {k: (r["min"][j] + r["max"][j]) / 2 for j, k in enumerate("xyz")},
                               "m_Extent": {k: (r["max"][j] - r["min"][j]) / 2 + 1 for j, k in enumerate("xyz")}}
        t["m_Name"] = "PFRoom-" + r["id"]
        robj.save_typetree(t)
        with open(os.path.join(out, r["id"] + ".bundle"), "wb") as f:
            f.write(renv.file.save(packer="lz4"))
for r in rooms:
    r.pop("_members")
json.dump({"map": m, "agentType": st["m_AgentTypeID"], "rooms": kept, "dropped": [r for r in rooms if not r["kept"]]},
          open(os.path.join(out, f"{m}-rooms.json"), "w"), indent=1)
from collections import Counter
why = Counter(r["reason"].split(" ")[0] + (" " + r["reason"].split(" ")[1] if r["reason"].startswith("no") else "") for r in rooms if not r["kept"])
print(f"{m}: stock main {len(smain)} polys, rebake new floor {len(new)} polys in {len(ncomps)} areas; kept {len(kept)} rooms "
      f"({sum(r['loot'] for r in kept)} loot pts); dropped {dict(why)}")
