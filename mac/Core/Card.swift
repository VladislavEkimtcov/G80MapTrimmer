// What is on a card, or in a backup folder.
import Foundation

final class Card {
    static let mapFolder = "Data/Nation/NA/Map", searchFolder = "Data/Nation/NA/Search", marker = "G80MapTrimmer.json"
    enum Kind: String { case factory = "factory map card", trimmed = "trimmed card", unfinished = "unfinished card", foreign = "map card the app does not know", other = "no map card", blank = "empty" }

    let root: String, files: [Entry], sizes: [String: Int64], kind: Kind
    let mapDate: String?, software: String?, note: Marker?, missing: [String]
    /// A backup made by this app: the folder that holds card/ and backup.json.
    let backup: BackupNote?

    init(_ path: String) throws {
        var r = path
        while r.count > 1 && r.hasSuffix("/") { r.removeLast() }
        backup = BackupNote.read(r)
        if backup != nil { r = FS.join(r, "card") }
        guard FS.isDir(r) else { throw Fail("\(path) is not there") }
        root = r
        let all = try FS.files(r)
        files = all.filter { Catalog.shared.part($0.path).role != "junk" }
        var s: [String: Int64] = [:]
        for f in files { s[Catalog.shared.part(f.path).id, default: 0] += f.size }
        sizes = s
        let have = Set(files.map { $0.path.lowercased() })
        missing = Catalog.shared.needed.filter { !have.contains($0.lowercased()) }
        note = Marker.read(r)
        var date: String?
        if let h = try? Reader(FS.join(r, Card.mapFolder, "VIT_NA.hafp")).read(0x40, 48) {
            let t = String(decoding: h.prefix { $0 != 0 }, as: UTF8.self)
            if t.hasPrefix("DATA_VERSION_") { date = t.dropFirst(13).split(separator: ".").prefix(3).joined(separator: "-") }
        }
        mapDate = date
        software = (try? FS.readData(FS.join(r, ".lge.upgrade.xml"))).flatMap { d -> String? in
            let t = String(decoding: d.prefix(200_000), as: UTF8.self)
            guard let a = t.range(of: "<version>"), let b = t.range(of: "</version>", range: a.upperBound..<t.endIndex) else { return nil }
            return String(t[a.upperBound..<b.lowerBound])
        }
        if note?.state == "writing" { kind = .unfinished }
        else if missing.isEmpty { kind = note != nil ? .trimmed : .factory }
        else if have.contains("bin/appnavi") || (s["map"] ?? 0) > 0 || (s["core"] ?? 0) > 0 { kind = .foreign }
        else { kind = files.isEmpty ? .blank : .other }
    }

    func size(_ part: String) -> Int64 { return sizes[part] ?? 0 }
    var bytes: Int64 { return files.reduce(0) { $0 + $1.size } }
    var isMap: Bool { return kind == .factory || kind == .trimmed }
    func entries(_ part: String) -> [Entry] { return files.filter { Catalog.shared.part($0.path).id == part } }
}

/// G80MapTrimmer.json on a card: what was kept, so that the next change can start from it.
struct Marker {
    var state = "done", wish = Wish(), mapDate = "", app = ""

    static func read(_ root: String) -> Marker? {
        guard let d = try? FS.readData(FS.join(root, Card.marker)), let j = (try? JSONSerialization.jsonObject(with: d)) as? [String: Any] else { return nil }
        var m = Marker()
        m.state = j["state"] as? String ?? "done"; m.mapDate = j["map"] as? String ?? ""; m.app = j["app"] as? String ?? ""
        m.wish.region.boxes = (j["boxes"] as? [[NSNumber]] ?? []).filter { $0.count == 4 }.map { Box(x0: $0[0].intValue, y0: $0[1].intValue, x1: $0[2].intValue, y1: $0[3].intValue) }
        m.wish.region.states = (j["states"] as? [String] ?? []).filter { Geo.shared.byCode[$0] != nil }
        m.wish.region.marginKm = min(200, max(0, j["marginKm"] as? Int ?? 50))
        m.wish.keep = Set(j["keep"] as? [String] ?? [])
        m.wish.search = SearchPlan(states: j["search"] as? [String] ?? [], places: j["places"] as? Bool ?? true, addresses: j["addresses"] as? Bool ?? true)
        return m
    }

    func write(_ root: String) throws {
        let r = wish.region
        let j: [String: Any] = ["about": "Written by G80MapTrimmer. This card holds a part of the car's own map.", "state": state, "app": app, "map": mapDate,
                                "boxes": r.boxes.map { [$0.x0, $0.y0, $0.x1, $0.y1] }, "states": r.states, "marginKm": r.marginKm, "keep": wish.keep.sorted(),
                                "search": wish.search.states, "places": wish.search.places, "addresses": wish.search.addresses]
        let d = try JSONSerialization.data(withJSONObject: j, options: [.prettyPrinted, .sortedKeys])
        try Files.writeText(FS.join(root, Card.marker), String(decoding: d, as: UTF8.self) + "\n")
    }
}

/// backup.json beside card/: every file with its SHA-256.
struct BackupNote {
    var name = "", date = "", mapDate = "", full = false
    var files: [(path: String, size: Int64, time: Int64, sha: String)] = []

    static func read(_ folder: String) -> BackupNote? {
        let p = FS.join(folder, "backup.json")
        guard FS.isFile(p), let d = try? FS.readData(p), let j = (try? JSONSerialization.jsonObject(with: d)) as? [String: Any], j["format"] as? Int == 1, let fs = j["files"] as? [[Any]] else { return nil }
        var b = BackupNote()
        b.name = j["name"] as? String ?? ""; b.date = j["date"] as? String ?? ""; b.mapDate = j["map"] as? String ?? ""; b.full = j["full"] as? Bool ?? false
        for f in fs {
            guard f.count == 4, let p = f[0] as? String, let s = f[1] as? NSNumber, let t = f[2] as? NSNumber, let h = f[3] as? String, !p.hasPrefix("/"), !p.components(separatedBy: "/").contains("..") else { return nil }
            b.files.append((p, s.int64Value, t.int64Value, h))
        }
        return b
    }

    func write(_ folder: String) throws {
        let j: [String: Any] = ["format": 1, "name": name, "date": date, "map": mapDate, "full": full, "files": files.map { [$0.path, $0.size, $0.time, $0.sha] as [Any] }]
        try Files.writeText(FS.join(folder, "backup.json"), String(decoding: try JSONSerialization.data(withJSONObject: j, options: [.sortedKeys]), as: UTF8.self))
    }
    var bytes: Int64 { return files.reduce(0) { $0 + $1.size } }
}

/// What the new card should hold.
struct Wish: Equatable {
    var region = Region()
    var search = SearchPlan()
    var keep = Set(Catalog.shared.options.filter { $0.keep }.map { $0.id })
    var other = false         // apps and other files of the source go along
}
