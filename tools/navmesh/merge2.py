"""Stock navmesh + patches, component aware: swap in a rebaked tile only where the rebake's main walkable
component (the play area, not flat junk planes) covers more of that tile than stock's main component does.

Doorways listed in doorways.json (padlocked doors: stock has no floor through most of them, the rebake does) take the
rebaked tile in clean5 whatever the gain, so the shipped mesh paths through them.

usage: merge2.py <stock sharedassets> <rebaked bundle> <out dir> <map> [variant prefix]"""
import glob
import json
import os
import shutil
import struct
import sys

import UnityPy

import comp
import tilestrip

stock_file, rebake_file, out_dir, map_name = sys.argv[1:5]
prefix = sys.argv[5] if len(sys.argv) > 5 else "n"


def main_tiles(tiles):
    comp.analyse(tiles)
    c, t, ys = comp.LAST
    # play area: largest component that is not a flat plane (junk kill/sky planes are perfectly flat)
    k = max((k for k in c if max(ys[k]) - min(ys[k]) > 2.0), key=lambda k: c[k])
    # poly indices of the main component, per tile index
    keep, base = [], 0
    for b in tiles:
        npoly = struct.unpack_from("<i", b, 20)[0]
        if npoly <= 0:
            keep.append([]); continue
        keep.append([p for p in range(npoly) if comp.FIND(base + p) == k])
        base += npoly
    return c[k], dict(comp.TILEAREA[k]), keep


def xy(b):
    return struct.unpack_from("<2i", b, 8)


st = max((o.read_typetree() for o in UnityPy.load(stock_file).objects if o.type.name == "NavMeshData"), key=lambda t: len(t["m_NavMeshTiles"]))
renv = UnityPy.load(rebake_file)
robj = next(o for o in renv.objects if o.type.name == "NavMeshData")
rt = robj.read_typetree()
S, R = st["m_NavMeshTiles"], rt["m_NavMeshTiles"]
SB = [bytes(t["m_MeshData"]) for t in S]
RB = [bytes(t["m_MeshData"]) for t in R]
smain, sm, _ = main_tiles(SB)
rmain, rm, rkeep = main_tiles(RB)
print(f"main component: stock {smain:.0f} m2, rebake {rmain:.0f} m2")
SX, RX = {}, {}
for t, b in zip(S, SB):
    SX.setdefault(xy(b), []).append(t)
for i, (t, b) in enumerate(zip(R, RB)):
    RX.setdefault(xy(b), []).append((t, b))
# the same rebaked tiles with every polygon outside the main component removed (no islands come along)
RC = {}
for i, (t, b) in enumerate(zip(R, RB)):
    if rkeep[i]:
        t2 = dict(t); t2["m_MeshData"] = list(tilestrip.strip(b, rkeep[i]))
        RC.setdefault(xy(b), []).append(t2)

reports = os.path.join(os.environ["SPT_ROOT"], "BepInEx", "RaidTest", "reports")
holes = []
rmap = os.environ.get("REPORT_MAP", map_name)
for f in set(glob.glob(os.path.join(reports, f"navreach-{rmap}-2026*.json"))):
    holes += [m["pos"] for m in json.load(open(f))["misses"] if m.get("result") == "no-mesh" and -500 < m["pos"][1] < 500]
loot = set()
for k, v in RX.items():
    b = v[0][1]
    bmin = struct.unpack_from("<3f", b, 44); bmax = struct.unpack_from("<3f", b, 56)
    if any(bmin[0] <= p[0] < bmax[0] and bmin[2] <= p[2] < bmax[2] for p in holes):
        loot.add(k)

gain = {k: rm.get(k, 0) - sm.get(k, 0) for k in RX}
# tiles at listed doorways (each door centre and 2 m round it, so a doorway on a tile edge takes both tiles)
doors = json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "doorways.json"))).get(map_name, {})
doors = {k: v for k, v in doors.items() if k != "_comment"}
forced = set()
for x, z in doors.values():
    for dx in (-2, 0, 2):
        for dz in (-2, 0, 2):
            for k, v in RX.items():
                b = v[0][1]
                bmin = struct.unpack_from("<3f", b, 44); bmax = struct.unpack_from("<3f", b, 56)
                # never where the rebake has less main floor than stock (it would cut the stock floor round the door)
                if bmin[0] <= x + dx < bmax[0] and bmin[2] <= z + dz < bmax[2] and k in RC and gain[k] >= 0:
                    forced.add(k)
if doors:
    print(f"doorways: {len(doors)} listed, {len(forced)} tile(s) forced to the rebake in clean5")
rules = {
    "": set(),  # stock clone: the main bundle, the control every variant is compared against
    f"{prefix}_main5": {k for k in RX if gain[k] >= 5},
    f"{prefix}_main1": {k for k in RX if gain[k] >= 1},
    f"{prefix}_loot": {k for k in loot if gain[k] > 0},
    f"{prefix}_clean5": {k for k in RX if gain[k] >= 5} | forced,
}
os.makedirs(out_dir, exist_ok=True)
for name, keys in rules.items():
    if name.endswith("clean5"):
        tiles = [t for k, v in SX.items() if k not in keys for t in v] + [t for k in keys for t in RC.get(k, [])]
    else:
        tiles = [t for k, v in SX.items() if k not in keys for t in v] + [t for k in keys for t, _ in RX[k]]
    t = dict(rt)
    t["m_NavMeshTiles"] = tiles
    t["m_OffMeshLinks"] = st.get("m_OffMeshLinks", [])
    t["m_Heightmaps"] = st.get("m_Heightmaps", [])
    t["m_NavMeshBuildSettings"] = st["m_NavMeshBuildSettings"]
    t["m_SourceBounds"] = st["m_SourceBounds"]
    t["m_AgentTypeID"] = st["m_AgentTypeID"]
    t["m_Position"] = st["m_Position"]; t["m_Rotation"] = st["m_Rotation"]
    robj.save_typetree(t)
    fn = os.path.join(out_dir, f"{map_name}-navmesh.{name}.bundle" if name else f"{map_name}-navmesh.bundle")
    with open(fn, "wb") as f:
        f.write(renv.file.save(packer="lz4"))
    print(f"{os.path.basename(fn)}: {len(keys)} tiles, main-component gain +{sum(gain[k] for k in keys):.0f} m2")
shutil.copy(rebake_file, os.path.join(out_dir, f"{map_name}-navmesh.{prefix}_full.bundle"))
