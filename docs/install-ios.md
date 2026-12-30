# HPEngine on iPhone and iPad

Back to [Installing](install.md). Controls, phone-only settings and known limits: [HPEngine on a phone](phones.md).

The iOS version is a **beta**. I have tested it on one iPhone (an iPhone 16 Pro Max); it has not been tried on other
iPhones or on an iPad by me. If something is wrong, [open an issue](https://github.com/artemnikonov/hpengine/issues).

## What you need

- An iPhone or iPad with iOS / iPadOS 16.0 or newer (see [what is known about other limits](phones.md#known-limits)).
- A computer, to sign and install the app and to copy the game over.
- Your own installed copy of one or more of the three PC games. HPEngine contains none of their files.
- Free space on the device for the game: about 0.5 GB for Harry Potter 1, 0.5 GB for Chamber of Secrets and 1 GB for
  Prisoner of Azkaban (my copies; editions and languages differ), plus the app and your saves.

## Getting the app onto the device

The release carries an **unsigned** `HPEngine-ios.ipa`. I have no paid Apple developer account for this project, it is
not in the App Store, and iOS does not run an unsigned app, so you sign it yourself. There are two ways.

**Sign the `.ipa` with your own Apple ID**, using a sideloading tool of your choice.

- With a free Apple ID the app stops opening after 7 days. Sign and install it again.
- With a paid developer account the signature lasts a year.
- Install the new copy over the old one; do not delete the app first. Deleting it deletes the game folders and saves
  inside it.
- iOS may ask you to switch on **Developer Mode** (Settings → Privacy & Security) before it opens the app.

The app can use two things that give it more memory (`increased-memory-limit` and `extended-virtual-addressing`, in
`hpengine/ios/HPEngine.entitlements`). The unsigned `.ipa` does not carry them, and a free Apple ID cannot have them.
The game starts without them, but loading a saved game may run out of memory: on an iPhone 15 Pro Max an earlier build
did. Building with Xcode under a paid account adds them.

**Or build it yourself** with Xcode on a Mac: see [Building from source, iOS](building.md#ios).

## Copying the game

Copy the **whole installed game folder** of each game you have, the one with `System` and `Maps` inside. On my copies
that is:

| name it on the device | game | folders inside | how the app recognises it |
|---|---|---|---|
| `hp1` | Harry Potter 1 | `Maps`, `Music`, `Sounds`, `System`, `Textures`, `Help`, `Save` | `System/HPBase.u` |
| `hp2` | Chamber of Secrets | `Maps`, `Music`, `Sounds`, `System`, `Textures`, `Help` | `System/hgame.u`, `System/Engine.dll`, `System/Startup.int` |
| `hp3` | Prisoner of Azkaban | `Animations`, `Languages`, `Maps`, `Movies`, `Music`, `Sounds`, `StaticMeshes`, `System`, `Textures`, `Help` | `System/hppoa.exe` |

For Harry Potter 1 and 2 keep the names `System` and `Maps` exactly, capital letter included.

The app appears as **HPEngine**. Open it once, so that its folder exists. Then use either of these:

- **Files:** put the folder into **On My iPhone → HPEngine** (or **On My iPad → HPEngine**), for example from a USB
  drive or a cloud folder, and name it `hp1`, `hp2` or `hp3`.
- **Finder:** connect the device by USB, select it, open the **Files** tab and drag the folder onto **HPEngine**.

## The start screen

The app opens on a screen with the three games. The selected game fills the screen; tap another game's card, or swipe,
to bring it forward. With a gamepad use the d-pad or LB / RB, and A to start.

- A game that was found says **Ready to play** and has a **Play** button.
- A game that was not found says which folder to copy and what to name it.
- A folder with the right name that is not that game, or is incomplete, is named together with what it lacks, for
  example `no directory Maps/`.

These two messages are in English only. Chamber of Secrets opens its own **New Game** / **Load Game** pages first, with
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

At most once a day the app asks GitHub whether there is a newer release with an iOS file, and shows **Version X is out**
with a **Release page** button. It does not update itself: download the new `.ipa` and install it over the old app.
**Options → About** has the switch to turn the check off.

## Saves and settings

The app keeps its own files **beside** the game folders, not inside them, so you can delete and replace a game folder
without losing saves.

| game | saves | settings and logs |
|---|---|---|
| Harry Potter 1 | `HP1Data/Save` | `HP1Data/HPEngineData` |
| Chamber of Secrets | `HP2Data/Save` | `HP2Data/HPEngineData` |
| Prisoner of Azkaban | `HP3Data/HPEngineData/Save` | `HP3Data/HPEngineData` |

You can copy them off the device with Files or Finder. Saves are in HPEngine's own format; saves of the original games
are not read. To bring Harry Potter 1 saves from HPEngine on a computer, copy the `.hp1sav` and `GameSaveInfo` files
into `HP1Data/Save`.

## Leaving a game

On iOS, **Exit** or **Quit** in a game closes the app. Open it again to play or to choose another game.
