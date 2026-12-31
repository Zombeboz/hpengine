# HPEngine on Android

Back to [Installing](install.md). Controls, phone-only settings and known limits: [HPEngine on a phone](phones.md).

The Android version is a **beta**. **I test it only in the Android emulator, not on a real phone or tablet;**
players run it on real devices. Speed, graphics drivers, memory limits and audio there are known only from their
reports. If something is wrong,
[open an issue](https://github.com/artemnikonov/hpengine/issues).

## What you need

- A phone or tablet with a **64-bit ARM processor** (`arm64-v8a`), **Android 7.0** or newer, and a **Vulkan** driver.
  A 32-bit device, for example a Nexus 5, cannot install the app.
- Your own installed copy of one or more of the three PC games. HPEngine contains none of their files.
- A way to get the game folder onto the device: a USB cable to a computer, a USB drive or a memory card.
- Free space: about 0.5 GB for Harry Potter 1, 0.5 GB for Chamber of Secrets and 1 GB for Prisoner of Azkaban (my
  copies; editions and languages differ). Importing makes a second copy, so while the folder you copied over is still on
  the device you need twice that.

## Installing the app

1. Download `HPEngine-android.apk` from [Releases](https://github.com/artemnikonov/hpengine/releases) on the device.
2. Open it. Android asks you to allow installing apps from the program you opened it with (the browser or the file
   manager); allow it, then confirm the install.

The app appears as **HPEngine**. Releases are signed with one permanent key, so a new version installs over the old
one and keeps your games and saves. A copy you build yourself is signed with your own key: going between it and a
release means uninstalling first, which deletes the saves.

To build it yourself, see [Building from source, Android](building.md#android).

## Getting the game in

Copy the **whole installed game folder**, the one with `System` and `Maps` inside, with everything in it:

| game | folder name in the app | how the app recognises it |
|---|---|---|
| Harry Potter 1 | `hp1` | `System/HPBase.u` |
| Chamber of Secrets | `hp2` | `System/hgame.u`, `System/Engine.dll`, `System/Startup.int` |
| Prisoner of Azkaban | `hp3` | `System/hppoa.exe` |

For Harry Potter 1 and 2 keep the names `System` and `Maps` exactly, capital letter included.

**Import it (the usual way).** Put the game folder anywhere on the device or on a memory card. In the app, bring the
game to the front and tap **Choose folder…**, then pick that folder in the system's folder picker. The app checks that it
is the right game, copies it into its own storage (a progress bar and **Cancel** are shown) and names it for you. A wrong
folder is refused, with the reason, before the rest is copied. A cancelled or interrupted import leaves no half game.
The app asks for no storage permission. Afterwards you can delete the folder you imported from.

**Or copy it from a computer over USB** into `Android/data/org.hpengine.android/files/` and name it `hp1`, `hp2` or
`hp3`. The app uses it where it is, if it has not imported that game. Open the app once first, so that the folder exists.

Neither way has been tried on a real device. An imported game cannot be replaced or removed from inside the app. To remove it, clear the app's storage in the
system's settings, which also deletes your saves.

## The start screen

The app opens on a screen with the three games. Tap a game's card, or swipe, to bring it forward; with a gamepad use the
d-pad or LB / RB, and A.

- A game that was found says **Ready to play** and has a **Play** button.
- A missing game has **Choose folder…**. If a folder is there but is not that game, or is incomplete, the screen names
  what it lacks.

The import messages are in English only. Chamber of Secrets opens its own **New Game** / **Load Game** pages first, with
six save slots.

One button, **Options** (top right; Start on a gamepad), holds everything else:

| under | row | what it does |
|---|---|---|
| This game | **Language** | the game's language; shown only when your copy has more than one |
| This game | **Mods** | Harry Potter 1 and 2: see [Mods](phones.md#mods) |
| This game | **Share log** | the log of the game's last run, through the system's share sheet |
| HPEngine | **Touch controls** | the [layout editor](phones.md#moving-the-buttons) |
| HPEngine | **About** | version, licences, source code, the check for updates |

## Updates

At most once a day the app asks GitHub whether there is a newer release with an Android file, and shows **Version X is
out** with a **Release page** button. It does not update itself: download the new `.apk` and install it over the old
app. **Options → About** has the switch to turn the check off.

## Saves and settings

Saves and settings are in the app's own storage, which other apps and a computer cannot read:

| game | saves | settings and logs |
|---|---|---|
| Harry Potter 1 | `HP1Data/Save` | `HP1Data/HPEngineData` |
| Chamber of Secrets | `HP2Data/Save` | `HP2Data/HPEngineData` |
| Prisoner of Azkaban | `HP3Data/HPEngineData/Save` | `HP3Data/HPEngineData` |

**Uninstalling the app or clearing its storage deletes them.** Copy them out first: **Options → Saved games → Export
saves…** on the start screen writes the saved games of the game on the screen into one `.zip`, wherever you choose in the
system's file window (no storage permission is asked). Do not count on Android's cloud backup: it stops at 25 MB per app,
far less than an imported game. Saves of the original games are not read.

**Import saves…** on the same page reads such a `.zip` back and asks before it replaces saved games (in Chamber of
Secrets a slot is replaced as a whole). Only HPEngine's save files are taken from it; anything else in it is left alone.

**Between a computer and the phone.** The save files are the same. The `.zip` unpacks straight into the save folder of
HPEngine on a computer: for Harry Potter 1 the `Save` folder of the game, for the other two `HP2Data/Save` and
`HP3Data/HPEngineData/Save`. The other way, make a `.zip` of what is in that folder and import it. Keep the same game
edition on both: a save names the game's maps and classes. Saves made with mods need the same mods.

This has been tried in the emulator only, and not with a save played on one and continued on the other.

## Back and leaving a game

The system's **Back** acts as Escape: it goes back in menus, skips a cut-scene and opens the in-game menu. **Exit** or
**Quit** in a game brings you back to the start screen (the app restarts itself, which takes a moment).
