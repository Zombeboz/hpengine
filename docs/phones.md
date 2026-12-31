# HPEngine on a phone: controls, settings, limits

Installing: [iPhone and iPad](install-ios.md), [Android](install-android.md). Both are a **beta**. None of this exists
in the 2001 to 2004 games; it is all **not original**.

## Touch controls

The on-screen controls act as a gamepad. The stick and the action buttons are shown only while you control the
character; in cut-scenes, menus, pauses and loading screens they are gone.

| where | what it does |
|---|---|
| left part of the screen | drag to move; the stick appears under your finger and follows it |
| right part of the screen | drag to turn the camera |
| the arc with an arrow head (bottom right) | jump. A drag that starts on it also turns the camera |
| the wand, beside it | cast; hold to charge. A drag that starts on it keeps casting and aims |
| the book, top right | menu |
| below the menu button | **Skip**, shown only when there is something to skip |

The controls are dark glass in a metal ring, in the colours of each game on the start screen: gold for Harry Potter 1,
bronze for Chamber of Secrets, silver for Prisoner of Azkaban. A pressed button lights up.

In a menu, tap what you want to click; drag to move a slider.
A menu that has its own way out (a back arrow, **Resume**, **Exit**, yes / no) shows no menu button; it stays on the few
screens only the Escape key leaves, such as the credits.

**Trackpad pointer.** Set **Pointer** to **Trackpad** (**Options → Touch controls → Settings**, the same for all three
games) and a finger no longer puts the menu pointer under itself: dragging moves the pointer from where it stands, and a
short tap clicks where the pointer is, wherever you tap. A second finger does nothing. A slider cannot be dragged this
way on a phone, only tapped. The spell lesson is the same with either setting.

**Skip** appears for a cut-scene in Chamber of Secrets and in Prisoner of Azkaban (not every cut-scene can be skipped),
for a story-book page in Harry Potter 1, and in Prisoner of Azkaban to leave a creature you are playing. Harry Potter 1
has no way to skip a cut-scene, as in the original.

Prisoner of Azkaban's logo films at the start show no controls; a tap anywhere skips one.

Leaving a creature with Skip has not been tried in play.

**On the broom** (Harry Potter 1 and Chamber of Secrets) the two buttons change: two chevrons pointing right are
**boost** (and the broom's action, such as catching the Snitch), in jump's place; two pointing left are **brake**, in
cast's.

**Flying in Prisoner of Azkaban** (Buckbeak, the Draconifors dragon): jump's button shows a wing and flaps (hold it to
keep flapping), and the movement stick's left and right turn. On Buckbeak there is no cast button; on the dragon it
breathes fire.

**Duelling** (Chamber of Secrets): three buttons replace jump and cast, one for each spell, showing the game's own
pictures: Rictusempra, Mimblewimble and Expelliarmus, the shield. Tap to cast, hold to charge, lift to fire. The shield
is one tap.

**Spell lessons:** in Harry Potter 1 touch anywhere and drag: the wand follows your finger. In Chamber of Secrets the
lesson asks for directions: four arrow buttons take the stick's place while it listens, and only they and Menu are shown.
Tap the arrow as the wand passes it, as you would the arrow keys. Until you move them the arrows stand where
the stick stands, with the stick's size and opacity; the editor's **Lesson** set moves and sizes them as one cross.

There is no touch button for these:

- the map (open it from the menu);
- drinking Wiggenweld potion by hand in Chamber of Secrets (the game drinks one by itself by default);
- **Use** and walking in Prisoner of Azkaban.

### Reset Settings

**Options → Reset Settings…** on the start screen, as in the launcher on a computer: the video, sound and control settings
of the game on the screen go back to the game's defaults, after a question. Saved games and mods are kept, and so is the
layout of the on-screen controls (the editor has its own **Reset**). The old settings files are moved to
`HPEngineData/settings-backup` in the game's data folder.

### Moving the buttons

**Options → Touch controls** on the start screen opens the editor, on iOS and Android.

- Drag a control to move it.
- Tap a control to set its size and opacity; for the stick also whether it stays **In place** or appears **Under the
  finger**.
- At the bottom choose what you are arranging: **On foot**, **On the broom** or, for Chamber of Secrets, **Duel**
  and **Lesson** (Prisoner of Azkaban has **On foot** and **In flight**).
  Prisoner of Azkaban has one set only.
- **Settings** has camera speed, **Right-handed** / **Left-handed**, the stick, **Pointer** (**Under the finger** or
  **Trackpad**, see above) and **Reset**. Left-handed mirrors the
  stick and the action buttons; Menu and Skip stay at the top right.
- **Done** leaves the editor. The layout is saved.
- With a gamepad or a keyboard: move with the directions, A to open or press, B or Escape to go back, LB / RB to change
  between the sets.

## Gamepad and keyboard

A gamepad works as on a computer: see [Controls and settings](settings.md). While one is connected the on-screen
controls are hidden until you touch the screen.

With a physical keyboard the keys are the computer's defaults, and the last input wins: press a key while playing and the
on-screen controls go away; touch the screen while playing and they come back, and that touch already acts on whatever
is under it. While they are away, touch still taps menus and draws the Harry Potter 1 spell lesson, and the menu button
is hidden too: use Escape. A mouse or trackpad does the same: move it or press its button while playing and the controls
go away.

Neither rule has been tried on a device.

## Settings that exist only on phones

Both are in each game's own **Options**. Neither changes anything in the game itself.

**Image Quality: High / Medium / Low** (in place of Resolution; default High). It sets the resolution of the 3D world
only: the full screen, three quarters or half of it in each direction. Menus and text are always drawn at full
resolution. Lower it if the game is slow or the device gets hot.

**Frame Rate: 30 / 60 / 120.** How often a picture is shown; the game's logic runs at the same speed at every value.
Only rates your display can show evenly are offered (a 60 Hz screen has 30 and 60). There is no automatic switching.
In Harry Potter 1 it takes the place of Display Mode.

| game | default |
|---|---|
| Harry Potter 1 | 120 |
| Chamber of Secrets | 120 |
| Prisoner of Azkaban | 60 |

On a display without 120 Hz you get 60. A display that offers no 60 Hz (only 90 Hz, for instance) has no such row, and
neither has a game with `SmoothMotion=False` in its settings file.

The switch to 30 or 60 has not been confirmed on a device.

**Leaving a game:** iOS closes the app; Android returns to the start screen.

## Mods

Harry Potter 1 and 2: **Options → Mods** lists the mods, switches them on and off, orders them (a higher number wins)
and removes them. **Add .zip…** and **Add Folder…** take a mod through the system's file picker; unpack `.7z` and `.rar`
first, and a mod's installer (`.exe`) is never run. Harry Potter 1 has a **Start map** choice while an enabled mod adds
maps. Mods are experimental; see [Mods](mods.md). The scripts of a [Lua mod](lua.md) do not run on phones and tablets; its
other files are used.

## Saved games

On Android **Options → Saved games** on the start screen exports the saves of the game on the screen into a `.zip` and
imports one back; see [Android](install-android.md#saves-and-settings). On iOS the save folders are in the Files app:
see [iPhone and iPad](install-ios.md#saves-and-settings).

## Not done yet

- Removing or replacing an imported game from inside the app.

## Known limits

- A beta on both systems. On iOS I have tested one iPhone (16 Pro Max); I have not seen the iPad arrangement of the
  start screen on an iPad.
- Android has been run only in the emulator. Switching to another app while a level loads ended the game in some runs
  there; I added a fix but could not reproduce the fault on demand. In a later round of 40 tries in the emulator across the
  three games, 24 of them with the app already paused before the load ended, the game survived every time. It may still
  happen on a real device.
- The system can close a game in the background to free memory. Only what you saved survives.
- The games need a lot of memory. I have no minimum device to quote: devices with less memory than my iPhone 16 Pro Max
  may close the app, most likely in Prisoner of Azkaban.
- Rounded screen corners cut off parts of the games' own on-screen display, for example the health bar of Harry Potter 1.
  This stays; only Chamber of Secrets' health bar is moved clear of the corner.
- In Chamber of Secrets' Quidditch the menu button lies on a house crest.
- Prisoner of Azkaban at 120 frames a second is more than my iPhone 16 Pro Max can draw in time: it gets hot and dims the
  screen. That is why its default is 60.
- Few levels have been played on a phone. Whether something in a game can only be done with a button that touch does not
  have is not settled; a gamepad has all of them.
