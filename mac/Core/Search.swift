// The search files: places, streets, crossings, towns, phone numbers, zip codes. Kept for the chosen states only.
//
// A state has its own small index (NA_IL_LE.ihafsz). Its matches point into files for the whole continent: a record there, and names in one list
// of names. This follows every pointer of the chosen states and keeps the 4 KB blocks they land in; all other blocks become one shared block of
// zeros, so a file keeps its full size for the car and takes little room on the card. Packed files ("HAFZ", name ends in z): 32 bytes head,
// per block u32 offset / 4 and u16 length, u16 length of the last block, then one zlib stream per block.
// A kind of search that is switched off gets the form the card itself uses for "none here" (all counts 0).
import Foundation

private let B = 4096

/// A search file, packed or not, seen unpacked.
class SearchFile {
    let r: Reader, name: String, packed: Bool, size: Int, count: Int
    private let head: [UInt8]
    private var entries: [(off: Int, len: Int)] = []
    var keep = Set<Int>()
    var changed: [Int: [UInt8]] = [:]
    private var memo: [Int: [UInt8]] = [:]
    private(set) var nameBase = 0, nameEnd = 0

    init(_ path: String) throws {
        r = try Reader(path); name = FS.basename(path)
        head = try r.read(0, min(32, r.size))
        packed = head.starts(with: Array("HAFZ".utf8))
        size = packed ? u32(head, 8) | u32(head, 12) << 32 : r.size
        count = (size + B - 1) / B
        if packed {
            guard u16(head, 16) | u16(head, 22) << 16 == count, u16(head, 18) * 2 == B, count > 0 else { throw Fail("\(name): packed in a way the app does not know") }
            let t = try r.read(32, 6 * count)
            entries = (0..<count).map { (u32(t, 6 * $0) * 4, u16(t, 6 * $0 + 4)) }
        }
    }

    func forget() { memo.removeAll(keepingCapacity: true) }

    func length(_ i: Int) -> Int { return min(B, size - i * B) }

    func block(_ i: Int) throws -> [UInt8] {
        if let c = changed[i] { return c }
        if let m = memo[i] { return m }
        guard i >= 0 && i < count else { throw Fail("\(name): a place outside the file") }
        let b = packed ? try Zlib.unpack(try r.read(entries[i].off, entries[i].len)[...], max: B) : try r.read(i * B, length(i))
        if memo.count > 40000 { memo.removeAll(keepingCapacity: true) }
        memo[i] = b
        return b
    }

    func read(_ a: Int, _ n: Int) throws -> [UInt8] {
        if a % B + n <= B { let b = try block(a / B); guard a % B + n <= b.count else { throw Fail("\(name): a place outside the file") }; return Array(b[(a % B)..<(a % B + n)]) }
        var out: [UInt8] = []; out.reserveCapacity(n)
        var p = a
        while out.count < n { let b = try block(p / B), o = p % B, k = min(n - out.count, b.count - o); guard k > 0 else { throw Fail("\(name): a place outside the file") }; out += b[o..<(o + k)]; p += k }
        return out
    }

    func mark(_ a: Int, _ n: Int = 1) { if n > 0 { for i in (a / B)...min(count - 1, (a + n - 1) / B) { keep.insert(i) } } }

    func change(_ a: Int, _ v: Int) throws {
        for (i, x) in le32(v).enumerated() { let k = (a + i) / B; var b = try block(k); b[(a + i) % B] = x; changed[k] = b; keep.insert(k) }
    }

    struct Table { let kind: String; let entries: [(name: String, at: Int, v: [Int])] }      // v: the numbers behind the name; sizes and places in bytes

    lazy var tables: [Table] = (try? readTables()) ?? []
    private func readTables() throws -> [Table] {
        var out: [Table] = []
        for j in 0..<6 {
            let h = try read(0xc8 + 12 * j, 12), c = u32(h, 0), z = u32(h, 4), o = u32(h, 8)
            if c >= 64 { continue }
            for i in 0..<c {
                let b = try read(o * 2 + i * z * 2, z * 2)
                if b.count < 52 || Array(b[8..<12]) != Array("OFST".utf8) { continue }
                let q = u32(b, 48) * 2, t = try read(q, 16), n = u32(t, 4), ez = u32(t, 8), eo = u32(t, 12)
                guard n < 64, ez >= 4, ez < 512 else { throw Fail("\(name): a table the app does not know") }
                out.append(Table(kind: String(decoding: b[0..<4], as: UTF8.self), entries: try (0..<n).map { k in
                    let a = q + eo * 2 + k * ez * 2, e = try read(a, ez * 2)
                    return (String(decoding: e[0..<4], as: UTF8.self), a, (0..<(e.count - 4) / 4).map { u32(e, 4 + 4 * $0) * 2 })
                }))
            }
        }
        return out
    }
    func table(_ kind: String) -> Table? { return tables.first { $0.kind == kind } }

    /// Where the list of names lies; everything before it is kept.
    func findNames() throws {
        let off = u32(try read(0xc4, 4), 0) * 2, f = try read(off, 40)
        guard Array(f[28..<32]) == Array("STRG".utf8) else { throw Fail("\(name): no list of names where it should be") }
        nameBase = off + u32(f, 36) * 2 + 4; nameEnd = nameBase + u32(f, 32) * 2
        guard nameEnd <= size else { throw Fail("\(name): damaged list of names") }
        mark(0, nameBase)
    }
    func keepName(_ v: Int) throws {
        let a = nameBase + 2 * v
        if v == 0xffffffff || a >= nameEnd { return }
        mark(a, 2 + Int(try block(a / B)[a % B]))
    }

    /// The beginning, the end, and 4 MB around every table: what the map program reads when it starts (seen in its read log), and plenty more.
    func keepFrame() {
        let m = 4 << 20
        mark(0, min(size, m)); mark(max(0, size - m), min(size, m))
        for t in tables { for e in t.entries { for a in [e.at, e.v[3], e.v.count > 14 && e.v[14] < size ? e.v[14] : e.v[3], e.v.count > 5 && e.v[5] < size ? e.v[5] : e.v[3]] where a < size { mark(max(0, a - m), min(size, a + m) - max(0, a - m)) } } }
    }

    /// "None here", the way the card's own files say it: counts and sizes of the tree and of the matches are 0. Their blocks are dropped.
    func empty(_ kinds: Set<String>) throws {
        var drop = Set<Int>()
        for t in tables where kinds.contains(t.kind) {
            for e in t.entries where e.v.count >= 19 {
                for (a, n) in [(e.v[5], e.v[4]), (e.v[16], e.v[15])] where n > 2 * B && a + n <= size { drop.formUnion((a / B + 1)..<((a + n) / B)) }
                for k in [4, 9, 10, 15, 18] { try change(e.at + 4 + 4 * k, 0) }
            }
        }
        keep.subtract(drop.subtracting(changed.keys))
    }

    /// Writes the packed form with the blocks in `keep`; the others all are the one block of zeros.
    func write(_ out: String, _ job: Job? = nil) throws {
        let zero = Zlib.pack([UInt8](repeating: 0, count: B)), w = try Writer(out)
        var start = 32 + 6 * count + 2; start = (start + 3) / 4 * 4
        var h = packed ? head : Array("HAFZ".utf8) + le32(10100) + le32(size & 0xffffffff) + le32(size >> 32) + le16(count & 0xffff) + le16(B / 2) + le16(1) + le16(count >> 16) + [UInt8](repeating: 0, count: 8)
        h += [UInt8](repeating: 0, count: start - 32)
        try w.write(h)
        var tab: [UInt8] = []; tab.reserveCapacity(6 * count + 2)
        let z = le32(w.pos / 4) + le16(zero.count)
        try w.write(zero); try w.align4()
        for i in 0..<count {
            if !keep.contains(i) { tab += z; continue }
            let p: [UInt8]
            if let c = changed[i] { p = Zlib.pack(c) } else if packed { p = try r.read(entries[i].off, entries[i].len) } else { p = Zlib.pack(try r.read(i * B, length(i))) }
            tab += le32(w.pos / 4) + le16(p.count)
            try w.write(p); try w.align4(); try job?.add(p.count)
        }
        try w.patch(32, tab + le16(length(count - 1)))
        try w.finish()
    }

    /// Reads a written file back against this one.
    func verify(_ out: String, _ job: Job? = nil) throws {
        let t = try SearchFile(out)
        guard t.packed, t.size == size, t.count == count, u16(try t.r.read(32 + 6 * count, 2), 0) == length(count - 1) else { throw Fail("\(name): read back different") }
        for i in 0..<count where keep.contains(i) || i % 997 == 0 {
            guard try t.block(i) == (keep.contains(i) ? block(i) : [UInt8](repeating: 0, count: B)) else { throw Fail("\(name): read back different") }
            t.forget()
        }
    }
}

struct SearchState { let num: Int, code: String, name: String }

struct SearchPlan: Equatable { var states: [String] = []; var places = true, addresses = true }      // no states = all of them, nothing is cut

final class SearchData {
    static let details = ["CommonPOI", "AddressPOI", "InterPOI", "CityPOI", "PostalCodePOI"]
    let folder: String
    let states: [SearchState]
    private let info: [String]

    init(_ folder: String) throws {
        self.folder = folder
        info = try SearchData.lines(FS.join(folder, "ihafs.info"))
        states = info.map { $0.components(separatedBy: "|") }.filter { $0.count >= 6 && Int($0[0]) != nil && $0[1] != "~" }.map { SearchState(num: Int($0[0])!, code: $0[1], name: $0[5]) }
    }

    static func lines(_ p: String) throws -> [String] {
        var d = [UInt8](try FS.readData(p))
        if d.starts(with: [0xef, 0xbb, 0xbf]) { d.removeFirst(3) }
        return String(decoding: d, as: UTF8.self).components(separatedBy: "\r\n")
    }

    /// Lines without a state stay, and those of the chosen states.
    static func filter(_ L: [String], _ codes: Set<String>) -> [String] { return L.filter { let f = $0.components(separatedBy: "|"); return f.count < 6 || codes.contains(f[1]) } }

    func path(_ stem: String) throws -> String {
        for e in [".ihafsz", ".ihafs"] { let p = FS.join(folder, stem + e); if FS.isFile(p) { return p } }
        throw Fail("search file \(stem) is missing")
    }

    /// Which files of the folder go along unchanged.
    func plain(_ file: String, _ codes: Set<String>) -> Bool {
        if file.hasSuffix(".info") { return false }
        let stem = file.components(separatedBy: ".")[0]
        if SearchData.details.contains(stem) || stem == "NA_ALL_LE" { return false }
        guard let s = states.filter({ stem.hasPrefix("NA_\($0.code)_") }).max(by: { $0.code.count < $1.code.count }) else { return true }
        return codes.contains(s.code) && (stem != "NA_\(s.code)_LE" || !file.contains(".ihafs"))
    }

    /// Approximate bytes of the result, for the size shown while choosing. Measured on the 2023 map; the real files are built when the card is.
    func estimate(_ p: SearchPlan) -> Int64 {
        let names = (try? FS.listdir(folder)) ?? []
        func sz(_ n: String) -> Int64 { return FS.size(FS.join(folder, n)) }
        let all = names.filter { Catalog.shared.part("Data/Nation/NA/Search/" + $0).id == "search" }.reduce(Int64(0)) { $0 + sz($1) }
        if p.states.isEmpty && p.places && p.addresses { return all }
        let codes = Set(p.states.isEmpty ? states.map { $0.code } : p.states)
        var n: Int64 = names.filter { plain($0, codes) && Catalog.shared.part("Data/Nation/NA/Search/" + $0).id == "search" }.reduce(0) { $0 + sz($1) }
        let i = codes.reduce(Int64(0)) { $0 + ((try? path("NA_\($1)_LE")).map { FS.size($0) } ?? 0) }
        // measured on 1, 7 and all 97 states: states share more and more of the names
        let k = scale()
        func m(_ v: Double) -> Int64 { return Int64(v * k) }
        n += m(52e6) + (p.places ? min(m(113e6) + i * 2, m(230e6) + i) : 0) + (p.addresses ? min(m(30e6) + i * 28 / 10, m(230e6) + i * 21 / 10) : 0)
        return min(n, all)
    }

    /// This map against the measured one: the unpacked size of the places, which trimming does not change.
    private func scale() -> Double {
        guard let q = try? path("CommonPOI"), let r = try? Reader(q), let h = try? r.read(0, 16) else { return 1 }
        let size = h.starts(with: Array("HAFZ".utf8)) ? (8..<16).reversed().reduce(0) { $0 << 8 | Int(h[$1]) } : r.size
        return min(4, Double(size) / 936_301_854)
    }

    func build(_ plan: SearchPlan, to out: String, _ job: Job? = nil) throws {
        let codes = plan.states.isEmpty ? states.map { $0.code } : plan.states
        guard codes.allSatisfy({ c in states.contains { $0.code == c } }), !codes.isEmpty else { throw Fail("a chosen state is not on this card") }
        try FS.mkdirs(out)
        var F: [String: SearchFile] = [:]
        for d in SearchData.details { let f = try SearchFile(try path(d)); try f.findNames(); F[d] = f }
        let kinds: [(String, String)] = [("CommonPOI", "PINR"), ("AddressPOI", "PIST"), ("InterPOI", "PIIT"), ("CityPOI", "PICT")]
        var W: [String: SearchFile.Table] = [:]
        for (f, k) in kinds { guard let t = F[f]!.table(k), t.entries[0].v.count > 5 else { throw Fail("\(F[f]!.name): no table \(k)") }; W[f] = t }
        guard W["AddressPOI"]!.entries.count > 1, W["InterPOI"]!.entries.count > 1 else { throw Fail("the search files have a layout the app does not know") }

        let total = codes.reduce(Int64(0)) { $0 + FS.size((try? path("NA_\($1)_LE")) ?? "") }
        job?.step("Collecting places and addresses", total: total)
        var off = Set<String>()
        if !plan.places { off.formUnion(["DSRC", "DSTL"]) }
        if !plan.addresses { off.formUnion(["DSRT", "DSIT"]) }
        for c in codes {
            let ix = try SearchFile(try path("NA_\(c)_LE")), num = states.first { $0.code == c }!.num
            try autoreleasepool { try collect(ix, F, W, num, off, job) }
            let name = "NA_\(c)_LE.ihafsz", to = FS.join(out, name)
            if off.isEmpty && ix.packed { _ = try Files.copy(ix.r.path, to, time: 0) } else {
                ix.keep = Set(0..<ix.count); try ix.empty(off); try ix.write(to); try ix.verify(to)
            }
            try job?.add(Int(FS.size(ix.r.path)))
        }
        // "around me" and the exits of motorways lie between the names and the records of the places, the zip search behind the names: kept whole
        let C = F["CommonPOI"]!, P = F["PostalCodePOI"]!
        C.keepFrame()
        if plan.places { C.mark(C.nameEnd, W["CommonPOI"]!.entries[0].v[5] - C.nameEnd) } else { try C.empty(["DSAR", "DSHW"]) }
        P.mark(P.nameEnd, P.size - P.nameEnd)
        guard let zt = P.tables.first?.entries.first?.v, zt.count > 16 else { throw Fail("PostalCodePOI: no table") }
        let zips = try P.read(zt[16], zt[15])
        for i in stride(from: 12, to: zips.count - 3, by: 16) { try P.keepName(u32(zips, i)) }
        for d in SearchData.details where d != "CommonPOI" { F[d]!.keepFrame() }
        // the search over all states at once stays blank: its finds would point into what is blank here
        let all = try SearchFile(try path("NA_ALL_LE")); all.mark(0, min(all.size, 1 << 20)); all.mark(all.size - 1)

        let files = SearchData.details.map { ($0, F[$0]!) } + [("NA_ALL_LE", all)]
        job?.step("Writing the search files", total: files.reduce(Int64(0)) { $0 + Int64($1.1.keep.count) * 2600 })
        for (n, f) in files { let to = FS.join(out, n + ".ihafsz"); try f.write(to, job); try f.verify(to) }

        let set = Set(codes)
        var L = SearchData.filter(info, set).joined(separator: "\r\n")
        for n in SearchData.details + ["NA_ALL_LE"] + codes.map({ "NA_\($0)_LE" }) { L = L.replacingOccurrences(of: "|\(n).ihafs|", with: "|\(n).ihafsz|") }
        try Files.writeText(FS.join(out, "ihafs.info"), "\u{feff}" + L)
        for n in try FS.listdir(folder) where n.hasSuffix(".info") && n != "ihafs.info" && !n.hasPrefix(".") {
            try Files.writeText(FS.join(out, n), "\u{feff}" + SearchData.filter(try SearchData.lines(FS.join(folder, n)), set).joined(separator: "\r\n"))
        }
    }

    private static let placeFields: [(name: String, size: Int)] = [("no", -1), ("street", 4), ("phone", 4), ("zip", 4), ("cat", 2), ("gate", 4), ("link", 4), ("side", 1), ("rd", 1), ("name", 4)]

    private func collect(_ ix: SearchFile, _ F: [String: SearchFile], _ W: [String: SearchFile.Table], _ num: Int, _ off: Set<String>, _ job: Job?) throws {
        let C = F["CommonPOI"]!, A = F["AddressPOI"]!, I = F["InterPOI"]!, T = F["CityPOI"]!
        for t in ix.tables where ["DSRC", "DSTL", "DSRT", "DSIT", "DSCT"].contains(t.kind) && !off.contains(t.kind) {
            guard let v = t.entries.first?.v, v.count > 17 else { throw Fail("\(ix.name): a table the app does not know") }
            let size = v[15], step = v[17]
            if size == 0 { continue }
            guard step == (t.kind == "DSRC" || t.kind == "DSTL" ? 22 : 8) else { throw Fail("\(ix.name): matches of an unknown size") }
            let buf = try ix.read(v[16], size)
            var seen = Set<Int>()
            for q in stride(from: 0, to: size / step * step, by: step) {
                let r = u32(buf, q), nm = u32(buf, q + 4)
                if q % (step << 14) == 0 { try job?.add(0) }
                switch t.kind {
                case "DSRC", "DSTL":
                    try C.keepName(nm)
                    if !seen.insert(r).inserted { continue }
                    let a = W["CommonPOI"]!.entries[0].v[5] + 2 * r, n = min(320, C.size - a), b = try C.read(a, n); C.mark(a, n)
                    guard b[0..<8] == buf[(q + 8)..<(q + 16)] else { throw Fail("\(ix.name): a place is not where the index says") }
                    let fl = u16(b, 12); var p = 14
                    for (i, f) in SearchData.placeFields.enumerated() where fl >> i & 1 == 1 {
                        if f.size < 0 { p += 1 + Int(b[p]); continue }
                        if f.name == "street" || f.name == "phone" || f.name == "zip" || f.name == "name" { try C.keepName(u32(b, p)) }
                        p += f.size
                    }
                case "DSRT":
                    try A.keepName(nm)
                    if !seen.insert(r).inserted { continue }
                    let a = W["AddressPOI"]!.entries[0].v[5] + 2 * r, g = u16(try A.read(a, 18), 16), b = try A.read(a, 18 + 12 * g); A.mark(a, b.count)
                    guard u32(b, 8) / 1000000 == num else { throw Fail("\(ix.name): a street of another state") }
                    try A.keepName(u32(b, 12))
                    for j in 0..<g {
                        let o = 18 + 12 * j, fs = u32(b, o + 4)
                        try A.keepName(u32(b, o))
                        if fs != 0xffffffff { A.mark(W["AddressPOI"]!.entries[1].v[5] + 2 * fs, max(1, u16(b, o + 8) * 2)) }
                    }
                case "DSIT":
                    try I.keepName(nm)
                    if !seen.insert(r).inserted { continue }
                    let a = W["InterPOI"]!.entries[0].v[5] + 2 * r, b = try I.read(a, 12); I.mark(a, 12); try I.keepName(u32(b, 0))
                    let o = W["InterPOI"]!.entries[1].v[5] + 2 * u32(b, 4), sz = u16(b, 8) * 2, ct = u16(b, 10); I.mark(o, max(1, sz))
                    let d = try I.read(o, min(max(12, sz), I.size - o))
                    for j in 0..<min(ct, d.count / 12) { try I.keepName(u32(d, 12 * j + 8)) }
                default:
                    try T.keepName(nm)
                    let a = W["CityPOI"]!.entries[0].v[5] + 2 * r, b = try T.read(a, 16); T.mark(a, 16); try T.keepName(u32(b, 12))
                }
            }
        }
    }
}
