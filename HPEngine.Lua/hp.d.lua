---@meta
-- Definitions of the commands for Lua mods, for the Lua extension of VS Code. The game does not read this file.
-- Reference: docs/lua.md

---Position, direction or velocity in Unreal units. Cannot be changed.
---@class vec
---@field x number
---@field y number
---@field z number Positive is up.
---@operator add(vec): vec
---@operator sub(vec): vec
---@operator mul(number): vec
---@operator unm: vec
local Vec = {}

---Returns the length of a vec.
---@return number
function Vec:length() end

---Creates a position, direction or velocity.
---@param x number
---@param y number
---@param z number
---@return vec
function vec(x, y, z) end

---Rotation in degrees. Cannot be changed.
---@class rot
---@field pitch number Degrees. Up and down.
---@field yaw number Degrees. Left and right.
---@field roll number Degrees. Tilt.
---@operator add(rot): rot
---@operator sub(rot): rot
---@operator mul(number): rot
---@operator unm: rot

---Creates a rotation in degrees.
---@param pitch number Degrees. Up and down.
---@param yaw number Degrees. Left and right.
---@param roll number Degrees. Tilt.
---@return rot
function rot(pitch, yaw, roll) end

---Object of the game that is not an actor, such as a texture or a class.
---@class object
---@field name string
---@field class string
---@field path string

---Actor of the current level. All properties of its class can be read, in upper or lower case.
---@class actor
---@field Location vec World position in Unreal units.
---@field Rotation rot
---@field Name string Read-only.
---@field Class object Read-only.
---@field [string] any
local Actor = {}

---Moves the actor.
---@param position vec World position in Unreal units.
---@return boolean moved false if the game refuses the position.
function Actor:move_to(position) end

---Turns the actor.
---@param rotation rot New rotation in degrees.
---@return boolean turned false if the game refuses the rotation.
function Actor:turn_to(rotation) end

---Destroys the actor.
function Actor:destroy() end

---Calls a function of the actor.
---@param name string Name of the function.
---@param ... any Arguments by position.
---@return any result nil if the function has no result.
function Actor:call(name, ...) end

---Calls Trigger of the actor, with the player as the cause.
function Actor:trigger() end

---Checks whether the actor is of a class or one of its subclasses.
---@param class string Class name, as Class or Package.Class.
---@return boolean
function Actor:is_a(class) end

---Checks whether the actor still exists.
---@return boolean
function Actor:is_valid() end

---Parameter of level_start.
---@class level
---@field name string Map file without .unr.
---@field from_save boolean The level comes from a save.
---@field reloaded boolean Only the mod was loaded again.

---Reply to a web request.
---@class response
---@field status number
---@field body string One character for each byte.

hp = {}
hp.http = {}
hp.json = {}

---Holds data of the mod that is kept in saves: numbers, strings, booleans and tables of them.
---@type table
hp.saved = {}

---Registers a function that is called for each event of this name.
---@param event string Name of the event.
---@param fn function
---@return number handle For hp.off.
---@overload fun(event: "level_start", fn: fun(level: level)): number
---@overload fun(event: "level_end", fn: fun(name: string)): number
---@overload fun(event: "tick", fn: fun(dt: number)): number
---@overload fun(event: "key", fn: fun(name: string, pressed: boolean)): number
---@overload fun(event: "actor_spawned", fn: fun(actor: actor)): number
---@overload fun(event: "actor_destroyed", fn: fun(actor: actor)): number
function hp.on(event, fn) end

---Removes an event function, a timer or a hook.
---@param handle number
function hp.off(handle) end

---Calls a function once after a time.
---@param seconds number Seconds of level time, 0 or more.
---@param fn fun()
---@return number handle For hp.off.
function hp.wait(seconds, fn) end

---Calls a function repeatedly at a fixed interval.
---@param seconds number Seconds of level time between two calls, more than 0.
---@param fn fun()
---@return number handle For hp.off.
function hp.every(seconds, fn) end

---Returns the actor of the player.
---@return actor?
function hp.player() end

---Returns the LevelInfo actor of the level.
---@return actor
function hp.level() end

---Finds an actor by its name.
---@param name string
---@return actor? actor nil if there is none of this name.
function hp.find(name) end

---Finds all actors of a class and its subclasses.
---@param class string Class name, as Class or Package.Class.
---@return actor[]
function hp.all(class) end

---Finds the actors of a class within a distance of a position.
---@param position vec World position in Unreal units.
---@param radius number Distance in Unreal units, 0 or more.
---@param class string Class name, as Class or Package.Class.
---@return actor[]
function hp.near(position, radius, class) end

---Spawns an actor in the current level.
---@param class string Class name, as Class or Package.Class.
---@param position vec World position in Unreal units.
---@param rotation? rot Defaults to rot(0, 0, 0).
---@return actor? actor nil if the position is blocked.
function hp.spawn(class, position, rotation) end

---Registers a function that runs before a function of the game. The console, menus and text boxes cannot be hooked.
---@param class string Class name, as Class or Package.Class.
---@param name string Function or State.Function.
---@param fn fun(self: actor, ...): table? Returns nothing, or a table with new arguments by position.
---@return number handle For hp.off.
function hp.before(class, name, fn) end

---Registers a function that runs in place of a function of the game. The console, menus and text boxes cannot be hooked.
---@param class string Class name, as Class or Package.Class.
---@param name string Function or State.Function.
---@param fn fun(self: actor, original: fun(...): any, ...): any Its first return value is the result.
---@return number handle For hp.off.
function hp.instead(class, name, fn) end

---Registers a function that runs after a function of the game. The console, menus and text boxes cannot be hooked.
---@param class string Class name, as Class or Package.Class.
---@param name string Function or State.Function.
---@param fn fun(self: actor, result: any, ...): any Returns nothing, or a new result if the function has one.
---@return number handle For hp.off.
function hp.after(class, name, fn) end

---Requests a web address.
---@param url string Address of a host that mod.ini lists.
---@param fn fun(response: response?, err: string?)
function hp.http.get(url, fn) end

---Sends text to a web address.
---@param url string Address of a host that mod.ini lists.
---@param body string Text to send, up to 256 KB.
---@param fn fun(response: response?, err: string?)
function hp.http.post(url, body, fn) end

---Converts a value to JSON.
---@param value any
---@return string
function hp.json.encode(value) end

---Converts JSON to a value.
---@param text string
---@return any
function hp.json.decode(text) end

---Shows a line of text at the top of the screen.
---@param text string|number Up to 500 characters. A line break starts a new message.
function hp.message(text) end

---Writes a line to the log.
---@param ... any Values, separated by tabs. A line has 4000 characters at most.
function hp.log(...) end

---Runs a console command of the game.
---@param command string
---@return string answer
function hp.console(command) end

---Starts another level.
---@param map string Name of a file in the Maps folder, with or without .unr.
function hp.travel(map) end
