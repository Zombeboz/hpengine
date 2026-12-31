# Where the twelve launcher pictures come from

The pictures in `public/images/` are 3840x2160 frames of HPEngine with the cut-scene's black bars cut off since
2026-12-31 (an eighth of the height at the top and at the bottom: 3840x1620, the older ones 1920x810; `wide/` was made
before that from the whole frames and was not made again), captured on
2026-12-30 on `assets/launcher-pictures-4k` and matched by eye and by difference picture against the earlier
1920x1080 ones (same camera, same actors, poses within a few frames). The contact sheet of that comparison is in the
author's archive, `launcher_pictures_4k_2026-12-30/`.

After replacing a picture in `public/images/`, run `python3 -I launcher/shots/make_shots.py` (`wide/` and
`wide/1920/`). It takes any 16:9 size: the bars are measured on the picture itself.

No picture has text in it (no subtitles, HUD or prompts; only lettering that is part of the world). Check every
new frame at full size.

## Common to all

```sh
export SDL_VIDEO_ALLOW_SCREENSAVER=1 HP1_SHOT_NO_TEXT=1   # and DOTNET_ROOT, where the .NET 11 SDK is not the system one
```

- `<root>` is a writable copy of the game's install (`cp -Rc`), never the install itself: HP1 US 1.53 (delete the
  self-referencing symlink in the copy), HP2 English (`cp -RLc`), HP3 US retail (its `Game Files` folder).
- `<scratch>` is a fresh empty directory for each run. No save is loaded.
- Tick numbers count fixed steps: 1/60 s for HP1 and HP2, 1/30 s for HP3.
- `HP1_SHOT_NO_TEXT=1` (HP1, HP2) leaves the HUD's and the subtitles' text out; commit a6b2110a.
- `HP3_SHOT_SKIP_SCREEN` (HP3) leaves the subtitle material out and keeps fades and flashes; commit 9da20a5e.
- The PNG is converted to JPEG with Pillow: `quality=90, progressive=True, optimize=True`.

## HP1 and HP2 by window script

```sh
# HP1
HPEngine --root <root> --map <map> --hp1-data <scratch> --hidden-game --null-audio --single-thread \
  --size 3840x2160 --window-script <script>
# HP2
HPEngine --root <root> --hp2-cmdline <map> --hp2-savedir <scratch>/Save --hidden-game --null-audio --single-thread \
  --size 3840x2160 --window-script <script>
```

The script (`<scratch>/Save` must exist):

```
<exec tick> exec <exec command>     # only where the table has one
<tick> shot <out.png>
<tick + 3> quit
```

| picture | map | exec (tick: command) | tick |
|---|---|---|---|
| great-staircase-hall | Lev3_Intro | none | 1017 |
| norbert-charlie-moon | Lev4_Sneak | 60: `trigger CutScene17` | 1349 |
| mirror-of-erised | Lev5_Final | 60: `trigger CutScene15` | 1715 |
| hp2-lockhart-corridor | Adv11aCorridor | none | 660 |
| hp2-great-hall-students | GreatHall_G | none | 2701 |
| hp2-tom-riddle | Adv12Chamber | 60: `bump CutScene1` | 1350 |
| hp2-dueling-club | Duel01 | 90: `trigger CutScene0` | 2321 |

In `great-staircase-hall` the helmets of the suits of armour are turned a little differently from the earlier file
at this tick (the closest of ticks 940..1119).

## library (HP1): a placed camera

```sh
HPEngine --root <root> --map Lev5_fluffy --hp1-data <scratch> --hidden-game --null-audio --single-thread \
  --size 3840x2160 --warm 1650 --dt 0.016666666666666666 --cam -2963,1252,140,-5,-60 --shot <out.png>
```

`--cam` is x,y,z,pitch,yaw (degrees): the view was solved from the earlier picture, it is not a camera of one of the
game's cut-scenes. The PNG's letterbox bars are transparent: composite it onto black before saving.

## HP3

```sh
HP3_SHOT_SKIP_SCREEN='FinalBlend(0,4,127)' \
HPEngine --root <root> --map <map> --hidden-game --null-audio \
  --hp3-savedir <scratch>/save --hp3-data <scratch>/data --size 3840x2160 \
  --hp3-ticks <tick+2> [--hp3-trigger <trigger>] --hp3-shot-at <tick>:<out.png>
```

| picture | map | trigger | tick |
|---|---|---|---|
| hp3-hagrid-buckbeak | HP3_COMC | none (level start) | 720 |
| hp3-express-viaduct | HP3_Adv1Express | none (level start) | 545 |
| hp3-boggart-dementor | HP3_Adv2ExpPatronum | `30:KWCutScene1` | 450 |
| hp3-castle-facade | HP3_GroundsDada | none (level start) | 210 |

No SmoothMotion or improvement switch is passed (fresh data folder).

The README header `public/images/hpengine-banner.jpg` (3840x1920) is composed from `mirror-of-erised`, `hp2-dueling-club` and `hp3-express-viaduct` by `python3 -I tools/readme_banner.py` (macOS: it uses the system font Copperplate).

## Behind the touch controls editor (launcher/shots/editor)

Eight frames of the game a control set is used in, Harry on the screen. The broom, duel, lesson and HP3 frames are the
play camera's; HP1's and HP2's on foot are a placed camera on a standing Harry (author 2026-12-31: the play camera only
shows his back): `--warm <tick> --dt 0.016666666666666666 --cam <camera> --probe-settle 2 --shot <out.png>` instead of
a window script, as "library" above. Common switches as
above (`--hidden-game --null-audio`, `SDL_VIDEO_ALLOW_SCREENSAVER=1`, `HP1_SHOT_NO_TEXT=1` or `HP3_SHOT_SKIP_SCREEN`),
`--size 3840x2160`, a fresh `<scratch>`, no save. HP2 here is the English install, HP3 the US retail.

| picture | game, map | script line (tick: verb) or switches | tick |
|---|---|---|---|
| hp1_foot | HP1, Lev_Tut1 | `--cam -781.3,-1207.6,-286.5,4.30,-9.71` | 3750 |
| hp1_broom | HP1, Lev2_Quid1 | none | 4470 |
| hp2_foot | HP2, Ch4Spongify | `--cam -1947.2,45.2,-206.5,5.19,-156.21` | 2400 |
| hp2_broom | HP2, Quidditch | none | 2850 |
| hp2_duel | HP2, Duel01 | `90 exec trigger CutScene0` | 1950 |
| hp2_lesson | HP2, Grandstaircase_hub | `40 exec trigger SpellLessonTrigger0` | 1700 |
| hp3_foot | HP3, HP3_DarkTower (it travels to the entrance hall by itself) | none | 3550 |
| hp3_flight | HP3, HP3_COMC | `--hp3-key 1800:Space:8 --hp3-key 1860:Space:8` (Buckbeak takes off) | 2010 |

Then `python3 -I launcher/shots/make_editor_shots.py <folder>` with the frames named `<picture>.png` in `<folder>`: it cuts
the game's HUD off (the parts it keeps are in the script) and writes the 1920x1080 JPEGs. No frame has text in it; check
each at full size.
