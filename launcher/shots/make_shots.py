#!/usr/bin/env python3
# The launchers' game shots: each tab's set from public/images with only the letterbox bars cut off, at full width, as
# wide/<game>-<name>.jpg (both desktop launchers: make_launcher.sh, launcher/Desktop/HPEngineLauncher.csproj; tablets), and
# at 1920 pixels of width as wide/1920/<game>-<name>.jpg (phones: hpengine/MobileShell.cs). Where each picture stands in the
# window is Shots.PansOf (launcher/Desktop/Tr.cs). Run again after a picture in public/images changes.
import os, sys
from PIL import Image

SETS = {
    "hp1": ["mirror-of-erised", "library", "great-staircase-hall", "norbert-charlie-moon"],
    "hp2": ["hp2-dueling-club", "hp2-tom-riddle", "hp2-lockhart-corridor", "hp2-great-hall-students"],
    "hp3": ["hp3-hagrid-buckbeak", "hp3-express-viaduct", "hp3-boggart-dementor", "hp3-castle-facade"],
}
here = os.path.dirname(os.path.abspath(__file__))
os.makedirs(os.path.join(here, "wide", "1920"), exist_ok=True)
src = os.path.join(here, "..", "..", "public", "images")

def bars(im):
    # rows at the top and bottom whose brightest pixel is near black: the letterbox
    g = im.convert("L"); w, h = g.size
    dark = lambda y: max(g.crop((0, y, w, y + 1)).getdata()) < 12
    top = 0
    while top < h // 3 and dark(top): top += 1
    bot = h
    while bot > h - h // 3 and dark(bot - 1): bot -= 1
    return top, bot

for game, names in SETS.items():
    for n in names:
        im = Image.open(os.path.join(src, n + ".jpg")).convert("RGB")
        top, bot = bars(im)
        name = n if n.startswith(game) else f"{game}-{n}"
        wide = im.crop((0, top, im.width, bot))
        wide.save(os.path.join(here, "wide", name + ".jpg"), quality=86, optimize=True, progressive=True)
        # wide/1920: the same frame at 1920 pixels of width, the set for phones (author 2026-12-30)
        wide.resize((1920, round(wide.height * 1920 / wide.width)), Image.LANCZOS).save(
            os.path.join(here, "wide", "1920", name + ".jpg"), quality=86, optimize=True, progressive=True)
        print(name, wide.size, f"bars {top}/{im.height - bot}")
