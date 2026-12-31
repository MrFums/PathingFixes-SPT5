"""Navmesh for blackout Labs (laboratory_dark), which ships without one: the game's own navmesh of normal Labs, tiles
unchanged, in a bundle Pathing Fixes can load. Writes laboratory_dark-navmesh.bundle and .json.
usage: labsdark.py <normal Labs' sharedassets> <any navmesh bundle made by the bake, as the container> <out dir>"""
import sys, os, json, random, struct
sys.path.insert(0, os.path.dirname(os.path.realpath(__file__)))
import UnityPy, comp

stock_file, container, out = sys.argv[1:4]
st = max((o.read_typetree() for o in UnityPy.load(stock_file).objects if o.type.name == "NavMeshData"), key=lambda t: len(t["m_NavMeshTiles"]))
env = UnityPy.load(container)
obj = next(o for o in env.objects if o.type.name == "NavMeshData")
t = dict(obj.read_typetree())
for f in ("m_NavMeshTiles", "m_OffMeshLinks", "m_Heightmaps", "m_NavMeshBuildSettings", "m_SourceBounds", "m_AgentTypeID", "m_Position", "m_Rotation"):
    if f in t and f in st:
        t[f] = st[f]
t["m_Name"] = "PathingFixes laboratory_dark"
obj.save_typetree(t)
name = os.path.join(out, "laboratory_dark-navmesh")
open(name + ".bundle", "wb").write(env.file.save(packer="lz4"))

B = [bytes(x["m_MeshData"]) for x in st["m_NavMeshTiles"]]
back = next(o for o in UnityPy.load(name + ".bundle").objects if o.type.name == "NavMeshData").read_typetree()
assert [bytes(x["m_MeshData"]) for x in back["m_NavMeshTiles"]] == B, "tiles changed"
comp.analyse(B)
c = comp.LAST[0]; main = max(c, key=c.get)
level = [p for g, p in enumerate(comp.POLYPTS) if len(p) > 2 and comp.FIND(g) == main and max(q[1] for q in p) - min(q[1] for q in p) < .3
         and max(q[0] for q in p) - min(q[0] for q in p) < 4 and max(q[2] for q in p) - min(q[2] for q in p) < 4]
pts = [[round(sum(q[i] for q in p) / len(p), 2) for i in range(3)] for p in random.Random(1).sample(level, 32)]
json.dump({"map": "laboratory_dark", "stockName": st["m_Name"], "agentTypeID": st["m_NavMeshBuildSettings"]["agentTypeID"], "stockPoints": pts, "fillPoints": []}, open(name + ".json", "w"), indent=1)
print(len(B), "tiles,", os.path.getsize(name + ".bundle"), "bytes, main piece %.0f m2" % c[main])
