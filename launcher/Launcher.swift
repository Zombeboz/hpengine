// "HPEngine Launcher" (macOS): installs the game data from the player's own copy of Harry Potter (2001, PC) with the
// bundled HP1Setup (launcher/HP1Setup; progress from its STEP/PROGRESS/EDITION/WARNING/ERROR/DONE lines), starts the bundled HPEngine
// with --root, and updates itself — and with it HPEngine — from GitHub releases. Built by hpengine/packaging/make_launcher.sh.
// Self-update: only a zip whose Ed25519 signature (<zip>.sig in the same release) verifies against the public key
// pinned into this build (Info.plist HPEngineUpdateKey, launcher/update_sign.swift) is unpacked; the new app must have
// our bundle id, the advertised version and a valid code signature. Command-line checks (no window):
//   Launcher --verify-update <zip> <sig file> <public key, base64> <version>   (launcher/test_update.sh)
//   Launcher --pick-release <releases.json> <current version>
import AppKit
import CryptoKit
import GameController
import SwiftUI

let bundleID = "io.github.hpengine.launcher"  // make_launcher.sh Info.plist

let steps: [(key: String, text: String)] = [
  ("find", "Looking for the game"),
  ("unpack", "Unpacking"),
  ("check", "Checking the game files"),
  ("copy", "Copying game data"),   // shown through tr (Tr.tables)
]

// A running setup is stopped when the Launcher quits (HP1Setup detaches disc images on SIGTERM).
nonisolated(unsafe) var current: Process?

final class AppDelegate: NSObject, NSApplicationDelegate {
  func applicationShouldTerminateAfterLastWindowClosed(_ app: NSApplication) -> Bool { true }
  func applicationWillTerminate(_ n: Notification) {
    // a move of the data folder: cancelled (it removes what it copied; the old folder stays in use), not killed
    if let m = dataMoveProcess, m.isRunning { try? dataMoveInput?.write(contentsOf: Data("cancel\n".utf8)); m.waitUntilExit() }
    guard let p = current, p.isRunning else { return }
    p.terminate()
    p.waitUntilExit()
  }
}

// Splits a pipe's output into lines; called from the pipe's handler thread only, one call at a time.
final class LineReader: @unchecked Sendable {
  private var buf = Data()
  private let onLine: (String) -> Void
  init(_ onLine: @escaping (String) -> Void) { self.onLine = onLine }
  func feed(_ d: Data) {
    buf.append(d)
    while let nl = buf.firstIndex(of: 10) {
      onLine(String(decoding: buf[..<nl], as: UTF8.self))
      buf.removeSubrange(...nl)
    }
  }
}

@MainActor final class Launcher: ObservableObject {
  @Published var inputs: [URL] = []
  @Published var step = -1
  @Published var progress = 0.0
  @Published var error: String?
  @Published var warning: String?  // a run's override miss (Launcher.overrideWarning); HP1Setup's WARNING lines are log-only (author 2026-11-20)
  @Published var running = false
  @Published var playing = false
  @Published var installed = Launcher.isInstalled()
  @Published var edition = Launcher.installedEdition()  // "US 1.53: exact" (HP1Setup's EDITION line, kept in the marker)
  @Published var runError: String?  // the error of a failed game run: its banner offers "Open log"
  // Per game (GameScope): HP1's errors in `error`, HP2's here, the launcher's own (its update, its location) on both tabs.
  @Published var hp2Error: String?
  @Published var hp2RunError: String?
  @Published var hp3Error: String?   // HP3 (preview, Hp3Release): its own banner, run error and run journals
  @Published var hp3RunError: String?
  @Published var launcherError: String?
  @Published var dataOpen = false   // the Data folder page in place of Settings (dataView)
  @Published var dataMove: (step: String, percent: Int)?   // a move of the data folder in progress (changeData)
  var dataBytes: Int64 = 0
  var shownLocation = Launcher.location   // what the Settings row and the page show (--render-states: a fixed one)
  var dataInput: FileHandle?   // the running move's stdin: the line "cancel" stops it
  var hp3RunLogsBefore: [String]?
  // A disc with several languages (as launcher/Desktop/Logic.cs DiscLanguage): the setup's LANGUAGE lines, then the player's
  // choice for the next run (--language).
  var discLanguages: [(code: String, name: String)] = []
  var installLanguage: String?
  var runLogsBefore: [String]?, hp2RunLogsBefore: [String]?   // each game's run journals before its last run started (GameScope.logToOpen)
  @Published var modsOpen = false   // the Mods page in place of the selected tab's game page
  var stateTabInstalled: Bool?   // --render-states only: the HP2 / HP3 tab's copy installed or not, without reading the disk
  @Published var settingsOpen = false   // the Settings page (the Menu before the redesign) in place of the tab's page
  @Published var shots = (0...2).map { Shots.random($0) }   // each tab's shot (Shots)
  var shotTurn = 0                  // counts the slideshow's changes: the older picture lies over the newer one while it fades out
  var shotSince = Date()   // when the shown shot appeared, or the slideshow's last pause (shotTick)
  // One slideshow tick at now (Shots): the shown tab's shot advances to the next of its set when it has shown for Shots.interval
  // while the slideshow runs (the window seen, no game, the game page); a pause restarts the interval. True: it advanced.
  // As launcher/Desktop/MainWindow.cs ShotTick.
  // The selected tab's game is there (installed, or the player's own folder): else its picture is grey (Shots.light).
  var tabReady: Bool { hp3Tab ? hp3RootPath != nil : hp2Tab ? hp2RootPath != nil : installed }
  func shotTick(_ now: Date, visible: Bool, subPage: Bool) -> Bool {
    guard Shots.advances(visible: visible, playing: playing, subPage: subPage) else { shotSince = now; return false }
    guard now.timeIntervalSince(shotSince) >= Shots.interval else { return false }
    let next = Shots.next(tabIndex, shots[tabIndex])
    _ = Shots.image(next, grey: !tabReady)   // decoded before the fade starts
    shotSince = now; shotTurn += 1; shots[tabIndex] = next
    return true
  }
  @Published var tabLanguageVersion = 0   // bumped by an HP2/HP3 language choice (the row reads the disk)
  @Published var uiLanguage = Launcher.savedUILanguage()   // the launcher's UI language: nil the system's (Tr)
  // Focus and gamepad (extension below): the focused target, the ring (once the pad or the keys moved focus), a pad
  // connected (the button hints), the open list (Menu, Language, Start map) and the targets the window registered.
  @Published var padFocus: String?
  @Published var padUsed = false
  @Published var padConnected = false
  @Published var popup: Popup?
  @Published var listOffset: CGFloat = 0   // the open list's scroll offset, read from its NSScrollView (its indicator)
  weak var listScroller: NSScrollView?      // the open list's NSScrollView (ScrollProbe): the indicator's drag scrolls it
  var padTargets: [PadTarget] = []
  var focusBeforePopup: String?
  var focusBeforeSettings: String?
  var padLast: UInt32 = 0
  static let page = 6   // Page Up / Page Down in an open list: about the items a list under a control holds
  var forcedLooks: [String: Int] = [:]   // --render-states only: target id -> 1 hover, 2 pressed (the look without a pointer)

  static let home = NSHomeDirectory()
  // Where the data lives (issue #28; the owner of the rules: hpengine/packaging/DataLocation.cs): portable.txt next to the
  // app, else the folder the player chose (data-dir.txt in the per-user folder), else the per-user folder. Resolved once at
  // start; a change restarts the Launcher (changeData). Every path below is derived from dataURL.
  nonisolated static let launcherDir: String = { let b = Bundle.main.bundleURL; return (b.pathExtension == "app" ? b.deletingLastPathComponent() : b).path }()
  nonisolated static let defaultDataURL = URL(fileURLWithPath: NSHomeDirectory() + "/Library/Application Support/HPEngine")
  static let location = DataLocation.start(launcherDir: launcherDir, defaultRoot: defaultDataURL.path) { Launcher.dataTool($0) }
  static let dataURL = URL(fileURLWithPath: location.root)
  static let defaultGameURL = dataURL.appendingPathComponent("game")  // HP2's data and its install root are beside it
  // HP1's install root (game data, Save/, HPEngineData/: settings, logs): the folder the player chose ("Install location…",
  // issue #17) kept in hp1-dir.txt beside hp2-root.txt, else defaultGameURL. As launcher/Desktop/Logic.cs DataDir.Hp1.
  static let hp1DirFile = dataURL.appendingPathComponent("hp1-dir.txt")
  static let hp2DirFile = dataURL.appendingPathComponent("hp2-dir.txt")   // HP2's the same way: hp2GameURL
  static let hp3DirFile = dataURL.appendingPathComponent("hp3-dir.txt")   // HP3's the same way: hp3GameURL
  static var gameURL = chosenGameURL()
  static func chosenGameURL() -> URL { chosenDir(hp1DirFile, else: defaultGameURL) }
  static func chosenDir(_ file: URL, else d: URL) -> URL {
    URL(fileURLWithPath: DataLocation.readDir(file: file.path, root: file.deletingLastPathComponent().path, fallback: d.path))
  }
  static var savesURL: URL { gameURL.appendingPathComponent("Save") }
  static var settingsURL: URL { gameURL.appendingPathComponent("HPEngineData") }
  static var logsURL: URL { settingsURL.appendingPathComponent("logs") }
  // The capture of a run's console output: Library/Logs of the home folder in the per-user layout (as before 1.4.6), else in the data folder
  // (a chosen or portable folder keeps everything, and a portable one writes nothing to the user's Library).
  static let launchLogURL = location.mode == "default" ? URL(fileURLWithPath: home + "/Library/Logs/HPEngine.log") : dataURL.appendingPathComponent("HPEngine.log")
  // Per game: the capture of a run's console output (HPEngine.log, HPEngine-HP2.log) and the run logs HPEngine writes.
  static func launchLog(hp2: Bool) -> URL { URL(fileURLWithPath: GameScope.consoleLog(launchLogURL.path, hp2: hp2)) }
  static func logsDir(hp2: Bool) -> URL { URL(fileURLWithPath: GameScope.logsDir((hp2 ? defaultGameURL : gameURL).path, hp2: hp2)) }
  // The app is universal: each slice of this binary runs the engine of its own architecture (make_launcher.sh puts
  // osx-arm64 in Resources/HPEngine and osx-x64 in Resources/HPEngine-x64; Launcher --runtime-path prints the choice).
  #if arch(x86_64)
  nonisolated static let runtimeName = "HPEngine-x64"
  #else
  nonisolated static let runtimeName = "HPEngine"
  #endif
  nonisolated static var runtimeURL: URL { Bundle.main.resourceURL!.appendingPathComponent(runtimeName) }
  // HP1Setup writes <root>/.hp1-installed last: an interrupted copy does not count. root: HP1's game/ or HP2's hp2GameURL.
  static func isInstalled() -> Bool { isInstalled(gameURL) }
  static func isInstalled(_ root: URL) -> Bool { FileManager.default.fileExists(atPath: root.path + "/.hp1-installed") }
  static func installedEdition() -> String? { installedEdition(gameURL) }
  static func installedEdition(_ root: URL) -> String? {
    (try? String(contentsOfFile: root.path + "/.hp1-installed", encoding: .utf8))?
      .split(separator: "\n").first { $0.hasPrefix("edition=") }.map { String($0.dropFirst(8)) }
  }

  func choose() {
    let p = NSOpenPanel()
    p.canChooseDirectories = true; p.canChooseFiles = true; p.allowsMultipleSelection = true
    p.message = tr("The installed game folder, the game CD or its image (.iso, .bin/.cue, .mdf), its installer, or a .zip of the game")
    if p.runModal() == .OK { add(p.urls) }
  }

  // The selected tab's game before its install: where it goes (Desktop MainWindow.InstallDir). A folder with an installed
  // game is that game (moved by the player: used where it is now, nothing is moved); HP1Setup refuses one holding other files.
  func chooseInstallDir() {
    let p = NSOpenPanel()
    p.canChooseDirectories = true; p.canChooseFiles = false; p.canCreateDirectories = true
    p.message = tr("Where to install the game (an empty folder)")
    guard !running, !playing, p.runModal() == .OK, let u = p.url else { return }
    let hp2 = hp2Tab, hp3 = hp3Tab
    do { try FileManager.default.createDirectory(at: Launcher.dataURL, withIntermediateDirectories: true)
         try DataLocation.dirText(u.path, root: Launcher.dataURL.path).write(to: hp3 ? Launcher.hp3DirFile : hp2 ? Launcher.hp2DirFile : Launcher.hp1DirFile, atomically: true, encoding: .utf8)
         if !hp2 && !hp3 { Launcher.gameURL = u }; setupError(nil) }
    catch { setupError(tr("Could not save the install location: %@", error.localizedDescription)) }
    if hp3 { edition = Launcher.installedEdition(Launcher.hp3GameURL); hp3RootPath = Launcher.hp3Root }
    else if hp2 { edition = Launcher.installedEdition(Launcher.hp2GameURL); hp2Scan() }
    else { installed = Launcher.isInstalled(); edition = Launcher.installedEdition(); loadMods() }
  }

  func add(_ urls: [URL]) {
    if hp3Tab && !Hp3Release.available { return }   // the HP3 teaser: nothing is installed
    for u in urls where !inputs.contains(u) { inputs.append(u) }
    setupError(nil); step = -1
  }
  // The setup's errors and arguments are the selected tab's game (the tabs do not switch while a setup runs).
  func setupError(_ e: String?) { if hp3Tab { hp3Error = e } else if hp2Tab { hp2Error = e } else { error = e } }
  var setupErrorShown: String? { hp3Tab ? hp3Error : hp2Tab ? hp2Error : error }
  // The selected tab's install root (HP1Setup --dest; its marker holds the installed edition).
  var tabGameURL: URL { hp3Tab ? Launcher.hp3GameURL : hp2Tab ? Launcher.hp2GameURL : Launcher.gameURL }
  static func setupArguments(hp2: Bool, hp3: Bool = false, language: String? = nil, inputs: [String]) -> [String] {
    (hp3 ? ["--game", "hp3", "--dest", hp3GameURL.path] : hp2 ? ["--game", "hp2", "--dest", hp2GameURL.path] : ["--dest", gameURL.path])
      + (language.map { ["--language", $0] } ?? []) + inputs
  }

  // The default of the language list (as launcher/Desktop/Logic.cs DiscLanguage.Default): the system's language if the disc
  // has it (nb/nn = no; zh-Hant, TW, HK, MO = zh-tw, other zh = zh-cn; two of one language: the system's region, GB = uk),
  // else English, else the first.
  nonisolated static func discLanguageDefault(_ langs: [(code: String, name: String)], system: String) -> String? {
    guard let firstCode = langs.first?.code else { return nil }
    let base = system.split(whereSeparator: { $0 == "." || $0 == "@" }).first.map(String.init) ?? ""
    let p = base.replacingOccurrences(of: "_", with: "-").lowercased().split(separator: "-").map(String.init)
    let lang0 = p.first ?? ""
    let lang = lang0 == "nb" || lang0 == "nn" ? "no" : lang0
    let region = p.dropFirst().first(where: { $0.count == 2 }) ?? ""
    func langOf(_ code: String) -> String { String(code.lowercased().split(separator: "-").first ?? "") }
    var same = langs.filter { langOf($0.code) == lang }
    if lang == "zh" {
      let want = p.contains("hant") || ["tw", "hk", "mo"].contains(region) ? "zh-tw" : "zh-cn"
      if same.contains(where: { $0.code.lowercased() == want }) { same = same.filter { $0.code.lowercased() == want } }
    }
    let r = region == "gb" ? "uk" : region
    return same.first(where: { !r.isEmpty && $0.code.lowercased().hasSuffix("-" + r) })?.code ?? same.first?.code
      ?? langs.first(where: { langOf($0.code) == "en" })?.code ?? firstCode
  }

  // The disc's languages: the player picks one, the setup runs again with --language; Cancel leaves the chosen files in place.
  func askLanguage() {
    let langs = discLanguages; discLanguages = []
    let a = NSAlert()
    a.messageText = tr("Game language")
    a.informativeText = tr("This disc has the game in several languages. Which one should be installed?")
    let list = NSPopUpButton(frame: NSRect(x: 0, y: 0, width: 240, height: 26), pullsDown: false)
    list.addItems(withTitles: langs.map(\.name))
    let def = Launcher.discLanguageDefault(langs, system: Locale.preferredLanguages.first ?? "")
    if let i = langs.firstIndex(where: { $0.code == def }) { list.selectItem(at: i) }
    a.accessoryView = list
    a.addButton(withTitle: tr("Install")); a.addButton(withTitle: tr("Cancel"))
    guard a.runModal() == .alertFirstButtonReturn, list.indexOfSelectedItem >= 0 else { return }
    installLanguage = langs[list.indexOfSelectedItem].code
    install()
  }

  // A downloaded Launcher carries the quarantine flag on everything inside; macOS then refuses to run the bundled
  // HP1Setup and HPEngine. Clear it on the whole bundle (not possible while macOS runs the app from a translocated copy).
  func unquarantine() -> Bool {
    if Bundle.main.bundlePath.contains("/AppTranslocation/") {
      launcherError = tr("Move HPEngine Launcher to the Applications folder, open it from there and try again.")
      return false
    }
    launcherError = nil
    let p = Process()
    p.executableURL = URL(fileURLWithPath: "/usr/bin/xattr")
    p.arguments = ["-dr", "com.apple.quarantine", Bundle.main.bundlePath]
    try? p.run(); p.waitUntilExit()
    return true
  }

  private var setupOdd: [String] = []  // the running setup's lines that are no protocol line (Desktop MainWindow `odd`)
  // The banner of a setup that ended without an ERROR line (Desktop MainWindow.Install).
  static func setupStopped(_ status: Int32, _ odd: [String]) -> String {
    tr("The setup stopped unexpectedly (code %@).", "\(status)") + (odd.isEmpty ? "" : " Its output: " + odd.suffix(3).joined(separator: " | "))
  }

  func install() {
    guard !inputs.isEmpty, !running, !playing, !updating, unquarantine() else { return }  // nothing swaps the data or the app under it
    running = true; setupError(nil); warning = nil; step = 0; progress = 0; discLanguages = []; setupOdd = []
    let p = Process()
    current = p
    p.executableURL = Launcher.runtimeURL.appendingPathComponent("HP1Setup")
    p.arguments = Launcher.setupArguments(hp2: hp2Tab, hp3: hp3Tab, language: installLanguage, inputs: inputs.map(\.path))
    installLanguage = nil
    p.standardInput = FileHandle.nullDevice
    let pipe = Pipe(); p.standardOutput = pipe; p.standardError = pipe
    let reader = LineReader { line in
      DispatchQueue.main.async { MainActor.assumeIsolated { self.handle(line) } }  // in line order
    }
    let eof = DispatchGroup(); eof.enter()
    pipe.fileHandleForReading.readabilityHandler = { h in
      let d = h.availableData
      if d.isEmpty { h.readabilityHandler = nil; eof.leave(); return }
      reader.feed(d)
    }
    p.terminationHandler = { pr in
      let status = pr.terminationStatus
      _ = eof.wait(timeout: .now() + 2)  // the last lines (a crash's text) may still be in the pipe
      DispatchQueue.main.async {  // after the queued output lines
        MainActor.assumeIsolated {
          self.running = false
          if !self.discLanguages.isEmpty {   // ERROR choose_language: ask, then run again
            self.step = -1
            DispatchQueue.main.async { MainActor.assumeIsolated { self.askLanguage() } }
            return
          }
          if status != 0 && self.setupErrorShown == nil { self.setupError(Launcher.setupStopped(status, self.setupOdd)) }
          if self.hp3Tab { self.hp3RootPath = Launcher.hp3Root } else if self.hp2Tab { self.hp2Scan() }
        }
      }
    }
    do { try p.run() } catch { setupError(error.localizedDescription); running = false }
  }

  func handle(_ line: String) {
    let parts = line.split(separator: " ", maxSplits: 1).map(String.init)
    guard let cmd = parts.first else { return }
    let arg = parts.count > 1 ? parts[1] : ""
    switch cmd {
    case "STEP": if let i = steps.firstIndex(where: { $0.key == arg }) { step = i; progress = 0 }
    case "PROGRESS": progress = (Double(arg) ?? 0) / 100
    case "ERROR" where arg.hasPrefix("choose_language ") && !discLanguages.isEmpty: break   // asked when the setup ends
    case "ERROR":  // "<key> <text>": the text is for the player; the installed edition is still the marker's
      setupError(String(arg.drop(while: { $0 != " " }).dropFirst())); edition = Launcher.installedEdition(tabGameURL); discLanguages = []
    case "LANGUAGE":  // "<code> <name>": a language of a disc with several, before ERROR choose_language
      let kv = arg.split(separator: " ", maxSplits: 1).map(String.init)
      if kv.count == 2 { discLanguages.append((code: kv[0], name: kv[1])) }
    // WARNING (modified / localized / unverified) and REPORT lines are for the log only (author 2026-11-20): every copy runs
    case "EDITION": edition = String(arg.drop(while: { $0 != " " }).dropFirst())  // "<id> <name: tier>"; the tier is never shown
    case "DONE": step = steps.count; inputs = []; if hp3Tab { hp3RootPath = Launcher.hp3Root } else if hp2Tab { hp2Page = "Main"; hp2Scan() } else { installed = true }
    default: if cmd != "WARNING" && cmd != "REPORT" { setupOdd.append(line) }
    }
  }

  func play() {
    loadMods()   // the folders as they are now
    if let gone = Launcher.missingText(mods) { error = gone; return }
    guard unquarantine() else { return }
    let fm = FileManager.default
    try? fm.createDirectory(at: Launcher.launchLogURL.deletingLastPathComponent(), withIntermediateDirectories: true)
    fm.createFile(atPath: Launcher.launchLogURL.path, contents: nil)  // the run's own console output (crashes included)
    let p = Process()
    p.executableURL = Launcher.runtimeURL.appendingPathComponent("HPEngine")
    p.arguments = Launcher.playArguments(game: Launcher.gameURL, map: startMap)
    p.currentDirectoryURL = Launcher.gameURL
    if let log = FileHandle(forWritingAtPath: Launcher.launchLogURL.path) { p.standardOutput = log; p.standardError = log }
    p.standardInput = FileHandle.nullDevice
    p.terminationHandler = { pr in
      let status = pr.terminationStatus
      DispatchQueue.main.async {
        MainActor.assumeIsolated {
          self.playing = false
          self.updateModsNotice()   // the run may have written slots
          let said = ((try? String(contentsOf: Launcher.launchLogURL, encoding: .utf8)) ?? "").components(separatedBy: "\n")
          self.warning = Launcher.runWarning(said)
          if status != 0 {
            self.error = Launcher.errorBanner(said, code: status)
            self.runError = self.error
          }
        }
      }
    }
    runLogsBefore = GameScope.runLogs(Launcher.logsDir(hp2: false).path)
    do { try p.run(); playing = true; error = nil } catch { self.error = error.localizedDescription; return }
    Launcher.handFocus(to: p.processIdentifier, log: Launcher.launchLogURL)
  }

  // The game is our child process, not launched through LaunchServices, so nothing activates it, and SDL 3 on macOS 14+
  // does not activate itself at launch (SDL_cocoaevents.m applicationDidFinishLaunching: background_app_default). From
  // macOS 14 activation is cooperative: the active app yields (NSApp.yieldActivation(to:)) and the target asks for it
  // itself (NSApp.activate) when it is ready; the request is honoured while the yielding app is still active. So the
  // launcher, active when Play is pressed, only yields to the game while it is active and NEVER activates it: the game asks
  // once its window loop runs (SdlMouseCapture.MacActivate). Activating it from here (author 2026-11-18..27) handed
  // activation to a process whose window thread was blocked for seconds in its startup load (HP2: ~10 s after its window
  // and fullscreen Space appeared); each time it resumed processing events activation went to another app (focus log:
  // the launcher at 1.7 s, GoLand at 13.4 s) and the game had no input until a click. Every change of who holds activation
  // goes to <console log>-focus.log until the game exits (macOS 13: SDL's own activateIgnoringOtherApps works).
  static func handFocus(to pid: pid_t, log: URL) {
    var last = ""
    let focusLog = log.deletingPathExtension().path + "-focus.log", start = Date()
    FileManager.default.createFile(atPath: focusLog, contents: nil)
    func note(_ what: String) {
      guard what != last, let h = FileHandle(forWritingAtPath: focusLog) else { return }
      last = what
      h.seekToEndOfFile(); h.write(Data(String(format: "%.1f s ", Date().timeIntervalSince(start)).appending(what + "\n").utf8)); h.closeFile()
    }
    func state(_ app: NSRunningApplication?) -> String {
      let f = NSWorkspace.shared.frontmostApplication
      return "launcher active \(NSApp.isActive), game active \(app?.isActive ?? false), frontmost \(f?.bundleIdentifier ?? f?.localizedName ?? "none") (pid \(f?.processIdentifier ?? 0))"
    }
    Timer.scheduledTimer(withTimeInterval: 0.1, repeats: true) { t in
      MainActor.assumeIsolated {
        if kill(pid, 0) != 0 { note("end: game exited"); t.invalidate(); return }
        guard let app = NSRunningApplication(processIdentifier: pid) else { return }
        // Not the end: activation may bounce back to the launcher after the game first had it (focus log 2026-11-27:
        // game 0.5 s, launcher 1.7 s), and the game asks only from its window loop, so the yield stays on until it exits.
        if app.isActive { note("game active; " + state(app)); return }
        var yielded = false
        if #available(macOS 14.0, *), NSApp.isActive { NSApp.yieldActivation(to: app); yielded = true }
        note(state(app) + (yielded ? ", yielded" : ""))
      }
    }
  }

  // What the engine itself said when it stopped with an error: the last line of its console output that names the cause.
  // Exit code 5 (mods): its "[Mods] ..." line; 4 (no game folder: the InstallRoot message; or an edition refused: its "[Edition] ..." line); else the crash line (the run
  // log's "[Crash] ...", or the runtime's own "Unhandled exception. ..."); 6 (no such start map): its "[Map] ..." line.
  // Same rules as launcher/Desktop/Logic.cs EngineError.
  nonisolated static func errorLine(_ lines: [String], code: Int32) -> String? {
    if code == 6 { return lines.last { $0.hasPrefix("[Map] ") } }
    if code == 5 { return lines.last { $0.hasPrefix("[Mods] ") } }
    // HP3: its refusals ("[HP3] ...", code 4) and its stops ("[HP3] STOP ...")
    if code == 4 { return lines.last { $0.contains("not a game install") || $0.hasPrefix("game install not found") || $0.hasPrefix("[Edition] ") || $0.hasPrefix("[HP3] ") } }
    return lines.last { $0.hasPrefix("[Crash] ") } ?? lines.last { $0.hasPrefix("Unhandled exception. ") } ?? lines.last { $0.hasPrefix("[HP3] STOP ") }
  }
  // Author 2026-11-20: the only thing the launcher warns about besides a missing file. The game logs "[Overrides] WARNING: <Class.Function>
  // is not in the loaded scripts: ..." when a port script fix finds no target in this copy's scripts (mirrored by EngineError.OverrideWarning).
  nonisolated static func overrideWarning(_ lines: [String]) -> String? {
    let miss = lines.filter { $0.hasPrefix("[Overrides] WARNING: ") && $0.contains(" is not in the loaded scripts") }
      .map { String($0.dropFirst(21).prefix { $0 != " " }) }
    return miss.isEmpty ? nil : "\(miss.count) of the port's fixes do not apply to this copy of the game (\(miss.joined(separator: ", "))), so those parts may not work as intended. The log has the details."
  }
  // DECISIONS 2026-12-15 "HP3 fonts": "[Font] WARNING: no <language> font on this computer: ..." when a CJK language's text
  // has no font of this computer (it draws as boxes). Mirrored by EngineError.FontWarning.
  nonisolated static func fontWarning(_ lines: [String]) -> String? {
    for l in lines where l.hasPrefix("[Font] WARNING: no ") {
      guard let r = l.range(of: " font on this computer") else { continue }
      let lang = String(l[l.index(l.startIndex, offsetBy: 19)..<r.lowerBound])
      return "No \(lang) font was found on this computer, so the game's \(lang) text shows as boxes. Install a font for it (for example Noto Sans CJK) and start the game again. The log has the details."
    }
    return nil
  }
  // The warning banner after a run (every tab): the override miss and the missing font, each on its own line (EngineError.RunWarning).
  nonisolated static func runWarning(_ lines: [String]) -> String? {
    let w = [overrideWarning(lines), fontWarning(lines)].compactMap { $0 }
    return w.isEmpty ? nil : w.joined(separator: "\n")
  }
  // The banner (author 2026-11-17): what happened in plain words, the engine's line on its own line; no file path ("Open log").
  nonisolated static func errorBanner(_ lines: [String], code: Int32) -> String {
    tr("The game stopped with an error (code %@).", "\(code)") + (errorLine(lines, code: code).map { "\n" + $0.trimmingCharacters(in: .whitespaces) } ?? "")
  }
  // The error banner's "Open log": that run's journal, else the console capture, else the logs folder (GameScope.logToOpen).
  func logToOpen(hp2: Bool) -> String {
    GameScope.logToOpen(Launcher.logsDir(hp2: hp2).path, console: Launcher.launchLog(hp2: hp2).path, before: hp2 ? hp2RunLogsBefore : runLogsBefore)
  }
  func openRunLog(hp2: Bool) {
    let f = logToOpen(hp2: hp2)
    if f == Launcher.logsDir(hp2: hp2).path { open(URL(fileURLWithPath: f)) } else { NSWorkspace.shared.open(URL(fileURLWithPath: f)) }
  }
  func openHp3RunLog() {
    let dir = Hp3Scope.logsDir(Launcher.defaultGameURL.path)
    let f = GameScope.logToOpen(dir, console: Hp3Scope.consoleLog(Launcher.launchLogURL.path), before: hp3RunLogsBefore)
    if f == dir { open(URL(fileURLWithPath: f)) } else { NSWorkspace.shared.open(URL(fileURLWithPath: f)) }
  }
  // The error banner's × (and pad B on its buttons): clears the shown error only (GameScope.dismiss).
  func dismissError() {
    if hp3Tab { (hp3Error, launcherError) = Hp3Scope.dismiss(hp3: hp3Error, launcher: launcherError); if hp3Error == nil { hp3RunError = nil }; return }
    (error, hp2Error, launcherError) = GameScope.dismiss(hp2Tab: hp2Tab, hp1: error, hp2: hp2Error, launcher: launcherError)
    if error == nil { runError = nil }
    if hp2Error == nil { hp2RunError = nil }
  }

  func resetSettings() {
    let a = NSAlert()
    a.messageText = tr("Reset settings?")
    a.informativeText = tr("Video, sound and control settings go back to the game's defaults. Saved games are kept. The old files are moved to HPEngineData/settings-backup.")
    a.addButton(withTitle: tr("Reset")); a.addButton(withTitle: tr("Cancel"))
    guard a.runModal() == .alertFirstButtonReturn else { return }
    let data = tabDataRoot.appendingPathComponent("HPEngineData")   // the selected tab's game (HP2, HP3: <HP2Data> / <HP3Data>)
    let fm = FileManager.default, bak = data.appendingPathComponent("settings-backup")
    let f = DateFormatter(); f.dateFormat = "yyyyMMdd-HHmmss"; let stamp = f.string(from: Date())
    for n in ["Default.ini", "DefUser.ini"] {  // the overlay HPEngine writes; the game's own ini files are never changed
      let u = data.appendingPathComponent(n), to = bak.appendingPathComponent("\(n).\(stamp)")
      guard fm.fileExists(atPath: u.path) else { continue }
      try? fm.createDirectory(at: bak, withIntermediateDirectories: true); try? fm.removeItem(at: to); try? fm.moveItem(at: u, to: to)
    }
  }

  // "Reset Gamepad Bindings". PAD RESET RULE (the same text in HP1.Core UEInput.Gamepad.cs and launcher/Desktop/Logic.cs
  // PadReset; the launchers edit the files, the engine only reads them): the engine's saved overlay lives in
  // <game>/HPEngineData — DefUser.ini for the User scope, Default.ini for the System scope. "Never rebound" = in DefUser.ini
  // no line of [Engine.Input] whose key starts with "Joy" (any case), and in Default.ini no GamepadBindingsSaved line in
  // [HPEngine]. Reset deletes exactly those lines and nothing else (bytes of every other line kept): the game's own
  // DefUser.ini (every Joy* line empty) shows through again and the engine's default pad bindings apply.
  nonisolated static func padDrop(_ text: String, section: String, key: (String) -> Bool) -> (text: String, removed: Int) {
    var kept: [String] = [], inside = false, removed = 0
    for l in text.components(separatedBy: "\n") {
      let t = l.trimmingCharacters(in: .whitespacesAndNewlines)
      if t.count >= 2, t.hasPrefix("["), t.hasSuffix("]") {
        inside = t.dropFirst().dropLast().trimmingCharacters(in: .whitespaces).caseInsensitiveCompare(section) == .orderedSame
      } else if inside, let eq = l.firstIndex(of: "="), eq != l.startIndex, key(l[..<eq].trimmingCharacters(in: .whitespaces)) { removed += 1; continue }
      kept.append(l)
    }
    return (kept.joined(separator: "\n"), removed)
  }
  // Lines a reset would remove (0 = nothing was rebound; the menu item stays enabled, author 2026-11-20). reset: also write the files back.
  nonisolated static func padRebound(game: URL, reset: Bool = false) -> Int {
    let rules: [(String, String, (String) -> Bool)] = [
      ("DefUser.ini", "Engine.Input", { $0.lowercased().hasPrefix("joy") }),
      ("Default.ini", "HPEngine", { $0.caseInsensitiveCompare("GamepadBindingsSaved") == .orderedSame }),
    ]
    var n = 0
    for (file, section, key) in rules {
      let u = game.appendingPathComponent("HPEngineData").appendingPathComponent(file)
      guard let d = FileManager.default.contents(atPath: u.path), let text = String(data: d, encoding: .isoLatin1) else { continue }  // Latin-1: every byte kept
      let r = padDrop(text, section: section, key: key)
      n += r.removed
      if reset && r.removed > 0 { try? r.text.data(using: .isoLatin1)?.write(to: u, options: .atomic) }
    }
    return n
  }
  func resetPad() {
    let a = NSAlert()
    a.messageText = tr("Reset gamepad bindings?")
    a.informativeText = tr("The gamepad buttons and the left stick go back to their default actions. Keyboard and mouse bindings and all other settings are kept.")
    a.addButton(withTitle: tr("Reset")); a.addButton(withTitle: tr("Cancel"))
    guard a.runModal() == .alertFirstButtonReturn else { return }
    _ = Launcher.padRebound(game: tabDataRoot, reset: true)   // the selected tab's game: the same rule for HP2 / HP3 (UEInput.Gamepad.cs, UEInput.Hp3Gamepad.cs)
  }

  // Removing the installed game (<root> = Application Support/HPEngine/game). keep: everything except Save/, HPEngineData/ and
  // Mods/ goes (HP1Setup merges Save/ and leaves HPEngineData/ alone on a reinstall); all: the whole root. The marker goes
  // FIRST (an interrupted removal reads as "not installed", never as a broken install). `dispose` takes each item (the app:
  // to the Trash, which moves a folder whole and never follows links inside it; --remove-game: deleted; removeItem does not
  // follow links either). `afterMarker`: a test hook (an error thrown there simulates a failure after the marker).
  nonisolated static let keptNames: Set<String> = ["save", "hpenginedata", "mods"]
  nonisolated static func removeGame(root: URL, all: Bool, dispose: (URL) throws -> Void, afterMarker: () throws -> Void = {}) throws {
    let fm = FileManager.default
    guard fm.fileExists(atPath: root.path) else { return }
    for m in [".hp1-installed", ".hp1-installing"] where fm.fileExists(atPath: root.appendingPathComponent(m).path) {
      try fm.removeItem(at: root.appendingPathComponent(m))
    }
    try afterMarker()
    if all { try dispose(root); return }
    for e in try fm.contentsOfDirectory(at: root, includingPropertiesForKeys: nil) where !keptNames.contains(e.lastPathComponent.lowercased()) {
      try dispose(e)
    }
  }

  func removeGame() {
    if hp3Tab && !Launcher.isInstalled(Launcher.hp3GameURL) {
      // HP3 played from a folder the player chose (no installed copy): forget the folder, its files untouched
      guard let r3 = hp3RootPath, !running, !playing else { return }
      let a = NSAlert()
      a.messageText = tr("Remove game?")
      a.informativeText = tr("HPEngine forgets the game folder %@. Its files are not touched; saved games and settings are kept.", r3)
      a.addButton(withTitle: tr("Remove")); a.addButton(withTitle: tr("Cancel"))
      guard a.runModal() == .alertFirstButtonReturn else { return }
      try? FileManager.default.removeItem(atPath: Hp3Scope.rootFile(Launcher.defaultGameURL.path))
      hp3RootPath = Launcher.hp3Root; return
    }
    let hp2 = hp2Tab, hp3 = hp3Tab, root = tabGameURL
    guard hp3 ? hp3RootPath != nil : hp2 ? hp2RootPath != nil : installed, !running, !playing else { return }
    if hp2 && !Launcher.isInstalled(root) {
      // HP2 played from a folder the player chose (no installed copy): forget the folder, its files untouched
      let a = NSAlert()
      a.messageText = tr("Remove game?")
      a.informativeText = tr("HPEngine forgets the game folder %@. Its files are not touched; saved games and settings are kept.", hp2RootPath ?? "")
      a.addButton(withTitle: tr("Remove")); a.addButton(withTitle: tr("Cancel"))
      guard a.runModal() == .alertFirstButtonReturn else { return }
      try? FileManager.default.removeItem(at: Launcher.hp2RootFile)
      hp2Page = "Main"; hp2Scan(); return
    }
    let a = NSAlert()
    a.messageText = tr("Remove game?")
    a.informativeText = tr("The installed game copy in %@ is moved to the Trash. Saved games, settings and mods are kept. Your own game files are not touched.", root.path)
    let cb = NSButton(checkboxWithTitle: tr("Also delete saved games, settings and mods"), target: nil, action: nil)
    cb.sizeToFit(); a.accessoryView = cb
    a.addButton(withTitle: tr("Remove")); a.addButton(withTitle: tr("Cancel"))
    guard a.runModal() == .alertFirstButtonReturn else { return }
    do {
      try Launcher.removeGame(root: root, all: cb.state == .on) { try FileManager.default.trashItem(at: $0, resultingItemURL: nil) }
      // a chosen HP2 folder (Change Game Folder…) is forgotten too, its files untouched: otherwise the tab falls back to it and
      // the removed game still shows as playable (author 2026-12-13)
      if hp2 { try? FileManager.default.removeItem(at: Launcher.hp2RootFile) }
      // HP2's saved games and settings live beside its install root (Hp2FrontEnd.saveDir, GameScope.dataDir)
      if hp2 && cb.state == .on {
        for d in [Hp2FrontEnd.saveDir(Launcher.defaultGameURL.path), GameScope.dataDir(Launcher.defaultGameURL.path, hp2: true)] where FileManager.default.fileExists(atPath: d) {
          try FileManager.default.trashItem(at: URL(fileURLWithPath: d), resultingItemURL: nil)
        }
      }
      // HP3 the same: a chosen folder forgotten; its saves, settings and logs in <HP3Data>/HPEngineData (Hp3Scope.dataDir)
      if hp3 { try? FileManager.default.removeItem(atPath: Hp3Scope.rootFile(Launcher.defaultGameURL.path)) }
      if hp3 && cb.state == .on && FileManager.default.fileExists(atPath: Hp3Scope.dataDir(Launcher.defaultGameURL.path)) {
        try FileManager.default.trashItem(at: URL(fileURLWithPath: Hp3Scope.dataDir(Launcher.defaultGameURL.path)), resultingItemURL: nil)
      }
      installed = Launcher.isInstalled(); edition = nil; step = -1; setupError(nil); warning = nil
    } catch {
      installed = Launcher.isInstalled()
      setupError(tr("Could not remove the game: %@", error.localizedDescription))
    }
    if hp2 { hp2Page = "Main"; hp2Scan() }
    if hp3 { hp3RootPath = Launcher.hp3Root }
  }

  func open(_ u: URL) {
    try? FileManager.default.createDirectory(at: u, withIntermediateDirectories: true)
    NSWorkspace.shared.open(u)
  }

  // ── Mods (hpengine/packaging/ModOverlay.cs): folders in game/Mods; game/HPEngineData/Mods.ini [Mods] Enabled=<name>
  // lines in order (a later mod wins). The list: enabled mods in that order, then the other folders by name.
  struct Mod: Identifiable, Equatable { let name: String; var enabled: Bool; var missing: Bool; var id: String { name } }
  static var modsIniURL: URL { settingsURL.appendingPathComponent("Mods.ini") }
  nonisolated static func modsIniURL(_ game: URL) -> URL { game.appendingPathComponent("HPEngineData/Mods.ini") }
  @Published var mods: [Mod] = []
  // The selected tab's mods, as launcher/Desktop/MainWindow.cs ModsGame / ModsData: HP1 game/Mods with
  // game/HPEngineData/Mods.ini; HP2 <its game folder>/Mods with <HP2Data>/HPEngineData/Mods.ini (the engine's InstallRoot.Hp2DataDir).
  var modsGame: URL? { hp2Tab ? Launcher.hp2Root.map { URL(fileURLWithPath: $0) } : Launcher.gameURL }
  var modsIni: URL { hp2Tab ? URL(fileURLWithPath: GameScope.dataDir(Launcher.defaultGameURL.path, hp2: true)).appendingPathComponent("Mods.ini") : Launcher.modsIniURL }

  nonisolated static func subfolders(_ dir: URL) -> [String] {
    ((try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: [.isDirectoryKey])) ?? [])
      .filter { !$0.lastPathComponent.hasPrefix(".") && ((try? $0.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) ?? false) }
      .map(\.lastPathComponent).sorted { $0.localizedCaseInsensitiveCompare($1) == .orderedAscending }
  }

  nonisolated static func modList(game: URL, ini: URL? = nil) -> [Mod] {
    let folders = subfolders(game.appendingPathComponent("Mods"))
    let on = enabledMods(ini: (try? String(contentsOf: ini ?? modsIniURL(game), encoding: .utf8)) ?? "")
    return on.map { n in Mod(name: folders.first { $0.caseInsensitiveCompare(n) == .orderedSame } ?? n, enabled: true,
                             missing: !folders.contains { $0.caseInsensitiveCompare(n) == .orderedSame }) }
      + folders.filter { f in !on.contains { $0.caseInsensitiveCompare(f) == .orderedSame } }.map { Mod(name: $0, enabled: false, missing: false) }
  }

  func loadMods() {
    loadLanguages()
    mods = modsGame.map { Launcher.modList(game: $0, ini: modsIni) } ?? []
    updateModsNotice()
    updateStartMaps()
  }

  // Add (button or a drop on the Mods page): the bundled HP1Setup --add-mod runs hpengine/packaging/ModInstall.cs, the
  // rule launcher/Desktop calls directly (ModsIni.Add); the mod is listed switched off. One source after the other.
  @Published var addingMod = false
  nonisolated static func addModArguments(install: String, source: String) -> [String] { ["--add-mod", install, source] }
  // HP1Setup's answer: "MOD <name>" -> nil; "ERROR add_mod <why>" -> the page's error (launcher/Desktop/Logic.cs ModsIni.Add's text).
  nonisolated static func addModError(_ out: String) -> String? {
    let lines = out.components(separatedBy: "\n")
    if lines.contains(where: { $0.hasPrefix("MOD ") }) { return nil }
    if let e = lines.first(where: { $0.hasPrefix("ERROR add_mod ") }) { return tr("Could not add the mod: %@", String(e.dropFirst(14))) }
    return tr("Could not add the mod: the setup stopped unexpectedly.")
  }
  func addMods(_ urls: [URL]) {
    guard let game = modsGame, !urls.isEmpty, !playing, !addingMod, unquarantine() else { return }
    addingMod = true
    let tool = Launcher.runtimeURL.appendingPathComponent("HP1Setup"), hp2 = hp2Tab
    DispatchQueue.global().async {
      var failed: String?
      for u in urls { if let e = Launcher.runAddMod(tool: tool, install: game.path, source: u.path) { failed = e; break } }
      DispatchQueue.main.async {
        MainActor.assumeIsolated {
          self.addingMod = false
          if hp2 { self.hp2Error = failed } else { self.error = failed }
          self.loadMods()
        }
      }
    }
  }
  // One HP1Setup --add-mod run (blocking: off the main thread); nil: added, else the page's error.
  nonisolated static func runAddMod(tool: URL, install: String, source: String) -> String? {
    let p = Process(), pipe = Pipe()
    p.executableURL = tool; p.arguments = addModArguments(install: install, source: source)
    p.standardInput = FileHandle.nullDevice; p.standardOutput = pipe; p.standardError = pipe
    do { try p.run() } catch { return tr("Could not add the mod: %@", error.localizedDescription) }
    let out = String(decoding: pipe.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
    p.waitUntilExit()
    return addModError(out)
  }
  func chooseMods() {
    let p = NSOpenPanel()
    p.canChooseDirectories = true; p.canChooseFiles = true; p.allowsMultipleSelection = true
    p.message = tr("A mod's folder, or its archive (.zip, .7z, .rar)")
    if p.runModal() == .OK { addMods(p.urls) }
  }

  // Remove: asked first; switched off in Mods.ini, then its folder goes to the Trash (as launcher/Desktop ModsIni.Remove).
  func removeMod(_ name: String) {
    guard let game = modsGame, !playing else { return }
    let a = NSAlert()
    a.messageText = tr("Remove mod?")
    a.informativeText = tr("Remove the mod %@? Its folder is moved to the Trash.", name)
    a.addButton(withTitle: tr("Remove")); a.addButton(withTitle: tr("Cancel"))
    guard a.runModal() == .alertFirstButtonReturn else { return }
    mods.removeAll { $0.name == name }
    saveMods()
    if let dir = Launcher.child(game.appendingPathComponent("Mods"), name, dir: true) {
      do { try FileManager.default.trashItem(at: dir, resultingItemURL: nil) } catch { setupError(tr("Could not remove the mod: %@", error.localizedDescription)) }
    }
    loadMods()
  }

  // ── Game language (NOT ORIGINAL): the languages of the installed data, chosen as the Windows/Linux Launcher does. The
  // rule's owner is hpengine/packaging/GameLanguage.cs (the engine places the chosen folder's files, ModOverlay); this
  // MIRRORS its listing and its write of HPEngineData/Default.ini, byte for byte (launcher/test_update.sh runs both on the
  // same folders and compares): each System/ and System/<digits>/ Default.ini's [Engine.Engine] Language (FConfigFile::Read:
  // no comments, no trimming, quotes stripped, the last duplicate wins; UTF-16 with a BOM, else ISO-8859-1), a 2-4 letter
  // code, the first folder of a code wins, by label without case; the choice writes [HPEngine] DataLanguage, [Engine.Engine]
  // Language and [HPBase.baseNarrator] CurLanguageName = the name in capitals, other lines kept, ISO-8859-1.
  // languages: HP2/HP3's Languages/<code> folder (setup's other disc languages; GameLanguage.cs), value: Language= as spelled there.
  struct LanguageChoice: Equatable { let code: String; let label: String; let folder: String?; var languages: String? = nil; var value: String? = nil }
  nonisolated static let languageDefault = "Game default"
  nonisolated static let languageNames: [String: String] = [
    "eng": "English", "int": "English", "fin": "Finnish", "dan": "Danish", "swe": "Swedish", "nor": "Norwegian",
    "fra": "French", "fre": "French", "deu": "German", "ger": "German", "ita": "Italian", "esn": "Spanish", "esp": "Spanish", "spa": "Spanish",
    "rus": "Russian", "pol": "Polish", "hun": "Hungarian", "por": "Portuguese", "bra": "Portuguese (Brazil)", "dut": "Dutch", "nld": "Dutch", "cze": "Czech",
    "jap": "Japanese", "kor": "Korean", "tha": "Thai",
    "sim": "Chinese (Simplified)", "tra": "Chinese (Traditional)", "usa": "English",
  ]
  // The settings overlay: <data>/Default.ini (HP2 / HP3 keep their data apart from the install), else <game>/HPEngineData.
  nonisolated static func languageSettings(_ game: URL, data: URL? = nil) -> URL {
    data?.appendingPathComponent("Default.ini") ?? game.appendingPathComponent("HPEngineData/Default.ini")
  }
  nonisolated static func loadIni(_ u: URL) -> String? {
    guard let d = FileManager.default.contents(atPath: u.path) else { return nil }
    let b = [UInt8](d)
    if b.count > 1 && b.count % 2 == 0 && b[0] == 0xff && b[1] == 0xfe { return String(data: d.dropFirst(2), encoding: .utf16LittleEndian) }
    if b.count > 1 && b.count % 2 == 0 && b[0] == 0xfe && b[1] == 0xff { return String(data: d.dropFirst(2), encoding: .utf16BigEndian) }
    return String(data: d, encoding: .isoLatin1)
  }
  nonisolated static func iniValue(_ text: String, _ section: String, _ key: String) -> String? {
    var inside = false, value: String? = nil
    for line in text.components(separatedBy: CharacterSet(charactersIn: "\r\n")) where !line.isEmpty {
      if line.hasPrefix("[") && line.hasSuffix("]") {
        inside = String(line.dropFirst().dropLast()).caseInsensitiveCompare(section) == .orderedSame; continue
      }
      guard inside, let eq = line.firstIndex(of: "="), String(line[..<eq]).caseInsensitiveCompare(key) == .orderedSame else { continue }
      var v = String(line[line.index(after: eq)...])
      if v.count > 1 && v.hasPrefix("\"") && v.hasSuffix("\"") { v = String(v.dropFirst().dropLast()) }
      value = v
    }
    return value
  }
  nonisolated static func languages(game: URL) -> [LanguageChoice] {
    guard let system = child(game, "System", dir: true) else { return [] }
    let numbered = entries(system).filter { isDir($0) && !$0.lastPathComponent.isEmpty && $0.lastPathComponent.allSatisfy { ("0"..."9").contains($0) } }
      .sorted { $0.lastPathComponent.unicodeScalars.lexicographicallyPrecedes($1.lastPathComponent.unicodeScalars) }
    var choices: [LanguageChoice] = []
    for dir in [system] + numbered {
      guard let ini = child(dir, "Default.ini", dir: false), let text = loadIni(ini),
            let code = iniValue(text, "Engine.Engine", "Language")?.lowercased(),
            (2...4).contains(code.count), code.unicodeScalars.allSatisfy({ ("a"..."z").contains($0) }),
            !choices.contains(where: { $0.code == code }) else { continue }
      choices.append(LanguageChoice(code: code, label: languageNames[code] ?? code, folder: dir == system ? nil : dir.lastPathComponent))
    }
    if let languages = child(game, "Languages", dir: true) {
      for dir in entries(languages).filter(isDir).sorted(by: { $0.lastPathComponent.unicodeScalars.lexicographicallyPrecedes($1.lastPathComponent.unicodeScalars) }) {
        guard let s = child(dir, "System", dir: true), let ini = child(s, "Default.ini", dir: false), let text = loadIni(ini),
              let value = iniValue(text, "Engine.Engine", "Language") else { continue }
        let code = value.lowercased()
        guard (2...4).contains(code.count), code.unicodeScalars.allSatisfy({ ("a"..."z").contains($0) }), !choices.contains(where: { $0.code == code }) else { continue }
        choices.append(LanguageChoice(code: code, label: languageNames[code] ?? code, folder: nil, languages: dir.lastPathComponent, value: value))
      }
    }
    return choices.enumerated().sorted { a, b in   // stable, as Enumerable.OrderBy with StringComparer.OrdinalIgnoreCase
      let x = a.element.label.uppercased(), y = b.element.label.uppercased()
      return x != y ? x.unicodeScalars.lexicographicallyPrecedes(y.unicodeScalars) : a.offset < b.offset
    }.map(\.element)
  }
  nonisolated static func selectedLanguage(game: URL, data: URL? = nil) -> String? {
    loadIni(languageSettings(game, data: data)).flatMap { iniValue($0, "HPEngine", "DataLanguage") }
  }
  // GameLanguage.Set: the section's key replaced (or added at the section's end, or a new section), other lines kept.
  nonisolated static func iniSet(_ text: String, _ section: String, _ key: String, _ value: String?) -> String {
    let nl = text.contains("\r\n") ? "\r\n" : "\n"
    var lines = text.components(separatedBy: "\n").map { l in var l = l; while l.hasSuffix("\r") { l.removeLast() }; return l }
    if lines.last == "" { lines.removeLast() }
    var result: [String] = [], inside = false, placed = false, found = false
    func place() { if !placed, let value { result.append(key + "=" + value) }; placed = true }
    for line in lines {
      let t = line.trimmingCharacters(in: .whitespacesAndNewlines)
      if t.hasPrefix("[") {
        if inside { place() }
        inside = t.caseInsensitiveCompare("[" + section + "]") == .orderedSame; found = found || inside
      }
      if inside, let eq = t.firstIndex(of: "="), eq != t.startIndex,
         t[..<eq].trimmingCharacters(in: .whitespacesAndNewlines).caseInsensitiveCompare(key) == .orderedSame { place(); continue }
      result.append(line)
    }
    if inside { place() }
    if !found, let value { if !result.isEmpty { result.append("") }; result.append("[" + section + "]"); result.append(key + "=" + value) }
    return result.joined(separator: nl) + nl
  }
  struct LanguageError: Error { let text: String }
  // GameLanguage.Save: a refused write (read-only Default.ini or folder) is not an error thrown, as Core's UEConfig.FileStore:
  // the file stays as it was, no temporary file is left, the answer is false (replaceItemAt refuses a read-only file).
  @discardableResult
  nonisolated static func saveLanguage(game: URL, data: URL? = nil, _ code: String?) throws -> Bool {
    var choice: LanguageChoice? = nil
    if let code {
      guard let c = languages(game: game).first(where: { $0.code == code }) else { throw LanguageError(text: "The selected language is no longer installed: " + code) }
      choice = c
    }
    let u = languageSettings(game, data: data)
    var text = FileManager.default.fileExists(atPath: u.path) ? (loadIni(u) ?? "") : ""
    text = iniSet(text, "HPEngine", "DataLanguage", choice?.code)
    text = iniSet(text, "Engine.Engine", "Language", choice.map { $0.value ?? $0.code })
    if child(game, "Languages", dir: true) == nil {   // HP1 only (an install with Languages/ is HP2's or HP3's)
      text = iniSet(text, "HPBase.baseNarrator", "CurLanguageName", choice.flatMap { languageNames[$0.code]?.uppercased() })
    }
    let temp = URL(fileURLWithPath: u.path + ".language-new")
    do {
      try FileManager.default.createDirectory(at: u.deletingLastPathComponent(), withIntermediateDirectories: true)
      try text.data(using: .isoLatin1, allowLossyConversion: true)!.write(to: temp)
      if FileManager.default.fileExists(atPath: u.path) { _ = try FileManager.default.replaceItemAt(u, withItemAt: temp) }
      else { try FileManager.default.moveItem(at: temp, to: u) }
      return true
    } catch {
      try? FileManager.default.removeItem(at: temp)
      return false
    }
  }
  nonisolated static let languageNotWritable = "HPEngineData/Default.ini is not writable"
  // The chooser's entries: "Game default" (nil), the languages, and a pick whose folder is gone ("Unavailable (<code>)").
  nonisolated static func languageEntries(_ langs: [LanguageChoice], selected: String?) -> [(code: String?, label: String)] {
    var e: [(code: String?, label: String)] = [(nil, languageDefault)] + langs.map { ($0.code, $0.label) }
    if let s = selected, !s.isEmpty, !langs.contains(where: { $0.code == s }) { e.append((s, "Unavailable (\(s))")) }
    return e
  }
  // The Game card's edition text with a multilingual data set (launcher/Desktop/Logic.cs EditionLabel.Describe).
  nonisolated static func editionDisplay(_ edition: String, _ langs: [LanguageChoice]) -> (name: String, detail: String?) {
    let parts = edition.components(separatedBy: ": ")
    let name = parts.count > 1 ? parts.dropLast().joined(separator: ": ") : edition
    if langs.count < 2 { return (name, nil) }
    let nordic = Set(langs.map { $0.code.lowercased() }) == ["dan", "eng", "fin", "nor", "swe"]
    let detail = (name.isEmpty ? "" : "Engine family: \(name). ") + "Languages: " + langs.map(\.label).joined(separator: ", ") + "."
    return (nordic ? "Nordic multilingual data" : "Multilingual game data", detail)
  }
  @Published var languageList: [LanguageChoice] = []
  @Published var language: String?
  func loadLanguages() {
    languageList = installed ? Launcher.languages(game: Launcher.gameURL) : []
    language = installed ? Launcher.selectedLanguage(game: Launcher.gameURL) : nil
  }
  func setLanguage(_ code: String?) {
    guard !playing, !running, code != language else { return }
    do { error = try Launcher.saveLanguage(game: Launcher.gameURL, code) ? nil : tr("Could not change game language: %@", Launcher.languageNotWritable) }
    catch let e as LanguageError { error = tr("Could not change game language: %@", e.text) }
    catch { self.error = tr("Could not change game language: %@", error.localizedDescription) }
    loadLanguages()
  }

  // ── Start map, next to Play: the maps the enabled mods ADD to the game (community map mods; the original starts
  // them with `HP.exe <map>`). Not saved between Launcher runs; with no such map the choice is not shown. Texts and
  // arguments as launcher/Desktop/Logic.cs StartMap.
  // addedMaps MIRRORS hpengine/packaging/ModOverlay.cs AddedMaps (the owner of the rule; with Collect and ExtDirs there):
  // per enabled mod, in order, a file in a subfolder keeps its path and a flat file goes to the game directory of its
  // extension (System/Default.ini, else System/0/Default.ini: [Core.System] Paths=../<Dir>/*.<ext>, the first line for
  // an extension wins, Save never; .int -> System); hidden files do not count. A start map is Maps/<name>.unr (no deeper)
  // with no file of that path in the install, without case; a map two mods add is the later mod's; by name. None
  // while the engine would refuse the mods (a mod without game files or folder, flat files without Default.ini).
  struct StartMap: Equatable { let mod: String; let map: String }
  @Published var startMaps: [StartMap] = []
  @Published var startMap: String?   // nil: "Game (normal start)"
  static let startMapTitle = "Start map", startMapGame = "Game (normal start)"

  func updateStartMaps() {
    startMaps = Launcher.addedMaps(game: Launcher.gameURL)
    startMap = Launcher.keptStartMap(startMap, startMaps)
  }
  // The chosen map while it is still in the list, else the normal start.
  nonisolated static func keptStartMap(_ chosen: String?, _ maps: [StartMap]) -> String? {
    maps.contains { $0.map == chosen } ? chosen : nil
  }
  // The entries after "Game": the map name, with its mod when the maps come from several mods.
  nonisolated static func startMapLabels(_ maps: [StartMap]) -> [String] {
    let several = Set(maps.map { $0.mod.lowercased() }).count > 1
    return maps.map { several ? "\($0.map)  (\($0.mod))" : $0.map }
  }
  // The engine's arguments for Play; map nil: the normal start (no --map).
  // --launched-by-launcher: the engine shows no error dialog of its own, this window does (hpengine/packaging/FatalDialog.cs)
  nonisolated static func playArguments(game: URL, map: String?) -> [String] {
    ["--root", game.path, "--launched-by-launcher"] + (map.map { ["--map", $0] } ?? [])
  }

  // Prepare's placement (hpengine/packaging/ModOverlay.cs Collect): per enabled mod, in order, the game path of each of
  // its files ("Dir/sub/name" as spelled in the mod; a flat file under the game directory of its extension). nil while
  // the engine would refuse the mods (a mod without folder or game files, flat files without Default.ini).
  nonisolated static func entries(_ dir: URL) -> [URL] {
    (try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: [.isDirectoryKey])) ?? []
  }
  nonisolated static func isDir(_ u: URL) -> Bool { (try? u.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) ?? false }
  nonisolated static func child(_ dir: URL, _ name: String, dir wantDir: Bool) -> URL? {
    entries(dir).first { $0.lastPathComponent.caseInsensitiveCompare(name) == .orderedSame && isDir($0) == wantDir }
  }
  // Lua mods (NOT ORIGINAL (Lua)): a main.lua directly in the folder. Its .lua files and mod.ini are not for the game.
  // MIRRORS hpengine/packaging/ModOverlay.cs IsLuaMod / IsLua and Mods.cs ModsIni.OtherGame (the owners).
  nonisolated static func isLuaMod(_ dir: URL) -> Bool { child(dir, "main.lua", dir: false) != nil }
  nonisolated static func isLua(_ file: URL) -> Bool { file.pathExtension.lowercased() == "lua" }
  nonisolated static func runsScripts(game: URL, mod: String) -> Bool { child(game.appendingPathComponent("Mods"), mod, dir: true).map(isLuaMod) ?? false }
  // The line of a mod whose mod.ini names other games than this one (1 or 2), or of a Lua mod that names none (HP2's); nil: none.
  nonisolated static func otherGame(game: URL, _ number: Int, mod: String) -> String? {
    guard let dir = child(game.appendingPathComponent("Mods"), mod, dir: true) else { return nil }
    var games = isLuaMod(dir) ? ["HP2"] : []
    if let ini = child(dir, "mod.ini", dir: false), let d = try? Data(contentsOf: ini), d.count <= 64 << 10 {
      var inMod = false
      for raw in String(decoding: d, as: UTF8.self).components(separatedBy: .newlines) {
        let line = raw.trimmingCharacters(in: .whitespaces)
        if line.hasPrefix("[") { inMod = line.lowercased() == "[mod]"; continue }
        guard inMod, let eq = line.firstIndex(of: "="), line[..<eq].trimmingCharacters(in: .whitespaces).lowercased() == "game" else { continue }
        games = line[line.index(after: eq)...].components(separatedBy: ",").map { $0.trimmingCharacters(in: .whitespaces).uppercased() }.filter { !$0.isEmpty }
      }
    }
    guard !games.isEmpty, games.allSatisfy({ ["HP1", "HP2", "HP3"].contains($0) }), !games.contains("HP\(number)") else { return nil }
    return tr("%@ is made for %@, not for this game", mod, games.joined(separator: ", "))
  }
  // names: these mods instead of the enabled ones.
  nonisolated static func placedFiles(game: URL, ini: URL? = nil, names: [String]? = nil) -> [(mod: String, rels: [String])]? {
    let fm = FileManager.default
    let mods = names ?? modList(game: game, ini: ini).filter(\.enabled).map(\.name)
    if mods.isEmpty { return [] }
    // extension (lower case, with the dot) -> game directory, for flat files; nil: no Default.ini
    var flatDirs: [String: String]?
    if let system = child(game, "System", dir: true),
       let ini = child(system, "Default.ini", dir: false) ?? child(system, "0", dir: true).flatMap({ child($0, "Default.ini", dir: false) }),
       let text = try? String(contentsOf: ini, encoding: .isoLatin1) {
      var map = [".int": "System"], inside = false
      for raw in text.components(separatedBy: .newlines) {
        let line = raw.trimmingCharacters(in: .whitespaces)
        if line.hasPrefix("[") { inside = line.caseInsensitiveCompare("[Core.System]") == .orderedSame; continue }
        guard inside, line.lowercased().hasPrefix("paths=") else { continue }
        let parts = line.dropFirst(6).replacingOccurrences(of: "\\", with: "/").components(separatedBy: "/")   // ../System/*.u
        guard parts.count == 3, parts[0] == "..", parts[2].hasPrefix("*.") else { continue }
        let ext = String(parts[2].dropFirst()).lowercased()
        if map[ext] == nil && parts[1].lowercased() != "save" { map[ext] = parts[1] }
      }
      flatDirs = map
    }
    var placed: [(mod: String, rels: [String])] = []
    for m in mods {
      var rels: [String] = []
      guard let folder = child(game.appendingPathComponent("Mods"), m, dir: true) else { return nil }
      let lua = isLuaMod(folder)
      for e in entries(folder) {
        if lua && !isDir(e) && (isLua(e) || e.lastPathComponent.lowercased() == "mod.ini") { continue }
        if isDir(e) {
          for case let f as URL in fm.enumerator(at: e, includingPropertiesForKeys: [.isRegularFileKey]) ?? FileManager.DirectoryEnumerator()
          where ((try? f.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile) ?? false) && !f.lastPathComponent.hasPrefix(".") && !(lua && isLua(f)) {
            rels.append(([e.lastPathComponent] + f.pathComponents.dropFirst(e.pathComponents.count)).joined(separator: "/"))
          }
        } else if !e.lastPathComponent.hasPrefix(".") {
          guard let flatDirs else { return nil }
          guard let to = flatDirs["." + e.pathExtension.lowercased()] else { continue }
          rels.append(to + "/" + e.lastPathComponent)
        }
      }
      if rels.isEmpty && !lua { return nil }
      placed.append((m, rels))
    }
    return placed
  }

  // Whether the mod can change what a save's script check compares: it places a script package System/<name>.u
  // (<name>.<lang>_u), or a map Maps/<name>.unr that defines a class. Unknown (no folder, cannot be placed, unreadable):
  // true. MIRRORS ModOverlay.ChangesScripts (the owner).
  nonisolated static func changesScripts(game: URL, mod: String) -> Bool {
    guard let rels = placedFiles(game: game, names: [mod])?.first?.rels,
          let folder = child(game.appendingPathComponent("Mods"), mod, dir: true) else { return true }
    for rel in rels {
      let p = rel.lowercased().components(separatedBy: "/")
      guard p.count == 2 else { continue }
      let ext = (p[1] as NSString).pathExtension
      if p[0] == "system" && (ext == "u" || ext.hasSuffix("_u")) { return true }
      guard p[0] == "maps" && (ext == "unr" || ext.hasSuffix("_unr")) else { continue }
      // a file of a subfolder lies at its game path, a flat one by its name
      let files = [rel, (rel as NSString).lastPathComponent].map { folder.appendingPathComponent($0) }
        .filter { FileManager.default.fileExists(atPath: $0.path) }
      if files.isEmpty || files.contains(where: { definesClass($0) != false }) { return true }
    }
    return false
  }
  // Whether the package's export table has a class (class index 0, with a super class); nil: not a package or cut short.
  nonisolated static func definesClass(_ file: URL) -> Bool? {
    guard let b = try? Data(contentsOf: file, options: .mappedIfSafe) else { return nil }
    var p = 0
    func byte() -> Int? {
      guard p >= 0, p < b.count else { return nil }
      defer { p += 1 }
      return Int(b[b.startIndex + p])
    }
    func i32() -> Int? {
      var v: UInt32 = 0
      for i in 0..<4 { guard let c = byte() else { return nil }; v |= UInt32(c) << (8 * i) }
      return Int(Int32(bitPattern: v))
    }
    func index() -> Int? {   // FCompactIndex
      guard let first = byte() else { return nil }
      var v = first & 0x3f, shift = 6, more = first & 0x40 != 0
      while more && shift < 32 { guard let c = byte() else { return nil }; v |= (c & 0x7f) << shift; shift += 7; more = c & 0x80 != 0 }
      return first & 0x80 != 0 ? -v : v
    }
    guard i32() == Int(Int32(bitPattern: 0x9E2A_83C1)) else { return nil }
    p = 20
    guard let count = i32(), let offset = i32(), offset >= 0 else { return nil }
    p = offset
    for _ in 0..<max(count, 0) {
      guard let cls = index(), let sup = index(), i32() != nil, index() != nil, i32() != nil, let size = index() else { return nil }
      if size > 0 && index() == nil { return nil }
      if cls == 0 && sup != 0 { return true }
    }
    return false
  }

  nonisolated static func addedMaps(game: URL) -> [StartMap] {
    guard let placed = placedFiles(game: game) else { return [] }
    let shipped = Set(entries(game).filter { isDir($0) && $0.lastPathComponent.lowercased() == "maps" }.flatMap(entries)
      .filter { !isDir($0) }.map { $0.lastPathComponent.lowercased() })
    var maps: [String: StartMap] = [:]
    for (mod, rels) in placed {
      for rel in rels {
        let parts = rel.components(separatedBy: "/")
        guard parts.count == 2, parts[0].lowercased() == "maps", parts[1].lowercased().hasSuffix(".unr"), !shipped.contains(parts[1].lowercased()) else { continue }
        maps[parts[1].lowercased()] = StartMap(mod: mod, map: String(parts[1].dropLast(4)))
      }
    }
    return maps.values.sorted { $0.map.uppercased() < $1.map.uppercased() }   // as StringComparer.OrdinalIgnoreCase
  }

  // Two enabled mods with a file at the same game path: the later mod's file is used. One line per (earlier, later) pair
  // in mod order, the paths without case. MIRRORS ModOverlay.Conflicts (the owner) and launcher/Desktop/Logic.cs
  // ModsIni.Conflicts (the texts).
  nonisolated static func conflictLines(game: URL, ini: URL? = nil) -> [String] {
    guard let placed = placedFiles(game: game, ini: ini), placed.count > 1 else { return [] }
    var owner: [String: Int] = [:], pairs: [(earlier: Int, later: Int, files: [String])] = []
    for (i, p) in placed.enumerated() {
      for rel in p.rels {
        let key = rel.lowercased()   // without case, as Prepare places it
        if let j = owner[key], j != i {
          if let at = pairs.firstIndex(where: { $0.earlier == j && $0.later == i }) { pairs[at].files.append(rel) } else { pairs.append((j, i, [rel])) }
        }
        owner[key] = i
      }
    }
    return pairs.map { p in
      let files = p.files.sorted { $0.uppercased() < $1.uppercased() }, later = placed[p.later].mod
      return "\(later) and \(placed[p.earlier].mod) both have "
        + (files.count == 1 ? files[0] : "\(files[0]) and \(files.count - 1) more file" + (files.count == 2 ? "" : "s"))
        + ": the game uses \(later)'s (later in the order)"
    }
  }

  // The apply order of an enabled mod (1 first; a higher number wins a file both have); nil for a disabled one.
  // As launcher/Desktop/MainWindow.cs ModOrder_ and Logic.cs ModsIni.OrderHint.
  nonisolated static let orderHint = "Enabled mods apply in number order: a higher number wins"
  // HP2: a mod made for a newer HP2 engine (a package above HP2's retail format) does not run. MIRROR of
  // hpengine/packaging/ModOverlay.cs Hp2PackageVersion / NewerHp2Engine / NewerPackage (Core's UEGameProfile.MaxPackageVersion
  // owns the number); launcher/test_update.sh compares --newer-package with the owner.
  nonisolated static let hp2PackageVersion = 79
  nonisolated static func newerHp2Engine(_ mod: String) -> String { "\(mod) was made for a newer HP2 engine and does not run in HPEngine" }
  // Every non-hidden file of the mod folder, any depth, in path order: the first Unreal package above max, "<rel> (version <n>)".
  nonisolated static func newerPackage(modDir: URL, max: Int) -> String? {
    let fm = FileManager.default, base = modDir.standardizedFileURL.path
    var files: [String] = []
    for case let f as URL in fm.enumerator(at: modDir, includingPropertiesForKeys: [.isRegularFileKey]) ?? FileManager.DirectoryEnumerator()
    where (try? f.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile) ?? false {
      let rel = String(f.standardizedFileURL.path.dropFirst(base.count + 1))
      if !rel.split(separator: "/").contains(where: { $0.hasPrefix(".") }) { files.append(rel) }
    }
    for rel in files.sorted(by: { Array($0.utf16).lexicographicallyPrecedes(Array($1.utf16)) }) {
      guard let h = FileHandle(forReadingAtPath: base + "/" + rel) else { continue }
      let b = [UInt8]((try? h.read(upToCount: 6)) ?? Data()); try? h.close()
      guard b.count == 6, b[0] == 0xC1, b[1] == 0x83, b[2] == 0x2A, b[3] == 0x9E else { continue }
      let v = Int(b[4]) | Int(b[5]) << 8
      if v > max { return "\(rel) (version \(v))" }
    }
    return nil
  }
  // HP2 only: the line under a mod on the Mods page (launcher/Desktop/Logic.cs ModsIni.NewerEngine); nil: none.
  nonisolated static func newerEngineLine(game: URL, mod: String) -> String? {
    guard let dir = child(game.appendingPathComponent("Mods"), mod, dir: true), newerPackage(modDir: dir, max: hp2PackageVersion) != nil else { return nil }
    return newerHp2Engine(mod)
  }

  // The empty Mods page (launcher/Desktop/Logic.cs ModsIni.NoMods).
  nonisolated static let noModsText = "No mods yet. Drop a mod's folder or archive (.zip, .7z, .rar) here, or use Add Mod; it shows up here to switch on and off."
  func openModsFolder() {
    guard let game = modsGame else { return }
    let dir = game.appendingPathComponent("Mods")
    try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
    open(dir)
  }
  nonisolated static func orderNumber(_ mods: [Mod], _ m: Mod) -> Int? { mods.filter(\.enabled).firstIndex(of: m).map { $0 + 1 } }

  // Why Play cannot start: enabled mods whose folder is gone (the engine would stop with exit code 5); nil: none.
  // Same texts as launcher/Desktop/Logic.cs ModsIni.Missing.
  nonisolated static func missingText(_ mods: [Mod]) -> String? {
    let gone = mods.filter { $0.enabled && $0.missing }.map(\.name)
    guard let first = gone.first else { return nil }
    if gone.count == 1 { return tr("The mod %@ is on, but its folder is gone. Turn off %@ or put its folder back into Mods.", first, first) }
    let all = gone.dropLast().joined(separator: ", ") + tr(" and ") + gone.last!
    return tr("The mods %@ are on, but their folders are gone. Turn off %@ or put their folders back into Mods.", all, all)
  }

  // One line per enabled mod with files the game never opens: files in a subfolder of the mod that is not a game
  // directory of the install (a mod unpacked one level too deep). Same rule as ModOverlay.Result.Misplaced and
  // launcher/Desktop/Logic.cs ModsIni.Misplaced.
  nonisolated static func misplacedLines(game: URL, mods: [Mod]) -> [String] {
    let fm = FileManager.default
    let gameDirs = subfolders(game).map { $0.lowercased() }.filter { !["mods", "hpenginedata", "hpengine"].contains($0) }
    var lines: [String] = []
    for m in mods where m.enabled && !m.missing {
      let dir = game.appendingPathComponent("Mods").appendingPathComponent(m.name), lua = isLuaMod(dir)
      var n = 0
      for sub in ((try? fm.contentsOfDirectory(at: dir, includingPropertiesForKeys: [.isDirectoryKey])) ?? [])
      where ((try? sub.resourceValues(forKeys: [.isDirectoryKey]).isDirectory) ?? false) && !gameDirs.contains(sub.lastPathComponent.lowercased()) {
        for case let f as URL in fm.enumerator(at: sub, includingPropertiesForKeys: [.isRegularFileKey]) ?? FileManager.DirectoryEnumerator()
        where ((try? f.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile) ?? false) && !f.lastPathComponent.hasPrefix(".") && !(lua && isLua(f)) { n += 1 }
      }
      if n > 0 {
        lines.append((n == 1 ? "1 file of \(m.name) is" : "\(n) files of \(m.name) are")
          + " not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/\(m.name)")
      }
    }
    return lines
  }

  // On: last of the enabled (it wins); off: first of the disabled.
  func setMod(_ name: String, _ on: Bool) {
    guard let i = mods.firstIndex(where: { $0.name == name }) else { return }
    var m = mods.remove(at: i); m.enabled = on
    mods.insert(m, at: mods.filter(\.enabled).count)
    saveMods()
  }

  func moveMod(_ name: String, by d: Int) {
    let on = mods.filter(\.enabled)
    guard let i = on.firstIndex(where: { $0.name == name }), on.indices.contains(i + d) else { return }
    mods.swapAt(i, i + d)
    saveMods()
  }

  // ── Mods notice: which of the player's slots were saved with another mod set than the enabled one. A slot is
  // game/Save/save<N>.hp1sav, N = 0..5, shown in the game as Slot N+1 (FESlotPage: SetText(I + 1)); the level-start autosave
  // save99 is not a slot. The mod names are read from the save itself, without the engine (HP1.Core UELevelRuntime.SaveGame.cs,
  // format 5): string "HP1SAV" (BinaryWriter: 7-bit length + UTF-8), int32 version, int32 count, count strings, in order.
  // Versions 1..4 carry none: saved without mods, and the game refuses such a save while mods are on (no level-entry progress
  // to restart with). A file that does not read (damaged, newer version) is unknown: no line. A level can restart only when
  // script packages differ (whether it does is Core's comparison of both, D-95, not known here: "may"), so of both mod lists only the mods that can change them are compared (in order; changesScripts,
  // of the mod folder as it is now); an older save is refused with any mod on. Same rules as
  // launcher/Desktop/Logic.cs ModsNotice.
  @Published var modsNotice: [String] = []
  struct SlotMods: Equatable { var mods: [String]; var legacy: Bool }
  nonisolated static func readSlot(_ b: [UInt8]) -> SlotMods? {
    var p = 0
    func int7() -> Int? {
      var v = 0, shift = 0
      while shift < 35 {
        guard p < b.count else { return nil }
        let c = b[p]; p += 1; v |= Int(c & 0x7f) << shift
        if c & 0x80 == 0 { return v <= Int(Int32.max) ? v : nil }
        shift += 7
      }
      return nil
    }
    func str() -> String? {
      guard let n = int7(), n <= b.count - p, let s = String(bytes: b[p..<p + n], encoding: .utf8) else { return nil }
      p += n; return s
    }
    func i32() -> Int? {
      guard b.count - p >= 4 else { return nil }
      let v = Int32(bitPattern: UInt32(b[p]) | UInt32(b[p + 1]) << 8 | UInt32(b[p + 2]) << 16 | UInt32(b[p + 3]) << 24)
      p += 4; return Int(v)
    }
    guard str() == "HP1SAV", let ver = i32(), (1...7).contains(ver) else { return nil }
    if ver < 5 { return SlotMods(mods: [], legacy: true) }
    guard let count = i32(), (0...256).contains(count) else { return nil }
    var mods: [String] = []
    for _ in 0..<count { guard let m = str() else { return nil }; mods.append(m) }
    return SlotMods(mods: mods, legacy: false)
  }
  nonisolated static func noticeLines(enabled: [String], slots: [(Int, SlotMods?)], changesScripts: (String) -> Bool) -> [String] {
    var restart: [Int] = [], legacy: [Int] = []
    let on = enabled.filter(changesScripts)
    for (slot, m) in slots.sorted(by: { $0.0 < $1.0 }) {
      guard let m else { continue }
      let saved = m.mods.filter(changesScripts)
      let same = m.legacy ? enabled.isEmpty
        : saved.count == on.count && zip(saved, on).allSatisfy { $0.caseInsensitiveCompare($1) == .orderedSame }
      if same { continue }
      if m.legacy { legacy.append(slot) } else { restart.append(slot) }
    }
    func numbers(_ n: [Int]) -> String { n.count == 1 ? "\(n[0])" : n.dropLast().map(String.init).joined(separator: ", ") + " and \(n.last!)" }
    var lines: [String] = []
    if !restart.isEmpty {
      lines.append(restart.count == 1
        ? "Slot \(restart[0]) was saved with other mods: loading it may restart its level with the progress you had when you entered it."
        : "Slots \(numbers(restart)) were saved with other mods: loading them may restart their level with the progress you had when you entered it.")
    }
    if !legacy.isEmpty {
      lines.append(legacy.count == 1
        ? "Slot \(legacy[0]) was saved by an older version: it does not load while mods are on."
        : "Slots \(numbers(legacy)) were saved by an older version: they do not load while mods are on.")
    }
    return lines
  }
  nonisolated static func slotMods(game: URL) -> [(Int, SlotMods?)] {
    (0...5).compactMap { n in
      guard let h = FileHandle(forReadingAtPath: game.appendingPathComponent("Save/save\(n).hp1sav").path) else { return nil }
      defer { try? h.close() }
      let head = (try? h.read(upToCount: 65536)) ?? Data()
      return (n + 1, readSlot([UInt8](head)))
    }
  }
  func updateModsNotice() {
    guard let game = modsGame else { modsNotice = []; return }
    // HP1's slots name their mod set; HP2's slot notice is not ported (what HP2 does with such a save is not established)
    modsNotice = (hp2Tab ? [] : Launcher.noticeLines(enabled: mods.filter(\.enabled).map(\.name), slots: Launcher.slotMods(game: game),
                                                     changesScripts: { Launcher.changesScripts(game: game, mod: $0) }))
      + Launcher.misplacedLines(game: game, mods: mods) + Launcher.conflictLines(game: game, ini: modsIni)
  }

  func saveMods() {
    let ini = modsIni
    let old = (try? String(contentsOf: ini, encoding: .utf8)) ?? ""
    try? FileManager.default.createDirectory(at: ini.deletingLastPathComponent(), withIntermediateDirectories: true)
    do { try Launcher.withEnabledMods(ini: old, mods.filter(\.enabled).map(\.name)).write(to: ini, atomically: true, encoding: .utf8) }
    catch { setupError(tr("Could not save the mod list: %@", error.localizedDescription)) }
    updateModsNotice()
    updateStartMaps()
  }

  nonisolated static func enabledMods(ini: String) -> [String] {
    var inMods = false, out: [String] = []
    for raw in ini.components(separatedBy: .newlines) {
      let line = raw.split(separator: ";", maxSplits: 1, omittingEmptySubsequences: false).first.map(String.init)?
        .trimmingCharacters(in: .whitespaces) ?? ""
      if line.hasPrefix("[") { inMods = line.caseInsensitiveCompare("[Mods]") == .orderedSame; continue }
      guard inMods, let eq = line.firstIndex(of: "="),
            line[..<eq].trimmingCharacters(in: .whitespaces).caseInsensitiveCompare("Enabled") == .orderedSame else { continue }
      let name = line[line.index(after: eq)...].trimmingCharacters(in: .whitespaces)
      if !name.isEmpty && !out.contains(where: { $0.caseInsensitiveCompare(name) == .orderedSame }) { out.append(name) }
    }
    return out
  }

  // The same file with the [Mods] section's Enabled= lines replaced by `names` (other lines, comments and sections kept).
  nonisolated static func withEnabledMods(ini: String, _ names: [String]) -> String {
    let nl = ini.contains("\r\n") ? "\r\n" : "\n"
    var lines = ini.isEmpty ? [] : ini.components(separatedBy: nl)
    if lines.last == "" { lines.removeLast() }
    let isHeader = { (l: String) in l.trimmingCharacters(in: .whitespaces).hasPrefix("[") }
    let isEnabled = { (l: String) -> Bool in
      let t = l.trimmingCharacters(in: .whitespaces)
      guard let eq = t.firstIndex(of: "=") else { return false }
      return t[..<eq].trimmingCharacters(in: .whitespaces).caseInsensitiveCompare("Enabled") == .orderedSame
    }
    let new = names.map { "Enabled=\($0)" }
    if let h = lines.firstIndex(where: { $0.trimmingCharacters(in: .whitespaces).caseInsensitiveCompare("[Mods]") == .orderedSame }) {
      var end = lines[(h + 1)...].firstIndex(where: isHeader) ?? lines.count
      var i = h + 1
      while i < end { if isEnabled(lines[i]) { lines.remove(at: i); end -= 1 } else { i += 1 } }
      var at = end
      while at > h + 1 && lines[at - 1].trimmingCharacters(in: .whitespaces).isEmpty { at -= 1 }
      lines.insert(contentsOf: new, at: at)
    } else {
      if let l = lines.last, !l.trimmingCharacters(in: .whitespaces).isEmpty { lines.append("") }
      lines.append("[Mods]"); lines.append(contentsOf: new)
    }
    return lines.joined(separator: nl) + nl
  }

  // The game's title by installed edition (HP1Setup's EDITION text "<name>: <tier>"), by the DLL set the name stands for
  // (UEEdition.Sets): US 1.53 and the City / Modded re-releases on its DLLs "Sorcerer's Stone", UK 1.1 and the Russian EA release
  // "Philosopher's Stone" (RU: the title always shown; EA, the EN-FR-NL / JA / KO discs of that build, too); not identified (no game yet, "Modified release", "Unknown release": the
  // text does not say which DLL set): the neutral "Harry Potter". Same as Desktop Logic.cs GameTitle.
  nonisolated static func gameTitle(_ edition: String?) -> String {
    guard let e = edition else { return tr("Harry Potter") }
    switch e.components(separatedBy: ": ")[0] {
    case "US 1.53", "City re-release", "Modded re-release": return tr("Harry Potter and the Sorcerer's Stone")
    case "UK 1.1", "RU EA", "EA": return tr("Harry Potter and the Philosopher's Stone")
    default: return tr("Harry Potter")
    }
  }

  // About (author 2026-12-14): what HPEngine is, nothing per game (each tab already shows its own state).
  func about() {
    NSApp.orderFrontStandardAboutPanel(options: [
      .applicationName: "HPEngine Launcher",
      .credits: NSAttributedString(string:
        tr("HPEngine runs the Harry Potter PC games (2001-2004) from your own copies. No game files are included.")),
    ])
  }

  // Versions: launcher/VERSION (Info.plist HPEngineVersion, e.g. "0.1.0-beta"; a "-" suffix marks a pre-release build)
  // against the GitHub releases. A final build is offered final releases only; a pre-release build also pre-releases.
  nonisolated static let version = Bundle.main.infoDictionary?["HPEngineVersion"] as? String ?? "0"
  static let updateKey = (Bundle.main.infoDictionary?["HPEngineUpdateKey"] as? String).flatMap { Data(base64Encoded: $0) }
  // a < b by semver precedence (semver.org, item 11): dot-separated numbers; then a pre-release ("-" suffix) is below its
  // release, and pre-releases compare identifier by identifier — numeric ones as numbers and below alphanumeric ones,
  // those in ASCII order, a shorter list below a longer one with the same start (1.0-beta < 1.0-beta.2 < 1.0-rc1 < 1.0).
  // "+" build metadata is ignored.
  nonisolated static func older(_ a: String, _ b: String) -> Bool {
    func parts(_ v: String) -> (nums: [Int], pre: [Substring]) {
      let v = v.prefix(while: { $0 != "+" })
      let dash = v.firstIndex(of: "-")
      let pre = dash.map { v[v.index(after: $0)...].split(separator: ".", omittingEmptySubsequences: false) } ?? []
      return (v[..<(dash ?? v.endIndex)].split(separator: ".").map { Int($0) ?? 0 }, pre)
    }
    let (x, xp) = parts(a), (y, yp) = parts(b)
    for i in 0..<max(x.count, y.count) {
      let p = i < x.count ? x[i] : 0, q = i < y.count ? y[i] : 0
      if p != q { return p < q }
    }
    if xp.isEmpty || yp.isEmpty { return !xp.isEmpty && yp.isEmpty }
    for (p, q) in zip(xp, yp) where p != q {
      switch (Int(p), Int(q)) {
      case let (m?, n?): return m < n
      case (.some, nil): return true
      case (nil, .some): return false
      case (nil, nil): return p.unicodeScalars.lexicographicallyPrecedes(q.unicodeScalars)
      }
    }
    return xp.count < yp.count
  }
  typealias Release = (version: String, page: URL, zip: URL?, sig: URL?)
  // The newest release in the feed (GitHub lists newest first) this build may update to, if it is newer than `current`.
  // Only a release that carries this system's archive (the Launcher zip) counts; any other (a phone-only one) is passed
  // over for the next older one. A zip without its .sig still counts: the banner, no Update button. As Updates.Pick.
  nonisolated static func pick(_ rels: [[String: Any]], current: String) -> Release? {
    for rel in rels {
      if rel["draft"] as? Bool == true || (rel["prerelease"] as? Bool == true && !current.contains("-")) { continue }
      guard let tag = rel["tag_name"] as? String, let page = (rel["html_url"] as? String).flatMap(URL.init) else { continue }
      let assets = rel["assets"] as? [[String: Any]] ?? []  // the release also carries the Windows/Linux packages
      guard let zip = assets.compactMap({ $0["name"] as? String }).first(where: { $0.contains("Launcher") && $0.hasSuffix(".zip") })
      else { continue }
      let v = String(tag.drop(while: { $0 == "v" }))
      guard older(current, v) else { return nil }
      func url(_ name: String?) -> URL? {
        assets.first { $0["name"] as? String == name }.flatMap { ($0["browser_download_url"] as? String).flatMap(URL.init) }
      }
      return (v, page, url(zip), url(zip + ".sig"))
    }
    return nil
  }
  @Published var newer: Release?
  @Published var updating = false
  // The HP2 tab (extension below): the selected tab, the dialog page (Main | NewGame | LoadGame), the scanned slots.
  @Published var hp2Tab = false
  @Published var hp3Tab = false   // the HP3 tab (Hp3Release; off: a teaser)
  @Published var hp3RootPath: String? = Launcher.hp3Root
  @Published var hp2Page = "Main"
  @Published var hp2Slots: [Hp2FrontEnd.Slot] = []
  @Published var hp2RootPath: String?
  static var releases: URL {  // HPENGINE_RELEASES_URL: a test feed (file:// works)
    URL(string: ProcessInfo.processInfo.environment["HPENGINE_RELEASES_URL"]
        ?? "https://api.github.com/repos/artemnikonov/hpengine/releases?per_page=30")!
  }
  // manual: tell the player the result even when there is nothing new or the check failed
  func checkForUpdate(manual: Bool = false) {
    URLSession.shared.dataTask(with: Launcher.releases) { data, _, _ in
      let rels = data.flatMap { try? JSONSerialization.jsonObject(with: $0) as? [[String: Any]] }
      let found = rels.flatMap { Launcher.pick($0, current: Launcher.version) }
      DispatchQueue.main.async {
        MainActor.assumeIsolated {
          if let f = found { self.newer = f; return }
          guard manual else { return }
          let a = NSAlert()
          a.messageText = rels == nil ? tr("Could not check for updates.") : tr("HPEngine Launcher %@ is up to date.", Launcher.version)
          a.runModal()
        }
      }
    }.resume()
  }
  // Download the new Launcher (HPEngine is inside it), verify it, put it in place of this one and start it. Game data,
  // saves and settings live outside the app and are kept. Not while the game or a setup runs from inside this app.
  func updateLauncher() {
    guard let n = newer, !playing, !running else { return }
    guard let zip = n.zip, let sig = n.sig, let key = Launcher.updateKey else {
      launcherError = "This update can't be verified automatically. Download it from the release page."
      NSWorkspace.shared.open(n.page); return
    }
    let me = Bundle.main.bundleURL
    if me.path.contains("/AppTranslocation/") {
      launcherError = tr("Move HPEngine Launcher to the Applications folder, open it from there and try again."); return
    }
    updating = true; launcherError = nil
    Task {
      let r: Result<URL, UpdateError>
      do {
        let (s, _) = try await URLSession.shared.data(from: sig)
        let (file, _) = try await URLSession.shared.download(from: zip)
        r = await Task.detached { Launcher.verifiedApp(zip: file, sig: s, key: key, version: n.version) }.value
          .flatMap { new in
            defer { try? FileManager.default.removeItem(at: new.deletingLastPathComponent()) }
            do { _ = try FileManager.default.replaceItemAt(me, withItemAt: new); return .success(me) }
            catch { return .failure(UpdateError(text: "Could not update: \(error.localizedDescription)")) }
          }
      } catch { r = .failure(UpdateError(text: "Download failed: \(error.localizedDescription)")) }
      switch r {
      case .success(let app):
        let p = Process()  // start the new copy once this one has quit
        p.executableURL = URL(fileURLWithPath: "/bin/sh")
        p.arguments = ["-c", "sleep 1; /usr/bin/open \"$0\"", app.path]
        try? p.run()
        NSApp.terminate(nil)
      case .failure(let e):
        updating = false; launcherError = e.text
      }
    }
  }
  struct UpdateError: Error { let text: String }
  nonisolated static func run(_ tool: String, _ args: [String]) -> Int32 {
    let p = Process()
    p.executableURL = URL(fileURLWithPath: tool); p.arguments = args
    p.standardOutput = FileHandle.nullDevice; p.standardError = FileHandle.nullDevice
    do { try p.run() } catch { return -1 }
    p.waitUntilExit()
    return p.terminationStatus
  }
  // The new app, unpacked into a temporary folder, only if every check passes. The signature is checked before the zip
  // is opened. Quarantine: the verified copy is installed without the quarantine flag (cleared here on purpose): a
  // quarantined app would be translocated and macOS would refuse to run the HP1Setup and HPEngine inside it.
  nonisolated static func verifiedApp(zip: URL, sig: Data, key: Data, version: String) -> Result<URL, UpdateError> {
    let fm = FileManager.default
    let tmp = fm.temporaryDirectory.appendingPathComponent("hpengine-launcher-\(UUID().uuidString)")
    func no(_ t: String) -> Result<URL, UpdateError> { try? fm.removeItem(at: tmp); return .failure(UpdateError(text: t)) }
    guard let pk = try? Curve25519.Signing.PublicKey(rawRepresentation: key) else { return no("This Launcher's update key is invalid.") }
    let z = tmp.appendingPathComponent("u.zip")
    guard (try? fm.createDirectory(at: tmp, withIntermediateDirectories: true)) != nil, (try? fm.moveItem(at: zip, to: z)) != nil
    else { return no("Could not update: no temporary folder.") }
    guard let s = Data(base64Encoded: String(decoding: sig, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)),
          let bytes = try? Data(contentsOf: z, options: .mappedIfSafe), pk.isValidSignature(s, for: bytes)
    else { return no("The download is not signed by HPEngine, so it was not installed.") }
    guard run("/usr/bin/ditto", ["-x", "-k", z.path, tmp.path]) == 0,
          let app = (try? fm.contentsOfDirectory(at: tmp, includingPropertiesForKeys: nil))?.first(where: { $0.pathExtension == "app" }),
          let info = NSDictionary(contentsOf: app.appendingPathComponent("Contents/Info.plist")) as? [String: Any],
          info["CFBundleIdentifier"] as? String == bundleID
    else { return no("The downloaded file is not an HPEngine Launcher.") }
    guard info["HPEngineVersion"] as? String == version else { return no("The downloaded Launcher is not version \(version).") }
    guard run("/usr/bin/codesign", ["--verify", "--deep", "--strict", app.path]) == 0
    else { return no("The downloaded Launcher's code signature is broken.") }
    _ = run("/usr/bin/xattr", ["-dr", "com.apple.quarantine", app.path])
    return .success(app)
  }
}

// The HP2 tab (as launcher/Desktop/MainWindow.Hp2.cs): HP2's own front end — Main Menu, New Game, Load Game — its page
// flow from Hp2FrontEnd, drawn in the launcher's look ("not original", DECISIONS "HP2 main menu in the launcher").
extension Launcher {
  static let hp2Title = "Harry Potter and the Chamber of Secrets"
  static let hp2RootFile = dataURL.appendingPathComponent("hp2-root.txt")   // beside the HP1 data directory
  static var hp2SaveDir: String { renderSaveDir ?? Hp2FrontEnd.saveDir(defaultGameURL.path) }
  static var renderSaveDir: String?   // --render-states only: a temporary folder with synthetic thumbnails
  // HP2's install root: HP1Setup --game hp2 installs here (the folder chosen with "Install location…", hp2-dir.txt, else
  // <HP2Data>/game beside HP2's saves and settings, which stay there), as launcher/Desktop/Logic.cs DataDir.Hp2.
  static var hp2GameURL: URL { chosenDir(hp2DirFile, else: URL(fileURLWithPath: (Hp2FrontEnd.saveDir(defaultGameURL.path) as NSString).deletingLastPathComponent).appendingPathComponent("game")) }
  // Without an installed copy: an HP2 folder the player chose (Menu "Change Game Folder…").
  // MIRROR of hpengine/packaging/InstallRoot.IsHp2 (test_update.sh compares --hp2-folders): System/ and Maps/ as named,
  // System/hgame.u and System/Engine.dll in any case, and not an HP3 folder.
  static func hp2Valid(_ r: String?) -> Bool {
    guard let r, !r.isEmpty else { return false }
    var d: ObjCBool = false
    let dirs = ["System", "Maps"].allSatisfy { FileManager.default.fileExists(atPath: r + "/" + $0, isDirectory: &d) && d.boolValue }
    func has(_ f: String) -> Bool { Hp3Scope.find(r, ["System", f], dir: false) != nil }
    return dirs && has("hgame.u") && has("Engine.dll") && !has(Hp3Scope.marker)
  }
  // The table of launcher/Desktop.Tests --hp2-folders (Hp2FrontEnd.cs Hp2FolderTable).
  static func hp2Folders(_ dir: String) -> [String] {
    let layouts: [(String, [String])] = [("int", ["Engine.dll", "hgame.u", "Startup.int"]), ("rus", ["Engine.dll", "hgame.u", "Startup.rus"]),
      ("lower", ["engine.dll", "HGAME.U"]), ("hp1", ["Engine.dll", "HPBase.u", "Startup.int"]), ("noengine", ["hgame.u", "Startup.int"]),
      ("hp3", ["Engine.dll", "hgame.u", "kwGame.u", "hppoa.exe"])]
    let fm = FileManager.default
    return layouts.map { name, files in
      let r = (dir as NSString).appendingPathComponent(name)
      for d in ["System", "Maps"] { try? fm.createDirectory(atPath: (r as NSString).appendingPathComponent(d), withIntermediateDirectories: true) }
      for f in files { try? "x".write(toFile: r + "/System/" + f, atomically: false, encoding: .utf8) }
      return "hp2 folder \(name) -> \(hp2Valid(r) ? "ok" : "refused")"
    }
  }
  static var hp2Root: String? {
    guard Hp2Release.available else { return nil }   // the release switch off: the saved folder is ignored
    if isInstalled(hp2GameURL) { return hp2GameURL.path }
    let r = (try? String(contentsOf: hp2RootFile, encoding: .utf8))?.trimmingCharacters(in: .whitespacesAndNewlines)
    return hp2Valid(r) ? r : nil
  }

  func chooseHp2() {
    let p = NSOpenPanel()
    p.canChooseDirectories = true; p.canChooseFiles = false
    p.message = tr("Installed Harry Potter and the Chamber of Secrets")
    if p.runModal() == .OK, let u = p.url {
      if !Launcher.hp2Valid(u.path) { hp2Error = "Not an installed HP2 game folder (it needs Maps/, System/hgame.u and System/Engine.dll): \(u.path)" }
      else {
        do { try FileManager.default.createDirectory(at: Launcher.dataURL, withIntermediateDirectories: true)
             try u.path.write(to: Launcher.hp2RootFile, atomically: true, encoding: .utf8); hp2Error = nil }
        catch { self.hp2Error = error.localizedDescription }
      }
    }
    hp2Page = "Main"; hp2Scan()
  }

  // OnInitDialog's slot scan — each time the menu opens, as each start of Game.exe ran it.
  func hp2Scan() {
    hp2RootPath = Launcher.hp2Root
    hp2Slots = hp2RootPath == nil ? [] : Hp2FrontEnd.scan("", Hp2FrontEnd.Files(Launcher.hp2SaveDir), saveFile: Hp2FrontEnd.portSave)
  }

  func hp2Click(_ s: Hp2FrontEnd.Slot) {
    guard let root = hp2RootPath else { return }
    if hp2Page == "NewGame" {
      // MessageBoxW(MB_YESNO, HPMenu [All] Select_Game_0001, caption Select_Game_0002) for a used slot
      let ask = {
        let a = NSAlert()
        a.messageText = Hp2FrontEnd.ui("HPMenu", "All", "Select_Game_0002")
        a.informativeText = Hp2FrontEnd.ui("HPMenu", "All", "Select_Game_0001")
        a.addButton(withTitle: tr("Yes")); a.addButton(withTitle: tr("No"))
        return a.runModal() == .alertFirstButtonReturn
      }
      if Hp2FrontEnd.newGame(s, confirmReplace: ask, Hp2FrontEnd.Files(Launcher.hp2SaveDir)) { hp2Play(root, Hp2FrontEnd.commandLine(.newGame, s.n, "")) }
    } else if Hp2FrontEnd.loadGame(s) { hp2Play(root, Hp2FrontEnd.commandLine(.loadGame, s.n, "")) }
  }

  // The new Game.exe process the original starts, here HPEngine on the HP2 folder with the original's parameters.
  func hp2Play(_ root: String, _ cmdline: String) {
    guard !playing, unquarantine() else { return }
    loadMods()   // the folders as they are now; an enabled mod whose folder is gone stops the engine (exit code 5)
    if let gone = Launcher.missingText(mods) { hp2Error = gone; return }
    let game = URL(fileURLWithPath: root)
    if let line = mods.filter({ $0.enabled && !$0.missing }).lazy.compactMap({ Launcher.newerEngineLine(game: game, mod: $0.name) }).first {
      hp2Error = line + ". Turn it off in Mods."; return
    }
    let fm = FileManager.default, logURL = Launcher.launchLog(hp2: true)
    try? fm.createDirectory(at: logURL.deletingLastPathComponent(), withIntermediateDirectories: true)
    fm.createFile(atPath: logURL.path, contents: nil)
    let p = Process()
    p.executableURL = Launcher.runtimeURL.appendingPathComponent("HPEngine")
    p.arguments = Hp2FrontEnd.playArgs(root, Launcher.hp2SaveDir, cmdline)
    p.currentDirectoryURL = URL(fileURLWithPath: root)
    if let log = FileHandle(forWritingAtPath: logURL.path) { p.standardOutput = log; p.standardError = log }
    p.standardInput = FileHandle.nullDevice
    p.terminationHandler = { pr in
      let status = pr.terminationStatus
      DispatchQueue.main.async {
        MainActor.assumeIsolated {
          self.playing = false
          let said = ((try? String(contentsOf: logURL, encoding: .utf8)) ?? "").components(separatedBy: "\n")
          self.warning = Launcher.runWarning(said)
          if status != 0 {
            self.hp2Error = Launcher.errorBanner(said, code: status)
            self.hp2RunError = self.hp2Error
          }
          self.hp2Page = "Main"; self.hp2Scan()
        }
      }
    }
    hp2RunLogsBefore = GameScope.runLogs(Launcher.logsDir(hp2: true).path)
    do { try p.run(); playing = true; hp2Error = nil } catch { self.hp2Error = error.localizedDescription; return }
    Launcher.handFocus(to: p.processIdentifier, log: logURL)
  }
}

// ── HP3 in the launcher (author 2026-12-13), the release switch: a MIRROR of launcher/Desktop/Logic.cs Hp3Release. Off (the
// release build, 1.2.2): the HP3 tab as a teaser (its title, "Not in this build"; no setup, Play, Remove or Settings items);
// on (1.3.0, Info.plist HPEngineHp3 = true): the working tab.
enum Hp3Release {
  nonisolated(unsafe) static var available = Bundle.main.infoDictionary?["HPEngineHp3"] as? Bool == true
  static let title = "Harry Potter and the Prisoner of Azkaban"
}

// The HP3 tab's game (Hp3Release on; MIRROR of launcher/Desktop/Logic.cs Hp3Scope, launcher/test_update.sh compares --hp3-scope).
// As HP2's: a copy HP1Setup --game hp3 installs (Launcher.hp3GameURL), else an installed HP3 folder the player chose, kept in
// hp3-root.txt beside the HP1 data directory and never written.
enum Hp3Scope {
  static let title = Hp3Release.title, marker = "kwGame.u"
  static func beside(_ hp1Game: String) -> String { (hp1Game as NSString).deletingLastPathComponent }
  static func rootFile(_ hp1Game: String) -> String { (beside(hp1Game) as NSString).appendingPathComponent("hp3-root.txt") }
  static func data(_ hp1Game: String) -> String { (beside(hp1Game) as NSString).appendingPathComponent("HP3Data") }
  static func dataDir(_ hp1Game: String) -> String { (data(hp1Game) as NSString).appendingPathComponent("HPEngineData") }
  static func logsDir(_ hp1Game: String) -> String { (dataDir(hp1Game) as NSString).appendingPathComponent("logs") }
  static func saveDir(_ hp1Game: String) -> String { (dataDir(hp1Game) as NSString).appendingPathComponent("Save") }   // the engine's HP3 saves
  static func consoleLog(_ hp1Log: String) -> String { String(hp1Log.dropLast(4)) + "-HP3.log" }
  // Each component matched case-insensitively in its parent (HP1.Core UEInstallPath); nil when missing or of the wrong kind.
  static func find(_ root: String, _ parts: [String], dir: Bool) -> String? {
    var cur = root
    for (i, part) in parts.enumerated() {
      guard let n = (try? FileManager.default.contentsOfDirectory(atPath: cur))?.first(where: { $0.caseInsensitiveCompare(part) == .orderedSame }) else { return nil }
      cur = (cur as NSString).appendingPathComponent(n)
      var d: ObjCBool = false
      guard FileManager.default.fileExists(atPath: cur, isDirectory: &d), d.boolValue == (i < parts.count - 1 || dir) else { return nil }
    }
    return cur
  }
  // nil: an installed HP3 the engine starts (System/ and Maps/ in any case, System/kwGame.u); else why not.
  static func why(_ r: String?) -> String? {
    guard let r, !r.isEmpty else { return "no folder" }
    var d: ObjCBool = false
    guard FileManager.default.fileExists(atPath: r, isDirectory: &d), d.boolValue else { return "the directory does not exist" }
    let miss = ["System", "Maps"].filter { find(r, [$0], dir: true) == nil }.map { "no directory \($0)/" }
    if !miss.isEmpty { return miss.joined(separator: "; ") }
    return find(r, ["System", marker], dir: false) == nil ? "no System/\(marker)" : nil
  }
  static func error(hp3: String?, launcher: String?) -> String? { launcher ?? hp3 }
  static func dismiss(hp3: String?, launcher: String?) -> (String?, String?) { launcher != nil ? (hp3, nil) : (nil, nil) }
  static func playArgs(_ root: String, _ hp1Game: String) -> [String] { ["--root", root, "--launched-by-launcher", "--hp3-data", data(hp1Game)] }
  // The table of launcher/Desktop.Tests --hp3-scope (Hp3Tab.cs Hp3ScopeTable); paths relative to <dir>.
  static func table(_ dir: String) -> [String] {
    var t: [String] = []
    let fm = FileManager.default
    let layouts: [(String, [String], String?)] = [("lower", ["system", "maps"], "system/kwgame.u"), ("upper", ["System", "Maps"], "System/KWGAME.U"),
      ("nomaps", ["system"], "system/kwGame.u"), ("noscripts", ["system", "maps"], "system/hppoa.exe"), ("hp1", ["System", "Maps"], "System/HP.exe")]
    for (name, dirs, exe) in layouts {
      let r = (dir as NSString).appendingPathComponent(name)
      for d in dirs { try? fm.createDirectory(atPath: (r as NSString).appendingPathComponent(d), withIntermediateDirectories: true) }
      if let exe { try? "x".write(toFile: (r as NSString).appendingPathComponent(exe), atomically: false, encoding: .utf8) }
      t.append("hp3 folder \(name) -> \(why(r) == nil ? "ok" : "refused")")
    }
    let game = (dir as NSString).appendingPathComponent("game"), rel = { (p: String) in String(p.dropFirst(dir.count + 1)) }
    t.append("hp3 data=\(rel(data(game))) datadir=\(rel(dataDir(game))) logs=\(rel(logsDir(game))) root=\(rel(rootFile(game))) console=\(consoleLog("/d/HPEngine.log"))")
    t.append("hp3 play " + playArgs("/g/hp3", game).joined(separator: " ").replacingOccurrences(of: dir, with: "<dir>"))
    for h3 in [nil, "e3"] as [String?] { for l in [nil, "eL"] as [String?] {
      let d = dismiss(hp3: h3, launcher: l)
      t.append("hp3 error hp3=\(h3 ?? "-") launcher=\(l ?? "-") -> \(error(hp3: h3, launcher: l) ?? "-") dismiss -> hp3=\(d.0 ?? "-") launcher=\(d.1 ?? "-")") } }
    return t
  }
}

// The HP3 tab (as launcher/Desktop/MainWindow.Hp3.cs): as HP2's, the setup view installing HP3 (HP1Setup --game hp3) or a chosen
// installed HP3 folder, then Play and the run's logs. No front end: HP3 starts at its own menu map.
extension Launcher {
  // HP3's install root: HP1Setup --game hp3 installs here (the folder chosen with "Install location…", hp3-dir.txt, else
  // <HP3Data>/game beside HP3's saves and settings), as launcher/Desktop/Logic.cs DataDir.Hp3.
  static var hp3GameURL: URL { chosenDir(hp3DirFile, else: URL(fileURLWithPath: Hp3Scope.data(defaultGameURL.path)).appendingPathComponent("game")) }
  // The installed copy, else the chosen folder while it is still an HP3 install.
  static var hp3Root: String? {
    guard Hp3Release.available else { return nil }
    if isInstalled(hp3GameURL) { return hp3GameURL.path }
    let r = (try? String(contentsOfFile: Hp3Scope.rootFile(defaultGameURL.path), encoding: .utf8))?.trimmingCharacters(in: .whitespacesAndNewlines)
    return Hp3Scope.why(r) == nil ? r : nil
  }

  func chooseHp3() {
    let p = NSOpenPanel()
    p.canChooseDirectories = true; p.canChooseFiles = false
    p.message = tr("Installed Harry Potter and the Prisoner of Azkaban")
    if p.runModal() == .OK, let u = p.url {
      if let why = Hp3Scope.why(u.path) { hp3Error = "Not an installed HP3 game folder (\(why)): \(u.path)" }
      else {
        do { try FileManager.default.createDirectory(at: Launcher.dataURL, withIntermediateDirectories: true)
             try u.path.write(toFile: Hp3Scope.rootFile(Launcher.defaultGameURL.path), atomically: true, encoding: .utf8); hp3Error = nil }
        catch { hp3Error = error.localizedDescription }
      }
    }
    hp3RootPath = Launcher.hp3Root
  }

  // HPEngine on the HP3 folder, its settings and logs in <HP3Data>/HPEngineData (Hp3Scope.playArgs), as hp2Play.
  func hp3Play(_ root: String) {
    guard !playing, unquarantine() else { return }
    let fm = FileManager.default, logURL = URL(fileURLWithPath: Hp3Scope.consoleLog(Launcher.launchLogURL.path))
    try? fm.createDirectory(at: logURL.deletingLastPathComponent(), withIntermediateDirectories: true)
    fm.createFile(atPath: logURL.path, contents: nil)
    let p = Process()
    p.executableURL = Launcher.runtimeURL.appendingPathComponent("HPEngine")
    p.arguments = Hp3Scope.playArgs(root, Launcher.defaultGameURL.path)
    p.currentDirectoryURL = URL(fileURLWithPath: root)
    if let log = FileHandle(forWritingAtPath: logURL.path) { p.standardOutput = log; p.standardError = log }
    p.standardInput = FileHandle.nullDevice
    p.terminationHandler = { pr in
      let status = pr.terminationStatus
      DispatchQueue.main.async {
        MainActor.assumeIsolated {
          self.playing = false
          let said = ((try? String(contentsOf: logURL, encoding: .utf8)) ?? "").components(separatedBy: "\n")
          self.warning = Launcher.runWarning(said)
          if status != 0 {
            self.hp3Error = Launcher.errorBanner(said, code: status)
            self.hp3RunError = self.hp3Error
          }
        }
      }
    }
    hp3RunLogsBefore = GameScope.runLogs(Hp3Scope.logsDir(Launcher.defaultGameURL.path))
    do { try p.run(); playing = true; hp3Error = nil } catch { hp3Error = error.localizedDescription; return }
    Launcher.handFocus(to: p.processIdentifier, log: logURL)
  }
}

// ── HP2 in the launcher, the release switch (author 2026-11-16, release 0.4.0): a MIRROR of launcher/Desktop/Logic.cs
// Hp2Release (compared through --game-scope). Off: the HP2 tab shown but disabled (a tooltip; no click, Cmd+2
// or pad RB), its saved state ignored. Build-time: Info.plist HPEngineHp2 = true (make_launcher.sh with HPENGINE_HP2=1, a
// preview build); the release has no such key.
enum Hp2Release {
  nonisolated(unsafe) static var available = Bundle.main.infoDictionary?["HPEngineHp2"] as? Bool == true
  static let soonTip = "Harry Potter 2 is not in this build."
  static func tip(_ available: Bool) -> String? { available ? nil : soonTip }
}

// ── Per game (author 2026-11-16): a MIRROR of launcher/Desktop/Logic.cs GameScope (launcher/test_update.sh compares the
// answers, --game-scope): the banner of the selected tab, the folder and logs of each game's run, the console capture.
enum GameScope {
  static func error(hp2Tab: Bool, hp1: String?, hp2: String?, launcher: String?) -> String? { launcher ?? (hp2Tab ? hp2 : hp1) }
  static func dataDir(_ hp1Game: String, hp2: Bool) -> String {
    hp2 ? ((Hp2FrontEnd.saveDir(hp1Game) as NSString).deletingLastPathComponent as NSString).appendingPathComponent("HPEngineData")
        : (hp1Game as NSString).appendingPathComponent("HPEngineData")
  }
  static func logsDir(_ hp1Game: String, hp2: Bool) -> String { (dataDir(hp1Game, hp2: hp2) as NSString).appendingPathComponent("logs") }
  static func consoleLog(_ hp1Log: String, hp2: Bool) -> String { hp2 ? String(hp1Log.dropLast(4)) + "-HP2.log" : hp1Log }
  // The banner's ×: the launcher's own error when that is shown, else the selected tab's game error; the other game's stays.
  static func dismiss(hp2Tab: Bool, hp1: String?, hp2: String?, launcher: String?) -> (String?, String?, String?) {
    launcher != nil ? (hp1, hp2, nil) : hp2Tab ? (hp1, nil, nil) : (nil, hp2, nil)
  }
  // "Open log" of a failed run: the newest run_*.log the run added (not there before it started), else the console capture,
  // else the logs folder.
  static func isRunLog(_ n: String) -> Bool { n.hasPrefix("run_") && n.hasSuffix(".log") }
  static func runLogs(_ dir: String) -> [String] { ((try? FileManager.default.contentsOfDirectory(atPath: dir)) ?? []).filter(isRunLog) }
  static func runLog(_ now: [String], before: [String]?) -> String? { let b = Set(before ?? []); return now.filter { isRunLog($0) && !b.contains($0) }.max() }
  static func logToOpen(_ logsDir: String, console: String, before: [String]?) -> String {
    if let r = runLog(runLogs(logsDir), before: before) { return (logsDir as NSString).appendingPathComponent(r) }
    return FileManager.default.fileExists(atPath: console) ? console : logsDir
  }
  static func table(_ game: String) -> [String] {
    var t: [String] = []
    for tab in [false, true] { for h1 in [nil, "e1"] { for h2 in [nil, "e2"] { for l in [nil, "eL"] {
      t.append("error hp2Tab=\(tab ? 1 : 0) hp1=\(h1 ?? "-") hp2=\(h2 ?? "-") launcher=\(l ?? "-") -> \(error(hp2Tab: tab, hp1: h1, hp2: h2, launcher: l) ?? "-")") } } } }
    for hp2 in [false, true] {
      t.append("game hp2=\(hp2 ? 1 : 0) data=\(dataDir(game, hp2: hp2)) logs=\(logsDir(game, hp2: hp2)) console=\(consoleLog("/d/HPEngine.log", hp2: hp2))") }
    for on in [false, true] { for folder in [false, true] {
      t.append("hp2tab available=\(on ? 1 : 0) folder=\(folder ? 1 : 0) tip=\(Hp2Release.tip(on) ?? "-")") } }
    for tab in [false, true] { for h1 in [nil, "e1"] { for h2 in [nil, "e2"] { for l in [nil, "eL"] {
      let d = dismiss(hp2Tab: tab, hp1: h1, hp2: h2, launcher: l)
      t.append("dismiss hp2Tab=\(tab ? 1 : 0) hp1=\(h1 ?? "-") hp2=\(h2 ?? "-") launcher=\(l ?? "-") -> hp1=\(d.0 ?? "-") hp2=\(d.1 ?? "-") launcher=\(d.2 ?? "-")") } } } }
    let before = ["run_20261117_090000.log"]
    let names: [([String], [String])] = [([], []), (["run_20261117_090000.log"], before), (["run_20261117_090000.log"], []),
      (["run_20261117_090000.log", "run_20261117_090000_x.log"], before),
      (["run_20261117_090000.log", "run_20261117_100512.log", "run_20261117_100001.log", "notes.txt", "run_20261117_110000.txt"], before)]
    for (now, b) in names { t.append("runlog now=\(now.joined(separator: ",")) before=\(b.joined(separator: ",")) -> \(runLog(now, before: b) ?? "-")") }
    let fm = FileManager.default
    for c in ["run", "console", "none"] {
      let d = (game as NSString).appendingPathComponent("openlog/" + c), logs = d + "/logs", console = d + "/HPEngine.log"
      if c != "none" {
        try? fm.createDirectory(atPath: logs, withIntermediateDirectories: true)
        try? "an earlier run".write(toFile: logs + "/run_20261117_090000.log", atomically: false, encoding: .utf8); try? "console".write(toFile: console, atomically: false, encoding: .utf8)
      }
      if c == "run" { try? "[Crash] x".write(toFile: logs + "/run_20261117_100000.log", atomically: false, encoding: .utf8) }
      t.append("openlog \(c) -> \(String(logToOpen(logs, console: console, before: before).dropFirst(game.count + 1)))")
    }
    return t
  }
}

// ── The gamepad (proposal §6): a MIRROR of launcher/Desktop/Logic.cs PadMap, the one answer of both launchers
// (launcher/test_update.sh compares the two tables, --pad-map). Buttons in SDL_GamepadButton numbers; Launcher.readPad maps
// Apple's GameController buttons onto them (native, no library: the SDL3 HPEngine ships is per architecture inside the
// bundle and would add a loader for what GameController gives). popup: a list or a dialog is open; hp2: the HP2 tab.
enum PadAction: String { case none = "None", activate = "Activate", escape = "Escape", back = "Back", hp1 = "Hp1", hp2 = "Hp2",
  menu = "Menu", play = "Play", keyUp = "KeyUp", keyDown = "KeyDown", previous = "Previous", next = "Next" }
enum PadMap {
  static let a = 0, b = 1, x = 2, y = 3, back = 4, start = 6, leftStick = 7, rightStick = 8, lb = 9, rb = 10, up = 11, down = 12, left = 13, right = 14
  static func action(_ button: Int, popup: Bool, hp2: Bool) -> PadAction {
    switch button {
    case a: return .activate
    case b: return popup ? .escape : .back
    case lb: return popup || !hp2 ? .none : .hp1
    case rb: return popup || hp2 ? .none : .hp2
    case start: return popup ? .none : .menu
    case y: return popup || hp2 ? .none : .play
    case up, left: return popup ? .keyUp : .previous
    case down, right: return popup ? .keyDown : .next
    default: return .none
    }
  }
  // The left stick past half way (16000 of SDL's 32767) as d-pad bits; x right, y down, each -1..1.
  static func stick(_ x: Double, _ y: Double) -> UInt32 {
    let half = 16000 / 32767.0
    var bits: UInt32 = 0
    if y < -half { bits |= 1 << up }; if y > half { bits |= 1 << down }
    if x < -half { bits |= 1 << left }; if x > half { bits |= 1 << right }
    return bits
  }
  // The buttons pressed since the last poll, in button order (one action per press).
  static func pressed(_ now: UInt32, _ last: UInt32) -> [Int] { (0...right).filter { now & ~last & (1 << $0) != 0 } }
  // The table launcher/Desktop.Tests --pad-map prints (Program.cs PadTable), line for line.
  static func table() -> [String] {
    var t: [String] = []
    for b in 0...15 { for popup in [false, true] { for hp2 in [false, true] {
      t.append("button \(b) popup=\(popup ? 1 : 0) hp2=\(hp2 ? 1 : 0) \(action(b, popup: popup, hp2: hp2).rawValue)") } } }
    for (x, y) in [(0, 0), (16000, 0), (16001, 0), (-16000, 0), (-16001, 0), (0, 16001), (0, -16001), (0, 16000), (32767, 32767), (-32768, -32768), (-32768, 16001)] {
      t.append("stick \(x) \(y) \(stick(Double(x) / 32767.0, Double(y) / 32767.0))") }
    for (now, last): (UInt32, UInt32) in [(0, 0), (1, 0), (1, 1), (0b1011, 0b0001), (1 << 14 | 1 << 9, 1 << 14), (1 << 15, 0), (0x7FFF, 0)] {
      t.append("pressed \(now) \(last) " + pressed(now, last).map(String.init).joined(separator: ",")) }
    return t
  }
}

// A control the pad (and the arrow keys in a list) can focus: its id, whether it is the screen's primary (focus starts
// there, as Desktop's KeepFocus) and what A does. The window registers them in layout order (PadTargets preference); the
// actions read the Launcher when run, so a target is equal by id.
struct PadTarget: Equatable {
  let id: String, primary: Bool, run: () -> Void
  static func == (l: PadTarget, r: PadTarget) -> Bool { l.id == r.id && l.primary == r.primary }
}
struct PadTargets: PreferenceKey {
  static let defaultValue: [PadTarget] = []
  static func reduce(value: inout [PadTarget], nextValue: () -> [PadTarget]) { value += nextValue() }
}
// An in-window list (the Menu, Language, Start map), the one popup of mouse, keyboard and pad. A header with no title
// is a separator.
struct PopItem {
  let title: String
  var header = false, enabled = true, destructive = false, checked = false
  var run: () -> Void = {}
}
struct Popup { let items: [PopItem]; let anchor: String }   // anchor: the id of the control that opened it; the list opens at it

extension Launcher {
  var targets: [PadTarget] {
    guard let pop = popup else { return padTargets }
    return pop.items.enumerated().compactMap { i, it in it.header || !it.enabled ? nil : PadTarget(id: "pop\(i)", primary: false) { self.pick(it) } }
  }
  func target(_ id: String) -> PadTarget? { targets.first { $0.id == id } }
  // Focus gone (start, a rebuilt page, a list opened): the screen's primary, else its first target.
  func keepFocus() {
    let t = targets
    if let f = padFocus, t.contains(where: { $0.id == f }) { return }
    padFocus = t.first(where: \.primary)?.id ?? t.first?.id
  }
  func move(_ d: Int) {
    let t = targets
    guard !t.isEmpty else { return }
    let i = t.firstIndex { $0.id == padFocus } ?? (d > 0 ? -1 : t.count)
    padFocus = t[(i + d + t.count) % t.count].id   // wraps, as Tab order does on Windows/Linux
  }
  func openPopup(_ items: [PopItem], from anchor: String) {
    focusBeforePopup = padFocus; popup = Popup(items: items, anchor: anchor)
    padFocus = items.firstIndex { $0.checked && $0.enabled }.map { "pop\($0)" }; keepFocus()   // a choice list opens at its choice
  }
  // In an open list: to a position of its targets (clamped: Home, End, a page), and type-ahead (the next item whose title
  // starts with the letter typed).
  func moveTo(_ i: Int) {
    let t = targets
    if !t.isEmpty { padFocus = t[min(max(i, 0), t.count - 1)].id }
  }
  func moveBy(_ d: Int) { moveTo((targets.firstIndex { $0.id == padFocus } ?? 0) + d) }
  // The list's indicator dragged (or its track clicked) to a fraction 0...1 of its travel: the list scrolls to that fraction.
  func dragList(_ frac: CGFloat) {
    guard let sv = listScroller, let doc = sv.documentView else { return }
    let travel = max(doc.frame.height - sv.contentView.bounds.height, 0)
    sv.contentView.scroll(to: NSPoint(x: 0, y: min(max(frac, 0), 1) * travel)); sv.reflectScrolledClipView(sv.contentView)
  }
  static func itemHeight(_ it: PopItem) -> CGFloat { it.header ? (it.title.isEmpty ? 9 : 28) : 40 }
  static func popupHeight(_ pop: Popup) -> CGFloat { pop.items.reduce(0) { $0 + itemHeight($1) } }
  func typeAhead(_ c: String) {
    guard let pop = popup else { return }
    let t = targets, at = t.firstIndex { $0.id == padFocus } ?? -1
    let hits = t.indices.filter { Int(t[$0].id.dropFirst(3)).map { pop.items[$0].title.lowercased().hasPrefix(c.lowercased()) } ?? false }
    if let i = hits.first(where: { $0 > at }) ?? hits.first { padFocus = t[i].id }
  }
  func closePopup() { popup = nil; padFocus = focusBeforePopup; keepFocus() }
  func pick(_ it: PopItem) { closePopup(); it.run() }
  // B / Escape: close the list, else the visible sub-page's Back. false: nothing to go back from.
  func goBack() -> Bool {
    if popup != nil { closePopup(); return true }
    if padFocus == "dismiss" || padFocus == "openlog", let d = target("dismiss") { d.run(); return true }   // on the error banner: close it
    guard let t = target("back") else { return false }
    t.run(); return true
  }

  // One gamepad button: what PadMap says, on the focused target, the open list or a dialog of AppKit (an alert, a file
  // panel: keys posted to it, as Desktop sends them to its dialog windows).
  func pad(_ button: Int) {
    padUsed = true
    let modal = NSApp?.modalWindow
    keepFocus()
    // HP3: RB on HP2 selects it, LB on it goes back to HP2; otherwise the HP2 tab's answers
    if popup == nil && modal == nil && ((button == PadMap.rb && hp2Tab) || (button == PadMap.lb && hp3Tab)) { target(hp3Tab ? "tab2" : "tab3")?.run(); return }
    switch PadMap.action(button, popup: popup != nil || modal != nil, hp2: hp2Tab || hp3Tab) {
    case .activate: if modal != nil { postKey(36, "\r") } else { target(padFocus ?? "")?.run() }
    case .escape: if modal != nil { postKey(53, "\u{1b}") } else { closePopup() }
    case .back: _ = goBack()
    case .hp1: target("tab1")?.run()
    case .hp2: target("tab2")?.run()
    case .menu: target("menu")?.run()
    case .play: target("play")?.run()   // registered only while Play is shown and enabled
    case .keyUp: if modal != nil { postKey(126, String(UnicodeScalar(NSUpArrowFunctionKey)!)) } else { move(-1) }
    case .keyDown: if modal != nil { postKey(125, String(UnicodeScalar(NSDownArrowFunctionKey)!)) } else { move(1) }
    case .previous: move(-1)
    case .next: move(1)
    case .none: break
    }
  }
  func postKey(_ code: UInt16, _ ch: String) {
    guard let w = NSApp.modalWindow else { return }
    for t in [NSEvent.EventType.keyDown, .keyUp] {
      if let e = NSEvent.keyEvent(with: t, location: .zero, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: w.windowNumber,
                                  context: nil, characters: ch, charactersIgnoringModifiers: ch, isARepeat: false, keyCode: code) { NSApp.postEvent(e, atStart: false) }
    }
  }
  // The first connected controller's buttons as PadMap bits; nil: no controller.
  static func readPad() -> UInt32? {
    guard let g = (GCController.current ?? GCController.controllers().first)?.extendedGamepad else { return nil }
    var bits: UInt32 = 0
    let buttons: [(GCControllerButtonInput?, Int)] = [(g.buttonA, PadMap.a), (g.buttonB, PadMap.b), (g.buttonX, PadMap.x), (g.buttonY, PadMap.y),
      (g.buttonOptions, PadMap.back), (g.buttonMenu, PadMap.start), (g.leftThumbstickButton, PadMap.leftStick), (g.rightThumbstickButton, PadMap.rightStick),
      (g.leftShoulder, PadMap.lb), (g.rightShoulder, PadMap.rb), (g.dpad.up, PadMap.up), (g.dpad.down, PadMap.down), (g.dpad.left, PadMap.left), (g.dpad.right, PadMap.right)]
    for (b, n) in buttons where b?.isPressed == true { bits |= 1 << n }
    return bits | PadMap.stick(Double(g.leftThumbstick.xAxis.value), Double(-g.leftThumbstick.yAxis.value))   // GameController's y is up
  }
  // Polls the pad every 50 ms (in every run loop mode: also while an alert or a file panel is open); acts while this app
  // is in front and no game runs, as Desktop's StartGamepad.
  func startPad() {
    let t = Timer(timeInterval: 0.05, repeats: true) { _ in
      MainActor.assumeIsolated {
        let now = Launcher.readPad()
        if self.padConnected != (now != nil) { self.padConnected = now != nil }
        if let bits = now, NSApp.isActive, !self.playing { for b in PadMap.pressed(bits, self.padLast) { self.pad(b) } }
        self.padLast = now ?? 0
      }
    }
    RunLoop.main.add(t, forMode: .common)
  }
  // The keys of the window that SwiftUI shortcuts do not cover: Escape = Back (or closes the list); in an open list the
  // arrows move and Return picks. Cmd+1 / Cmd+2 / Cmd+, are the tabs' and the Menu button's shortcuts.
  func startKeys() {
    NSEvent.addLocalMonitorForEvents(matching: .keyDown) { e in
      let code = e.keyCode, plain = e.modifierFlags.intersection([.command, .control, .option]).isEmpty
      let used = MainActor.assumeIsolated { () -> Bool in
        guard NSApp.modalWindow == nil, plain else { return false }
        switch code {
        case 53: return self.goBack()
        case 125, 126: guard self.popup != nil else { return false }; self.padUsed = true; self.move(code == 126 ? -1 : 1); return true
        case 36, 76: guard self.popup != nil else { return false }; self.target(self.padFocus ?? "")?.run(); return true
        case 115, 119, 116, 121:   // Home, End, Page Up, Page Down
          guard self.popup != nil else { return false }; self.padUsed = true
          switch code { case 115: self.moveTo(0); case 119: self.moveTo(Int.max); case 116: self.moveBy(-Launcher.page); default: self.moveBy(Launcher.page) }
          return true
        default:
          guard self.popup != nil, let c = e.charactersIgnoringModifiers, c.count == 1, c.first!.isLetter || c.first!.isNumber else { return false }
          self.padUsed = true; self.typeAhead(c); return true
        }
      }
      return used ? nil : e
    }
  }

  // The setup state (chosen files, steps, warning, edition) is the selected tab's game: a switch starts the other's afresh.
  func switchTo(hp2: Bool, hp3: Bool = false) {
    guard hp2Tab != hp2 || hp3Tab != hp3 else { return }
    hp2Tab = hp2; hp3Tab = hp3; inputs = []; step = -1; warning = nil; popup = nil
    shots[tabIndex] = Shots.random(tabIndex, last: shots[tabIndex]); shotSince = Date()   // a new shot on every switch to a tab (Shots), the slideshow from it
    edition = Launcher.installedEdition(tabGameURL)
    loadMods()   // the selected tab's mods
  }

}

// ── HP2 front end: a MIRROR of launcher/Desktop/Logic.cs Hp2FrontEnd (the owner, judged against HP2 Game.exe by
// tools/hp2/frontend_judge.sh). launcher/test_update.sh pins every rule here to the owner: the judge's cases
// (--hp2-frontend, answers byte for byte) and the menu on real folders (--hp2-menu). Change the owner first.
protocol Hp2Files {
  func fileSize(_ p: String) -> Int64
  func delete(_ p: String)
  func makeDirectory(_ p: String)
  func findFiles(_ pattern: String) -> [String]
  func deleteCache(_ dir: String)   // not original: the port's <slot>/cache folder (clear)
}

enum Hp2FrontEnd {
  static let slots = 6
  static let originalSave = "Save0.usa", portSave = "save0.hp1sav"   // the slot's save file: the judge's / the port's
  static func join(_ a: String, _ b: String) -> String { a.isEmpty || a.hasSuffix("\\") ? a + b : a + "\\" + b }
  static func slotDir(_ savePath: String, _ n: Int) -> String { join(savePath, "Slot") + String(n) }
  struct Slot { let n: Int; let dir: String; let used: Bool; let thumb: String? }

  static func scan(_ savePath: String, _ fs: Hp2Files, saveFile: String = originalSave) -> [Slot] {
    (1...slots).map { n in
      let dir = slotDir(savePath, n)
      fs.makeDirectory(dir)
      let used = fs.fileSize(join(dir, saveFile)) >= 1
      if !used { clear(dir, fs) }
      return Slot(n: n, dir: dir, used: used, thumb: used ? join(dir, "Save0.bmp") : nil)
    }
  }
  static func clear(_ dir: String, _ fs: Hp2Files) {
    if dir.isEmpty { return }
    for f in fs.findFiles(join(dir, "*.*")) where fs.fileSize(join(dir, f)) != 0 { fs.delete(join(dir, f)) }
    fs.deleteCache(dir)
  }

  enum Launch { case newGame, loadGame }
  static func asksToReplace(_ s: Slot) -> Bool { s.used }
  static func newGame(_ s: Slot, confirmReplace: () -> Bool, _ fs: Hp2Files) -> Bool {
    if asksToReplace(s) && !confirmReplace() { return false }
    clear(s.dir, fs)
    return true
  }
  static func loadGame(_ s: Slot) -> Bool { s.used }
  static func commandLine(_ what: Launch, _ slot: Int, _ cmdline: String) -> String {
    let s = " -SAVESLOT=\(slot)"
    return what == .newGame ? "PrivetDr.unr " + s + cmdline : cmdline + " -LOADGAME=0 " + s
  }
  static func label(_ s: Slot, empty: String, used: String) -> String { "\(s.n) - \(s.used ? used : empty)" }

  // Path.GetFullPath on Unix: absolute against the working directory, "." and ".." resolved textually (no symlinks;
  // Foundation's standardizing would also drop a "/private" prefix, which .NET keeps).
  static func fullPath(_ p: String) -> String {
    var parts: [Substring] = []
    for c in (p.hasPrefix("/") ? p : FileManager.default.currentDirectoryPath + "/" + p).split(separator: "/") {
      if c == ".." { _ = parts.popLast() } else if c != "." { parts.append(c) }
    }
    return "/" + parts.joined(separator: "/")
  }
  // Path.GetDirectoryName(Path.GetFullPath(hp1DataDir)) + HP2Data/Save
  static func saveDir(_ hp1DataDir: String) -> String { (fullPath(hp1DataDir) as NSString).deletingLastPathComponent + "/HP2Data/Save" }

  // Files under one directory; a path resolving outside it is refused.
  struct Files: Hp2Files {
    let root: String
    init(_ dir: String) { root = fullPath(dir) }
    func host(_ p: String) -> String? {
      let q = p.replacingOccurrences(of: "\\", with: "/")
      let h = fullPath(q.hasPrefix("/") ? q : root + "/" + q)
      return h == root || h.hasPrefix(root + "/") ? h : nil
    }
    func fileSize(_ p: String) -> Int64 {
      var d: ObjCBool = false
      guard let h = host(p), FileManager.default.fileExists(atPath: h, isDirectory: &d), !d.boolValue,
            let s = (try? FileManager.default.attributesOfItem(atPath: h))?[.size] as? NSNumber else { return -1 }
      return s.int64Value
    }
    func delete(_ p: String) { if let h = host(p) { try? FileManager.default.removeItem(atPath: h) } }
    func deleteCache(_ dir: String) {
      var d: ObjCBool = false
      if let h = host(join(dir, "cache")), FileManager.default.fileExists(atPath: h, isDirectory: &d), d.boolValue { try? FileManager.default.removeItem(atPath: h) }
    }
    func makeDirectory(_ p: String) { if let h = host(p) { try? FileManager.default.createDirectory(atPath: h, withIntermediateDirectories: true) } }
    func findFiles(_ pattern: String) -> [String] {
      guard let h = host(pattern) else { return [] }
      let dir = (h as NSString).deletingLastPathComponent
      return ((try? FileManager.default.contentsOfDirectory(atPath: dir)) ?? []).filter {
        var d: ObjCBool = false
        return FileManager.default.fileExists(atPath: dir + "/" + $0, isDirectory: &d) && !d.boolValue
      }
    }
  }

  // English words for HP2's front-end pages when the game's files have none (NOT ORIGINAL; the US edition's Startup.int /
  // HPMenu.int). Same
  // table as launcher/Desktop/Logic.cs Hp2FrontEnd.Words (launcher/test_update.sh compares --hp2-menu).
  static let words: [String: String] = [
    "Startup/IDDIALOG_FrontEndPageMainMenu/IDC_Title": "Main Menu",
    "Startup/IDDIALOG_FrontEndPageMainMenu/IDC_Instructions": "To Play Harry Potter click on New Game or Load Game. Click on Options for Video, Sound and Joystick options.",
    "Startup/IDDIALOG_FrontEndPageMainMenu/IDC_NewGame": "New Game",
    "Startup/IDDIALOG_FrontEndPageMainMenu/IDC_LoadGame": "Load Game",
    "Startup/IDDIALOG_FrontEndPageMainMenu/IDC_Options": "Options",
    "Startup/IDDIALOG_FrontEndPageNewGame/IDC_Title": "New Game",
    "Startup/IDDIALOG_FrontEndPageNewGame/IDC_Instructions": "Start a NEW game by clicking on the slot you wish to use.",
    "Startup/IDDIALOG_FrontEndPageNewGame/IDC_SlotEmpty": "Empty",
    "Startup/IDDIALOG_FrontEndPageNewGame/IDC_SlotUsed": "Used",
    "Startup/IDDIALOG_FrontEndPageLoadGame/IDC_Title": "Loading Game",
    "Startup/IDDIALOG_FrontEndPageLoadGame/IDC_Instructions": "Load a game by clicking on a previously used slot.",
    "Startup/IDDIALOG_FrontEndPageLoadGame/IDC_SlotEmpty": "Empty",
    "Startup/IDDIALOG_FrontEndPageLoadGame/IDC_SlotUsed": "Used",
    "HPMenu/All/Select_Game_0001": "Are you sure you want to replace this game?",
    "HPMenu/All/Select_Game_0002": "Replace Game",
  ]
  // The page text in the game's language (DECISIONS 2026-12-16 "HP2 launcher New/Load page language", with the launcher UI
  // translation): as the original's Localize on the data the engine runs, System/<package>.<Language>, else
  // System/<package>.int; read as FConfigFile (Launcher.loadIni, iniValue). Language: the settings overlay's
  // [Engine.Engine] Language (the launcher's choice, <saveDir>/../HPEngineData/Default.ini), else the install's
  // System/Default.ini. A choice of a Languages/<code> folder (GameLanguage.cs) puts that folder's System/ first, as the
  // engine's working copy does. A key no file has, or no game folder: the English words above. MIRROR of launcher/Desktop
  // Logic.cs Hp2FrontEnd.Localize (launcher/test_update.sh compares --hp2-menu on real folders).
  static func dataOverlay(_ saveDir: String) -> URL {
    URL(fileURLWithPath: saveDir).deletingLastPathComponent().appendingPathComponent("HPEngineData")
  }
  // What the HP2 tab shows: its pages in the LAUNCHER's language (author 2026-12-20, like the two buttons and Play): the US
  // edition's words above through tr; a key without a word stays the key. localize (the game's own text) stays for --hp2-menu.
  static func ui(_ package: String, _ section: String, _ key: String) -> String { tr(words[package + "/" + section + "/" + key] ?? key) }
  static func localize(_ gameDir: String, _ package: String, _ section: String, _ key: String, saveDir: String? = nil) -> String {
    let game = URL(fileURLWithPath: gameDir), data = saveDir.map(dataOverlay)
    let overlay = data.flatMap { Launcher.loadIni(Launcher.languageSettings(game, data: $0)) }
    let chosen = Launcher.selectedLanguage(game: game, data: data).flatMap { c in Launcher.languages(game: game).first { $0.code == c } }
    let lang = overlay.flatMap { Launcher.iniValue($0, "Engine.Engine", "Language") }
      ?? Hp3Scope.find(gameDir, ["System", "Default.ini"], dir: false).flatMap { Launcher.loadIni(URL(fileURLWithPath: $0)) }
        .flatMap { Launcher.iniValue($0, "Engine.Engine", "Language") } ?? "int"
    let roots = (chosen?.languages).flatMap { Hp3Scope.find(gameDir, ["Languages", $0], dir: true) }.map { [$0, gameDir] } ?? [gameDir]
    for ext in (lang.caseInsensitiveCompare("int") == .orderedSame ? ["int"] : [lang, "int"]) {
      for r in roots {
        if let f = Hp3Scope.find(r, ["System", package + "." + ext], dir: false), let text = Launcher.loadIni(URL(fileURLWithPath: f)),
           let v = Launcher.iniValue(text, section, key) { return v }
      }
    }
    return words[package + "/" + section + "/" + key] ?? key
  }
  static func playArgs(_ gameDir: String, _ saveDir: String, _ cmdline: String) -> [String] {
    ["--root", gameDir, "--launched-by-launcher", "--hp2-savedir", saveDir, "--hp2-cmdline", cmdline]
  }

  // The judge's case kinds (tools/hp2/frontend_judge.py), answered as launcher/Desktop.Tests --hp2-frontend does.
  final class FakeFiles: Hp2Files {
    var size: (String) -> Int64 = { _ in -1 }
    var names: [String] = []
    var finds: [String] = [], deletes: [String] = [], dirs: [String] = []
    func fileSize(_ p: String) -> Int64 { size(p) }
    func delete(_ p: String) { deletes.append(p) }
    func makeDirectory(_ p: String) { dirs.append(p) }
    func findFiles(_ pattern: String) -> [String] { finds.append(pattern); return names }
    func deleteCache(_ dir: String) {}
  }
  // "...Slot<digit><tail>" -> the digit (the C# side's regex Slot(\d)<tail>$)
  static func slotOf(_ p: String, _ tail: String) -> Int? {
    guard p.hasSuffix(tail) else { return nil }
    let head = p.dropLast(tail.count)
    guard let d = head.last, d.isASCII, d.isNumber, head.dropLast().hasSuffix("Slot") else { return nil }
    return Int(String(d))
  }
  static func answer(_ line: String) -> String {
    let f = line.components(separatedBy: "\t")
    switch f[0] {
    case "launch":
      return "open|" + commandLine(f[1] == "new" ? .newGame : .loadGame, Int(f[2])!, f.count > 3 ? f[3] : "")
    case "click":
      let n = Int(f[2])!, used = f[3] == "1", yes = f[4] == "1"
      var asked = false
      let fs = FakeFiles(), slot = Slot(n: n, dir: "S\(n)", used: used, thumb: nil)
      let go = f[1] == "new" ? newGame(slot, confirmReplace: { asked = true; return yes }, fs) : loadGame(slot)
      let code = f[1] == "new" ? "1" : "2"
      return "ask=\(asked ? 1 : 0)|clear=\(fs.finds.isEmpty ? "" : String(n))|ini=\(go ? "LaunchCode=\(code),UseSaveSlot=\(n)" : "")|end=\(go ? "0" : "")"
    case "clear":
      let fs = FakeFiles()
      let files: [(name: String, size: Int64)] = f[3] == "-" ? [] : f[3].split(separator: ",").map { x in
        let p = x.split(separator: ":"); return (String(p[0]), Int64(p[1])!) }
      fs.names = files.map(\.name)
      fs.size = { p in files.first { join(f[2], $0.name) == p }?.size ?? -1 }
      clear(f[2], fs)
      return "find=\(fs.finds.joined(separator: ","))|delete=\(fs.deletes.joined(separator: ","))|used=0"
    default:  // scan
      let sz = f[2].components(separatedBy: ",")
      let fs = FakeFiles()
      fs.size = { p in slotOf(p, "\\Save0.usa").flatMap { sz[$0 - 1] == "-" ? nil : Int64(sz[$0 - 1]) } ?? -1 }
      let slots = scan(f[1], fs)
      let cleared = fs.finds.map { p in slotOf(p, "\\*.*").map(String.init) ?? "" }
      return "slots=" + slots.map { s in "\(s.n):\(s.dir):\(s.used ? 1 : 0)" }.joined(separator: ";") + "|mkdir=" + fs.dirs.joined(separator: ",")
        + "|clear=" + cleared.joined(separator: ",") + "|thumb=" + slots.compactMap(\.thumb).joined(separator: ",")
    }
  }

  // The menu on real folders (launcher/test_update.sh against Desktop.Tests --hp2-menu): the save directory, the page
  // texts, the slots after the scan, a click's outcome and engine arguments, then the files left in the save directory.
  static func menuReport(hp1Data: String, root: String, click: (Launch, Int, Bool)?) -> [String] {
    let sd = saveDir(hp1Data), fs = Files(sd)
    func L(_ s: String, _ k: String) -> String { localize(root, "Startup", s, k, saveDir: sd) }
    let slots = scan("", fs, saveFile: portSave)
    var o = ["savedir=" + sd,
             "main=" + ["IDC_Title", "IDC_Instructions", "IDC_NewGame", "IDC_LoadGame", "IDC_Options"].map { k in L("IDDIALOG_FrontEndPageMainMenu", k) }.joined(separator: "|")]
    for p in ["NewGame", "LoadGame"] {
      let s = "IDDIALOG_FrontEndPage" + p
      o.append(p + "=" + L(s, "IDC_Title") + "|" + slots.map { x in label(x, empty: L(s, "IDC_SlotEmpty"), used: L(s, "IDC_SlotUsed")) }.joined(separator: "|"))
    }
    o.append("slots=" + slots.map { s in "\(s.n):\(s.used ? 1 : 0):\(s.thumb ?? "-")" }.joined(separator: ";"))
    o.append("ask=" + localize(root, "HPMenu", "All", "Select_Game_0002", saveDir: sd) + "|" + localize(root, "HPMenu", "All", "Select_Game_0001", saveDir: sd))
    if let (what, n, yes) = click {
      let s = slots[n - 1]
      let go = what == .newGame ? newGame(s, confirmReplace: { yes }, fs) : loadGame(s)
      o.append("go=\(go ? 1 : 0)" + (go ? " " + playArgs(root, sd, commandLine(what, n, "")).joined(separator: "|") : ""))
    }
    let files = (FileManager.default.subpaths(atPath: sd) ?? []).filter { r in
      var d: ObjCBool = false
      return FileManager.default.fileExists(atPath: sd + "/" + r, isDirectory: &d) && !d.boolValue }
    o.append("files=" + files.sorted { a, b in Array(a.utf16).lexicographicallyPrecedes(Array(b.utf16)) }.joined(separator: ","))
    return o
  }
}

// ── The launcher's own UI language (DECISIONS 2026-12-15 "Launcher UI languages", 2026-12-16 "Launcher redesign",
// 2026-12-18 "Launcher UI in six more languages"): English, Russian, French, German, Italian, Spanish, Portuguese, Polish; the
// system's language picks (the first preferred language's primary code when it is one of these, else English), a choice in
// Settings overrides it (launcher-language.txt in the data directory: the language code; none: the system's). One table per
// language, keyed by the English text, every language with the same keys; a text a table has not is shown in English. The
// same tables as launcher/Desktop Tr.cs (launcher/test_update.sh compares --ui-strings). The command-line modes (the checks)
// always answer in English.
enum Tr {
  nonisolated(unsafe) static var lang = "en"
  // The UI languages in the Settings list's order (after "System"), each named in its own language.
  static let codes = ["en", "ru", "de", "es", "fr", "it", "pl", "pt"]
  static let names = ["en": "English", "ru": "Русский", "de": "Deutsch", "es": "Español", "fr": "Français", "it": "Italiano", "pl": "Polski", "pt": "Português"]
  static let choices: [String?] = [nil] + codes
  // The system's UI language: the primary code of the first preferred language ("pt-BR" -> "pt") when supported, else English.
  static func system(_ preferred: String?) -> String {
    let p = String((preferred ?? "").lowercased().prefix { $0 != "-" && $0 != "_" && $0 != "." && $0 != "@" })
    return codes.contains(p) ? p : "en"
  }
  static func apply(_ choice: String?) { lang = choice.flatMap { codes.contains($0) ? $0 : nil } ?? system(Locale.preferredLanguages.first) }
  // The Settings row's labels: each language in its own name, "System" in the UI's language.
  static func choiceLabel(_ c: String?) -> String { c.flatMap { names[$0] } ?? t("System") }
  static func t(_ s: String) -> String { tables[lang]?[s] ?? s }
  // The plural forms (CLDR): Russian and Polish one / few / many, French and Portuguese one for 0 and 1, the others one for 1.
  static func savedGames(_ n: Int) -> String {
    let m10 = n % 10, m100 = n % 100, few = (2...4).contains(m10) && !(12...14).contains(m100)
    switch lang {
    case "ru": return "\(n) " + (m10 == 1 && m100 != 11 ? "сохранённая игра" : few ? "сохранённые игры" : "сохранённых игр")
    case "pl": return "\(n) " + (n == 1 ? "zapisana gra" : few ? "zapisane gry" : "zapisanych gier")
    case "fr": return "\(n) " + (n <= 1 ? "partie sauvegardée" : "parties sauvegardées")
    case "pt": return "\(n) " + (n <= 1 ? "jogo salvo" : "jogos salvos")
    case "de": return "\(n) " + (n == 1 ? "gespeichertes Spiel" : "gespeicherte Spiele")
    case "it": return "\(n) " + (n == 1 ? "partita salvata" : "partite salvate")
    case "es": return "\(n) " + (n == 1 ? "partida guardada" : "partidas guardadas")
    default: return "\(n) " + (n == 1 ? "saved game" : "saved games")
    }
  }
  // launcher/test_update.sh --ui-strings (and launcher/Desktop.Tests, the same lines): each language's table sorted by key
  // (UTF-16 code units), the plurals of every language, then the gaps: a key one language has and another not ("missing"),
  // a text whose %@ count differs from its key's ("args").
  static func dump() -> [String] {
    func sorted(_ a: [String]) -> [String] { a.sorted { Array($0.utf16).lexicographicallyPrecedes(Array($1.utf16)) } }
    var o: [String] = []
    let langs = codes.filter { $0 != "en" }
    for l in langs { for k in sorted(Array(tables[l]!.keys)) { o.append(l + "\t" + k + "\t" + tables[l]![k]!) } }
    let keep = lang
    for l in codes { lang = l; for n in [0, 1, 2, 5, 11, 21, 22, 25, 111] { o.append("saved \(l) \(n)\t" + savedGames(n)) } }
    lang = keep
    let all = Set(langs.flatMap { tables[$0]!.keys })
    for l in langs { for k in sorted(Array(all.subtracting(tables[l]!.keys))) { o.append("missing " + l + "\t" + k) } }
    func args(_ s: String) -> Int { s.components(separatedBy: "%@").count - 1 }
    for l in langs { for k in sorted(Array(tables[l]!.keys)) where args(k) != args(tables[l]![k]!) { o.append("args " + l + "\t" + k) } }
    return o
  }
  // The French, German, Italian, Spanish, Portuguese (Brazil) and Polish texts are machine-made (2026-12-18), not checked by
  // a native speaker. The games' titles are their official titles in each language (DECISIONS 2026-12-18).
  static let tables: [String: [String: String]] = ["ru": ru, "de": de, "es": es, "fr": fr, "it": it, "pl": pl, "pt": pt]
  static let ru: [String: String] = [   // Russian
    // tabs, footer, banners
    "Harry Potter 1": "Гарри Поттер 1", "Harry Potter 2": "Гарри Поттер 2", "Harry Potter 3": "Гарри Поттер 3",
    "Settings": "Настройки", "Back": "Назад", "Select": "Выбрать", "Game": "Игра",
    // the phone start screen's touch-controls editor (hpengine/TouchEditor.cs)
    "Touch controls": "Сенсорное управление", "On foot": "Пешком", "On the broom": "На метле", "In flight": "В полёте", "Flap": "Взмах крыльев", "Duel": "Дуэль", "Lesson": "Урок", "Done": "Готово", "Movement": "Движение",
    "Jump": "Прыжок", "Cast": "Заклинание", "Menu": "Меню", "Skip": "Пропуск", "Boost": "Ускорение", "Brake": "Тормоз",
    "Size": "Размер", "Opacity": "Непрозрачность", "Position": "Положение", "On foot: %@": "Пешком: %@", "In place": "На месте", "Under the finger": "Под пальцем",
    "Camera speed": "Скорость камеры", "Hand": "Рука", "Stick": "Стик", "Right-handed": "Правша", "Left-handed": "Левша",
    "Pointer": "Указатель", "Trackpad": "Трекпад",
    // the phone start screen's other entries and pages (hpengine/MobileShell*.cs)
    "Options": "Параметры", "This game": "Эта игра", "last run": "последний запуск", "Unpack it first, then add the folder or a .zip": "Сначала распакуйте, затем добавьте папку или .zip",
    "Share log": "Отправить журнал", "Play once first": "Сначала сыграйте", "About": "О программе",
    "Version %@": "Версия %@", "Version %@ is out": "Вышла версия %@", "Release page": "Страница выпуска",
    "Version %@ is up to date": "Версия %@ — последняя", "Checking…": "Проверка…", "Source code": "Исходный код",
    "All licences": "Все лицензии", "Check for new versions automatically": "Проверять новые версии автоматически", "HPEngine runs the Harry Potter PC games from your own copies. No game files are included.": "HPEngine запускает игры о Гарри Поттере для ПК с ваших собственных копий. Файлов игр в программе нет.",
    "Free software under the GNU GPL v3. It comes with no warranty.": "Свободная программа по лицензии GNU GPL v3. Без каких-либо гарантий.", "swipe, stick or arrows to scroll": "листайте пальцем, стиком или стрелками", "Add .zip…": "Добавить .zip…",
    "No mods yet.": "Модов пока нет.", "Add a mod's .zip or folder, or copy the mod's folder into": "Добавьте .zip или папку мода или скопируйте папку мода в", "Add a mod's .zip or folder.": "Добавьте .zip или папку мода.",
    "Unpack .7z and .rar first. A mod's installer (.exe) is never run.": "Архивы .7z и .rar сначала распакуйте. Установщик мода (.exe) никогда не запускается.", "Mods are experimental: a mod may not work.": "Моды — экспериментальная функция: мод может не работать.", "Adding %@": "Добавляется %@",
    "1 file of %@ is not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "Мод %@: 1 файл лежит не в папке игры (System, Maps, ...). Распакуйте мод так, чтобы эти папки были прямо в Mods/%@",
    "%@ files of %@ are not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "Файлов не в папке игры (System, Maps, ...): %@, мод %@. Распакуйте мод так, чтобы эти папки были прямо в Mods/%@",
    "%@ and %@ both have %@: the game uses %@'s (later in the order)": "В модах %@ и %@ есть одно и то же: %@. Игра берёт файл мода %@ (он позже по порядку)",
    "%@ and 1 more file": "%@ и ещё 1 файл",
    "%@ and %@ more files": "%@ и ещё файлов: %@",
    "Slot %@ was saved with other mods: loading it may restart its level with the progress you had when you entered it.": "Ячейка %@ сохранена с другими модами: при загрузке уровень может начаться заново с тем прогрессом, что был при входе в него.",
    "Slots %@ were saved with other mods: loading them may restart their level with the progress you had when you entered it.": "Ячейки %@ сохранены с другими модами: при загрузке уровень может начаться заново с тем прогрессом, что был при входе в него.",
    "Slot %@ was saved by an older version: it does not load while mods are on.": "Ячейка %@ сохранена старой версией: с включёнными модами она не загружается.",
    "Slots %@ were saved by an older version: they do not load while mods are on.": "Ячейки %@ сохранены старой версией: с включёнными модами они не загружаются.",
    "%@ was made for a newer HP2 engine and does not run in HPEngine": "%@ сделан для более нового движка HP2 и не работает в HPEngine",
    "%@ was made for a newer HP2 engine and does not run in HPEngine. Turn it off in Mods.": "%@ сделан для более нового движка HP2 и не работает в HPEngine. Выключите его в разделе «Моды».",
    "Could not change the mods: %@": "Не удалось изменить моды: %@",
    "Could not read %@: %@": "Не удалось прочитать %@: %@",
    "There is no file or folder %@.": "Нет такого файла или папки: %@.",
    "%@ is not a mod folder, a game package or a .zip, .7z or .rar archive. HPEngine never runs a mod's installer: unpack the mod first, then add its folder.": "%@ — это не папка мода, не игровой пакет и не архив .zip, .7z или .rar. HPEngine никогда не запускает установщик мода: сначала распакуйте мод, затем добавьте его папку.",
    "%@ contains the game install, so it can't be added as a mod. Add the mod's own folder instead.": "В %@ находится сама игра, поэтому это нельзя добавить как мод. Добавьте папку самого мода.",
    "There is already a mod named %@. Remove it first to add this one.": "Мод с именем %@ уже есть. Сначала удалите его, чтобы добавить этот.",
    "Not enough free space: %@ MB needed, %@ MB free.": "Недостаточно свободного места: нужно %@ МБ, свободно %@ МБ.",
    "Not enough free space: %@ needed, %@ free.": "Недостаточно свободного места: нужно %@, свободно %@.",
    "%@ holds no files.": "В %@ нет файлов.",
    "it has an entry that would be written outside the mod folder (%@)": "в нём есть запись, которая попала бы за пределы папки мода (%@)",
    "This archive can't be opened here: %@. Unpack it first, then add the unpacked folder.": "Этот архив здесь не открыть: %@. Сначала распакуйте его, затем добавьте распакованную папку.",
    "The folder has a file with a name that cannot be copied: %@": "В папке есть файл с именем, которое нельзя скопировать: %@",
    "The folder %@ is already there.": "Папка %@ уже есть.",
    "The chosen folder is not this game (%@).": "Выбранная папка — не эта игра (%@).",
    "The copy failed (%@: %@).": "Копирование не удалось (%@: %@).",
    "This device has no folder picker.": "На этом устройстве нет окна выбора папки.",
    "The folder could not be read (its provider gave no listing).": "Не удалось прочитать папку (её источник не отдал список файлов).",
    "The file %@ could not be opened.": "Не удалось открыть файл %@.",
    "it is empty": "она пуста",
    "no System/%@": "нет файла System/%@",
    "no System/%@; %@": "нет файла System/%@; %@",
    "it has System/%@: it is the third game": "в ней есть System/%@: это третья игра",
    "the directory does not exist": "такой папки нет",
    "no directory %@/": "нет папки %@/",
    "the app is not allowed to read it": "приложению не разрешено её читать",
    "The folder %@ in %@ is not this game (%@).": "Папка %@ в %@ — не эта игра (%@).",
    "Choose the folder of your installed PC game (the one with System and Maps inside). It is copied into the app.": "Выберите папку установленной PC-игры (в ней лежат System и Maps). Она будет скопирована в приложение.",
    "Copy your installed PC game folder into %@ and name it %@.": "Скопируйте папку установленной PC-игры в %@ и назовите её %@.",
    "HPEngineData/Default.ini is not writable": "HPEngineData/Default.ini недоступен для записи",
    "Fonts: %@": "Шрифты: %@",
    "HPEngine %@ is available": "Доступна HPEngine %@", "Downloading Launcher %@…": "Загрузка лаунчера %@…", "What's new": "Что нового",
    "Update": "Обновить", "Quit the game first": "Сначала закройте игру", "Open log": "Открыть журнал", "Dismiss": "Закрыть", "Selected": "Выбрано",
    // game pages
    "Harry Potter": "Гарри Поттер", "Harry Potter and the Sorcerer's Stone": "Гарри Поттер и философский камень",
    "Harry Potter and the Philosopher's Stone": "Гарри Поттер и философский камень",
    "Harry Potter and the Chamber of Secrets": "Гарри Поттер и Тайная комната",
    "Harry Potter and the Prisoner of Azkaban": "Гарри Поттер и узник Азкабана",
    "Ready to play": "Готово к игре", "Playing": "Идёт игра", "Playing…": "Идёт игра…", "Play": "Играть", "New Game": "Новая игра", "Load Game": "Загрузить игру",
    "Loading Game": "Загрузить игру", "Start a NEW game by clicking on the slot you wish to use.": "Чтобы начать НОВУЮ игру, выберите ячейку для сохранения.", "Load a game by clicking on a previously used slot.": "Чтобы загрузить игру, выберите занятую ячейку.", "Empty": "Пусто", "Used": "Занято", "Are you sure you want to replace this game?": "Заменить эту игру?", "Replace Game": "Замена игры", "Yes": "Да", "No": "Нет", "Not installed": "Не установлена",
    "One language in this edition": "В этом издании один язык", "Not for this game": "Не для этой игры",
    "Not in this build": "Нет в этой сборке",
    "Language": "Язык игры", "Game default": "Как в игре", "Mods": "Моды", "None": "Нет", "%@ of %@ on": "включено %@ из %@", "Notes": "Замечания",
    "Start map": "Стартовая карта", "Game (normal start)": "Игра (обычный старт)", "Unavailable (%@)": "Недоступен (%@)",
    // Windows/Linux-only buttons (one table for both launchers)
    "Choose folder…": "Выбрать папку…", "Add Folder…": "Добавить папку…", "Add to Steam…": "Добавить в Steam…",
    // setup
    "Set up once from your own copy of the game. Nothing of the game is included.": "Один раз установите игру со своей копии. Файлов игры в HPEngine нет.",
    "Installing…": "Установка…", "Install Again": "Установить заново", "Install": "Установить", "Add more…": "Добавить ещё…", "Clear": "Очистить",
    "Choose…": "Выбрать…", "You can close the window: the copy resumes next time.": "Окно можно закрыть: копирование продолжится в следующий раз.",
    "Install to": "Куда установить", "Install location…": "Выбрать папку…", "Drop your copy of the game here": "Перетащите сюда свою копию игры",
    "Installed game folder, game CD, disc image (.iso, .bin/.cue, .mdf), installer (Setup.exe) or .zip": "Папка установленной игры, компакт-диск, образ диска (.iso, .bin/.cue, .mdf), установщик (Setup.exe) или .zip",
    "Looking for the game": "Поиск игры", "Unpacking": "Распаковка", "Checking the game files": "Проверка файлов игры", "Copying game data": "Копирование данных игры",
    "Game language": "Язык игры", "This disc has the game in several languages. Which one should be installed?": "На этом диске игра на нескольких языках. Какой установить?",
    "Cancel": "Отмена", "The setup stopped unexpectedly (code %@).": "Установка неожиданно прервалась (код %@).",
    "The installed game folder, the game CD or its image (.iso, .bin/.cue, .mdf), its installer, or a .zip of the game": "Папка установленной игры, компакт-диск или его образ (.iso, .bin/.cue, .mdf), установщик или .zip с игрой",
    "Where to install the game (an empty folder)": "Куда установить игру (пустая папка)",
    "Could not save the install location: %@": "Не удалось сохранить папку установки: %@",
    "Move HPEngine Launcher to the Applications folder, open it from there and try again.": "Переместите HPEngine Launcher в папку «Программы», откройте его оттуда и попробуйте снова.",
    // mods
    "Add Mod…": "Добавить мод…", "Open Mods Folder": "Открыть папку модов", "Refresh": "Обновить список", "folder missing": "нет папки",
    "runs scripts": "выполняет скрипты", "Its Lua scripts do not run on phones": "Его Lua-скрипты не работают на телефонах", "%@ is made for %@, not for this game": "Мод %@ сделан для %@, а не для этой игры",
    "Move %@ up": "Поднять %@", "Move %@ down": "Опустить %@", "Remove %@": "Удалить %@",
    "Enabled mods apply in number order: a higher number wins": "Включённые моды применяются по номерам: побеждает больший номер",
    "No mods yet. Drop a mod's folder or archive (.zip, .7z, .rar) here, or use Add Mod; it shows up here to switch on and off.": "Модов пока нет. Перетащите сюда папку или архив мода (.zip, .7z, .rar) или нажмите «Добавить мод»: он появится здесь, его можно будет включать и выключать.",
    "Remove mod?": "Удалить мод?", "Remove the mod %@? Its folder is moved to the Trash.": "Удалить мод %@? Его папка будет перемещена в Корзину.",
    "Remove the mod %@? Its folder is moved to the Recycle Bin.": "Удалить мод %@? Его папка будет перемещена в Корзину.", "Remove the mod %@? Its folder is deleted permanently.": "Удалить мод %@? Его папка будет удалена безвозвратно.",
    "A mod's folder, or its archive (.zip, .7z, .rar)": "Папка мода или его архив (.zip, .7z, .rar)",
    "Could not add the mod: %@": "Не удалось добавить мод: %@", "Could not add the mod: the setup stopped unexpectedly.": "Не удалось добавить мод: установка неожиданно прервалась.",
    "Could not remove the mod: %@": "Не удалось удалить мод: %@", "Could not save the mod list: %@": "Не удалось сохранить список модов: %@",
    // settings
    "Files": "Файлы", "Launcher": "Лаунчер", "Reset and remove": "Сброс и удаление", "Launcher language": "Язык лаунчера", "System": "Как в системе",
    "Open Saved Games Folder": "Открыть папку сохранений", "Open Logs Folder": "Открыть папку журналов",
    "Install Again from Other Files…": "Установить заново из других файлов…", "Change Game Folder…": "Сменить папку игры…",
    "Reset Settings…": "Сбросить настройки…", "Reset Gamepad Bindings…": "Сбросить привязки геймпада…", "Remove Game…": "Удалить игру…",
    "Saved games": "Сохранения", "Export saves…": "Экспортировать сохранения…", "Import saves…": "Импортировать сохранения…", "No saved games yet": "Сохранений пока нет", "Export puts this game's saved games into one .zip file. Import brings them back, or brings saves from HPEngine on a computer.": "Экспорт складывает сохранения этой игры в один файл .zip. Импорт возвращает их или переносит сохранения из HPEngine на компьютере.", "Saved games exported.": "Сохранения экспортированы.", "Saved games imported.": "Сохранения импортированы.", "This file has no saved games of this game.": "В этом файле нет сохранений этой игры.", "This file was refused. Nothing was changed.": "Этот файл отклонён. Ничего не изменено.", "The saved games could not be exported: %@": "Не удалось экспортировать сохранения: %@", "The saved games could not be imported: %@": "Не удалось импортировать сохранения: %@", "Replace saved games?": "Заменить сохранения?", "Saved games on this device in the same places will be replaced.": "Сохранения на этом устройстве в тех же местах будут заменены.", "Replace": "Заменить",
    "Check for Updates": "Проверить обновления", "About HPEngine Launcher": "О лаунчере HPEngine",
    "Reset settings?": "Сбросить настройки?", "Reset": "Сбросить", "Remove": "Удалить",
    "Video, sound and control settings go back to the game's defaults. Saved games are kept. The old files are moved to HPEngineData/settings-backup.": "Настройки видео, звука и управления вернутся к стандартным. Сохранения останутся. Старые файлы будут перемещены в HPEngineData/settings-backup.",
    "Reset gamepad bindings?": "Сбросить привязки геймпада?",
    "The gamepad buttons and the left stick go back to their default actions. Keyboard and mouse bindings and all other settings are kept.": "Кнопки геймпада и левый стик вернутся к стандартным действиям. Привязки клавиатуры и мыши и все остальные настройки останутся.",
    "Remove game?": "Удалить игру?",
    "HPEngine forgets the game folder %@. Its files are not touched; saved games and settings are kept.": "HPEngine забудет папку игры %@. Её файлы не изменятся; сохранения и настройки останутся.",
    "The installed game copy in %@ is moved to the Trash. Saved games, settings and mods are kept. Your own game files are not touched.": "Установленная копия игры в %@ будет перемещена в Корзину. Сохранения, настройки и моды останутся. Ваши собственные файлы игры не изменятся.",
    "Also delete saved games, settings and mods": "Также удалить сохранения, настройки и моды",
    "Could not remove the game: %@": "Не удалось удалить игру: %@",
    "Could not check for updates.": "Не удалось проверить обновления.", "HPEngine Launcher %@ is up to date.": "HPEngine Launcher %@ — последняя версия.",
    "HPEngine runs the Harry Potter PC games (2001-2004) from your own copies. No game files are included.": "HPEngine запускает компьютерные игры о Гарри Поттере (2001–2004) с ваших собственных копий. Файлов игр в HPEngine нет.",
    "Could not change game language: %@": "Не удалось сменить язык игры: %@", " and ": " и ",
    // the game languages' names (GameLanguage.cs Names) in the UI's language
    "English": "Английский", "Finnish": "Финский", "Danish": "Датский", "Swedish": "Шведский", "Norwegian": "Норвежский", "French": "Французский",
    "German": "Немецкий", "Italian": "Итальянский", "Spanish": "Испанский", "Russian": "Русский", "Polish": "Польский", "Hungarian": "Венгерский",
    "Portuguese": "Португальский", "Portuguese (Brazil)": "Португальский (Бразилия)", "Dutch": "Нидерландский", "Czech": "Чешский",
    "Japanese": "Японский", "Korean": "Корейский", "Thai": "Тайский", "Chinese (Simplified)": "Китайский (упрощённый)", "Chinese (Traditional)": "Китайский (традиционный)",
    "Installed Harry Potter and the Chamber of Secrets": "Установленная игра «Гарри Поттер и Тайная комната»",
    "Installed Harry Potter and the Prisoner of Azkaban": "Установленная игра «Гарри Поттер и узник Азкабана»",
    "Harry Potter 2 is not in this build.": "Гарри Поттера 2 нет в этой сборке.",
    // errors the launcher itself writes
    "The game stopped with an error (code %@).": "Игра остановилась с ошибкой (код %@).",
    "The mod %@ is on, but its folder is gone. Turn off %@ or put its folder back into Mods.": "Мод %@ включён, но его папки нет. Выключите %@ или верните его папку в Mods.",
    "The mods %@ are on, but their folders are gone. Turn off %@ or put their folders back into Mods.": "Моды %@ включены, но их папок нет. Выключите %@ или верните их папки в Mods.",
    // the data folder and portable mode (issue #28)
    "Data Folder": "Папка данных",
    "Data folder": "Папка данных",
    "Default": "По умолчанию",
    "Custom": "Своя",
    "Portable": "Переносной",
    "Location": "Расположение",
    "Portable mode": "Переносной режим",
    "Games, saves and settings are kept in your user folder:": "Игры, сохранения и настройки хранятся в папке пользователя:",
    "Games, saves and settings are kept in the folder you chose:": "Игры, сохранения и настройки хранятся в выбранной вами папке:",
    "Games, saves and settings are kept next to the launcher:": "Игры, сохранения и настройки хранятся рядом с лаунчером:",
    "Open Data Folder": "Открыть папку данных",
    "Change Folder…": "Изменить папку…",
    "Use the Default Folder…": "Вернуть папку по умолчанию…",
    "Keeps games, saves and settings in a folder next to the launcher, so HPEngine runs from a USB stick or an external drive.": "Игры, сохранения и настройки хранятся в папке рядом с лаунчером, поэтому HPEngine можно запускать с флешки или внешнего диска.",
    "Turn On Portable Mode…": "Включить переносной режим…",
    "Turn Off Portable Mode…": "Выключить переносной режим…",
    "Where to keep games, saves and settings": "Где хранить игры, сохранения и настройки",
    "Move your data?": "Перенести данные?",
    "From: %@\nTo: %@\nSize: %@\n\nMove copies everything, checks the copy, and only then removes the old files. Start Empty leaves your data where it is and starts fresh in the new folder. The launcher restarts afterwards.": "Откуда: %@\nКуда: %@\nРазмер: %@\n\n«Перенести» копирует всё, проверяет копию и только потом удаляет старые файлы. «Начать с пустой» оставляет данные на месте и начинает с чистой новой папки. После этого лаунчер перезапустится.",
    "Move": "Перенести",
    "Start Empty": "Начать с пустой",
    "Use the data in this folder?": "Использовать данные из этой папки?",
    "%@ already holds HPEngine data. HPEngine will use it as it is. Your current data stays in %@. The launcher restarts afterwards.": "В папке %@ уже есть данные HPEngine. HPEngine будет использовать их как есть. Текущие данные останутся в %@. После этого лаунчер перезапустится.",
    "Use this folder?": "Использовать эту папку?",
    "HPEngine will keep games, saves and settings in %@. The launcher restarts afterwards.": "HPEngine будет хранить игры, сохранения и настройки в %@. После этого лаунчер перезапустится.",
    "Use This Folder": "Использовать эту папку",
    "Moving data": "Перенос данных",
    "Copying… %@ of %@": "Копирование… %@ из %@",
    "Checking the copy… %@ of %@": "Проверка копии… %@ из %@",
    "Removing the old copy…": "Удаление старой копии…",
    "Not enough free space for %@: %@ needed, %@ free.": "Недостаточно свободного места для %@: нужно %@, свободно %@.",
    "HPEngine can't write to %@. Choose a folder you can change.": "HPEngine не может записывать в %@. Выберите папку, которую вам разрешено изменять.",
    "%@ is inside a game folder. HPEngine keeps its data out of game folders. Choose another folder.": "%@ находится внутри папки игры. HPEngine не хранит свои данные в папках игр. Выберите другую папку.",
    "%@ is inside HPEngine's own program files, which an update replaces. Choose another folder.": "%@ находится внутри программных файлов HPEngine, которые заменяются при обновлении. Выберите другую папку.",
    "%@ already has other files in it. Choose an empty folder.": "В папке %@ уже есть другие файлы. Выберите пустую папку.",
    "The new folder can't be inside the current data folder or contain it. Choose another folder.": "Новая папка не может находиться внутри текущей папки данных или содержать её. Выберите другую папку.",
    "macOS is running HPEngine from a temporary place because it was opened straight from the download. In Finder, move HPEngine to another folder, open it from there, then turn on portable mode.": "macOS запускает HPEngine из временного места, потому что программа открыта прямо из загрузки. Переместите HPEngine в Finder в другую папку, откройте оттуда и затем включите переносной режим.",
    "%@ can't hold the links your Mods folder uses. Your data was not moved.": "%@ не поддерживает ссылки, которые используются в вашей папке Mods. Данные не перенесены.",
    "The move stopped: %@. Nothing was lost: your data is still in %@.": "Перенос остановлен: %@. Ничего не потеряно: данные по-прежнему в %@.",
    "a copied file did not match its original": "скопированный файл не совпал с оригиналом",
    "Data moved": "Данные перенесены",
    "A data move did not finish": "Перенос данных не был завершён",
    "The move of your data to %@ was interrupted, and an unfinished copy (%@) was left there. Nothing was lost: HPEngine still uses %@.\n\nMove Again removes the unfinished copy and moves your data from the start. Remove Copy only removes the unfinished copy.": "Перенос данных в %@ был прерван, и там осталась незаконченная копия (%@). Ничего не потеряно: HPEngine по-прежнему использует %@.\n\n«Перенести заново» удаляет незаконченную копию и переносит данные с начала. «Удалить копию» только удаляет незаконченную копию.",
    "Move Again": "Перенести заново",
    "Remove Copy": "Удалить копию",
    "%@ already holds HPEngine data, last changed %@. Your current data in %@ is newer (last changed %@). If you use this folder, you will see the older saves and settings; your current data stays where it is. The launcher restarts afterwards.": "В папке %@ уже есть данные HPEngine, последнее изменение: %@. Текущие данные в %@ новее (последнее изменение: %@). Если использовать эту папку, вы увидите более старые сохранения и настройки; текущие данные останутся на месте. После этого лаунчер перезапустится.",
    "Your data is now in %@. Some old files could not be removed from %@; you can delete them yourself.": "Данные теперь в %@. Часть старых файлов не удалось удалить из %@; их можно удалить вручную.",
    "Data folder not found": "Папка данных не найдена",
    "HPEngine keeps your games, saves and settings in %@, and that folder is not available. If it is on an external drive, connect the drive and choose Try Again.": "HPEngine хранит игры, сохранения и настройки в %@, но эта папка сейчас недоступна. Если она на внешнем диске, подключите диск и нажмите «Повторить».",
    "Try Again": "Повторить",
    "Locate Folder…": "Указать папку…",
    "HPEngine can't read %@, the file that names your data folder. Your data has not been touched. Choose Locate Folder… and pick the folder that has the file .hpengine-data in it.": "HPEngine не может прочитать %@ — файл, в котором записана папка данных. Ваши данные не тронуты. Нажмите «Указать папку…» и выберите папку, в которой лежит файл .hpengine-data.",
    "A game is running from %@. Quit the game, then try again.": "Из папки %@ запущена игра. Закройте игру и повторите.",
    "Use the default folder?": "Использовать папку по умолчанию?",
    "HPEngine will use %@. Nothing in the other folder is deleted; choose it again in Settings to go back to it.": "HPEngine будет использовать %@. В другой папке ничего не удаляется; чтобы вернуться к ней, выберите её снова в настройках.",
    "Use Default Folder": "Использовать по умолчанию",
    "%@ is not an HPEngine data folder. Choose the folder that has the file .hpengine-data in it.": "%@ — не папка данных HPEngine. Выберите папку, в которой лежит файл .hpengine-data.",
    "Portable data can't be written": "Не удаётся записать переносные данные",
    "HPEngine is in portable mode but can't write to %@. Check that the drive is not write-protected, then choose Try Again.": "HPEngine работает в переносном режиме, но не может записывать в %@. Проверьте, что диск не защищён от записи, и нажмите «Повторить».",
    "Quit": "Выйти",
  ]
  static let fr: [String: String] = [   // French
    // tabs, footer, banners
    "Harry Potter 1": "Harry Potter 1", "Harry Potter 2": "Harry Potter 2", "Harry Potter 3": "Harry Potter 3",
    "Settings": "Paramètres", "Back": "Retour", "Select": "Sélectionner", "Game": "Jeu",
    // the phone start screen's touch-controls editor (hpengine/TouchEditor.cs)
    "Touch controls": "Commandes tactiles", "On foot": "À pied", "On the broom": "Sur le balai", "In flight": "En vol", "Flap": "Battre des ailes", "Duel": "Duel", "Lesson": "Leçon", "Done": "Terminé", "Movement": "Déplacement",
    "Jump": "Saut", "Cast": "Sort", "Menu": "Menu", "Skip": "Passer", "Boost": "Accélérer", "Brake": "Freiner",
    "Size": "Taille", "Opacity": "Opacité", "Position": "Position", "On foot: %@": "À pied : %@", "In place": "Sur place", "Under the finger": "Sous le doigt",
    "Camera speed": "Vitesse caméra", "Hand": "Main", "Stick": "Stick", "Right-handed": "Droitier", "Left-handed": "Gaucher",
    "Pointer": "Pointeur", "Trackpad": "Pavé tactile",
    // the phone start screen's other entries and pages (hpengine/MobileShell*.cs)
    "Options": "Options", "This game": "Ce jeu", "last run": "dernier lancement", "Unpack it first, then add the folder or a .zip": "Décompressez-le d'abord, puis ajoutez le dossier ou un .zip",
    "Share log": "Partager le journal", "Play once first": "Jouez d'abord une fois", "About": "À propos",
    "Version %@": "Version %@", "Version %@ is out": "La version %@ est sortie", "Release page": "Page de la version",
    "Version %@ is up to date": "La version %@ est à jour", "Checking…": "Recherche…", "Source code": "Code source",
    "All licences": "Toutes les licences", "Check for new versions automatically": "Rechercher les nouvelles versions automatiquement", "HPEngine runs the Harry Potter PC games from your own copies. No game files are included.": "HPEngine fait tourner les jeux Harry Potter pour PC à partir de vos propres copies. Aucun fichier de jeu n'est inclus.",
    "Free software under the GNU GPL v3. It comes with no warranty.": "Logiciel libre sous GNU GPL v3. Il est fourni sans aucune garantie.", "swipe, stick or arrows to scroll": "balayage, stick ou flèches pour défiler", "Add .zip…": "Ajouter un .zip…",
    "No mods yet.": "Aucun mod pour l'instant.", "Add a mod's .zip or folder, or copy the mod's folder into": "Ajoutez le .zip ou le dossier d'un mod, ou copiez le dossier du mod dans", "Add a mod's .zip or folder.": "Ajoutez le .zip ou le dossier d'un mod.",
    "Unpack .7z and .rar first. A mod's installer (.exe) is never run.": "Décompressez d'abord les .7z et .rar. L'installateur d'un mod (.exe) n'est jamais lancé.", "Mods are experimental: a mod may not work.": "Les mods sont expérimentaux : un mod peut ne pas fonctionner.", "Adding %@": "Ajout de %@",
    "1 file of %@ is not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "1 fichier de %@ n'est pas dans un dossier du jeu (System, Maps, ...) : décompressez le mod pour que ces dossiers soient directement dans Mods/%@",
    "%@ files of %@ are not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "%@ fichiers de %@ ne sont pas dans un dossier du jeu (System, Maps, ...) : décompressez le mod pour que ces dossiers soient directement dans Mods/%@",
    "%@ and %@ both have %@: the game uses %@'s (later in the order)": "%@ et %@ contiennent tous les deux %@ : le jeu utilise celui de %@ (plus loin dans l'ordre)",
    "%@ and 1 more file": "%@ et 1 autre fichier",
    "%@ and %@ more files": "%@ et %@ autres fichiers",
    "Slot %@ was saved with other mods: loading it may restart its level with the progress you had when you entered it.": "L'emplacement %@ a été sauvegardé avec d'autres mods : le charger peut recommencer son niveau avec la progression que vous aviez en y entrant.",
    "Slots %@ were saved with other mods: loading them may restart their level with the progress you had when you entered it.": "Les emplacements %@ ont été sauvegardés avec d'autres mods : les charger peut recommencer leur niveau avec la progression que vous aviez en y entrant.",
    "Slot %@ was saved by an older version: it does not load while mods are on.": "L'emplacement %@ a été sauvegardé par une ancienne version : il ne se charge pas tant que des mods sont activés.",
    "Slots %@ were saved by an older version: they do not load while mods are on.": "Les emplacements %@ ont été sauvegardés par une ancienne version : ils ne se chargent pas tant que des mods sont activés.",
    "%@ was made for a newer HP2 engine and does not run in HPEngine": "%@ a été conçu pour un moteur HP2 plus récent et ne fonctionne pas dans HPEngine",
    "%@ was made for a newer HP2 engine and does not run in HPEngine. Turn it off in Mods.": "%@ a été conçu pour un moteur HP2 plus récent et ne fonctionne pas dans HPEngine. Désactivez-le dans Mods.",
    "Could not change the mods: %@": "Impossible de modifier les mods : %@",
    "Could not read %@: %@": "Impossible de lire %@ : %@",
    "There is no file or folder %@.": "Il n'y a ni fichier ni dossier %@.",
    "%@ is not a mod folder, a game package or a .zip, .7z or .rar archive. HPEngine never runs a mod's installer: unpack the mod first, then add its folder.": "%@ n'est ni un dossier de mod, ni un paquet du jeu, ni une archive .zip, .7z ou .rar. HPEngine ne lance jamais l'installateur d'un mod : décompressez d'abord le mod, puis ajoutez son dossier.",
    "%@ contains the game install, so it can't be added as a mod. Add the mod's own folder instead.": "%@ contient l'installation du jeu et ne peut donc pas être ajouté comme mod. Ajoutez plutôt le dossier du mod.",
    "There is already a mod named %@. Remove it first to add this one.": "Il y a déjà un mod nommé %@. Supprimez-le d'abord pour ajouter celui-ci.",
    "Not enough free space: %@ MB needed, %@ MB free.": "Espace libre insuffisant : %@ Mo nécessaires, %@ Mo libres.",
    "Not enough free space: %@ needed, %@ free.": "Espace libre insuffisant : %@ nécessaires, %@ libres.",
    "%@ holds no files.": "%@ ne contient aucun fichier.",
    "it has an entry that would be written outside the mod folder (%@)": "elle contient une entrée qui serait écrite hors du dossier du mod (%@)",
    "This archive can't be opened here: %@. Unpack it first, then add the unpacked folder.": "Cette archive ne peut pas être ouverte ici : %@. Décompressez-la d'abord, puis ajoutez le dossier obtenu.",
    "The folder has a file with a name that cannot be copied: %@": "Le dossier contient un fichier dont le nom ne peut pas être copié : %@",
    "The folder %@ is already there.": "Le dossier %@ existe déjà.",
    "The chosen folder is not this game (%@).": "Le dossier choisi n'est pas ce jeu (%@).",
    "The copy failed (%@: %@).": "La copie a échoué (%@ : %@).",
    "This device has no folder picker.": "Cet appareil n'a pas de sélecteur de dossiers.",
    "The folder could not be read (its provider gave no listing).": "Le dossier n'a pas pu être lu (son fournisseur n'a pas donné la liste des fichiers).",
    "The file %@ could not be opened.": "Impossible d'ouvrir le fichier %@.",
    "it is empty": "il est vide",
    "no System/%@": "pas de System/%@",
    "no System/%@; %@": "pas de System/%@ ; %@",
    "it has System/%@: it is the third game": "il contient System/%@ : c'est le troisième jeu",
    "the directory does not exist": "le dossier n'existe pas",
    "no directory %@/": "pas de dossier %@/",
    "the app is not allowed to read it": "l'application n'a pas le droit de le lire",
    "The folder %@ in %@ is not this game (%@).": "Le dossier %@ dans %@ n'est pas ce jeu (%@).",
    "Choose the folder of your installed PC game (the one with System and Maps inside). It is copied into the app.": "Choisissez le dossier de votre jeu PC installé (celui qui contient System et Maps). Il est copié dans l'application.",
    "Copy your installed PC game folder into %@ and name it %@.": "Copiez le dossier de votre jeu PC installé dans %@ et nommez-le %@.",
    "HPEngineData/Default.ini is not writable": "HPEngineData/Default.ini n'est pas accessible en écriture",
    "Fonts: %@": "Polices : %@",
    "HPEngine %@ is available": "HPEngine %@ est disponible", "Downloading Launcher %@…": "Téléchargement du lanceur %@…", "What's new": "Nouveautés",
    "Update": "Mettre à jour", "Quit the game first": "Quittez d'abord le jeu", "Open log": "Ouvrir le journal", "Dismiss": "Fermer", "Selected": "Sélectionné",
    // game pages
    "Harry Potter": "Harry Potter", "Harry Potter and the Sorcerer's Stone": "Harry Potter à l'école des sorciers",
    "Harry Potter and the Philosopher's Stone": "Harry Potter à l'école des sorciers",
    "Harry Potter and the Chamber of Secrets": "Harry Potter et la Chambre des Secrets",
    "Harry Potter and the Prisoner of Azkaban": "Harry Potter et le Prisonnier d'Azkaban",
    "Ready to play": "Prêt à jouer", "Playing": "Partie en cours", "Playing…": "Partie en cours…", "Play": "Jouer", "New Game": "Nouvelle partie", "Load Game": "Charger une partie",
    "Loading Game": "Charger une partie", "Start a NEW game by clicking on the slot you wish to use.": "Pour commencer une NOUVELLE partie, cliquez sur l'emplacement de votre choix.", "Load a game by clicking on a previously used slot.": "Pour charger une partie, cliquez sur un emplacement déjà utilisé.", "Empty": "Vide", "Used": "Utilisé", "Are you sure you want to replace this game?": "Voulez-vous vraiment remplacer cette partie ?", "Replace Game": "Remplacer la partie", "Yes": "Oui", "No": "Non", "Not installed": "Non installé",
    "One language in this edition": "Une seule langue dans cette édition", "Not for this game": "Pas pour ce jeu",
    "Not in this build": "Absent de cette version",
    "Language": "Langue du jeu", "Game default": "Par défaut", "Mods": "Mods", "None": "Aucun", "%@ of %@ on": "%@ sur %@ activés", "Notes": "Remarques",
    "Start map": "Carte de départ", "Game (normal start)": "Jeu (démarrage normal)", "Unavailable (%@)": "Indisponible (%@)",
    // Windows/Linux-only buttons (one table for both launchers)
    "Choose folder…": "Choisir un dossier…", "Add Folder…": "Ajouter un dossier…", "Add to Steam…": "Ajouter à Steam…",
    // setup
    "Set up once from your own copy of the game. Nothing of the game is included.": "Installez le jeu une seule fois depuis votre propre copie. Aucun fichier du jeu n'est inclus.",
    "Installing…": "Installation…", "Install Again": "Réinstaller", "Install": "Installer", "Add more…": "Ajouter…", "Clear": "Effacer",
    "Choose…": "Choisir…", "You can close the window: the copy resumes next time.": "Vous pouvez fermer la fenêtre : la copie reprendra la prochaine fois.",
    "Install to": "Installer dans", "Install location…": "Choisir un dossier…", "Drop your copy of the game here": "Déposez ici votre copie du jeu",
    "Installed game folder, game CD, disc image (.iso, .bin/.cue, .mdf), installer (Setup.exe) or .zip": "Dossier du jeu installé, CD du jeu, image disque (.iso, .bin/.cue, .mdf), programme d'installation (Setup.exe) ou .zip",
    "Looking for the game": "Recherche du jeu", "Unpacking": "Décompression", "Checking the game files": "Vérification des fichiers du jeu", "Copying game data": "Copie des données du jeu",
    "Game language": "Langue du jeu", "This disc has the game in several languages. Which one should be installed?": "Ce disque contient le jeu en plusieurs langues. Laquelle installer ?",
    "Cancel": "Annuler", "The setup stopped unexpectedly (code %@).": "L'installation s'est arrêtée de façon inattendue (code %@).",
    "The installed game folder, the game CD or its image (.iso, .bin/.cue, .mdf), its installer, or a .zip of the game": "Le dossier du jeu installé, le CD du jeu ou son image (.iso, .bin/.cue, .mdf), son programme d'installation, ou un .zip du jeu",
    "Where to install the game (an empty folder)": "Où installer le jeu (un dossier vide)",
    "Could not save the install location: %@": "Impossible d'enregistrer le dossier d'installation : %@",
    "Move HPEngine Launcher to the Applications folder, open it from there and try again.": "Déplacez HPEngine Launcher dans le dossier Applications, ouvrez-le depuis cet emplacement et réessayez.",
    // mods
    "Add Mod…": "Ajouter un mod…", "Open Mods Folder": "Ouvrir le dossier des mods", "Refresh": "Actualiser", "folder missing": "dossier absent",
    "runs scripts": "exécute des scripts", "Its Lua scripts do not run on phones": "Ses scripts Lua ne fonctionnent pas sur téléphone", "%@ is made for %@, not for this game": "%@ est fait pour %@, pas pour ce jeu",
    "Move %@ up": "Monter %@", "Move %@ down": "Descendre %@", "Remove %@": "Supprimer %@",
    "Enabled mods apply in number order: a higher number wins": "Les mods activés s'appliquent dans l'ordre des numéros : le plus grand l'emporte",
    "No mods yet. Drop a mod's folder or archive (.zip, .7z, .rar) here, or use Add Mod; it shows up here to switch on and off.": "Aucun mod pour l'instant. Déposez ici le dossier ou l'archive d'un mod (.zip, .7z, .rar), ou utilisez Ajouter un mod ; il apparaîtra ici pour être activé ou désactivé.",
    "Remove mod?": "Supprimer le mod ?", "Remove the mod %@? Its folder is moved to the Trash.": "Supprimer le mod %@ ? Son dossier sera placé dans la Corbeille.",
    "Remove the mod %@? Its folder is moved to the Recycle Bin.": "Supprimer le mod %@ ? Son dossier sera placé dans la Corbeille.", "Remove the mod %@? Its folder is deleted permanently.": "Supprimer le mod %@ ? Son dossier sera supprimé définitivement.",
    "A mod's folder, or its archive (.zip, .7z, .rar)": "Le dossier d'un mod, ou son archive (.zip, .7z, .rar)",
    "Could not add the mod: %@": "Impossible d'ajouter le mod : %@", "Could not add the mod: the setup stopped unexpectedly.": "Impossible d'ajouter le mod : l'installation s'est arrêtée de façon inattendue.",
    "Could not remove the mod: %@": "Impossible de supprimer le mod : %@", "Could not save the mod list: %@": "Impossible d'enregistrer la liste des mods : %@",
    // settings
    "Files": "Fichiers", "Launcher": "Lanceur", "Reset and remove": "Réinitialiser et supprimer", "Launcher language": "Langue du lanceur", "System": "Langue du système",
    "Open Saved Games Folder": "Ouvrir le dossier des sauvegardes", "Open Logs Folder": "Ouvrir le dossier des journaux",
    "Install Again from Other Files…": "Réinstaller depuis d'autres fichiers…", "Change Game Folder…": "Changer le dossier du jeu…",
    "Reset Settings…": "Réinitialiser les paramètres…", "Reset Gamepad Bindings…": "Réinitialiser les touches de la manette…", "Remove Game…": "Supprimer le jeu…",
    "Saved games": "Sauvegardes", "Export saves…": "Exporter les sauvegardes…", "Import saves…": "Importer des sauvegardes…", "No saved games yet": "Aucune sauvegarde pour l'instant", "Export puts this game's saved games into one .zip file. Import brings them back, or brings saves from HPEngine on a computer.": "L'exportation place les sauvegardes de ce jeu dans un fichier .zip. L'importation les rétablit, ou apporte des sauvegardes de HPEngine sur un ordinateur.", "Saved games exported.": "Sauvegardes exportées.", "Saved games imported.": "Sauvegardes importées.", "This file has no saved games of this game.": "Ce fichier ne contient aucune sauvegarde de ce jeu.", "This file was refused. Nothing was changed.": "Ce fichier a été refusé. Rien n'a été modifié.", "The saved games could not be exported: %@": "Impossible d'exporter les sauvegardes : %@", "The saved games could not be imported: %@": "Impossible d'importer les sauvegardes : %@", "Replace saved games?": "Remplacer les sauvegardes ?", "Saved games on this device in the same places will be replaced.": "Les sauvegardes de cet appareil situées aux mêmes emplacements seront remplacées.", "Replace": "Remplacer",
    "Check for Updates": "Rechercher des mises à jour", "About HPEngine Launcher": "À propos de HPEngine Launcher",
    "Reset settings?": "Réinitialiser les paramètres ?", "Reset": "Réinitialiser", "Remove": "Supprimer",
    "Video, sound and control settings go back to the game's defaults. Saved games are kept. The old files are moved to HPEngineData/settings-backup.": "Les paramètres vidéo, son et commandes reviennent aux valeurs par défaut du jeu. Les sauvegardes sont conservées. Les anciens fichiers sont déplacés dans HPEngineData/settings-backup.",
    "Reset gamepad bindings?": "Réinitialiser les touches de la manette ?",
    "The gamepad buttons and the left stick go back to their default actions. Keyboard and mouse bindings and all other settings are kept.": "Les boutons de la manette et le stick gauche reprennent leurs actions par défaut. Les touches du clavier et de la souris ainsi que tous les autres paramètres sont conservés.",
    "Remove game?": "Supprimer le jeu ?",
    "HPEngine forgets the game folder %@. Its files are not touched; saved games and settings are kept.": "HPEngine oubliera le dossier du jeu %@. Ses fichiers ne sont pas modifiés ; les sauvegardes et les paramètres sont conservés.",
    "The installed game copy in %@ is moved to the Trash. Saved games, settings and mods are kept. Your own game files are not touched.": "La copie installée du jeu dans %@ sera placée dans la Corbeille. Les sauvegardes, les paramètres et les mods sont conservés. Vos propres fichiers du jeu ne sont pas modifiés.",
    "Also delete saved games, settings and mods": "Supprimer aussi les sauvegardes, les paramètres et les mods",
    "Could not remove the game: %@": "Impossible de supprimer le jeu : %@",
    "Could not check for updates.": "Impossible de rechercher des mises à jour.", "HPEngine Launcher %@ is up to date.": "HPEngine Launcher %@ est à jour.",
    "HPEngine runs the Harry Potter PC games (2001-2004) from your own copies. No game files are included.": "HPEngine fait tourner les jeux PC Harry Potter (2001–2004) à partir de vos propres copies. Aucun fichier de jeu n'est inclus.",
    "Could not change game language: %@": "Impossible de changer la langue du jeu : %@", " and ": " et ",
    // the game languages' names (GameLanguage.cs Names) in the UI's language
    "English": "Anglais", "Finnish": "Finnois", "Danish": "Danois", "Swedish": "Suédois", "Norwegian": "Norvégien", "French": "Français",
    "German": "Allemand", "Italian": "Italien", "Spanish": "Espagnol", "Russian": "Russe", "Polish": "Polonais", "Hungarian": "Hongrois",
    "Portuguese": "Portugais", "Portuguese (Brazil)": "Portugais (Brésil)", "Dutch": "Néerlandais", "Czech": "Tchèque",
    "Japanese": "Japonais", "Korean": "Coréen", "Thai": "Thaï", "Chinese (Simplified)": "Chinois (simplifié)", "Chinese (Traditional)": "Chinois (traditionnel)",
    "Installed Harry Potter and the Chamber of Secrets": "Jeu installé « Harry Potter et la Chambre des Secrets »",
    "Installed Harry Potter and the Prisoner of Azkaban": "Jeu installé « Harry Potter et le Prisonnier d'Azkaban »",
    "Harry Potter 2 is not in this build.": "Harry Potter 2 n'est pas inclus dans cette version.",
    // errors the launcher itself writes
    "The game stopped with an error (code %@).": "Le jeu s'est arrêté sur une erreur (code %@).",
    "The mod %@ is on, but its folder is gone. Turn off %@ or put its folder back into Mods.": "Le mod %@ est activé, mais son dossier a disparu. Désactivez %@ ou remettez son dossier dans Mods.",
    "The mods %@ are on, but their folders are gone. Turn off %@ or put their folders back into Mods.": "Les mods %@ sont activés, mais leurs dossiers ont disparu. Désactivez %@ ou remettez leurs dossiers dans Mods.",
    // the data folder and portable mode (issue #28)
    "Data Folder": "Dossier des données",
    "Data folder": "Dossier des données",
    "Default": "Par défaut",
    "Custom": "Personnalisé",
    "Portable": "Portable",
    "Location": "Emplacement",
    "Portable mode": "Mode portable",
    "Games, saves and settings are kept in your user folder:": "Les jeux, les sauvegardes et les paramètres sont conservés dans votre dossier utilisateur :",
    "Games, saves and settings are kept in the folder you chose:": "Les jeux, les sauvegardes et les paramètres sont conservés dans le dossier que vous avez choisi :",
    "Games, saves and settings are kept next to the launcher:": "Les jeux, les sauvegardes et les paramètres sont conservés à côté du lanceur :",
    "Open Data Folder": "Ouvrir le dossier des données",
    "Change Folder…": "Changer de dossier…",
    "Use the Default Folder…": "Utiliser le dossier par défaut…",
    "Keeps games, saves and settings in a folder next to the launcher, so HPEngine runs from a USB stick or an external drive.": "Conserve les jeux, les sauvegardes et les paramètres dans un dossier à côté du lanceur : HPEngine fonctionne ainsi depuis une clé USB ou un disque externe.",
    "Turn On Portable Mode…": "Activer le mode portable…",
    "Turn Off Portable Mode…": "Désactiver le mode portable…",
    "Where to keep games, saves and settings": "Où conserver les jeux, les sauvegardes et les paramètres",
    "Move your data?": "Déplacer vos données ?",
    "From: %@\nTo: %@\nSize: %@\n\nMove copies everything, checks the copy, and only then removes the old files. Start Empty leaves your data where it is and starts fresh in the new folder. The launcher restarts afterwards.": "De : %@\nVers : %@\nTaille : %@\n\nDéplacer copie tout, vérifie la copie, puis seulement supprime les anciens fichiers. Démarrer à vide laisse vos données où elles sont et repart de zéro dans le nouveau dossier. Le lanceur redémarre ensuite.",
    "Move": "Déplacer",
    "Start Empty": "Démarrer à vide",
    "Use the data in this folder?": "Utiliser les données de ce dossier ?",
    "%@ already holds HPEngine data. HPEngine will use it as it is. Your current data stays in %@. The launcher restarts afterwards.": "%@ contient déjà des données HPEngine. HPEngine les utilisera telles quelles. Vos données actuelles restent dans %@. Le lanceur redémarre ensuite.",
    "Use this folder?": "Utiliser ce dossier ?",
    "HPEngine will keep games, saves and settings in %@. The launcher restarts afterwards.": "HPEngine conservera les jeux, les sauvegardes et les paramètres dans %@. Le lanceur redémarre ensuite.",
    "Use This Folder": "Utiliser ce dossier",
    "Moving data": "Déplacement des données",
    "Copying… %@ of %@": "Copie… %@ sur %@",
    "Checking the copy… %@ of %@": "Vérification de la copie… %@ sur %@",
    "Removing the old copy…": "Suppression de l'ancienne copie…",
    "Not enough free space for %@: %@ needed, %@ free.": "Espace libre insuffisant pour %@ : %@ nécessaires, %@ libres.",
    "HPEngine can't write to %@. Choose a folder you can change.": "HPEngine ne peut pas écrire dans %@. Choisissez un dossier que vous pouvez modifier.",
    "%@ is inside a game folder. HPEngine keeps its data out of game folders. Choose another folder.": "%@ se trouve dans un dossier de jeu. HPEngine ne conserve pas ses données dans les dossiers de jeu. Choisissez un autre dossier.",
    "%@ is inside HPEngine's own program files, which an update replaces. Choose another folder.": "%@ se trouve dans les fichiers du programme HPEngine, qu'une mise à jour remplace. Choisissez un autre dossier.",
    "%@ already has other files in it. Choose an empty folder.": "%@ contient déjà d'autres fichiers. Choisissez un dossier vide.",
    "The new folder can't be inside the current data folder or contain it. Choose another folder.": "Le nouveau dossier ne peut pas se trouver dans le dossier des données actuel ni le contenir. Choisissez un autre dossier.",
    "macOS is running HPEngine from a temporary place because it was opened straight from the download. In Finder, move HPEngine to another folder, open it from there, then turn on portable mode.": "macOS exécute HPEngine depuis un emplacement temporaire, car il a été ouvert directement depuis le téléchargement. Dans le Finder, déplacez HPEngine dans un autre dossier, ouvrez-le de là, puis activez le mode portable.",
    "%@ can't hold the links your Mods folder uses. Your data was not moved.": "%@ ne peut pas contenir les liens utilisés par votre dossier Mods. Vos données n'ont pas été déplacées.",
    "The move stopped: %@. Nothing was lost: your data is still in %@.": "Le déplacement s'est arrêté : %@. Rien n'a été perdu : vos données sont toujours dans %@.",
    "a copied file did not match its original": "un fichier copié ne correspond pas à l'original",
    "Data moved": "Données déplacées",
    "A data move did not finish": "Un déplacement des données ne s'est pas terminé",
    "The move of your data to %@ was interrupted, and an unfinished copy (%@) was left there. Nothing was lost: HPEngine still uses %@.\n\nMove Again removes the unfinished copy and moves your data from the start. Remove Copy only removes the unfinished copy.": "Le déplacement de vos données vers %@ a été interrompu, et une copie inachevée (%@) y est restée. Rien n'a été perdu : HPEngine utilise toujours %@.\n\nDéplacer à nouveau supprime la copie inachevée et déplace vos données depuis le début. Supprimer la copie supprime seulement la copie inachevée.",
    "Move Again": "Déplacer à nouveau",
    "Remove Copy": "Supprimer la copie",
    "%@ already holds HPEngine data, last changed %@. Your current data in %@ is newer (last changed %@). If you use this folder, you will see the older saves and settings; your current data stays where it is. The launcher restarts afterwards.": "%@ contient déjà des données HPEngine, modifiées pour la dernière fois le %@. Vos données actuelles dans %@ sont plus récentes (dernière modification : %@). Si vous utilisez ce dossier, vous verrez les sauvegardes et réglages plus anciens ; vos données actuelles restent où elles sont. Le lanceur redémarre ensuite.",
    "Your data is now in %@. Some old files could not be removed from %@; you can delete them yourself.": "Vos données sont maintenant dans %@. Certains anciens fichiers n'ont pas pu être supprimés de %@ ; vous pouvez les supprimer vous-même.",
    "Data folder not found": "Dossier des données introuvable",
    "HPEngine keeps your games, saves and settings in %@, and that folder is not available. If it is on an external drive, connect the drive and choose Try Again.": "HPEngine conserve vos jeux, vos sauvegardes et vos paramètres dans %@, et ce dossier n'est pas disponible. S'il se trouve sur un disque externe, connectez le disque et choisissez Réessayer.",
    "Try Again": "Réessayer",
    "Locate Folder…": "Localiser le dossier…",
    "HPEngine can't read %@, the file that names your data folder. Your data has not been touched. Choose Locate Folder… and pick the folder that has the file .hpengine-data in it.": "HPEngine ne peut pas lire %@, le fichier qui indique votre dossier de données. Vos données n'ont pas été modifiées. Choisissez Localiser le dossier… et sélectionnez le dossier qui contient le fichier .hpengine-data.",
    "A game is running from %@. Quit the game, then try again.": "Un jeu est en cours d'exécution depuis %@. Quittez le jeu, puis réessayez.",
    "Use the default folder?": "Utiliser le dossier par défaut ?",
    "HPEngine will use %@. Nothing in the other folder is deleted; choose it again in Settings to go back to it.": "HPEngine utilisera %@. Rien n'est supprimé dans l'autre dossier ; choisissez-le à nouveau dans les Réglages pour y revenir.",
    "Use Default Folder": "Utiliser le dossier par défaut",
    "%@ is not an HPEngine data folder. Choose the folder that has the file .hpengine-data in it.": "%@ n'est pas un dossier de données HPEngine. Choisissez le dossier qui contient le fichier .hpengine-data.",
    "Portable data can't be written": "Impossible d'écrire les données portables",
    "HPEngine is in portable mode but can't write to %@. Check that the drive is not write-protected, then choose Try Again.": "HPEngine est en mode portable mais ne peut pas écrire dans %@. Vérifiez que le disque n'est pas protégé en écriture, puis choisissez Réessayer.",
    "Quit": "Quitter",
  ]
  static let de: [String: String] = [   // German
    // tabs, footer, banners
    "Harry Potter 1": "Harry Potter 1", "Harry Potter 2": "Harry Potter 2", "Harry Potter 3": "Harry Potter 3",
    "Settings": "Einstellungen", "Back": "Zurück", "Select": "Auswählen", "Game": "Spiel",
    // the phone start screen's touch-controls editor (hpengine/TouchEditor.cs)
    "Touch controls": "Touch-Steuerung", "On foot": "Zu Fuß", "On the broom": "Auf dem Besen", "In flight": "Im Flug", "Flap": "Flügelschlag", "Duel": "Duell", "Lesson": "Lektion", "Done": "Fertig", "Movement": "Bewegen",
    "Jump": "Springen", "Cast": "Zaubern", "Menu": "Menü", "Skip": "Überspringen", "Boost": "Schub", "Brake": "Bremsen",
    "Size": "Größe", "Opacity": "Deckkraft", "Position": "Position", "On foot: %@": "Zu Fuß: %@", "In place": "An Ort und Stelle", "Under the finger": "Unter dem Finger",
    "Camera speed": "Kameratempo", "Hand": "Hand", "Stick": "Stick", "Right-handed": "Rechtshänder", "Left-handed": "Linkshänder",
    "Pointer": "Zeiger", "Trackpad": "Trackpad",
    // the phone start screen's other entries and pages (hpengine/MobileShell*.cs)
    "Options": "Optionen", "This game": "Dieses Spiel", "last run": "letzter Start", "Unpack it first, then add the folder or a .zip": "Erst entpacken, dann den Ordner oder eine .zip hinzufügen",
    "Share log": "Protokoll teilen", "Play once first": "Erst einmal spielen", "About": "Über",
    "Version %@": "Version %@", "Version %@ is out": "Version %@ ist da", "Release page": "Versionsseite",
    "Version %@ is up to date": "Version %@ ist aktuell", "Checking…": "Wird geprüft…", "Source code": "Quellcode",
    "All licences": "Alle Lizenzen", "Check for new versions automatically": "Automatisch nach neuen Versionen suchen", "HPEngine runs the Harry Potter PC games from your own copies. No game files are included.": "HPEngine spielt die Harry-Potter-PC-Spiele von deinen eigenen Kopien ab. Spieldateien sind nicht enthalten.",
    "Free software under the GNU GPL v3. It comes with no warranty.": "Freie Software unter der GNU GPL v3. Ohne jede Gewährleistung.", "swipe, stick or arrows to scroll": "Wischen, Stick oder Pfeile zum Blättern", "Add .zip…": "ZIP hinzufügen…",
    "No mods yet.": "Noch keine Mods.", "Add a mod's .zip or folder, or copy the mod's folder into": "Füge die ZIP-Datei oder den Ordner eines Mods hinzu oder kopiere den Mod-Ordner nach", "Add a mod's .zip or folder.": "Füge die ZIP-Datei oder den Ordner eines Mods hinzu.",
    "Unpack .7z and .rar first. A mod's installer (.exe) is never run.": "Entpacke .7z und .rar vorher. Das Installationsprogramm eines Mods (.exe) wird nie ausgeführt.", "Mods are experimental: a mod may not work.": "Mods sind experimentell: Ein Mod funktioniert vielleicht nicht.", "Adding %@": "%@ wird hinzugefügt",
    "1 file of %@ is not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "1 Datei von %@ liegt in keinem Spielordner (System, Maps, ...): Entpacke den Mod so, dass diese Ordner direkt in Mods/%@ liegen",
    "%@ files of %@ are not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "%@ Dateien von %@ liegen in keinem Spielordner (System, Maps, ...): Entpacke den Mod so, dass diese Ordner direkt in Mods/%@ liegen",
    "%@ and %@ both have %@: the game uses %@'s (later in the order)": "%@ und %@ enthalten beide %@: Das Spiel verwendet die von %@ (später in der Reihenfolge)",
    "%@ and 1 more file": "%@ und 1 weitere Datei",
    "%@ and %@ more files": "%@ und %@ weitere Dateien",
    "Slot %@ was saved with other mods: loading it may restart its level with the progress you had when you entered it.": "Spielstand %@ wurde mit anderen Mods gespeichert: Beim Laden beginnt sein Level eventuell neu, mit dem Fortschritt, den du beim Betreten hattest.",
    "Slots %@ were saved with other mods: loading them may restart their level with the progress you had when you entered it.": "Die Spielstände %@ wurden mit anderen Mods gespeichert: Beim Laden beginnt ihr Level eventuell neu, mit dem Fortschritt, den du beim Betreten hattest.",
    "Slot %@ was saved by an older version: it does not load while mods are on.": "Spielstand %@ wurde von einer älteren Version gespeichert: Er lädt nicht, solange Mods aktiv sind.",
    "Slots %@ were saved by an older version: they do not load while mods are on.": "Die Spielstände %@ wurden von einer älteren Version gespeichert: Sie laden nicht, solange Mods aktiv sind.",
    "%@ was made for a newer HP2 engine and does not run in HPEngine": "%@ wurde für eine neuere HP2-Engine gemacht und läuft nicht in HPEngine",
    "%@ was made for a newer HP2 engine and does not run in HPEngine. Turn it off in Mods.": "%@ wurde für eine neuere HP2-Engine gemacht und läuft nicht in HPEngine. Schalte ihn unter Mods aus.",
    "Could not change the mods: %@": "Die Mods konnten nicht geändert werden: %@",
    "Could not read %@: %@": "%@ konnte nicht gelesen werden: %@",
    "There is no file or folder %@.": "Es gibt weder eine Datei noch einen Ordner %@.",
    "%@ is not a mod folder, a game package or a .zip, .7z or .rar archive. HPEngine never runs a mod's installer: unpack the mod first, then add its folder.": "%@ ist weder ein Mod-Ordner noch ein Spielpaket noch ein .zip-, .7z- oder .rar-Archiv. HPEngine führt nie das Installationsprogramm eines Mods aus: Entpacke den Mod zuerst und füge dann seinen Ordner hinzu.",
    "%@ contains the game install, so it can't be added as a mod. Add the mod's own folder instead.": "%@ enthält die Spielinstallation und kann deshalb nicht als Mod hinzugefügt werden. Füge stattdessen den Ordner des Mods hinzu.",
    "There is already a mod named %@. Remove it first to add this one.": "Es gibt bereits einen Mod namens %@. Entferne ihn zuerst, um diesen hinzuzufügen.",
    "Not enough free space: %@ MB needed, %@ MB free.": "Nicht genug freier Speicher: %@ MB benötigt, %@ MB frei.",
    "Not enough free space: %@ needed, %@ free.": "Nicht genug freier Speicher: %@ benötigt, %@ frei.",
    "%@ holds no files.": "%@ enthält keine Dateien.",
    "it has an entry that would be written outside the mod folder (%@)": "es enthält einen Eintrag, der außerhalb des Mod-Ordners geschrieben würde (%@)",
    "This archive can't be opened here: %@. Unpack it first, then add the unpacked folder.": "Dieses Archiv kann hier nicht geöffnet werden: %@. Entpacke es zuerst und füge dann den entpackten Ordner hinzu.",
    "The folder has a file with a name that cannot be copied: %@": "Der Ordner enthält eine Datei, deren Name nicht kopiert werden kann: %@",
    "The folder %@ is already there.": "Der Ordner %@ ist bereits vorhanden.",
    "The chosen folder is not this game (%@).": "Der gewählte Ordner ist nicht dieses Spiel (%@).",
    "The copy failed (%@: %@).": "Das Kopieren ist fehlgeschlagen (%@: %@).",
    "This device has no folder picker.": "Dieses Gerät hat keine Ordnerauswahl.",
    "The folder could not be read (its provider gave no listing).": "Der Ordner konnte nicht gelesen werden (sein Anbieter lieferte keine Dateiliste).",
    "The file %@ could not be opened.": "Die Datei %@ konnte nicht geöffnet werden.",
    "it is empty": "er ist leer",
    "no System/%@": "System/%@ fehlt",
    "no System/%@; %@": "System/%@ fehlt; %@",
    "it has System/%@: it is the third game": "er enthält System/%@: Das ist das dritte Spiel",
    "the directory does not exist": "der Ordner existiert nicht",
    "no directory %@/": "der Ordner %@/ fehlt",
    "the app is not allowed to read it": "die App darf ihn nicht lesen",
    "The folder %@ in %@ is not this game (%@).": "Der Ordner %@ in %@ ist nicht dieses Spiel (%@).",
    "Choose the folder of your installed PC game (the one with System and Maps inside). It is copied into the app.": "Wähle den Ordner deines installierten PC-Spiels (mit System und Maps darin). Er wird in die App kopiert.",
    "Copy your installed PC game folder into %@ and name it %@.": "Kopiere den Ordner deines installierten PC-Spiels nach %@ und nenne ihn %@.",
    "HPEngineData/Default.ini is not writable": "HPEngineData/Default.ini ist nicht beschreibbar",
    "Fonts: %@": "Schriften: %@",
    "HPEngine %@ is available": "HPEngine %@ ist verfügbar", "Downloading Launcher %@…": "Launcher %@ wird heruntergeladen…", "What's new": "Neuigkeiten",
    "Update": "Aktualisieren", "Quit the game first": "Beende zuerst das Spiel", "Open log": "Protokoll öffnen", "Dismiss": "Schließen", "Selected": "Ausgewählt",
    // game pages
    "Harry Potter": "Harry Potter", "Harry Potter and the Sorcerer's Stone": "Harry Potter und der Stein der Weisen",
    "Harry Potter and the Philosopher's Stone": "Harry Potter und der Stein der Weisen",
    "Harry Potter and the Chamber of Secrets": "Harry Potter und die Kammer des Schreckens",
    "Harry Potter and the Prisoner of Azkaban": "Harry Potter und der Gefangene von Askaban",
    "Ready to play": "Spielbereit", "Playing": "Spiel läuft", "Playing…": "Spiel läuft…", "Play": "Spielen", "New Game": "Neues Spiel", "Load Game": "Spiel laden",
    "Loading Game": "Spiel laden", "Start a NEW game by clicking on the slot you wish to use.": "Klicke auf einen Speicherplatz, um ein NEUES Spiel zu beginnen.", "Load a game by clicking on a previously used slot.": "Klicke auf einen belegten Speicherplatz, um ein Spiel zu laden.", "Empty": "Leer", "Used": "Belegt", "Are you sure you want to replace this game?": "Möchtest du dieses Spiel wirklich ersetzen?", "Replace Game": "Spiel ersetzen", "Yes": "Ja", "No": "Nein", "Not installed": "Nicht installiert",
    "One language in this edition": "Nur eine Sprache in dieser Ausgabe", "Not for this game": "Nicht für dieses Spiel",
    "Not in this build": "Nicht in dieser Version",
    "Language": "Spielsprache", "Game default": "Standard des Spiels", "Mods": "Mods", "None": "Keine", "%@ of %@ on": "%@ von %@ aktiv", "Notes": "Hinweise",
    "Start map": "Startkarte", "Game (normal start)": "Spiel (normaler Start)", "Unavailable (%@)": "Nicht verfügbar (%@)",
    // Windows/Linux-only buttons (one table for both launchers)
    "Choose folder…": "Ordner wählen…", "Add Folder…": "Ordner hinzufügen…", "Add to Steam…": "Zu Steam hinzufügen…",
    // setup
    "Set up once from your own copy of the game. Nothing of the game is included.": "Einmalig von deiner eigenen Kopie des Spiels einrichten. Es sind keine Spieldateien enthalten.",
    "Installing…": "Installation läuft…", "Install Again": "Erneut installieren", "Install": "Installieren", "Add more…": "Weitere hinzufügen…", "Clear": "Leeren",
    "Choose…": "Wählen…", "You can close the window: the copy resumes next time.": "Du kannst das Fenster schließen: Das Kopieren wird beim nächsten Mal fortgesetzt.",
    "Install to": "Installieren nach", "Install location…": "Ordner wählen…", "Drop your copy of the game here": "Ziehe deine Kopie des Spiels hierher",
    "Installed game folder, game CD, disc image (.iso, .bin/.cue, .mdf), installer (Setup.exe) or .zip": "Ordner des installierten Spiels, Spiel-CD, Disk-Image (.iso, .bin/.cue, .mdf), Installationsprogramm (Setup.exe) oder .zip",
    "Looking for the game": "Spiel wird gesucht", "Unpacking": "Entpacken", "Checking the game files": "Spieldateien werden geprüft", "Copying game data": "Spieldaten werden kopiert",
    "Game language": "Spielsprache", "This disc has the game in several languages. Which one should be installed?": "Diese Disc enthält das Spiel in mehreren Sprachen. Welche soll installiert werden?",
    "Cancel": "Abbrechen", "The setup stopped unexpectedly (code %@).": "Die Installation wurde unerwartet beendet (Code %@).",
    "The installed game folder, the game CD or its image (.iso, .bin/.cue, .mdf), its installer, or a .zip of the game": "Der Ordner des installierten Spiels, die Spiel-CD oder ihr Image (.iso, .bin/.cue, .mdf), ihr Installationsprogramm oder ein .zip des Spiels",
    "Where to install the game (an empty folder)": "Wohin das Spiel installiert werden soll (ein leerer Ordner)",
    "Could not save the install location: %@": "Der Installationsort konnte nicht gespeichert werden: %@",
    "Move HPEngine Launcher to the Applications folder, open it from there and try again.": "Bewege HPEngine Launcher in den Ordner „Programme“, öffne ihn von dort und versuche es erneut.",
    // mods
    "Add Mod…": "Mod hinzufügen…", "Open Mods Folder": "Mod-Ordner öffnen", "Refresh": "Aktualisieren", "folder missing": "Ordner fehlt",
    "runs scripts": "führt Skripte aus", "Its Lua scripts do not run on phones": "Seine Lua-Skripte laufen nicht auf Telefonen", "%@ is made for %@, not for this game": "%@ ist für %@ gemacht, nicht für dieses Spiel",
    "Move %@ up": "%@ nach oben", "Move %@ down": "%@ nach unten", "Remove %@": "%@ entfernen",
    "Enabled mods apply in number order: a higher number wins": "Aktive Mods gelten in der Reihenfolge ihrer Nummern: Die höhere Nummer gewinnt",
    "No mods yet. Drop a mod's folder or archive (.zip, .7z, .rar) here, or use Add Mod; it shows up here to switch on and off.": "Noch keine Mods. Ziehe den Ordner oder das Archiv (.zip, .7z, .rar) eines Mods hierher oder nutze „Mod hinzufügen“; er erscheint dann hier zum Ein- und Ausschalten.",
    "Remove mod?": "Mod entfernen?", "Remove the mod %@? Its folder is moved to the Trash.": "Den Mod %@ entfernen? Sein Ordner wird in den Papierkorb verschoben.",
    "Remove the mod %@? Its folder is moved to the Recycle Bin.": "Den Mod %@ entfernen? Sein Ordner wird in den Papierkorb verschoben.", "Remove the mod %@? Its folder is deleted permanently.": "Den Mod %@ entfernen? Sein Ordner wird endgültig gelöscht.",
    "A mod's folder, or its archive (.zip, .7z, .rar)": "Der Ordner eines Mods oder sein Archiv (.zip, .7z, .rar)",
    "Could not add the mod: %@": "Der Mod konnte nicht hinzugefügt werden: %@", "Could not add the mod: the setup stopped unexpectedly.": "Der Mod konnte nicht hinzugefügt werden: Die Installation wurde unerwartet beendet.",
    "Could not remove the mod: %@": "Der Mod konnte nicht entfernt werden: %@", "Could not save the mod list: %@": "Die Mod-Liste konnte nicht gespeichert werden: %@",
    // settings
    "Files": "Dateien", "Launcher": "Launcher", "Reset and remove": "Zurücksetzen und entfernen", "Launcher language": "Launcher-Sprache", "System": "Systemsprache",
    "Open Saved Games Folder": "Spielstand-Ordner öffnen", "Open Logs Folder": "Protokollordner öffnen",
    "Install Again from Other Files…": "Aus anderen Dateien neu installieren…", "Change Game Folder…": "Spielordner ändern…",
    "Reset Settings…": "Einstellungen zurücksetzen…", "Reset Gamepad Bindings…": "Gamepad-Belegung zurücksetzen…", "Remove Game…": "Spiel entfernen…",
    "Saved games": "Spielstände", "Export saves…": "Spielstände exportieren…", "Import saves…": "Spielstände importieren…", "No saved games yet": "Noch keine Spielstände", "Export puts this game's saved games into one .zip file. Import brings them back, or brings saves from HPEngine on a computer.": "Der Export legt die Spielstände dieses Spiels in eine .zip-Datei. Der Import holt sie zurück oder übernimmt Spielstände von HPEngine auf einem Computer.", "Saved games exported.": "Spielstände exportiert.", "Saved games imported.": "Spielstände importiert.", "This file has no saved games of this game.": "Diese Datei enthält keine Spielstände dieses Spiels.", "This file was refused. Nothing was changed.": "Diese Datei wurde abgelehnt. Nichts wurde geändert.", "The saved games could not be exported: %@": "Die Spielstände konnten nicht exportiert werden: %@", "The saved games could not be imported: %@": "Die Spielstände konnten nicht importiert werden: %@", "Replace saved games?": "Spielstände ersetzen?", "Saved games on this device in the same places will be replaced.": "Die Spielstände auf diesem Gerät an denselben Plätzen werden ersetzt.", "Replace": "Ersetzen",
    "Check for Updates": "Nach Updates suchen", "About HPEngine Launcher": "Über HPEngine Launcher",
    "Reset settings?": "Einstellungen zurücksetzen?", "Reset": "Zurücksetzen", "Remove": "Entfernen",
    "Video, sound and control settings go back to the game's defaults. Saved games are kept. The old files are moved to HPEngineData/settings-backup.": "Video-, Ton- und Steuerungseinstellungen werden auf die Standardwerte des Spiels zurückgesetzt. Spielstände bleiben erhalten. Die alten Dateien werden nach HPEngineData/settings-backup verschoben.",
    "Reset gamepad bindings?": "Gamepad-Belegung zurücksetzen?",
    "The gamepad buttons and the left stick go back to their default actions. Keyboard and mouse bindings and all other settings are kept.": "Die Gamepad-Tasten und der linke Stick erhalten wieder ihre Standardaktionen. Tastatur- und Mausbelegung und alle anderen Einstellungen bleiben erhalten.",
    "Remove game?": "Spiel entfernen?",
    "HPEngine forgets the game folder %@. Its files are not touched; saved games and settings are kept.": "HPEngine vergisst den Spielordner %@. Seine Dateien bleiben unangetastet; Spielstände und Einstellungen bleiben erhalten.",
    "The installed game copy in %@ is moved to the Trash. Saved games, settings and mods are kept. Your own game files are not touched.": "Die installierte Kopie des Spiels in %@ wird in den Papierkorb verschoben. Spielstände, Einstellungen und Mods bleiben erhalten. Deine eigenen Spieldateien bleiben unangetastet.",
    "Also delete saved games, settings and mods": "Auch Spielstände, Einstellungen und Mods löschen",
    "Could not remove the game: %@": "Das Spiel konnte nicht entfernt werden: %@",
    "Could not check for updates.": "Es konnte nicht nach Updates gesucht werden.", "HPEngine Launcher %@ is up to date.": "HPEngine Launcher %@ ist aktuell.",
    "HPEngine runs the Harry Potter PC games (2001-2004) from your own copies. No game files are included.": "HPEngine startet die Harry-Potter-PC-Spiele (2001–2004) von deinen eigenen Kopien. Es sind keine Spieldateien enthalten.",
    "Could not change game language: %@": "Die Spielsprache konnte nicht geändert werden: %@", " and ": " und ",
    // the game languages' names (GameLanguage.cs Names) in the UI's language
    "English": "Englisch", "Finnish": "Finnisch", "Danish": "Dänisch", "Swedish": "Schwedisch", "Norwegian": "Norwegisch", "French": "Französisch",
    "German": "Deutsch", "Italian": "Italienisch", "Spanish": "Spanisch", "Russian": "Russisch", "Polish": "Polnisch", "Hungarian": "Ungarisch",
    "Portuguese": "Portugiesisch", "Portuguese (Brazil)": "Portugiesisch (Brasilien)", "Dutch": "Niederländisch", "Czech": "Tschechisch",
    "Japanese": "Japanisch", "Korean": "Koreanisch", "Thai": "Thailändisch", "Chinese (Simplified)": "Chinesisch (vereinfacht)", "Chinese (Traditional)": "Chinesisch (traditionell)",
    "Installed Harry Potter and the Chamber of Secrets": "Installiertes Spiel „Harry Potter und die Kammer des Schreckens“",
    "Installed Harry Potter and the Prisoner of Azkaban": "Installiertes Spiel „Harry Potter und der Gefangene von Askaban“",
    "Harry Potter 2 is not in this build.": "Harry Potter 2 ist in dieser Version nicht enthalten.",
    // errors the launcher itself writes
    "The game stopped with an error (code %@).": "Das Spiel wurde mit einem Fehler beendet (Code %@).",
    "The mod %@ is on, but its folder is gone. Turn off %@ or put its folder back into Mods.": "Der Mod %@ ist aktiv, aber sein Ordner fehlt. Schalte %@ aus oder lege seinen Ordner wieder in Mods ab.",
    "The mods %@ are on, but their folders are gone. Turn off %@ or put their folders back into Mods.": "Die Mods %@ sind aktiv, aber ihre Ordner fehlen. Schalte %@ aus oder lege ihre Ordner wieder in Mods ab.",
    // the data folder and portable mode (issue #28)
    "Data Folder": "Datenordner",
    "Data folder": "Datenordner",
    "Default": "Standard",
    "Custom": "Eigener",
    "Portable": "Portabel",
    "Location": "Speicherort",
    "Portable mode": "Portabler Modus",
    "Games, saves and settings are kept in your user folder:": "Spiele, Spielstände und Einstellungen liegen in Ihrem Benutzerordner:",
    "Games, saves and settings are kept in the folder you chose:": "Spiele, Spielstände und Einstellungen liegen in dem von Ihnen gewählten Ordner:",
    "Games, saves and settings are kept next to the launcher:": "Spiele, Spielstände und Einstellungen liegen neben dem Launcher:",
    "Open Data Folder": "Datenordner öffnen",
    "Change Folder…": "Ordner ändern…",
    "Use the Default Folder…": "Standardordner verwenden…",
    "Keeps games, saves and settings in a folder next to the launcher, so HPEngine runs from a USB stick or an external drive.": "Legt Spiele, Spielstände und Einstellungen in einem Ordner neben dem Launcher ab, sodass HPEngine von einem USB-Stick oder einer externen Festplatte läuft.",
    "Turn On Portable Mode…": "Portablen Modus einschalten…",
    "Turn Off Portable Mode…": "Portablen Modus ausschalten…",
    "Where to keep games, saves and settings": "Wo Spiele, Spielstände und Einstellungen liegen sollen",
    "Move your data?": "Daten verschieben?",
    "From: %@\nTo: %@\nSize: %@\n\nMove copies everything, checks the copy, and only then removes the old files. Start Empty leaves your data where it is and starts fresh in the new folder. The launcher restarts afterwards.": "Von: %@\nNach: %@\nGröße: %@\n\n„Verschieben“ kopiert alles, prüft die Kopie und löscht erst dann die alten Dateien. „Leer beginnen“ lässt Ihre Daten, wo sie sind, und beginnt im neuen Ordner von vorn. Danach startet der Launcher neu.",
    "Move": "Verschieben",
    "Start Empty": "Leer beginnen",
    "Use the data in this folder?": "Daten in diesem Ordner verwenden?",
    "%@ already holds HPEngine data. HPEngine will use it as it is. Your current data stays in %@. The launcher restarts afterwards.": "%@ enthält bereits HPEngine-Daten. HPEngine verwendet sie unverändert. Ihre aktuellen Daten bleiben in %@. Danach startet der Launcher neu.",
    "Use this folder?": "Diesen Ordner verwenden?",
    "HPEngine will keep games, saves and settings in %@. The launcher restarts afterwards.": "HPEngine legt Spiele, Spielstände und Einstellungen in %@ ab. Danach startet der Launcher neu.",
    "Use This Folder": "Diesen Ordner verwenden",
    "Moving data": "Daten werden verschoben",
    "Copying… %@ of %@": "Kopieren… %@ von %@",
    "Checking the copy… %@ of %@": "Kopie wird geprüft… %@ von %@",
    "Removing the old copy…": "Alte Kopie wird entfernt…",
    "Not enough free space for %@: %@ needed, %@ free.": "Nicht genug freier Speicher für %@: %@ benötigt, %@ frei.",
    "HPEngine can't write to %@. Choose a folder you can change.": "HPEngine kann nicht in %@ schreiben. Wählen Sie einen Ordner, den Sie ändern dürfen.",
    "%@ is inside a game folder. HPEngine keeps its data out of game folders. Choose another folder.": "%@ liegt in einem Spielordner. HPEngine legt seine Daten nicht in Spielordnern ab. Wählen Sie einen anderen Ordner.",
    "%@ is inside HPEngine's own program files, which an update replaces. Choose another folder.": "%@ liegt in den Programmdateien von HPEngine, die ein Update ersetzt. Wählen Sie einen anderen Ordner.",
    "%@ already has other files in it. Choose an empty folder.": "%@ enthält bereits andere Dateien. Wählen Sie einen leeren Ordner.",
    "The new folder can't be inside the current data folder or contain it. Choose another folder.": "Der neue Ordner darf nicht im aktuellen Datenordner liegen oder ihn enthalten. Wählen Sie einen anderen Ordner.",
    "macOS is running HPEngine from a temporary place because it was opened straight from the download. In Finder, move HPEngine to another folder, open it from there, then turn on portable mode.": "macOS führt HPEngine von einem temporären Ort aus, weil es direkt aus dem Download geöffnet wurde. Bewegen Sie HPEngine im Finder in einen anderen Ordner, öffnen Sie es von dort und schalten Sie dann den portablen Modus ein.",
    "%@ can't hold the links your Mods folder uses. Your data was not moved.": "%@ unterstützt die Verknüpfungen nicht, die Ihr Mods-Ordner verwendet. Ihre Daten wurden nicht verschoben.",
    "The move stopped: %@. Nothing was lost: your data is still in %@.": "Das Verschieben wurde abgebrochen: %@. Nichts ging verloren: Ihre Daten liegen weiterhin in %@.",
    "a copied file did not match its original": "eine kopierte Datei stimmt nicht mit dem Original überein",
    "Data moved": "Daten verschoben",
    "A data move did not finish": "Ein Verschieben der Daten wurde nicht abgeschlossen",
    "The move of your data to %@ was interrupted, and an unfinished copy (%@) was left there. Nothing was lost: HPEngine still uses %@.\n\nMove Again removes the unfinished copy and moves your data from the start. Remove Copy only removes the unfinished copy.": "Das Verschieben Ihrer Daten nach %@ wurde unterbrochen, und dort blieb eine unvollständige Kopie (%@) zurück. Nichts ging verloren: HPEngine verwendet weiterhin %@.\n\n„Erneut verschieben“ entfernt die unvollständige Kopie und verschiebt Ihre Daten von vorn. „Kopie entfernen“ entfernt nur die unvollständige Kopie.",
    "Move Again": "Erneut verschieben",
    "Remove Copy": "Kopie entfernen",
    "%@ already holds HPEngine data, last changed %@. Your current data in %@ is newer (last changed %@). If you use this folder, you will see the older saves and settings; your current data stays where it is. The launcher restarts afterwards.": "%@ enthält bereits HPEngine-Daten, zuletzt geändert: %@. Ihre aktuellen Daten in %@ sind neuer (zuletzt geändert: %@). Wenn Sie diesen Ordner verwenden, sehen Sie die älteren Spielstände und Einstellungen; Ihre aktuellen Daten bleiben, wo sie sind. Danach startet der Launcher neu.",
    "Your data is now in %@. Some old files could not be removed from %@; you can delete them yourself.": "Ihre Daten liegen jetzt in %@. Einige alte Dateien konnten nicht aus %@ entfernt werden; Sie können sie selbst löschen.",
    "Data folder not found": "Datenordner nicht gefunden",
    "HPEngine keeps your games, saves and settings in %@, and that folder is not available. If it is on an external drive, connect the drive and choose Try Again.": "HPEngine legt Ihre Spiele, Spielstände und Einstellungen in %@ ab, und dieser Ordner ist nicht verfügbar. Liegt er auf einem externen Laufwerk, schließen Sie es an und wählen Sie „Erneut versuchen“.",
    "Try Again": "Erneut versuchen",
    "Locate Folder…": "Ordner suchen…",
    "HPEngine can't read %@, the file that names your data folder. Your data has not been touched. Choose Locate Folder… and pick the folder that has the file .hpengine-data in it.": "HPEngine kann %@ nicht lesen, die Datei, die Ihren Datenordner nennt. Ihre Daten wurden nicht verändert. Wählen Sie „Ordner suchen…“ und dann den Ordner, der die Datei .hpengine-data enthält.",
    "A game is running from %@. Quit the game, then try again.": "Aus %@ läuft gerade ein Spiel. Beenden Sie das Spiel und versuchen Sie es erneut.",
    "Use the default folder?": "Standardordner verwenden?",
    "HPEngine will use %@. Nothing in the other folder is deleted; choose it again in Settings to go back to it.": "HPEngine verwendet %@. Im anderen Ordner wird nichts gelöscht; wählen Sie ihn in den Einstellungen erneut, um zu ihm zurückzukehren.",
    "Use Default Folder": "Standardordner verwenden",
    "%@ is not an HPEngine data folder. Choose the folder that has the file .hpengine-data in it.": "%@ ist kein HPEngine-Datenordner. Wählen Sie den Ordner, der die Datei .hpengine-data enthält.",
    "Portable data can't be written": "Portable Daten können nicht geschrieben werden",
    "HPEngine is in portable mode but can't write to %@. Check that the drive is not write-protected, then choose Try Again.": "HPEngine ist im portablen Modus, kann aber nicht in %@ schreiben. Prüfen Sie, ob das Laufwerk schreibgeschützt ist, und wählen Sie dann „Erneut versuchen“.",
    "Quit": "Beenden",
  ]
  static let it: [String: String] = [   // Italian
    // tabs, footer, banners
    "Harry Potter 1": "Harry Potter 1", "Harry Potter 2": "Harry Potter 2", "Harry Potter 3": "Harry Potter 3",
    "Settings": "Impostazioni", "Back": "Indietro", "Select": "Seleziona", "Game": "Gioco",
    // the phone start screen's touch-controls editor (hpengine/TouchEditor.cs)
    "Touch controls": "Comandi touch", "On foot": "A piedi", "On the broom": "Sulla scopa", "In flight": "In volo", "Flap": "Battito d'ali", "Duel": "Duello", "Lesson": "Lezione", "Done": "Fine", "Movement": "Movimento",
    "Jump": "Salto", "Cast": "Incantesimo", "Menu": "Menu", "Skip": "Salta", "Boost": "Scatto", "Brake": "Freno",
    "Size": "Dimensione", "Opacity": "Opacità", "Position": "Posizione", "On foot: %@": "A piedi: %@", "In place": "Fissa", "Under the finger": "Sotto il dito",
    "Camera speed": "Velocità visuale", "Hand": "Mano", "Stick": "Levetta", "Right-handed": "Destrorso", "Left-handed": "Mancino",
    "Pointer": "Puntatore", "Trackpad": "Trackpad",
    // the phone start screen's other entries and pages (hpengine/MobileShell*.cs)
    "Options": "Opzioni", "This game": "Questo gioco", "last run": "ultimo avvio", "Unpack it first, then add the folder or a .zip": "Prima estrailo, poi aggiungi la cartella o un .zip",
    "Share log": "Condividi registro", "Play once first": "Prima gioca una volta", "About": "Informazioni",
    "Version %@": "Versione %@", "Version %@ is out": "È uscita la versione %@", "Release page": "Pagina della versione",
    "Version %@ is up to date": "La versione %@ è aggiornata", "Checking…": "Controllo…", "Source code": "Codice sorgente",
    "All licences": "Tutte le licenze", "Check for new versions automatically": "Controlla automaticamente le nuove versioni", "HPEngine runs the Harry Potter PC games from your own copies. No game files are included.": "HPEngine esegue i giochi di Harry Potter per PC dalle tue copie. Nessun file di gioco è incluso.",
    "Free software under the GNU GPL v3. It comes with no warranty.": "Software libero con licenza GNU GPL v3. Senza alcuna garanzia.", "swipe, stick or arrows to scroll": "scorri con il dito, lo stick o le frecce", "Add .zip…": "Aggiungi .zip…",
    "No mods yet.": "Ancora nessuna mod.", "Add a mod's .zip or folder, or copy the mod's folder into": "Aggiungi lo .zip o la cartella di una mod, oppure copia la cartella della mod in", "Add a mod's .zip or folder.": "Aggiungi lo .zip o la cartella di una mod.",
    "Unpack .7z and .rar first. A mod's installer (.exe) is never run.": "Estrai prima i file .7z e .rar. Il programma di installazione di una mod (.exe) non viene mai eseguito.", "Mods are experimental: a mod may not work.": "Le mod sono sperimentali: una mod potrebbe non funzionare.", "Adding %@": "Aggiunta di %@",
    "1 file of %@ is not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "1 file di %@ non è in una cartella del gioco (System, Maps, ...): estrai la mod in modo che queste cartelle siano direttamente in Mods/%@",
    "%@ files of %@ are not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "%@ file di %@ non sono in una cartella del gioco (System, Maps, ...): estrai la mod in modo che queste cartelle siano direttamente in Mods/%@",
    "%@ and %@ both have %@: the game uses %@'s (later in the order)": "%@ e %@ contengono entrambe %@: il gioco usa quello di %@ (più avanti nell'ordine)",
    "%@ and 1 more file": "%@ e un altro file",
    "%@ and %@ more files": "%@ e altri %@ file",
    "Slot %@ was saved with other mods: loading it may restart its level with the progress you had when you entered it.": "Lo slot %@ è stato salvato con altre mod: caricandolo il livello può ricominciare con i progressi che avevi quando ci sei entrato.",
    "Slots %@ were saved with other mods: loading them may restart their level with the progress you had when you entered it.": "Gli slot %@ sono stati salvati con altre mod: caricandoli il livello può ricominciare con i progressi che avevi quando ci sei entrato.",
    "Slot %@ was saved by an older version: it does not load while mods are on.": "Lo slot %@ è stato salvato da una versione precedente: non si carica con le mod attive.",
    "Slots %@ were saved by an older version: they do not load while mods are on.": "Gli slot %@ sono stati salvati da una versione precedente: non si caricano con le mod attive.",
    "%@ was made for a newer HP2 engine and does not run in HPEngine": "%@ è stata creata per un motore di HP2 più recente e non funziona in HPEngine",
    "%@ was made for a newer HP2 engine and does not run in HPEngine. Turn it off in Mods.": "%@ è stata creata per un motore di HP2 più recente e non funziona in HPEngine. Disattivala in Mod.",
    "Could not change the mods: %@": "Impossibile modificare le mod: %@",
    "Could not read %@: %@": "Impossibile leggere %@: %@",
    "There is no file or folder %@.": "Non esiste il file o la cartella %@.",
    "%@ is not a mod folder, a game package or a .zip, .7z or .rar archive. HPEngine never runs a mod's installer: unpack the mod first, then add its folder.": "%@ non è una cartella di mod, un pacchetto del gioco né un archivio .zip, .7z o .rar. HPEngine non esegue mai il programma di installazione di una mod: estrai prima la mod, poi aggiungi la sua cartella.",
    "%@ contains the game install, so it can't be added as a mod. Add the mod's own folder instead.": "%@ contiene l'installazione del gioco, quindi non si può aggiungere come mod. Aggiungi invece la cartella della mod.",
    "There is already a mod named %@. Remove it first to add this one.": "C'è già una mod chiamata %@. Rimuovila prima di aggiungere questa.",
    "Not enough free space: %@ MB needed, %@ MB free.": "Spazio libero insufficiente: servono %@ MB, liberi %@ MB.",
    "Not enough free space: %@ needed, %@ free.": "Spazio libero insufficiente: servono %@, liberi %@.",
    "%@ holds no files.": "%@ non contiene file.",
    "it has an entry that would be written outside the mod folder (%@)": "contiene una voce che verrebbe scritta fuori dalla cartella della mod (%@)",
    "This archive can't be opened here: %@. Unpack it first, then add the unpacked folder.": "Questo archivio non si può aprire qui: %@. Estrailo prima, poi aggiungi la cartella estratta.",
    "The folder has a file with a name that cannot be copied: %@": "La cartella contiene un file con un nome che non si può copiare: %@",
    "The folder %@ is already there.": "La cartella %@ esiste già.",
    "The chosen folder is not this game (%@).": "La cartella scelta non è questo gioco (%@).",
    "The copy failed (%@: %@).": "Copia non riuscita (%@: %@).",
    "This device has no folder picker.": "Questo dispositivo non ha un selettore di cartelle.",
    "The folder could not be read (its provider gave no listing).": "Impossibile leggere la cartella (il suo fornitore non ha dato l'elenco).",
    "The file %@ could not be opened.": "Impossibile aprire il file %@.",
    "it is empty": "è vuota",
    "no System/%@": "manca System/%@",
    "no System/%@; %@": "manca System/%@; %@",
    "it has System/%@: it is the third game": "contiene System/%@: è il terzo gioco",
    "the directory does not exist": "la cartella non esiste",
    "no directory %@/": "manca la cartella %@/",
    "the app is not allowed to read it": "l'app non ha il permesso di leggerla",
    "The folder %@ in %@ is not this game (%@).": "La cartella %@ in %@ non è questo gioco (%@).",
    "Choose the folder of your installed PC game (the one with System and Maps inside). It is copied into the app.": "Scegli la cartella del gioco per PC installato (quella con System e Maps). Viene copiata nell'app.",
    "Copy your installed PC game folder into %@ and name it %@.": "Copia la cartella del gioco per PC installato in %@ e chiamala %@.",
    "HPEngineData/Default.ini is not writable": "HPEngineData/Default.ini non è scrivibile",
    "Fonts: %@": "Font: %@",
    "HPEngine %@ is available": "HPEngine %@ è disponibile", "Downloading Launcher %@…": "Download del launcher %@…", "What's new": "Novità",
    "Update": "Aggiorna", "Quit the game first": "Chiudi prima il gioco", "Open log": "Apri registro", "Dismiss": "Chiudi", "Selected": "Selezionato",
    // game pages
    "Harry Potter": "Harry Potter", "Harry Potter and the Sorcerer's Stone": "Harry Potter e la Pietra Filosofale",
    "Harry Potter and the Philosopher's Stone": "Harry Potter e la Pietra Filosofale",
    "Harry Potter and the Chamber of Secrets": "Harry Potter e la Camera dei Segreti",
    "Harry Potter and the Prisoner of Azkaban": "Harry Potter e il Prigioniero di Azkaban",
    "Ready to play": "Pronto per giocare", "Playing": "In gioco", "Playing…": "In gioco…", "Play": "Gioca", "New Game": "Nuova partita", "Load Game": "Carica partita",
    "Loading Game": "Carica partita", "Start a NEW game by clicking on the slot you wish to use.": "Per iniziare una NUOVA partita, fai clic sullo slot che vuoi usare.", "Load a game by clicking on a previously used slot.": "Per caricare una partita, fai clic su uno slot già usato.", "Empty": "Vuoto", "Used": "Usato", "Are you sure you want to replace this game?": "Vuoi davvero sostituire questa partita?", "Replace Game": "Sostituisci partita", "Yes": "Sì", "No": "No", "Not installed": "Non installato",
    "One language in this edition": "Una sola lingua in questa edizione", "Not for this game": "Non per questo gioco",
    "Not in this build": "Non incluso in questa versione",
    "Language": "Lingua del gioco", "Game default": "Predefinita del gioco", "Mods": "Mod", "None": "Nessuna", "%@ of %@ on": "%@ di %@ attive", "Notes": "Note",
    "Start map": "Mappa iniziale", "Game (normal start)": "Gioco (avvio normale)", "Unavailable (%@)": "Non disponibile (%@)",
    // Windows/Linux-only buttons (one table for both launchers)
    "Choose folder…": "Scegli cartella…", "Add Folder…": "Aggiungi cartella…", "Add to Steam…": "Aggiungi a Steam…",
    // setup
    "Set up once from your own copy of the game. Nothing of the game is included.": "Installa il gioco una sola volta dalla tua copia. Nessun file del gioco è incluso.",
    "Installing…": "Installazione…", "Install Again": "Reinstalla", "Install": "Installa", "Add more…": "Aggiungi altro…", "Clear": "Svuota",
    "Choose…": "Scegli…", "You can close the window: the copy resumes next time.": "Puoi chiudere la finestra: la copia riprenderà la prossima volta.",
    "Install to": "Installa in", "Install location…": "Scegli cartella…", "Drop your copy of the game here": "Trascina qui la tua copia del gioco",
    "Installed game folder, game CD, disc image (.iso, .bin/.cue, .mdf), installer (Setup.exe) or .zip": "Cartella del gioco installato, CD del gioco, immagine disco (.iso, .bin/.cue, .mdf), programma di installazione (Setup.exe) o .zip",
    "Looking for the game": "Ricerca del gioco", "Unpacking": "Estrazione", "Checking the game files": "Verifica dei file del gioco", "Copying game data": "Copia dei dati del gioco",
    "Game language": "Lingua del gioco", "This disc has the game in several languages. Which one should be installed?": "Questo disco contiene il gioco in più lingue. Quale vuoi installare?",
    "Cancel": "Annulla", "The setup stopped unexpectedly (code %@).": "L'installazione si è interrotta in modo imprevisto (codice %@).",
    "The installed game folder, the game CD or its image (.iso, .bin/.cue, .mdf), its installer, or a .zip of the game": "La cartella del gioco installato, il CD del gioco o la sua immagine (.iso, .bin/.cue, .mdf), il suo programma di installazione o un .zip del gioco",
    "Where to install the game (an empty folder)": "Dove installare il gioco (una cartella vuota)",
    "Could not save the install location: %@": "Impossibile salvare il percorso di installazione: %@",
    "Move HPEngine Launcher to the Applications folder, open it from there and try again.": "Sposta HPEngine Launcher nella cartella Applicazioni, aprilo da lì e riprova.",
    // mods
    "Add Mod…": "Aggiungi mod…", "Open Mods Folder": "Apri cartella delle mod", "Refresh": "Aggiorna elenco", "folder missing": "cartella mancante",
    "runs scripts": "esegue script", "Its Lua scripts do not run on phones": "I suoi script Lua non funzionano sui telefoni", "%@ is made for %@, not for this game": "%@ è fatta per %@, non per questo gioco",
    "Move %@ up": "Sposta su %@", "Move %@ down": "Sposta giù %@", "Remove %@": "Rimuovi %@",
    "Enabled mods apply in number order: a higher number wins": "Le mod attive si applicano in ordine di numero: vince il numero più alto",
    "No mods yet. Drop a mod's folder or archive (.zip, .7z, .rar) here, or use Add Mod; it shows up here to switch on and off.": "Ancora nessuna mod. Trascina qui la cartella o l'archivio di una mod (.zip, .7z, .rar), oppure usa Aggiungi mod; comparirà qui per attivarla e disattivarla.",
    "Remove mod?": "Rimuovere la mod?", "Remove the mod %@? Its folder is moved to the Trash.": "Rimuovere la mod %@? La sua cartella verrà spostata nel Cestino.",
    "Remove the mod %@? Its folder is moved to the Recycle Bin.": "Rimuovere la mod %@? La sua cartella verrà spostata nel Cestino.", "Remove the mod %@? Its folder is deleted permanently.": "Rimuovere la mod %@? La sua cartella verrà eliminata definitivamente.",
    "A mod's folder, or its archive (.zip, .7z, .rar)": "La cartella di una mod o il suo archivio (.zip, .7z, .rar)",
    "Could not add the mod: %@": "Impossibile aggiungere la mod: %@", "Could not add the mod: the setup stopped unexpectedly.": "Impossibile aggiungere la mod: l'installazione si è interrotta in modo imprevisto.",
    "Could not remove the mod: %@": "Impossibile rimuovere la mod: %@", "Could not save the mod list: %@": "Impossibile salvare l'elenco delle mod: %@",
    // settings
    "Files": "File", "Launcher": "Launcher", "Reset and remove": "Ripristino e rimozione", "Launcher language": "Lingua del launcher", "System": "Lingua di sistema",
    "Open Saved Games Folder": "Apri cartella dei salvataggi", "Open Logs Folder": "Apri cartella dei registri",
    "Install Again from Other Files…": "Reinstalla da altri file…", "Change Game Folder…": "Cambia cartella del gioco…",
    "Reset Settings…": "Ripristina impostazioni…", "Reset Gamepad Bindings…": "Ripristina comandi del gamepad…", "Remove Game…": "Rimuovi gioco…",
    "Saved games": "Salvataggi", "Export saves…": "Esporta salvataggi…", "Import saves…": "Importa salvataggi…", "No saved games yet": "Ancora nessun salvataggio", "Export puts this game's saved games into one .zip file. Import brings them back, or brings saves from HPEngine on a computer.": "L'esportazione mette i salvataggi di questo gioco in un file .zip. L'importazione li riporta, oppure porta i salvataggi di HPEngine da un computer.", "Saved games exported.": "Salvataggi esportati.", "Saved games imported.": "Salvataggi importati.", "This file has no saved games of this game.": "Questo file non contiene salvataggi di questo gioco.", "This file was refused. Nothing was changed.": "Questo file è stato rifiutato. Non è stato modificato nulla.", "The saved games could not be exported: %@": "Impossibile esportare i salvataggi: %@", "The saved games could not be imported: %@": "Impossibile importare i salvataggi: %@", "Replace saved games?": "Sostituire i salvataggi?", "Saved games on this device in the same places will be replaced.": "I salvataggi su questo dispositivo negli stessi posti verranno sostituiti.", "Replace": "Sostituisci",
    "Check for Updates": "Controlla aggiornamenti", "About HPEngine Launcher": "Informazioni su HPEngine Launcher",
    "Reset settings?": "Ripristinare le impostazioni?", "Reset": "Ripristina", "Remove": "Rimuovi",
    "Video, sound and control settings go back to the game's defaults. Saved games are kept. The old files are moved to HPEngineData/settings-backup.": "Le impostazioni di video, audio e comandi tornano ai valori predefiniti del gioco. I salvataggi vengono conservati. I vecchi file vengono spostati in HPEngineData/settings-backup.",
    "Reset gamepad bindings?": "Ripristinare i comandi del gamepad?",
    "The gamepad buttons and the left stick go back to their default actions. Keyboard and mouse bindings and all other settings are kept.": "I pulsanti del gamepad e la levetta sinistra tornano alle azioni predefinite. I comandi di tastiera e mouse e tutte le altre impostazioni vengono conservati.",
    "Remove game?": "Rimuovere il gioco?",
    "HPEngine forgets the game folder %@. Its files are not touched; saved games and settings are kept.": "HPEngine dimenticherà la cartella del gioco %@. I suoi file non vengono toccati; salvataggi e impostazioni vengono conservati.",
    "The installed game copy in %@ is moved to the Trash. Saved games, settings and mods are kept. Your own game files are not touched.": "La copia installata del gioco in %@ verrà spostata nel Cestino. Salvataggi, impostazioni e mod vengono conservati. I tuoi file del gioco non vengono toccati.",
    "Also delete saved games, settings and mods": "Elimina anche salvataggi, impostazioni e mod",
    "Could not remove the game: %@": "Impossibile rimuovere il gioco: %@",
    "Could not check for updates.": "Impossibile controllare gli aggiornamenti.", "HPEngine Launcher %@ is up to date.": "HPEngine Launcher %@ è aggiornato.",
    "HPEngine runs the Harry Potter PC games (2001-2004) from your own copies. No game files are included.": "HPEngine esegue i giochi per PC di Harry Potter (2001–2004) dalle tue copie. Nessun file dei giochi è incluso.",
    "Could not change game language: %@": "Impossibile cambiare la lingua del gioco: %@", " and ": " e ",
    // the game languages' names (GameLanguage.cs Names) in the UI's language
    "English": "Inglese", "Finnish": "Finlandese", "Danish": "Danese", "Swedish": "Svedese", "Norwegian": "Norvegese", "French": "Francese",
    "German": "Tedesco", "Italian": "Italiano", "Spanish": "Spagnolo", "Russian": "Russo", "Polish": "Polacco", "Hungarian": "Ungherese",
    "Portuguese": "Portoghese", "Portuguese (Brazil)": "Portoghese (Brasile)", "Dutch": "Olandese", "Czech": "Ceco",
    "Japanese": "Giapponese", "Korean": "Coreano", "Thai": "Thailandese", "Chinese (Simplified)": "Cinese (semplificato)", "Chinese (Traditional)": "Cinese (tradizionale)",
    "Installed Harry Potter and the Chamber of Secrets": "Gioco installato «Harry Potter e la Camera dei Segreti»",
    "Installed Harry Potter and the Prisoner of Azkaban": "Gioco installato «Harry Potter e il Prigioniero di Azkaban»",
    "Harry Potter 2 is not in this build.": "Harry Potter 2 non è incluso in questa versione.",
    // errors the launcher itself writes
    "The game stopped with an error (code %@).": "Il gioco si è interrotto con un errore (codice %@).",
    "The mod %@ is on, but its folder is gone. Turn off %@ or put its folder back into Mods.": "La mod %@ è attiva, ma la sua cartella non c'è più. Disattiva %@ o rimetti la sua cartella in Mods.",
    "The mods %@ are on, but their folders are gone. Turn off %@ or put their folders back into Mods.": "Le mod %@ sono attive, ma le loro cartelle non ci sono più. Disattiva %@ o rimetti le loro cartelle in Mods.",
    // the data folder and portable mode (issue #28)
    "Data Folder": "Cartella dei dati",
    "Data folder": "Cartella dei dati",
    "Default": "Predefinita",
    "Custom": "Personalizzata",
    "Portable": "Portatile",
    "Location": "Posizione",
    "Portable mode": "Modalità portatile",
    "Games, saves and settings are kept in your user folder:": "Giochi, salvataggi e impostazioni si trovano nella tua cartella utente:",
    "Games, saves and settings are kept in the folder you chose:": "Giochi, salvataggi e impostazioni si trovano nella cartella che hai scelto:",
    "Games, saves and settings are kept next to the launcher:": "Giochi, salvataggi e impostazioni si trovano accanto al launcher:",
    "Open Data Folder": "Apri la cartella dei dati",
    "Change Folder…": "Cambia cartella…",
    "Use the Default Folder…": "Usa la cartella predefinita…",
    "Keeps games, saves and settings in a folder next to the launcher, so HPEngine runs from a USB stick or an external drive.": "Tiene giochi, salvataggi e impostazioni in una cartella accanto al launcher, così HPEngine funziona da una chiavetta USB o da un disco esterno.",
    "Turn On Portable Mode…": "Attiva la modalità portatile…",
    "Turn Off Portable Mode…": "Disattiva la modalità portatile…",
    "Where to keep games, saves and settings": "Dove tenere giochi, salvataggi e impostazioni",
    "Move your data?": "Spostare i dati?",
    "From: %@\nTo: %@\nSize: %@\n\nMove copies everything, checks the copy, and only then removes the old files. Start Empty leaves your data where it is and starts fresh in the new folder. The launcher restarts afterwards.": "Da: %@\nA: %@\nDimensione: %@\n\nSposta copia tutto, controlla la copia e solo dopo rimuove i vecchi file. Inizia da vuota lascia i dati dove sono e riparte da zero nella nuova cartella. Poi il launcher si riavvia.",
    "Move": "Sposta",
    "Start Empty": "Inizia da vuota",
    "Use the data in this folder?": "Usare i dati in questa cartella?",
    "%@ already holds HPEngine data. HPEngine will use it as it is. Your current data stays in %@. The launcher restarts afterwards.": "%@ contiene già dati di HPEngine. HPEngine li userà così come sono. I dati attuali restano in %@. Poi il launcher si riavvia.",
    "Use this folder?": "Usare questa cartella?",
    "HPEngine will keep games, saves and settings in %@. The launcher restarts afterwards.": "HPEngine terrà giochi, salvataggi e impostazioni in %@. Poi il launcher si riavvia.",
    "Use This Folder": "Usa questa cartella",
    "Moving data": "Spostamento dei dati",
    "Copying… %@ of %@": "Copia… %@ di %@",
    "Checking the copy… %@ of %@": "Controllo della copia… %@ di %@",
    "Removing the old copy…": "Rimozione della vecchia copia…",
    "Not enough free space for %@: %@ needed, %@ free.": "Spazio libero insufficiente per %@: servono %@, liberi %@.",
    "HPEngine can't write to %@. Choose a folder you can change.": "HPEngine non può scrivere in %@. Scegli una cartella che puoi modificare.",
    "%@ is inside a game folder. HPEngine keeps its data out of game folders. Choose another folder.": "%@ si trova dentro la cartella di un gioco. HPEngine non tiene i suoi dati nelle cartelle dei giochi. Scegli un'altra cartella.",
    "%@ is inside HPEngine's own program files, which an update replaces. Choose another folder.": "%@ si trova tra i file di programma di HPEngine, che un aggiornamento sostituisce. Scegli un'altra cartella.",
    "%@ already has other files in it. Choose an empty folder.": "%@ contiene già altri file. Scegli una cartella vuota.",
    "The new folder can't be inside the current data folder or contain it. Choose another folder.": "La nuova cartella non può trovarsi dentro la cartella dei dati attuale né contenerla. Scegli un'altra cartella.",
    "macOS is running HPEngine from a temporary place because it was opened straight from the download. In Finder, move HPEngine to another folder, open it from there, then turn on portable mode.": "macOS sta eseguendo HPEngine da una posizione temporanea perché è stato aperto direttamente dal download. Nel Finder sposta HPEngine in un'altra cartella, aprilo da lì e poi attiva la modalità portatile.",
    "%@ can't hold the links your Mods folder uses. Your data was not moved.": "%@ non può contenere i collegamenti usati dalla tua cartella Mods. I dati non sono stati spostati.",
    "The move stopped: %@. Nothing was lost: your data is still in %@.": "Lo spostamento si è interrotto: %@. Non è andato perso nulla: i dati sono ancora in %@.",
    "a copied file did not match its original": "un file copiato non corrisponde all'originale",
    "Data moved": "Dati spostati",
    "A data move did not finish": "Uno spostamento dei dati non è stato completato",
    "The move of your data to %@ was interrupted, and an unfinished copy (%@) was left there. Nothing was lost: HPEngine still uses %@.\n\nMove Again removes the unfinished copy and moves your data from the start. Remove Copy only removes the unfinished copy.": "Lo spostamento dei dati in %@ è stato interrotto e lì è rimasta una copia incompleta (%@). Non è andato perso nulla: HPEngine usa ancora %@.\n\nSposta di nuovo rimuove la copia incompleta e sposta i dati dall'inizio. Rimuovi copia rimuove solo la copia incompleta.",
    "Move Again": "Sposta di nuovo",
    "Remove Copy": "Rimuovi copia",
    "%@ already holds HPEngine data, last changed %@. Your current data in %@ is newer (last changed %@). If you use this folder, you will see the older saves and settings; your current data stays where it is. The launcher restarts afterwards.": "%@ contiene già dati di HPEngine, ultima modifica: %@. I dati attuali in %@ sono più recenti (ultima modifica: %@). Se usi questa cartella, vedrai i salvataggi e le impostazioni più vecchi; i dati attuali restano dove sono. Poi il launcher si riavvia.",
    "Your data is now in %@. Some old files could not be removed from %@; you can delete them yourself.": "I dati sono ora in %@. Alcuni vecchi file non sono stati rimossi da %@; puoi eliminarli tu.",
    "Data folder not found": "Cartella dei dati non trovata",
    "HPEngine keeps your games, saves and settings in %@, and that folder is not available. If it is on an external drive, connect the drive and choose Try Again.": "HPEngine tiene giochi, salvataggi e impostazioni in %@, e quella cartella non è disponibile. Se si trova su un disco esterno, collegalo e scegli Riprova.",
    "Try Again": "Riprova",
    "Locate Folder…": "Individua cartella…",
    "HPEngine can't read %@, the file that names your data folder. Your data has not been touched. Choose Locate Folder… and pick the folder that has the file .hpengine-data in it.": "HPEngine non riesce a leggere %@, il file che indica la cartella dei dati. I tuoi dati non sono stati toccati. Scegli Individua cartella… e seleziona la cartella che contiene il file .hpengine-data.",
    "A game is running from %@. Quit the game, then try again.": "Un gioco è in esecuzione da %@. Chiudi il gioco e riprova.",
    "Use the default folder?": "Usare la cartella predefinita?",
    "HPEngine will use %@. Nothing in the other folder is deleted; choose it again in Settings to go back to it.": "HPEngine userà %@. Nell'altra cartella non viene eliminato nulla; sceglila di nuovo nelle Impostazioni per tornarci.",
    "Use Default Folder": "Usa la cartella predefinita",
    "%@ is not an HPEngine data folder. Choose the folder that has the file .hpengine-data in it.": "%@ non è una cartella dei dati di HPEngine. Scegli la cartella che contiene il file .hpengine-data.",
    "Portable data can't be written": "Impossibile scrivere i dati portatili",
    "HPEngine is in portable mode but can't write to %@. Check that the drive is not write-protected, then choose Try Again.": "HPEngine è in modalità portatile ma non può scrivere in %@. Controlla che il disco non sia protetto da scrittura, poi scegli Riprova.",
    "Quit": "Esci",
  ]
  static let es: [String: String] = [   // Spanish
    // tabs, footer, banners
    "Harry Potter 1": "Harry Potter 1", "Harry Potter 2": "Harry Potter 2", "Harry Potter 3": "Harry Potter 3",
    "Settings": "Ajustes", "Back": "Atrás", "Select": "Seleccionar", "Game": "Juego",
    // the phone start screen's touch-controls editor (hpengine/TouchEditor.cs)
    "Touch controls": "Controles táctiles", "On foot": "A pie", "On the broom": "En la escoba", "In flight": "En vuelo", "Flap": "Aleteo", "Duel": "Duelo", "Lesson": "Lección", "Done": "Listo", "Movement": "Movimiento",
    "Jump": "Saltar", "Cast": "Hechizo", "Menu": "Menú", "Skip": "Omitir", "Boost": "Acelerar", "Brake": "Frenar",
    "Size": "Tamaño", "Opacity": "Opacidad", "Position": "Posición", "On foot: %@": "A pie: %@", "In place": "Fijo", "Under the finger": "Bajo el dedo",
    "Camera speed": "Velocidad de cámara", "Hand": "Mano", "Stick": "Stick", "Right-handed": "Diestro", "Left-handed": "Zurdo",
    "Pointer": "Puntero", "Trackpad": "Trackpad",
    // the phone start screen's other entries and pages (hpengine/MobileShell*.cs)
    "Options": "Opciones", "This game": "Este juego", "last run": "última ejecución", "Unpack it first, then add the folder or a .zip": "Descomprímelo primero y añade la carpeta o un .zip",
    "Share log": "Compartir registro", "Play once first": "Primero juega una vez", "About": "Acerca de",
    "Version %@": "Versión %@", "Version %@ is out": "Ya está la versión %@", "Release page": "Página de la versión",
    "Version %@ is up to date": "La versión %@ está al día", "Checking…": "Comprobando…", "Source code": "Código fuente",
    "All licences": "Todas las licencias", "Check for new versions automatically": "Buscar versiones nuevas automáticamente", "HPEngine runs the Harry Potter PC games from your own copies. No game files are included.": "HPEngine ejecuta los juegos de Harry Potter para PC desde tus propias copias. No incluye archivos del juego.",
    "Free software under the GNU GPL v3. It comes with no warranty.": "Software libre bajo la GNU GPL v3. Sin ninguna garantía.", "swipe, stick or arrows to scroll": "desliza, usa el stick o las flechas", "Add .zip…": "Añadir .zip…",
    "No mods yet.": "Todavía no hay mods.", "Add a mod's .zip or folder, or copy the mod's folder into": "Añade el .zip o la carpeta de un mod, o copia la carpeta del mod en", "Add a mod's .zip or folder.": "Añade el .zip o la carpeta de un mod.",
    "Unpack .7z and .rar first. A mod's installer (.exe) is never run.": "Descomprime antes los .7z y .rar. El instalador de un mod (.exe) nunca se ejecuta.", "Mods are experimental: a mod may not work.": "Los mods son experimentales: puede que un mod no funcione.", "Adding %@": "Añadiendo %@",
    "1 file of %@ is not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "1 archivo de %@ no está en una carpeta del juego (System, Maps, ...): descomprime el mod de modo que esas carpetas queden directamente en Mods/%@",
    "%@ files of %@ are not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "%@ archivos de %@ no están en una carpeta del juego (System, Maps, ...): descomprime el mod de modo que esas carpetas queden directamente en Mods/%@",
    "%@ and %@ both have %@: the game uses %@'s (later in the order)": "%@ y %@ tienen los dos %@: el juego usa el de %@ (más adelante en el orden)",
    "%@ and 1 more file": "%@ y 1 archivo más",
    "%@ and %@ more files": "%@ y %@ archivos más",
    "Slot %@ was saved with other mods: loading it may restart its level with the progress you had when you entered it.": "La ranura %@ se guardó con otros mods: al cargarla, su nivel puede empezar de nuevo con el progreso que tenías al entrar.",
    "Slots %@ were saved with other mods: loading them may restart their level with the progress you had when you entered it.": "Las ranuras %@ se guardaron con otros mods: al cargarlas, su nivel puede empezar de nuevo con el progreso que tenías al entrar.",
    "Slot %@ was saved by an older version: it does not load while mods are on.": "La ranura %@ la guardó una versión anterior: no se carga con mods activados.",
    "Slots %@ were saved by an older version: they do not load while mods are on.": "Las ranuras %@ las guardó una versión anterior: no se cargan con mods activados.",
    "%@ was made for a newer HP2 engine and does not run in HPEngine": "%@ se hizo para un motor de HP2 más reciente y no funciona en HPEngine",
    "%@ was made for a newer HP2 engine and does not run in HPEngine. Turn it off in Mods.": "%@ se hizo para un motor de HP2 más reciente y no funciona en HPEngine. Desactívalo en Mods.",
    "Could not change the mods: %@": "No se pudieron cambiar los mods: %@",
    "Could not read %@: %@": "No se pudo leer %@: %@",
    "There is no file or folder %@.": "No existe el archivo o la carpeta %@.",
    "%@ is not a mod folder, a game package or a .zip, .7z or .rar archive. HPEngine never runs a mod's installer: unpack the mod first, then add its folder.": "%@ no es una carpeta de mod, un paquete del juego ni un archivo .zip, .7z o .rar. HPEngine nunca ejecuta el instalador de un mod: descomprime primero el mod y añade su carpeta.",
    "%@ contains the game install, so it can't be added as a mod. Add the mod's own folder instead.": "%@ contiene la instalación del juego, así que no se puede añadir como mod. Añade la carpeta del propio mod.",
    "There is already a mod named %@. Remove it first to add this one.": "Ya hay un mod llamado %@. Quítalo primero para añadir este.",
    "Not enough free space: %@ MB needed, %@ MB free.": "No hay suficiente espacio libre: se necesitan %@ MB, hay %@ MB libres.",
    "Not enough free space: %@ needed, %@ free.": "No hay suficiente espacio libre: se necesitan %@, hay %@ libres.",
    "%@ holds no files.": "%@ no contiene archivos.",
    "it has an entry that would be written outside the mod folder (%@)": "tiene una entrada que se escribiría fuera de la carpeta del mod (%@)",
    "This archive can't be opened here: %@. Unpack it first, then add the unpacked folder.": "Este archivo no se puede abrir aquí: %@. Descomprímelo primero y añade la carpeta.",
    "The folder has a file with a name that cannot be copied: %@": "La carpeta tiene un archivo con un nombre que no se puede copiar: %@",
    "The folder %@ is already there.": "La carpeta %@ ya existe.",
    "The chosen folder is not this game (%@).": "La carpeta elegida no es este juego (%@).",
    "The copy failed (%@: %@).": "La copia ha fallado (%@: %@).",
    "This device has no folder picker.": "Este dispositivo no tiene selector de carpetas.",
    "The folder could not be read (its provider gave no listing).": "No se pudo leer la carpeta (su proveedor no dio la lista de archivos).",
    "The file %@ could not be opened.": "No se pudo abrir el archivo %@.",
    "it is empty": "está vacía",
    "no System/%@": "falta System/%@",
    "no System/%@; %@": "falta System/%@; %@",
    "it has System/%@: it is the third game": "tiene System/%@: es el tercer juego",
    "the directory does not exist": "la carpeta no existe",
    "no directory %@/": "falta la carpeta %@/",
    "the app is not allowed to read it": "la app no tiene permiso para leerla",
    "The folder %@ in %@ is not this game (%@).": "La carpeta %@ en %@ no es este juego (%@).",
    "Choose the folder of your installed PC game (the one with System and Maps inside). It is copied into the app.": "Elige la carpeta de tu juego de PC instalado (la que contiene System y Maps). Se copia en la app.",
    "Copy your installed PC game folder into %@ and name it %@.": "Copia la carpeta de tu juego de PC instalado en %@ y llámala %@.",
    "HPEngineData/Default.ini is not writable": "No se puede escribir en HPEngineData/Default.ini",
    "Fonts: %@": "Fuentes: %@",
    "HPEngine %@ is available": "HPEngine %@ está disponible", "Downloading Launcher %@…": "Descargando el launcher %@…", "What's new": "Novedades",
    "Update": "Actualizar", "Quit the game first": "Cierra primero el juego", "Open log": "Abrir registro", "Dismiss": "Cerrar", "Selected": "Seleccionado",
    // game pages
    "Harry Potter": "Harry Potter", "Harry Potter and the Sorcerer's Stone": "Harry Potter y la Piedra Filosofal",
    "Harry Potter and the Philosopher's Stone": "Harry Potter y la Piedra Filosofal",
    "Harry Potter and the Chamber of Secrets": "Harry Potter y la Cámara Secreta",
    "Harry Potter and the Prisoner of Azkaban": "Harry Potter y el Prisionero de Azkaban",
    "Ready to play": "Listo para jugar", "Playing": "Jugando", "Playing…": "Jugando…", "Play": "Jugar", "New Game": "Nueva partida", "Load Game": "Cargar partida",
    "Loading Game": "Cargar partida", "Start a NEW game by clicking on the slot you wish to use.": "Para empezar una NUEVA partida, haz clic en la ranura que quieras usar.", "Load a game by clicking on a previously used slot.": "Para cargar una partida, haz clic en una ranura ya usada.", "Empty": "Vacía", "Used": "Usada", "Are you sure you want to replace this game?": "¿Seguro que quieres reemplazar esta partida?", "Replace Game": "Reemplazar partida", "Yes": "Sí", "No": "No", "Not installed": "No instalado",
    "One language in this edition": "Un solo idioma en esta edición", "Not for this game": "No es para este juego",
    "Not in this build": "No incluido en esta versión",
    "Language": "Idioma del juego", "Game default": "Predeterminado del juego", "Mods": "Mods", "None": "Ninguno", "%@ of %@ on": "%@ de %@ activados", "Notes": "Notas",
    "Start map": "Mapa inicial", "Game (normal start)": "Juego (inicio normal)", "Unavailable (%@)": "No disponible (%@)",
    // Windows/Linux-only buttons (one table for both launchers)
    "Choose folder…": "Elegir carpeta…", "Add Folder…": "Añadir carpeta…", "Add to Steam…": "Añadir a Steam…",
    // setup
    "Set up once from your own copy of the game. Nothing of the game is included.": "Instala el juego una sola vez desde tu propia copia. No se incluye ningún archivo del juego.",
    "Installing…": "Instalando…", "Install Again": "Reinstalar", "Install": "Instalar", "Add more…": "Añadir más…", "Clear": "Borrar",
    "Choose…": "Elegir…", "You can close the window: the copy resumes next time.": "Puedes cerrar la ventana: la copia continuará la próxima vez.",
    "Install to": "Instalar en", "Install location…": "Elegir carpeta…", "Drop your copy of the game here": "Arrastra aquí tu copia del juego",
    "Installed game folder, game CD, disc image (.iso, .bin/.cue, .mdf), installer (Setup.exe) or .zip": "Carpeta del juego instalado, CD del juego, imagen de disco (.iso, .bin/.cue, .mdf), instalador (Setup.exe) o .zip",
    "Looking for the game": "Buscando el juego", "Unpacking": "Descomprimiendo", "Checking the game files": "Comprobando los archivos del juego", "Copying game data": "Copiando los datos del juego",
    "Game language": "Idioma del juego", "This disc has the game in several languages. Which one should be installed?": "Este disco tiene el juego en varios idiomas. ¿Cuál quieres instalar?",
    "Cancel": "Cancelar", "The setup stopped unexpectedly (code %@).": "La instalación se detuvo inesperadamente (código %@).",
    "The installed game folder, the game CD or its image (.iso, .bin/.cue, .mdf), its installer, or a .zip of the game": "La carpeta del juego instalado, el CD del juego o su imagen (.iso, .bin/.cue, .mdf), su instalador o un .zip del juego",
    "Where to install the game (an empty folder)": "Dónde instalar el juego (una carpeta vacía)",
    "Could not save the install location: %@": "No se pudo guardar la ubicación de instalación: %@",
    "Move HPEngine Launcher to the Applications folder, open it from there and try again.": "Mueve HPEngine Launcher a la carpeta Aplicaciones, ábrelo desde allí y vuelve a intentarlo.",
    // mods
    "Add Mod…": "Añadir mod…", "Open Mods Folder": "Abrir carpeta de mods", "Refresh": "Actualizar", "folder missing": "falta la carpeta",
    "runs scripts": "ejecuta scripts", "Its Lua scripts do not run on phones": "Sus scripts Lua no funcionan en teléfonos", "%@ is made for %@, not for this game": "%@ está hecho para %@, no para este juego",
    "Move %@ up": "Subir %@", "Move %@ down": "Bajar %@", "Remove %@": "Quitar %@",
    "Enabled mods apply in number order: a higher number wins": "Los mods activados se aplican por orden de número: gana el número más alto",
    "No mods yet. Drop a mod's folder or archive (.zip, .7z, .rar) here, or use Add Mod; it shows up here to switch on and off.": "Aún no hay mods. Arrastra aquí la carpeta o el archivo de un mod (.zip, .7z, .rar), o usa Añadir mod; aparecerá aquí para activarlo y desactivarlo.",
    "Remove mod?": "¿Quitar el mod?", "Remove the mod %@? Its folder is moved to the Trash.": "¿Quitar el mod %@? Su carpeta se moverá a la Papelera.",
    "Remove the mod %@? Its folder is moved to the Recycle Bin.": "¿Quitar el mod %@? Su carpeta se moverá a la Papelera de reciclaje.", "Remove the mod %@? Its folder is deleted permanently.": "¿Quitar el mod %@? Su carpeta se eliminará definitivamente.",
    "A mod's folder, or its archive (.zip, .7z, .rar)": "La carpeta de un mod o su archivo (.zip, .7z, .rar)",
    "Could not add the mod: %@": "No se pudo añadir el mod: %@", "Could not add the mod: the setup stopped unexpectedly.": "No se pudo añadir el mod: la instalación se detuvo inesperadamente.",
    "Could not remove the mod: %@": "No se pudo quitar el mod: %@", "Could not save the mod list: %@": "No se pudo guardar la lista de mods: %@",
    // settings
    "Files": "Archivos", "Launcher": "Launcher", "Reset and remove": "Restablecer y quitar", "Launcher language": "Idioma del launcher", "System": "Idioma del sistema",
    "Open Saved Games Folder": "Abrir carpeta de partidas guardadas", "Open Logs Folder": "Abrir carpeta de registros",
    "Install Again from Other Files…": "Reinstalar desde otros archivos…", "Change Game Folder…": "Cambiar carpeta del juego…",
    "Reset Settings…": "Restablecer ajustes…", "Reset Gamepad Bindings…": "Restablecer controles del mando…", "Remove Game…": "Quitar juego…",
    "Saved games": "Partidas guardadas", "Export saves…": "Exportar partidas…", "Import saves…": "Importar partidas…", "No saved games yet": "Aún no hay partidas guardadas", "Export puts this game's saved games into one .zip file. Import brings them back, or brings saves from HPEngine on a computer.": "La exportación reúne las partidas guardadas de este juego en un archivo .zip. La importación las recupera, o trae partidas de HPEngine en un ordenador.", "Saved games exported.": "Partidas exportadas.", "Saved games imported.": "Partidas importadas.", "This file has no saved games of this game.": "Este archivo no tiene partidas de este juego.", "This file was refused. Nothing was changed.": "Este archivo se ha rechazado. No se ha cambiado nada.", "The saved games could not be exported: %@": "No se han podido exportar las partidas: %@", "The saved games could not be imported: %@": "No se han podido importar las partidas: %@", "Replace saved games?": "¿Sustituir las partidas?", "Saved games on this device in the same places will be replaced.": "Las partidas de este dispositivo en los mismos huecos se sustituirán.", "Replace": "Sustituir",
    "Check for Updates": "Buscar actualizaciones", "About HPEngine Launcher": "Acerca de HPEngine Launcher",
    "Reset settings?": "¿Restablecer los ajustes?", "Reset": "Restablecer", "Remove": "Quitar",
    "Video, sound and control settings go back to the game's defaults. Saved games are kept. The old files are moved to HPEngineData/settings-backup.": "Los ajustes de vídeo, sonido y controles vuelven a los valores predeterminados del juego. Las partidas guardadas se conservan. Los archivos antiguos se mueven a HPEngineData/settings-backup.",
    "Reset gamepad bindings?": "¿Restablecer los controles del mando?",
    "The gamepad buttons and the left stick go back to their default actions. Keyboard and mouse bindings and all other settings are kept.": "Los botones del mando y el stick izquierdo vuelven a sus acciones predeterminadas. Los controles de teclado y ratón y todos los demás ajustes se conservan.",
    "Remove game?": "¿Quitar el juego?",
    "HPEngine forgets the game folder %@. Its files are not touched; saved games and settings are kept.": "HPEngine olvidará la carpeta del juego %@. Sus archivos no se modifican; las partidas guardadas y los ajustes se conservan.",
    "The installed game copy in %@ is moved to the Trash. Saved games, settings and mods are kept. Your own game files are not touched.": "La copia instalada del juego en %@ se moverá a la Papelera. Las partidas guardadas, los ajustes y los mods se conservan. Tus propios archivos del juego no se modifican.",
    "Also delete saved games, settings and mods": "Eliminar también las partidas guardadas, los ajustes y los mods",
    "Could not remove the game: %@": "No se pudo quitar el juego: %@",
    "Could not check for updates.": "No se pudieron buscar actualizaciones.", "HPEngine Launcher %@ is up to date.": "HPEngine Launcher %@ está actualizado.",
    "HPEngine runs the Harry Potter PC games (2001-2004) from your own copies. No game files are included.": "HPEngine ejecuta los juegos de PC de Harry Potter (2001–2004) desde tus propias copias. No se incluye ningún archivo de los juegos.",
    "Could not change game language: %@": "No se pudo cambiar el idioma del juego: %@", " and ": " y ",
    // the game languages' names (GameLanguage.cs Names) in the UI's language
    "English": "Inglés", "Finnish": "Finés", "Danish": "Danés", "Swedish": "Sueco", "Norwegian": "Noruego", "French": "Francés",
    "German": "Alemán", "Italian": "Italiano", "Spanish": "Español", "Russian": "Ruso", "Polish": "Polaco", "Hungarian": "Húngaro",
    "Portuguese": "Portugués", "Portuguese (Brazil)": "Portugués (Brasil)", "Dutch": "Neerlandés", "Czech": "Checo",
    "Japanese": "Japonés", "Korean": "Coreano", "Thai": "Tailandés", "Chinese (Simplified)": "Chino (simplificado)", "Chinese (Traditional)": "Chino (tradicional)",
    "Installed Harry Potter and the Chamber of Secrets": "Juego instalado «Harry Potter y la Cámara Secreta»",
    "Installed Harry Potter and the Prisoner of Azkaban": "Juego instalado «Harry Potter y el Prisionero de Azkaban»",
    "Harry Potter 2 is not in this build.": "Harry Potter 2 no está incluido en esta versión.",
    // errors the launcher itself writes
    "The game stopped with an error (code %@).": "El juego se detuvo con un error (código %@).",
    "The mod %@ is on, but its folder is gone. Turn off %@ or put its folder back into Mods.": "El mod %@ está activado, pero su carpeta ya no está. Desactiva %@ o vuelve a poner su carpeta en Mods.",
    "The mods %@ are on, but their folders are gone. Turn off %@ or put their folders back into Mods.": "Los mods %@ están activados, pero sus carpetas ya no están. Desactiva %@ o vuelve a poner sus carpetas en Mods.",
    // the data folder and portable mode (issue #28)
    "Data Folder": "Carpeta de datos",
    "Data folder": "Carpeta de datos",
    "Default": "Predeterminada",
    "Custom": "Personalizada",
    "Portable": "Portátil",
    "Location": "Ubicación",
    "Portable mode": "Modo portátil",
    "Games, saves and settings are kept in your user folder:": "Los juegos, las partidas guardadas y los ajustes están en tu carpeta de usuario:",
    "Games, saves and settings are kept in the folder you chose:": "Los juegos, las partidas guardadas y los ajustes están en la carpeta que elegiste:",
    "Games, saves and settings are kept next to the launcher:": "Los juegos, las partidas guardadas y los ajustes están junto al lanzador:",
    "Open Data Folder": "Abrir la carpeta de datos",
    "Change Folder…": "Cambiar carpeta…",
    "Use the Default Folder…": "Usar la carpeta predeterminada…",
    "Keeps games, saves and settings in a folder next to the launcher, so HPEngine runs from a USB stick or an external drive.": "Guarda los juegos, las partidas guardadas y los ajustes en una carpeta junto al lanzador, para que HPEngine funcione desde una memoria USB o un disco externo.",
    "Turn On Portable Mode…": "Activar el modo portátil…",
    "Turn Off Portable Mode…": "Desactivar el modo portátil…",
    "Where to keep games, saves and settings": "Dónde guardar los juegos, las partidas guardadas y los ajustes",
    "Move your data?": "¿Mover tus datos?",
    "From: %@\nTo: %@\nSize: %@\n\nMove copies everything, checks the copy, and only then removes the old files. Start Empty leaves your data where it is and starts fresh in the new folder. The launcher restarts afterwards.": "De: %@\nA: %@\nTamaño: %@\n\nMover copia todo, comprueba la copia y solo entonces elimina los archivos antiguos. Empezar vacía deja tus datos donde están y empieza de cero en la carpeta nueva. Después el lanzador se reinicia.",
    "Move": "Mover",
    "Start Empty": "Empezar vacía",
    "Use the data in this folder?": "¿Usar los datos de esta carpeta?",
    "%@ already holds HPEngine data. HPEngine will use it as it is. Your current data stays in %@. The launcher restarts afterwards.": "%@ ya contiene datos de HPEngine. HPEngine los usará tal como están. Tus datos actuales se quedan en %@. Después el lanzador se reinicia.",
    "Use this folder?": "¿Usar esta carpeta?",
    "HPEngine will keep games, saves and settings in %@. The launcher restarts afterwards.": "HPEngine guardará los juegos, las partidas guardadas y los ajustes en %@. Después el lanzador se reinicia.",
    "Use This Folder": "Usar esta carpeta",
    "Moving data": "Moviendo los datos",
    "Copying… %@ of %@": "Copiando… %@ de %@",
    "Checking the copy… %@ of %@": "Comprobando la copia… %@ de %@",
    "Removing the old copy…": "Eliminando la copia antigua…",
    "Not enough free space for %@: %@ needed, %@ free.": "No hay suficiente espacio libre para %@: se necesitan %@, hay %@ libres.",
    "HPEngine can't write to %@. Choose a folder you can change.": "HPEngine no puede escribir en %@. Elige una carpeta que puedas modificar.",
    "%@ is inside a game folder. HPEngine keeps its data out of game folders. Choose another folder.": "%@ está dentro de una carpeta de juego. HPEngine no guarda sus datos en carpetas de juego. Elige otra carpeta.",
    "%@ is inside HPEngine's own program files, which an update replaces. Choose another folder.": "%@ está dentro de los archivos de programa de HPEngine, que una actualización reemplaza. Elige otra carpeta.",
    "%@ already has other files in it. Choose an empty folder.": "%@ ya contiene otros archivos. Elige una carpeta vacía.",
    "The new folder can't be inside the current data folder or contain it. Choose another folder.": "La carpeta nueva no puede estar dentro de la carpeta de datos actual ni contenerla. Elige otra carpeta.",
    "macOS is running HPEngine from a temporary place because it was opened straight from the download. In Finder, move HPEngine to another folder, open it from there, then turn on portable mode.": "macOS está ejecutando HPEngine desde una ubicación temporal porque se abrió directamente desde la descarga. En el Finder, mueve HPEngine a otra carpeta, ábrelo desde allí y luego activa el modo portátil.",
    "%@ can't hold the links your Mods folder uses. Your data was not moved.": "%@ no admite los enlaces que usa tu carpeta Mods. Tus datos no se movieron.",
    "The move stopped: %@. Nothing was lost: your data is still in %@.": "El traslado se detuvo: %@. No se perdió nada: tus datos siguen en %@.",
    "a copied file did not match its original": "un archivo copiado no coincide con el original",
    "Data moved": "Datos movidos",
    "A data move did not finish": "Un traslado de datos no terminó",
    "The move of your data to %@ was interrupted, and an unfinished copy (%@) was left there. Nothing was lost: HPEngine still uses %@.\n\nMove Again removes the unfinished copy and moves your data from the start. Remove Copy only removes the unfinished copy.": "El traslado de tus datos a %@ se interrumpió y allí quedó una copia incompleta (%@). No se perdió nada: HPEngine sigue usando %@.\n\nMover de nuevo elimina la copia incompleta y mueve tus datos desde el principio. Eliminar copia solo elimina la copia incompleta.",
    "Move Again": "Mover de nuevo",
    "Remove Copy": "Eliminar copia",
    "%@ already holds HPEngine data, last changed %@. Your current data in %@ is newer (last changed %@). If you use this folder, you will see the older saves and settings; your current data stays where it is. The launcher restarts afterwards.": "%@ ya contiene datos de HPEngine, modificados por última vez el %@. Tus datos actuales en %@ son más recientes (última modificación: %@). Si usas esta carpeta, verás las partidas guardadas y los ajustes más antiguos; tus datos actuales se quedan donde están. Después el lanzador se reinicia.",
    "Your data is now in %@. Some old files could not be removed from %@; you can delete them yourself.": "Tus datos están ahora en %@. Algunos archivos antiguos no se pudieron eliminar de %@; puedes borrarlos tú.",
    "Data folder not found": "No se encontró la carpeta de datos",
    "HPEngine keeps your games, saves and settings in %@, and that folder is not available. If it is on an external drive, connect the drive and choose Try Again.": "HPEngine guarda tus juegos, partidas guardadas y ajustes en %@, y esa carpeta no está disponible. Si está en un disco externo, conéctalo y elige Reintentar.",
    "Try Again": "Reintentar",
    "Locate Folder…": "Buscar carpeta…",
    "HPEngine can't read %@, the file that names your data folder. Your data has not been touched. Choose Locate Folder… and pick the folder that has the file .hpengine-data in it.": "HPEngine no puede leer %@, el archivo que indica tu carpeta de datos. Tus datos no se han tocado. Elige Buscar carpeta… y selecciona la carpeta que contiene el archivo .hpengine-data.",
    "A game is running from %@. Quit the game, then try again.": "Hay un juego en ejecución desde %@. Cierra el juego y vuelve a intentarlo.",
    "Use the default folder?": "¿Usar la carpeta predeterminada?",
    "HPEngine will use %@. Nothing in the other folder is deleted; choose it again in Settings to go back to it.": "HPEngine usará %@. No se elimina nada de la otra carpeta; elígela de nuevo en Ajustes para volver a ella.",
    "Use Default Folder": "Usar la predeterminada",
    "%@ is not an HPEngine data folder. Choose the folder that has the file .hpengine-data in it.": "%@ no es una carpeta de datos de HPEngine. Elige la carpeta que contiene el archivo .hpengine-data.",
    "Portable data can't be written": "No se pueden escribir los datos portátiles",
    "HPEngine is in portable mode but can't write to %@. Check that the drive is not write-protected, then choose Try Again.": "HPEngine está en modo portátil pero no puede escribir en %@. Comprueba que el disco no esté protegido contra escritura y elige Reintentar.",
    "Quit": "Salir",
  ]
  static let pt: [String: String] = [   // Portuguese (Brazil)
    // tabs, footer, banners
    "Harry Potter 1": "Harry Potter 1", "Harry Potter 2": "Harry Potter 2", "Harry Potter 3": "Harry Potter 3",
    "Settings": "Configurações", "Back": "Voltar", "Select": "Selecionar", "Game": "Jogo",
    // the phone start screen's touch-controls editor (hpengine/TouchEditor.cs)
    "Touch controls": "Controles de toque", "On foot": "A pé", "On the broom": "Na vassoura", "In flight": "Em voo", "Flap": "Bater asas", "Duel": "Duelo", "Lesson": "Lição", "Done": "Concluído", "Movement": "Movimento",
    "Jump": "Pular", "Cast": "Feitiço", "Menu": "Menu", "Skip": "Pular cena", "Boost": "Impulso", "Brake": "Freio",
    "Size": "Tamanho", "Opacity": "Opacidade", "Position": "Posição", "On foot: %@": "A pé: %@", "In place": "Fixo", "Under the finger": "Sob o dedo",
    "Camera speed": "Velocidade da câmera", "Hand": "Mão", "Stick": "Analógico", "Right-handed": "Destro", "Left-handed": "Canhoto",
    "Pointer": "Ponteiro", "Trackpad": "Trackpad",
    // the phone start screen's other entries and pages (hpengine/MobileShell*.cs)
    "Options": "Opções", "This game": "Este jogo", "last run": "última execução", "Unpack it first, then add the folder or a .zip": "Descompacte primeiro e depois adicione a pasta ou um .zip",
    "Share log": "Compartilhar registro", "Play once first": "Jogue uma vez antes", "About": "Sobre",
    "Version %@": "Versão %@", "Version %@ is out": "Saiu a versão %@", "Release page": "Página da versão",
    "Version %@ is up to date": "A versão %@ está atualizada", "Checking…": "Verificando…", "Source code": "Código-fonte",
    "All licences": "Todas as licenças", "Check for new versions automatically": "Verificar novas versões automaticamente", "HPEngine runs the Harry Potter PC games from your own copies. No game files are included.": "O HPEngine executa os jogos de Harry Potter para PC a partir das suas próprias cópias. Nenhum arquivo de jogo está incluído.",
    "Free software under the GNU GPL v3. It comes with no warranty.": "Software livre sob a GNU GPL v3. Sem nenhuma garantia.", "swipe, stick or arrows to scroll": "deslize, use o analógico ou as setas", "Add .zip…": "Adicionar .zip…",
    "No mods yet.": "Ainda não há mods.", "Add a mod's .zip or folder, or copy the mod's folder into": "Adicione o .zip ou a pasta de um mod, ou copie a pasta do mod para", "Add a mod's .zip or folder.": "Adicione o .zip ou a pasta de um mod.",
    "Unpack .7z and .rar first. A mod's installer (.exe) is never run.": "Descompacte antes os .7z e .rar. O instalador de um mod (.exe) nunca é executado.", "Mods are experimental: a mod may not work.": "Os mods são experimentais: um mod pode não funcionar.", "Adding %@": "Adicionando %@",
    "1 file of %@ is not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "1 arquivo de %@ não está numa pasta do jogo (System, Maps, ...): descompacte o mod de forma que essas pastas fiquem direto em Mods/%@",
    "%@ files of %@ are not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "%@ arquivos de %@ não estão numa pasta do jogo (System, Maps, ...): descompacte o mod de forma que essas pastas fiquem direto em Mods/%@",
    "%@ and %@ both have %@: the game uses %@'s (later in the order)": "%@ e %@ têm ambos %@: o jogo usa o de %@ (mais adiante na ordem)",
    "%@ and 1 more file": "%@ e mais 1 arquivo",
    "%@ and %@ more files": "%@ e mais %@ arquivos",
    "Slot %@ was saved with other mods: loading it may restart its level with the progress you had when you entered it.": "O slot %@ foi salvo com outros mods: ao carregá-lo, a fase pode recomeçar com o progresso que você tinha ao entrar nela.",
    "Slots %@ were saved with other mods: loading them may restart their level with the progress you had when you entered it.": "Os slots %@ foram salvos com outros mods: ao carregá-los, a fase pode recomeçar com o progresso que você tinha ao entrar nela.",
    "Slot %@ was saved by an older version: it does not load while mods are on.": "O slot %@ foi salvo por uma versão antiga: não carrega com mods ativados.",
    "Slots %@ were saved by an older version: they do not load while mods are on.": "Os slots %@ foram salvos por uma versão antiga: não carregam com mods ativados.",
    "%@ was made for a newer HP2 engine and does not run in HPEngine": "%@ foi feito para um motor de HP2 mais novo e não funciona no HPEngine",
    "%@ was made for a newer HP2 engine and does not run in HPEngine. Turn it off in Mods.": "%@ foi feito para um motor de HP2 mais novo e não funciona no HPEngine. Desative-o em Mods.",
    "Could not change the mods: %@": "Não foi possível alterar os mods: %@",
    "Could not read %@: %@": "Não foi possível ler %@: %@",
    "There is no file or folder %@.": "Não existe o arquivo ou a pasta %@.",
    "%@ is not a mod folder, a game package or a .zip, .7z or .rar archive. HPEngine never runs a mod's installer: unpack the mod first, then add its folder.": "%@ não é uma pasta de mod, um pacote do jogo nem um arquivo .zip, .7z ou .rar. O HPEngine nunca executa o instalador de um mod: descompacte o mod primeiro e depois adicione a pasta.",
    "%@ contains the game install, so it can't be added as a mod. Add the mod's own folder instead.": "%@ contém a instalação do jogo, então não pode ser adicionado como mod. Adicione a pasta do próprio mod.",
    "There is already a mod named %@. Remove it first to add this one.": "Já existe um mod chamado %@. Remova-o antes para adicionar este.",
    "Not enough free space: %@ MB needed, %@ MB free.": "Não há espaço livre suficiente: são necessários %@ MB, há %@ MB livres.",
    "Not enough free space: %@ needed, %@ free.": "Não há espaço livre suficiente: são necessários %@, há %@ livres.",
    "%@ holds no files.": "%@ não contém arquivos.",
    "it has an entry that would be written outside the mod folder (%@)": "tem uma entrada que seria gravada fora da pasta do mod (%@)",
    "This archive can't be opened here: %@. Unpack it first, then add the unpacked folder.": "Este arquivo não pode ser aberto aqui: %@. Descompacte primeiro e depois adicione a pasta.",
    "The folder has a file with a name that cannot be copied: %@": "A pasta tem um arquivo com um nome que não pode ser copiado: %@",
    "The folder %@ is already there.": "A pasta %@ já existe.",
    "The chosen folder is not this game (%@).": "A pasta escolhida não é este jogo (%@).",
    "The copy failed (%@: %@).": "A cópia falhou (%@: %@).",
    "This device has no folder picker.": "Este aparelho não tem seletor de pastas.",
    "The folder could not be read (its provider gave no listing).": "Não foi possível ler a pasta (o provedor não forneceu a lista de arquivos).",
    "The file %@ could not be opened.": "Não foi possível abrir o arquivo %@.",
    "it is empty": "está vazia",
    "no System/%@": "falta System/%@",
    "no System/%@; %@": "falta System/%@; %@",
    "it has System/%@: it is the third game": "tem System/%@: é o terceiro jogo",
    "the directory does not exist": "a pasta não existe",
    "no directory %@/": "falta a pasta %@/",
    "the app is not allowed to read it": "o app não tem permissão para lê-la",
    "The folder %@ in %@ is not this game (%@).": "A pasta %@ em %@ não é este jogo (%@).",
    "Choose the folder of your installed PC game (the one with System and Maps inside). It is copied into the app.": "Escolha a pasta do seu jogo de PC instalado (a que tem System e Maps). Ela é copiada para o app.",
    "Copy your installed PC game folder into %@ and name it %@.": "Copie a pasta do seu jogo de PC instalado para %@ e dê a ela o nome %@.",
    "HPEngineData/Default.ini is not writable": "Não é possível gravar em HPEngineData/Default.ini",
    "Fonts: %@": "Fontes: %@",
    "HPEngine %@ is available": "HPEngine %@ está disponível", "Downloading Launcher %@…": "Baixando o inicializador %@…", "What's new": "Novidades",
    "Update": "Atualizar", "Quit the game first": "Feche o jogo primeiro", "Open log": "Abrir registro", "Dismiss": "Fechar", "Selected": "Selecionado",
    // game pages
    "Harry Potter": "Harry Potter", "Harry Potter and the Sorcerer's Stone": "Harry Potter e a Pedra Filosofal",
    "Harry Potter and the Philosopher's Stone": "Harry Potter e a Pedra Filosofal",
    "Harry Potter and the Chamber of Secrets": "Harry Potter e a Câmara Secreta",
    "Harry Potter and the Prisoner of Azkaban": "Harry Potter e o Prisioneiro de Azkaban",
    "Ready to play": "Pronto para jogar", "Playing": "Jogando", "Playing…": "Jogando…", "Play": "Jogar", "New Game": "Novo jogo", "Load Game": "Carregar jogo",
    "Loading Game": "Carregar jogo", "Start a NEW game by clicking on the slot you wish to use.": "Para começar um NOVO jogo, clique no espaço que deseja usar.", "Load a game by clicking on a previously used slot.": "Para carregar um jogo, clique em um espaço já usado.", "Empty": "Vazio", "Used": "Usado", "Are you sure you want to replace this game?": "Tem certeza de que deseja substituir este jogo?", "Replace Game": "Substituir jogo", "Yes": "Sim", "No": "Não", "Not installed": "Não instalado",
    "One language in this edition": "Um só idioma nesta edição", "Not for this game": "Não para este jogo",
    "Not in this build": "Não incluído nesta versão",
    "Language": "Idioma do jogo", "Game default": "Padrão do jogo", "Mods": "Mods", "None": "Nenhum", "%@ of %@ on": "%@ de %@ ativados", "Notes": "Observações",
    "Start map": "Mapa inicial", "Game (normal start)": "Jogo (início normal)", "Unavailable (%@)": "Indisponível (%@)",
    // Windows/Linux-only buttons (one table for both launchers)
    "Choose folder…": "Escolher pasta…", "Add Folder…": "Adicionar pasta…", "Add to Steam…": "Adicionar à Steam…",
    // setup
    "Set up once from your own copy of the game. Nothing of the game is included.": "Instale o jogo uma vez a partir da sua própria cópia. Nenhum arquivo do jogo está incluído.",
    "Installing…": "Instalando…", "Install Again": "Reinstalar", "Install": "Instalar", "Add more…": "Adicionar mais…", "Clear": "Limpar",
    "Choose…": "Escolher…", "You can close the window: the copy resumes next time.": "Você pode fechar a janela: a cópia continua na próxima vez.",
    "Install to": "Instalar em", "Install location…": "Escolher pasta…", "Drop your copy of the game here": "Arraste sua cópia do jogo para cá",
    "Installed game folder, game CD, disc image (.iso, .bin/.cue, .mdf), installer (Setup.exe) or .zip": "Pasta do jogo instalado, CD do jogo, imagem de disco (.iso, .bin/.cue, .mdf), instalador (Setup.exe) ou .zip",
    "Looking for the game": "Procurando o jogo", "Unpacking": "Descompactando", "Checking the game files": "Verificando os arquivos do jogo", "Copying game data": "Copiando os dados do jogo",
    "Game language": "Idioma do jogo", "This disc has the game in several languages. Which one should be installed?": "Este disco tem o jogo em vários idiomas. Qual deve ser instalado?",
    "Cancel": "Cancelar", "The setup stopped unexpectedly (code %@).": "A instalação parou inesperadamente (código %@).",
    "The installed game folder, the game CD or its image (.iso, .bin/.cue, .mdf), its installer, or a .zip of the game": "A pasta do jogo instalado, o CD do jogo ou sua imagem (.iso, .bin/.cue, .mdf), seu instalador ou um .zip do jogo",
    "Where to install the game (an empty folder)": "Onde instalar o jogo (uma pasta vazia)",
    "Could not save the install location: %@": "Não foi possível salvar o local de instalação: %@",
    "Move HPEngine Launcher to the Applications folder, open it from there and try again.": "Mova o HPEngine Launcher para a pasta Aplicativos, abra-o de lá e tente novamente.",
    // mods
    "Add Mod…": "Adicionar mod…", "Open Mods Folder": "Abrir pasta de mods", "Refresh": "Atualizar", "folder missing": "pasta ausente",
    "runs scripts": "executa scripts", "Its Lua scripts do not run on phones": "Os scripts Lua dele não funcionam em celulares", "%@ is made for %@, not for this game": "%@ foi feito para %@, não para este jogo",
    "Move %@ up": "Mover %@ para cima", "Move %@ down": "Mover %@ para baixo", "Remove %@": "Remover %@",
    "Enabled mods apply in number order: a higher number wins": "Os mods ativados são aplicados em ordem numérica: o número maior prevalece",
    "No mods yet. Drop a mod's folder or archive (.zip, .7z, .rar) here, or use Add Mod; it shows up here to switch on and off.": "Ainda não há mods. Arraste para cá a pasta ou o arquivo compactado de um mod (.zip, .7z, .rar) ou use Adicionar mod; ele aparece aqui para ser ativado e desativado.",
    "Remove mod?": "Remover o mod?", "Remove the mod %@? Its folder is moved to the Trash.": "Remover o mod %@? A pasta dele será movida para a Lixeira.",
    "Remove the mod %@? Its folder is moved to the Recycle Bin.": "Remover o mod %@? A pasta dele será movida para a Lixeira.", "Remove the mod %@? Its folder is deleted permanently.": "Remover o mod %@? A pasta dele será excluída permanentemente.",
    "A mod's folder, or its archive (.zip, .7z, .rar)": "A pasta de um mod ou o arquivo compactado dele (.zip, .7z, .rar)",
    "Could not add the mod: %@": "Não foi possível adicionar o mod: %@", "Could not add the mod: the setup stopped unexpectedly.": "Não foi possível adicionar o mod: a instalação parou inesperadamente.",
    "Could not remove the mod: %@": "Não foi possível remover o mod: %@", "Could not save the mod list: %@": "Não foi possível salvar a lista de mods: %@",
    // settings
    "Files": "Arquivos", "Launcher": "Inicializador", "Reset and remove": "Redefinir e remover", "Launcher language": "Idioma do inicializador", "System": "Idioma do sistema",
    "Open Saved Games Folder": "Abrir pasta de jogos salvos", "Open Logs Folder": "Abrir pasta de registros",
    "Install Again from Other Files…": "Reinstalar a partir de outros arquivos…", "Change Game Folder…": "Alterar pasta do jogo…",
    "Reset Settings…": "Redefinir configurações…", "Reset Gamepad Bindings…": "Redefinir botões do controle…", "Remove Game…": "Remover jogo…",
    "Saved games": "Jogos salvos", "Export saves…": "Exportar jogos salvos…", "Import saves…": "Importar jogos salvos…", "No saved games yet": "Nenhum jogo salvo ainda", "Export puts this game's saved games into one .zip file. Import brings them back, or brings saves from HPEngine on a computer.": "A exportação reúne os jogos salvos deste jogo em um arquivo .zip. A importação os traz de volta ou traz jogos salvos do HPEngine em um computador.", "Saved games exported.": "Jogos salvos exportados.", "Saved games imported.": "Jogos salvos importados.", "This file has no saved games of this game.": "Este arquivo não tem jogos salvos deste jogo.", "This file was refused. Nothing was changed.": "Este arquivo foi recusado. Nada foi alterado.", "The saved games could not be exported: %@": "Não foi possível exportar os jogos salvos: %@", "The saved games could not be imported: %@": "Não foi possível importar os jogos salvos: %@", "Replace saved games?": "Substituir os jogos salvos?", "Saved games on this device in the same places will be replaced.": "Os jogos salvos deste aparelho nos mesmos lugares serão substituídos.", "Replace": "Substituir",
    "Check for Updates": "Verificar atualizações", "About HPEngine Launcher": "Sobre o HPEngine Launcher",
    "Reset settings?": "Redefinir as configurações?", "Reset": "Redefinir", "Remove": "Remover",
    "Video, sound and control settings go back to the game's defaults. Saved games are kept. The old files are moved to HPEngineData/settings-backup.": "As configurações de vídeo, som e controles voltam ao padrão do jogo. Os jogos salvos são mantidos. Os arquivos antigos são movidos para HPEngineData/settings-backup.",
    "Reset gamepad bindings?": "Redefinir os botões do controle?",
    "The gamepad buttons and the left stick go back to their default actions. Keyboard and mouse bindings and all other settings are kept.": "Os botões do controle e o analógico esquerdo voltam às ações padrão. Os comandos de teclado e mouse e todas as outras configurações são mantidos.",
    "Remove game?": "Remover o jogo?",
    "HPEngine forgets the game folder %@. Its files are not touched; saved games and settings are kept.": "O HPEngine esquecerá a pasta do jogo %@. Os arquivos dela não são alterados; jogos salvos e configurações são mantidos.",
    "The installed game copy in %@ is moved to the Trash. Saved games, settings and mods are kept. Your own game files are not touched.": "A cópia instalada do jogo em %@ será movida para a Lixeira. Jogos salvos, configurações e mods são mantidos. Seus próprios arquivos do jogo não são alterados.",
    "Also delete saved games, settings and mods": "Excluir também jogos salvos, configurações e mods",
    "Could not remove the game: %@": "Não foi possível remover o jogo: %@",
    "Could not check for updates.": "Não foi possível verificar atualizações.", "HPEngine Launcher %@ is up to date.": "O HPEngine Launcher %@ está atualizado.",
    "HPEngine runs the Harry Potter PC games (2001-2004) from your own copies. No game files are included.": "O HPEngine roda os jogos de PC de Harry Potter (2001–2004) a partir das suas próprias cópias. Nenhum arquivo dos jogos está incluído.",
    "Could not change game language: %@": "Não foi possível alterar o idioma do jogo: %@", " and ": " e ",
    // the game languages' names (GameLanguage.cs Names) in the UI's language
    "English": "Inglês", "Finnish": "Finlandês", "Danish": "Dinamarquês", "Swedish": "Sueco", "Norwegian": "Norueguês", "French": "Francês",
    "German": "Alemão", "Italian": "Italiano", "Spanish": "Espanhol", "Russian": "Russo", "Polish": "Polonês", "Hungarian": "Húngaro",
    "Portuguese": "Português", "Portuguese (Brazil)": "Português (Brasil)", "Dutch": "Holandês", "Czech": "Tcheco",
    "Japanese": "Japonês", "Korean": "Coreano", "Thai": "Tailandês", "Chinese (Simplified)": "Chinês (simplificado)", "Chinese (Traditional)": "Chinês (tradicional)",
    "Installed Harry Potter and the Chamber of Secrets": "Jogo instalado “Harry Potter e a Câmara Secreta”",
    "Installed Harry Potter and the Prisoner of Azkaban": "Jogo instalado “Harry Potter e o Prisioneiro de Azkaban”",
    "Harry Potter 2 is not in this build.": "Harry Potter 2 não está incluído nesta versão.",
    // errors the launcher itself writes
    "The game stopped with an error (code %@).": "O jogo parou com um erro (código %@).",
    "The mod %@ is on, but its folder is gone. Turn off %@ or put its folder back into Mods.": "O mod %@ está ativado, mas a pasta dele sumiu. Desative %@ ou coloque a pasta de volta em Mods.",
    "The mods %@ are on, but their folders are gone. Turn off %@ or put their folders back into Mods.": "Os mods %@ estão ativados, mas as pastas deles sumiram. Desative %@ ou coloque as pastas de volta em Mods.",
    // the data folder and portable mode (issue #28)
    "Data Folder": "Pasta de dados",
    "Data folder": "Pasta de dados",
    "Default": "Padrão",
    "Custom": "Personalizada",
    "Portable": "Portátil",
    "Location": "Local",
    "Portable mode": "Modo portátil",
    "Games, saves and settings are kept in your user folder:": "Os jogos, os saves e as configurações ficam na sua pasta de usuário:",
    "Games, saves and settings are kept in the folder you chose:": "Os jogos, os saves e as configurações ficam na pasta que você escolheu:",
    "Games, saves and settings are kept next to the launcher:": "Os jogos, os saves e as configurações ficam ao lado do launcher:",
    "Open Data Folder": "Abrir a pasta de dados",
    "Change Folder…": "Alterar pasta…",
    "Use the Default Folder…": "Usar a pasta padrão…",
    "Keeps games, saves and settings in a folder next to the launcher, so HPEngine runs from a USB stick or an external drive.": "Mantém os jogos, os saves e as configurações em uma pasta ao lado do launcher, para que o HPEngine funcione a partir de um pendrive ou de um disco externo.",
    "Turn On Portable Mode…": "Ativar o modo portátil…",
    "Turn Off Portable Mode…": "Desativar o modo portátil…",
    "Where to keep games, saves and settings": "Onde manter os jogos, os saves e as configurações",
    "Move your data?": "Mover seus dados?",
    "From: %@\nTo: %@\nSize: %@\n\nMove copies everything, checks the copy, and only then removes the old files. Start Empty leaves your data where it is and starts fresh in the new folder. The launcher restarts afterwards.": "De: %@\nPara: %@\nTamanho: %@\n\nMover copia tudo, confere a cópia e só então remove os arquivos antigos. Começar vazia deixa seus dados onde estão e começa do zero na nova pasta. Depois o launcher reinicia.",
    "Move": "Mover",
    "Start Empty": "Começar vazia",
    "Use the data in this folder?": "Usar os dados desta pasta?",
    "%@ already holds HPEngine data. HPEngine will use it as it is. Your current data stays in %@. The launcher restarts afterwards.": "%@ já contém dados do HPEngine. O HPEngine vai usá-los como estão. Seus dados atuais ficam em %@. Depois o launcher reinicia.",
    "Use this folder?": "Usar esta pasta?",
    "HPEngine will keep games, saves and settings in %@. The launcher restarts afterwards.": "O HPEngine vai manter os jogos, os saves e as configurações em %@. Depois o launcher reinicia.",
    "Use This Folder": "Usar esta pasta",
    "Moving data": "Movendo os dados",
    "Copying… %@ of %@": "Copiando… %@ de %@",
    "Checking the copy… %@ of %@": "Conferindo a cópia… %@ de %@",
    "Removing the old copy…": "Removendo a cópia antiga…",
    "Not enough free space for %@: %@ needed, %@ free.": "Não há espaço livre suficiente para %@: são necessários %@, há %@ livres.",
    "HPEngine can't write to %@. Choose a folder you can change.": "O HPEngine não consegue gravar em %@. Escolha uma pasta que você possa alterar.",
    "%@ is inside a game folder. HPEngine keeps its data out of game folders. Choose another folder.": "%@ está dentro de uma pasta de jogo. O HPEngine não guarda seus dados em pastas de jogos. Escolha outra pasta.",
    "%@ is inside HPEngine's own program files, which an update replaces. Choose another folder.": "%@ está dentro dos arquivos de programa do HPEngine, que uma atualização substitui. Escolha outra pasta.",
    "%@ already has other files in it. Choose an empty folder.": "%@ já contém outros arquivos. Escolha uma pasta vazia.",
    "The new folder can't be inside the current data folder or contain it. Choose another folder.": "A nova pasta não pode estar dentro da pasta de dados atual nem contê-la. Escolha outra pasta.",
    "macOS is running HPEngine from a temporary place because it was opened straight from the download. In Finder, move HPEngine to another folder, open it from there, then turn on portable mode.": "O macOS está executando o HPEngine de um local temporário porque ele foi aberto direto do download. No Finder, mova o HPEngine para outra pasta, abra-o de lá e então ative o modo portátil.",
    "%@ can't hold the links your Mods folder uses. Your data was not moved.": "%@ não aceita os links que a sua pasta Mods usa. Seus dados não foram movidos.",
    "The move stopped: %@. Nothing was lost: your data is still in %@.": "A movimentação parou: %@. Nada foi perdido: seus dados continuam em %@.",
    "a copied file did not match its original": "um arquivo copiado não confere com o original",
    "Data moved": "Dados movidos",
    "A data move did not finish": "Uma movimentação de dados não terminou",
    "The move of your data to %@ was interrupted, and an unfinished copy (%@) was left there. Nothing was lost: HPEngine still uses %@.\n\nMove Again removes the unfinished copy and moves your data from the start. Remove Copy only removes the unfinished copy.": "A movimentação dos seus dados para %@ foi interrompida, e uma cópia incompleta (%@) ficou lá. Nada foi perdido: o HPEngine continua usando %@.\n\nMover de novo remove a cópia incompleta e move seus dados desde o início. Remover cópia apenas remove a cópia incompleta.",
    "Move Again": "Mover de novo",
    "Remove Copy": "Remover cópia",
    "%@ already holds HPEngine data, last changed %@. Your current data in %@ is newer (last changed %@). If you use this folder, you will see the older saves and settings; your current data stays where it is. The launcher restarts afterwards.": "%@ já contém dados do HPEngine, alterados pela última vez em %@. Seus dados atuais em %@ são mais recentes (última alteração: %@). Se você usar esta pasta, verá os saves e as configurações mais antigos; seus dados atuais ficam onde estão. Depois o launcher reinicia.",
    "Your data is now in %@. Some old files could not be removed from %@; you can delete them yourself.": "Seus dados agora estão em %@. Alguns arquivos antigos não puderam ser removidos de %@; você pode apagá-los.",
    "Data folder not found": "Pasta de dados não encontrada",
    "HPEngine keeps your games, saves and settings in %@, and that folder is not available. If it is on an external drive, connect the drive and choose Try Again.": "O HPEngine mantém seus jogos, saves e configurações em %@, e essa pasta não está disponível. Se ela estiver em um disco externo, conecte o disco e escolha Tentar de novo.",
    "Try Again": "Tentar de novo",
    "Locate Folder…": "Localizar pasta…",
    "HPEngine can't read %@, the file that names your data folder. Your data has not been touched. Choose Locate Folder… and pick the folder that has the file .hpengine-data in it.": "O HPEngine não consegue ler %@, o arquivo que indica sua pasta de dados. Seus dados não foram alterados. Escolha Localizar pasta… e selecione a pasta que contém o arquivo .hpengine-data.",
    "A game is running from %@. Quit the game, then try again.": "Há um jogo em execução a partir de %@. Feche o jogo e tente novamente.",
    "Use the default folder?": "Usar a pasta padrão?",
    "HPEngine will use %@. Nothing in the other folder is deleted; choose it again in Settings to go back to it.": "O HPEngine vai usar %@. Nada na outra pasta é apagado; escolha-a de novo nas Configurações para voltar a ela.",
    "Use Default Folder": "Usar a pasta padrão",
    "%@ is not an HPEngine data folder. Choose the folder that has the file .hpengine-data in it.": "%@ não é uma pasta de dados do HPEngine. Escolha a pasta que contém o arquivo .hpengine-data.",
    "Portable data can't be written": "Não é possível gravar os dados portáteis",
    "HPEngine is in portable mode but can't write to %@. Check that the drive is not write-protected, then choose Try Again.": "O HPEngine está em modo portátil, mas não consegue gravar em %@. Verifique se o disco não está protegido contra gravação e escolha Tentar de novo.",
    "Quit": "Sair",
  ]
  static let pl: [String: String] = [   // Polish
    // tabs, footer, banners
    "Harry Potter 1": "Harry Potter 1", "Harry Potter 2": "Harry Potter 2", "Harry Potter 3": "Harry Potter 3",
    "Settings": "Ustawienia", "Back": "Wstecz", "Select": "Wybierz", "Game": "Gra",
    // the phone start screen's touch-controls editor (hpengine/TouchEditor.cs)
    "Touch controls": "Sterowanie dotykowe", "On foot": "Pieszo", "On the broom": "Na miotle", "In flight": "W locie", "Flap": "Machnięcie", "Duel": "Pojedynek", "Lesson": "Lekcja", "Done": "Gotowe", "Movement": "Ruch",
    "Jump": "Skok", "Cast": "Zaklęcie", "Menu": "Menu", "Skip": "Pomiń", "Boost": "Przyspieszenie", "Brake": "Hamulec",
    "Size": "Rozmiar", "Opacity": "Krycie", "Position": "Położenie", "On foot: %@": "Pieszo: %@", "In place": "W miejscu", "Under the finger": "Pod palcem",
    "Camera speed": "Czułość kamery", "Hand": "Ręka", "Stick": "Drążek", "Right-handed": "Praworęczny", "Left-handed": "Leworęczny",
    "Pointer": "Wskaźnik", "Trackpad": "Gładzik",
    // the phone start screen's other entries and pages (hpengine/MobileShell*.cs)
    "Options": "Opcje", "This game": "Ta gra", "last run": "ostatnie uruchomienie", "Unpack it first, then add the folder or a .zip": "Najpierw rozpakuj, potem dodaj folder lub .zip",
    "Share log": "Udostępnij dziennik", "Play once first": "Najpierw zagraj", "About": "O programie",
    "Version %@": "Wersja %@", "Version %@ is out": "Jest wersja %@", "Release page": "Strona wydania",
    "Version %@ is up to date": "Wersja %@ jest aktualna", "Checking…": "Sprawdzanie…", "Source code": "Kod źródłowy",
    "All licences": "Wszystkie licencje", "Check for new versions automatically": "Automatycznie sprawdzaj nowe wersje", "HPEngine runs the Harry Potter PC games from your own copies. No game files are included.": "HPEngine uruchamia gry o Harrym Potterze na PC z twoich własnych kopii. Nie zawiera plików gry.",
    "Free software under the GNU GPL v3. It comes with no warranty.": "Wolne oprogramowanie na licencji GNU GPL v3. Bez żadnej gwarancji.", "swipe, stick or arrows to scroll": "przewijaj palcem, drążkiem lub strzałkami", "Add .zip…": "Dodaj .zip…",
    "No mods yet.": "Nie ma jeszcze modów.", "Add a mod's .zip or folder, or copy the mod's folder into": "Dodaj plik .zip lub folder moda albo skopiuj folder moda do", "Add a mod's .zip or folder.": "Dodaj plik .zip lub folder moda.",
    "Unpack .7z and .rar first. A mod's installer (.exe) is never run.": "Pliki .7z i .rar najpierw rozpakuj. Instalator moda (.exe) nigdy nie jest uruchamiany.", "Mods are experimental: a mod may not work.": "Mody są eksperymentalne: mod może nie działać.", "Adding %@": "Dodawanie %@",
    "1 file of %@ is not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "1 plik moda %@ nie leży w folderze gry (System, Maps, ...): rozpakuj mod tak, aby te foldery były bezpośrednio w Mods/%@",
    "%@ files of %@ are not in a game folder (System, Maps, ...): unpack the mod so these folders are directly inside Mods/%@": "Pliki poza folderami gry (System, Maps, ...): %@, mod %@. Rozpakuj mod tak, aby te foldery były bezpośrednio w Mods/%@",
    "%@ and %@ both have %@: the game uses %@'s (later in the order)": "%@ i %@ mają ten sam plik %@: gra używa wersji z %@ (dalej w kolejności)",
    "%@ and 1 more file": "%@ i jeszcze 1 plik",
    "%@ and %@ more files": "%@ i jeszcze plików: %@",
    "Slot %@ was saved with other mods: loading it may restart its level with the progress you had when you entered it.": "Zapis %@ powstał z innymi modami: po wczytaniu poziom może zacząć się od nowa z postępem, który miałeś przy wejściu do niego.",
    "Slots %@ were saved with other mods: loading them may restart their level with the progress you had when you entered it.": "Zapisy %@ powstały z innymi modami: po wczytaniu poziom może zacząć się od nowa z postępem, który miałeś przy wejściu do niego.",
    "Slot %@ was saved by an older version: it does not load while mods are on.": "Zapis %@ powstał w starszej wersji: nie wczyta się, gdy mody są włączone.",
    "Slots %@ were saved by an older version: they do not load while mods are on.": "Zapisy %@ powstały w starszej wersji: nie wczytają się, gdy mody są włączone.",
    "%@ was made for a newer HP2 engine and does not run in HPEngine": "%@ powstał dla nowszego silnika HP2 i nie działa w HPEngine",
    "%@ was made for a newer HP2 engine and does not run in HPEngine. Turn it off in Mods.": "%@ powstał dla nowszego silnika HP2 i nie działa w HPEngine. Wyłącz go w sekcji Mody.",
    "Could not change the mods: %@": "Nie udało się zmienić modów: %@",
    "Could not read %@: %@": "Nie udało się odczytać %@: %@",
    "There is no file or folder %@.": "Nie ma pliku ani folderu %@.",
    "%@ is not a mod folder, a game package or a .zip, .7z or .rar archive. HPEngine never runs a mod's installer: unpack the mod first, then add its folder.": "%@ to nie folder moda, pakiet gry ani archiwum .zip, .7z czy .rar. HPEngine nigdy nie uruchamia instalatora moda: najpierw rozpakuj mod, potem dodaj jego folder.",
    "%@ contains the game install, so it can't be added as a mod. Add the mod's own folder instead.": "%@ zawiera instalację gry, więc nie można go dodać jako moda. Dodaj folder samego moda.",
    "There is already a mod named %@. Remove it first to add this one.": "Jest już mod o nazwie %@. Najpierw go usuń, aby dodać ten.",
    "Not enough free space: %@ MB needed, %@ MB free.": "Za mało wolnego miejsca: potrzeba %@ MB, wolne %@ MB.",
    "Not enough free space: %@ needed, %@ free.": "Za mało wolnego miejsca: potrzeba %@, wolne %@.",
    "%@ holds no files.": "%@ nie zawiera plików.",
    "it has an entry that would be written outside the mod folder (%@)": "zawiera wpis, który zostałby zapisany poza folderem moda (%@)",
    "This archive can't be opened here: %@. Unpack it first, then add the unpacked folder.": "Tego archiwum nie można tu otworzyć: %@. Najpierw je rozpakuj, potem dodaj rozpakowany folder.",
    "The folder has a file with a name that cannot be copied: %@": "W folderze jest plik o nazwie, której nie można skopiować: %@",
    "The folder %@ is already there.": "Folder %@ już istnieje.",
    "The chosen folder is not this game (%@).": "Wybrany folder to nie ta gra (%@).",
    "The copy failed (%@: %@).": "Kopiowanie się nie powiodło (%@: %@).",
    "This device has no folder picker.": "To urządzenie nie ma okna wyboru folderu.",
    "The folder could not be read (its provider gave no listing).": "Nie udało się odczytać folderu (jego dostawca nie podał listy plików).",
    "The file %@ could not be opened.": "Nie udało się otworzyć pliku %@.",
    "it is empty": "jest pusty",
    "no System/%@": "brak pliku System/%@",
    "no System/%@; %@": "brak pliku System/%@; %@",
    "it has System/%@: it is the third game": "zawiera System/%@: to trzecia gra",
    "the directory does not exist": "folder nie istnieje",
    "no directory %@/": "brak folderu %@/",
    "the app is not allowed to read it": "aplikacja nie ma prawa go odczytać",
    "The folder %@ in %@ is not this game (%@).": "Folder %@ w %@ to nie ta gra (%@).",
    "Choose the folder of your installed PC game (the one with System and Maps inside). It is copied into the app.": "Wybierz folder zainstalowanej gry na PC (ten z System i Maps w środku). Zostanie skopiowany do aplikacji.",
    "Copy your installed PC game folder into %@ and name it %@.": "Skopiuj folder zainstalowanej gry na PC do %@ i nazwij go %@.",
    "HPEngineData/Default.ini is not writable": "Nie można zapisać HPEngineData/Default.ini",
    "Fonts: %@": "Czcionki: %@",
    "HPEngine %@ is available": "Dostępna jest wersja HPEngine %@", "Downloading Launcher %@…": "Pobieranie launchera %@…", "What's new": "Co nowego",
    "Update": "Aktualizuj", "Quit the game first": "Najpierw zamknij grę", "Open log": "Otwórz dziennik", "Dismiss": "Zamknij", "Selected": "Wybrano",
    // game pages
    "Harry Potter": "Harry Potter", "Harry Potter and the Sorcerer's Stone": "Harry Potter i Kamień Filozoficzny",
    "Harry Potter and the Philosopher's Stone": "Harry Potter i Kamień Filozoficzny",
    "Harry Potter and the Chamber of Secrets": "Harry Potter i Komnata Tajemnic",
    "Harry Potter and the Prisoner of Azkaban": "Harry Potter i więzień Azkabanu",
    "Ready to play": "Gotowe do gry", "Playing": "Trwa gra", "Playing…": "Trwa gra…", "Play": "Graj", "New Game": "Nowa gra", "Load Game": "Wczytaj grę",
    "Loading Game": "Wczytaj grę", "Start a NEW game by clicking on the slot you wish to use.": "Aby rozpocząć NOWĄ grę, kliknij miejsce zapisu, którego chcesz użyć.", "Load a game by clicking on a previously used slot.": "Aby wczytać grę, kliknij zajęte miejsce zapisu.", "Empty": "Puste", "Used": "Zajęte", "Are you sure you want to replace this game?": "Czy na pewno chcesz zastąpić tę grę?", "Replace Game": "Zastąp grę", "Yes": "Tak", "No": "Nie", "Not installed": "Nie zainstalowano",
    "One language in this edition": "Jeden język w tym wydaniu", "Not for this game": "Nie dla tej gry",
    "Not in this build": "Brak w tej wersji",
    "Language": "Język gry", "Game default": "Domyślny w grze", "Mods": "Mody", "None": "Brak", "%@ of %@ on": "włączono %@ z %@", "Notes": "Uwagi",
    "Start map": "Mapa startowa", "Game (normal start)": "Gra (zwykły start)", "Unavailable (%@)": "Niedostępne (%@)",
    // Windows/Linux-only buttons (one table for both launchers)
    "Choose folder…": "Wybierz folder…", "Add Folder…": "Dodaj folder…", "Add to Steam…": "Dodaj do Steam…",
    // setup
    "Set up once from your own copy of the game. Nothing of the game is included.": "Zainstaluj grę raz z własnej kopii. Żadne pliki gry nie są dołączone.",
    "Installing…": "Instalowanie…", "Install Again": "Zainstaluj ponownie", "Install": "Zainstaluj", "Add more…": "Dodaj więcej…", "Clear": "Wyczyść",
    "Choose…": "Wybierz…", "You can close the window: the copy resumes next time.": "Możesz zamknąć okno: kopiowanie zostanie wznowione następnym razem.",
    "Install to": "Zainstaluj w", "Install location…": "Wybierz folder…", "Drop your copy of the game here": "Upuść tutaj swoją kopię gry",
    "Installed game folder, game CD, disc image (.iso, .bin/.cue, .mdf), installer (Setup.exe) or .zip": "Folder zainstalowanej gry, płyta CD z grą, obraz płyty (.iso, .bin/.cue, .mdf), instalator (Setup.exe) lub .zip",
    "Looking for the game": "Szukanie gry", "Unpacking": "Rozpakowywanie", "Checking the game files": "Sprawdzanie plików gry", "Copying game data": "Kopiowanie danych gry",
    "Game language": "Język gry", "This disc has the game in several languages. Which one should be installed?": "Ta płyta zawiera grę w kilku językach. Który zainstalować?",
    "Cancel": "Anuluj", "The setup stopped unexpectedly (code %@).": "Instalacja nieoczekiwanie się przerwała (kod %@).",
    "The installed game folder, the game CD or its image (.iso, .bin/.cue, .mdf), its installer, or a .zip of the game": "Folder zainstalowanej gry, płyta CD z grą lub jej obraz (.iso, .bin/.cue, .mdf), jej instalator albo archiwum .zip z grą",
    "Where to install the game (an empty folder)": "Gdzie zainstalować grę (pusty folder)",
    "Could not save the install location: %@": "Nie udało się zapisać miejsca instalacji: %@",
    "Move HPEngine Launcher to the Applications folder, open it from there and try again.": "Przenieś HPEngine Launcher do folderu Programy, otwórz go stamtąd i spróbuj ponownie.",
    // mods
    "Add Mod…": "Dodaj mod…", "Open Mods Folder": "Otwórz folder modów", "Refresh": "Odśwież", "folder missing": "brak folderu",
    "runs scripts": "uruchamia skrypty", "Its Lua scripts do not run on phones": "Jego skrypty Lua nie działają na telefonach", "%@ is made for %@, not for this game": "%@ jest przeznaczony dla %@, a nie dla tej gry",
    "Move %@ up": "Przesuń %@ w górę", "Move %@ down": "Przesuń %@ w dół", "Remove %@": "Usuń %@",
    "Enabled mods apply in number order: a higher number wins": "Włączone mody działają w kolejności numerów: wygrywa wyższy numer",
    "No mods yet. Drop a mod's folder or archive (.zip, .7z, .rar) here, or use Add Mod; it shows up here to switch on and off.": "Nie ma jeszcze modów. Upuść tutaj folder lub archiwum moda (.zip, .7z, .rar) albo użyj przycisku Dodaj mod; pojawi się tutaj do włączania i wyłączania.",
    "Remove mod?": "Usunąć mod?", "Remove the mod %@? Its folder is moved to the Trash.": "Usunąć mod %@? Jego folder zostanie przeniesiony do Kosza.",
    "Remove the mod %@? Its folder is moved to the Recycle Bin.": "Usunąć mod %@? Jego folder zostanie przeniesiony do Kosza.", "Remove the mod %@? Its folder is deleted permanently.": "Usunąć mod %@? Jego folder zostanie trwale usunięty.",
    "A mod's folder, or its archive (.zip, .7z, .rar)": "Folder moda lub jego archiwum (.zip, .7z, .rar)",
    "Could not add the mod: %@": "Nie udało się dodać moda: %@", "Could not add the mod: the setup stopped unexpectedly.": "Nie udało się dodać moda: instalacja nieoczekiwanie się przerwała.",
    "Could not remove the mod: %@": "Nie udało się usunąć moda: %@", "Could not save the mod list: %@": "Nie udało się zapisać listy modów: %@",
    // settings
    "Files": "Pliki", "Launcher": "Launcher", "Reset and remove": "Resetowanie i usuwanie", "Launcher language": "Język launchera", "System": "Język systemu",
    "Open Saved Games Folder": "Otwórz folder zapisów", "Open Logs Folder": "Otwórz folder dzienników",
    "Install Again from Other Files…": "Zainstaluj ponownie z innych plików…", "Change Game Folder…": "Zmień folder gry…",
    "Reset Settings…": "Resetuj ustawienia…", "Reset Gamepad Bindings…": "Resetuj przypisania pada…", "Remove Game…": "Usuń grę…",
    "Saved games": "Zapisy gry", "Export saves…": "Eksportuj zapisy…", "Import saves…": "Importuj zapisy…", "No saved games yet": "Nie ma jeszcze zapisów", "Export puts this game's saved games into one .zip file. Import brings them back, or brings saves from HPEngine on a computer.": "Eksport zapisuje stany tej gry w jednym pliku .zip. Import przywraca je albo przenosi zapisy z HPEngine na komputerze.", "Saved games exported.": "Zapisy wyeksportowane.", "Saved games imported.": "Zapisy zaimportowane.", "This file has no saved games of this game.": "W tym pliku nie ma zapisów tej gry.", "This file was refused. Nothing was changed.": "Ten plik został odrzucony. Nic nie zmieniono.", "The saved games could not be exported: %@": "Nie udało się wyeksportować zapisów: %@", "The saved games could not be imported: %@": "Nie udało się zaimportować zapisów: %@", "Replace saved games?": "Zastąpić zapisy?", "Saved games on this device in the same places will be replaced.": "Zapisy na tym urządzeniu w tych samych miejscach zostaną zastąpione.", "Replace": "Zastąp",
    "Check for Updates": "Sprawdź aktualizacje", "About HPEngine Launcher": "O programie HPEngine Launcher",
    "Reset settings?": "Zresetować ustawienia?", "Reset": "Resetuj", "Remove": "Usuń",
    "Video, sound and control settings go back to the game's defaults. Saved games are kept. The old files are moved to HPEngineData/settings-backup.": "Ustawienia obrazu, dźwięku i sterowania wrócą do domyślnych ustawień gry. Zapisy gry zostaną zachowane. Stare pliki zostaną przeniesione do HPEngineData/settings-backup.",
    "Reset gamepad bindings?": "Zresetować przypisania pada?",
    "The gamepad buttons and the left stick go back to their default actions. Keyboard and mouse bindings and all other settings are kept.": "Przyciski pada i lewa gałka wrócą do domyślnych akcji. Przypisania klawiatury i myszy oraz wszystkie pozostałe ustawienia zostaną zachowane.",
    "Remove game?": "Usunąć grę?",
    "HPEngine forgets the game folder %@. Its files are not touched; saved games and settings are kept.": "HPEngine zapomni folder gry %@. Jego pliki pozostaną nietknięte; zapisy gry i ustawienia zostaną zachowane.",
    "The installed game copy in %@ is moved to the Trash. Saved games, settings and mods are kept. Your own game files are not touched.": "Zainstalowana kopia gry w %@ zostanie przeniesiona do Kosza. Zapisy gry, ustawienia i mody zostaną zachowane. Twoje własne pliki gry pozostaną nietknięte.",
    "Also delete saved games, settings and mods": "Usuń też zapisy gry, ustawienia i mody",
    "Could not remove the game: %@": "Nie udało się usunąć gry: %@",
    "Could not check for updates.": "Nie udało się sprawdzić aktualizacji.", "HPEngine Launcher %@ is up to date.": "HPEngine Launcher %@ jest aktualny.",
    "HPEngine runs the Harry Potter PC games (2001-2004) from your own copies. No game files are included.": "HPEngine uruchamia gry komputerowe o Harrym Potterze (2001–2004) z Twoich własnych kopii. Żadne pliki gier nie są dołączone.",
    "Could not change game language: %@": "Nie udało się zmienić języka gry: %@", " and ": " i ",
    // the game languages' names (GameLanguage.cs Names) in the UI's language
    "English": "Angielski", "Finnish": "Fiński", "Danish": "Duński", "Swedish": "Szwedzki", "Norwegian": "Norweski", "French": "Francuski",
    "German": "Niemiecki", "Italian": "Włoski", "Spanish": "Hiszpański", "Russian": "Rosyjski", "Polish": "Polski", "Hungarian": "Węgierski",
    "Portuguese": "Portugalski", "Portuguese (Brazil)": "Portugalski (Brazylia)", "Dutch": "Niderlandzki", "Czech": "Czeski",
    "Japanese": "Japoński", "Korean": "Koreański", "Thai": "Tajski", "Chinese (Simplified)": "Chiński (uproszczony)", "Chinese (Traditional)": "Chiński (tradycyjny)",
    "Installed Harry Potter and the Chamber of Secrets": "Zainstalowana gra „Harry Potter i Komnata Tajemnic”",
    "Installed Harry Potter and the Prisoner of Azkaban": "Zainstalowana gra „Harry Potter i więzień Azkabanu”",
    "Harry Potter 2 is not in this build.": "Gry Harry Potter 2 nie ma w tej wersji.",
    // errors the launcher itself writes
    "The game stopped with an error (code %@).": "Gra zatrzymała się z błędem (kod %@).",
    "The mod %@ is on, but its folder is gone. Turn off %@ or put its folder back into Mods.": "Mod %@ jest włączony, ale jego folderu nie ma. Wyłącz %@ albo przywróć jego folder do Mods.",
    "The mods %@ are on, but their folders are gone. Turn off %@ or put their folders back into Mods.": "Mody %@ są włączone, ale ich folderów nie ma. Wyłącz %@ albo przywróć ich foldery do Mods.",
    // the data folder and portable mode (issue #28)
    "Data Folder": "Folder danych",
    "Data folder": "Folder danych",
    "Default": "Domyślny",
    "Custom": "Własny",
    "Portable": "Przenośny",
    "Location": "Lokalizacja",
    "Portable mode": "Tryb przenośny",
    "Games, saves and settings are kept in your user folder:": "Gry, zapisy i ustawienia są przechowywane w folderze użytkownika:",
    "Games, saves and settings are kept in the folder you chose:": "Gry, zapisy i ustawienia są przechowywane w wybranym przez ciebie folderze:",
    "Games, saves and settings are kept next to the launcher:": "Gry, zapisy i ustawienia są przechowywane obok launchera:",
    "Open Data Folder": "Otwórz folder danych",
    "Change Folder…": "Zmień folder…",
    "Use the Default Folder…": "Użyj folderu domyślnego…",
    "Keeps games, saves and settings in a folder next to the launcher, so HPEngine runs from a USB stick or an external drive.": "Przechowuje gry, zapisy i ustawienia w folderze obok launchera, dzięki czemu HPEngine działa z pendrive'a lub dysku zewnętrznego.",
    "Turn On Portable Mode…": "Włącz tryb przenośny…",
    "Turn Off Portable Mode…": "Wyłącz tryb przenośny…",
    "Where to keep games, saves and settings": "Gdzie przechowywać gry, zapisy i ustawienia",
    "Move your data?": "Przenieść dane?",
    "From: %@\nTo: %@\nSize: %@\n\nMove copies everything, checks the copy, and only then removes the old files. Start Empty leaves your data where it is and starts fresh in the new folder. The launcher restarts afterwards.": "Z: %@\nDo: %@\nRozmiar: %@\n\n„Przenieś” kopiuje wszystko, sprawdza kopię i dopiero potem usuwa stare pliki. „Zacznij od pustego” zostawia dane tam, gdzie są, i zaczyna od zera w nowym folderze. Potem launcher uruchomi się ponownie.",
    "Move": "Przenieś",
    "Start Empty": "Zacznij od pustego",
    "Use the data in this folder?": "Użyć danych z tego folderu?",
    "%@ already holds HPEngine data. HPEngine will use it as it is. Your current data stays in %@. The launcher restarts afterwards.": "%@ zawiera już dane HPEngine. HPEngine użyje ich bez zmian. Obecne dane zostaną w %@. Potem launcher uruchomi się ponownie.",
    "Use this folder?": "Użyć tego folderu?",
    "HPEngine will keep games, saves and settings in %@. The launcher restarts afterwards.": "HPEngine będzie przechowywać gry, zapisy i ustawienia w %@. Potem launcher uruchomi się ponownie.",
    "Use This Folder": "Użyj tego folderu",
    "Moving data": "Przenoszenie danych",
    "Copying… %@ of %@": "Kopiowanie… %@ z %@",
    "Checking the copy… %@ of %@": "Sprawdzanie kopii… %@ z %@",
    "Removing the old copy…": "Usuwanie starej kopii…",
    "Not enough free space for %@: %@ needed, %@ free.": "Za mało wolnego miejsca dla %@: potrzeba %@, wolne %@.",
    "HPEngine can't write to %@. Choose a folder you can change.": "HPEngine nie może zapisywać w %@. Wybierz folder, który możesz zmieniać.",
    "%@ is inside a game folder. HPEngine keeps its data out of game folders. Choose another folder.": "%@ znajduje się w folderze gry. HPEngine nie przechowuje swoich danych w folderach gier. Wybierz inny folder.",
    "%@ is inside HPEngine's own program files, which an update replaces. Choose another folder.": "%@ znajduje się w plikach programu HPEngine, które zastępuje aktualizacja. Wybierz inny folder.",
    "%@ already has other files in it. Choose an empty folder.": "%@ zawiera już inne pliki. Wybierz pusty folder.",
    "The new folder can't be inside the current data folder or contain it. Choose another folder.": "Nowy folder nie może znajdować się w obecnym folderze danych ani go zawierać. Wybierz inny folder.",
    "macOS is running HPEngine from a temporary place because it was opened straight from the download. In Finder, move HPEngine to another folder, open it from there, then turn on portable mode.": "macOS uruchamia HPEngine z tymczasowego miejsca, ponieważ został otwarty prosto z pobranego pliku. W Finderze przenieś HPEngine do innego folderu, otwórz go stamtąd, a potem włącz tryb przenośny.",
    "%@ can't hold the links your Mods folder uses. Your data was not moved.": "%@ nie obsługuje dowiązań używanych w folderze Mods. Dane nie zostały przeniesione.",
    "The move stopped: %@. Nothing was lost: your data is still in %@.": "Przenoszenie zostało przerwane: %@. Nic nie zginęło: dane nadal są w %@.",
    "a copied file did not match its original": "skopiowany plik różni się od oryginału",
    "Data moved": "Dane przeniesione",
    "A data move did not finish": "Przenoszenie danych nie zostało ukończone",
    "The move of your data to %@ was interrupted, and an unfinished copy (%@) was left there. Nothing was lost: HPEngine still uses %@.\n\nMove Again removes the unfinished copy and moves your data from the start. Remove Copy only removes the unfinished copy.": "Przenoszenie danych do %@ zostało przerwane i została tam niedokończona kopia (%@). Nic nie zginęło: HPEngine nadal używa %@.\n\n„Przenieś ponownie” usuwa niedokończoną kopię i przenosi dane od początku. „Usuń kopię” tylko usuwa niedokończoną kopię.",
    "Move Again": "Przenieś ponownie",
    "Remove Copy": "Usuń kopię",
    "%@ already holds HPEngine data, last changed %@. Your current data in %@ is newer (last changed %@). If you use this folder, you will see the older saves and settings; your current data stays where it is. The launcher restarts afterwards.": "%@ zawiera już dane HPEngine, ostatnio zmienione: %@. Obecne dane w %@ są nowsze (ostatnia zmiana: %@). Jeśli użyjesz tego folderu, zobaczysz starsze zapisy i ustawienia; obecne dane zostaną tam, gdzie są. Potem launcher uruchomi się ponownie.",
    "Your data is now in %@. Some old files could not be removed from %@; you can delete them yourself.": "Dane są teraz w %@. Niektórych starych plików nie udało się usunąć z %@; możesz usunąć je samodzielnie.",
    "Data folder not found": "Nie znaleziono folderu danych",
    "HPEngine keeps your games, saves and settings in %@, and that folder is not available. If it is on an external drive, connect the drive and choose Try Again.": "HPEngine przechowuje gry, zapisy i ustawienia w %@, a ten folder jest niedostępny. Jeśli znajduje się na dysku zewnętrznym, podłącz dysk i wybierz Spróbuj ponownie.",
    "Try Again": "Spróbuj ponownie",
    "Locate Folder…": "Wskaż folder…",
    "HPEngine can't read %@, the file that names your data folder. Your data has not been touched. Choose Locate Folder… and pick the folder that has the file .hpengine-data in it.": "HPEngine nie może odczytać %@ — pliku, który wskazuje folder danych. Twoje dane nie zostały naruszone. Wybierz „Wskaż folder…” i wskaż folder zawierający plik .hpengine-data.",
    "A game is running from %@. Quit the game, then try again.": "Z folderu %@ uruchomiona jest gra. Zamknij grę i spróbuj ponownie.",
    "Use the default folder?": "Użyć folderu domyślnego?",
    "HPEngine will use %@. Nothing in the other folder is deleted; choose it again in Settings to go back to it.": "HPEngine użyje %@. W drugim folderze nic nie jest usuwane; wybierz go ponownie w Ustawieniach, aby do niego wrócić.",
    "Use Default Folder": "Użyj domyślnego",
    "%@ is not an HPEngine data folder. Choose the folder that has the file .hpengine-data in it.": "%@ nie jest folderem danych HPEngine. Wybierz folder zawierający plik .hpengine-data.",
    "Portable data can't be written": "Nie można zapisać danych przenośnych",
    "HPEngine is in portable mode but can't write to %@. Check that the drive is not write-protected, then choose Try Again.": "HPEngine działa w trybie przenośnym, ale nie może zapisywać w %@. Sprawdź, czy dysk nie jest chroniony przed zapisem, a potem wybierz Spróbuj ponownie.",
    "Quit": "Zakończ",
  ]
}
// The UI text of an English string (Tr.t), with %@ arguments.
func tr(_ s: String, _ args: String...) -> String {
  var out = Tr.t(s)
  for a in args { if let r = out.range(of: "%@") { out.replaceSubrange(r, with: a) } }
  return out
}

// ── The game shot behind the page (DECISIONS 2026-12-17 "a random game shot per tab", 2026-12-30 no frame): each tab's set
// (launcher/shots/wide, made by make_shots.py from public/images), one picked at random when the launcher opens and on every
// switch to the tab, never the one it showed last when the set has another; no timed slideshow. MIRROR of launcher/Desktop
// Logic.cs Shots (launcher/test_update.sh compares --shots).
enum Shots {
  static let sets: [[String]] = [
    ["hp1-mirror-of-erised", "hp1-library", "hp1-great-staircase-hall", "hp1-norbert-charlie-moon"],
    ["hp2-dueling-club", "hp2-tom-riddle", "hp2-lockhart-corridor", "hp2-great-hall-students"],
    ["hp3-hagrid-buckbeak", "hp3-express-viaduct", "hp3-boggart-dementor", "hp3-castle-facade"],
  ]
  // r: a random number >= 0; the pick is the r-th (mod) of the set without the last shown.
  static func pick(_ tab: Int, last: String?, _ r: Int) -> String {
    let c = sets[tab].filter { $0 != last }
    return c[r % c.count]
  }
  static func random(_ tab: Int, last: String? = nil) -> String { pick(tab, last: last, Int.random(in: 0..<1000)) }
  // The slideshow (author 2026-12-18): every interval the shown tab's shot advances to the next of its set, in order, cycling
  // (from the random pick), with a fade crossfade (none with reduce motion); only while the window is seen, no game runs and
  // the game page shows it (Settings, Mods and HP2's New / Load Game: the picture stands still). A pause restarts the interval.
  static let interval: TimeInterval = 3.5, fade: TimeInterval = 0.6
  static func next(_ tab: Int, _ current: String) -> String { let s = sets[tab]; return s[((s.firstIndex(of: current) ?? -1) + 1) % s.count] }
  static func advances(visible: Bool, playing: Bool, subPage: Bool) -> Bool { visible && !playing && !subPage }
  // The app's Resources (make_launcher.sh: Contents/Resources/shots, the title font), or HPENGINE_LAUNCHER_RESOURCES (the
  // offscreen renders and checks run the bare binary).
  static func resource(_ name: String, _ ext: String, _ sub: String? = nil) -> URL? {
    if let d = ProcessInfo.processInfo.environment["HPENGINE_LAUNCHER_RESOURCES"] {
      let u = URL(fileURLWithPath: d).appendingPathComponent(sub.map { $0 + "/" } ?? "").appendingPathComponent(name + "." + ext)
      return FileManager.default.fileExists(atPath: u.path) ? u : nil
    }
    return Bundle.main.url(forResource: name, withExtension: ext, subdirectory: sub)
  }
  // Decoded at twice the window's height (it covers the window by its height): sharp at 2x, an exact half at 1x. Only the last
  // few stay decoded (14 MB each). grey: the picture of a game that is not installed.
  nonisolated(unsafe) static var cache: [(name: String, grey: Bool, image: CGImage?)] = []
  static let kept = 3
  static func image(_ name: String, grey: Bool) -> CGImage? {
    if let at = cache.firstIndex(where: { $0.name == name && $0.grey == grey }) { let hit = cache.remove(at: at); cache.append(hit); return hit.image }
    var i: CGImage?
    if let u = resource(name, "jpg", "shots"), let s = CGImageSourceCreateWithURL(u as CFURL, nil),
       let of = CGImageSourceCopyPropertiesAtIndex(s, 0, nil) as? [CFString: Any], let w = of[kCGImagePropertyPixelWidth] as? Double, let h = of[kCGImagePropertyPixelHeight] as? Double {
      i = CGImageSourceCreateThumbnailAtIndex(s, 0, [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceShouldCacheImmediately: true,
                                                     kCGImageSourceThumbnailMaxPixelSize: max(w, h) * 1200 / h] as CFDictionary)
    }
    if grey { i = i.flatMap(greyed) }
    cache.append((name, grey, i))
    if cache.count > kept { cache.removeFirst() }
    return i
  }
  // The phones' grey (MobileShell.Stage.cs Backdrop: CSS grayscale(1) on the sRGB values); MIRROR of MainWindow.cs Greyed.
  static func greyed(_ i: CGImage) -> CGImage? {
    guard let c = CGContext(data: nil, width: i.width, height: i.height, bitsPerComponent: 8, bytesPerRow: i.width * 4, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                            bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
    c.draw(i, in: CGRect(x: 0, y: 0, width: i.width, height: i.height))
    guard let d = c.data else { return nil }
    let px = d.bindMemory(to: UInt8.self, capacity: i.width * i.height * 4)
    for o in stride(from: 0, to: i.width * i.height * 4, by: 4) {
      let v = UInt8(0.2126 * Float(px[o]) + 0.7152 * Float(px[o + 1]) + 0.0722 * Float(px[o + 2]) + 0.5)
      px[o] = v; px[o + 1] = v; px[o + 2] = v
    }
    return c.makeImage()
  }

  // ── The stage: where the picture stands in the window and the fades over it. MIRROR of launcher/Desktop/Tr.cs Shots
  // (PansOf's Wide, WideAnchor, Place and the fades' numbers; --shots prints the results of both).
  static let columnX: Double = 28, columnW: Double = 460, footerH: Double = 37
  static let sideSolid = columnX + columnW / 2, sideKnee = columnX + columnW - 20, sideKneeAlpha = 0.8, sideEnd = columnX + columnW + 190
  static let bottomFrom = 0.6, topAlpha = 0.88, topKnee: Double = 54, topKneeAlpha = 0.70, topEnd: Double = 120
  // The picture's light (author 2026-12-30: as the phones'): full on the game page, 0.45 under a sub-page; a game that is
  // not installed: grey, 0.70 and 0.35. Under a sub-page Mid at pageVeil lies over the picture too (Tr.cs PageVeil: why).
  static let pageVeil = 0.56
  static func light(ready: Bool, subPage: Bool) -> Double { subPage ? (ready ? 0.45 : 0.35) : ready ? 1 : 0.70 }
  static let anchor = (x: 0.748, y: 0.517)
  static let panX: [String: Double] = [
    "hp1-great-staircase-hall": 0.455, "hp1-library": 0.360, "hp1-mirror-of-erised": 0.512, "hp1-norbert-charlie-moon":
    0.827, "hp2-dueling-club": 0.500, "hp2-great-hall-students": 0.595, "hp2-lockhart-corridor": 0.578, "hp2-tom-riddle":
    0.470, "hp3-boggart-dementor": 0.575, "hp3-castle-facade": 0.468, "hp3-express-viaduct": 0.705, "hp3-hagrid-buckbeak":
    0.588
  ]
  static func place(_ name: String, _ w: Double, _ h: Double, _ iw: Double, _ ih: Double) -> CGRect {
    let scale = max(w / iw, h / ih), pw = iw * scale, ph = ih * scale
    let x = min(max(anchor.x * w - (panX[name] ?? 0.5) * pw, min(0, w - pw)), sideSolid)
    let y = min(max(anchor.y * h - (panX[name] == nil ? 0.5 : anchor.y) * ph, min(0, h - ph)), 0)
    return CGRect(x: x, y: y, width: pw, height: ph)
  }
  // The table of launcher/Desktop.Tests --shots: each set, then the pick for every last shown (none, each) and r 0...4.
  static func table() -> [String] {
    var t: [String] = []
    for (i, s) in sets.enumerated() {
      t.append("set \(i + 1) " + s.joined(separator: ","))
      for last in [nil] + s.map(Optional.some) { t.append("pick \(i + 1) last=\(last ?? "-") " + (0...4).map { pick(i, last: last, $0) }.joined(separator: ",")) }
      for c in s { t.append("next \(i + 1) \(c) -> " + next(i, c)) }
    }
    for v in [false, true] { for p in [false, true] { for sp in [false, true] {
      t.append("advance visible=\(v ? 1 : 0) playing=\(p ? 1 : 0) subpage=\(sp ? 1 : 0) -> \(advances(visible: v, playing: p, subPage: sp) ? 1 : 0)")
    } } }
    func tenth(_ v: Double) -> String { String(Int((v * 10 + 0.5).rounded(.down))) }
    for n in sets.joined() { for (w, h) in [(960, 600), (1280, 800)] {
      let p = place(n, Double(w), Double(h), 3840, 1620)
      t.append("place \(n) \(w)x\(h) " + [p.minX, p.minY, p.width, p.height].map { tenth($0) }.joined(separator: " "))
    } }
    t.append("fades " + [sideSolid, sideKnee, sideKneeAlpha * 100, sideEnd, bottomFrom * 100, topAlpha * 100, topKnee, topKneeAlpha * 100, topEnd, footerH, pageVeil * 100].map(tenth).joined(separator: " "))
    t.append("light " + [light(ready: true, subPage: false), light(ready: false, subPage: false), light(ready: true, subPage: true), light(ready: false, subPage: true)].map { tenth($0 * 100) }.joined(separator: " "))
    t.append("interval \(interval) fade \(fade)")
    return t
  }
}

// ── The data folder and portable mode (issue #28, DECISIONS 2026-12-23). The owner of the rules — the three modes, the checks
// of a chosen folder, the move (copy, read-back compare, switch, removal of the old copy by list) — is
// hpengine/packaging/DataLocation.cs, run through HP1Setup --data; here only what the Launcher needs before any tool can
// run: the mode at start. MIRROR of DataLocation.cs Resolve / Writable / ReadDir / DirText (launcher/test_update.sh compares
// --data-location with HP1Setup --data resolve, and --data-start with HP1Setup --data recover).
enum DataLocation {
  struct Resolved { let mode: String; let root: String; let problem: String? }   // mode: default, custom, portable; problem: missing, pointer (root: the pointer file), readonly
  static let portableMarker = "portable.txt", portableDir = "PortableData", pointerFile = "data-dir.txt", rootMarker = ".hpengine-data", journal = ".hpengine-move"
  static let pendingFile = journal + ".to"

  // At start: the unfinished copy a killed move left in a chosen folder (DataLocation.cs Interrupted). The folder in use
  // names that folder in pendingFile; the owner is asked (HP1Setup --data pending) only when the file is there.
  static func interrupted(root: String, launcherDir: String, defaultRoot: String, tool: ([String]) -> [String]) -> (to: String, bytes: Int64)? {
    guard FileManager.default.fileExists(atPath: root + "/" + pendingFile) else { return nil }
    for l in tool(["pending", launcherDir, defaultRoot]) {
      if l.hasPrefix("LOG ") { FileHandle.standardError.write(Data((l.dropFirst(4) + "\n").utf8)) }
      let f = l.dropFirst("PENDING ".count).split(separator: "\t", omittingEmptySubsequences: false).map(String.init)
      if l.hasPrefix("PENDING "), f.count == 3 { return (f[0], Int64(f[1]) ?? 0) }
    }
    return nil
  }

  // The Launcher's start: a move that was killed is settled before the folder is used. The owner does it (HP1Setup --data
  // recover: DataLocation.cs Recover, the journals in the folder in use, the per-user folder and the portable folder); it is
  // asked only when one of those folders holds a journal. tool: HP1Setup --data <arguments>, its output lines.
  static func start(launcherDir: String, defaultRoot: String, tool: ([String]) -> [String]) -> Resolved {
    let r = resolve(launcherDir: launcherDir, defaultRoot: defaultRoot)
    let dirs = (r.problem == nil ? [r.root] : []) + [defaultRoot, launcherDir + "/" + portableDir]
    guard dirs.contains(where: { FileManager.default.fileExists(atPath: $0 + "/" + journal) }) else { return r }
    for l in tool(["recover", launcherDir, defaultRoot]) where l.hasPrefix("LOG ") { FileHandle.standardError.write(Data((l.dropFirst(4) + "\n").utf8)) }
    return resolve(launcherDir: launcherDir, defaultRoot: defaultRoot)
  }
  // A change ended (HP1Setup --data move / fresh exited): the Launcher restarts when the change was reported done, and also
  // when it was not but the pointer names another folder than the one this session uses — the move has happened, and the
  // session must not go on writing to the old folder.
  static func restarts(done: Bool, from: String, launcherDir: String, defaultRoot: String) -> Bool {
    done || resolve(launcherDir: launcherDir, defaultRoot: defaultRoot).root != from
  }

  static func resolve(launcherDir: String, defaultRoot: String) -> Resolved {
    let fm = FileManager.default
    if fm.fileExists(atPath: launcherDir + "/" + portableMarker) {
      let root = launcherDir + "/" + portableDir
      return Resolved(mode: "portable", root: root, problem: writable(root) ? nil : "readonly")
    }
    let pointer = defaultRoot + "/" + pointerFile
    guard fm.fileExists(atPath: pointer) else { return Resolved(mode: "default", root: defaultRoot, problem: nil) }
    // a pointer that is there but names no folder (unreadable, empty, not an absolute path) is said, with the file named
    guard let p = (try? String(contentsOfFile: pointer, encoding: .utf8))?.trimmingCharacters(in: .whitespacesAndNewlines), p.hasPrefix("/") else {
      return Resolved(mode: "custom", root: pointer, problem: "pointer")
    }
    return Resolved(mode: "custom", root: p, problem: fm.fileExists(atPath: p + "/" + rootMarker) ? nil : "missing")
  }

  // The folder can be written: a probe file is created in it (the folder too, when missing) and removed; the folders the
  // probe created are removed again.
  static func writable(_ dir: String) -> Bool {
    let fm = FileManager.default
    var made: String?
    var d = (dir as NSString).standardizingPath
    while d != "/" && !fm.fileExists(atPath: d) { made = d; d = (d as NSString).deletingLastPathComponent }
    defer {
      if let made {
        var x = (dir as NSString).standardizingPath
        while x.hasPrefix(made) {
          if let c = try? fm.contentsOfDirectory(atPath: x), c.isEmpty { try? fm.removeItem(atPath: x) } else if fm.fileExists(atPath: x) { break }
          if x == made { break }
          x = (x as NSString).deletingLastPathComponent
        }
      }
    }
    guard (try? fm.createDirectory(atPath: dir, withIntermediateDirectories: true)) != nil else { return false }
    let probe = dir + "/.hpengine-probe-" + String(UUID().uuidString.prefix(8))
    guard fm.createFile(atPath: probe, contents: nil) else { return false }
    try? fm.removeItem(atPath: probe)
    return true
  }

  // macOS App Translocation: a quarantined app opened where it was unpacked runs from a random read-only mount, so "next to
  // the app" is not the folder the player sees.
  static func translocated(_ launcherDir: String) -> Bool { launcherDir.contains("/AppTranslocation/") }

  // A pointer file's folder ("Install location…"): absolute as written, "./<relative>" below the data folder; else the fallback.
  static func readDir(file: String, root: String, fallback: String) -> String {
    guard let p = (try? String(contentsOfFile: file, encoding: .utf8))?.trimmingCharacters(in: .whitespacesAndNewlines) else { return fallback }
    if p.hasPrefix("./") && !p.contains("..") { return root + "/" + p.dropFirst(2) }
    return p.hasPrefix("/") ? p : fallback
  }
  static func dirText(_ dir: String, root: String) -> String {
    let d = (dir as NSString).standardizingPath, r = (root as NSString).standardizingPath
    return d.lowercased().hasPrefix(r.lowercased() + "/") ? "./" + d.dropFirst(r.count + 1) : dir
  }
}

// What the Launcher says about the data folder. MIRROR: launcher/Desktop/Logic.cs DataTexts (launcher/test_update.sh
// compares --data-texts).
enum DataTexts {
  static func size(_ bytes: Int64) -> String {
    bytes >= 1 << 30 ? String(format: "%.1f GB", Double(bytes) / Double(1 << 30)) : "\(max(1, bytes >> 20)) MB"
  }
  static func mode(_ m: String) -> String { m == "portable" ? "Portable" : m == "custom" ? "Custom" : "Default" }
  static func where_(_ m: String) -> String {
    m == "portable" ? "Games, saves and settings are kept next to the launcher:"
      : m == "custom" ? "Games, saves and settings are kept in the folder you chose:" : "Games, saves and settings are kept in your user folder:"
  }
  static func error(code: String, path: String, detail: String?, from: String) -> String {
    switch code {
    case "no_space":
      let n = (detail ?? "").components(separatedBy: "\t")
      return tr("Not enough free space for %@: %@ needed, %@ free.", path, size(Int64(n.first ?? "") ?? 0), size(n.count > 1 ? Int64(n[1]) ?? 0 : 0))
    case "read_only": return tr("HPEngine can't write to %@. Choose a folder you can change.", path)
    case "inside_original": return tr("%@ is inside a game folder. HPEngine keeps its data out of game folders. Choose another folder.", path)
    case "inside_app": return tr("%@ is inside HPEngine's own program files, which an update replaces. Choose another folder.", path)
    case "not_empty": return tr("%@ already has other files in it. Choose an empty folder.", path)
    case "nested": return tr("The new folder can't be inside the current data folder or contain it. Choose another folder.")
    case "translocated": return tr("macOS is running HPEngine from a temporary place because it was opened straight from the download. In Finder, move HPEngine to another folder, open it from there, then turn on portable mode.")
    case "game_running": return tr("A game is running from %@. Quit the game, then try again.", path)
    case "link": return tr("%@ can't hold the links your Mods folder uses. Your data was not moved.", path)
    case "verify": return tr("The move stopped: %@. Nothing was lost: your data is still in %@.", tr("a copied file did not match its original"), from)
    default: return tr("The move stopped: %@. Nothing was lost: your data is still in %@.", (detail ?? "").isEmpty ? code : detail!, from)
    }
  }
  // A running move: its line and its bar (the copy fills the first half, the read-back check the second).
  static func status(step: String, percent: Int, bytes: Int64) -> String {
    let done = size(bytes * Int64(percent) / 100), all = size(bytes)
    return step == "verify" ? tr("Checking the copy… %@ of %@", done, all) : step == "clean" || step == "switch" ? tr("Removing the old copy…") : tr("Copying… %@ of %@", done, all)
  }
  static func bar(step: String, percent: Int) -> Double { step == "copy" ? 0.005 * Double(percent) : step == "verify" ? 0.5 + 0.005 * Double(percent) : 1 }
  // launcher/test_update.sh --data-texts (and launcher/Desktop.Tests, the same lines), in English.
  static func dump() -> [String] {
    var o: [String] = []
    for b: Int64 in [0, 1, 1048575, 1048576, 123456789, 1073741823, 1073741824, 3865470566, 1099511627776] { o.append("size \(b)\t" + size(b)) }
    for m in ["default", "custom", "portable"] { o.append("mode \(m)\t" + mode(m) + "\t" + where_(m)) }
    for (code, detail) in [("no_space", "4000000000\t1000000"), ("read_only", nil), ("inside_original", nil), ("inside_app", nil), ("not_empty", nil), ("nested", nil),
                           ("translocated", nil), ("game_running", nil), ("link", nil), ("verify", nil), ("copy", "disk unplugged"), ("copy", nil)] as [(String, String?)] {
      o.append("error \(code)\t" + error(code: code, path: "/Volumes/USB/Data", detail: detail, from: "/Profile/Application Support/HPEngine"))
    }
    o.append("adopt\t" + adopt(to: "/Volumes/USB/Data", from: "/Profile/Application Support/HPEngine", toDate: nil, fromDate: nil))
    o.append("adopt older\t" + adopt(to: "/Volumes/USB/Data", from: "/Profile/Application Support/HPEngine", toDate: "2026-12-20 18:05", fromDate: "2026-12-24 21:40"))
    o.append("interrupted\t" + interrupted(to: "/Volumes/USB/Data", bytes: 123456789, from: "/Profile/Application Support/HPEngine").replacingOccurrences(of: "\n", with: "\\n"))
    return o
  }
  // At start, when a move into a chosen folder was killed and its unfinished copy is still there: the question's text; its
  // buttons are Move Again, Remove Copy and Cancel (asked again at the next start).
  static func interrupted(to: String, bytes: Int64, from: String) -> String {
    tr("The move of your data to %@ was interrupted, and an unfinished copy (%@) was left there. Nothing was lost: HPEngine still uses %@.\n\nMove Again removes the unfinished copy and moves your data from the start. Remove Copy only removes the unfinished copy.", to, size(bytes), from)
  }
  // The question before a folder that already holds HPEngine data is used as it is. toDate, fromDate: when that data and the
  // data in use were last changed, given by the owner (HP1Setup --data check) only when the folder's data is the older one.
  static func adopt(to: String, from: String, toDate: String?, fromDate: String?) -> String {
    guard let toDate, let fromDate else {
      return tr("%@ already holds HPEngine data. HPEngine will use it as it is. Your current data stays in %@. The launcher restarts afterwards.", to, from)
    }
    return tr("%@ already holds HPEngine data, last changed %@. Your current data in %@ is newer (last changed %@). If you use this folder, you will see the older saves and settings; your current data stays where it is. The launcher restarts afterwards.", to, toDate, from, fromDate)
  }
  // The question of a checked change ("PLAN ..." of HP1Setup --data check, its fields): title and text.
  static func question(_ f: [String]) -> (title: String, text: String) {
    if f[0] == "move" {
      return (tr("Move your data?"), tr("From: %@\nTo: %@\nSize: %@\n\nMove copies everything, checks the copy, and only then removes the old files. Start Empty leaves your data where it is and starts fresh in the new folder. The launcher restarts afterwards.", f[1], f[2], size(Int64(f[3]) ?? 0)))
    }
    if f[0] == "adopt" {
      let older = f.count >= 7 && f[5] != "-" && f[6] != "-"
      return (tr("Use the data in this folder?"), adopt(to: f[2], from: f[1], toDate: older ? f[6] : nil, fromDate: older ? f[5] : nil))
    }
    return (tr("Use this folder?"), tr("HPEngine will keep games, saves and settings in %@. The launcher restarts afterwards.", f[2]))
  }
}

nonisolated(unsafe) var dataMoveProcess: Process?   // a running move (HP1Setup --data move): quitting cancels it first (AppDelegate)
nonisolated(unsafe) var dataMoveInput: FileHandle?
nonisolated(unsafe) var dataInterruptedAsked = false   // askInterrupted: once per start

extension Launcher {
  func closeData() { guard dataMove == nil else { return }; dataOpen = false; settingsOpen = true; padFocus = nil }

  // HP1Setup --data <args>: its output lines.
  nonisolated static func dataTool(_ args: [String]) -> [String] {
    let p = Process()
    p.executableURL = runtimeURL.appendingPathComponent("HP1Setup"); p.arguments = ["--data"] + args
    p.standardInput = FileHandle.nullDevice
    let pipe = Pipe(); p.standardOutput = pipe; p.standardError = FileHandle.nullDevice
    do { try p.run() } catch { return ["ERROR copy\t\t\(error.localizedDescription)"] }
    let d = pipe.fileHandleForReading.readDataToEndOfFile(); p.waitUntilExit()
    return String(decoding: d, as: UTF8.self).split(separator: "\n").map(String.init)
  }
  // <verb> <launcher dir> <default root> <mode> [<folder>] and the player's own game folders (never a place for the data).
  nonisolated static func dataArguments(_ verb: String, mode: String, target: String?, originals: [String]) -> [String] {
    [verb, launcherDir, defaultDataURL.path, mode] + (target.map { [$0] } ?? []) + originals.flatMap { ["--original", $0] }
  }
  // "ERROR <code>\t<path>\t<detail>" in the player's words.
  nonisolated static func dataError(_ line: String, from: String) -> String {
    let f = line.dropFirst("ERROR ".count).split(separator: "\t", maxSplits: 2, omittingEmptySubsequences: false).map(String.init)
    return DataTexts.error(code: f.first ?? "copy", path: f.count > 1 ? f[1] : "", detail: f.count > 2 ? f[2] : nil, from: from)
  }
  nonisolated static func relaunch() {
    let b = Bundle.main.bundleURL
    if b.pathExtension == "app" {
      let p = Process(); p.executableURL = URL(fileURLWithPath: "/usr/bin/open"); p.arguments = ["-n", b.path]
      try? p.run()
    }
    DispatchQueue.main.async { NSApp.terminate(nil) }
  }

  func chooseDataFolder() {
    let p = NSOpenPanel()
    p.canChooseDirectories = true; p.canChooseFiles = false; p.canCreateDirectories = true
    p.message = tr("Where to keep games, saves and settings")
    guard !running, !playing, dataMove == nil, p.runModal() == .OK, let u = p.url else { return }
    changeData(mode: "custom", target: u.path)
  }

  // At start: a move into a chosen folder that was killed left an unfinished copy there. Said once per start, with the
  // folder in use named: Move Again (the copy is removed by its journal, then the move runs from the beginning), Remove
  // Copy, or Cancel (asked again at the next start). Nothing is removed without the answer. MIRROR: MainWindow.Data.cs AskInterrupted.
  func askInterrupted() {
    let from = Launcher.location.root
    guard !dataInterruptedAsked else { return }
    dataInterruptedAsked = true
    guard Launcher.location.problem == nil, !running, !playing, !updating, dataMove == nil,
          let p = DataLocation.interrupted(root: from, launcherDir: Launcher.launcherDir, defaultRoot: Launcher.defaultDataURL.path, tool: { Launcher.dataTool($0) }) else { return }
    let a = NSAlert()
    a.messageText = tr("A data move did not finish"); a.informativeText = DataTexts.interrupted(to: p.to, bytes: p.bytes, from: from)
    a.addButton(withTitle: tr("Move Again")); a.addButton(withTitle: tr("Remove Copy")); a.addButton(withTitle: tr("Cancel"))
    switch a.runModal() {
    case .alertFirstButtonReturn: changeData(mode: "custom", target: p.to, confirmed: true)
    case .alertSecondButtonReturn:
      if let e = Launcher.dataTool(["discard", Launcher.launcherDir, Launcher.defaultDataURL.path]).first(where: { $0.hasPrefix("ERROR ") }) { launcherError = Launcher.dataError(e, from: from) }
    default: break
    }
  }

  // The folder is checked (nothing is changed), the change confirmed with both folders and the size named, then carried
  // out by HP1Setup with its progress shown; at the end the Launcher restarts and derives every path from the new folder.
  // confirmed: the player has already said "move" (askInterrupted), so a plan to move is not asked about again.
  func changeData(mode: String, target: String?, confirmed: Bool = false) {
    guard !running, !playing, !updating, dataMove == nil else { return }
    let from = Launcher.location.root
    if mode == "portable" && DataLocation.translocated(Launcher.launcherDir) { launcherError = DataTexts.error(code: "translocated", path: "", detail: nil, from: from); return }
    guard unquarantine() else { return }
    let originals = [hp2RootPath, hp3RootPath].compactMap { $0 }
    guard let plan = Launcher.dataTool(Launcher.dataArguments("check", mode: mode, target: target, originals: originals)).last else { return }
    guard plan.hasPrefix("PLAN ") else { launcherError = Launcher.dataError(plan, from: from); return }
    let f = plan.dropFirst("PLAN ".count).split(separator: "\t", omittingEmptySubsequences: false).map(String.init)
    guard f.count >= 5 else { return }
    let a = NSAlert()
    var move = false
    (a.messageText, a.informativeText) = DataTexts.question(f)
    if f[0] == "move" && confirmed { move = true }
    else if f[0] == "move" {
      a.addButton(withTitle: tr("Move")); a.addButton(withTitle: tr("Start Empty")); a.addButton(withTitle: tr("Cancel"))
      let r = a.runModal()
      guard r == .alertFirstButtonReturn || r == .alertSecondButtonReturn else { return }
      move = r == .alertFirstButtonReturn
    } else {
      a.addButton(withTitle: tr("Use This Folder")); a.addButton(withTitle: tr("Cancel"))
      guard a.runModal() == .alertFirstButtonReturn else { return }
    }
    launcherError = nil; dataBytes = Int64(f[3]) ?? 0; dataMove = (step: "copy", percent: 0)
    let p = Process()
    p.executableURL = Launcher.runtimeURL.appendingPathComponent("HP1Setup")
    p.arguments = ["--data"] + Launcher.dataArguments(move ? "move" : "fresh", mode: mode, target: target, originals: originals)
    let input = Pipe(), pipe = Pipe(); p.standardInput = input; p.standardOutput = pipe; p.standardError = FileHandle.nullDevice
    var done = false, left = 0, failed: String?
    let reader = LineReader { line in
      DispatchQueue.main.async { MainActor.assumeIsolated {
        if line.hasPrefix("STEP ") { self.dataMove = (step: String(line.dropFirst(5)), percent: 0) }
        else if line.hasPrefix("PROGRESS "), let n = Int(line.dropFirst(9)) { self.dataMove?.percent = n }
        else if line.hasPrefix("DONE ") { done = true } else if line.hasPrefix("LEFT ") { left += 1 } else if line.hasPrefix("ERROR ") { failed = line }
      } }
    }
    pipe.fileHandleForReading.readabilityHandler = { h in
      let d = h.availableData
      if d.isEmpty { h.readabilityHandler = nil; return }
      reader.feed(d)
    }
    p.terminationHandler = { _ in
      DispatchQueue.main.async { MainActor.assumeIsolated {   // after the queued output lines
        dataMoveProcess = nil; dataMoveInput = nil; self.dataInput = nil
        if DataLocation.restarts(done: done, from: from, launcherDir: Launcher.launcherDir, defaultRoot: Launcher.defaultDataURL.path) {
          if done && left > 0 {
            let n = NSAlert(); n.messageText = tr("Data moved")
            n.informativeText = tr("Your data is now in %@. Some old files could not be removed from %@; you can delete them yourself.", f[2], f[1])
            n.runModal()
          }
          Launcher.relaunch(); return
        }
        self.dataMove = nil
        if let failed, !failed.hasPrefix("ERROR cancelled") { self.launcherError = Launcher.dataError(failed, from: from) }
      } }
    }
    do { try p.run(); dataInput = input.fileHandleForWriting; dataMoveProcess = p; dataMoveInput = dataInput }
    catch { dataMove = nil; launcherError = DataTexts.error(code: "copy", path: "", detail: error.localizedDescription, from: from) }
  }
  func cancelDataMove() { try? dataInput?.write(contentsOf: Data("cancel\n".utf8)) }
}

// Shown INSTEAD of the Launcher when the data folder cannot be used at start (its drive is not connected; a portable drive
// is write-protected): it says so and offers Try Again / Locate / the default folder. Nothing is created anywhere.
struct DataProblemView: View {
  let loc: DataLocation.Resolved
  @State var error: String?
  let p = Palette.hp1
  func use(mode: String, target: String?, mustAdopt: Bool) {
    let check = Launcher.dataTool(Launcher.dataArguments("check", mode: mode, target: target, originals: [])).last ?? "ERROR copy"
    guard check.hasPrefix("PLAN ") else { error = Launcher.dataError(check, from: loc.root); return }
    if mustAdopt && !check.hasPrefix("PLAN adopt") { error = tr("%@ is not an HPEngine data folder. Choose the folder that has the file .hpengine-data in it.", target ?? ""); return }
    let done = Launcher.dataTool(Launcher.dataArguments("fresh", mode: mode, target: target, originals: []))
    if let e = done.first(where: { $0.hasPrefix("ERROR ") }) { error = Launcher.dataError(e, from: loc.root); return }
    Launcher.relaunch()
  }
  var body: some View {
    let portable = loc.mode == "portable"
    VStack(alignment: .leading, spacing: 14) {
      Text(tr(portable ? "Portable data can't be written" : "Data folder not found")).font(.system(size: 20, weight: .semibold)).foregroundStyle(p.text)
      Text(portable ? tr("HPEngine is in portable mode but can't write to %@. Check that the drive is not write-protected, then choose Try Again.", loc.root)
           : loc.problem == "pointer" ? tr("HPEngine can't read %@, the file that names your data folder. Your data has not been touched. Choose Locate Folder… and pick the folder that has the file .hpengine-data in it.", loc.root)
           : tr("HPEngine keeps your games, saves and settings in %@, and that folder is not available. If it is on an external drive, connect the drive and choose Try Again.", loc.root))
        .font(.system(size: 14)).foregroundStyle(p.text).fixedSize(horizontal: false, vertical: true)
      if let error { Text(error).font(.system(size: 14)).foregroundStyle(p.err).fixedSize(horizontal: false, vertical: true) }
      HStack(spacing: 8) {
        Spacer()
        if portable { Button(tr("Quit")) { NSApp.terminate(nil) }.buttonStyle(SecondaryButtonStyle()) }
        else {
          Button(tr("Use the Default Folder…")) {
            let a = NSAlert(); a.messageText = tr("Use the default folder?")
            a.informativeText = tr("HPEngine will use %@. Nothing in the other folder is deleted; choose it again in Settings to go back to it.", Launcher.defaultDataURL.path)
            a.addButton(withTitle: tr("Use Default Folder")); a.addButton(withTitle: tr("Cancel"))
            if a.runModal() == .alertFirstButtonReturn { use(mode: "default", target: nil, mustAdopt: false) }
          }.buttonStyle(SecondaryButtonStyle())
          Button(tr("Locate Folder…")) {
            let o = NSOpenPanel(); o.canChooseDirectories = true; o.canChooseFiles = false; o.message = tr("Data folder")
            if o.runModal() == .OK, let u = o.url { use(mode: "custom", target: u.path, mustAdopt: true) }
          }.buttonStyle(SecondaryButtonStyle())
        }
        Button(tr("Try Again")) { Launcher.relaunch() }.buttonStyle(SecondaryButtonStyle()).keyboardShortcut(.defaultAction)
      }
      .padding(.top, 6)
    }
    .padding(24).frame(width: 560).background(p.popup).environment(\.palette, p)
  }
}

// ── Settings (the page of cards; DECISIONS 2026-12-17 direction A, the Menu's items moved there) and the tab's game state the
// card rows read. Every row on every tab (author 2026-12-13 "the launcher is the same for all games"); HP3 has no Mods page
// (DECISIONS 2026-12-16).
extension Launcher {
  struct SettingsRow { let id: String; let title: String; var chevron = false, enabled = true, destructive = false; let run: () -> Void }
  struct SettingsGroup { let key: String; let title: String; let rows: [SettingsRow] }
  var tabIndex: Int { hp3Tab ? 2 : hp2Tab ? 1 : 0 }
  // Settings opens with the focus on its primary (Back); closing it gives the focus back to where it was (as a list does).
  func toggleSettings() {
    popup = nil
    if dataMove != nil { return }
    if dataOpen { dataOpen = false; closeSettings(); return }
    if settingsOpen { closeSettings(); return }
    focusBeforeSettings = padFocus; settingsOpen = true; modsOpen = false; padFocus = nil
  }
  func closeSettings() { settingsOpen = false; padFocus = focusBeforeSettings; focusBeforeSettings = nil }
  func openMods() { settingsOpen = false; modsOpen = true }
  // The selected tab's data root: where its HPEngineData (settings, logs, saves of HP3) lives.
  var tabDataRoot: URL {
    hp3Tab ? URL(fileURLWithPath: Hp3Scope.data(Launcher.defaultGameURL.path))
      : hp2Tab ? URL(fileURLWithPath: GameScope.dataDir(Launcher.defaultGameURL.path, hp2: true)).deletingLastPathComponent() : Launcher.gameURL
  }
  var tabGameSet: Bool { hp3Tab ? hp3RootPath != nil : hp2Tab ? hp2RootPath != nil : installed }

  func settingsGroups() -> [SettingsGroup] {
    var g: [SettingsGroup] = []
    let teaser = hp3Tab && !Hp3Release.available
    if !teaser {
      let set = tabGameSet
      var files = [
        SettingsRow(id: "saves", title: tr("Open Saved Games Folder"), chevron: true, enabled: set) {
          self.open(self.hp3Tab ? URL(fileURLWithPath: Hp3Scope.saveDir(Launcher.defaultGameURL.path)) : self.hp2Tab ? URL(fileURLWithPath: Launcher.hp2SaveDir) : Launcher.savesURL) },
        SettingsRow(id: "logs", title: tr("Open Logs Folder"), chevron: true) {
          self.open(self.hp3Tab ? URL(fileURLWithPath: Hp3Scope.logsDir(Launcher.defaultGameURL.path)) : self.hp2Tab ? Launcher.logsDir(hp2: true) : Launcher.logsURL) },
        SettingsRow(id: "again", title: tr("Install Again from Other Files…"), chevron: true, enabled: !running && !playing) { self.choose() },
      ]
      if (hp2Tab && !Launcher.isInstalled(Launcher.hp2GameURL)) || (hp3Tab && !Launcher.isInstalled(Launcher.hp3GameURL)) {
        files.append(SettingsRow(id: "folder", title: tr("Change Game Folder…"), chevron: true, enabled: !playing && !running) { if self.hp3Tab { self.chooseHp3() } else { self.chooseHp2() } })
      }
      g.append(SettingsGroup(key: "files", title: tr("Files"), rows: files))
      g.append(SettingsGroup(key: "reset", title: tr("Reset and remove"), rows: [
        SettingsRow(id: "resetsettings", title: tr("Reset Settings…"), enabled: set) { self.resetSettings() },
        SettingsRow(id: "resetpad", title: tr("Reset Gamepad Bindings…"), enabled: set && !playing) { self.resetPad() },
        SettingsRow(id: "remove", title: tr("Remove Game…"), enabled: set && !running && !playing, destructive: true) { self.removeGame() },
      ]))
    }
    g.append(SettingsGroup(key: "launcher", title: tr("Launcher"), rows: [
      SettingsRow(id: "uilanguage", title: tr("Launcher language")) {},
      SettingsRow(id: "datafolder", title: tr("Data Folder"), chevron: true) { self.settingsOpen = false; self.dataOpen = true; self.padFocus = nil },
      SettingsRow(id: "updates", title: tr("Check for Updates")) { self.checkForUpdate(manual: true) },
      SettingsRow(id: "about", title: tr("About HPEngine Launcher")) { self.about() },
    ]))
    return g
  }

  // ── Language of the selected tab's game: the same chooser on every tab (GameLanguage.cs's rule). HP1: its data's
  // language folders (loadLanguages); HP2 / HP3: the installed language and the disc's others that setup keeps in
  // Languages/<code> (DECISIONS 2026-12-17, option (a)), the choice written to the tab's data overlay (<data>/HPEngineData).
  var tabLanguageRoot: URL? { (hp3Tab ? hp3RootPath : hp2RootPath).map { URL(fileURLWithPath: $0) } }
  var tabLanguageData: URL { tabDataRoot.appendingPathComponent("HPEngineData") }
  var tabLanguageList: [LanguageChoice] {
    if !hp2Tab && !hp3Tab { return languageList }
    _ = tabLanguageVersion
    return tabLanguageRoot.map { Launcher.languages(game: $0) } ?? []
  }
  // The Language row shows only with a choice (author 2026-12-28; MainWindow.RefreshLanguageRow): two languages or more, or
  // HP1's chosen language that its data no longer has (to choose another). The card's other rows: Start map, Mods.
  var languageRowShown: Bool {
    let list = tabLanguageList
    if list.count >= 2 { return true }
    if hp2Tab || hp3Tab { return false }
    if let c = language, !c.isEmpty { return !list.contains { $0.code == c } }
    return false
  }
  var startMapRowShown: Bool { !hp2Tab && !hp3Tab && !startMaps.isEmpty }
  var gameRowsShown: Bool { languageRowShown || startMapRowShown || !hp3Tab }
  var tabLanguageEntries: [(code: String?, label: String)] {
    let list = tabLanguageList
    if (hp2Tab || hp3Tab) && list.count < 2 { return list.map { (code: $0.code, label: tr($0.label)) } }   // one language: no row (languageRowShown)
    return Launcher.languageEntries(list, selected: tabLanguage).map { e in
      (code: e.code, label: e.code == nil ? tr(Launcher.languageDefault)
        : list.contains(where: { $0.code == e.code }) ? tr(e.label) : tr("Unavailable (%@)", e.code ?? "")) }
  }
  var tabLanguage: String? {
    if !hp2Tab && !hp3Tab { return language }
    _ = tabLanguageVersion
    guard let root = tabLanguageRoot else { return nil }
    return tabLanguageList.count < 2 ? tabLanguageList.first?.code : Launcher.selectedLanguage(game: root, data: tabLanguageData)
  }
  func setTabLanguage(_ code: String?) {
    if !hp2Tab && !hp3Tab { setLanguage(code); return }
    guard !playing, !running, let root = tabLanguageRoot, tabLanguageList.count > 1, code != tabLanguage else { return }
    do { error = try Launcher.saveLanguage(game: root, data: tabLanguageData, code) ? nil : tr("Could not change game language: %@", Launcher.languageNotWritable) }
    catch let e as LanguageError { error = tr("Could not change game language: %@", e.text) }
    catch { self.error = tr("Could not change game language: %@", error.localizedDescription) }
    tabLanguageVersion += 1
  }
  // The Game card's note: the identified edition's detail (multilingual data: the languages it holds).
  var tabEditionNote: String? { !hp2Tab && !hp3Tab ? edition.flatMap { Launcher.editionDisplay($0, languageList).detail } : nil }

  // The UI language choice (Tr): nil the system's.
  static let uiLanguageFile = dataURL.appendingPathComponent("launcher-language.txt")
  static func savedUILanguage() -> String? {
    let s = (try? String(contentsOf: uiLanguageFile, encoding: .utf8))?.trimmingCharacters(in: .whitespacesAndNewlines)
    return s.flatMap { Tr.codes.contains($0) ? $0 : nil }
  }
  func setUILanguage(_ c: String?) {
    if let c { try? FileManager.default.createDirectory(at: Launcher.dataURL, withIntermediateDirectories: true); try? c.write(to: Launcher.uiLanguageFile, atomically: true, encoding: .utf8) }
    else { try? FileManager.default.removeItem(at: Launcher.uiLanguageFile) }
    Tr.apply(c); uiLanguage = c
  }
}

// ── Look (DECISIONS 2026-12-17 "Launcher redesign: direction A, a random game shot per tab"; the mockups in the maintainer's
// archive, launcher_mockups_2026-12-17): a fixed 960×600 (16:10) window, one skeleton on every tab — text tabs and Settings
// at the top; the game's title, status, its primary action and a card of its rows on the left, over a game shot
// that covers the window under three fades (Shots: random from the tab's set at start and on every switch to the tab;
// DECISIONS 2026-12-30); the version and the update notice in the footer. Sub-pages (Settings, Mods, HP2 New / Load Game) take the whole width under the tabs. The Windows/Linux
// Launcher (launcher/Desktop) has the same layout and functions. Gamepad A/B/LB/RB/Start/Y (PadMap); Return = the primary
// button, Escape = Back, Cmd+1 / 2 / 3 = the game, Cmd+, = Settings; every target at least 40 pt high.
func hex(_ v: UInt32, _ a: Double = 1) -> Color {
  Color(red: Double(v >> 16 & 255) / 255, green: Double(v >> 8 & 255) / 255, blue: Double(v & 255) / 255).opacity(a)
}

// Palette 1 "shared ink, per-game accent" (author 2026-12-17, DECISIONS "Launcher redesign: direction A"; tokens: the
// mockups' colours/pal.py): one cool near-black base on every tab, the game's accent on the title, the primary button, the
// tab underline, the strokes and a faint glow — HP1 candle gold (pal.py's gold warmed toward direction 2's), HP2 serpent
// green, HP3 steel blue. Contrast (WCAG 2.x, worst point of the gradient): text, dim, ok, warn, err >= 9:1; onAccent on
// accent >= 8:1; control strokes against their card >= 3.2:1. The same values as launcher/Desktop MainWindow.cs Th.
struct Palette {
  let top, mid, bottom, glow, text, dim, title, accent, accentHover, accentPress, onAccent, surface, surface2, stroke, ok, warn, err, popup, stripeA, stripeB: Color
  static let ink = (surface: Color.white.opacity(0.055), surface2: Color.white.opacity(0.10), ok: hex(0xBDEBB8), warn: hex(0xF2CC6C), err: hex(0xFFC9C4))
  static let hp1 = Palette(top: hex(0x241A2C), mid: hex(0x17121E), bottom: hex(0x0B090F), glow: hex(0xB03442, 0.26),
    text: hex(0xF5F2F7), dim: hex(0xC9C3D1), title: hex(0xE9BA67), accent: hex(0xDDA953), accentHover: hex(0xEABF72), accentPress: hex(0xC9963F),
    onAccent: hex(0x17121E), surface: ink.surface, surface2: ink.surface2, stroke: hex(0xDDA953, 0.55), ok: ink.ok, warn: ink.warn, err: ink.err,
    popup: hex(0x1D1724), stripeA: hex(0xA8323A), stripeB: hex(0xDDA953))
  static let hp2 = Palette(top: hex(0x16241F), mid: hex(0x101A17), bottom: hex(0x080D0B), glow: hex(0x2F966A, 0.24),
    text: hex(0xF2F6F4), dim: hex(0xBFCEC7), title: hex(0x9EDDBB), accent: hex(0x6FC29A), accentHover: hex(0x8AD3B0), accentPress: hex(0x5AAE86),
    onAccent: hex(0x0C1612), surface: ink.surface, surface2: ink.surface2, stroke: hex(0x6FC29A, 0.55), ok: ink.ok, warn: ink.warn, err: ink.err,
    popup: hex(0x14201C), stripeA: hex(0x2F7A55), stripeB: hex(0xB9C6BF))
  static let hp3 = Palette(top: hex(0x1B2230), mid: hex(0x131824), bottom: hex(0x090B11), glow: hex(0x608AC8, 0.24),
    text: hex(0xF2F5FA), dim: hex(0xBFC9DA), title: hex(0xB3CBEC), accent: hex(0x8DB4E0), accentHover: hex(0xA7C7EA), accentPress: hex(0x779FCC),
    onAccent: hex(0x0F1522), surface: ink.surface, surface2: ink.surface2, stroke: hex(0x8DB4E0, 0.55), ok: ink.ok, warn: ink.warn, err: ink.err,
    popup: hex(0x182030), stripeA: hex(0x3A5A8C), stripeB: hex(0xC9A24A))
}
struct PaletteKey: EnvironmentKey { static let defaultValue = Palette.hp1 }
extension EnvironmentValues { var palette: Palette { get { self[PaletteKey.self] } set { self[PaletteKey.self] = newValue } } }
// The pad-focused target's id while the ring shows (Launcher.padFocus once padUsed).
struct PadFocusKey: EnvironmentKey { static let defaultValue: String? = nil }
extension EnvironmentValues { var padFocus: String? { get { self[PadFocusKey.self] } set { self[PadFocusKey.self] = newValue } } }
// What a target's button style shows besides the pointer: the ring (pad / keyboard focus) and a forced look (--render-states).
struct TargetLook { var ring = false, force = 0 }   // force: 1 hover, 2 pressed
struct TargetLookKey: EnvironmentKey { static let defaultValue = TargetLook() }
struct ForcedLooksKey: EnvironmentKey { static let defaultValue: [String: Int] = [:] }
extension EnvironmentValues {
  var targetLook: TargetLook { get { self[TargetLookKey.self] } set { self[TargetLookKey.self] = newValue } }
  var forcedLooks: [String: Int] { get { self[ForcedLooksKey.self] } set { self[ForcedLooksKey.self] = newValue } }
}
// The open list's NSScrollView, found from inside its content: SwiftUI on macOS does not re-run a GeometryReader when
// AppKit scrolls (wheel, trackpad), so the indicator read a stale offset; the clip view's bounds notifications are live.
struct ScrollProbe: NSViewRepresentable {
  let b: Launcher
  final class Probe: NSView {
    var b: Launcher?; var watched: NSClipView?
    override func viewDidMoveToWindow() {
      super.viewDidMoveToWindow()
      guard let sv = enclosingScrollView, watched !== sv.contentView else { return }
      watched = sv.contentView; sv.contentView.postsBoundsChangedNotifications = true
      NotificationCenter.default.addObserver(self, selector: #selector(moved), name: NSView.boundsDidChangeNotification, object: sv.contentView)
      b?.listScroller = sv; DispatchQueue.main.async { self.moved() }
    }
    @objc func moved() { if let c = watched, b?.listOffset != c.bounds.minY { b?.listOffset = c.bounds.minY } }
    deinit { NotificationCenter.default.removeObserver(self) }
  }
  func makeNSView(context: Context) -> Probe { let v = Probe(); v.b = b; return v }
  func updateNSView(_ v: Probe, context: Context) {}
}
// The window is a fixed 16:10 (author 2026-12-13: «на маке на весь экран лаунчер как будто нет смысла растягивать»): no full
// screen, no zoom, centred once. As launcher/Desktop (CanResize false); DECISIONS 2026-12-13 "Launcher looks".
struct FixedWindow: NSViewRepresentable {
  final class V: NSView {
    override func viewDidMoveToWindow() {
      super.viewDidMoveToWindow()
      guard let w = window, !w.collectionBehavior.contains(.fullScreenNone) else { return }
      w.collectionBehavior.remove(.fullScreenPrimary); w.collectionBehavior.insert(.fullScreenNone)
      w.styleMask.remove(.resizable); w.standardWindowButton(.zoomButton)?.isEnabled = false
      w.center()
    }
  }
  func makeNSView(context: Context) -> V { V() }
  func updateNSView(_ v: V, context: Context) {}
}
// The frames of the controls that open a list (Language, Start map, Launcher language): the list opens anchored to its control.
struct PopupAnchors: PreferenceKey {
  static let defaultValue: [String: Anchor<CGRect>] = [:]
  static func reduce(value: inout [String: Anchor<CGRect>], nextValue: () -> [String: Anchor<CGRect>]) { value.merge(nextValue()) { $1 } }
}

// Registers a control as a pad target (only while enabled: apply before .disabled) and draws the focus ring on it.
struct PadTargetModifier: ViewModifier {
  let id: String, primary: Bool, radius: CGFloat, run: () -> Void
  @Environment(\.isEnabled) var enabled
  @Environment(\.padFocus) var focus
  @Environment(\.forcedLooks) var forced
  @Environment(\.palette) var p
  func body(content: Content) -> some View {
    content.environment(\.targetLook, TargetLook(ring: enabled && focus == id, force: forced[id] ?? 0))
      .ring(enabled && focus == id, p, radius)
      .preference(key: PadTargets.self, value: enabled ? [PadTarget(id: id, primary: primary, run: run)] : [])
  }
}

// Titles: Cormorant Garamond Bold (SIL OFL 1.1, Contents/Resources with its OFL.txt; make_launcher.sh), else the system serif.
let titleFontName = "CormorantGaramond-Bold"
func registerTitleFont() {
  if let u = Shots.resource(titleFontName, "ttf") { CTFontManagerRegisterFontsForURL(u as CFURL, .process, nil) }
}
func titleFont(_ size: CGFloat) -> Font {
  NSFont(name: titleFontName, size: size) != nil ? .custom(titleFontName, size: size) : .system(size: size - 4, weight: .bold, design: .serif)
}

extension View {
  func padTarget(_ id: String, primary: Bool = false, radius: CGFloat = 10, _ run: @escaping () -> Void) -> some View {
    modifier(PadTargetModifier(id: id, primary: primary, radius: radius, run: run))
  }
  // The focus ring: 3 pt in the title colour, outside the control.
  func ring(_ on: Bool, _ p: Palette, _ r: CGFloat) -> some View {
    overlay(RoundedRectangle(cornerRadius: r + 3).strokeBorder(p.title, lineWidth: on ? 3 : 0).padding(-4))
  }
  // A card: the surface with the accent stroke, 14 pt corners (the rows card, the Settings cards, the steps).
  func panel(_ p: Palette) -> some View {
    background(RoundedRectangle(cornerRadius: 14).fill(p.surface)).clipShape(RoundedRectangle(cornerRadius: 14))
      .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(p.stroke))
  }
}

// The interaction layer every button style shares (both launchers): hover brightens, a press darkens and scales to 0.97,
// pad / keyboard focus looks like hover plus the ring, the pointing-hand cursor; 150 ms ease-out (a press 80 ms), and with
// Reduce Motion the colours change without movement or animation. Disabled: none of it.
struct Interactive<Content: View>: View {
  let pressed: Bool
  @ViewBuilder let look: (_ hot: Bool, _ down: Bool) -> Content
  @State var hover = false
  @State var cursor = false
  @Environment(\.isEnabled) var enabled
  @Environment(\.isFocused) var focused
  @Environment(\.targetLook) var t
  @Environment(\.accessibilityReduceMotion) var still
  var body: some View {
    let down = enabled && (pressed || t.force == 2), hot = enabled && (hover || focused || t.ring || t.force >= 1)
    look(hot, down).scaleEffect(down && !still ? 0.97 : 1)
      .animation(still ? nil : .easeOut(duration: down ? 0.08 : 0.15), value: hot)
      .animation(still ? nil : .easeOut(duration: down ? 0.08 : 0.15), value: down)
      .onHover { h in
        hover = h
        if h && enabled && !cursor { NSCursor.pointingHand.push(); cursor = true } else if !h && cursor { NSCursor.pop(); cursor = false }
      }
      .onDisappear { if cursor { NSCursor.pop(); cursor = false } }
  }
}

// One per screen: filled with the game's accent, 52 pt, 12 pt corners; busy: a spinner before the label (Installing…, Playing…).
struct PrimaryButtonStyle: ButtonStyle {
  var busy = false
  @Environment(\.accessibilityReduceMotion) var still
  @Environment(\.isEnabled) var enabled
  @Environment(\.isFocused) var focused
  @Environment(\.palette) var p
  func makeBody(configuration c: Configuration) -> some View {
    Interactive(pressed: c.isPressed) { hot, down in
      HStack(spacing: 10) {
        if busy { ProgressView().controlSize(.small).tint(p.dim) }
        c.label.lineLimit(1).fixedSize()
      }
      .font(.system(size: 17, weight: .semibold)).foregroundStyle(enabled ? p.onAccent : p.dim)
      .padding(.horizontal, 28).frame(minWidth: 132, minHeight: 52)
      .background(RoundedRectangle(cornerRadius: 12).fill(enabled ? (down ? p.accentPress : hot ? p.accentHover : p.accent) : p.surface2))
      .shadow(color: .black.opacity(enabled ? (hot && !down ? 0.40 : 0.28) : 0), radius: hot && !down ? 14 : 10, y: hot && !down ? 7 : 6)
      .offset(y: hot && !down && !still ? -1 : 0)   // the primary lifts
      .ring(focused, p, 12).contentShape(Rectangle())
    }
  }
}

// Secondary: a translucent surface with the accent stroke, 40 pt; tall: 52 pt (beside the primary); small: 28 pt (the footer).
struct SecondaryButtonStyle: ButtonStyle {
  var small = false
  var tall = false
  var held = false   // shown pressed while what it opened is open (a drop-down's list, the Settings page)
  @Environment(\.isEnabled) var enabled
  @Environment(\.isFocused) var focused
  @Environment(\.palette) var p
  func makeBody(configuration c: Configuration) -> some View {
    let r: CGFloat = tall ? 12 : small ? 8 : 10
    return Interactive(pressed: c.isPressed) { hot, down in
      c.label.lineLimit(1).fixedSize().font(.system(size: small ? 12.5 : tall ? 15 : 14, weight: .semibold)).foregroundStyle(p.text)
        .padding(.horizontal, small ? 10 : tall ? 22 : 14).frame(minWidth: 40, minHeight: small ? 28 : tall ? 52 : 40)
        .background(RoundedRectangle(cornerRadius: r).fill(down || held || hot ? Color.white.opacity(0.15) : p.surface2))
        .overlay(RoundedRectangle(cornerRadius: r).fill(.black.opacity(down || held ? 0.15 : 0)))
        .overlay(RoundedRectangle(cornerRadius: r).strokeBorder(hot || held ? p.accent : p.stroke))
        .opacity(enabled ? 1 : 0.45).ring(focused, p, r).contentShape(Rectangle())
    }
  }
}

// A row of a card (Language, Mods, the Settings rows): 44 pt, the whole row is the target.
struct RowButtonStyle: ButtonStyle {
  var color: Color? = nil   // the label's colour (Remove Game: the error colour)
  @Environment(\.isEnabled) var enabled
  @Environment(\.isFocused) var focused
  @Environment(\.palette) var p
  func makeBody(configuration c: Configuration) -> some View {
    Interactive(pressed: c.isPressed) { hot, down in
      c.label.font(.system(size: 14)).foregroundStyle(color ?? p.text).padding(.horizontal, 16).frame(maxWidth: .infinity, minHeight: 44)
        .background(Rectangle().fill(down ? p.surface2 : hot ? p.surface : .clear)).contentShape(Rectangle()).opacity(enabled ? 1 : 0.45).ring(focused, p, 0)
    }
  }
}

// No box of its own (What's new, the order chevrons, the save slots, the tabs): a tint over the label on hover (light) and
// press (dark).
struct FlatButtonStyle: ButtonStyle {
  var radius: CGFloat = 8
  @Environment(\.isEnabled) var enabled
  func makeBody(configuration c: Configuration) -> some View {
    Interactive(pressed: c.isPressed) { hot, down in
      c.label.overlay(RoundedRectangle(cornerRadius: radius).fill(down ? Color.black.opacity(0.18) : .white.opacity(hot ? 0.07 : 0)).allowsHitTesting(false))
        .contentShape(Rectangle())
    }
  }
}

// An item of an open list: hover / focus in the title colour (light), pressed (stronger), a checked item marked and bold.
struct ListItemStyle: ButtonStyle {
  @Environment(\.palette) var p
  func makeBody(configuration c: Configuration) -> some View {
    Interactive(pressed: c.isPressed) { hot, down in
      c.label.background(RoundedRectangle(cornerRadius: 6).fill(p.title.opacity(down ? 0.28 : hot ? 0.16 : 0))).contentShape(Rectangle())
    }
  }
}

struct Banner: View {
  let icon: String, color: Color, text: String
  var openLog: (() -> Void)? = nil    // "Open log": a failed game run's log (Launcher.openRunLog)
  var dismiss: (() -> Void)? = nil    // the × at the top right: clears the error it shows (Launcher.dismissError)
  @Environment(\.palette) var p
  var body: some View {
    HStack(alignment: .top, spacing: 10) {
      Image(systemName: icon).foregroundStyle(color).padding(.top, 2)
      VStack(alignment: .leading, spacing: 8) {
        Text(text).foregroundStyle(p.text).textSelection(.enabled)
          .fixedSize(horizontal: false, vertical: true).frame(maxWidth: .infinity, alignment: .leading)
        if openLog != nil {
          HStack(spacing: 8) {
            if let openLog { Button(tr("Open log"), action: openLog).buttonStyle(SecondaryButtonStyle(small: true)).padTarget("openlog", openLog) }
          }
        }
      }
      if let dismiss {
        Button(action: dismiss) { Image(systemName: "xmark").font(.system(size: 11, weight: .bold)).foregroundStyle(p.dim).frame(width: 28, height: 28) }
          .buttonStyle(FlatButtonStyle()).accessibilityLabel(tr("Dismiss")).help(tr("Dismiss")).padTarget("dismiss", radius: 8, dismiss)
          .padding(.top, -4).padding(.trailing, -4)
      }
    }
    .font(.system(size: 13)).padding(10)
    .background(RoundedRectangle(cornerRadius: 10).fill(.black.opacity(0.30)))
    .overlay(RoundedRectangle(cornerRadius: 10).strokeBorder(color))
    .accessibilityElement(children: .contain)
  }
}

// The 3 pt band over the footer: the game's two stripe colours on a 115° diagonal, 8 pt each.
struct Stripe: View {
  @Environment(\.palette) var p
  var body: some View {
    Canvas { ctx, size in
      let skew = size.height * 0.47   // tan(25°): the 115° diagonal
      var x = -skew, i = 0
      while x < size.width {
        var path = Path()
        path.addLines([CGPoint(x: x, y: size.height), CGPoint(x: x + 8, y: size.height), CGPoint(x: x + 8 + skew, y: 0), CGPoint(x: x + skew, y: 0)])
        ctx.fill(path, with: .color(i % 2 == 0 ? p.stripeA : p.stripeB))
        x += 8; i += 1
      }
    }.frame(height: 3).accessibilityHidden(true)
  }
}

// The game shot over the whole window behind a game page, under the palette's three fades (Shots: the numbers).
struct ShotStage: View {
  let name: String, turn: Int, ready: Bool, subPage: Bool
  @Environment(\.palette) var p
  var body: some View {
    ZStack(alignment: .topLeading) {
      Color.clear
      ZStack(alignment: .topLeading) {   // the slideshow's crossfade (MainView, Shots.fade): the older picture over the newer one, fading out
        Color.clear
        if let img = Shots.image(name, grey: !ready) {
          let r = Shots.place(name, 960, 600, Double(img.width), Double(img.height))
          Image(decorative: img, scale: 1).resizable().interpolation(.high).frame(width: r.width, height: r.height).offset(x: r.minX, y: r.minY)
            .id(name).zIndex(-Double(turn)).transition(.asymmetric(insertion: .identity, removal: .opacity))
        }
      }.frame(width: 960, height: 600, alignment: .topLeading).clipped()
      Color.black.opacity(1 - Shots.light(ready: ready, subPage: subPage))
      if subPage { p.mid.opacity(Shots.pageVeil) }
      LinearGradient(stops: [.init(color: p.mid, location: Shots.sideSolid / Shots.sideEnd), .init(color: p.mid.opacity(Shots.sideKneeAlpha), location: Shots.sideKnee / Shots.sideEnd),
                             .init(color: p.mid.opacity(0), location: 1)], startPoint: .leading, endPoint: .trailing).frame(width: Shots.sideEnd)
      LinearGradient(stops: [.init(color: p.bottom.opacity(0), location: Shots.bottomFrom), .init(color: p.bottom, location: 1)], startPoint: .top, endPoint: .bottom)
        .padding(.bottom, Shots.footerH)
      p.bottom.frame(height: Shots.footerH).frame(maxHeight: .infinity, alignment: .bottom)
      LinearGradient(stops: [.init(color: p.top.opacity(Shots.topAlpha), location: 0), .init(color: p.top.opacity(Shots.topKneeAlpha), location: Shots.topKnee / Shots.topEnd),
                             .init(color: p.top.opacity(0), location: 1)], startPoint: .top, endPoint: .bottom).frame(height: Shots.topEnd)
    }
    .frame(width: 960, height: 600)
    .allowsHitTesting(false).accessibilityHidden(true)
  }
}

struct MainView: View {
  @ObservedObject var b: Launcher
  var live = true                  // false: an offscreen state picture (--render-states), no disk reads on appear
  @State var dropping = false
  @Environment(\.accessibilityReduceMotion) var still
  var p: Palette { b.hp3Tab ? .hp3 : b.hp2Tab ? .hp2 : .hp1 }
  var setup: Bool { !b.installed || b.running || !b.inputs.isEmpty }
  var hp2Setup: Bool { b.hp2RootPath == nil || b.running || !b.inputs.isEmpty }   // the HP2 tab: HP1's setup view, installing HP2
  var hp3Setup: Bool { Hp3Release.available && (b.hp3RootPath == nil || b.running || !b.inputs.isEmpty) }   // the HP3 tab the same, installing HP3
  var shownError: String? { b.hp3Tab ? Hp3Scope.error(hp3: b.hp3Error, launcher: b.launcherError) : GameScope.error(hp2Tab: b.hp2Tab, hp1: b.error, hp2: b.hp2Error, launcher: b.launcherError) }
  var setupInstalled: Bool { b.hp3Tab || b.hp2Tab ? b.stateTabInstalled ?? Launcher.isInstalled(b.tabGameURL) : b.installed }
  var version: String { (Bundle.main.object(forInfoDictionaryKey: "HPEngineVersion") as? String).map { " " + $0 } ?? "" }
  // A page of the whole width, over the dimmed shot: Settings, Data folder, Mods, HP2's New / Load Game; else the game page.
  var subPage: Bool {
    b.settingsOpen || b.dataOpen || (b.modsOpen && !b.hp3Tab && !(b.hp2Tab ? hp2Setup : setup)) || (b.hp2Tab && !hp2Setup && b.hp2Page != "Main")
  }

  var body: some View {
    VStack(alignment: .leading, spacing: 0) {
      topBar
      Group {
        if subPage {
          ScrollView { VStack(alignment: .leading, spacing: 0) { banners; page }.padding(.horizontal, 28).padding(.top, 14).padding(.bottom, 16) }
        } else {
          // the window's height is fixed: a crowded state (an error + every row) scrolls, never clips
          ScrollView { VStack(alignment: .leading, spacing: 0) { banners; page }.padding(.top, 26).padding(.bottom, 16).padding(.trailing, 4) }
            .frame(width: Shots.columnW).padding(.leading, Shots.columnX).frame(maxWidth: .infinity, alignment: .leading)
        }
      }
      .frame(maxHeight: .infinity, alignment: .top)
      footer
    }
    .frame(width: 960, height: 600)
    .background(background)
    .background(FixedWindow())
    .overlayPreferenceValue(PopupAnchors.self) { popupLayer($0) }
    .environment(\.palette, p)
    .environment(\.padFocus, b.padUsed ? b.padFocus : nil)
    .environment(\.forcedLooks, b.forcedLooks)
    .environment(\.colorScheme, .dark)
    .onPreferenceChange(PadTargets.self) { t in b.padTargets = t; b.keepFocus() }
    .onAppear { if live { b.checkForUpdate(); b.loadMods(); b.startPad(); b.startKeys(); DispatchQueue.main.async { b.askInterrupted() } } }
    // the slideshow (Shots): the window seen (not hidden, minimised or covered), the game page; reduce motion: no crossfade
    .onReceive(Timer.publish(every: 0.25, on: .main, in: .common).autoconnect()) { now in
      guard live else { return }
      let visible = !NSApp.isHidden && NSApp.windows.contains { $0.isVisible && !$0.isMiniaturized && $0.occlusionState.contains(.visible) }
      withAnimation(still ? nil : .easeInOut(duration: Shots.fade)) { _ = b.shotTick(now, visible: visible, subPage: subPage) }
    }
    .onChange(of: b.installed) { _ in b.loadMods() }
    .onDrop(of: [.fileURL], isTargeted: $dropping) { items in
      for item in items {
        _ = item.loadObject(ofClass: URL.self) { url, _ in
          if let url { Task { @MainActor in if b.modsOpen && b.modsGame != nil { b.addMods([url]) } else { b.add([url]) } } }
        }
      }
      return true
    }
  }

  // The selected tab's page.
  @ViewBuilder var page: some View {
    if b.dataOpen { dataView }
    else if b.settingsOpen { settingsView }
    else if b.hp3Tab { if hp3Setup { setupView } else { hp3View } }
    else if b.hp2Tab { if hp2Setup { setupView } else if b.modsOpen { modsView } else { hp2View } }
    else if setup { setupView } else if b.modsOpen { modsView } else { installedView }
  }

  @ViewBuilder var banners: some View {
    if b.warning != nil || shownError != nil {
      VStack(spacing: 8) {
        if let w = b.warning { Banner(icon: "exclamationmark.triangle.fill", color: p.warn, text: w).transition(banner) }   // HP1Setup's: the selected tab's (reset on a switch)
        if let e = shownError {
          let hp2 = b.hp2Tab, hp3 = b.hp3Tab
          Banner(icon: "xmark.octagon.fill", color: p.err, text: e, openLog: e == (hp3 ? b.hp3RunError : hp2 ? b.hp2RunError : b.runError) ? { if hp3 { b.openHp3RunLog() } else { b.openRunLog(hp2: hp2) } } : nil,
                 dismiss: { b.dismissError() }).transition(banner)
        }
      }
      .padding(.bottom, 16)
      // a new warning or error slides in (the failure's micro-feedback); with Reduce Motion it fades
      .animation(live ? .easeOut(duration: 0.2) : nil, value: [b.warning ?? "", shownError ?? ""])
    }
  }

  var banner: AnyTransition { still ? .opacity : .opacity.combined(with: .move(edge: .top)) }

  var background: some View {
    ZStack {
      LinearGradient(stops: [.init(color: p.top, location: 0), .init(color: p.mid, location: 0.55), .init(color: p.bottom, location: 1)], startPoint: .top, endPoint: .bottom)
      // the faint glow at the top right (the mockups' ellipse 80% × 60% at 78% 0)
      EllipticalGradient(colors: [p.glow, p.glow.opacity(0)], center: UnitPoint(x: 0.78, y: 0), startRadiusFraction: 0, endRadiusFraction: 0.7)
        .frame(width: 960 * 1.6, height: 600 * 1.2).offset(x: 0, y: -0)
        .frame(width: 960, height: 600).clipped()
      ShotStage(name: b.shots[b.tabIndex], turn: b.shotTurn, ready: b.tabReady, subPage: subPage)
    }
  }

  // ── The footer: the stripe, the version, the pad's button hints (while a pad is connected) and the update notice.
  var footer: some View {
    VStack(spacing: 0) {
      Stripe()
      HStack(spacing: 14) {
        Text("HPEngine\(version)").foregroundStyle(p.dim)
        Spacer()
        if b.padConnected {   // the button hints: only while a pad is connected (proposal §6)
          ForEach([("A", tr("Select")), ("B", tr("Back")), ("LB RB", tr("Game")), ("☰", tr("Settings"))], id: \.0) { keys, what in
            HStack(spacing: 5) {
              HStack(spacing: 3) {
                ForEach(keys.split(separator: " ").map(String.init), id: \.self) { k in
                  Text(k).font(.system(size: 10, weight: .bold)).foregroundStyle(p.text).padding(.horizontal, 4).frame(minWidth: 20, minHeight: 20)
                    .background(Capsule().fill(p.surface2)).overlay(Capsule().strokeBorder(p.stroke))
                }
              }
              Text(what).foregroundStyle(p.dim)
            }
          }
        }
        if let n = b.newer { updateNotice(n) }
      }
      .font(.system(size: 12.5)).padding(.horizontal, 28).frame(height: 34)
      .background(Color.black.opacity(0.34))
    }
  }

  // "Update" only when this build can verify the download (as Desktop's SelfUpdate.Offered); else the release page alone.
  func updateNotice(_ n: Launcher.Release) -> some View {
    HStack(spacing: 8) {
      if b.updating {
        ProgressView().controlSize(.mini)
        Text(tr("Downloading Launcher %@…", n.version)).foregroundStyle(p.accent).fontWeight(.semibold)
      } else {
        Image(systemName: "arrow.down.circle").foregroundStyle(p.accent)
        Text(tr("HPEngine %@ is available", n.version)).foregroundStyle(p.accent).fontWeight(.semibold)
        Text("·").foregroundStyle(p.dim)
        Button { NSWorkspace.shared.open(n.page) } label: { Text(tr("What's new")).fontWeight(.semibold).foregroundStyle(p.accent).frame(minHeight: 28).padding(.horizontal, 4) }
          .buttonStyle(FlatButtonStyle(radius: 6)).padTarget("whatsnew", radius: 6) { NSWorkspace.shared.open(n.page) }
        if n.zip != nil && n.sig != nil && Launcher.updateKey != nil {
          Button(tr("Update")) { b.updateLauncher() }.buttonStyle(SecondaryButtonStyle(small: true)).padTarget("update") { b.updateLauncher() }
            .disabled(b.running || b.playing).help(b.playing ? tr("Quit the game first") : "")
        }
      }
    }
  }

  // The open list (Language, Start map, Launcher language): over the window, anchored to the control that opened it — under it
  // (above when there is no room below), aligned to its nearer edge — growing out of it; a click outside or Escape / B closes it.
  func popupLayer(_ anchors: [String: Anchor<CGRect>]) -> some View {
    GeometryReader { g in
      if let pop = b.popup, let a = anchors[pop.anchor] {
        let r = g[a], W = g.size.width, H = g.size.height
        let width: CGFloat = max(r.width, 240)
        let est = popupHeight(pop) + 12   // its height before layout (items + padding)
        // under it when it fits there (or there is more room there than above); a list taller than its room scrolls
        let floor = H - 42   // above the footer
        let below = r.maxY + 6 + est <= floor || floor - r.maxY >= r.minY, right = r.midX > W / 2
        let room = (below ? floor - r.maxY - 6 : r.minY - 14) - 4
        let x = min(max(right ? r.maxX - width : r.minX, 12), W - width - 12)
        ZStack(alignment: .topLeading) {
          Color.black.opacity(0.25).contentShape(Rectangle()).onTapGesture { b.closePopup() }.transition(.opacity)
          popupList(pop, height: est > room ? room : nil).frame(width: width)
            .alignmentGuide(.leading) { _ in -x }
            .alignmentGuide(.top) { d in -(below ? r.maxY + 6 : max(8, r.minY - 6 - d.height)) }
            .transition(.asymmetric(insertion: still ? .opacity : .scale(scale: 0.94, anchor: UnitPoint(x: right ? 1 : 0, y: below ? 0 : 1)).combined(with: .opacity),
                                    removal: .opacity))
        }
        .environment(\.palette, p)
      }
    }
    .animation(live ? .easeOut(duration: b.popup == nil ? 0.1 : 0.16) : nil, value: b.popup?.anchor)
  }

  // height: the list's room when its items do not fit (then it scrolls: wheel / trackpad, and the focused item — keys, pad,
  // type-ahead — kept in view, the choice in view when it opens), nil: as tall as its items.
  func popupList(_ pop: Popup, height: CGFloat?) -> some View {
    ScrollViewReader { proxy in
      ScrollView(.vertical) {
        popupItems(pop).background(ScrollProbe(b: b))
      }
        .scrollIndicators(.never).scrollDisabled(height == nil)   // .never: .hidden still shows the system scroller when scroll bars are set to always show (a mouse attached)
        .frame(height: height ?? popupHeight(pop) + 8)
        .overlay(alignment: .topTrailing) {
          // the scroll indicator, always shown on a list that scrolls (the system's overlay scroller hides itself)
          if let h = height {
            let content = popupHeight(pop) + 8, thumb = max(24, h * h / content)
            // drawn 4 pt wide on a 14 pt track that takes the drag (the system scroller is off: .never above)
            Capsule().fill(p.text.opacity(0.45)).frame(width: 4, height: thumb)
              .offset(x: -3, y: min(max(b.listOffset / (content - h), 0), 1) * (h - thumb))
              .frame(width: 14, height: h, alignment: .topTrailing).contentShape(Rectangle())
              .gesture(DragGesture(minimumDistance: 0).onChanged { g in b.dragList((g.location.y - thumb / 2) / (h - thumb)) })
              .accessibilityHidden(true)
          }
        }
        .onAppear { if let f = b.padFocus { proxy.scrollTo(f, anchor: .center) } }
        .onChange(of: b.padFocus) { f in if let f, f.hasPrefix("pop") { proxy.scrollTo(f) } }
    }
    .padding(2)
    .background(RoundedRectangle(cornerRadius: 10).fill(p.popup)).overlay(RoundedRectangle(cornerRadius: 10).strokeBorder(p.stroke))
    .shadow(color: .black.opacity(0.4), radius: 12, y: 6)
  }
  func popupHeight(_ pop: Popup) -> CGFloat { Launcher.popupHeight(pop) }

  func popupItems(_ pop: Popup) -> some View {
    VStack(alignment: .leading, spacing: 0) {
      ForEach(Array(pop.items.enumerated()), id: \.offset) { i, it in
        if it.header && it.title.isEmpty { Divider().overlay(p.stroke).padding(.vertical, 4) }
        else if it.header {
          Text(it.title.uppercased()).font(.system(size: 11, weight: .semibold)).tracking(0.6).foregroundStyle(p.dim)
            .padding(.horizontal, 12).padding(.bottom, 4).frame(height: 28, alignment: .bottomLeading)
        } else {
          let ring = b.padUsed && b.padFocus == "pop\(i)"
          Button { b.pick(it) } label: {
            HStack {
              Text(it.title).fontWeight(it.checked ? .semibold : .regular).foregroundStyle(it.destructive ? p.err : p.text)
              Spacer()
              if it.checked { Image(systemName: "checkmark").foregroundStyle(p.title).accessibilityLabel(tr("Selected")) }
            }
            .font(.system(size: 14)).padding(.horizontal, 12).frame(maxWidth: .infinity, minHeight: 40, alignment: .leading)
          }
          .buttonStyle(ListItemStyle()).environment(\.targetLook, TargetLook(ring: ring, force: b.forcedLooks["pop\(i)"] ?? 0))
          .disabled(!it.enabled).opacity(it.enabled ? 1 : 0.45).ring(ring, p, 6)
          .accessibilityAddTraits(it.checked ? .isSelected : []).id("pop\(i)")
        }
      }
    }
    .padding(4)   // room for the focus ring inside the scroller
  }

  // ── Top bar: the game tabs (one window, the game a branch on the tab, as launcher/Desktop/MainWindow.Hp2.cs) + Settings.
  var topBar: some View {
    let on = Hp2Release.available
    // a setup runs on the selected tab only: the tabs do not switch while it runs
    let hp1 = { guard !b.running, b.dataMove == nil else { return }; b.switchTo(hp2: false); b.modsOpen = false },
        hp2 = { guard Hp2Release.available, !b.running, b.dataMove == nil else { return }; b.switchTo(hp2: true); b.modsOpen = false; b.hp2Page = "Main"; b.hp2Scan() },
        hp3 = { guard !b.running, b.dataMove == nil else { return }; b.switchTo(hp2: false, hp3: true); b.modsOpen = false; b.hp3RootPath = Launcher.hp3Root }
    let settings = { b.toggleSettings() }
    return HStack(spacing: 6) {
      gameTab(tr("Harry Potter 1"), on: !b.hp2Tab && !b.hp3Tab, hp1)
        .padTarget("tab1", radius: 10, hp1).keyboardShortcut("1", modifiers: .command)
      gameTab(tr("Harry Potter 2"), on: b.hp2Tab, hp2)
        .padTarget("tab2", radius: 10, hp2).keyboardShortcut("2", modifiers: .command).disabled(!on).opacity(on ? 1 : 0.45)
        .help(Hp2Release.tip(on).map { tr($0) } ?? "")
      gameTab(tr("Harry Potter 3"), on: b.hp3Tab, hp3)
        .padTarget("tab3", radius: 10, hp3).keyboardShortcut("3", modifiers: .command)
      Spacer()
      Button(action: settings) { Label(tr("Settings"), systemImage: "gearshape") }
        .buttonStyle(SecondaryButtonStyle(held: b.settingsOpen || b.dataOpen)).padTarget("menu", settings)
        .keyboardShortcut(",", modifiers: .command)
    }
    .padding(.horizontal, 28).padding(.top, 18).frame(height: 64, alignment: .center)
  }

  func gameTab(_ name: String, on: Bool, _ go: @escaping () -> Void) -> some View {
    Button(action: go) {
      Text(name).font(.system(size: 15, weight: on ? .semibold : .medium)).foregroundStyle(on ? p.text : p.dim)
        .padding(.horizontal, 16).frame(minHeight: 40)
        .background(RoundedRectangle(cornerRadius: 10).fill(on ? p.surface2 : .clear))
        .overlay(alignment: .bottom) { if on { Capsule().fill(p.accent).frame(height: 2).padding(.horizontal, 16).padding(.bottom, 3) } }
        .contentShape(Rectangle())
    }
    .buttonStyle(FlatButtonStyle(radius: 10)).accessibilityAddTraits(on ? .isSelected : [])
  }

  // The game's title (50 pt serif, up to three lines), a line under it (sub) and the status line.
  func hero<M: View>(_ title: String, sub: String? = nil, @ViewBuilder meta: () -> M) -> some View {
    VStack(alignment: .leading, spacing: 0) {
      Text(title).font(titleFont(50)).foregroundStyle(p.title).lineSpacing(-12).lineLimit(3).minimumScaleFactor(0.7)
        .fixedSize(horizontal: false, vertical: true).accessibilityAddTraits(.isHeader).padding(.bottom, 14)
      if let sub { Text(sub).font(.system(size: 13)).foregroundStyle(p.dim).fixedSize(horizontal: false, vertical: true).padding(.bottom, 10) }
      HStack(spacing: 14) { meta() }.font(.system(size: 14)).foregroundStyle(p.dim)
    }
    .frame(maxWidth: .infinity, alignment: .leading)
  }

  // The status line: a dot (filled: ready / playing; a ring: not installed) and its words in the status colour.
  func status(_ text: String, _ color: Color, filled: Bool = true) -> some View {
    HStack(spacing: 8) {
      Circle().fill(filled ? color : .clear).overlay(Circle().strokeBorder(filled ? .clear : p.dim, lineWidth: 1.5)).frame(width: 8, height: 8)
      Text(text).foregroundStyle(color)
    }
  }
  var readyStatus: some View { b.playing ? status(tr("Playing"), p.ok) : status(tr("Ready to play"), p.ok) }

  // A sub-page heading: Back (Escape, pad B: Launcher.goBack runs this target) and the page's title.
  func pageHeader(_ title: String, primary: Bool = false, back: @escaping () -> Void) -> some View {
    HStack(spacing: 16) {
      Button(action: back) { Label(tr("Back"), systemImage: "chevron.left").foregroundStyle(p.accent) }.buttonStyle(SecondaryButtonStyle()).padTarget("back", primary: primary, back)
      Text(title).font(titleFont(40)).foregroundStyle(p.title).lineLimit(1).minimumScaleFactor(0.6).accessibilityAddTraits(.isHeader)
    }
    .padding(.bottom, 14)
  }

  // A drop-down: the current choice; the list opens in the window (Launcher.openPopup), for mouse, keys and pad alike.
  func dropDown(_ id: String, _ label: String, _ items: @escaping () -> [PopItem]) -> some View {
    Button { b.openPopup(items(), from: id) } label: {
      HStack(spacing: 8) { Text(label).lineLimit(1); Image(systemName: "chevron.up.chevron.down").font(.system(size: 10, weight: .semibold)).foregroundStyle(p.dim) }
    }
    .buttonStyle(SecondaryButtonStyle(held: b.popup?.anchor == id)).padTarget(id) { b.openPopup(items(), from: id) }
    .anchorPreference(key: PopupAnchors.self, value: .bounds) { [id: $0] }
  }

  // A card: its header, a note, and its rows (the rows draw their own hairline above them, Launcher.rowLine).
  func card<C: View>(_ header: String? = nil, note: String? = nil, @ViewBuilder _ rows: () -> C) -> some View {
    VStack(alignment: .leading, spacing: 0) {
      if let header { Text(header).font(.system(size: 13, weight: .semibold)).foregroundStyle(p.dim).padding(.horizontal, 16).padding(.top, 12).padding(.bottom, note == nil ? 4 : 2) }
      if let note { Text(note).font(.system(size: 12)).foregroundStyle(p.dim).fixedSize(horizontal: false, vertical: true).padding(.horizontal, 16).padding(.bottom, 6) }
      rows()
    }
    .frame(maxWidth: .infinity, alignment: .leading).panel(p)
  }
  // The hairline over a row that is not its card's first.
  func line<V: View>(_ first: Bool, _ v: V) -> some View {
    VStack(spacing: 0) { if !first { Rectangle().fill(Color.white.opacity(0.08)).frame(height: 1) }; v }
  }

  // A row with a label and a control on the right (a drop-down).
  func choiceRow<C: View>(_ label: String, @ViewBuilder _ control: () -> C) -> some View {
    HStack { Text(label).foregroundStyle(p.text); Spacer(); control() }
      .font(.system(size: 14)).padding(.leading, 16).padding(.trailing, 8).frame(minHeight: 48)
  }

  // A row that runs something: its label, a chevron when it opens a page or a folder.
  func actionRow(_ id: String, _ label: String, chevron: Bool = false, enabled: Bool = true, danger: Bool = false, _ run: @escaping () -> Void) -> some View {
    Button(action: run) {
      HStack(spacing: 8) {
        Text(label).lineLimit(1)
        Spacer()
        if chevron { Image(systemName: "chevron.right").foregroundStyle(p.dim) }
      }
    }.buttonStyle(RowButtonStyle(color: danger ? p.err : nil)).padTarget(id, radius: 0, run).disabled(!enabled)
  }

  // ── The game card's rows: Language (with a choice), Start map (HP1, when an enabled mod adds a map), Mods (HP1, HP2).
  @ViewBuilder var languageRow: some View {
    if b.languageRowShown {
      let langs = b.tabLanguageEntries
      choiceRow(tr("Language")) {
        dropDown("language", langs.first { $0.code == b.tabLanguage }?.label ?? langs.first?.label ?? tr(Launcher.languageDefault)) {
          b.tabLanguageEntries.map { e in PopItem(title: e.label, checked: e.code == b.tabLanguage) { b.setTabLanguage(e.code) } }
        }.disabled(b.playing || b.running || langs.count < 2)
      }
    }
  }
  @ViewBuilder var startMapRow: some View {
    if b.startMapRowShown {
      line(!b.languageRowShown, choiceRow(tr(Launcher.startMapTitle)) {
        let labels = Launcher.startMapLabels(b.startMaps)
        dropDown("startmap", b.startMaps.firstIndex { $0.map == b.startMap }.map { labels[$0] } ?? tr(Launcher.startMapGame)) {
          [PopItem(title: tr(Launcher.startMapGame), checked: b.startMap == nil) { b.startMap = nil }]
            + zip(b.startMaps, Launcher.startMapLabels(b.startMaps)).map { m, l in PopItem(title: l, checked: b.startMap == m.map) { b.startMap = m.map } }
        }.disabled(b.playing)
      })
    }
  }
  // The Mods row of a game page (HP1, HP2; none for HP3, DECISIONS 2026-12-16): a summary that opens the Mods page.
  @ViewBuilder var modsRow: some View {
    if !b.hp3Tab {
      line(!b.languageRowShown && !b.startMapRowShown, Button { b.openMods() } label: {
        HStack(spacing: 8) {
          Text(tr("Mods"))
          Spacer()
          if !b.modsNotice.isEmpty { Image(systemName: "exclamationmark.circle").foregroundStyle(p.warn).accessibilityLabel(tr("Notes")) }
          Text(b.mods.isEmpty ? tr("None") : tr("%@ of %@ on", "\(b.mods.filter(\.enabled).count)", "\(b.mods.count)")).foregroundStyle(p.dim).font(.system(size: 13))
          Image(systemName: "chevron.right").foregroundStyle(p.dim)
        }
      }.buttonStyle(RowButtonStyle()).padTarget("mods", radius: 0) { b.openMods() })
    }
  }
  @ViewBuilder var gameCard: some View { if b.gameRowsShown { card { languageRow; startMapRow; modsRow } } }

  // ── HP1: the game is set up
  var installedView: some View {
    VStack(alignment: .leading, spacing: 0) {
      hero(Launcher.gameTitle(b.edition)) { readyStatus }
      HStack(spacing: 12) {
        Button { b.play() } label: { if b.playing { Text(tr("Playing…")) } else { Label(tr("Play"), systemImage: "play.fill") } }
          .buttonStyle(PrimaryButtonStyle(busy: b.playing)).padTarget("play", primary: true) { b.play() }.keyboardShortcut(.defaultAction).disabled(b.playing)
      }
      .padding(.top, 22)
      gameCard.padding(.top, 26)
    }
  }

  // ── The Mods page of the selected tab (list, order, notes, add, remove, Mods folder)
  var modsView: some View {
    VStack(alignment: .leading, spacing: 0) {
      pageHeader(tr("Mods"), primary: true) { b.modsOpen = false }
      VStack(alignment: .leading, spacing: 10) {
        if b.mods.isEmpty {
          Text(tr(Launcher.noModsText))
            .font(.system(size: 13)).foregroundStyle(p.dim).fixedSize(horizontal: false, vertical: true).padding(16).frame(maxWidth: .infinity, alignment: .leading).panel(p)
        } else {
          ScrollView { VStack(spacing: 0) { ForEach(b.mods) { m in modRow(m) } } }.frame(maxHeight: 220).panel(p)
        }
        if !b.modsNotice.isEmpty {
          HStack(alignment: .top, spacing: 6) {
            Image(systemName: "info.circle").foregroundStyle(p.warn).padding(.top, 1)
            ScrollView { Text(b.modsNotice.joined(separator: "\n")).frame(maxWidth: .infinity, alignment: .leading) }.frame(maxHeight: 64)
          }.font(.system(size: 12)).foregroundStyle(p.dim)
        }
        if b.mods.contains(where: \.enabled) { Text(tr(Launcher.orderHint)).font(.system(size: 12)).foregroundStyle(p.dim) }
        HStack(spacing: 12) {
          Button { b.chooseMods() } label: { Label(tr("Add Mod…"), systemImage: "plus") }.buttonStyle(SecondaryButtonStyle())
            .padTarget("addmod") { b.chooseMods() }.disabled(b.playing || b.addingMod)
          Button { b.openModsFolder() } label: { Label(tr("Open Mods Folder"), systemImage: "folder.badge.plus") }.buttonStyle(SecondaryButtonStyle())
            .padTarget("openmods") { b.openModsFolder() }
          Button { b.loadMods() } label: { Label(tr("Refresh"), systemImage: "arrow.clockwise") }.buttonStyle(SecondaryButtonStyle())
            .padTarget("refresh") { b.loadMods() }
        }
      }
    }
  }

  func modRow(_ m: Launcher.Mod) -> some View {
    let on = b.mods.filter(\.enabled)
    let i = on.firstIndex(of: m)
    let name = m.name, flip = { if let now = b.mods.first(where: { $0.name == name }) { b.setMod(name, !now.enabled) } }
    return HStack(spacing: 10) {
      Toggle(m.name, isOn: Binding(get: { m.enabled }, set: { b.setMod(m.name, $0) })).toggleStyle(.switch).labelsHidden()
        .tint(p.accent).padTarget("mod:" + name, radius: 8, flip).disabled(b.playing)
      if let n = Launcher.orderNumber(b.mods, m) { Text("\(n)").font(.system(size: 12)).foregroundStyle(p.dim).frame(minWidth: 14) }
      VStack(alignment: .leading, spacing: 2) {
        HStack(spacing: 10) {
          Text(m.name).foregroundStyle(m.enabled ? p.text : p.dim).lineLimit(1)
          if m.missing { Text(tr("folder missing")).font(.system(size: 12)).foregroundStyle(p.warn) }
          if let game = b.modsGame, Launcher.runsScripts(game: game, mod: m.name) {   // NOT ORIGINAL (Lua)
            Text(tr("runs scripts")).font(.system(size: 11)).foregroundStyle(p.dim)
              .padding(.horizontal, 8).padding(.vertical, 1).overlay(Capsule().stroke(p.dim.opacity(0.4)))
          }
        }
        // HP2: the line Play refuses with, under the mod
        if b.hp2Tab, let game = b.modsGame, let line = Launcher.newerEngineLine(game: game, mod: m.name) {
          Text(line).font(.system(size: 12)).foregroundStyle(p.warn).fixedSize(horizontal: false, vertical: true)
        }
        if let game = b.modsGame, let line = Launcher.otherGame(game: game, b.hp2Tab ? 2 : 1, mod: m.name) {   // NOT ORIGINAL (Lua)
          Text(line).font(.system(size: 12)).foregroundStyle(p.warn).fixedSize(horizontal: false, vertical: true)
        }
      }
      Spacer()
      if let i {
        Button { b.moveMod(m.name, by: -1) } label: { Image(systemName: "chevron.up").frame(width: 44, height: 44).contentShape(Rectangle()) }
          .buttonStyle(FlatButtonStyle()).foregroundStyle(i > 0 ? p.text : p.dim.opacity(0.4)).padTarget("up:" + name, radius: 8) { b.moveMod(name, by: -1) }
          .disabled(i == 0 || b.playing).accessibilityLabel(tr("Move %@ up", m.name))
        Button { b.moveMod(m.name, by: 1) } label: { Image(systemName: "chevron.down").frame(width: 44, height: 44).contentShape(Rectangle()) }
          .buttonStyle(FlatButtonStyle()).foregroundStyle(i < on.count - 1 ? p.text : p.dim.opacity(0.4)).padTarget("down:" + name, radius: 8) { b.moveMod(name, by: 1) }
          .disabled(i == on.count - 1 || b.playing).accessibilityLabel(tr("Move %@ down", m.name))
      }
      if !m.missing {
        Button { b.removeMod(name) } label: { Image(systemName: "xmark").frame(width: 44, height: 44).contentShape(Rectangle()) }
          .buttonStyle(FlatButtonStyle()).foregroundStyle(p.dim).padTarget("remove:" + name, radius: 8) { b.removeMod(name) }
          .disabled(b.playing).accessibilityLabel(tr("Remove %@", m.name)).help(tr("Remove %@", m.name))
      }
    }
    .font(.system(size: 14)).padding(.horizontal, 12).frame(minHeight: 44)
  }

  // ── Not installed yet / files chosen / installing (every tab: the selected tab's game)
  var setupView: some View {
    VStack(alignment: .leading, spacing: 0) {
      hero(b.hp3Tab ? tr(Hp3Scope.title) : b.hp2Tab ? tr(Launcher.hp2Title) : Launcher.gameTitle(b.edition),
           sub: !setupInstalled && !b.running ? tr("Set up once from your own copy of the game. Nothing of the game is included.") : nil) {
        if b.running { status(tr("Installing…"), p.title) }
        else if b.playing { status(tr("Playing"), p.ok) }
        else if setupInstalled { status(tr("Ready to play"), p.ok) }
        else { status(tr("Not installed"), p.dim, filled: false) }
      }
      if b.running || b.step >= 0 {
        stepsPanel
        if showInstallDir { installDirRow.padding(.top, 12) }   // a refused folder (dest_not_ours): choose another
      } else { dropZone }
      HStack(spacing: 12) {
        if b.running {
          Button(tr("Installing…")) {}.buttonStyle(PrimaryButtonStyle(busy: true)).disabled(true)
        } else if !b.inputs.isEmpty {
          Button(setupInstalled ? tr("Install Again") : tr("Install")) { b.install() }
            .buttonStyle(PrimaryButtonStyle()).padTarget("install", primary: true) { b.install() }.keyboardShortcut(.defaultAction)
            .disabled(b.inputs.isEmpty || b.running || b.playing || b.updating)
            .help(b.playing ? tr("Quit the game first") : "")
          Button(tr("Add more…")) { b.choose() }.buttonStyle(SecondaryButtonStyle(tall: true)).padTarget("addmore") { b.choose() }
          Button(tr("Clear")) { b.inputs = [] }.buttonStyle(SecondaryButtonStyle(tall: true)).padTarget("clear") { b.inputs = [] }
        } else if b.step >= 0 {
          Button(tr("Choose…")) { b.choose() }.buttonStyle(SecondaryButtonStyle(tall: true)).padTarget("choose", primary: true) { b.choose() }
        }
      }
      .padding(.top, 16)
      if b.running {
        Text(tr("You can close the window: the copy resumes next time.")).font(.system(size: 12)).foregroundStyle(p.dim).padding(.top, 10)
      }
    }
  }

  // Before the selected tab's game is installed: where it goes (issue #17; HP1 the data directory's game/, HP2 <HP2Data>/game, HP3
  // <HP3Data>/game by default).
  var showInstallDir: Bool { !setupInstalled && !b.running }
  var installDirRow: some View {
    HStack(spacing: 10) {
      VStack(alignment: .leading, spacing: 2) {
        Text(tr("Install to")).font(.system(size: 12)).foregroundStyle(p.dim)
        Text(b.tabGameURL.path).font(.system(size: 12.5)).foregroundStyle(p.text).lineLimit(1).truncationMode(.middle)
      }
      Spacer(minLength: 4)
      Button(tr("Install location…")) { b.chooseInstallDir() }.buttonStyle(SecondaryButtonStyle()).padTarget("installdir") { b.chooseInstallDir() }
    }
  }

  var dropZone: some View {
    VStack(spacing: 8) {
      if b.inputs.isEmpty {
        Image(systemName: "opticaldisc").font(.system(size: 26, weight: .light)).foregroundStyle(p.title)
        Text(tr("Drop your copy of the game here")).font(.system(size: 16, weight: .semibold)).foregroundStyle(p.text)
        Text(tr("Installed game folder, game CD, disc image (.iso, .bin/.cue, .mdf), installer (Setup.exe) or .zip"))
          .font(.system(size: 13)).foregroundStyle(p.dim).multilineTextAlignment(.center).frame(maxWidth: 380)
        Button(tr("Choose…")) { b.choose() }.buttonStyle(PrimaryButtonStyle()).padTarget("choose", primary: true) { b.choose() }
          .keyboardShortcut(.defaultAction).padding(.top, 6)
      } else {
        ScrollView {
          VStack(alignment: .leading, spacing: 6) {
            ForEach(b.inputs, id: \.self) { u in
              Label(u.lastPathComponent, systemImage: "doc.fill").foregroundStyle(p.text).lineLimit(1).truncationMode(.middle)
            }
          }.frame(maxWidth: .infinity, alignment: .leading)
        }.frame(maxHeight: 120)
      }
      if showInstallDir { Rectangle().fill(Color.white.opacity(0.08)).frame(height: 1).padding(.top, 6); installDirRow }   // inside the zone: the Install buttons below stay in view
    }
    .frame(maxWidth: .infinity).padding(16)   // files chosen: as tall as its list, Install stays in view
    .background(RoundedRectangle(cornerRadius: 14).fill(dropping ? p.accent.opacity(0.10) : p.surface))
    .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(dropping ? p.accent : p.stroke, style: StrokeStyle(lineWidth: 1.5, dash: [7, 5])))
    .padding(.top, 20)
  }

  // The four HP1Setup steps: icon + text (not colour alone); the bar while copying/checking.
  var stepsPanel: some View {
    VStack(alignment: .leading, spacing: 0) {
      ForEach(Array(steps.enumerated()), id: \.offset) { i, s in
        let done = i < b.step, now = i == b.step && b.running
        HStack(spacing: 10) {
          Image(systemName: done ? "checkmark" : (now ? "circle.dotted" : (i == b.step ? "xmark" : "circle")))
            .foregroundStyle(done ? p.ok : (now ? p.title : (i == b.step ? p.err : p.dim))).frame(width: 16)
          Text(tr(s.text)).font(.system(size: 14, weight: now ? .semibold : .regular)).foregroundStyle(now ? p.text : p.dim)
        }
        .frame(height: 34).accessibilityElement(children: .combine)
      }
      if steps.indices.contains(b.step) && !["find", "unpack"].contains(steps[b.step].key) && b.running {
        ProgressView(value: b.progress).tint(p.accent).padding(.top, 10)
        HStack { Spacer(); Text("\(Int(b.progress * 100))%") }.font(.system(size: 12)).foregroundStyle(p.dim).padding(.top, 4)
      }
    }
    .padding(16).frame(maxWidth: .infinity, alignment: .leading).panel(p)
    .padding(.top, 20)
  }

  // ── HP3 (as launcher/Desktop/MainWindow.Hp3.cs RefreshHp3): off, the title alone; on, the game it plays (the installed
  // copy or the chosen folder; without one: setupView), Play and the game card (Language; no Mods page)
  var hp3View: some View {
    if !Hp3Release.available { return AnyView(hero(tr(Hp3Release.title)) { status(tr("Not in this build"), p.dim, filled: false) }) }
    let root = b.hp3RootPath ?? ""
    return AnyView(VStack(alignment: .leading, spacing: 0) {
      hero(tr(Hp3Scope.title)) { readyStatus }
      HStack(spacing: 12) {
        Button { b.hp3Play(root) } label: { if b.playing { Text(tr("Playing…")) } else { Label(tr("Play"), systemImage: "play.fill") } }
          .buttonStyle(PrimaryButtonStyle(busy: b.playing)).padTarget("play", primary: true) { b.hp3Play(root) }.keyboardShortcut(.defaultAction).disabled(b.playing)
      }
      .padding(.top, 22)
      gameCard.padding(.top, 26)
    })
  }

  // ── HP2: HP2's own front end (Main Menu, New Game, Load Game; its Options are the game's own menu, author 2026-11-16), its page flow from Hp2FrontEnd.
  var hp2View: some View {
    VStack(alignment: .leading, spacing: 0) {
      if let root = b.hp2RootPath {
        let section = "IDDIALOG_FrontEndPage" + (b.hp2Page == "Main" ? "MainMenu" : b.hp2Page)
        let L = { (k: String) in _ = b.tabLanguageVersion; return Hp2FrontEnd.ui("Startup", section, k) }
        if b.hp2Page == "Main" { hp2Main(L) } else { hp2Page(L) }
      }
    }
  }

  // The tab is in the launcher's language (buttons author 2026-12-19, like Play; the pages 2026-12-20).
  // The original's two game choices in its order; the accent (the primary) is Load Game when a slot is used, else New Game.
  func hp2Main(_ L: @escaping (String) -> String) -> some View {
    let used = b.hp2Slots.filter(\.used).count
    let loadFirst = used > 0
    return VStack(alignment: .leading, spacing: 0) {
      hero(tr(Launcher.hp2Title)) {
        readyStatus
        Text(Tr.savedGames(used))
      }
      // The original's IDC_Instructions is not shown here (both launchers): it sends the player to an Options button the launcher has not.
      HStack(spacing: 12) {
        hp2Choice("newgame", tr("New Game"), primary: !loadFirst) { b.hp2Page = "NewGame" }
        hp2Choice("loadgame", tr("Load Game"), primary: loadFirst) { b.hp2Page = "LoadGame" }
      }
      .padding(.top, 22)
      gameCard.padding(.top, 26)   // as HP1's (installedView)
    }
  }

  @ViewBuilder func hp2Choice(_ id: String, _ title: String, primary: Bool, _ go: @escaping () -> Void) -> some View {
    if primary { Button(title, action: go).buttonStyle(PrimaryButtonStyle()).padTarget(id, primary: true, go).keyboardShortcut(.defaultAction).disabled(b.playing) }
    else { Button(title, action: go).buttonStyle(SecondaryButtonStyle(tall: true)).padTarget(id, go).disabled(b.playing) }
  }

  func hp2Page(_ L: @escaping (String) -> String) -> some View {
    let load = b.hp2Page == "LoadGame"
    return VStack(alignment: .leading, spacing: 0) {
      pageHeader(L("IDC_Title"), primary: !b.hp2Slots.contains { !b.playing && ($0.used || !load) }) { b.hp2Page = "Main" }
      if !L("IDC_Instructions").isEmpty && L("IDC_Instructions") != "IDC_Instructions" {
        Text(L("IDC_Instructions")).font(.system(size: 13)).foregroundStyle(p.dim).fixedSize(horizontal: false, vertical: true)
      }
      hp2SlotsGrid(L).padding(.top, 16)
    }
  }

  // 3×2 slots with the save's own thumbnail; empty ones dashed (inert for Load, selectable for New Game). Focus starts on
  // the first slot that can be chosen, else on Back (as Desktop).
  func hp2SlotsGrid(_ L: @escaping (String) -> String) -> some View {
    let load = b.hp2Page == "LoadGame"
    let first = b.hp2Slots.first { $0.used || !load }?.n
    return LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 14), count: 3), spacing: 14) {
      ForEach(b.hp2Slots, id: \.n) { s in
        // The card (author 2026-11-16, both launchers): the save's thumbnail fills it (aspect-fill, cropped, clipped to the
        // rounded corners) and the label sits on it at the bottom over a dark scrim (text >= 4.5:1 on any picture).
        Button { b.hp2Click(s) } label: {
          ZStack(alignment: .bottomLeading) {
            if s.used, let t = s.thumb, let h = Hp2FrontEnd.Files(Launcher.hp2SaveDir).host(t), let img = NSImage(contentsOfFile: h) {
              Image(nsImage: img).resizable().aspectRatio(contentMode: .fill).frame(maxWidth: .infinity, maxHeight: .infinity).clipped()
            } else if !s.used {
              Text(L("IDC_SlotEmpty")).font(.system(size: 13)).foregroundStyle(p.dim).frame(maxWidth: .infinity, maxHeight: .infinity).padding(.bottom, 24)
            }   // used, no readable thumbnail: the label alone, as the original's empty bitmap
            if s.used {
              LinearGradient(stops: [.init(color: .black.opacity(0), location: 0), .init(color: .black.opacity(0.8), location: 0.55), .init(color: .black.opacity(0.85), location: 1)],
                             startPoint: .top, endPoint: .bottom).frame(height: 64)
            }
            Text(Hp2FrontEnd.label(s, empty: L("IDC_SlotEmpty"), used: L("IDC_SlotUsed")))
              .font(.system(size: 13, weight: .semibold)).foregroundStyle(s.used ? p.text : p.dim).padding(.horizontal, 10).padding(.bottom, 9)
          }
          .frame(maxWidth: .infinity).frame(height: 140)
          .background(RoundedRectangle(cornerRadius: 14).fill(s.used ? p.surface : .clear))
          .clipShape(RoundedRectangle(cornerRadius: 14))
          .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(p.stroke, style: StrokeStyle(lineWidth: 1, dash: s.used ? [] : [5, 4])))
          .contentShape(Rectangle())
        }
        .buttonStyle(FlatButtonStyle(radius: 14)).padTarget("slot\(s.n)-\(s.used)", primary: s.n == first, radius: 14) { b.hp2Click(s) }
        .disabled(b.playing || (load && !s.used))
      }
    }
  }

  // ── Settings (the mockups' page of cards): Game | Files, Launcher | Reset and remove — the same groups on every tab
  // (Launcher.settingsGroups owns the rows of Files, Launcher and Reset; the HP3 build without HP3: the Launcher card only).
  var settingsView: some View {
    let g = b.settingsGroups()
    let game = !(b.hp3Tab && !Hp3Release.available)
    return VStack(alignment: .leading, spacing: 0) {
      pageHeader(tr("Settings"), primary: true) { b.closeSettings() }
      HStack(alignment: .top, spacing: 16) {
        VStack(spacing: 14) {
          if game && (b.gameRowsShown || b.tabEditionNote != nil) { card(tr("Game"), note: b.tabEditionNote) { languageRow; startMapRow; modsRow } }
          ForEach(g.filter { $0.key == "launcher" }, id: \.key) { grp in settingsCard(grp) }
        }
        VStack(spacing: 14) { ForEach(g.filter { $0.key != "launcher" }, id: \.key) { grp in settingsCard(grp) } }
      }
    }
  }

  // ── The Data folder page (issue #28; launcher/Desktop MainWindow.Data.cs has the same): where the data is, Open / Change /
  // back to the default, portable mode on or off; a running move in place of the cards, with its progress and a Cancel.
  var dataView: some View {
    let loc = b.shownLocation, busy = b.running || b.playing
    return VStack(alignment: .leading, spacing: 0) {
      pageHeader(tr("Data folder"), primary: true) { b.closeData() }
      if let m = b.dataMove {
        VStack(alignment: .leading, spacing: 0) {
          Text(tr("Moving data")).font(.system(size: 14, weight: .semibold)).foregroundStyle(p.text).padding(.bottom, 6)
          Text(DataTexts.status(step: m.step, percent: m.percent, bytes: b.dataBytes)).font(.system(size: 14)).foregroundStyle(p.text)
          ProgressView(value: DataTexts.bar(step: m.step, percent: m.percent)).tint(p.accent).padding(.top, 10).padding(.bottom, 14)
          if m.step == "copy" || m.step == "verify" {
            Button(tr("Cancel")) { b.cancelDataMove() }.buttonStyle(SecondaryButtonStyle()).padTarget("data:cancel", primary: true) { b.cancelDataMove() }
          }
        }
        .padding(16).frame(maxWidth: .infinity, alignment: .leading).panel(p)
      } else {
        HStack(alignment: .top, spacing: 16) {
          card(tr("Location"), note: tr(DataTexts.where_(loc.mode))) {
            Text(loc.root).font(.system(size: 14)).foregroundStyle(p.text).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
              .padding(.horizontal, 16).padding(.bottom, 10)
            line(false, actionRow("data:open", tr("Open Data Folder"), chevron: true) { b.open(Launcher.dataURL) })
            line(false, actionRow("data:change", tr("Change Folder…"), chevron: true, enabled: !busy) { b.chooseDataFolder() })
            if loc.mode == "custom" { line(false, actionRow("data:default", tr("Use the Default Folder…"), enabled: !busy) { b.changeData(mode: "default", target: nil) }) }
          }
          card(tr("Portable mode"), note: tr("Keeps games, saves and settings in a folder next to the launcher, so HPEngine runs from a USB stick or an external drive.")) {
            line(false, actionRow("data:portable", tr(loc.mode == "portable" ? "Turn Off Portable Mode…" : "Turn On Portable Mode…"), enabled: !busy) {
              b.changeData(mode: loc.mode == "portable" ? "default" : "portable", target: nil) })
          }
        }
      }
    }
  }

  func settingsCard(_ grp: Launcher.SettingsGroup) -> some View {
    card(grp.title) {
      ForEach(Array(grp.rows.enumerated()), id: \.offset) { i, r in
        if r.id == "uilanguage" {
          line(i == 0, choiceRow(r.title) {
            dropDown("uilanguage", Tr.choiceLabel(b.uiLanguage)) {
              Tr.choices.map { c in PopItem(title: Tr.choiceLabel(c), checked: c == b.uiLanguage) { b.setUILanguage(c) } }
            }
          })
        } else if r.id == "datafolder" {
          line(i == 0, Button(action: r.run) {
            HStack(spacing: 8) {
              Text(r.title).lineLimit(1)
              Spacer()
              Text(tr(DataTexts.mode(b.shownLocation.mode))).foregroundStyle(p.dim).font(.system(size: 13))
              Image(systemName: "chevron.right").foregroundStyle(p.dim)
            }
          }.buttonStyle(RowButtonStyle()).padTarget("set:" + r.id, radius: 0, r.run))
        } else {
          line(i == 0, actionRow("set:" + r.id, r.title, chevron: r.chevron, enabled: r.enabled, danger: r.destructive, r.run))
        }
      }
    }
  }
}

// A Launcher in a fixed state for the offscreen checks (no disk is read for it).
@MainActor func stateLauncher(_ hp2Root: String?) -> Launcher {
  let b = Launcher()
  b.installed = true; b.edition = "UK 1.1: exact"; b.newer = nil; b.error = nil; b.warning = nil; b.inputs = []; b.step = -1
  b.mods = []; b.modsNotice = []; b.languageList = []; b.language = nil; b.startMaps = []; b.hp2RootPath = hp2Root; b.hp3RootPath = nil
  b.settingsOpen = false; b.uiLanguage = nil; b.stateTabInstalled = false
  // the shots fixed (HPENGINE_LAUNCHER_SHOT: the index in each tab's set, default the first)
  let k = Int(ProcessInfo.processInfo.environment["HPENGINE_LAUNCHER_SHOT"] ?? "") ?? 0
  b.shots = Shots.sets.map { $0[k % $0.count] }
  b.hp2Slots = (1...6).map { Hp2FrontEnd.Slot(n: $0, dir: "Slot\($0)", used: $0 <= 2, thumb: $0 <= 2 ? "Slot\($0)\\Save0.bmp" : nil) }
  return b
}
// The window's view, laid out offscreen (no window): the pad targets it registers reach the Launcher (onPreferenceChange).
@MainActor var offscreenWindows: [NSWindow] = []
@MainActor func offscreen(_ b: Launcher) -> NSHostingView<MainView> {
  let v = NSHostingView(rootView: MainView(b: b, live: false))
  v.appearance = NSAppearance(named: .darkAqua)
  v.frame = NSRect(x: 0, y: 0, width: 960, height: 600)
  // In a borderless window that is never ordered on screen: a ScrollView scrolls (ScrollViewReader) only inside a window.
  let w = NSWindow(contentRect: v.frame, styleMask: [.borderless], backing: .buffered, defer: true)
  w.isReleasedWhenClosed = false; w.contentView = v; offscreenWindows.append(w)
  settle(v)
  return v
}
@MainActor func settle(_ v: NSView) {
  for _ in 0..<4 { v.layoutSubtreeIfNeeded(); RunLoop.main.run(until: Date().addingTimeInterval(0.01)) }
}

// The pad on the window's view, offscreen, through the same Launcher.pad the poller calls (Launcher --pad-check): which
// target has focus after each press. No game starts and no folder is touched (the presses avoid Play and the tabs).
@MainActor func padCheck() {
  _ = NSApplication.shared
  // the release switch off: the HP2 tab is no target (no pad RB, no click); then the preview build for the rest
  Hp2Release.available = false
  do { let b = stateLauncher(nil); _ = offscreen(b); b.pad(PadMap.rb); print("hp2_off: tab2_target=\(b.target("tab2") == nil ? 0 : 1) hp2Tab=\(b.hp2Tab ? 1 : 0)") }
  Hp2Release.available = true
  let b = stateLauncher("/nonexistent-hp2")
  b.mods = [Launcher.Mod(name: "Alpha", enabled: true, missing: false), Launcher.Mod(name: "Beta", enabled: false, missing: false)]
  let v = offscreen(b)
  func say(_ what: String) { print("\(what): focus=\(b.padFocus ?? "-") ring=\(b.padUsed ? 1 : 0) mods=\(b.modsOpen ? 1 : 0) settings=\(b.settingsOpen ? 1 : 0) popup=\(b.popup == nil ? 0 : 1) page=\(b.hp2Page)") }
  func press(_ n: String, _ button: Int) { b.pad(button); settle(v); say(n) }
  say("start")
  press("up", PadMap.up); press("down", PadMap.down); press("down", PadMap.down)
  press("a_on_mods", PadMap.a); press("right", PadMap.right); press("b", PadMap.b)
  press("start", PadMap.start); press("down", PadMap.down); press("b", PadMap.b)
  b.hp2Tab = true; b.hp2Page = "Main"; settle(v); say("hp2")
  press("y_on_hp2", PadMap.y); press("a_on_load", PadMap.a); press("right", PadMap.right); press("b", PadMap.b)
  b.hp2RootPath = nil; b.edition = nil; settle(v); say("hp2_setup")
  b.inputs = [URL(fileURLWithPath: "/Volumes/HP2")]; settle(v); say("hp2_files")
  b.running = true; b.step = 3; settle(v); press("lb_while_installing", PadMap.lb)
  print("installing_tab: hp2Tab=\(b.hp2Tab ? 1 : 0)")   // LB does not switch the game while a setup runs
  b.running = false; b.step = -1; b.inputs = []; b.hp2RootPath = "/nonexistent-hp2"
  b.hp2Tab = false; b.error = "e1"; b.hp2Error = "e2"; settle(v)
  let had = b.target("dismiss") != nil
  b.padFocus = "dismiss"; b.pad(PadMap.b); settle(v)
  print("banner_b: dismiss_target=\(had ? 1 : 0) hp1=\(b.error ?? "-") hp2=\(b.hp2Error ?? "-") dismiss_after=\(b.target("dismiss") == nil ? 0 : 1)")
  print("gamecontroller: \(GCController.controllers().count) controller(s), read \(Launcher.readPad().map { "\($0)" } ?? "none")")
}

// Offscreen pictures of the window's states (no window is opened): Launcher --render-states <out dir> [HP2 root].
@MainActor func renderStates(to dir: String, hp2Root: String?) {
  // Synthetic thumbnails (plain gradients, no game image) for the two used slots, in a temporary save folder.
  let thumbs = FileManager.default.temporaryDirectory.appendingPathComponent("hpengine-render-\(UUID().uuidString)")
  defer { try? FileManager.default.removeItem(at: thumbs) }
  for n in 1...2 {
    let img = NSImage(size: NSSize(width: 128, height: 96), flipped: false) { r in
      NSGradient(colors: [NSColor(red: 0.54, green: 0.44, blue: 0.33, alpha: 1), NSColor(red: 0.17, green: 0.23, blue: 0.15, alpha: 1), NSColor(red: 0.08, green: 0.02, blue: 0.04, alpha: 1)])?.draw(in: r, angle: -35)
      return true
    }
    let d = thumbs.appendingPathComponent("Slot\(n)")
    try? FileManager.default.createDirectory(at: d, withIntermediateDirectories: true)
    if let t = img.tiffRepresentation, let png = NSBitmapImageRep(data: t)?.representation(using: .bmp, properties: [:]) { try? png.write(to: d.appendingPathComponent("Save0.bmp")) }
  }
  Launcher.renderSaveDir = thumbs.path
  _ = NSApplication.shared
  NSApp.appearance = NSAppearance(named: .darkAqua)
  registerTitleFont()
  // HPENGINE_LAUNCHER_LANG=<code> (Tr.codes): that UI language (the pictures mac_<code>_<state>.png), else English (mac_<state>.png)
  Tr.lang = Tr.codes.first { $0 == ProcessInfo.processInfo.environment["HPENGINE_LAUNCHER_LANG"] } ?? "en"
  let prefix = Tr.lang == "en" ? "mac_" : "mac_" + Tr.lang + "_"
  func shot(_ name: String, modsOpen: Bool = false, _ set: (Launcher) -> Void, then: ((Launcher) -> Void)? = nil) {
    Hp2Release.available = true; Hp3Release.available = true   // as released (1.3.x): every tab on
    let b = stateLauncher(hp2Root)
    if name.hasPrefix("hp2") || name.hasPrefix("hp3") { b.edition = nil }   // an HP2 / HP3 edition only where a shot sets one
    b.modsOpen = modsOpen
    set(b)
    let v = offscreen(b)
    if let then { then(b); settle(v) }
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 1920, pixelsHigh: 1200, bitsPerSample: 8, samplesPerPixel: 4,
                               hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    rep.size = v.bounds.size
    v.cacheDisplay(in: v.bounds, to: rep)
    let out = URL(fileURLWithPath: dir).appendingPathComponent(prefix + name + ".png")
    do { try rep.representation(using: .png, properties: [:])!.write(to: out); print(out.path) } catch { print("FAIL \(out.path): \(error)") }
  }
  let mods = [Launcher.Mod(name: "HD Textures", enabled: true, missing: false), Launcher.Mod(name: "Map Pack", enabled: true, missing: false),
              Launcher.Mod(name: "Classic HUD", enabled: false, missing: false), Launcher.Mod(name: "Fast Spells", enabled: false, missing: false),
              Launcher.Mod(name: "Widescreen", enabled: false, missing: false)]
  let multi = [Launcher.LanguageChoice(code: "eng", label: "English", folder: nil), Launcher.LanguageChoice(code: "rus", label: "Russian", folder: "1"),
               Launcher.LanguageChoice(code: "swe", label: "Swedish", folder: "2")]
  let hp3Root = "/Applications/HPEngine/HP3Data/game"
  let newer: Launcher.Release = (version: "1.3.3", page: URL(string: "https://example.invalid/release")!, zip: nil, sig: nil)
  // Every tab: its game page, its Settings page, not set up, files chosen, installing, a failed setup, a game error.
  shot("hp1_main") { b in b.mods = mods }
  shot("hp1_main_update") { b in b.mods = mods; b.newer = newer }
  shot("hp1_settings") { b in b.mods = mods; b.settingsOpen = true; b.startMaps = [Launcher.StartMap(mod: "Map Pack", map: "Hogsmeade")] }
  shot("hp1_multilingual_error") { b in
    b.edition = "UK 1.1: modified"
    b.languageList = ["dan": "Danish", "eng": "English", "fin": "Finnish", "nor": "Norwegian", "swe": "Swedish"].sorted { $0.value < $1.value }
      .map { Launcher.LanguageChoice(code: $0.key, label: $0.value, folder: $0.key == "eng" ? nil : "1") }
    b.mods = mods; b.startMaps = [Launcher.StartMap(mod: "Map Pack", map: "Hogsmeade")]
    b.modsNotice = ["Slot 2 was saved with other mods: loading it may restart its level with the progress you had when you entered it."]
    b.error = Launcher.errorBanner(["[Crash] Missing package \"HP_Menu\"."], code: 1)
    b.runError = b.error
  }
  // the data folder and portable mode (issue #28): the page (this run's own location), a move in progress
  let user = DataLocation.Resolved(mode: "default", root: "~/Library/Application Support/HPEngine", problem: nil)
  let external = DataLocation.Resolved(mode: "custom", root: "/Volumes/Games/HPEngine", problem: nil)
  shot("data_default") { b in b.dataOpen = true; b.shownLocation = user }
  shot("data_custom") { b in b.dataOpen = true; b.shownLocation = external }
  shot("data_portable") { b in b.dataOpen = true; b.shownLocation = DataLocation.Resolved(mode: "portable", root: "/Volumes/USB STICK/HPEngine/PortableData", problem: nil) }
  shot("data_moving") { b in b.dataOpen = true; b.shownLocation = user; b.dataBytes = 3865470566; b.dataMove = (step: "copy", percent: 39) }
  for (name, loc) in [("data_missing", DataLocation.Resolved(mode: "custom", root: external.root, problem: "missing")),
                      ("data_readonly", DataLocation.Resolved(mode: "portable", root: "/Volumes/USB STICK/HPEngine/PortableData", problem: "readonly"))] {
    let v = NSHostingView(rootView: DataProblemView(loc: loc))
    v.appearance = NSAppearance(named: .darkAqua); v.frame = NSRect(origin: .zero, size: v.fittingSize); v.layoutSubtreeIfNeeded()
    let rep = v.bitmapImageRepForCachingDisplay(in: v.bounds)!
    v.cacheDisplay(in: v.bounds, to: rep)
    let out = URL(fileURLWithPath: dir).appendingPathComponent(prefix + name + ".png")
    do { try rep.representation(using: .png, properties: [:])!.write(to: out); print(out.path) } catch { print("FAIL \(out.path): \(error)") }
  }
  shot("hp1_settings_multilingual") { b in b.edition = "UK 1.1: modified"; b.languageList = multi; b.mods = mods; b.settingsOpen = true }
  shot("hp1_mods", modsOpen: true) { b in
    b.mods = [Launcher.Mod(name: "Old Mod", enabled: true, missing: true)] + mods
    b.modsNotice = ["Slot 2 was saved with other mods: loading it may restart its level with the progress you had when you entered it.",
                    "Map Pack and HD Textures both have Textures/Hogwarts.utx: the game uses Map Pack's (later in the order)"]
  }
  shot("hp1_no_game") { b in b.installed = false; b.edition = nil }
  shot("hp1_files_chosen") { b in
    b.installed = false; b.edition = nil
    b.inputs = [URL(fileURLWithPath: "/Volumes/HARRY_POTTER"), URL(fileURLWithPath: "/Volumes/USB/HP1_Setup.exe")]
  }
  shot("hp1_installing") { b in
    b.installed = false; b.running = true; b.step = 3; b.progress = 0.64; b.inputs = [URL(fileURLWithPath: "/Volumes/HARRY_POTTER")]
  }
  shot("hp1_install_failed") { b in
    b.installed = false; b.edition = nil; b.step = 2; b.inputs = [URL(fileURLWithPath: "/Volumes/HARRY_POTTER")]
    b.error = "Some game files are missing or damaged: Maps/Hogwarts_Grounds.unr."
  }
  let crash = ["[Crash] unhandled exception: System.IO.InvalidDataException: package HP_Menu: bad header"]
  shot("hp1_error_banner_focus", { b in b.mods = mods; b.padConnected = true; b.error = Launcher.errorBanner(crash, code: 134); b.runError = b.error },
       then: { b in b.padFocus = "dismiss"; b.padUsed = true })
  shot("hp2_main") { b in b.hp2Tab = true }
  shot("hp2_main_no_saves") { b in b.hp2Tab = true; b.hp2Slots = b.hp2Slots.map { Hp2FrontEnd.Slot(n: $0.n, dir: $0.dir, used: false, thumb: nil) } }
  shot("hp2_settings") { b in b.hp2Tab = true; b.settingsOpen = true }
  shot("hp2_load_game") { b in b.hp2Tab = true; b.hp2Page = "LoadGame" }
  shot("hp2_new_game") { b in b.hp2Tab = true; b.hp2Page = "NewGame" }
  shot("hp2_mods", modsOpen: true) { b in b.hp2Tab = true; b.mods = Array(mods.prefix(2)) }
  shot("hp2_no_folder") { b in b.hp2Tab = true; b.hp2RootPath = nil }
  shot("hp2_files_chosen") { b in b.hp2Tab = true; b.hp2RootPath = nil; b.inputs = [URL(fileURLWithPath: "/Volumes/HP2")] }
  shot("hp2_installing") { b in b.hp2Tab = true; b.hp2RootPath = nil; b.running = true; b.step = 3; b.progress = 0.64; b.edition = "EN: supported"; b.inputs = [URL(fileURLWithPath: "/Volumes/HP2")] }
  shot("hp2_error_banner_no_map") { b in
    b.hp2Tab = true; b.hp2Error = Launcher.errorBanner(["[Map] there is no map \"nosuch\": no Maps/nosuch.unr in the game or in an enabled mod"], code: 6); b.hp2RunError = b.hp2Error
  }
  shot("hp2_load_pad", { b in b.hp2Tab = true; b.hp2Page = "LoadGame"; b.padConnected = true }, then: { b in b.pad(PadMap.right) })
  shot("hp3_main") { b in b.hp3Tab = true; b.hp3RootPath = hp3Root }
  shot("hp3_settings") { b in b.hp3Tab = true; b.hp3RootPath = hp3Root; b.settingsOpen = true }
  shot("hp3_not_set_up") { b in b.hp3Tab = true }
  shot("hp3_files_chosen") { b in b.hp3Tab = true; b.inputs = [URL(fileURLWithPath: "/Volumes/HPPOA/HPPOA_RU.iso")] }
  shot("hp3_installing") { b in
    b.hp3Tab = true; b.running = true; b.step = 3; b.progress = 0.64; b.edition = "RU EA: supported"
    b.inputs = [URL(fileURLWithPath: "/Volumes/HPPOA/HPPOA_RU.iso")]
  }
  shot("hp3_install_failed") { b in
    b.hp3Tab = true; b.step = 2; b.inputs = [URL(fileURLWithPath: "/Volumes/HARRY_POTTER")]
    b.hp3Error = "This is Harry Potter and the Philosopher's Stone (2001). Install it on the launcher's Harry Potter 1 tab; here Harry Potter and the Prisoner of Azkaban (PC, 2004) is installed."
  }
  shot("hp3_error_banner") { b in
    b.hp3Tab = true; b.hp3RootPath = hp3Root
    b.hp3Error = Launcher.errorBanner(["[Crash] unhandled exception: System.IO.InvalidDataException: package Engine: bad header"], code: 134); b.hp3RunError = b.hp3Error
  }
  // Interaction states (no pointer offscreen: forcedLooks gives a target the hover / pressed look): hover, press, pad
  // focus, and each list open at its control with an item under the pointer.
  shot("polish_hover") { b in b.mods = mods; b.forcedLooks = ["play": 1, "menu": 1, "mods": 1] }
  shot("polish_pressed") { b in b.mods = mods; b.forcedLooks = ["play": 2, "mods": 2] }
  shot("polish_focus", { b in b.mods = mods; b.padConnected = true }, then: { b in b.pad(PadMap.down) })
  shot("polish_language_open", { b in b.languageList = multi; b.mods = mods; b.forcedLooks = ["pop2": 1] }, then: { b in b.target("language")?.run() })
  shot("polish_uilanguage_open", { b in b.settingsOpen = true; b.forcedLooks = ["pop1": 1] }, then: { b in b.target("uilanguage")?.run() })
  shot("polish_startmap_open", { b in b.mods = mods; b.settingsOpen = true; b.startMaps = [Launcher.StartMap(mod: "Map Pack", map: "Hogsmeade"), Launcher.StartMap(mod: "Map Pack", map: "Diagon")]; b.forcedLooks = ["pop1": 2] },
       then: { b in b.target("startmap")?.run() })
  shot("polish_playing") { b in b.playing = true }
}

// A long list offscreen (Launcher --popup-check): the Start map list of 30 maps opens at its choice, End / Home / a page /
// type-ahead / the d-pad move the focus, and its scroller follows: where it stands (top, mid, end) after each step.
@MainActor func popupCheck() {
  _ = NSApplication.shared
  Hp2Release.available = false
  let b = stateLauncher(nil)
  b.startMaps = (1...30).map { Launcher.StartMap(mod: "Pack", map: String(format: "Map%02d", $0)) }
  let v = offscreen(b)
  // ordered in, far off every screen and never key: real mouse and wheel events reach the list only in an ordered window
  v.window?.setFrameOrigin(NSPoint(x: -30000, y: -30000)); v.window?.orderBack(nil); settle(v)
  func scrollers(_ v: NSView) -> [NSScrollView] { ((v as? NSScrollView).map { [$0] } ?? []) + v.subviews.flatMap(scrollers) }
  func line(_ step: String) {
    settle(v)
    // the list's scroller: the one whose content is taller than it
    // the list's scroller (the second: the window's own page is the first); its offset, and whether the last item is in view
    let sv = scrollers(v).dropFirst().first, total = CGFloat(b.popup?.items.count ?? 0) * 40 + 4   // the last item's bottom (under the 4 pt inset)
    let at = sv.map { "\(Int($0.contentView.bounds.minY))+\(Int($0.contentView.bounds.height)) last_in_view=\($0.contentView.bounds.maxY >= total - 1 ? 1 : 0)" } ?? "-"
    let title = b.padFocus.flatMap { Int($0.dropFirst(3)) }.flatMap { i in b.popup.map { $0.items[i].title } } ?? "-"
    // the indicator's offset (what it is drawn from) against the list's: 1 when it stands where the list is
    let ind = sv.map { Int(b.listOffset) == Int($0.contentView.bounds.minY) ? "1" : "0(\(Int(b.listOffset)))" } ?? "-"
    print("\(step): focus=\(title) popup=\(b.popup == nil ? 0 : 1) scroll=\(at.isEmpty ? "-" : at) ind=\(ind)")
  }
  b.target("startmap")?.run(); line("open")
  b.moveTo(Int.max); line("end")
  b.moveTo(0); line("home")
  b.moveBy(Launcher.page); line("page_down")
  b.typeAhead("m"); line("type_m")
  for _ in 0..<15 { b.pad(PadMap.down) }; line("pad_down_15")
  // the indicator dragged: to the middle, the end, the top (the same Launcher.dragList the gesture calls)
  for (name, f) in [("drag_mid", 0.5), ("drag_end", 1.0), ("drag_top", 0.0)] as [(String, CGFloat)] {
    b.dragList(f); line(name)
  }
  // a real mouse drag on the indicator's track (the window's event path into the SwiftUI gesture): from its top to its bottom
  if let sv = scrollers(v).dropFirst().first, let w = v.window {
    let r = sv.convert(sv.bounds, to: nil), x = r.maxX - 5
    func mouse(_ t: NSEvent.EventType, _ y: CGFloat) {
      w.sendEvent(NSEvent.mouseEvent(with: t, location: NSPoint(x: x, y: y), modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                     windowNumber: w.windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1)!)
      settle(v)
    }
    mouse(.leftMouseDown, r.maxY - 2); for k in 1...8 { mouse(.leftMouseDragged, r.maxY - 2 - CGFloat(k) * (r.height - 4) / 8) }
    mouse(.leftMouseUp, r.minY + 2); line("mouse_drag_down")
  }
  b.pad(PadMap.a); line("pad_a")
  print("chosen=\(b.startMap ?? "-")")
}

// Command-line checks never start the app (and never open a window): any first argument starting with "--".
@main enum Entry {
  static func main() {
    let a = CommandLine.arguments
    guard a.count > 1, a[1].hasPrefix("--") else { LauncherApp.main(); return }
    switch a[1] {
    case "--verify-update" where a.count == 6:
      guard let sig = FileManager.default.contents(atPath: a[3]), let key = Data(base64Encoded: a[4]) else { print("FAIL no sig or key"); exit(1) }
      switch Launcher.verifiedApp(zip: URL(fileURLWithPath: a[2]), sig: sig, key: key, version: a[5]) {
      case .success(let app): print("OK \(app.path)"); exit(0)
      case .failure(let e): print("FAIL \(e.text)"); exit(1)
      }
    case "--pick-release" where a.count == 4:
      let rels = FileManager.default.contents(atPath: a[2]).flatMap { try? JSONSerialization.jsonObject(with: $0) as? [[String: Any]] }
      guard let rels else { print("FAIL feed"); exit(1) }
      if let r = Launcher.pick(rels, current: a[3]) { print("\(r.version) zip=\(r.zip?.lastPathComponent ?? "-") sig=\(r.sig?.lastPathComponent ?? "-")") }
      else { print("none") }
      exit(0)
    case "--remove-game" where ["keep", "all"].contains(a.count > 3 ? a[3] : "") && (a.count == 4 || (a.count == 5 && a[4] == "fail-after-marker")):
      // Deletes (no Trash) so launcher/test_update.sh can check the result; "fail-after-marker" simulates a failure after the marker.
      struct Simulated: Error {}
      do {
        try Launcher.removeGame(root: URL(fileURLWithPath: a[2]), all: a[3] == "all", dispose: { try FileManager.default.removeItem(at: $0) },
                                afterMarker: { if a.count == 5 { throw Simulated() } })
        print("OK"); exit(0)
      } catch { print("FAIL \(error)"); exit(1) }
    case "--mods-ini" where a.count >= 3:
      // No names: the enabled mods of the file, "|"-separated; with names: the file's text with exactly these enabled (launcher/test_update.sh).
      guard let s = try? String(contentsOfFile: a[2], encoding: .utf8) else { print("FAIL no file"); exit(1) }
      if a.count == 3 { print(Launcher.enabledMods(ini: s).joined(separator: "|")) }
      else { print(Launcher.withEnabledMods(ini: s, Array(a[3...])), terminator: "") }
      exit(0)
    case "--mods-notice" where a.count == 3:
      // <game dir>: the notice lines for its Save/save0..5 and Mods.ini, one per output line (launcher/test_update.sh).
      let g = URL(fileURLWithPath: a[2])
      let on = Launcher.enabledMods(ini: (try? String(contentsOf: Launcher.modsIniURL(g), encoding: .utf8)) ?? "")
      for l in Launcher.noticeLines(enabled: on, slots: Launcher.slotMods(game: g), changesScripts: { Launcher.changesScripts(game: g, mod: $0) }) { print(l) }
      exit(0)
    case "--slot-mods" where a.count == 3:
      // <save file>: its mod record ("legacy", "unknown", or the names "|"-separated, "-" for none).
      guard let d = FileManager.default.contents(atPath: a[2]) else { print("unknown"); exit(0) }
      if let m = Launcher.readSlot([UInt8](d)) { print(m.legacy ? "legacy" : (m.mods.isEmpty ? "-" : m.mods.joined(separator: "|"))) } else { print("unknown") }
      exit(0)
    case "--mods-check" where a.count == 3:
      // <game dir>: why Play is blocked (an enabled mod without its folder), then the misplaced-files lines (launcher/test_update.sh).
      let g = URL(fileURLWithPath: a[2]); let mods = Launcher.modList(game: g)
      if let t = Launcher.missingText(mods) { print(t) }
      for l in Launcher.misplacedLines(game: g, mods: mods) { print(l) }
      exit(0)
    case "--start-maps" where a.count == 3 || a.count == 4:
      // <game dir> [chosen map]: the "Start map" entries after "Game" as "<map>@<mod>=<label>", "|"-separated, then the
      // engine arguments of Play for that choice (none: the normal start), one line (launcher/test_update.sh).
      let g = URL(fileURLWithPath: a[2]); let maps = Launcher.addedMaps(game: g)
      print(zip(maps, Launcher.startMapLabels(maps)).map { "\($0.map)@\($0.mod)=\($1)" }.joined(separator: "|"))
      print(Launcher.playArguments(game: URL(fileURLWithPath: "/g"), map: Launcher.keptStartMap(a.count == 4 ? a[3] : nil, maps)).joined(separator: " "))
      exit(0)
    case "--newer-package" where a.count == 4:
      // <mod dir> <max version>: newerPackage, or "-" (launcher/test_update.sh, against ModOverlay.NewerPackage).
      print(Launcher.newerPackage(modDir: URL(fileURLWithPath: a[2]), max: Int(a[3]) ?? 0) ?? "-"); exit(0)
    case "--add-mod" where a.count == 5:
      // <HP1Setup> <install> <source>: the Mods page's Add (runAddMod), its error or "OK" (launcher/test_update.sh).
      print(Launcher.runAddMod(tool: URL(fileURLWithPath: a[2]), install: a[3], source: a[4]) ?? "OK"); exit(0)
    case "--mods-lua" where a.count == 4:
      // <game dir> <1|2>: "<mod>|<runs scripts>|<the other game's line or ->" per mod folder (launcher/test_update.sh, against the same
      // mode of launcher/Desktop.Tests, which runs ModsIni).
      let g = URL(fileURLWithPath: a[2])
      for m in Launcher.modList(game: g) { print("\(m.name)|\(Launcher.runsScripts(game: g, mod: m.name) ? 1 : 0)|\(Launcher.otherGame(game: g, Int(a[3]) ?? 0, mod: m.name) ?? "-")") }
      exit(0)
    case "--mods-order" where a.count == 3 || a.count == 4:
      // <game dir> [Mods.ini]: each listed mod as "<name>=<order number or ->", "|"-separated (launcher/test_update.sh);
      // the Mods.ini given: HP2's layout (modsIni).
      let mods = Launcher.modList(game: URL(fileURLWithPath: a[2]), ini: a.count == 4 ? URL(fileURLWithPath: a[3]) : nil)
      print(mods.map { "\($0.name)=" + (Launcher.orderNumber(mods, $0).map(String.init) ?? "-") }.joined(separator: "|")); exit(0)
    case "--mods-conflicts" where a.count == 3 || a.count == 4:
      // <game dir> [Mods.ini]: the conflict lines of the Mods card, one per output line (launcher/test_update.sh).
      for l in Launcher.conflictLines(game: URL(fileURLWithPath: a[2]), ini: a.count == 4 ? URL(fileURLWithPath: a[3]) : nil) { print(l) }
      exit(0)
    case "--language-list" where a.count == 3 || a.count == 4:
      // <game dir>: "<code>|<label>|<folder or ->" per language, then "selected=<code or ->" (launcher/test_update.sh, against
      // the same mode of launcher/Desktop.Tests, which runs GameLanguage.cs).
      // [data dir]: HP2/HP3's settings overlay apart from the install.
      let g = URL(fileURLWithPath: a[2]), data = a.count == 4 ? URL(fileURLWithPath: a[3]) : nil
      for l in Launcher.languages(game: g) { print("\(l.code)|\(l.label)|\(l.folder ?? "-")|\(l.languages ?? "-")|\(l.value ?? "-")") }
      print("selected=" + (Launcher.selectedLanguage(game: g, data: data) ?? "-")); exit(0)
    case "--language-select" where a.count == 4 || a.count == 5:
      // <game dir> <code|default>: the chooser's write; "OK", or "FAIL <text>" and exit 1.
      do {
        if try Launcher.saveLanguage(game: URL(fileURLWithPath: a[2]), data: a.count == 5 ? URL(fileURLWithPath: a[4]) : nil, a[3] == "default" ? nil : a[3]) { print("OK"); exit(0) }
        print("FAIL " + Launcher.languageNotWritable); exit(1)
      }
      catch let e as Launcher.LanguageError { print("FAIL " + e.text); exit(1) }
      catch { print("FAIL \(error)"); exit(1) }
    case "--edition-label" where a.count == 4:
      // <edition text> <game dir>: the Game card's "name|detail" with that game's languages.
      let d = Launcher.editionDisplay(a[2], Launcher.languages(game: URL(fileURLWithPath: a[3])))
      print("\(d.name)|\(d.detail ?? "-")"); exit(0)
    case "--pad-reset" where a.count == 3 || (a.count == 4 && a[3] == "reset"):
      // <game dir> [reset]: how many lines "Reset Gamepad Bindings" removes; with "reset" it removes them (launcher/test_update.sh).
      print(Launcher.padRebound(game: URL(fileURLWithPath: a[2]), reset: a.count == 4)); exit(0)
    case "--engine-error" where a.count == 4:
      // <exit code> <engine console output file>: the error banner (launcher/test_update.sh).
      guard let code = Int32(a[2]), let s = try? String(contentsOfFile: a[3], encoding: .utf8) else { print("FAIL"); exit(1) }
      print(Launcher.errorBanner(s.components(separatedBy: "\n"), code: code)); exit(0)
    case "--game-title" where a.count == 2 || a.count == 3:
      // [<edition text>]: the header title (launcher/test_update.sh); no argument: no game identified.
      print(Launcher.gameTitle(a.count == 3 ? a[2] : nil)); exit(0)
    case "--hp2-frontend" where a.count == 4:
      // <cases> <answers>: tools/hp2/frontend_judge.py's cases answered as launcher/Desktop.Tests --hp2-frontend (test_update.sh).
      guard let s = try? String(contentsOfFile: a[2], encoding: .utf8) else { print("FAIL no cases"); exit(1) }
      let out = s.split(separator: "\n", omittingEmptySubsequences: true).map { l in String(l) + "\t=\t" + Hp2FrontEnd.answer(String(l)) }
      do { try (out.joined(separator: "\n") + "\n").write(toFile: a[3], atomically: true, encoding: .utf8); exit(0) } catch { print("FAIL \(error)"); exit(1) }
    case "--hp2-menu" where a.count == 4 || (a.count == 7 && ["new", "load"].contains(a[4])):
      // <HP1 data dir> <HP2 root> [new|load <slot> <yes 0|1>]: the HP2 tab's menu on real folders (Hp2FrontEnd.menuReport).
      let click = a.count == 7 ? (a[4] == "new" ? Hp2FrontEnd.Launch.newGame : .loadGame, Int(a[5]) ?? 1, a[6] == "1") : nil
      for l in Hp2FrontEnd.menuReport(hp1Data: a[2], root: a[3], click: click) { print(l) }
      exit(0)
    case "--override-warning" where a.count == 3:
      // <log file>: the warning banner the launcher shows after a run (launcher/test_update.sh compares with Desktop.Tests).
      print(Launcher.runWarning(((try? String(contentsOfFile: a[2], encoding: .utf8)) ?? "").components(separatedBy: "\n")) ?? "-"); exit(0)
    case "--pad-map" where a.count == 2:
      // The gamepad table, as launcher/Desktop.Tests --pad-map prints it from Logic.cs PadMap (launcher/test_update.sh compares).
      for l in PadMap.table() { print(l) }
      exit(0)
    case "--game-scope" where a.count == 3:
      // <HP1 game dir>: the per-game answers, as launcher/Desktop.Tests --game-scope prints them from Logic.cs GameScope.
      for l in GameScope.table(a[2]) { print(l) }
      exit(0)
    case "--hp2-folders" where a.count == 3:
      // <dir>: which folders pass as an HP2 game folder, as launcher/Desktop.Tests --hp2-folders prints them from InstallRoot.
      for l in Launcher.hp2Folders(a[2]) { print(l) }
      exit(0)
    case "--hp3-scope" where a.count == 3:
      // <dir>: the HP3 tab's folder checks and per-game answers, as launcher/Desktop.Tests --hp3-scope prints them from Logic.cs Hp3Scope.
      for l in Hp3Scope.table(a[2]) { print(l) }
      exit(0)
    case "--setup-args" where a.count >= 3 && ["0", "1", "3"].contains(a[2]):
      // <hp2 0|1, or 3: hp3> [--language <code>] <inputs...>: HP1Setup's arguments as the launcher passes them, the language
      // the "Game language" dialog chose included (launcher/test_update.sh)
      let lang = a.count >= 5 && a[3] == "--language" ? a[4] : nil
      for x in Launcher.setupArguments(hp2: a[2] == "1", hp3: a[2] == "3", language: lang, inputs: Array(a[(lang == nil ? 3 : 5)...])) { print(x) }
      exit(0)
    case "--setup-stopped" where a.count >= 3:
      // <code> [lines...]: the banner of a setup that ended without an ERROR line (launcher/test_update.sh)
      MainActor.assumeIsolated { print(Launcher.setupStopped(Int32(a[2]) ?? 0, Array(a[3...]))) }; exit(0)
    case "--pad-check" where a.count == 2:
      MainActor.assumeIsolated { padCheck() }; exit(0)
    case "--popup-check" where a.count == 2:
      MainActor.assumeIsolated { popupCheck() }; exit(0)
    case "--render-states" where a.count == 3 || a.count == 4:
      // <out dir> [HP2 root]: offscreen pictures of the window's states, mac_<state>.png (no window is opened).
      MainActor.assumeIsolated { renderStates(to: a[2], hp2Root: a.count == 4 ? a[3] : nil) }; exit(0)
    case "--shots" where a.count == 2:
      // The shot sets and picks (Shots.table), as launcher/Desktop.Tests --shots prints them from Logic.cs Shots.
      for l in Shots.table() { print(l) }
      exit(0)
    case "--shot-files" where a.count == 2:
      // Each shot of each set: "<name> ok" when the bundled (or HPENGINE_LAUNCHER_RESOURCES) picture loads, else "<name> missing".
      _ = NSApplication.shared
      for s in Shots.sets.joined() { print(s + (Shots.image(s, grey: false) == nil ? " missing" : " ok")) }
      exit(0)
    case "--ui-strings" where a.count == 2:
      // The UI tables, the plurals and the gaps (Tr.dump), as launcher/Desktop.Tests --ui-strings prints them from Tr.cs.
      for l in Tr.dump() { print(l) }
      exit(0)
    case "--data-location" where a.count == 4:
      // <launcher dir> <default root>: the mode at start, as HP1Setup --data resolve prints it (launcher/test_update.sh).
      let r = DataLocation.resolve(launcherDir: a[2], defaultRoot: a[3])
      print("\(r.mode)\t\(r.root)\t\(r.problem ?? "-")"); exit(0)
    case "--data-start" where a.count >= 5:
      // <launcher dir> <default root> <HP1Setup command...>: the mode after the start's recovery, as HP1Setup --data recover
      // prints it (launcher/test_update.sh; the Launcher itself runs the HP1Setup beside it).
      let r = DataLocation.start(launcherDir: a[2], defaultRoot: a[3]) { args in
        let p = Process(); p.executableURL = URL(fileURLWithPath: a[4]); p.arguments = Array(a[5...]) + ["--data"] + args
        let pipe = Pipe(); p.standardOutput = pipe; p.standardInput = FileHandle.nullDevice
        do { try p.run() } catch { return [] }
        let d = pipe.fileHandleForReading.readDataToEndOfFile(); p.waitUntilExit()
        print("recover asked")
        return String(decoding: d, as: UTF8.self).split(separator: "\n").map(String.init)
      }
      print("\(r.mode)\t\(r.root)\t\(r.problem ?? "-")"); exit(0)
    case "--data-ended" where a.count == 6:
      // <done 0|1> <the folder this session uses> <launcher dir> <default root>: what the Launcher does when a change ended
      print(DataLocation.restarts(done: a[2] == "1", from: a[3], launcherDir: a[4], defaultRoot: a[5]) ? "restart" : "stay"); exit(0)
    case "--data-paths" where a.count == 2:
      // THIS Launcher's own data folder (its place and its user), and what it passes to HP1Setup and to the engine for each
      // game: every path a run reads or writes (the end-to-end check of issue #28).
      MainActor.assumeIsolated {
        let l = Launcher.location
        print("mode\t\(l.mode)\nroot\t\(l.root)\nproblem\t\(l.problem ?? "-")\nconsole\t\(Launcher.launchLogURL.path)")
        print("hp1 setup\t" + Launcher.setupArguments(hp2: false, inputs: []).joined(separator: "\t"))
        print("hp1 play\t" + Launcher.playArguments(game: Launcher.gameURL, map: nil).joined(separator: "\t"))
        print("hp2 setup\t" + Launcher.setupArguments(hp2: true, inputs: []).joined(separator: "\t"))
        print("hp2 play\t" + Hp2FrontEnd.playArgs(Launcher.hp2GameURL.path, Launcher.hp2SaveDir, "").joined(separator: "\t"))
        print("hp3 setup\t" + Launcher.setupArguments(hp2: false, hp3: true, inputs: []).joined(separator: "\t"))
        print("hp3 play\t" + Hp3Scope.playArgs(Launcher.hp3GameURL.path, Launcher.defaultGameURL.path).joined(separator: "\t"))
      }
      exit(0)
    case "--data-interrupted" where a.count >= 5:
      // <launcher dir> <default root> <HP1Setup command...>: what the Launcher asks at start about a killed move's unfinished
      // copy — the folder, then the question's text — or "none"; "pending asked" first when the owner was asked (launcher/test_update.sh).
      Tr.lang = "en"
      let r = DataLocation.resolve(launcherDir: a[2], defaultRoot: a[3])
      let p = DataLocation.interrupted(root: r.root, launcherDir: a[2], defaultRoot: a[3]) { args in
        let p = Process(); p.executableURL = URL(fileURLWithPath: a[4]); p.arguments = Array(a[5...]) + ["--data"] + args
        let pipe = Pipe(); p.standardOutput = pipe; p.standardError = FileHandle.nullDevice
        do { try p.run() } catch { return [] }
        let d = pipe.fileHandleForReading.readDataToEndOfFile(); p.waitUntilExit()
        print("pending asked")
        return String(decoding: d, as: UTF8.self).split(separator: "\n").map(String.init)
      }
      if let p { print(p.to); print(DataTexts.interrupted(to: p.to, bytes: p.bytes, from: r.root)) } else { print("none") }
      exit(0)
    case "--data-question" where a.count == 3:
      // <the PLAN line of HP1Setup --data check>: the question the Launcher asks for it, title and text (launcher/test_update.sh).
      Tr.lang = "en"
      let q = DataTexts.question(a[2].dropFirst("PLAN ".count).split(separator: "\t", omittingEmptySubsequences: false).map(String.init))
      print(q.title); print(q.text); exit(0)
    case "--data-texts" where a.count == 2:
      Tr.lang = "en"
      for l in DataTexts.dump() { print(l) }
      exit(0)
    case "--runtime-path" where a.count == 2:
      print(Launcher.runtimeURL.path); exit(0)
    default:
      FileHandle.standardError.write(Data("usage: Launcher --verify-update <zip> <sig> <key> <version> | --pick-release <json> <version> | --mods-ini <file> [names...] | --mods-notice <game dir> | --mods-check <game dir> | --start-maps <game dir> [map] | --mods-order <game dir> | --mods-conflicts <game dir> | --language-list <game dir> [data dir] | --language-select <game dir> <code|default> [data dir] | --edition-label <edition> <game dir> | --engine-error <code> <file> | --slot-mods <save file> | --game-title [edition] | --remove-game <root> <keep|all> [fail-after-marker] | --hp2-frontend <cases> <answers> | --hp2-menu <hp1 data> <hp2 root> [new|load <slot> <0|1>] | --render-states <out dir> [hp2 root] | --setup-args <0|1|3> [inputs...] | --setup-stopped <code> [lines...] | --pad-map | --pad-check | --game-scope <game dir> | --hp3-scope <dir> | --hp2-folders <dir> | --shots | --shot-files | --ui-strings | --runtime-path\n".utf8))
      exit(2)
    }
  }
}

struct LauncherApp: App {
  @NSApplicationDelegateAdaptor(AppDelegate.self) var delegate
  @StateObject var b = Launcher()
  init() { Tr.apply(Launcher.savedUILanguage()); registerTitleFont() }
  var body: some Scene {
    // The data folder cannot be used (its drive is not connected): said, never replaced by an empty one (DataProblemView).
    WindowGroup { if Launcher.location.problem != nil { DataProblemView(loc: Launcher.location) } else { MainView(b: b) } }.windowResizability(.contentSize)
  }
}
