#!/usr/bin/env python3
# The pictures behind the phones' touch controls editor (hpengine/TouchEditor.cs, author 2026-12-30): launcher/shots/
# editor/<game>_<set>.jpg, 1920x1080, from the 3840x2160 frames of RECIPES.md ("Behind the touch controls editor").
# Part of a frame is cut off where the game's HUD is; what stays is never under 1920 pixels of width.
#
#   python3 -I launcher/shots/make_editor_shots.py <folder with <game>_<set>.png>
# A picture whose frame is not in the folder is left as it is.
import os, sys
from PIL import Image

# name: the part of the frame that is kept, as fractions (left, top, right, bottom); 16:9, so right-left == bottom-top
KEEP = {
    "hp1_foot": (.10, .12, .94, .96), "hp1_broom": (.09, .06, .91, .88),
    "hp2_foot": (.09, .18, .91, 1.0), "hp2_broom": (.16, .14, .84, .82), "hp2_duel": (.16, .06, 1.0, .90), "hp2_lesson": (0, 0, 1, 1),
    "hp3_foot": (.25, .27, .81, .83), "hp3_flight": (.11, .22, .89, 1.0),
}
here = os.path.dirname(os.path.abspath(__file__))
os.makedirs(os.path.join(here, "editor"), exist_ok=True)
for name, (l, t, r, b) in KEEP.items():
    if not os.path.exists(os.path.join(sys.argv[1], name + ".png")): print(name, "no frame: kept"); continue
    frame = Image.open(os.path.join(sys.argv[1], name + ".png")).convert("RGBA")
    w, h = frame.size
    black = Image.new("RGB", frame.size)
    black.paste(frame, (0, 0), frame)   # a letterbox bar of a frame is transparent
    part = black.crop((round(l * w), round(t * h), round(r * w), round(b * h)))
    if part.width < 1920: sys.exit(f"{name}: {part.width} pixels of width kept, under 1920")
    part.resize((1920, 1080), Image.LANCZOS).save(os.path.join(here, "editor", name + ".jpg"), quality=86, optimize=True, progressive=True)
    print(name, part.size)
