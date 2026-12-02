// Real macOS input for test runs on a Mac (scripts/macos-input.py, .github/workflows/macos-input.yml):
// mouse, wheel and keyboard events made with Quartz Event Services (CGEvent) and posted as the
// hardware's are, at the HID event tap, so the window server routes them to the window under the
// pointer and to the key window as it would a real mouse's and keyboard's. Also reads what a test
// needs to aim them: a process's windows (their frames in global points, top left of the main
// display), the screens and their backing scale, the display's modes.
//
// One command a line on stdin, one JSON object a line on stdout:
//   access                          AXIsProcessTrusted, CGPreflightPostEventAccess/ListenEventAccess
//   request                         CGRequestPostEventAccess (never prompts without a session)
//   target hid|session|pid PID      where events are posted (default hid: CGEventPost at kCGHIDEventTap)
//   windows PID                     the on-screen windows of PID: id, layer, x, y, w, h (points)
//   screens                         each NSScreen: frame, visible frame, backing scale
//   modes                           the main display's modes (HiDPI duplicates included) and the current one
//   setmode INDEX                   CGDisplaySetDisplayMode to `modes`' entry INDEX
//   front                           the frontmost application's pid and name
//   held                            the modifier flags and modifier keys the system has down
//   activate PID                    NSRunningApplication.activate for PID
//   cursor                          the pointer's location (points)
//   move X Y                        mouse moved (dragged while a button is down) to X, Y (points)
//   down BUTTON [CLICKS]            button 0 left, 1 right, 2 middle, 3+ other, pressed at the pointer
//   up BUTTON [CLICKS]
//   scroll DY [DX] [UNITS]          wheel: DY lines up positive (line units, or `pixel`)
//   key VK DOWN FLAGS               a key down (1) or up (0), virtual key VK, CGEventFlags FLAGS
//   flags VK FLAGS                  a modifier key's flagsChanged event with the flags after it
//   text STRING                     one key down and up typing STRING (CGEventKeyboardSetUnicodeString)
//   cover                           an opaque window of this helper's over every screen, above normal
//                                   windows (a covered window's occlusion state), without the focus
//   uncover                         that window gone
//   app PID                         NSRunningApplication for PID: bundle identifier, URLs, activation policy
//   minimize PID / unminimize PID   PID's windows minimized to the Dock or back (Accessibility's
//                                   AXMinimized), with how many there were
// Not part of the product.

import AppKit
import ApplicationServices
import CoreGraphics
import Foundation

setvbuf(stdout, nil, _IOLBF, 0)
_ = NSApplication.shared

var target = "hid"
var targetPid: pid_t = 0
let source = CGEventSource(stateID: .hidSystemState)
var cursor = CGEvent(source: nil)?.location ?? .zero
var buttonsDown = Set<Int>()
var coverWindow: NSWindow?

func reply(_ object: [String: Any]) {
    guard let data = try? JSONSerialization.data(withJSONObject: object, options: [.sortedKeys]),
        let text = String(data: data, encoding: .utf8)
    else {
        print("{\"ok\":false,\"error\":\"unencodable reply\"}")
        return
    }
    print(text)
}

func post(_ event: CGEvent) {
    switch target {
    case "pid": event.postToPid(targetPid)
    case "session": event.post(tap: .cgSessionEventTap)
    default: event.post(tap: .cghidEventTap)
    }
}

func rect(_ r: CGRect) -> [String: Double] {
    ["x": Double(r.origin.x), "y": Double(r.origin.y), "w": Double(r.size.width), "h": Double(r.size.height)]
}

func mouseTypes(_ button: Int) -> (down: CGEventType, up: CGEventType, drag: CGEventType) {
    switch button {
    case 0: return (.leftMouseDown, .leftMouseUp, .leftMouseDragged)
    case 1: return (.rightMouseDown, .rightMouseUp, .rightMouseDragged)
    default: return (.otherMouseDown, .otherMouseUp, .otherMouseDragged)
    }
}

func mouse(_ type: CGEventType, _ button: Int, clicks: Int = 0) -> CGEvent? {
    guard let event = CGEvent(mouseEventSource: source, mouseType: type, mouseCursorPosition: cursor,
        mouseButton: CGMouseButton(rawValue: UInt32(button)) ?? .left)
    else { return nil }
    if clicks > 0 { event.setIntegerValueField(.mouseEventClickState, value: Int64(clicks)) }
    if button > 2 { event.setIntegerValueField(.mouseEventButtonNumber, value: Int64(button)) }
    return event
}

func spin() { CFRunLoopRunInMode(.defaultMode, 0.02, false) }

func handle(_ words: [String]) -> [String: Any] {
    guard let command = words.first else { return ["ok": false, "error": "empty command"] }
    let args = Array(words.dropFirst())
    func int(_ i: Int, _ fallback: Int? = nil) -> Int? { i < args.count ? Int(args[i]) : fallback }
    func double(_ i: Int) -> Double? { i < args.count ? Double(args[i]) : nil }
    switch command {
    case "access":
        return ["ok": true, "ax": AXIsProcessTrusted(), "post": CGPreflightPostEventAccess(), "listen": CGPreflightListenEventAccess()]
    case "request":
        return ["ok": true, "post": CGRequestPostEventAccess()]
    case "target":
        guard let kind = args.first, ["hid", "session", "pid"].contains(kind) else { return ["ok": false, "error": "target hid|session|pid PID"] }
        if kind == "pid" {
            guard let pid = int(1) else { return ["ok": false, "error": "target pid needs a pid"] }
            targetPid = pid_t(pid)
        }
        target = kind
        return ["ok": true, "target": kind]
    case "windows":
        guard let pid = int(0) else { return ["ok": false, "error": "windows PID"] }
        let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]] ?? []
        var windows: [[String: Any]] = []
        for (order, info) in list.enumerated() {
            guard (info[kCGWindowOwnerPID as String] as? Int) == pid,
                let bounds = info[kCGWindowBounds as String] as? NSDictionary,
                let frame = CGRect(dictionaryRepresentation: bounds as CFDictionary)
            else { continue }
            var window: [String: Any] = rect(frame)
            window["id"] = info[kCGWindowNumber as String] as? Int ?? 0
            window["layer"] = info[kCGWindowLayer as String] as? Int ?? 0
            window["order"] = order
            window["alpha"] = info[kCGWindowAlpha as String] as? Double ?? 1
            windows.append(window)
        }
        return ["ok": true, "windows": windows]
    case "screens":
        spin()
        let main = NSScreen.screens.first?.frame.height ?? 0
        let screens: [[String: Any]] = NSScreen.screens.map { s in
            // Cocoa's frames count from the bottom left of the first screen; global CG points from its top left.
            var frame = s.frame
            frame.origin.y = main - frame.origin.y - frame.height
            var visible = s.visibleFrame
            visible.origin.y = main - visible.origin.y - visible.height
            return ["frame": rect(frame), "visible": rect(visible), "scale": Double(s.backingScaleFactor), "name": s.localizedName]
        }
        return ["ok": true, "screens": screens]
    case "modes", "setmode":
        let display = CGMainDisplayID()
        let options = [kCGDisplayShowDuplicateLowResolutionModes: kCFBooleanTrue] as CFDictionary
        let modes = (CGDisplayCopyAllDisplayModes(display, options) as? [CGDisplayMode]) ?? []
        if command == "setmode" {
            guard let index = int(0), index >= 0, index < modes.count else { return ["ok": false, "error": "setmode INDEX of \(modes.count)"] }
            let result = CGDisplaySetDisplayMode(display, modes[index], nil)
            spin()
            return ["ok": result == .success, "result": Int(result.rawValue)]
        }
        func describe(_ m: CGDisplayMode) -> [String: Any] {
            ["w": m.width, "h": m.height, "pw": m.pixelWidth, "ph": m.pixelHeight, "hz": m.refreshRate, "gui": m.isUsableForDesktopGUI(), "id": Int(m.ioDisplayModeID)]
        }
        var current: [String: Any] = [:]
        if let m = CGDisplayCopyDisplayMode(display) { current = describe(m) }
        return ["ok": true, "modes": modes.map(describe), "current": current,
            "bounds": rect(CGDisplayBounds(display)), "pixels": ["w": CGDisplayPixelsWide(display), "h": CGDisplayPixelsHigh(display)]]
    case "front":
        spin()
        let app = NSWorkspace.shared.frontmostApplication
        return ["ok": true, "pid": Int(app?.processIdentifier ?? -1), "name": app?.localizedName ?? ""]
    case "held":
        let down = [0x36, 0x37, 0x38, 0x39, 0x3A, 0x3B, 0x3C, 0x3D, 0x3E, 0x3F].filter { CGEventSource.keyState(.hidSystemState, key: CGKeyCode($0)) }
        return ["ok": true, "flags": CGEventSource.flagsState(.hidSystemState).rawValue,
            "session": CGEventSource.flagsState(.combinedSessionState).rawValue, "down": down]
    case "activate":
        guard let pid = int(0), let app = NSRunningApplication(processIdentifier: pid_t(pid)) else { return ["ok": false, "error": "no application with that pid"] }
        let done = app.activate(options: [.activateIgnoringOtherApps])
        spin()
        return ["ok": done, "policy": app.activationPolicy.rawValue]
    case "cursor":
        let location = CGEvent(source: nil)?.location ?? .zero
        return ["ok": true, "x": Double(location.x), "y": Double(location.y)]
    case "move":
        guard let x = double(0), let y = double(1) else { return ["ok": false, "error": "move X Y"] }
        cursor = CGPoint(x: x, y: y)
        let held = buttonsDown.min()
        guard let event = held.map({ mouse(mouseTypes($0).drag, $0) }) ?? mouse(.mouseMoved, 0) else { return ["ok": false, "error": "no event"] }
        post(event)
        return ["ok": true]
    case "down", "up":
        guard let button = int(0) else { return ["ok": false, "error": "\(command) BUTTON [CLICKS]"] }
        let types = mouseTypes(button)
        guard let event = mouse(command == "down" ? types.down : types.up, button, clicks: int(1, 1) ?? 1) else { return ["ok": false, "error": "no event"] }
        if command == "down" { buttonsDown.insert(button) } else { buttonsDown.remove(button) }
        post(event)
        return ["ok": true]
    case "scroll":
        guard let dy = int(0) else { return ["ok": false, "error": "scroll DY [DX] [line|pixel]"] }
        let units: CGScrollEventUnit = args.count > 2 && args[2] == "pixel" ? .pixel : .line
        guard let event = CGEvent(scrollWheelEvent2Source: source, units: units, wheelCount: 2, wheel1: Int32(dy), wheel2: Int32(int(1, 0) ?? 0), wheel3: 0)
        else { return ["ok": false, "error": "no event"] }
        event.location = cursor
        post(event)
        return ["ok": true]
    case "key":
        guard let vk = int(0), let down = int(1), let flags = UInt64(args.count > 2 ? args[2] : "0"),
            let event = CGEvent(keyboardEventSource: source, virtualKey: CGKeyCode(vk), keyDown: down != 0)
        else { return ["ok": false, "error": "key VK DOWN FLAGS"] }
        event.flags = CGEventFlags(rawValue: flags)
        post(event)
        return ["ok": true]
    case "flags":
        guard let vk = int(0), let flags = UInt64(args.count > 1 ? args[1] : "0"),
            let event = CGEvent(keyboardEventSource: source, virtualKey: CGKeyCode(vk), keyDown: true)
        else { return ["ok": false, "error": "flags VK FLAGS"] }
        event.type = .flagsChanged
        event.flags = CGEventFlags(rawValue: flags)
        post(event)
        return ["ok": true]
    case "text":
        let text = Array(words.dropFirst().joined(separator: " ").utf16)
        for down in [true, false] {
            guard let event = CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: down) else { return ["ok": false, "error": "no event"] }
            event.keyboardSetUnicodeString(stringLength: text.count, unicodeString: text)
            post(event)
        }
        return ["ok": true]
    case "cover":
        if coverWindow == nil {
            // An accessory application shows windows without a Dock icon or the focus.
            NSApp.setActivationPolicy(.accessory)
            let frame = NSScreen.screens.reduce(NSRect.zero) { $0.union($1.frame) }
            let window = NSWindow(contentRect: frame, styleMask: [.borderless], backing: .buffered, defer: false)
            window.isOpaque = true
            window.backgroundColor = .black
            window.level = .floating
            window.ignoresMouseEvents = true
            window.isReleasedWhenClosed = false
            window.collectionBehavior = [.canJoinAllSpaces, .stationary]
            window.orderFrontRegardless()
            coverWindow = window
        }
        for _ in 0..<10 { spin() }
        return ["ok": true, "window": coverWindow?.windowNumber ?? 0, "frame": rect(coverWindow?.frame ?? .zero)]
    case "uncover":
        coverWindow?.orderOut(nil)
        coverWindow?.close()
        coverWindow = nil
        for _ in 0..<10 { spin() }
        return ["ok": true]
    case "app":
        guard let pid = int(0), let app = NSRunningApplication(processIdentifier: pid_t(pid)) else { return ["ok": false, "error": "app PID: no such application"] }
        let policy = ["regular", "accessory", "prohibited"]
        return [
            "ok": true, "bundleIdentifier": app.bundleIdentifier ?? NSNull(), "bundleURL": app.bundleURL?.path ?? NSNull(),
            "executableURL": app.executableURL?.path ?? NSNull(), "name": app.localizedName ?? NSNull(),
            "activationPolicy": policy[min(app.activationPolicy.rawValue, 2)],
        ]
    case "minimize", "unminimize":
        guard let pid = int(0) else { return ["ok": false, "error": "\(command) PID"] }
        let app = AXUIElementCreateApplication(pid_t(pid))
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXWindowsAttribute as CFString, &value) == .success,
            let windows = value as? [AXUIElement]
        else { return ["ok": false, "error": "no windows through Accessibility"] }
        let flag: CFBoolean = command == "minimize" ? kCFBooleanTrue : kCFBooleanFalse
        var done = 0
        for window in windows where AXUIElementSetAttributeValue(window, kAXMinimizedAttribute as CFString, flag) == .success { done += 1 }
        for _ in 0..<25 { spin() }
        return ["ok": done > 0, "windows": windows.count, "changed": done]
    default:
        return ["ok": false, "error": "unknown command \(command)"]
    }
}

while let line = readLine() {
    reply(handle(line.split(separator: " ", omittingEmptySubsequences: true).map(String.init)))
}
