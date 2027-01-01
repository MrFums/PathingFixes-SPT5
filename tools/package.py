"""Builds the release from a Release build: dist/PathingFixes-<version>-spt5/BepInEx/plugins/PathingFixes/ and
dist/PathingFixes-<version>-spt5.zip (the DLL, LICENSE, fills/, rooms/ and floors/; nothing else). The version comes from PathingFixes.csproj.

usage: python tools/package.py [--build] [--pre=2]     --build runs `dotnet build -c Release` first; --pre=2 names the
zip <version>-pre2. Every zip ends in -spt5."""
import os, re, shutil, subprocess, sys, zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.realpath(__file__)))
OUT = os.path.join(ROOT, "bin", "Release")

if "--build" in sys.argv[1:]:
    subprocess.run(["dotnet", "build", "-c", "Release", "-nologo"], cwd=ROOT, check=True)

csproj = open(os.path.join(ROOT, "PathingFixes.csproj"), encoding="utf-8").read()
version = re.search(r"<Version>([^<]+)</Version>", csproj).group(1).strip()

# what the plugin folder holds: the DLL plus every data file the loaders read
files = ["PathingFixes.dll"]
for sub in ("fills", "rooms", "floors"):
    src = os.path.join(ROOT, "assets", sub)
    names = sorted(os.listdir(src))
    built = os.path.join(OUT, sub)
    missing = [n for n in names if not os.path.isfile(os.path.join(built, n))]
    if missing:
        sys.exit(f"{sub}: {len(missing)} file(s) missing from the build output (e.g. {missing[0]}); build first")
    files += [f"{sub}/{n}" for n in names]
if not os.path.isfile(os.path.join(OUT, "PathingFixes.dll")):
    sys.exit("PathingFixes.dll missing from the build output; build first")

pre = next((a[6:] for a in sys.argv[1:] if a.startswith("--pre=")), "")
name = f"PathingFixes-{version}{'-pre' + pre if pre else ''}-spt5"
stage = os.path.join(ROOT, "dist", name)
plugin = os.path.join(stage, "BepInEx", "plugins", "PathingFixes")
shutil.rmtree(stage, ignore_errors=True)
for f in files:
    dst = os.path.join(plugin, f)
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    shutil.copyfile(os.path.join(OUT, f), dst)
shutil.copyfile(os.path.join(ROOT, "LICENSE"), os.path.join(plugin, "LICENSE"))
files.append("LICENSE")

zip_path = os.path.join(ROOT, "dist", name + ".zip")
if os.path.exists(zip_path):
    os.remove(zip_path)
with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for d in ("BepInEx/", "BepInEx/plugins/", "BepInEx/plugins/PathingFixes/",
              "BepInEx/plugins/PathingFixes/fills/", "BepInEx/plugins/PathingFixes/rooms/",
              "BepInEx/plugins/PathingFixes/floors/"):
        z.writestr(d, "")
    for f in files:
        z.write(os.path.join(plugin, f), "BepInEx/plugins/PathingFixes/" + f)

print(f"{name}: {len(files)} files, zip {os.path.getsize(zip_path) / 1048576:.1f} MB")
