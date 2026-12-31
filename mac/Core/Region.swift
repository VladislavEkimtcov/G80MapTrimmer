// The area to keep: boxes and whole states, and a margin around them. Coordinates are the card's own: 1/360000 degree, x = longitude.
// The arithmetic is the same, step for step, in windows/Core/Region.cs: both apps must cut the same tiles.
import Foundation

struct Box: Equatable, Hashable {
    var x0: Int, y0: Int, x1: Int, y1: Int
    func grown(_ mx: Int, _ my: Int) -> Box { return Box(x0: x0 - mx, y0: y0 - my, x1: x1 + mx, y1: y1 + my) }
    func touches(_ b: Box) -> Bool { return x0 < b.x1 && x1 > b.x0 && y0 < b.y1 && y1 > b.y0 }
}

let unit = 360000.0

struct GeoState { let num: Int, code: String, name: String, country: String; let rings: [[(x: Int, y: Int)]]; let bounds: Box }
struct City { let name: String; let lat: Double, lon: Double; let size: Int }

final class Geo {
    static let shared = Geo()
    let states: [GeoState], cities: [City]
    let byCode: [String: GeoState]
    private init() {
        guard let d = try? FS.readData(FS.join(Catalog.folder, "geo.json")), let j = (try? JSONSerialization.jsonObject(with: d)) as? [String: Any] else { fatalError("no geo.json in \(Catalog.folder)") }
        states = (j["states"] as! [[String: Any]]).map { o in
            var b = Box(x0: Int.max, y0: Int.max, x1: Int.min, y1: Int.min)
            let rings = (o["rings"] as! [[NSNumber]]).map { r -> [(x: Int, y: Int)] in
                stride(from: 0, to: r.count, by: 2).map { i in
                    let p = (x: r[i].intValue * 360, y: r[i + 1].intValue * 360)
                    b = Box(x0: min(b.x0, p.x), y0: min(b.y0, p.y), x1: max(b.x1, p.x), y1: max(b.y1, p.y))
                    return p
                }
            }
            return GeoState(num: o["num"] as! Int, code: o["code"] as! String, name: o["name"] as! String, country: o["country"] as! String, rings: rings, bounds: b)
        }
        cities = (j["cities"] as! [[Any]]).map { City(name: $0[0] as! String, lat: ($0[1] as! NSNumber).doubleValue, lon: ($0[2] as! NSNumber).doubleValue, size: ($0[3] as! NSNumber).intValue) }
        byCode = Dictionary(uniqueKeysWithValues: states.map { ($0.code, $0) })
    }
}

typealias Edge = (ax: Int, ay: Int, bx: Int, by: Int)

/// Does any part of p-q lie in the box (Liang-Barsky)?
func crosses(_ a: Box, _ e: Edge) -> Bool {
    var t0 = 0.0, t1 = 1.0
    let dx = e.bx - e.ax, dy = e.by - e.ay
    for (d, n) in [(-dx, e.ax - a.x0), (dx, a.x1 - e.ax), (-dy, e.ay - a.y0), (dy, a.y1 - e.ay)] {
        if d == 0 { if n < 0 { return false } } else if d < 0 { t0 = max(t0, Double(n) / Double(d)) } else { t1 = min(t1, Double(n) / Double(d)) }
    }
    return t0 <= t1
}

/// Even-odd test of a point against edges.
func inside(_ x: Double, _ y: Double, _ edges: [Edge]) -> Bool {
    var c = false
    for e in edges where (Double(e.ay) > y) != (Double(e.by) > y) {
        if x < Double(e.bx - e.ax) * (y - Double(e.ay)) / Double(e.by - e.ay) + Double(e.ax) { c.toggle() }
    }
    return c
}

struct Region: Equatable {
    var boxes: [Box] = []
    var states: [String] = []      // codes as on the card
    var marginKm = 50
    var isEmpty: Bool { return boxes.isEmpty && states.isEmpty }      // empty = everything stays

    /// Margin in units: (longitude, latitude) for a shape that reaches this far from the equator.
    static func margin(_ km: Int, _ b: Box) -> (Int, Int) {
        let my = (Double(km) / 111.32 * unit + 0.5).rounded(.down)
        let lat = min(80.0, Double(max(abs(b.y0), abs(b.y1))) / unit + my / unit)
        return (Int((my / cos(lat * Double.pi / 180) + 0.5).rounded(.down)), Int(my))
    }

    /// States that the boxes and the chosen states touch, without the margin: what the search should know.
    func touchedStates() -> [String] {
        return Geo.shared.states.filter { s in
            states.contains(s.code) || boxes.contains { b in
                b.touches(s.bounds) && ShapeHit(rings: s.rings, mx: 0, my: 0, bounds: s.bounds).hit(b)
            }
        }.map { $0.code }
    }

    func bounds() -> Box? {
        let all = boxes + states.compactMap { Geo.shared.byCode[$0]?.bounds }
        guard var b = all.first else { return nil }
        for o in all { b = Box(x0: min(b.x0, o.x0), y0: min(b.y0, o.y0), x1: max(b.x1, o.x1), y1: max(b.y1, o.y1)) }
        return b
    }

    func shapes() -> [ShapeHit] {
        return boxes.map { b in let m = Region.margin(marginKm, b); return ShapeHit(rings: nil, mx: m.0, my: m.1, bounds: b) }
            + states.compactMap { Geo.shared.byCode[$0] }.map { s in let m = Region.margin(marginKm, s.bounds); return ShapeHit(rings: s.rings, mx: m.0, my: m.1, bounds: s.bounds) }
    }
}

/// One box or one state with its margin.
struct ShapeHit {
    let mx: Int, my: Int, bounds: Box, edges: [Edge]?

    init(rings: [[(x: Int, y: Int)]]?, mx: Int, my: Int, bounds: Box) {
        self.mx = mx; self.my = my; self.bounds = bounds
        edges = rings.map { rs in rs.flatMap { r in zip(r, r.dropFirst()).map { (ax: $0.x, ay: $0.y, bx: $1.x, by: $1.y) } } }
    }
    private init(_ s: ShapeHit, _ e: [Edge]) { mx = s.mx; my = s.my; bounds = s.bounds; edges = e }

    func hit(_ a: Box) -> Bool {
        let g = a.grown(mx, my)
        if !g.touches(bounds) { return false }
        guard let e = edges else { return true }
        return e.contains { crosses(g, $0) } || inside(Double(a.x0 + a.x1) / 2, Double(a.y0 + a.y1) / 2, e)
    }

    enum Area { case none, all, some(ShapeHit) }
    /// The same question for many small boxes inside a big one: nothing, everything, or a smaller shape to ask.
    func narrowed(_ a: Box) -> Area {
        let g = a.grown(mx, my)
        if !g.touches(bounds) { return .none }
        guard let e = edges else {
            let b = bounds
            return a.x0 >= b.x0 - mx && a.x1 <= b.x1 + mx && a.y0 >= b.y0 - my && a.y1 <= b.y1 + my ? .all : .some(self)
        }
        let near = e.filter { min($0.ay, $0.by) <= g.y1 && max($0.ay, $0.by) >= g.y0 }      // the inside test needs every edge at this height
        if near.contains(where: { max($0.ax, $0.bx) >= g.x0 && min($0.ax, $0.bx) <= g.x1 && crosses(g, $0) }) { return .some(ShapeHit(self, near)) }
        return inside(Double(a.x0 + a.x1) / 2, Double(a.y0 + a.y1) / 2, near) ? .all : .none
    }
}

/// Several shapes at once.
struct AreaHit {
    let shapes: [ShapeHit]
    enum Kind { case none, all, some(AreaHit) }
    func hit(_ a: Box) -> Bool { return shapes.contains { $0.hit(a) } }
    func narrowed(_ a: Box) -> Kind {
        var left: [ShapeHit] = []
        for s in shapes {
            switch s.narrowed(a) { case .none: break; case .all: return .all; case .some(let x): left.append(x) }
        }
        return left.isEmpty ? .none : .some(AreaHit(shapes: left))
    }
}
