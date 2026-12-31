"""Room floors for padlocked rooms that rooms.py can't see: the padlocked door was shut in the rebake, so the floor behind
it is an island, joined to nothing. Takes the island right behind each given door and adds it to the map's room list.

usage: padrooms.py <map> <stock sharedassets> <rebake bundle> <doors.json> <assets/rooms dir>
doors.json: {"<door id>": [x, y, z of the leaf's middle], ...} (Pathing Fixes logs both, "no navmesh beside the doorway at")
A door is left out, with the reason, when its island is missing, too big, or there's no stock floor in front of it."""
import sys, os, json, math, struct
from collections import defaultdict
sys.path.insert(0, os.path.join(os.path.dirname(os.path.realpath(__file__)), "..", "navmesh"))
import UnityPy, vaultcand as vc, tilestrip
from shapely.geometry import Polygon, Point
from shapely.ops import unary_union

m, stock_file, rebake, doors_file, out = sys.argv[1:6]
SPT = os.environ["SPT_ROOT"]
MAX_AREA, MIN_AREA = 300.0, 2.0


def data(path):
    env = UnityPy.load(path)
    o = max((o for o in env.objects if o.type.name == "NavMeshData"), key=lambda o: len(o.read_typetree()["m_NavMeshTiles"]))
    return env, o, o.read_typetree()


_, _, st = data(stock_file)
_, _, rt = data(rebake)
RB = [bytes(x["m_MeshData"]) for x in rt["m_NavMeshTiles"]]
spts = [p for p in vc.build([bytes(x["m_MeshData"]) for x in st["m_NavMeshTiles"]])[0] if len(p) > 2]
rpts, rnbr, _ = vc.build(RB)
owner = []
for ti, b in enumerate(RB):
    owner += [(ti, p) for p in range(max(struct.unpack_from("<5i", b, 8)[3], 0))]
assert len(owner) == len(rpts), (len(owner), len(rpts))
flat = lambda p: Polygon([(v[0], v[2]) for v in p]).buffer(0)
mid_y = lambda p: sum(v[1] for v in p) / len(p)

ll = json.load(open(f"{SPT}/SPT_Runtime/SPT_Data/database/locations/{m}/looseLoot.json"))
loot = [(s["template"]["Position"]["x"], s["template"]["Position"]["y"], s["template"]["Position"]["z"])
        for s in ll.get("spawnpoints", []) + ll.get("spawnpointsForced", [])]
list_file = os.path.join(out, f"{m}-rooms.json")
doc = json.load(open(list_file))
known = {r.get("door") for r in doc["rooms"]}
num = 1 + max([int(r["id"].rsplit("-", 1)[1]) for r in doc["rooms"]], default=-1)


def end_point(area, door, d, sign):
    """A point of the floor `area` straight out from the door, about 1.2 m away and at least 0.15 m inside its edge."""
    best = None
    core = area.buffer(-0.15)
    if core.is_empty: core = area.buffer(-0.05)
    for i in range(4, 21):
        for j in range(-8, 9):
            r, s = i * .1, j * .1
            q = Point(door[0] + sign * d[0] * r - d[1] * s, door[2] + sign * d[1] * r + d[0] * s)
            if core.contains(q):
                score = abs(r - 1.2) + 2 * abs(s)
                if best is None or score < best[0]: best = (score, q)
    return best and best[1]


for door, (x, y, z) in json.load(open(doors_file)).items():
    at = Point(x, z)
    if door in known: print(door, "already listed"); continue
    near = [i for i, p in enumerate(rpts) if len(p) > 2 and abs(p[0][0] - x) < 30 and abs(p[0][2] - z) < 30 and y - 2.2 < mid_y(p) < y - .3]
    near = sorted((flat(rpts[i]).distance(at), i) for i in near)
    stock = [(p, flat(p)) for p in spts if abs(p[0][0] - x) < 60 and abs(p[0][2] - z) < 60 and y - 2.6 < mid_y(p) < y + .3]
    covered = lambda i: any(abs(mid_y(p) - mid_y(rpts[i])) < 1 and g.contains(flat(rpts[i]).representative_point()) for p, g in stock)
    # crumbs on the sill, under the shut door, can join the two sides: the link does that job, so they stay out
    sill = lambda i: flat(rpts[i]).centroid.distance(at) < .45 and flat(rpts[i]).area < .1
    room = None
    for d, i in near:
        if d > .8: break
        if covered(i) or sill(i): continue
        mem, todo, touches = {i}, [i], False
        while todo:
            a = todo.pop()
            for b in rnbr[a]:
                if b in mem or not rpts[b] or sill(b): continue
                if covered(b): touches = True; continue
                mem.add(b); todo.append(b)
            if len(mem) > 4000: break
        area = sum(flat(rpts[k]).area for k in mem)
        if area >= MIN_AREA and (room is None or area > room[1]): room = (mem, area, touches)
    if room is None: print(door, "left out: no floor behind it"); continue
    mem, area, touches = room
    if area > MAX_AREA: print(door, "left out: %.0f m2 behind it, not a room" % area); continue
    if touches: print(door, "left out: its floor joins the game's own already"); continue
    inner = unary_union([flat(rpts[k]).buffer(.01) for k in mem]); outer = unary_union([g.buffer(.01) for p, g in stock if g.distance(at) < 4])
    if outer.is_empty or outer.distance(at) > 1.5: print(door, "left out: none of the game's floor in front of it"); continue
    # the door's direction: tried all round, the one whose two ends lie straightest across the doorway wins
    best = None
    for a in range(0, 360, 5):
        d = (math.cos(math.radians(a)), math.sin(math.radians(a)))
        i, o = end_point(inner, (x, y, z), d, 1), end_point(outer, (x, y, z), d, -1)
        if i is None or o is None: continue
        score = sum(abs(q.distance(at) - 1.2) + 2 * abs(-(q.x - x) * d[1] + (q.y - z) * d[0]) for q in (i, o))
        if best is None or score < best[0]: best = (score, d, i, o)
    if best is None: print(door, "left out: no straight way through the doorway"); continue
    _, d, pin, pout = best
    iy = min((flat(rpts[k]).distance(pin), mid_y(rpts[k])) for k in mem)[1]
    oy = min((g.distance(pout), mid_y(p)) for p, g in stock)[1]
    pts = [v for k in mem for v in rpts[k]]; lo = [min(v[j] for v in pts) for j in range(3)]; hi = [max(v[j] for v in pts) for j in range(3)]
    mine = [p for p in loot if lo[1] - .6 <= p[1] <= hi[1] + 2.2 and inner.distance(Point(p[0], p[2])) < 1]
    big = sorted(mem, key=lambda k: -flat(rpts[k]).area)
    c = inner.centroid if not mine else Point(sum(p[0] for p in mine) / len(mine), sum(p[2] for p in mine) / len(mine))
    g = min(big, key=lambda k: flat(rpts[k]).distance(c)); gp = flat(rpts[g]).representative_point()
    r = {"area": round(area, 1), "loot": len(mine), "goal": [round(gp.x, 3), round(mid_y(rpts[g]), 3), round(gp.y, 3)],
         "center": [round(inner.centroid.x, 2), round((lo[1] + hi[1]) / 2, 2), round(inner.centroid.y, 2)],
         "min": [round(v, 2) for v in lo], "max": [round(v, 2) for v in hi],
         "gates": [{"mid": [round(x, 3), round(iy, 3), round(z, 3)], "width": 0.9, "dir": [round(d[0], 3), 0, round(d[1], 3)],
                    "in": [round(pin.x, 3), round(iy, 3), round(pin.y, 3)], "out": [round(pout.x, 3), round(oy, 3), round(pout.y, 3)]}],
         "kept": True, "reason": "", "id": f"{m}-room-{num}", "door": door}
    num += 1
    bytile = defaultdict(list)
    for k in mem: bytile[owner[k][0]].append(owner[k][1])
    renv, robj, base = data(rebake)
    t = dict(base); t["m_NavMeshTiles"] = []
    for ti, keep in bytile.items():
        t2 = dict(base["m_NavMeshTiles"][ti]); t2["m_MeshData"] = list(tilestrip.strip(RB[ti], keep)); t["m_NavMeshTiles"].append(t2)
    t["m_OffMeshLinks"] = []; t["m_Heightmaps"] = []
    for f in ("m_NavMeshBuildSettings", "m_AgentTypeID", "m_Position", "m_Rotation"): t[f] = st[f]
    t["m_SourceBounds"] = {"m_Center": {k: (lo[j] + hi[j]) / 2 for j, k in enumerate("xyz")}, "m_Extent": {k: (hi[j] - lo[j]) / 2 + 1 for j, k in enumerate("xyz")}}
    t["m_Name"] = "PFRoom-" + r["id"]
    robj.save_typetree(t)
    open(os.path.join(out, r["id"] + ".bundle"), "wb").write(renv.file.save(packer="lz4"))
    doc["rooms"].append(r)
    print(door, "->", r["id"], "%.1f m2, %d loot, link in %.2f m out %.2f m, step %.2f" % (area, len(mine), pin.distance(at), pout.distance(at), iy - oy))
json.dump(doc, open(list_file, "w"), indent=1)
