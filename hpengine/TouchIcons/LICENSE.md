# Touch button icons — CC BY 3.0 (not GPL)

The files in this folder are art under their own licence, separate from the program's source code.

Button icons by Delapouite and Lorc from game-icons.net (https://game-icons.net), licensed under CC BY 3.0
(https://creativecommons.org/licenses/by/3.0/). Modified: recoloured, background removed, rasterised, outlined.

| file | icon | author | button |
|---|---|---|---|
| `jump-across.path` | jump-across | Delapouite | Jump |
| `fairy-wand.path` | fairy-wand | Lorc | Cast |
| `next-button.path` | next-button | Delapouite | Skip |
| `liberty-wing.path` | liberty-wing | Delapouite | Jump while flying (HP3) |
| `plain-arrow.path` | plain-arrow | Delapouite | the lesson's arrows (HP2), turned four ways |

Each `.path` file is the icon's outline (the `d` attribute of the white path of the 512 x 512 SVG; the black background
square is left out). `touch_icons.sdf.z` is made from these by `tools/touch_icons.py` (256 x 256 distance fields,
zlib-packed; `tools/touch_icons.py --check` compares the committed file with the script's output) and is embedded in the
program, which fills the shapes white and adds the dark rim (`hpengine/Input/TouchControls.cs`, `GlyphPixels`).
