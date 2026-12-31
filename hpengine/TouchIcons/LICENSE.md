# Touch button glyphs — the project's own art

The glyphs of the on-screen controls are the project's own art, generated for the author (2026-12-31). No third-party
icons are in this folder.

| file | picture | button |
|---|---|---|
| `jump.png` | an arc with an arrow head | Jump |
| `wand.png` | a wand with a star, redrawn as plain geometry (a straight tapered shaft, an eight-ray star) after the set's own | Cast |
| `book.png` | an open book | Menu |
| `speed-up.png` | two chevrons right | Boost (on the broom) |
| `slow-down.png` | two chevrons left | Brake (on the broom) |
| `skip.png` | a triangle and a bar | Skip |
| `wing.png` | a wing | Jump while flying (HP3) |
| `arrow-up.png` | an arrow | the lesson's arrows (HP2), turned four ways |
| `duel-1.png`, `duel-2.png`, `duel-3.png` | the digits 1, 2, 3 | a duel's spell button without its spell's picture (HP2) |

Each `.png` is a greyscale mask, the source's shape reduced to 256 pixels. `touch_icons.sdf.z` is made from them by
`tools/touch_icons.py` (256 x 256 distance fields, zlib-packed; `tools/touch_icons.py --check` compares the committed
file with the script's output) and is embedded in the program, which fills the shapes
(`hpengine/Input/TouchControls.cs`, `GlyphPixels`).
