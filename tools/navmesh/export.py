"""Export a map's navmesh bake sources from the SPT 5.0 game levels (UnityPy).

Mirrors what the live NavMeshSurface collects: physics colliders in its volume on its layer
mask, minus triggers, disabled colliders and inactive objects; NavMeshModifier ignore /
area overrides (applyToChildren) and NavMeshModifierVolume boxes.
Writes <out>.bin, read by the Unity editor script NavPilotBake.cs.

usage: export.py <out> level183 level184 ...
"""
import os
import struct
import sys
import time
from collections import Counter

import numpy as np
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

D = os.path.join(os.environ["SPT_ROOT"], "EscapeFromTarkov_Data") + "/"  # SPT_ROOT: the SPT 5.0 game folder
# NavMeshSurface layer mask and volume (mapinfo.py); defaults are Lighthouse's
MASK = int(os.environ.get("MASK", "0x20043A00"), 16)
CENTER = np.array([float(x) for x in os.environ.get("CENTER", "31.9,5.7,-91.8").split(",")])
HALF = np.array([float(x) for x in os.environ.get("SIZE", "944,324.5,1812.2").split(",")]) / 2 + 2.0
QUERY = [float(x) for x in os.environ["QUERY"].split(",")] if os.environ.get("QUERY") else None
# DROP_VOLUMES="x,z;x,z": leave out the NavMeshModifierVolume boxes whose world centre is within 3 m (x/z) of each
# point (navmesh paint tool: the user picks which "Not Walkable" boxes to open). VOLUMES_OUT=<file>: list every box.
DROP = [tuple(float(v) for v in p.split(",")) for p in os.environ.get("DROP_VOLUMES", "").split(";") if p.strip()]
VOLUMES_OUT = os.environ.get("VOLUMES_OUT")
# DROP_MIN_SIZE=<m>: also leave out every box whose larger horizontal side is at least this (the hand-placed
# "Not Walkable" blocks; prop-sized boxes stay).
DROP_MIN = float(os.environ.get("DROP_MIN_SIZE", "0") or 0)
volume_list = []
out, levels = sys.argv[1], sys.argv[2:]

shared = {}  # external file name -> SerializedFile


def load_shared(name):
    if name not in shared:
        shared[name] = None
        import os
        for path in (D + name, D + "Resources/" + name):
            if os.path.exists(path):
                e = UnityPy.load(path)
                shared[name] = next((f for f in e.files.values() if hasattr(f, "objects")), None)
                break
        if shared[name] is None:
            print("no shared file", name, flush=True)
    return shared[name]


def resolve(sf, pptr):
    fid, pid = pptr["m_FileID"], pptr["m_PathID"]
    if pid == 0:
        return None
    f = sf if fid == 0 else load_shared(sf.externals[fid - 1].path.split("/")[-1])
    return f.objects.get(pid) if f is not None else None


def trs(p, q, s):
    x, y, z, w = q
    r = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                  [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                  [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
    m = np.eye(4)
    m[:3, :3] = r * np.array(s)
    m[:3, 3] = p
    return m


def v3(d):
    return (d["x"], d["y"], d["z"])


meshes, mesh_index = [], {}  # (file, pathid) -> index
terrains, terrain_index = [], {}
sources = []  # (shape, ref, area, matrix4x4, size3)
stats = Counter()
t0 = time.time()

for lv in levels:
    env = UnityPy.load(D + "globalgamemanagers.assets", D + lv)
    sf = next(f for k, f in env.files.items() if str(k).endswith(lv))
    gos, trs_by_go, tf = {}, {}, {}
    mods, vols, cols, doors = {}, [], [], set()
    for o in sf.objects.values():
        n = o.type.name
        if n == "GameObject":
            gos[o.path_id] = o.read_typetree()
        elif n == "Transform" or n == "RectTransform":
            t = o.read_typetree()
            tf[o.path_id] = t
            trs_by_go[t["m_GameObject"]["m_PathID"]] = o.path_id
        elif n in ("BoxCollider", "MeshCollider", "SphereCollider", "CapsuleCollider", "TerrainCollider"):
            cols.append((n, o.read_typetree()))
        elif n == "MonoBehaviour":
            try:
                cn = o.read(check_read=False).m_Script.read().m_ClassName
            except Exception:
                continue
            if not os.environ.get("KEEP_LOOT") and cn in ("LootableContainer", "LootItem", "ObservedLootItem", "Corpse"):
                # stock bakes leave loot out; baked in, container tops become tiny islands that loot samples snap to
                raw = o.get_raw_data()
                doors.add(struct.unpack_from("<q", raw, 4)[0])
            elif cn in ("Door", "KeycardDoor"):
                # door leaves are left out so doorways bake open; the game's door links and carvers
                # handle closed and locked doors at runtime (as BPNavBake does)
                raw = o.get_raw_data()
                doors.add(struct.unpack_from("<q", raw, 4)[0])
            elif cn == "NavMeshModifier":
                raw = o.get_raw_data()
                go = struct.unpack_from("<q", raw, 4)[0]
                _, ovr, area, _, _, ign, kids = struct.unpack_from("<7i", raw, 32)
                mods[go] = (ovr, area, ign, kids)
            elif cn == "NavMeshModifierVolume":
                raw = o.get_raw_data()
                go = struct.unpack_from("<q", raw, 4)[0]
                f = struct.unpack_from("<i6fi", raw, 32)
                vols.append((go, f[1:4], f[4:7], f[7]))

    for go in doors:
        mods[go] = (0, 0, 1, 1)
    stats["doors"] += len(doors)
    world, active = {}, {}

    def wm(tid):
        if tid not in world:
            t = tf[tid]
            m = trs(v3(t["m_LocalPosition"]), (t["m_LocalRotation"]["x"], t["m_LocalRotation"]["y"], t["m_LocalRotation"]["z"], t["m_LocalRotation"]["w"]), v3(t["m_LocalScale"]))
            fa = t["m_Father"]["m_PathID"]
            world[tid] = wm(fa) @ m if fa in tf else m
        return world[tid]

    def act(tid):
        if tid not in active:
            t = tf[tid]
            g = gos.get(t["m_GameObject"]["m_PathID"])
            fa = t["m_Father"]["m_PathID"]
            active[tid] = bool(g and g["m_IsActive"]) and (act(fa) if fa in tf else True)
        return active[tid]

    # modifier in effect for a transform: nearest self/ancestor modifier (self always, ancestor if applyToChildren)
    eff = {}

    def modifier(tid):
        if tid not in eff:
            t = tf[tid]
            m = mods.get(t["m_GameObject"]["m_PathID"])
            if m is not None:
                eff[tid] = m
            else:
                fa = t["m_Father"]["m_PathID"]
                pm = modifier(fa) if fa in tf else None
                eff[tid] = pm if pm is not None and pm[3] else None
        return eff[tid]

    sys.setrecursionlimit(100000)
    for kind, c in cols:
        gid = c["m_GameObject"]["m_PathID"]
        g, tid = gos.get(gid), trs_by_go.get(gid)
        if g is None or tid is None:
            stats["orphan"] += 1; continue
        if not c.get("m_Enabled", 1) or c.get("m_IsTrigger") or not act(tid) or not (MASK >> g["m_Layer"] & 1):
            stats["skip"] += 1; continue
        mod = modifier(tid)
        if mod and mod[2]:
            stats["ignored"] += 1; continue
        area = mod[1] if mod and mod[0] else 0
        M = wm(tid)
        if QUERY and QUERY[0] <= M[0, 3] <= QUERY[1] and QUERY[2] <= M[2, 3] <= QUERY[3]:
            sz = c.get("m_Size") or {}
            print("Q", lv, kind, g["m_Name"], "layer", g["m_Layer"], "pos", [round(float(x), 1) for x in M[:3, 3]], "size", [round(sz.get(k, 0), 1) for k in "xyz"] if sz else "")
        if kind != "TerrainCollider" and np.any(np.abs(M[:3, 3] - CENTER) > HALF + 50):
            stats["outside"] += 1; continue
        if kind == "BoxCollider":
            sources.append((1, -1, area, M @ trs(v3(c["m_Center"]), (0, 0, 0, 1), (1, 1, 1)), v3(c["m_Size"])))
        elif kind == "SphereCollider":
            d = 2 * c["m_Radius"]
            sources.append((2, -1, area, M @ trs(v3(c["m_Center"]), (0, 0, 0, 1), (1, 1, 1)), (d, d, d)))
        elif kind == "CapsuleCollider":
            if os.environ.get("NO_CAPSULE"):
                stats["capsule-off"] += 1; continue
            r, h, di = c["m_Radius"], c["m_Height"], c["m_Direction"]
            q = {0: (0, 0, 0.70710678, 0.70710678), 1: (0, 0, 0, 1), 2: (0.70710678, 0, 0, 0.70710678)}[di]
            sources.append((3, -1, area, M @ trs(v3(c["m_Center"]), q, (1, 1, 1)), (2 * r, max(h, 2 * r), 2 * r)))
        elif kind == "MeshCollider":
            mo = resolve(sf, c["m_Mesh"])
            if mo is None:
                stats["nomesh"] += 1; continue
            key = (mo.assets_file.name, mo.path_id)
            if key not in mesh_index:
                try:
                    h = MeshHandler(mo.read()); h.process()
                    v = np.asarray(h.m_Vertices, dtype=np.float32).reshape(-1, 3)
                    tri = np.asarray([t for sub in h.get_triangles() for t in sub], dtype=np.int32).reshape(-1)
                except Exception as ex:
                    stats["mesherr"] += 1; mesh_index[key] = -1; continue
                mesh_index[key] = len(meshes); meshes.append((v, tri))
            if mesh_index[key] < 0:
                continue
            sources.append((0, mesh_index[key], area, M, (0, 0, 0)))
        elif kind == "TerrainCollider":
            to = resolve(sf, c["m_TerrainData"])
            if to is None:
                stats["noterrain"] += 1; continue
            key = (to.assets_file.name, to.path_id)
            if key not in terrain_index:
                td = to.read_typetree()
                hm = td["m_Heightmap"]
                res = hm["m_Resolution"]
                sc = hm["m_Scale"]
                heights = np.asarray(hm["m_Heights"], dtype=np.int16).astype(np.uint16)
                holes = td.get("m_Heightmap", {}).get("m_Holes") or []
                terrain_index[key] = len(terrains)
                terrains.append((res, (sc["x"] * (res - 1), sc["y"], sc["z"] * (res - 1)), heights, np.asarray(holes, dtype=np.uint8)))
                stats[f"terrain res {res} holes {len(holes)} scale {sc}"] += 1
            sources.append((4, terrain_index[key], area, trs(M[:3, 3], (0, 0, 0, 1), (1, 1, 1)), (0, 0, 0)))
        stats[kind] += 1
    for go, size, center, area in vols:
        tid = trs_by_go.get(go)
        if tid is None or not act(tid) or not 0 <= area < 32:
            continue
        M = wm(tid) @ trs(center, (0, 0, 0, 1), (1, 1, 1))
        wx, wy, wz = (float(M[0, 3]), float(M[1, 3]), float(M[2, 3]))
        dropped = any(abs(wx - dx) <= 3 and abs(wz - dz) <= 3 for dx, dz in DROP) or (
            DROP_MIN > 0 and max(float(size[0]), float(size[2])) >= DROP_MIN)
        volume_list.append({"level": lv, "area": area, "center": [round(wx, 2), round(wy, 2), round(wz, 2)],
                            "size": [round(float(v), 2) for v in size],
                            "axes": [[round(float(M[r, c]), 4) for r in range(3)] for c in range(3)], "dropped": dropped})
        if dropped:
            stats[f"volume area {area} dropped"] += 1
            continue
        sources.append((5, -1, area, M, size))
        stats[f"volume area {area}"] += 1
    print(f"{lv}: {time.time() - t0:.0f}s sources {len(sources)} meshes {len(meshes)} {dict(stats)}", flush=True)
    del env

if VOLUMES_OUT:
    import json
    with open(VOLUMES_OUT, "w") as vf:
        json.dump(volume_list, vf, indent=0)

with open(out + ".bin", "wb") as f:
    f.write(struct.pack("<i", len(meshes)))
    for v, tri in meshes:
        f.write(struct.pack("<ii", len(v), len(tri))); f.write(v.tobytes()); f.write(tri.tobytes())
    f.write(struct.pack("<i", len(terrains)))
    for res, size, h, holes in terrains:
        f.write(struct.pack("<i3fi", res, *size, len(holes))); f.write(h.tobytes()); f.write(holes.tobytes())
    f.write(struct.pack("<i", len(sources)))
    for shape, ref, area, M, size in sources:
        f.write(struct.pack("<3i", shape, ref, area)); f.write(np.asarray(M, dtype=np.float32).T.tobytes()); f.write(struct.pack("<3f", *size))
print("wrote", out + ".bin", "tris", sum(len(t) for _, t in meshes) // 3, dict(stats))
