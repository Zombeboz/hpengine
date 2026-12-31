# Lua mods

Back to the [README](../README.md).

Reference for mods written in Lua for Harry Potter and the Chamber of Secrets (HP2). A Lua mod is a folder that
contains `main.lua`. Lua mods run on Windows, Linux and macOS. On phones and tablets the scripts are left out; a mod's game files
are still used there.

[Installing a mod](#installing-a-mod) · [Files](#files) · [Events](#events) · [Timers](#timers) · [Objects](#objects) · [Actor](#actor) ·
[Hooks](#hooks) · [Saved data](#saved-data) · [Network](#network) · [Utilities](#utilities) · [Console](#console) · [Limits](#limits) ·
[Example mods](#example-mods)

## Installing a mod

1. In the launcher, open the Harry Potter 2 tab and its Mods page, press Add Folder… and choose the folder of the mod. Add Mod… takes
   a `.zip`, `.7z` or `.rar` of it.
2. Switch the mod on and start the game.

Without the launcher, copy the folder to `<HP2 game folder>/Mods/<mod>/` and name it in `Mods.ini`
(see [Where things are](install.md#where-things-are)):

```ini
[Mods]
Enabled=ExtraBeans
```

Mods start in the order of this list. For tests, the argument `--lua <folder>` of HPEngine starts the mod in that folder without
`Mods.ini`. It can be given more than once.

The log has a line `[lua] mods:` with the mods that were found. All lines about Lua begin with `[lua]`. In the launcher,
Settings → Files → Open Logs Folder opens the folder of the log. The launcher marks a Lua mod with "runs scripts", and says when a mod is for another game.

## Files

| File | Content |
|---|---|
| `main.lua` | Runs once when the game starts, before the first level, and again on each reload. |
| `mod.ini` | Optional. Describes the mod. |
| Other `.lua` files | Run when `main.lua` calls `require`. |
| Game files (`System/`, `Maps/`, `Textures/` and so on) | Optional. Used as in any other [mod](mods.md). |

Files are read as UTF-8. The folder name identifies the mod in `Mods.ini`, in `Requires`, in saves and in the console.

### mod.ini

```ini
[Mod]
Name=Extra Beans
Version=1.2
Author=Ann
Description=Chests throw out more beans.
Game=HP2
ApiVersion=1
Requires=BeanTextures
OnError=continue

[Network]
Host=example.com
```

| Key | Default | Description |
|---|---|---|
| `Name` | folder name | Name shown by `luamods`. |
| `Version` | empty | Version shown by `luamods`. |
| `Author` | empty | Author shown by `luamods`. |
| `Description` | empty | Text about the mod. The game does not show it. |
| `Game` | `HP2` | `HP1`, `HP2` or `HP3`, separated by commas. The mod starts only in these games. |
| `ApiVersion` | `1` | Version of this reference that the mod needs. The current version is 1. |
| `Requires` | empty | Folder names of mods that must be on and earlier in the list, separated by commas. |
| `OnError` | `continue` | `continue` or `stop`. See [Errors](#errors). |
| `Host` | none | A host the mod asks to reach. One line for each host. See [Network](#network). |

A line that begins with `;` or `#` is a comment. Unknown keys are ignored. A mod with a bad value does not start, and the message names the
line. A mod without `mod.ini` starts only in HP2. `Game` can list HP1, but Lua mods are not tested in HP1. In HP3
Lua mods do not run.

### Reload

Saving a `.lua` file or the `mod.ini` of a mod loads that mod again at the next tick. While the game is paused, the mod waits until the
game goes on.

- The callbacks, timers, hooks and open requests of the mod are removed. Then `main.lua` runs, and `level_start` is called for this mod
  with `level.reloaded` set to true.
- Actors that the mod spawned stay in the level. `hp.saved` keeps its content.
- A mod that is added or switched on in the launcher does not start until the game is started again.

### Autocompletion

[`HPEngine.Lua/hp.d.lua`](../HPEngine.Lua/hp.d.lua) describes all functions for the Lua extension of VS Code. The game does not read it.
Copy it into an empty folder and add that folder to the VS Code settings:

```json
{
  "Lua.runtime.version": "Lua 5.2",
  "Lua.workspace.library": ["C:/HPEngineLua"]
}
```

## Events

Event functions and hooks stay registered when the level changes, unlike timers. They belong in `main.lua` itself: a registration in
`level_start` adds another copy in each level.

### `hp.on(event, fn)`

Registers a function that is called for each event of this name.

| Parameter | Type | Description |
|---|---|---|
| event | string | Name of an event of this section. Upper and lower case are the same. |
| fn | function | Called with the parameters of the event. |

Returns: a handle for `hp.off`.

Errors: the event does not exist; the mod has 1000 callbacks.

Notes: functions for the same event are called in the order of the mods, and within a mod in the order of registration.

```lua
hp.on("level_start", function(level)
  hp.log("started", level.name)
end)
```

### `hp.off(handle)`

Removes an event function, a timer or a hook.

| Parameter | Type | Description |
|---|---|---|
| handle | number | Result of `hp.on`, `hp.wait`, `hp.every`, `hp.before`, `hp.instead` or `hp.after`. |

Errors: the handle is not a number.

Notes: a handle that was already removed is ignored.

```lua
local handle
handle = hp.on("tick", function(dt)
  hp.log("the first tick has", dt, "seconds")
  hp.off(handle)
end)
```

### `level_start(level)`

Runs when a level has loaded, before its first tick.

| Parameter | Type | Description |
|---|---|---|
| level | table | `name` (string): map file without `.unr`. `from_save` (boolean): the level comes from a save. `reloaded` (boolean): only the mod was loaded again. |

Notes: a save contains the actors that mods have spawned. Code that spawns actors here has to check `from_save` and `reloaded`,
otherwise they appear twice.

```lua
hp.on("level_start", function(level)
  if level.from_save or level.reloaded then return end
  hp.spawn("ChocolateFrog", hp.player().Location + vec(60, 0, 0))
end)
```

### `level_end(name)`

Runs when a level is left, while its actors still exist.

| Parameter | Type | Description |
|---|---|---|
| name | string | Map file without `.unr`. |

Notes: afterwards all timers are removed, and actors kept in variables are no longer valid. `hp.travel` has no effect here. `level_end` does not
run when the game exits.

```lua
hp.on("level_end", function(name)
  hp.log("left", name, "after", hp.level().TimeSeconds, "seconds")
end)
```

### `tick(dt)`

Runs at every tick of the game logic, before the actors move.

| Parameter | Type | Description |
|---|---|---|
| dt | number | Seconds of level time since the last tick. |

Notes: there are 60 ticks a second, and 30 on a PC that is too slow for 60 or with `LogicHz=30` in the ini section `[HPEngine]`. Rates per second
have to be multiplied by `dt`. There are no ticks while the game is paused.

```lua
-- Turns a chest by 90 degrees a second.
local chest
hp.on("level_start", function()
  chest = hp.all("chestbronze")[1]
end)
hp.on("tick", function(dt)
  if chest and chest:is_valid() then
    local rotation = chest.Rotation + rot(0, 90 * dt, 0)
    chest.DesiredRotation = rotation
    chest:turn_to(rotation)
  end
end)
```

### `key(name, pressed)`

Runs when a key or button is pressed or released.

| Parameter | Type | Description |
|---|---|---|
| name | string | Name of the key, such as `A`, `1`, `F5`, `Space`, `Enter`, `Shift`, `Up`, `NumPad0`, `LeftMouse` or `Joy1`. |
| pressed | boolean | true when pressed, false when released. |

Notes:

- Keys taken by a menu or the console are not reported. A key that is held is reported once.
- All other keys are reported, also while the game is paused.

```lua
hp.on("key", function(name, pressed)
  if name == "F5" and pressed then
    hp.message("Health: " .. hp.player():call("GetHealthCount"))
  end
end)
```

### `actor_spawned(actor)`

Runs when the game or a mod has spawned an actor.

| Parameter | Type | Description |
|---|---|---|
| actor | actor | The new actor. |

Notes: does not run for the actors that a level loads with.

```lua
hp.on("actor_spawned", function(actor)
  if actor:is_a("Jellybean") then actor.DrawScale = 2 end
end)
```

### `actor_destroyed(actor)`

Runs when an actor is destroyed.

| Parameter | Type | Description |
|---|---|---|
| actor | actor | The actor. Its properties can be read. `is_valid()` is false. |

Notes: does not run for actors that go with their level.

```lua
hp.on("actor_destroyed", function(actor)
  if actor:is_a("Jellybean") then hp.log("gone:", actor.Name, actor.Location) end
end)
```

## Timers

Timers use level time, which stops while the game is paused and follows the speed set by `slomo`. All timers end with the level. A timer
that is started in `main.lua` itself runs only in the first level, so timers belong in `level_start`.

### `hp.wait(seconds, fn)`

Calls a function once after a time.

| Parameter | Type | Description |
|---|---|---|
| seconds | number | Seconds of level time, 0 or more. |
| fn | function | Called without arguments. |

Returns: a handle for `hp.off`.

Errors: `seconds` is negative or not finite; the mod has 1000 callbacks.

Notes: with 0 the function runs later in the same tick if `hp.wait` was called from `level_start`, `key` or a web reply, else in the next tick.

```lua
hp.on("level_start", function()
  hp.wait(5, function() hp.message("5 seconds have passed") end)
end)
```

### `hp.every(seconds, fn)`

Calls a function repeatedly at a fixed interval.

| Parameter | Type | Description |
|---|---|---|
| seconds | number | Seconds of level time between two calls, more than 0. The first call comes after this time. |
| fn | function | Called without arguments. |

Returns: a handle for `hp.off`.

Errors: `seconds` is 0, negative or not finite; the mod has 1000 callbacks.

Notes: called at most once in a tick. Missed calls are skipped.

```lua
hp.on("level_start", function()
  hp.every(10, function() hp.player():call("AddHealth", 1) end)
end)
```

## Objects

The functions of this section fail with `no level has started yet` before the first `level_start` and between `level_end` and the next
`level_start`. Names of actors, classes, properties and functions can be written in upper or lower case. An unknown class, property or
function is an error. The message suggests the closest name if there is one.

### `hp.player()`

Returns the actor of the player.

Returns: an actor of class `harry` or a subclass, or nil if there is none.

```lua
hp.on("level_start", function()
  hp.log("Harry is at", hp.player().Location)
end)
```

### `hp.level()`

Returns the `LevelInfo` actor of the level.

Returns: an actor. Its properties include `TimeSeconds` and `Title`.

```lua
hp.on("level_start", function()
  hp.log("title", hp.level().Title)
end)
```

### `hp.find(name)`

Finds an actor by its name.

| Parameter | Type | Description |
|---|---|---|
| name | string | The `Name` property, such as `ChestWood0`. |

Returns: the actor, or nil if there is none of this name.

Errors: the name is not a string.

```lua
hp.on("level_start", function()
  local chest = hp.find("ChestWood0")
  if chest then hp.log("found at", chest.Location) end
end)
```

### `hp.all(class)`

Finds all actors of a class and its subclasses.

| Parameter | Type | Description |
|---|---|---|
| class | string | Class name, as `Class` or `Package.Class`. |

Returns: a list of actors, empty if there are none.

Errors: the class does not exist, or is not a class of actors.

```lua
hp.on("level_start", function()
  for _, chest in ipairs(hp.all("chestbronze")) do
    hp.log(chest, chest.Class.name, chest.iNumberOfBeans)
  end
end)
```

### `hp.near(position, radius, class)`

Finds the actors of a class within a distance of a position.

| Parameter | Type | Description |
|---|---|---|
| position | vec | World position in Unreal units. |
| radius | number | Distance to the `Location` of the actor in Unreal units, 0 or more. |
| class | string | Class name, as `Class` or `Package.Class`. Includes subclasses. |

Returns: a list of actors, empty if there are none. The list is not sorted by distance.

Errors: the class does not exist, or is not a class of actors; the radius is negative.

```lua
hp.on("key", function(name, pressed)
  if name ~= "B" or not pressed then return end
  local here = hp.player().Location
  for _, bean in ipairs(hp.near(here, 1000, "Jellybean")) do bean:move_to(here) end
end)
```

### `hp.spawn(class, position, rotation)`

Spawns an actor in the current level.

| Parameter | Type | Description |
|---|---|---|
| class | string | Class name, as `Class` or `Package.Class`. |
| position | vec | World position in Unreal units. |
| rotation | rot | Optional. Defaults to `rot(0, 0, 0)`. |

Returns: the new actor, or nil if the position is blocked.

Errors: the class does not exist, is not a class of actors, is abstract, or can only be placed in a map.

Notes: the actor is gone when the player leaves the level. A save made in the level contains it.

```lua
hp.on("key", function(name, pressed)
  if name == "J" and pressed then
    hp.spawn("Jellybean", hp.player().Location + vec(0, 0, 100))
  end
end)
```

## Actor

An actor is a value of the type `userdata`. Two values for the same actor are equal, so actors can be compared with `==` and used as table
keys. `tostring(actor)` gives its name.

An actor stays valid until it is destroyed or the level ends. After that any use other than `is_valid()`, `tostring` and `==` raises an error:
`this ChestWood no longer exists`. `tostring` then ends in `(gone)`.

### `actor.Property`

Reads or writes a property of the actor.

Errors: the class has no such property; the property is read-only; the value does not fit the type; the game refuses the new `Location` or
`Rotation`.

Notes:

- `Location` and `Rotation` are written through the move functions of the game, so collision and touch events work.
- Lists and structs are copies. To change an element of a fixed array, read the list, change it and write the whole list. An `array<>` cannot be
  written.
- `Class`, `Name`, `Outer`, `Level` and all properties declared `const` or `native` are read-only. `Physics` is one of them; `SetPhysics`
  changes it. `NextURL`, `LevelEnterText`, `bQueuedToSaveGame`, `bDelayedCommand` and `DelayedCommand` cannot be written.
- `DrawScale` must be from 0 to 100.

| Type in the game | Value in Lua | Can be written |
|---|---|---|
| `bool` | boolean | yes |
| `int` | number | whole numbers |
| `float` | number | yes |
| `byte` | number | 0 to 255 |
| enum | string, such as `DifficultyEasy` | the name or its number |
| `string` | string | up to 4096 characters |
| `name` | string, `None` if empty | 1 to 63 characters |
| actor | actor, or nil | an actor of the declared class, or nil |
| other object, such as a texture, sound or class | object with the fields `name`, `class` and `path`, or nil | an object of the declared class, or nil |
| `vector` | vec | yes |
| `rotator` | rot | yes |
| other struct | table with the members | no |
| fixed array | list from 1 | the whole list, unless it holds structs other than `vector` and `rotator` |
| `array<>` | list from 1 | no |

```lua
-- Large chests that throw their objects high up.
hp.on("level_start", function()
  for _, chest in ipairs(hp.all("chestbronze")) do
    chest.DrawScale = 3
    local speeds = chest.ObjectStartVelocity
    for i, speed in ipairs(speeds) do speeds[i] = vec(speed.x, speed.y, 400) end
    chest.ObjectStartVelocity = speeds
  end
end)
```

### `actor:move_to(position)`

Moves the actor.

| Parameter | Type | Description |
|---|---|---|
| position | vec | World position in Unreal units. |

Returns: true, or false if the game refuses the position.

Errors: the actor no longer exists.

Notes: the game may correct the position to keep the actor out of walls.

```lua
hp.on("key", function(name, pressed)
  if name ~= "U" or not pressed then return end
  local harry = hp.player()
  if not harry:move_to(harry.Location + vec(0, 0, 200)) then hp.message("No room") end
end)
```

### `actor:turn_to(rotation)`

Turns the actor.

| Parameter | Type | Description |
|---|---|---|
| rotation | rot | New rotation in degrees. |

Returns: true, or false if the game refuses the rotation.

Errors: the actor no longer exists.

Notes: characters, chests and beans turn back to their property `DesiredRotation`, so it has to be set too.

```lua
hp.on("level_start", function()
  local chest = hp.find("ChestWood0")
  if not chest then return end
  chest.DesiredRotation = rot(0, 45, 0)
  chest:turn_to(rot(0, 45, 0))
end)
```

### `actor:destroy()`

Destroys the actor.

Errors: the actor no longer exists, is the player, or is a fixed part of the map (`bStatic` or `bNoDelete`).

```lua
hp.on("level_start", function()
  for _, bean in ipairs(hp.all("Jellybean")) do bean:destroy() end
end)
```

### `actor:call(name, ...)`

Calls a function of the actor.

| Parameter | Type | Description |
|---|---|---|
| name | string | Name of the function. |
| ... | any | Arguments by position. The types are those of the table under `actor.Property`. |

Returns: the result of the function, or nil if it has none.

Errors: the class has no such function; the function does not exist in the current state of the actor; an argument is missing or does not fit;
there are too many arguments; the function is a function of the engine that is not in the table below; the function is always refused.

Notes:

- Optional arguments at the end can be left out.
- The values of `out` parameters are not returned.
- `ConsoleCommand`, `SaveConfig` and other functions that reach settings, saves or the clipboard are always refused.
- A script function can have other effects than its name suggests. While a mod runs, the game does not save games or settings.

| Purpose | Functions of the engine that can be called |
|---|---|
| Sound | `PlaySound`, `PlayOwnedSound`, `StopSound`, `ModifySound`, `GetSoundDuration`, `PlayMusic`, `StopMusic`, `StopAllMusic`, `MakeNoise` |
| Animation | `PlayAnim`, `LoopAnim`, `TweenAnim`, `HasAnim`, `IsAnimating`, `GetAnimGroup`, `BonePos`, `BoneRot`, `BoneNumber`, `BoneName` |
| Movement | `Move`, `MoveSmooth`, `SetLocation`, `SetRotation`, `SetBase`, `SetPhysics` |
| Collision | `SetCollision`, `SetCollisionSize` (each number 0 to 4096), `GetRenderExtent`, `GetWorldCollisionBox` |
| Timer and state | `SetTimer`, `IsA`, `IsInState`, `GetStateName` |
| Sight | `FastTrace`, `LineOfSightTo`, `CanSee`, `PlayerCanSeeMe`, `actorReachable`, `pointReachable` |

```lua
hp.on("key", function(name, pressed)
  if name == "H" and pressed then
    hp.player():call("AddHealth", 25)
  end
end)
```

### `actor:trigger()`

Calls `Trigger` of the actor, with the player as the cause.

Errors: the actor no longer exists.

```lua
-- O sends Trigger to the movers near Harry. What a mover does then depends on its state.
hp.on("key", function(name, pressed)
  if name ~= "O" or not pressed then return end
  for _, mover in ipairs(hp.near(hp.player().Location, 500, "Mover")) do mover:trigger() end
end)
```

### `actor:is_a(class)`

Checks whether the actor is of a class or one of its subclasses.

| Parameter | Type | Description |
|---|---|---|
| class | string | Class name, as `Class` or `Package.Class`. |

Returns: true or false.

Errors: the class does not exist; the actor no longer exists.

```lua
hp.on("actor_spawned", function(actor)
  if actor:is_a("baseSpell") then hp.log("a spell:", actor.Class.name) end
end)
```

### `actor:is_valid()`

Checks whether the actor still exists.

Returns: true or false. This function never fails.

```lua
hp.on("level_start", function()
  local bean = hp.spawn("Jellybean", hp.player().Location + vec(0, 0, 100))
  hp.wait(3, function()
    if bean and bean:is_valid() then bean:destroy() end
  end)
end)
```

## Hooks

A hook runs code before, instead of or after a function of the game.

The parameters `class` and `name` are the same for all three functions:

- `name` is `Function` for a function of the class, or `State.Function` for a function of one of its states.
- The hook runs for actors of the class and its subclasses. It does not run for a subclass that replaces the function, unless the new version
  calls `Super`.
- A class that is not loaded yet is not an error. The hook waits for it, and errors about its functions come when it loads. If the class is
  still missing when the first level has started, the log says so.
- Functions of the engine (`native`) and the code after a label in a state cannot be hooked.
- The console, the menus and the text boxes of the game cannot be hooked: the classes `Console` and `UWindowBase` with all their subclasses.
- The game calls some events only on actors whose class has a version of its own. `Tick` is one of them, so a hook on `Actor.Tick` runs only when
  another `Tick` calls `Super`. The log says so when such a hook is registered. The event `tick` is called at every tick.

Hooks on one function run in this order:

1. `before` hooks, first mod first.
2. `instead` hooks. The hook of the last mod runs first, and its `original` runs the next one.
3. The function of the game.
4. `after` hooks, first mod first.

In all hooks:

- `self` is the actor the function is called on, or an object with `name`, `class` and `path` if it is not an actor. The arguments follow in the
  order of the function.
- nil keeps the value of an argument in every hook, and of the result in `after`. Neither can be set to `None` this way.
- If a hook fails, the function of the game still runs once.
- Hooks can also run while a level loads, for example on `PostBeginPlay`. The functions of [Objects](#objects) fail at that time.
- Hooks that set off other hooks are limited to 32 levels. The function then runs without further hooks, and the mod of the first hook gets an
  error.
- A hook costs time at each call of the function. Hooks on `HPawn.Tick` and `Jellybean.Tick`, called about 600 times a frame together, made the
  game logic 1.9 ms slower for each frame (7.6 ms instead of 5.7 ms). Ten hooks on functions that are called rarely added 0.2 ms.

### `hp.before(class, name, fn)`

Registers a function that runs before a function of the game.

| Parameter | Type | Description |
|---|---|---|
| class | string | Class name, as `Class` or `Package.Class`. |
| name | string | `Function` or `State.Function`. |
| fn | function | Called as `fn(self, ...)`. Returns nothing, or a table with new arguments by position. |

Returns: a handle for `hp.off`.

Errors: the function or state does not exist, or cannot be hooked; the mod has 1000 callbacks.

Notes:

- An optional argument that the caller left out cannot be set.
- When a mod changes the arguments, the time of the function counts for the limits of that mod. The game cannot interrupt the function, so
  the time is checked when it ends.

```lua
-- Harry gains twice as much health. The game also calls AddHealth with negative numbers.
hp.before("harry", "AddHealth", function(self, amount)
  if amount > 0 then return { amount * 2 } end
end)
```

### `hp.instead(class, name, fn)`

Registers a function that runs in place of a function of the game.

| Parameter | Type | Description |
|---|---|---|
| class | string | Class name, as `Class` or `Package.Class`. |
| name | string | `Function` or `State.Function`. |
| fn | function | Called as `fn(self, original, ...)`. Its first return value is the result of the function. |

Returns: a handle for `hp.off`.

Errors: the function or state does not exist, or cannot be hooked; the mod has 1000 callbacks.
While the hook runs, returning a value for a function that has no result is also an error.

Notes:

- `original(...)` runs the function. Arguments that are nil or left out keep their value. `original` can only be called before `fn` returns.
- `original` returns the result, then the values of the `out` parameters: `local result, out1, out2 = original()`. The result is nil if the
  function has none. The hook cannot set `out` values.
- If `fn` returns nothing, the result is 0, false, an empty string or `None`.
- The first call of `original` does not count for the limits of the mod, unless a mod changed the arguments. Further calls count.

```lua
hp.instead("harry", "TakeDamage", function(self, original, damage)
  return original(math.ceil(damage / 2))
end)
```

### `hp.after(class, name, fn)`

Registers a function that runs after a function of the game.

| Parameter | Type | Description |
|---|---|---|
| class | string | Class name, as `Class` or `Package.Class`. |
| name | string | `Function` or `State.Function`. |
| fn | function | Called as `fn(self, result, ...)`. Returns nothing, or a new result. |

Returns: a handle for `hp.off`.

Errors: the function or state does not exist, or cannot be hooked; the mod has 1000 callbacks.
While the hook runs, returning a value for a function that has no result is also an error.

Notes: `result` is nil if the function has none. `out` parameters have their new values among the arguments.

```lua
hp.after("harry", "TakeDamage", function(self, result, damage)
  hp.message("Health: " .. self:call("GetHealthCount"))
end)
```

## Saved data

### `hp.saved`

Holds data of the mod that is kept in saves.

The table is written each time the game saves, to `<save>.lua.json` next to the save. It is replaced when a save is loaded, and it is empty in
a new game. Between saves it keeps its content across level changes and reloads.

Errors: a value other than a table is assigned to `hp.saved`.

Notes:

- Numbers, strings, booleans and tables of them can be saved. Functions, actors, `vec`, `rot` and tables that contain themselves cannot.
- The limits are 1 MB for a mod, 32 tables inside each other and 16 MB for all mods together.
- If a value cannot be saved, the game is saved, the mod gets an error, and the save gets the data that was last stored for this mod.
- A save is loaded after `main.lua` has run. Default values belong in `level_start`, and a local variable that holds the table is outdated
  after loading.
- Saving a game while all Lua mods are off removes the data of the mods from that save.
- If the PC stops between the writing of the save and of its data, the older data stays next to the new save.
- Two fields with the same table are two separate tables after loading. Metatables are not kept.

```lua
hp.on("level_start", function(level)
  hp.saved.levels = hp.saved.levels or {}
  hp.saved.levels[level.name] = true
end)
```

## Network

A mod can make web requests to the hosts it lists in `mod.ini`, after the player has allowed it.

```ini
[Network]
Host=example.com
Host=localhost:8080
```

- Each line is one exact host, with a port if it is not the usual one of the address (443 for `https`, 80 for `http`). A mod can list 10 hosts.
- The player types `luaallow <mod>` in the console and chooses Allow in a window that shows the hosts. `luadeny <mod>` takes this back.
- A changed list has to be allowed again.
- Addresses must begin with `https://`. `http://` works only for this PC: `localhost`, `127.0.0.1` or `[::1]`.
- Addresses in the home network and other addresses that are not on the public internet are refused, also if the name of a public host leads
  there.
- Up to 3 redirects are followed, to listed hosts only. A redirect from another host to this PC, or from `https` to `http`, is refused.
- A host whose server does not send its complete certificate chain is refused, even if a browser accepts it.
- Every mod, also without permission, sees the keys pressed in the window of the game, except those that a menu or the console takes. What is
  typed in the console reaches a mod only if the command calls a function that the mod hooks. An allowed mod can send both to its hosts.
- An allowed mod can find out whether the listed names exist and whether the listed ports on this PC are open.
- The log has the mod, the method, the host and the result of each request. It does not have the path or the text. If more than
  60 requests of a mod are refused in a minute, it has only the number of the others.

### `hp.http.get(url, fn)`

Requests a web address.

| Parameter | Type | Description |
|---|---|---|
| url | string | Address, up to 8000 characters. |
| fn | function | Called as `fn(response, err)` in a later tick. |

`response` has the fields `status` (number) and `body` (string). If there is no reply, `response` is nil and `err` is the reason as a string.

Errors: the address is not a string; the mod has 1000 callbacks. All other problems go to `fn`.

Notes:

- Every status is a reply, also 404.
- If the player has not allowed the mod, `err` is
  `the player has not allowed this mod to use the network: type luaallow <mod> in the game console`.
- `body` has one character for each byte. Text with letters outside ASCII is shown correctly only after `hp.json.decode`.
- A mod cannot set headers. Requests carry no cookies or login, and proxy settings are not used.
- While the game is paused, `fn` waits. A reload or switching the mod off ends its requests, and `fn` is not called. A level change does not end
  a request.
- See [Limits](#limits) for the number, time and size of requests.

```lua
hp.on("level_start", function()
  hp.http.get("https://example.com/scores.json", function(response, err)
    if not response then return hp.log("no reply:", err) end
    if response.status ~= 200 then return hp.log("status", response.status) end
    hp.message("Best score: " .. hp.json.decode(response.body).best)
  end)
end)
```

### `hp.http.post(url, body, fn)`

Sends text to a web address.

| Parameter | Type | Description |
|---|---|---|
| url | string | Address, up to 8000 characters. |
| body | string | Text to send, up to 256 KB. |
| fn | function | Called as `fn(response, err)`, as in `hp.http.get`. |

Errors: the address or the text is not a string; the text contains an incomplete character, for example because a string was cut inside it; the mod has 1000 callbacks. All other problems go to `fn`.

Notes: the content type is `application/json` if `body` is exactly the string that `hp.json.encode` returned, else `text/plain`. The text is
sent as UTF-8.

```lua
hp.on("level_end", function(name)
  local body = hp.json.encode({ level = name, seconds = hp.level().TimeSeconds })
  hp.http.post("https://example.com/scores", body, function(response, err)
    hp.log(response and response.status or err)
  end)
end)
```

### `hp.json.encode(value)`

Converts a value to JSON.

| Parameter | Type | Description |
|---|---|---|
| value | any | A number, string, boolean, table or nil. |

Returns: a string of ASCII characters.

Errors: the value contains a function, an actor, itself, or a number that is not finite; a table has gaps or mixes numbers and strings as keys;
there are more than 64 tables inside each other; the text is longer than 1 MB.

Notes: a table with the keys 1 to n becomes an array. An empty table becomes `{}`.

```lua
hp.log(hp.json.encode({ name = "Harry", beans = { 1, 2, 3 } }))
```

### `hp.json.decode(text)`

Converts JSON to a value.

| Parameter | Type | Description |
|---|---|---|
| text | string | JSON text, up to 1 MB. |

Returns: a number, string, boolean or table, or nil for `null`.

Errors: the text is not valid JSON (the message has the line and the byte); it has more than 64 levels; it is longer
than 1 MB; a number is too large.

Notes: `null` becomes nil, so the key is missing in the table, and a list has a gap.

```lua
local data = hp.json.decode('{"name": "Harry", "beans": [1, 2, 3]}')
hp.log(data.name, #data.beans)
```

## Utilities

### `vec(x, y, z)`

Creates a position, direction or velocity.

| Parameter | Type | Description |
|---|---|---|
| x | number | In Unreal units. |
| y | number | In Unreal units. |
| z | number | In Unreal units. Positive is up. |

Returns: a vec with the fields `x`, `y` and `z`.

Errors: a parameter is not a number.

Notes: a vec cannot be changed. `actor.Location.z = 100` is an error. The operators are `+` and `-` between two vecs, `*` with a number, unary
`-` and `==`. There is no division.

```lua
local a = vec(100, 0, 0) + vec(0, 50, 0) * 2
hp.log(a, a.x, a == vec(100, 100, 0))
```

### `vec:length()`

Returns the length of a vec.

Returns: a number.

```lua
hp.on("level_start", function()
  local chest = hp.find("ChestWood0")
  if chest then hp.log("distance", (chest.Location - hp.player().Location):length()) end
end)
```

### `rot(pitch, yaw, roll)`

Creates a rotation in degrees.

| Parameter | Type | Description |
|---|---|---|
| pitch | number | Degrees. Up and down. |
| yaw | number | Degrees. Left and right. |
| roll | number | Degrees. Tilt. |

Returns: a rot with the fields `pitch`, `yaw` and `roll`.

Errors: a parameter is not a number.

Notes: a rot cannot be changed. The operators are those of `vec`. The game stores 65536 steps for a full turn, so a value that is read back can
differ slightly from the one that was written. Values are not brought into the range of 0 to 360.

```lua
hp.log(rot(0, 90, 0) + rot(0, 45, 0))
```

### `hp.message(text)`

Shows a line of text at the top of the screen.

| Parameter | Type | Description |
|---|---|---|
| text | string | Text or number, up to 500 characters. The rest is cut off. |

Errors: the text is not a string or number.

Notes:

- A message is shown for 6 seconds, or for 2 seconds if others are waiting. Up to 20 messages of all mods wait. Further ones are only
  logged.
- Text that is too wide for the screen is shown in parts. Letters that the font of the game does not have are left blank.
- A line break starts a new message.
- Messages wait while a menu is open or the game is paused.

```lua
hp.on("level_start", function(level)
  hp.message("This is " .. level.name)
end)
```

### `hp.log(...)`

Writes a line to the log.

| Parameter | Type | Description |
|---|---|---|
| ... | any | Values, converted with `tostring` and separated by tabs. |

Notes: the line begins with `[lua] [<mod>]`. `print` does the same. Long lines are cut, and a mod that writes too much loses lines: see
[Limits](#limits-for-a-mod).

```lua
hp.log("value", 42, vec(1, 2, 3))
```

### `hp.console(command)`

Runs a console command of the game.

| Parameter | Type | Description |
|---|---|---|
| command | string | One command from the table, up to 200 characters. |

Returns: the answer of the game as a string, mostly empty.

Errors: the command is not in the table; an argument does not fit; `summon` is used while `bCheatsEnabled` is false; no level has started yet.

| Command | Effect |
|---|---|
| `slomo <0.1 to 10>` | Sets the speed of the game. 1 is normal. |
| `summon <class>` | Spawns an actor in front of the player. Works only while `bCheatsEnabled` of the player is true. |
| `BehindView <bool>` | Switches the view from behind on or off. |
| `ViewSelf` | Shows the view of the player. |
| `ViewClass <class>` | Shows the view of the next actor of a class. |
| `Cam_Mode <mode>` | Sets the camera: `Standard`, `Idle`, `Free`, `Boss`, `Dueling`, `Quidditch`, `FlyingCar`, `CutScene`, `Transition` or `Startup`. |
| `Cam_Target <name>` | Sets the actor the camera follows. |
| `Cam_SyncPos <bool>`, `Cam_SyncRot <bool>` | Ties position or rotation of the camera to its target. |
| `Cam_<value> <number>` | Sets a value of the camera: `MinPitch`, `MaxPitch`, `XOffset`, `YOffset`, `ZOffset`, `Distance`, `RotStepYaw`, `RotStepPitch`, `RotStepRoll`, `RotTightness`, `RotSpeed`, `MoveBackTightness`, `MoveTightness`, `MoveSpeed`, `Yaw`, `Pitch`, `Roll` or `FOV`. |

```lua
hp.on("key", function(name, pressed)
  if name == "T" then hp.console(pressed and "slomo 0.3" or "slomo 1") end
end)
```

### `hp.travel(map)`

Starts another level.

| Parameter | Type | Description |
|---|---|---|
| map | string | Name of a file in the `Maps` folder, with or without `.unr`. |

Errors: the map does not exist; no level has started yet.

Notes:

- The level changes at the end of the tick. The rest of the callback still runs. No other timer, key or tick function runs for the old level.
- Harry keeps his progress. No autosave is written and the state of the old level is not stored. The doors of the game do both. Chests opened in
  that level are closed again when the player returns.

```lua
hp.on("key", function(name, pressed)
  if name == "F6" and pressed then hp.travel("Duel01") end
end)
```

### `require(module)`

Runs another `.lua` file of the mod.

| Parameter | Type | Description |
|---|---|---|
| module | string | Path in the mod folder without `.lua`. Folders are separated by `/` or `.`. |

Returns: the value that the file returns, or true.

Errors: the file does not exist or is outside the mod folder; the file has an error; two files require each other.

Notes: a file runs once. Later calls return the same value.

```lua
-- names.lua contains: return { "Harry", "Ron", "Hermione" }
local names = require("names")
hp.log(names[1])
```

### Lua

The language is Lua 5.2. Each mod has its own global variables. Mods cannot read those of other mods.

| Library | Available |
|---|---|
| Basic | `assert`, `error`, `getmetatable`, `ipairs`, `next`, `pairs`, `pcall`, `print`, `rawequal`, `rawget`, `rawlen`, `rawset`, `require`, `select`, `setmetatable`, `tonumber`, `tostring`, `type`, `xpcall`, `collectgarbage` |
| `string` | `byte`, `char`, `find`, `format`, `gmatch`, `gsub`, `len`, `lower`, `match`, `rep`, `reverse`, `sub`, `upper` |
| `table` | `concat`, `insert`, `pack`, `remove`, `sort`, `unpack` |
| `math` | all of Lua 5.2 |
| `coroutine` | all of Lua 5.2 |
| `os` | `clock`, `date`, `time` |

`io`, `debug`, `bit32`, `load`, `loadfile` and `dofile` do not exist. `collectgarbage` does not start a collection. `coroutine.yield` can
cross at most one `pcall` or `xpcall`. It fails inside a function called by `table.sort`, `string.gsub`, an iterator or a metamethod.

## Console

With at least one Lua mod on, the console key of the game (left of `1`) opens the console window. The game is not paused while the window is
open, and the game writes its own lines there too. The log has every command and its answer, each line up to 4000
characters.

With a Lua mod on, a command of the game must be typed by hand as a whole. A line that was pasted, recalled from earlier lines or edited with
the arrow keys is refused, and the console says so. This does not apply to `lua`, `luamods`, `luareload` and the commands of `hp.console`.

### `lua <code>`

Runs a line of Lua and shows its results.

| Parameter | Type | Description |
|---|---|---|
| code | Lua | An expression or statements. |

Notes: the console has global variables of its own, which last until the game ends. Its `hp.saved` is not saved. It cannot make web requests.
The window shows 20 lines of an answer.

```
lua #hp.all("Jellybean")
lua hp.player().Location
```

### `luamods`

Lists the Lua mods with version, author, state and last error.

### `luareload`

Loads all Lua mods again when the game goes on.

### `luaallow <mod>`

Lets a mod use the [network](#network).

| Parameter | Type | Description |
|---|---|---|
| mod | text | Folder name of the mod. |

Notes: the line must be typed by hand from the first to the last letter. A line that was pasted, recalled from earlier lines or edited with
the arrow keys is not accepted. A window then shows the hosts and asks for permission. The permission lasts until `luadeny` or until the list of
hosts changes. It belongs to the folder name and the list of hosts: another mod in a folder of the same name with the same hosts has it too.

### `luadeny <mod>`

Takes back the permission to use the network.

| Parameter | Type | Description |
|---|---|---|
| mod | text | Folder name of the mod. |

Notes: open requests end with an error. The line must be typed by hand, as for `luaallow`. A window shows the result. If the line does not count,
the window says that nothing was changed. Only the mods that `luamods` lists can be named. A mod that is off keeps its permission
and can use it when it is on again.

## Limits

### Errors

| Cause | Effect |
|---|---|
| Error in a callback | The callback ends and stays registered. The mod goes on. |
| 10 errors within 60 seconds | The mod is switched off. |
| Error in a callback, with `OnError=stop` | The mod is switched off. |
| Error in `main.lua` | The mod is switched off. |
| A callback limit is exceeded, or the game uses too much memory | The mod is switched off. `pcall` does not catch this. |

The log has each error with file, line and call stack. On the screen there is at most one error message of a mod in 60 seconds. Errors caught by
`pcall` do not count. Both 60-second periods are real time.

A mod that is switched off loses its callbacks, hooks, timers and requests. Its actors stay in the level, and its saved data stays in later
saves. Saving one of its `.lua` files or its `mod.ini`, or `luareload`, starts it again.

### Limits for a callback

A callback is one call of a function that the mod registered, or one run of `main.lua`. Each mod has its own limit. If one
callback leads to more calls into a mod, directly or through another mod, the time and memory of all these calls count together for that mod.

| What | Limit |
|---|---|
| Time | 100 ms, without garbage collection |
| Memory allocated | 256 MB |
| Length of a string | 16,777,216 characters |

The time and memory of game functions that a mod calls count too. `#list` is slow for long lists: 10,000 times `list[#list + 1] = x` can take
more than 100 ms. `table.insert`, or a separate counter, is faster.

If a mod takes 4 ms or more of one tick, the log names it. A tick has 16.7 ms.

```
[lua] [ExtraBeans] slow: 6.3 ms of one tick, which has 16.7 ms
```

This is the time of all callbacks of the mod in that tick, including hooks. There is at most one such line for each mod in 10 seconds. Level loads and
reloads do not count.

### Limits for a mod

| What | Limit |
|---|---|
| Callbacks, timers, hooks and open requests together | 1000 |
| Source file | 1 MB, and 8000 uses of `and`, `or`, `elseif`, `break`, `goto` and `::` |
| Functions calling each other | 5000 levels |
| Library functions calling each other, such as `pcall` in `pcall` | 100 levels |
| `actor_spawned` and `actor_destroyed` causing each other | 32 levels |
| Hooks running inside each other, of all mods | 32 levels |
| Line in the log | 4000 characters |
| Output to the log in one second | 200 lines and 64 KB. One line says that the rest was dropped. Errors have the same limit again for themselves. The error that stops a mod is always logged. |
| Results of `table.unpack` and `string.byte` | 100,000 |
| `mod.ini` | 64 KB, 200 characters for `Name`, `Version`, `Author` and `Description` |

If the memory of the game grows by more than 2 GB after a level has loaded, the mod that has allocated the most is switched off.

### Limits for the network

| What | Limit |
|---|---|
| Time for a request, with redirects | 10 seconds |
| Reply | 1 MB, and 32 KB of headers |
| Text to send | 256 KB |
| Requests of a mod at the same time | 4 |
| Requests of a mod in 60 seconds | 60 |

## Example mods

The folders are in [`examples/lua`](../examples/lua). Each one can be added in the launcher as it is.

| Mod | Effect |
|---|---|
| [`ExtraBeans`](../examples/lua/ExtraBeans/main.lua) | Chests throw out one more bean for each object. Also shows "Welcome to" and the name of each level. |
| [`WelcomeMessage`](../examples/lua/WelcomeMessage/main.lua) | Shows the name of each level. Has a `mod.ini`. |
| [`LowGravity`](../examples/lua/LowGravity/main.lua) | Harry jumps higher and falls slowly. Saves keep the low gravity of their level. |
| [`ChestCounter`](../examples/lua/ChestCounter/main.lua) | Counts the opened chests in `hp.saved`. |
| [`SpellLogger`](../examples/lua/SpellLogger/main.lua) | Writes each spell to the log and shows those of Harry. |
