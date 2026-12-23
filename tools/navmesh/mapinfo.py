"""Print a map's bake inputs from the SPT 5.0 game data: scene levels, NavMeshSurface volume and
layer mask, stock NavMeshData build settings.  usage: mapinfo.py <scene folder, e.g. shorline> <AI scene stem>"""
import struct
import sys

import UnityPy

import os
D = os.path.join(os.environ["SPT_ROOT"], "EscapeFromTarkov_Data") + "/"  # SPT_ROOT: the SPT 5.0 game folder
folder, ai = sys.argv[1].lower(), sys.argv[2].lower()
env = UnityPy.load(D + "globalgamemanagers")
scenes = next(o.read_typetree()["scenes"] for o in env.objects if o.type.name == "BuildSettings")
import os
skip = [x.lower() for x in os.environ.get("SKIP_SCENES", "").split(",") if x]
levels = [i for i, s in enumerate(scenes) if f"/locations/{folder}/" in s.lower() and "_sound" not in s.lower()
          and not any(s.lower().endswith(f"/{x}.unity") for x in skip)]
ai_level = next(i for i in levels if scenes[i].lower().endswith(f"/{ai}.unity"))
print(f"AILEVEL={ai_level}")
print("LEVELS=\"" + " ".join(f"level{i}" for i in levels) + "\"")
lv = f"level{ai_level}"
e = UnityPy.load(D + "globalgamemanagers.assets", D + lv, D + f"sharedassets{ai_level}.assets")
sf = next(f for k, f in e.files.items() if str(k).endswith(lv))
surfaces = []
for o in sf.objects.values():
    if o.type.name != "MonoBehaviour":
        continue
    try:
        if o.read(check_read=False).m_Script.read().m_ClassName != "NavMeshSurface":
            continue
    except Exception:
        continue
    raw = o.get_raw_data()
    agent, collect = struct.unpack_from("<2i", raw, 36)
    size = struct.unpack_from("<3f", raw, 44); center = struct.unpack_from("<3f", raw, 56)
    mask, use = struct.unpack_from("<Ii", raw, 68)
    surfaces.append((size[0] * size[2], agent, mask, center, size))
_, agent, mask, center, size = max(surfaces, key=lambda x: x[0])
print(f"# surfaces {len(surfaces)}, biggest agent {agent}")
print(f"MASK=0x{mask:08X} CENTER=\"{center[0]:.2f},{center[1]:.2f},{center[2]:.2f}\" SIZE=\"{size[0]:.2f},{size[1]:.2f},{size[2]:.2f}\"")
best = None
for k, f in e.files.items():
    if str(k).endswith(f"sharedassets{ai_level}.assets"):
        for o in f.objects.values():
            if o.type.name == "NavMeshData":
                t = o.read_typetree(); b = t["m_NavMeshBuildSettings"]
                if best is None or len(t["m_NavMeshTiles"]) > best:
                    best = len(t["m_NavMeshTiles"])
                    print(f"VOXEL={b['cellSize']:.3f}")
                    print(f"AGENT=\"{b['agentRadius']},{b['agentHeight']},{b['agentSlope']},{b['agentClimb']},{b['minRegionArea']}\"")
                print(f"# navmesh {t['m_Name']} tiles {len(t['m_NavMeshTiles'])} r {b['agentRadius']:.2f} h {b['agentHeight']:.2f} slope {b['agentSlope']} climb {b['agentClimb']:.2f} minRegion {b['minRegionArea']} tile {b['tileSize']}")
