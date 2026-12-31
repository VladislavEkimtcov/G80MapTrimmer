// G80 Map Trimmer for macOS: AppKit, nothing to install. For developers and tests:
//   --fake-drives <dir>      every folder in it is a card; eject only pretends
//   --config-dir <dir>       settings and backups live here
//   --screenshot-tour <dir>  walk the window, save pictures, quit
import AppKit

struct Launch {
    var fake: String?, config: String?, tour: String?
    init(_ a: [String]) {
        var i = 1
        while i + 1 < a.count {
            switch a[i] { case "--fake-drives": fake = a[i + 1]; i += 1; case "--config-dir": config = a[i + 1]; i += 1; case "--screenshot-tour": tour = a[i + 1]; i += 1; default: break }
            i += 1
        }
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    let launch = Launch(CommandLine.arguments)
    var main: MainWindow!, tour: Tour?
    private var updateItem: NSMenuItem?

    func applicationDidFinishLaunching(_ n: Notification) {
        menu()
        let cfg = launch.config ?? FS.join(NSHomeDirectory(), "Library/Application Support/G80 Map Trimmer")
        var s = Settings.load(cfg)
        if launch.config != nil { s.backupFolder = FS.join(cfg, "backups") }
        let v = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0"
        let m = launch.fake.map { f in Model(settings: s, version: v, list: { Drives.listFake(f) }, eject: { _ in }) } ?? Model(settings: s, version: v)
        main = MainWindow(m)
        main.showWindow(nil); NSApp.activate(ignoringOtherApps: true)
        AutoUpdate.onStatusChanged = { [weak self] in self?.updates() }
        if launch.tour == nil { AutoUpdate.start() }
        updates()
        if let t = launch.tour { tour = Tour(main, t); tour!.run() }
    }

    func updates() {
        let s = AutoUpdate.statusText
        updateItem?.title = s ?? ""; updateItem?.isHidden = s == nil
        main.setFooter(s?.hasPrefix("Updating on restart") == true ? s : nil)
    }
    func applicationShouldTerminateAfterLastWindowClosed(_ s: NSApplication) -> Bool { return true }
    func applicationShouldTerminate(_ s: NSApplication) -> NSApplication.TerminateReply {
        if let m = main, m.model.busy { _ = m.windowShouldClose(m.window!); return .terminateCancel }
        return .terminateNow
    }
    func applicationWillTerminate(_ n: Notification) { AutoUpdate.applyPending() }

    private func menu() {
        let bar = NSMenu()
        func add(_ t: String) -> NSMenu { let i = NSMenuItem(), m = NSMenu(title: t); i.submenu = m; bar.addItem(i); return m }
        let a = add("")
        a.addItem(withTitle: "About G80 Map Trimmer", action: #selector(NSApplication.orderFrontStandardAboutPanel(_:)), keyEquivalent: "")
        a.addItem(.separator())
        updateItem = a.addItem(withTitle: "", action: nil, keyEquivalent: "")
        if AutoUpdate.isEnabled { a.addItem(withTitle: "Check for Updates", action: #selector(check), keyEquivalent: "").target = self }
        a.addItem(.separator())
        a.addItem(withTitle: "Hide G80 Map Trimmer", action: #selector(NSApplication.hide(_:)), keyEquivalent: "h")
        a.addItem(withTitle: "Quit G80 Map Trimmer", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        let w = add("Window")
        w.addItem(withTitle: "Minimize", action: #selector(NSWindow.performMiniaturize(_:)), keyEquivalent: "m")
        w.addItem(withTitle: "Close", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        NSApp.mainMenu = bar; NSApp.windowsMenu = w
    }
    @objc private func check() { AutoUpdate.checkAsync() }
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.delegate = delegate
app.setActivationPolicy(.regular)
app.run()
