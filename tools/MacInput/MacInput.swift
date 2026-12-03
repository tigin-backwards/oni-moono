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
//   gesture DY DX PHASE MOMENTUM [UNITS]
//                                   one continuous scroll event as a trackpad's: DY, DX pixels (up and
//                                   left positive), kCGScrollWheelEventScrollPhase PHASE (0 none, 1
//                                   began, 2 changed, 4 ended, 8 cancelled, 128 may begin) and
//                                   kCGScrollWheelEventMomentumPhase MOMENTUM (0 none, 1 begin, 2
//                                   continue, 3 end); UNITS `line` for a line event with the phases
//   listen X Y W H                  a window of this helper's at X, Y (global points), W x H, above
//                                   normal windows: the scroll events it gets, as AppKit gives them
//   drain [SECONDS]                 the scroll events that window got since the last drain: NSEvent's
//                                   deltas, precise flag, phases and the CGEvent's scroll fields
//   unlisten                        that window gone
//   sources [PREFIX]                the installed input sources (TIS) whose id starts with PREFIX:
//                                   id, name, category, type, enabled, selected, capabilities
//   enable ID                       TISEnableInputSource for ID and the input methods it belongs to
//   select ID                       TISSelectInputSource for ID
//   source                          the current keyboard input source and keyboard layout
//   allwindows [MINLAYER]           every on-screen window at layer MINLAYER or above: owner, pid, frame
//   key VK DOWN FLAGS               a key down (1) or up (0), virtual key VK, CGEventFlags FLAGS
//   flags VK FLAGS                  a modifier key's flagsChanged event with the flags after it
//   text STRING                     one key down and up typing STRING (CGEventKeyboardSetUnicodeString)
//   cover                           an opaque window of this helper's over every screen, above normal
//                                   windows (a covered window's occlusion state), without the focus
//   uncover                         that window gone
//   focus PID                       who has the keyboard: Accessibility's focused application, PID's
//                                   frontmost flag and focused/main window, the frontmost application,
//                                   and whether this helper is itself active
//   app PID                         NSRunningApplication for PID: bundle identifier, URLs, activation policy
//   minimize PID / unminimize PID   PID's windows minimized to the Dock or back (Accessibility's
//                                   AXMinimized), with how many there were
//   ax PID                          PID's windows through Accessibility: role, subrole, title,
//                                   AXFullScreen, position and size, and which title-bar buttons
//                                   it has, enabled or not
//   press PID BUTTON                AXPress on the first window's title-bar BUTTON: fullscreen
//                                   (the green button, AXFullScreenButton), zoom, minimize or close
//   place PID X Y                   PID's first window moved to X, Y (its frame's top left, global points)
//                                   through Accessibility's AXPosition
//   chrome                          the system's own on-screen windows: the menu bar's and the
//                                   Dock's (what a full-screen Space or presentation options hide)
//   axtree PID [DEPTH]              every element under PID's windows through Accessibility (DEPTH
//                                   levels, default 8): its path (window, then child indexes: 0.3),
//                                   role, subrole, title, description, value, placeholder, enabled,
//                                   focused, frame (global points, top left), actions and which
//                                   attributes are settable; and the application's focused element
//   axpress PID TARGET              AXPress on the element TARGET: a path from axtree, else the first
//                                   element whose title, description or value is TARGET (the rest
//                                   of the line)
//   axset PID PATH ATTRIBUTE VALUE  ATTRIBUTE (AXValue: the rest of the line as a string; AXFocused:
//                                   true or false; AXSelectedTextRange: LOCATION LENGTH) set on the
//                                   element at PATH (axtree also prints a text's characters, line,
//                                   selected text and range)
//   axfocused PID                   the application's focused element (AXFocusedUIElement)
// Not part of the product.

import AppKit
import ApplicationServices
import Carbon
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
var listenWindow: NSWindow?
var launched = false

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

func axWindows(_ pid: Int) -> [AXUIElement]? {
    var value: CFTypeRef?
    guard AXUIElementCopyAttributeValue(AXUIElementCreateApplication(pid_t(pid)), kAXWindowsAttribute as CFString, &value) == .success
    else { return nil }
    return value as? [AXUIElement]
}

func axValue(_ element: AXUIElement, _ name: String) -> Any? {
    var value: CFTypeRef?
    guard AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success, let value else { return nil }
    if CFGetTypeID(value) == AXValueGetTypeID() {
        let ax = value as! AXValue
        var point = CGPoint.zero, size = CGSize.zero
        if AXValueGetValue(ax, .cgPoint, &point) { return ["x": Double(point.x), "y": Double(point.y)] }
        if AXValueGetValue(ax, .cgSize, &size) { return ["w": Double(size.width), "h": Double(size.height)] }
        return nil
    }
    if let flag = value as? Bool { return flag }
    if let text = value as? String { return text }
    return nil
}

func axAttribute(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
    var value: CFTypeRef?
    return AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success ? value : nil
}

func axChildren(_ element: AXUIElement) -> [AXUIElement] { (axAttribute(element, kAXChildrenAttribute) as? [AXUIElement]) ?? [] }

/// One element as axtree prints it.
func axDescribe(_ element: AXUIElement, _ path: String) -> [String: Any] {
    var out: [String: Any] = ["path": path]
    for (key, name) in [("role", "AXRole"), ("subrole", "AXSubrole"), ("title", "AXTitle"), ("description", "AXDescription"),
        ("placeholder", "AXPlaceholderValue"), ("help", "AXHelp")]
    {
        if let text = axAttribute(element, name) as? String, !text.isEmpty { out[key] = text }
    }
    if let value = axAttribute(element, "AXValue") {
        if let text = value as? String { out["value"] = text } else if let number = value as? NSNumber { out["value"] = number }
    }
    for (key, name) in [("enabled", "AXEnabled"), ("focused", "AXFocused")] {
        if let flag = axAttribute(element, name) as? Bool { out[key] = flag }
    }
    for (key, name) in [("characters", "AXNumberOfCharacters"), ("line", "AXInsertionPointLineNumber")] {
        if let number = axAttribute(element, name) as? NSNumber { out[key] = number }
    }
    if let text = axAttribute(element, "AXSelectedText") as? String { out["selectedText"] = text }
    var range = CFRange()
    if let r = axAttribute(element, "AXSelectedTextRange"), CFGetTypeID(r) == AXValueGetTypeID(), AXValueGetValue(r as! AXValue, .cfRange, &range) {
        out["selectedRange"] = [range.location, range.length]
    }
    var point = CGPoint.zero, size = CGSize.zero
    if let p = axAttribute(element, "AXPosition"), let s = axAttribute(element, "AXSize"),
        AXValueGetValue(p as! AXValue, .cgPoint, &point), AXValueGetValue(s as! AXValue, .cgSize, &size)
    {
        out["frame"] = rect(CGRect(origin: point, size: size))
    }
    var actions: CFArray?
    if AXUIElementCopyActionNames(element, &actions) == .success, let list = actions as? [String], !list.isEmpty { out["actions"] = list }
    var settable: [String] = []
    for name in ["AXValue", "AXFocused", "AXSelectedTextRange"] {
        var flag = DarwinBoolean(false)
        if AXUIElementIsAttributeSettable(element, name as CFString, &flag) == .success, flag.boolValue { settable.append(name) }
    }
    if !settable.isEmpty { out["settable"] = settable }
    return out
}

/// PID's windows' elements, depth first, each with its path.
func axWalk(_ pid: Int, depth: Int) -> [(String, AXUIElement)] {
    var found: [(String, AXUIElement)] = []
    func walk(_ element: AXUIElement, _ path: String, _ level: Int) {
        found.append((path, element))
        if level >= depth { return }
        for (i, child) in axChildren(element).enumerated() { walk(child, path + "." + String(i), level + 1) }
    }
    for (i, window) in (axWindows(pid) ?? []).enumerated() { walk(window, String(i), 0) }
    return found
}

/// The element TARGET names: a path, else a title, description or value.
func axFind(_ pid: Int, _ target: String) -> AXUIElement? {
    let all = axWalk(pid, depth: 8)
    if let hit = all.first(where: { $0.0 == target }) { return hit.1 }
    return all.first(where: { entry in
        ["AXTitle", "AXDescription", "AXValue"].contains { (axAttribute(entry.1, $0) as? String) == target }
    })?.1
}

let axButtons = ["fullscreen": kAXFullScreenButtonAttribute, "zoom": kAXZoomButtonAttribute,
    "minimize": kAXMinimizeButtonAttribute, "close": kAXCloseButtonAttribute]

func spin() { CFRunLoopRunInMode(.defaultMode, 0.02, false) }

// CGEventField raw values (CGEventTypes.h): the scroll wheel's.
let scrollFields: [(String, UInt32)] = [
    ("line1", 11), ("line2", 12), ("fixed1", 93), ("fixed2", 94), ("point1", 96), ("point2", 97),
    ("continuous", 88), ("phase", 99), ("momentum", 123), ("count", 100),
]

func field(_ raw: UInt32) -> CGEventField { CGEventField(rawValue: raw)! }

/// The application finished launching once, so that AppKit hands its windows' events to nextEvent.
func launch() {
    if launched { return }
    launched = true
    NSApp.setActivationPolicy(.accessory)
    NSApp.finishLaunching()
}

/// The scroll events queued for this helper's windows, as AppKit gives them; other events dispatched.
func drainEvents(_ seconds: Double) -> [[String: Any]] {
    var got: [[String: Any]] = []
    let until = Date(timeIntervalSinceNow: seconds)
    while let event = NSApp.nextEvent(matching: .any, until: until, inMode: .default, dequeue: true) {
        if event.type == .scrollWheel {
            var e: [String: Any] = [
                "deltaX": Double(event.deltaX), "deltaY": Double(event.deltaY),
                "scrollingDeltaX": Double(event.scrollingDeltaX), "scrollingDeltaY": Double(event.scrollingDeltaY),
                "precise": event.hasPreciseScrollingDeltas, "phase": Int(event.phase.rawValue),
                "momentumPhase": Int(event.momentumPhase.rawValue), "inverted": event.isDirectionInvertedFromDevice,
            ]
            if let cg = event.cgEvent {
                for (name, raw) in scrollFields {
                    e["cg." + name] = name.hasPrefix("fixed") ? cg.getDoubleValueField(field(raw)) : Double(cg.getIntegerValueField(field(raw)))
                }
            }
            got.append(e)
        } else {
            NSApp.sendEvent(event)
        }
    }
    return got
}

func inputSources(_ prefix: String) -> [TISInputSource] {
    let list = (TISCreateInputSourceList(nil, true)?.takeRetainedValue() as? [TISInputSource]) ?? []
    return list.filter { (property($0, kTISPropertyInputSourceID) as? String ?? "").hasPrefix(prefix) }
}

func property(_ s: TISInputSource, _ key: CFString) -> Any? {
    guard let p = TISGetInputSourceProperty(s, key) else { return nil }
    return Unmanaged<AnyObject>.fromOpaque(p).takeUnretainedValue()
}

func describeSource(_ s: TISInputSource) -> [String: Any] {
    [
        "id": property(s, kTISPropertyInputSourceID) as? String ?? "",
        "name": property(s, kTISPropertyLocalizedName) as? String ?? "",
        "category": property(s, kTISPropertyInputSourceCategory) as? String ?? "",
        "type": property(s, kTISPropertyInputSourceType) as? String ?? "",
        "bundle": property(s, kTISPropertyBundleID) as? String ?? "",
        "enabled": property(s, kTISPropertyInputSourceIsEnabled) as? Bool ?? false,
        "selected": property(s, kTISPropertyInputSourceIsSelected) as? Bool ?? false,
        "enableCapable": property(s, kTISPropertyInputSourceIsEnableCapable) as? Bool ?? false,
        "selectCapable": property(s, kTISPropertyInputSourceIsSelectCapable) as? Bool ?? false,
    ]
}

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
    case "gesture":
        guard args.count >= 4, let dy = Int32(args[0]), let dx = Int32(args[1]), let phase = Int64(args[2]), let momentum = Int64(args[3])
        else { return ["ok": false, "error": "gesture DY DX PHASE MOMENTUM [line]"] }
        let line = args.count > 4 && args[4] == "line"
        guard let event = CGEvent(scrollWheelEvent2Source: source, units: line ? .line : .pixel, wheelCount: 2, wheel1: dy, wheel2: dx, wheel3: 0)
        else { return ["ok": false, "error": "no event"] }
        event.setIntegerValueField(field(88), value: line ? 0 : 1)
        event.setIntegerValueField(field(99), value: phase)
        event.setIntegerValueField(field(123), value: momentum)
        event.location = cursor
        post(event)
        var fields: [String: Any] = ["ok": true]
        for (name, raw) in scrollFields {
            fields[name] = name.hasPrefix("fixed") ? event.getDoubleValueField(field(raw)) : Double(event.getIntegerValueField(field(raw)))
        }
        return fields
    case "listen":
        guard let x = double(0), let y = double(1), let w = double(2), let h = double(3) else { return ["ok": false, "error": "listen X Y W H"] }
        launch()
        let main = NSScreen.screens.first?.frame.height ?? 0
        let frame = NSRect(x: x, y: main - y - h, width: w, height: h)
        let window = listenWindow ?? NSWindow(contentRect: frame, styleMask: [.borderless], backing: .buffered, defer: false)
        window.setFrame(frame, display: true)
        window.isOpaque = true
        window.backgroundColor = .darkGray
        window.level = .floating
        window.isReleasedWhenClosed = false
        window.orderFrontRegardless()
        listenWindow = window
        _ = drainEvents(0.3)
        return ["ok": true, "window": window.windowNumber]
    case "drain":
        launch()
        let events = drainEvents(double(0) ?? 0.3)
        return ["ok": true, "events": events]
    case "unlisten":
        listenWindow?.orderOut(nil)
        listenWindow?.close()
        listenWindow = nil
        _ = drainEvents(0.1)
        return ["ok": true]
    case "sources":
        return ["ok": true, "sources": inputSources(args.first ?? "").map(describeSource)]
    case "enable", "select":
        guard let id = args.first else { return ["ok": false, "error": "\(command) ID"] }
        if command == "select" {
            guard let s = inputSources(id).first(where: { property($0, kTISPropertyInputSourceID) as? String == id }) else { return ["ok": false, "error": "no input source \(id)"] }
            let status = TISSelectInputSource(s)
            spin()
            return ["ok": status == 0, "status": Int(status), "source": describeSource(s)]
        }
        // The input source and the input methods it belongs to (com.apple.inputmethod.Korean for
        // com.apple.inputmethod.Korean.2SetKorean).
        var results: [[String: Any]] = []
        for s in inputSources("") {
            let sid = property(s, kTISPropertyInputSourceID) as? String ?? ""
            guard sid == id || id.hasPrefix(sid + ".") else { continue }
            let status = TISEnableInputSource(s)
            var d = describeSource(s)
            d["status"] = Int(status)
            results.append(d)
        }
        spin()
        let enabled = results.contains(where: { ($0["id"] as? String) == id && ($0["status"] as? Int) == 0 })
        return ["ok": enabled, "results": results]
    case "source":
        let keyboard = TISCopyCurrentKeyboardInputSource().takeRetainedValue()
        let layout = TISCopyCurrentKeyboardLayoutInputSource().takeRetainedValue()
        return ["ok": true, "keyboard": describeSource(keyboard), "layout": describeSource(layout)]
    case "allwindows":
        let minLayer = int(0, 0) ?? 0
        let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]] ?? []
        var windows: [[String: Any]] = []
        for (order, info) in list.enumerated() {
            let layer = info[kCGWindowLayer as String] as? Int ?? 0
            guard layer >= minLayer, let bounds = info[kCGWindowBounds as String] as? NSDictionary,
                let frame = CGRect(dictionaryRepresentation: bounds as CFDictionary)
            else { continue }
            var window: [String: Any] = rect(frame)
            window["owner"] = info[kCGWindowOwnerName as String] as? String ?? ""
            window["pid"] = info[kCGWindowOwnerPID as String] as? Int ?? 0
            window["name"] = info[kCGWindowName as String] as? String ?? ""
            window["layer"] = layer
            window["order"] = order
            windows.append(window)
        }
        return ["ok": true, "windows": windows]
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
    case "focus":
        guard let pid = int(0) else { return ["ok": false, "error": "focus PID"] }
        spin()
        func attribute(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
            var value: CFTypeRef?
            return AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success ? value : nil
        }
        func title(_ value: CFTypeRef?) -> Any {
            guard let value, CFGetTypeID(value) == AXUIElementGetTypeID() else { return NSNull() }
            return (attribute(value as! AXUIElement, kAXTitleAttribute) as? String) ?? ""
        }
        var focusedPid: pid_t = -1
        if let focused = attribute(AXUIElementCreateSystemWide(), kAXFocusedApplicationAttribute), CFGetTypeID(focused) == AXUIElementGetTypeID() {
            AXUIElementGetPid(focused as! AXUIElement, &focusedPid)
        }
        let app = AXUIElementCreateApplication(pid_t(pid))
        let front = NSWorkspace.shared.frontmostApplication
        return [
            "ok": true, "axFocusedPid": Int(focusedPid),
            "axFocusedName": NSRunningApplication(processIdentifier: focusedPid)?.localizedName ?? NSNull(), "frontmost": (attribute(app, kAXFrontmostAttribute) as? Bool) ?? NSNull(),
            "focusedWindow": title(attribute(app, kAXFocusedWindowAttribute)), "mainWindow": title(attribute(app, kAXMainWindowAttribute)),
            "frontPid": Int(front?.processIdentifier ?? -1), "frontName": front?.localizedName ?? "",
            "running": NSRunningApplication(processIdentifier: pid_t(pid))?.isActive ?? NSNull(),
            "helperActive": NSApp.isActive, "helperPolicy": NSApp.activationPolicy().rawValue,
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
    case "ax":
        guard let pid = int(0) else { return ["ok": false, "error": "ax PID"] }
        guard let windows = axWindows(pid) else { return ["ok": false, "error": "no windows through Accessibility"] }
        let list: [[String: Any]] = windows.map { w in
            var out: [String: Any] = [:]
            for name in ["AXRole", "AXSubrole", "AXTitle", "AXFullScreen", "AXMinimized", "AXMain", "AXFocused", "AXPosition", "AXSize"] {
                out[name] = axValue(w, name) ?? NSNull()
            }
            var buttons: [String: Any] = [:]
            for (label, attribute) in axButtons {
                var value: CFTypeRef?
                if AXUIElementCopyAttributeValue(w, attribute as CFString, &value) == .success, let value {
                    buttons[label] = axValue(value as! AXUIElement, "AXEnabled") ?? true
                }
            }
            out["buttons"] = buttons
            return out
        }
        return ["ok": true, "windows": list]
    case "press":
        guard let pid = int(0), args.count > 1, let attribute = axButtons[args[1]] else { return ["ok": false, "error": "press PID fullscreen|zoom|minimize|close"] }
        guard let window = axWindows(pid)?.first else { return ["ok": false, "error": "no windows through Accessibility"] }
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(window, attribute as CFString, &value) == .success, let value
        else { return ["ok": false, "error": "the window has no \(args[1]) button"] }
        let result = AXUIElementPerformAction(value as! AXUIElement, kAXPressAction as CFString)
        for _ in 0..<25 { spin() }
        return ["ok": result == .success, "result": Int(result.rawValue)]
    case "place":
        guard let pid = int(0), let x = double(1), let y = double(2) else { return ["ok": false, "error": "place PID X Y"] }
        guard let window = axWindows(pid)?.first else { return ["ok": false, "error": "no windows through Accessibility"] }
        var point = CGPoint(x: x, y: y)
        guard let value = AXValueCreate(.cgPoint, &point) else { return ["ok": false, "error": "no AXValue"] }
        let result = AXUIElementSetAttributeValue(window, kAXPositionAttribute as CFString, value)
        for _ in 0..<25 { spin() }
        return ["ok": result == .success, "result": Int(result.rawValue)]
    case "axtree":
        guard let pid = int(0) else { return ["ok": false, "error": "axtree PID [DEPTH]"] }
        spin()
        let all = axWalk(pid, depth: int(1, 8)!)
        if all.isEmpty { return ["ok": false, "error": "no windows through Accessibility"] }
        let app = AXUIElementCreateApplication(pid_t(pid))
        var focused: Any = NSNull()
        if let value = axAttribute(app, kAXFocusedUIElementAttribute), CFGetTypeID(value) == AXUIElementGetTypeID() {
            let element = value as! AXUIElement
            focused = axDescribe(element, all.first(where: { CFEqual($0.1, element) })?.0 ?? "?")
        }
        return ["ok": true, "elements": all.map { axDescribe($0.1, $0.0) }, "focused": focused]
    case "axfocused":
        guard let pid = int(0) else { return ["ok": false, "error": "axfocused PID"] }
        spin()
        let app = AXUIElementCreateApplication(pid_t(pid))
        guard let value = axAttribute(app, kAXFocusedUIElementAttribute), CFGetTypeID(value) == AXUIElementGetTypeID()
        else { return ["ok": false, "error": "no focused element"] }
        let element = value as! AXUIElement
        return ["ok": true, "focused": axDescribe(element, axWalk(pid, depth: 8).first(where: { CFEqual($0.1, element) })?.0 ?? "?")]
    case "axpress":
        guard let pid = int(0), args.count > 1 else { return ["ok": false, "error": "axpress PID TARGET"] }
        let target = args.dropFirst().joined(separator: " ")
        guard let element = axFind(pid, target) else { return ["ok": false, "error": "no element \(target)"] }
        let before = axDescribe(element, target)
        let result = AXUIElementPerformAction(element, kAXPressAction as CFString)
        for _ in 0..<25 { spin() }
        return ["ok": result == .success, "result": Int(result.rawValue), "element": before]
    case "axset":
        guard let pid = int(0), args.count > 3 else { return ["ok": false, "error": "axset PID PATH ATTRIBUTE VALUE"] }
        guard let element = axFind(pid, args[1]) else { return ["ok": false, "error": "no element \(args[1])"] }
        let attribute = args[2], text = args.dropFirst(3).joined(separator: " ")
        var value: CFTypeRef = attribute == "AXFocused" ? (text == "true" ? kCFBooleanTrue : kCFBooleanFalse) : text as CFString
        if attribute == "AXSelectedTextRange" {
            let parts = text.split(separator: " ").compactMap { Int($0) }
            guard parts.count == 2 else { return ["ok": false, "error": "AXSelectedTextRange LOCATION LENGTH"] }
            var range = CFRange(location: parts[0], length: parts[1])
            guard let ax = AXValueCreate(.cfRange, &range) else { return ["ok": false, "error": "no AXValue"] }
            value = ax
        }
        let result = AXUIElementSetAttributeValue(element, attribute as CFString, value)
        for _ in 0..<25 { spin() }
        return ["ok": result == .success, "result": Int(result.rawValue), "element": axDescribe(element, args[1])]
    case "chrome":
        let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]] ?? []
        var shown: [[String: Any]] = []
        for info in list {
            let owner = info[kCGWindowOwnerName as String] as? String ?? ""
            let name = info[kCGWindowName as String] as? String ?? ""
            guard owner == "Dock" || (owner == "Window Server" && name == "Menubar") || owner == "Control Center" || owner == "SystemUIServer",
                let bounds = info[kCGWindowBounds as String] as? NSDictionary,
                let frame = CGRect(dictionaryRepresentation: bounds as CFDictionary)
            else { continue }
            var window: [String: Any] = rect(frame)
            window["owner"] = owner
            window["name"] = name
            window["layer"] = info[kCGWindowLayer as String] as? Int ?? 0
            shown.append(window)
        }
        return ["ok": true, "windows": shown]
    default:
        return ["ok": false, "error": "unknown command \(command)"]
    }
}

while let line = readLine() {
    reply(handle(line.split(separator: " ", omittingEmptySubsequences: true).map(String.init)))
}
