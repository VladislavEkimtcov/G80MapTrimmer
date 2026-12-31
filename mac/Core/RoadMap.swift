// The road map VIT_NA.hafp, 01 .. 08: reading its index and roads, and cutting it down to an area.
// Eight zoom levels; level -> blocks -> tiles; a tile is a run of [u32 length][zlib]. The levels 0 to 4 (the far zooms) always stay whole.
// A block without a tile in the area gets the "no data" mark the original uses; a tile outside it points to one shared blank tile.
import Compression
import Foundation

@inline(__always) func u16(_ b: [UInt8], _ o: Int) -> Int { return Int(b[o]) | Int(b[o + 1]) << 8 }
@inline(__always) func u32(_ b: [UInt8], _ o: Int) -> Int { return Int(b[o]) | Int(b[o + 1]) << 8 | Int(b[o + 2]) << 16 | Int(b[o + 3]) << 24 }
func i32(_ b: [UInt8], _ o: Int) -> Int { return Int(Int32(truncatingIfNeeded: u32(b, o))) }
func le16(_ v: Int) -> [UInt8] { return [UInt8(v & 255), UInt8(v >> 8 & 255)] }
func le32(_ v: Int) -> [UInt8] { return [UInt8(v & 255), UInt8(v >> 8 & 255), UInt8(v >> 16 & 255), UInt8(v >> 24 & 255)] }
func put32(_ b: inout [UInt8], _ o: Int, _ v: Int) { for i in 0..<4 { b[o + i] = UInt8(v >> (8 * i) & 255) } }

enum Zlib {
    /// One zlib stream, unpacked size known or guessed.
    static func unpack(_ b: ArraySlice<UInt8>, max: Int) throws -> [UInt8] {
        if b.count < 6 { throw Fail("packed data too short") }
        let out = [UInt8](unsafeUninitializedCapacity: max) { o, n in
            n = b.dropFirst(2).withUnsafeBufferPointer { compression_decode_buffer(o.baseAddress!, max, $0.baseAddress!, $0.count, nil, COMPRESSION_ZLIB) }
        }
        if out.isEmpty { throw Fail("damaged packed data") }
        return out
    }
    static func pack(_ b: [UInt8]) -> [UInt8] {
        let cap = b.count + 1024
        let body = [UInt8](unsafeUninitializedCapacity: cap) { o, n in n = compression_encode_buffer(o.baseAddress!, cap, b, b.count, nil, COMPRESSION_ZLIB) }
        var s1 = 1, s2 = 0
        for x in b { s1 = (s1 + Int(x)) % 65521; s2 = (s2 + s1) % 65521 }
        return [0x78, 0xDA] + body + [UInt8(s2 >> 8), UInt8(s2 & 255), UInt8(s1 >> 8), UInt8(s1 & 255)]
    }
}

struct Tile { let x: Int, y: Int; let area: Box; let file: Int, off: Int, word: Int; var size: Int { return word & 0xffffff } }
struct Road { let cls: Int; let pts: [(x: Double, y: Double)] }

final class RoadMap {
    struct Level { let n: [Int]; let norm: (Int, Int); let off: Int }
    struct Block { let x: Int, y: Int; let area: Box; let file: Int, off: Int, size: Int, entry: Int }
    static let cut: Set<Int> = [5, 6, 7]

    let folder: String, version: Int, dataVersion: String, date: String
    let head: [UInt8], table: [UInt8], tableAt: Int
    let area: Box, levels: [Int: Level], roadFlags: [Int: Int]
    private let files: [Reader]
    private let orgdir: Int, ext: Int, bsw: Int, bw: Int
    private(set) var blocks: [Int: [Block]] = [:]
    private var tables: [[Int: [UInt8]]] = []

    init(_ folder: String) throws {
        self.folder = folder
        let f = try Reader(FS.join(folder, "VIT_NA.hafp"))
        let h = try f.read(0, 0x240)
        func text(_ o: Int) -> String { return String(decoding: h[o..<o + 48].prefix { $0 != 0 }, as: UTF8.self) }
        guard text(0).hasPrefix("FORMAT_VERSION_"), u32(h, 0x70) == 0 else { throw Fail("this road map has a layout the app does not know") }
        let v = text(0).dropFirst(15).split(separator: ".").compactMap { Int($0) }
        guard v.count == 3 else { throw Fail("this road map has no version the app can read") }
        version = v[0] * 10000 + v[1] * 100 + v[2]
        dataVersion = text(0x40).replacingOccurrences(of: "DATA_VERSION_", with: "")
        date = dataVersion.split(separator: ".").prefix(3).joined(separator: "-")
        area = Box(x0: i32(h, 0x80), y0: i32(h, 0x84), x1: i32(h, 0x88), y1: i32(h, 0x8c))
        let flags = u16(h, 0x94)
        orgdir = flags >> 12 & 1; ext = flags >> 13 & 1
        let count = u16(h, 0xa2) + 1
        guard count <= 100 else { throw Fail("this road map has a layout the app does not know") }
        files = try [f] + (1..<max(1, count)).map { try Reader(FS.join(folder, String(format: "VIT_NA.hafp%02d", $0))) }
        tableAt = u32(h, 0x200) * 4
        let t = try f.read(tableAt, u16(h, 0x204) * 2)
        table = t; head = try f.read(0, tableAt + t.count)
        bsw = u16(t, 4) * 2; bw = u16(t, 6) * 2
        var lv: [Int: Level] = [:]
        for i in 0..<u16(t, 8) {
            let o = 12 + i * 20
            guard o + 20 <= t.count else { throw Fail("damaged list of zoom levels") }
            lv[u16(t, o) >> 11] = Level(n: (2..<8).map { Int(t[o + $0]) + 1 }, norm: (u16(t, o + 10), u16(t, o + 12)), off: u16(t, o + 18) * 2)
        }
        guard Set(lv.keys) == Set(0...7), bsw >= 10, bw >= 6 else { throw Fail("this road map has zoom levels the app does not know") }
        levels = lv
        var rf: [Int: Int] = [:], o = 0x102
        for _ in 0..<(u16(h, 0x100) & 0xff) where o + 2 <= 0x200 {
            let w = u16(h, o); o += 2
            for _ in 0..<(w & 0xff) where o + 2 <= 0x200 { let x = u16(h, o); o += 2; if w >> 8 == 1 { rf[x >> 8] = x & 0xff } }
        }
        roadFlags = rf
        for l in 0...7 { blocks[l] = try readBlocks(l) }
    }

    private func readBlocks(_ l: Int) throws -> [Block] {
        let L = levels[l]!, n = L.n, t = table
        let w = (area.x1 - area.x0) / (n[0] * n[2]), h = (area.y1 - area.y0) / (n[1] * n[3])
        var out: [Block] = []
        for bs in 0..<n[0] * n[1] {
            let r = L.off + bs * bsw
            guard r + 10 <= t.count else { throw Fail("damaged list of map blocks") }
            let file = u16(t, r + 2), off = u32(t, r + 4), size = u16(t, r + 8)
            if size < 3 || off == 0xffffffff { continue }
            for b in 0..<n[2] * n[3] {
                let q = off * 2 + b * bw
                guard q + 6 <= t.count, file < files.count else { throw Fail("damaged list of map blocks") }
                let o = u32(t, q), s = u16(t, q + 4)
                if s < 3 || o == 0xffffffff { continue }
                let X = bs % n[0] * n[2] + b % n[2], Y = bs / n[0] * n[3] + b / n[2]
                guard s * 2 >= 4 + n[4] * n[5] * 8 else { throw Fail("damaged map block") }
                out.append(Block(x: X, y: Y, area: Box(x0: area.x0 + X * w, y0: area.y0 + Y * h, x1: area.x0 + (X + 1) * w, y1: area.y0 + (Y + 1) * h), file: file, off: o * 2, size: s * 2, entry: q))
            }
        }
        return out
    }

    func blockTable(_ b: Block) throws -> [UInt8] { return try files[0].read(b.off, b.size) }

    func tiles(_ l: Int, _ b: Block, _ t: [UInt8]) -> [Tile] {
        let n = levels[l]!.n, w = (b.area.x1 - b.area.x0) / n[4], h = (b.area.y1 - b.area.y0) / n[5]
        var out: [Tile] = []; out.reserveCapacity(n[4] * n[5])
        for i in 0..<n[4] * n[5] {
            let off = u32(t, 4 + i * 8), word = u32(t, 8 + i * 8)
            if off == 0xffffffff || word == 0 { continue }
            let x = i % n[4], y = i / n[4]
            out.append(Tile(x: b.x * n[4] + x, y: b.y * n[5] + y, area: Box(x0: b.area.x0 + x * w, y0: b.area.y0 + y * h, x1: b.area.x0 + (x + 1) * w, y1: b.area.y0 + (y + 1) * h), file: b.file, off: off * 2, word: word))
        }
        return out
    }

    func packed(_ t: Tile) throws -> [UInt8] { return try files[t.file].read(t.off, t.size) }

    func unpacked(_ t: Tile) throws -> [UInt8] {
        let d = try packed(t)
        switch t.word >> 24 & 3 {
        case 0: return d
        case 1:
            var out: [UInt8] = [], o = 0
            while o + 6 < d.count {
                let n = u32(d, o)
                if n == 0 || n > 1 << 24 { break }
                let p = try Zlib.unpack(d[(o + 4)...], max: n)
                out += p; o = d.count      // one piece per tile on every card seen; more pieces would be found by their length
            }
            return out
        default: throw Fail("a map tile is packed in a way the app does not know")
        }
    }

    // MARK: size and shape of an area

    struct Plan { var bytes: Int64 = 0; var tiles = 0; var kept: [Box] = [] }

    /// Sizes per tile, read once from the card (44 MB of tables), so that every later question is quick.
    private var index: [Int: [(sizes: [Int32], sum: Int64, count: Int)]] = [:]
    private(set) var farBytes: Int64 = 0

    func loadIndex(_ job: Job? = nil) throws {
        if !index.isEmpty { return }
        job?.step("Reading the map", total: Int64(blocks.values.joined().reduce(0) { $0 + $1.size }))
        var ix: [Int: [(sizes: [Int32], sum: Int64, count: Int)]] = [:], far = Int64(head.count) + Int64(files.count) * 48
        for l in 0...7 {
            var rows: [(sizes: [Int32], sum: Int64, count: Int)] = []
            for b in blocks[l]! {
                let t = try blockTable(b), n = levels[l]!.n
                var z = [Int32](repeating: 0, count: n[4] * n[5]), sum = Int64(0), c = 0
                for i in 0..<z.count {
                    let off = u32(t, 4 + i * 8), k = u32(t, 8 + i * 8) & 0xffffff
                    if off == 0xffffffff || k < 64 { continue }      // blank tiles share a few bytes
                    let a = (k + 3) & ~3; z[i] = Int32(a); sum += Int64(a); c += 1
                }
                if !RoadMap.cut.contains(l) { far += sum + Int64(b.size) }
                rows.append((z, sum, c)); try job?.add(b.size)
            }
            ix[l] = rows
        }
        farBytes = far; index = ix
    }

    /// Bytes and outline of what stays. Exact but for a few bytes of filling.
    func plan(_ region: Region) throws -> Plan {
        try loadIndex()
        let all = region.isEmpty, hit = AreaHit(shapes: region.shapes())
        var p = Plan(); p.bytes = farBytes
        for l in RoadMap.cut.sorted() {
            let n = levels[l]!.n
            for (b, ix) in zip(blocks[l]!, index[l]!) {
                var kind = AreaHit.Kind.all
                if !all { kind = hit.narrowed(b.area) }
                switch kind {
                case .none: continue
                case .all:
                    p.bytes += ix.sum + Int64(b.size); if l == 7 { p.tiles += ix.count; if ix.count > 0 { p.kept.append(b.area) } }
                case .some(let h):
                    p.bytes += Int64(b.size)
                    let w = (b.area.x1 - b.area.x0) / n[4], hh = (b.area.y1 - b.area.y0) / n[5]
                    for y in 0..<n[5] {
                        var from = -1
                        for x in 0...n[4] {
                            let a = Box(x0: b.area.x0 + x * w, y0: b.area.y0 + y * hh, x1: b.area.x0 + (x + 1) * w, y1: b.area.y0 + (y + 1) * hh)
                            let on = x < n[4] && h.hit(a)
                            if on { let z = Int64(ix.sizes[y * n[4] + x]); p.bytes += z; if l == 7 { p.tiles += z > 0 ? 1 : 0; if from < 0 { from = x } } }
                            else if from >= 0 { p.kept.append(Box(x0: b.area.x0 + from * w, y0: a.y0, x1: b.area.x0 + x * w, y1: a.y1)); from = -1 }
                        }
                    }
                }
            }
        }
        return p
    }

    // MARK: cutting

    static func fileName(_ i: Int) -> String { return i == 0 ? "VIT_NA.hafp" : String(format: "VIT_NA.hafp%02d", i) }

    func trim(_ region: Region, to out: String, _ job: Job? = nil) throws {
        let blank = try files[files.count > 1 ? 1 : 0].read(0, 48), blankWord = 21 | 1 << 24
        guard blank.count == 48, files.count > 1, u32(blank, 0) < 4096 else { throw Fail("no blank tile where it should be") }
        let hit = AreaHit(shapes: region.shapes())
        var h = head, pos: [Int] = [], small: [Int: Int] = [:]
        try FS.mkdirs(out)
        let fo = try (0..<files.count).map { try Writer(FS.join(out, RoadMap.fileName($0))) }
        try fo[0].write(head)
        for f in fo { try f.align4(); pos.append(f.pos); try f.write(blank) }
        for l in 0...7 {
            let n = levels[l]!.n
            for b in blocks[l]! {
                var kind = AreaHit.Kind.all
                if RoadMap.cut.contains(l) { kind = hit.narrowed(b.area) }
                if case .none = kind { put32(&h, tableAt + b.entry, 0xffffffff); h.replaceSubrange((tableAt + b.entry + 4)..<(tableAt + b.entry + 6), with: le16(2)); continue }
                var t = try blockTable(b)
                for tile in tiles(l, b, t) {
                    let k = 4 + (tile.y % n[5] * n[4] + tile.x % n[4]) * 8
                    if case .some(let s) = kind, !s.hit(tile.area) { put32(&t, k, pos[tile.file] / 2); put32(&t, k + 4, blankWord); continue }
                    let key = tile.file << 40 | tile.off
                    if tile.size < 64, let at = small[key] { put32(&t, k, at); continue }
                    let f = fo[tile.file]
                    try f.align4()
                    let at = f.pos / 2
                    if tile.size < 64 { small[key] = at }
                    try f.write(try packed(tile)); try job?.add(tile.size)
                    put32(&t, k, at)
                }
                try fo[0].align4()
                put32(&h, tableAt + b.entry, fo[0].pos / 2)
                try fo[0].write(t)
            }
        }
        for f in fo { try f.align4() }
        try fo[0].patch(0, h)
        for f in fo { try f.finish() }
    }

    /// Reads a cut map back: every kept tile is byte for byte the original, every other one is blank. Returns the number of kept tiles.
    static func verify(_ out: String, against src: RoadMap, _ region: Region, _ job: Job? = nil) throws -> Int {
        let b = try RoadMap(out), hit = AreaHit(shapes: region.shapes())
        guard b.head.prefix(256) == src.head.prefix(256) else { throw Fail("the cut map has another head") }
        var count = 0
        for l in 0...7 {
            let old = Dictionary(uniqueKeysWithValues: src.blocks[l]!.map { ($0.entry, $0) }), new = Dictionary(uniqueKeysWithValues: b.blocks[l]!.map { ($0.entry, $0) })
            for (e, x) in old {
                let kind: AreaHit.Kind = cut.contains(l) ? hit.narrowed(x.area) : .all
                if case .none = kind { if new[e] != nil { throw Fail("a block outside the area is still there") }; continue }
                guard let y = new[e] else { throw Fail("a map block is missing") }
                let s = src.tiles(l, x, try src.blockTable(x)), t = b.tiles(l, y, try b.blockTable(y))
                guard s.count == t.count else { throw Fail("a map block has another number of tiles") }
                for (p, q) in zip(s, t) {
                    if case .some(let h) = kind, !h.hit(p.area) { if q.size != 21 { throw Fail("a tile outside the area is not blank") }; continue }
                    guard p.word == q.word, p.x == q.x, p.y == q.y, try src.packed(p) == b.packed(q) else { throw Fail("a map tile differs from the original") }
                    count += 1; try job?.add(p.size)
                }
            }
        }
        return count
    }

    // MARK: roads, for the picker

    /// Main roads of one tile. Only shape and class are read; a tile that looks wrong gives no roads.
    func roads(_ tile: Tile, _ level: Int) -> [Road] {
        guard tile.size >= 64, let d = try? unpacked(tile), d.count > 16, d[7] != 0xff else { return [] }
        let w = u32(d, 0), r = Int(d[7]) * 2, end = d.count
        if w >> 13 & 3 == 1 || w >> 13 & 3 == 2 || r + 20 > end { return [] }
        let h = u16(d, r), fl = roadFlags[level] ?? 0, org = fl >> 4 & 1, c3 = fl >> 6 & 1 == 1, norm = levels[level]!.norm
        let sx = Double(tile.area.x1 - tile.area.x0) / Double(norm.0), sy = Double(tile.area.y1 - tile.area.y0) / Double(norm.1)
        var q = r + 2, out: [Road] = []
        if h & 0x8000 == 0 { q += 4 }
        if h & 0x4000 == 0 { q += 6 }
        if h & 0x100 != 0 { q += 6 }
        if h & 0x200 != 0 { q += 6 }
        for c in 0..<(h >> 10 & 15) {
            guard q + c * 6 + 6 <= end else { return out }
            let o = u32(d, q + c * 6), cnt = u16(d, q + c * 6 + 4) & 0x1fff
            if o == 0xffffffff || cnt == 0 { continue }
            var m = r + o * 2 + 2
            guard m <= end else { return out }
            let cw = u16(d, m - 2)
            for _ in 0..<cnt {
                guard m + 16 <= end else { return out }
                let w0 = u32(d, m), a1 = u16(d, m + 4), a = u16(d, m + 8)
                var p = m + 10, a2 = 0, a3 = 0, ri = 0
                if a & 1 != 0 { a2 = u16(d, p); p += 2 }
                if a2 & 1 != 0 { a3 = u16(d, p); p += 2 }
                if a2 & 2 != 0 { ri = u16(d, p) }
                let darc = a & 0x10 == 0 ? 0 : a2 != 0 ? (a2 >> 7 & 7) + 1 : 1
                let st = a & 8 == 0 ? 0 : a2 == 0 ? 1 : ri != 0 ? (ri >> 2 & 15) + 1 : (a2 >> 10 & 3) + 1
                let sts = a & 8 == 0 ? 0 : a2 & 8 != 0 ? 2 : 1
                var sz = 6 + darc * 8 + (cw & 4 != 0 ? 0 : 4)
                sz += cw & 2 != 0 ? 0 : cw & 0x10 != 0 ? 8 : 4
                sz += (cw & 1 != 0 ? 0 : 2) + (a1 & 0x8000 != 0 ? 0 : 2) + st * 2 * (sts + 1)
                sz += 4 * org + (a >> 6 & 1) * 4 + (a >> 2 & 1) * 2 + (cw >> 8 & 1) * 2 + (cw >> 9 & 1) * 2 + (a3 & 7).nonzeroBitCount * 2
                sz += 2 * (org & orgdir) + 2 * (a3 >> 3 & 1) + 2 * (a3 >> 4 & 1) + 4 * (org & ext)
                var s = m + (w0 & 0x3f) * 2
                for _ in 0..<(w0 >> 6 & 0xff) {
                    guard s + 6 <= end else { return out }
                    let np = u32(d, s) & 0x3ff
                    var v = s + u16(d, s + 4), pts: [(x: Double, y: Double)] = []
                    guard v + np * (c3 ? 3 : 4) <= end else { return out }
                    for _ in 0..<np {
                        let x, y: Int
                        if c3 { let z = Int(d[v]) | Int(d[v + 1]) << 8 | Int(d[v + 2]) << 16; x = z & 0xfff; y = z >> 12; v += 3 } else { x = u16(d, v); y = u16(d, v + 2); v += 4 }
                        pts.append((Double(tile.area.x0) + Double(x) * sx, Double(tile.area.y0) + Double(y) * sy))
                    }
                    if pts.count > 1 { out.append(Road(cls: a >> 12, pts: pts)) }
                    s += sz
                }
                if w0 >> 14 == 0 { return out }
                m += (w0 >> 14) * 2
            }
        }
        return out
    }

    /// Tiles of one level that touch a box.
    func tiles(_ l: Int, in view: Box) -> [Tile] {
        return blocks[l]!.filter { $0.area.touches(view) }.flatMap { b in ((try? blockTable(b)).map { tiles(l, b, $0) } ?? []).filter { $0.area.touches(view) } }
    }
}
