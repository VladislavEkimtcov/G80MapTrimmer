// --screenshot-tour: the window with a made-up card, as pictures.
import AppKit

final class Tour {
    let w: MainWindow, out: String
    init(_ w: MainWindow, _ out: String) { self.w = w; self.out = out }

    func run() {
        try? FS.mkdirs(out)
        var steps: [(String, () -> Void)] = [
            ("1_card", {}),
            ("2_area", { self.w.model.toggle(state: "IL"); self.w.map.fitChoice() }),
            ("3_box", { self.w.model.clearArea(); self.w.model.wish.region.boxes = [Box(x0: Int(-89.5 * unit), y0: Int(39.2 * unit), x1: Int(-87.2 * unit), y1: Int(42.3 * unit))]; self.w.map.fitChoice() }),
        ]
        func next() {
            if steps.isEmpty { NSApp.terminate(nil); return }
            let (n, f) = steps.removeFirst()
            f()
            DispatchQueue.main.asyncAfter(deadline: .now() + 3) { self.snap(n); next() }
        }
        DispatchQueue.main.asyncAfter(deadline: .now() + 2, execute: next)
    }

    private func snap(_ n: String) {
        let p = Process(); p.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture"); p.arguments = ["-x", "-o", "-l", "\(w.window!.windowNumber)", FS.join(out, n + ".png")]
        try? p.run(); p.waitUntilExit()
        if FS.size(FS.join(out, n + ".png")) > 0 { return }
        // no permission to take pictures of the screen: the window draws itself
        guard let v = w.window?.contentView, let r = v.bitmapImageRepForCachingDisplay(in: v.bounds) else { return }
        v.cacheDisplay(in: v.bounds, to: r)
        try? r.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: FS.join(out, n + ".png")))
    }
}
