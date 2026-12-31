// The picker: states, the card's own roads, and the area that stays. Click a state, or drag a box.
import AppKit

final class MapView: NSView {
    var model: Model!
    private var scale = 1.0, cx = 0.0, cy = 0.0          // points per unit of longitude; centre in units (y in Mercator units)
    private var fitted = false
    private var dragFrom: NSPoint?, dragTo: NSPoint?, panning = false
    private var hover: String?
    private var paths: [String: CGPath] = [:], shade: CGPath?, shadeOf: Int = -1
    private struct Piece { let main: CGPath, minor: CGPath }
    private var pieces: [Int: Piece] = [:], asked = Set<Int>(), roadsOf: ObjectIdentifier?
    private let loader = DispatchQueue(label: "g80trim.roads", qos: .userInitiated)
    private var wanted = 0, pending: DispatchWorkItem?

    override var isFlipped: Bool { return true }
    override init(frame: NSRect) { super.init(frame: frame); clipsToBounds = true }
    required init?(coder: NSCoder) { fatalError("not used") }
    override var acceptsFirstResponder: Bool { return true }

    // Mercator, in card units
    static func my(_ y: Double) -> Double { let r = min(84, max(-84, y / unit)) * .pi / 180; return log(tan(.pi / 4 + r / 2)) * 180 / .pi * unit }
    static func lat(_ m: Double) -> Double { return (2 * atan(exp(m / unit * .pi / 180)) - .pi / 2) * 180 / .pi * unit }
    private func toView(_ x: Double, _ y: Double) -> NSPoint { return NSPoint(x: bounds.midX + (x - cx) * scale, y: bounds.midY - (MapView.my(y) - cy) * scale) }
    private func toMap(_ p: NSPoint) -> (x: Double, y: Double) { return (cx + (p.x - bounds.midX) / scale, MapView.lat(cy - (p.y - bounds.midY) / scale)) }
    private var transform: CGAffineTransform { return CGAffineTransform(a: scale, b: 0, c: 0, d: -scale, tx: bounds.midX - cx * scale, ty: bounds.midY + cy * scale) }

    func fit(_ b: Box? = nil) {
        let b = b ?? Box(x0: -125 * 360000, y0: 24 * 360000, x1: -66 * 360000, y1: 50 * 360000)
        guard bounds.width > 10 else { return }
        let y0 = MapView.my(Double(b.y0)), y1 = MapView.my(Double(b.y1))
        cx = Double(b.x0 + b.x1) / 2; cy = (y0 + y1) / 2
        scale = min(bounds.width / Double(b.x1 - b.x0), bounds.height / (y1 - y0)) * 0.92
        moved()
    }
    func fitChoice() {
        guard let b = model.wish.region.bounds() else { fit(); return }
        let m = Region.margin(max(30, model.wish.region.marginKm), b); fit(b.grown(m.0, m.1))
    }
    func zoom(_ f: Double, at p: NSPoint? = nil) {
        let q = p ?? NSPoint(x: bounds.midX, y: bounds.midY), a = toMap(q)
        scale = min(max(scale * f, bounds.width / (130 * unit)), 0.02)
        cx = a.x - (q.x - bounds.midX) / scale; cy = MapView.my(a.y) + (q.y - bounds.midY) / scale
        moved()
    }
    private func moved() {
        cx = min(max(cx, -172 * unit), -44 * unit); cy = min(max(cy, MapView.my(8 * unit)), MapView.my(80 * unit))
        needsDisplay = true; askRoads()
    }
    override func layout() {
        super.layout()
        if !fitted && bounds.width > 10 && window != nil { fitted = true; fitChoice() }
    }
    func modelChanged() { needsDisplay = true; askRoads() }

    // MARK: roads from the card

    private var level: Int {
        let deg = Double(bounds.width) / scale / unit
        return deg > 45 ? 2 : deg > 16 ? 3 : deg > 7 ? 4 : deg > 2 ? 5 : deg > 0.9 ? 6 : 7
    }
    private func view() -> Box {
        let a = toMap(NSPoint(x: 0, y: bounds.maxY)), b = toMap(NSPoint(x: bounds.maxX, y: 0))
        return Box(x0: Int(a.x), y0: Int(a.y), x1: Int(b.x), y1: Int(b.y))
    }
    private static func key(_ l: Int, _ t: Tile) -> Int { return l << 40 | t.y << 20 | t.x }

    private func askRoads() {
        guard let m = model?.map else { pieces = [:]; asked = []; roadsOf = nil; return }
        if roadsOf != ObjectIdentifier(m) { roadsOf = ObjectIdentifier(m); pieces = [:]; asked = [] }
        wanted += 1
        let mine = wanted, l = level, v = view()
        pending?.cancel()
        let w = DispatchWorkItem { [weak self] in
            guard let self = self else { return }
            let tiles = m.tiles(l, in: v)
            if tiles.count > 1500 { return }
            var batch: [(Int, Piece)] = []
            func deliver() { let b = batch; batch = []; DispatchQueue.main.async { if self.roadsOf == ObjectIdentifier(m) { for (k, p) in b { self.pieces[k] = p }; self.needsDisplay = true } } }
            for t in tiles {
                let k = MapView.key(l, t)
                var skip = false, stale = false
                DispatchQueue.main.sync { stale = mine != self.wanted; skip = !self.asked.insert(k).inserted }
                if stale { if !skip { DispatchQueue.main.sync { _ = self.asked.remove(k) } }; break }
                if skip { continue }
                let main = CGMutablePath(), minor = CGMutablePath()
                for r in m.roads(t, l) where r.cls != 13 {
                    let p = r.cls <= 2 ? main : minor
                    p.move(to: CGPoint(x: r.pts[0].x, y: MapView.my(r.pts[0].y)))
                    for q in r.pts.dropFirst() { p.addLine(to: CGPoint(x: q.x, y: MapView.my(q.y))) }
                }
                batch.append((k, Piece(main: main, minor: minor)))
                if batch.count >= 40 { deliver() }
            }
            deliver()
        }
        pending = w
        loader.asyncAfter(deadline: .now() + 0.08, execute: w)
    }

    // MARK: drawing

    private func path(_ s: GeoState) -> CGPath {
        if let p = paths[s.code] { return p }
        let p = CGMutablePath()
        for r in s.rings { p.addLines(between: r.map { CGPoint(x: Double($0.x), y: MapView.my(Double($0.y))) }); p.closeSubpath() }
        paths[s.code] = p
        return p
    }

    override func draw(_ dirty: NSRect) {
        guard let g = NSGraphicsContext.current?.cgContext, model != nil else { return }
        let dark = effectiveAppearance.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
        func grey(_ l: CGFloat, _ d: CGFloat, _ a: CGFloat = 1) -> CGColor { return CGColor(gray: dark ? d : l, alpha: a) }
        let accent = NSColor.controlAccentColor.usingColorSpace(.sRGB) ?? .systemBlue
        g.setFillColor(grey(0.90, 0.13)); g.fill(bounds)
        let v = view(), line = 1 / CGFloat(scale), geo = Geo.shared
        g.saveGState(); g.concatenate(transform)
        for s in geo.states where s.bounds.touches(v) { g.addPath(path(s)); g.setFillColor(grey(1, 0.2)); g.fillPath() }
        // what stays on the card, tile by tile
        if let p = model.plan, !model.wish.region.isEmpty {
            g.setFillColor(accent.withAlphaComponent(0.20).cgColor)
            for b in p.kept where b.touches(v) { let y0 = MapView.my(Double(b.y0)); g.addRect(CGRect(x: Double(b.x0), y: y0, width: Double(b.x1 - b.x0), height: MapView.my(Double(b.y1)) - y0)) }
            g.fillPath()
        }
        for c in model.wish.region.states { if let s = geo.byCode[c] { g.addPath(path(s)); g.setFillColor(accent.withAlphaComponent(0.28).cgColor); g.fillPath() } }
        let l = level
        g.setLineJoin(.round)
        let seen = pieces.filter { $0.key >> 40 == l }.map { $0.value }
        g.setStrokeColor(grey(0.72, 0.42)); g.setLineWidth(0.6 * line)
        for p in seen { g.addPath(p.minor) }; g.strokePath()
        g.setStrokeColor(grey(0.45, 0.66)); g.setLineWidth(1.1 * line)
        for p in seen { g.addPath(p.main) }; g.strokePath()
        g.setStrokeColor(grey(0.6, 0.48)); g.setLineWidth(0.8 * line)
        for s in geo.states where s.bounds.touches(v) { g.addPath(path(s)) }; g.strokePath()
        if let h = hover, dragFrom == nil, let s = geo.byCode[h] { g.addPath(path(s)); g.setStrokeColor(accent.cgColor); g.setLineWidth(1.6 * line); g.strokePath() }
        g.restoreGState()

        g.setStrokeColor(accent.cgColor); g.setLineWidth(1.5)
        for b in model.wish.region.boxes {
            let r = rect(b); g.stroke(r)
            let c = closer(b); g.setFillColor(accent.cgColor); g.fillEllipse(in: c)
            ("×" as NSString).draw(at: NSPoint(x: c.minX + 4, y: c.minY - 1), withAttributes: [.font: NSFont.boldSystemFont(ofSize: 13), .foregroundColor: NSColor.white])
        }
        if let a = dragFrom, let b = dragTo, !panning {
            let r = NSRect(x: min(a.x, b.x), y: min(a.y, b.y), width: abs(a.x - b.x), height: abs(a.y - b.y))
            g.setFillColor(accent.withAlphaComponent(0.15).cgColor); g.fill(r); g.setLineDash(phase: 0, lengths: [5, 3]); g.stroke(r); g.setLineDash(phase: 0, lengths: [])
        }
        drawCities(dark)
        if let h = hover, let s = geo.byCode[h] { tag(s.name, dark) }
    }

    /// The state under the pointer, on a solid plate.
    private func tag(_ t: String, _ dark: Bool) {
        let at: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 13, weight: .medium), .foregroundColor: NSColor.labelColor]
        let z = (t as NSString).size(withAttributes: at), r = NSRect(x: 12, y: bounds.maxY - z.height - 22, width: z.width + 20, height: z.height + 10)
        let p = NSBezierPath(roundedRect: r, xRadius: 8, yRadius: 8)
        NSColor.windowBackgroundColor.setFill(); p.fill(); NSColor.separatorColor.setStroke(); p.stroke()
        (t as NSString).draw(at: NSPoint(x: r.minX + 10, y: r.minY + 5), withAttributes: at)
    }

    private func drawCities(_ dark: Bool) {
        let deg = Double(bounds.width) / scale / unit, least = deg > 45 ? 2500 : deg > 25 ? 900 : deg > 12 ? 250 : 50
        var used: [NSRect] = []
        let at: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 11), .foregroundColor: NSColor(white: dark ? 0.88 : 0.15, alpha: 1)]
        let halo = at.merging([.foregroundColor: dark ? NSColor(white: 0.12, alpha: 1) : NSColor.white]) { $1 }      // names stay readable on roads
        for c in Geo.shared.cities where c.size >= least {
            let p = toView(c.lon * unit, c.lat * unit)
            if !bounds.insetBy(dx: -20, dy: -10).contains(p) { continue }
            let z = (c.name as NSString).size(withAttributes: at), r = NSRect(x: p.x + 5, y: p.y - z.height / 2, width: z.width, height: z.height)
            if used.contains(where: { $0.intersects(r.insetBy(dx: -3, dy: -1)) }) { continue }
            used.append(r)
            NSColor(white: dark ? 0.9 : 0.2, alpha: 1).setFill(); NSBezierPath(ovalIn: NSRect(x: p.x - 2, y: p.y - 2, width: 4, height: 4)).fill()
            for d in [(-1.2, 0.0), (1.2, 0), (0, -1.2), (0, 1.2), (-0.9, -0.9), (0.9, -0.9), (-0.9, 0.9), (0.9, 0.9)] { (c.name as NSString).draw(at: NSPoint(x: r.minX + d.0, y: r.minY + d.1), withAttributes: halo) }
            (c.name as NSString).draw(at: r.origin, withAttributes: at)
        }
    }

    private func rect(_ b: Box) -> NSRect {
        let a = toView(Double(b.x0), Double(b.y1)), z = toView(Double(b.x1), Double(b.y0))
        return NSRect(x: a.x, y: a.y, width: z.x - a.x, height: z.y - a.y)
    }
    private func closer(_ b: Box) -> NSRect { let r = rect(b); return NSRect(x: r.maxX - 9, y: r.minY - 9, width: 18, height: 18) }

    // MARK: mouse

    private func state(at p: NSPoint) -> String? {
        let m = toMap(p), b = Box(x0: Int(m.x), y0: Int(m.y), x1: Int(m.x) + 1, y1: Int(m.y) + 1)
        return Geo.shared.states.first { s in b.touches(s.bounds) && path(s).contains(CGPoint(x: m.x, y: MapView.my(m.y)), using: .evenOdd) }?.code
    }
    override func updateTrackingAreas() {
        super.updateTrackingAreas(); trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: bounds, options: [.mouseMoved, .mouseEnteredAndExited, .activeInKeyWindow, .inVisibleRect], owner: self))
    }
    override func mouseMoved(with e: NSEvent) { let h = state(at: convert(e.locationInWindow, from: nil)); if h != hover { hover = h; needsDisplay = true } }
    override func mouseExited(with e: NSEvent) { hover = nil; needsDisplay = true }
    override func mouseDown(with e: NSEvent) { window?.makeFirstResponder(self); if model.busy { return }; dragFrom = convert(e.locationInWindow, from: nil); dragTo = dragFrom; panning = e.modifierFlags.contains(.option) }
    override func mouseDragged(with e: NSEvent) {
        guard dragFrom != nil else { return }
        if panning { pan(e.deltaX, e.deltaY) } else { dragTo = convert(e.locationInWindow, from: nil); needsDisplay = true }
    }
    override func mouseUp(with e: NSEvent) {
        defer { dragFrom = nil; dragTo = nil; panning = false; needsDisplay = true }
        guard let a = dragFrom, let b = dragTo, !panning, !model.busy else { return }
        pick(a, b)
    }
    func pick(_ a: NSPoint, _ b: NSPoint) {
        if abs(a.x - b.x) < 5 && abs(a.y - b.y) < 5 {
            if let i = model.wish.region.boxes.firstIndex(where: { closer($0).insetBy(dx: -3, dy: -3).contains(a) }) { model.wish.region.boxes.remove(at: i) } else if let s = state(at: a) { model.toggle(state: s) }
            return
        }
        let p = toMap(NSPoint(x: min(a.x, b.x), y: max(a.y, b.y))), q = toMap(NSPoint(x: max(a.x, b.x), y: min(a.y, b.y)))
        model.wish.region.boxes.append(Box(x0: Int(p.x), y0: Int(p.y), x1: Int(q.x), y1: Int(q.y)))
    }
    private func pan(_ dx: CGFloat, _ dy: CGFloat) { cx -= Double(dx) / scale; cy += Double(dy) / scale; moved() }
    override func rightMouseDragged(with e: NSEvent) { pan(e.deltaX, e.deltaY) }
    override func scrollWheel(with e: NSEvent) {
        if e.hasPreciseScrollingDeltas && !e.modifierFlags.contains(.command) { pan(e.scrollingDeltaX, e.scrollingDeltaY) } else { zoom(pow(1.12, Double(e.scrollingDeltaY)), at: convert(e.locationInWindow, from: nil)) }
    }
    override func magnify(with e: NSEvent) { zoom(1 + Double(e.magnification), at: convert(e.locationInWindow, from: nil)) }
    override func keyDown(with e: NSEvent) {
        switch e.keyCode {
        case 123: pan(60, 0); case 124: pan(-60, 0); case 125: pan(0, -60); case 126: pan(0, 60)
        case 24, 69: zoom(1.4); case 27, 78: zoom(1 / 1.4)
        default: super.keyDown(with: e)
        }
    }
}
