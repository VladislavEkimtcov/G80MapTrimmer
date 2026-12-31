// The three jobs: back up, restore, trim. The order of the steps is what keeps a car safe:
//   * the files that start a system update leave a card first and come back last, after everything else was read back;
//   * a trimmed card never holds an update: with half of the map gone it could stop in the middle;
//   * a card is only ever written from a complete copy somewhere else, so a pulled card or a full disk costs time, not the map.
import Foundation

enum Work {
    static let spare: Int64 = 20_000_000

    // MARK: backup

    /// Copies the whole card into a new folder below `into`, reads the copy back, and returns the folder.
    static func backup(_ card: Card, into: String, now: Date = Date(), _ job: Job) throws -> String {
        guard card.backup == nil else { throw Fail("This is a backup already.") }
        guard !card.files.isEmpty else { throw Fail("There is nothing on this card.") }
        let f = DateFormatter(); f.locale = Locale(identifier: "en_US_POSIX"); f.dateFormat = "yyyy-MM-dd HH.mm"
        let stamp = f.string(from: now), what = card.kind == .factory ? "Full map" : card.kind == .trimmed ? "Trimmed map" : "Card"
        var folder = FS.join(into, "\(what) \(stamp)"), n = 2
        while FS.exists(folder) || FS.exists(folder + ".partial") { folder = FS.join(into, "\(what) \(stamp) (\(n))"); n += 1 }
        let part = folder + ".partial"
        try FS.mkdirs(into)
        if FS.diskUsage(into).free < card.bytes + spare { throw Fail("The backup needs \(formatBytes(card.bytes)) on this computer. Only \(formatBytes(FS.diskUsage(into).free)) are free.") }
        do {
            var b = BackupNote(); b.name = FS.basename(folder); b.date = stamp; b.mapDate = card.mapDate ?? ""; b.full = card.kind == .factory
            job.step("Copying the card", total: card.bytes)
            for e in card.files { b.files.append((e.path, e.size, e.time, try Files.copy(FS.join(card.root, e.path), FS.join(part, "card", e.path), time: e.time, job))) }
            job.step("Checking the copy", total: card.bytes)
            for e in b.files where try Files.hash(FS.join(part, "card", e.path), fresh: true, job) != e.sha { throw Fail("The copy of \(e.path) is not the same as on the card.") }
            try FS.mkdirs(FS.join(part, "card"))
            try b.write(part)
            try FS.rename(part, folder)
            return folder
        } catch { try? FS.remove(part); throw error }
    }

    // MARK: writing a card

    private struct Item { let from: String, to: String; let size: Int64, time: Int64; let sha: String? }

    static func checkTarget(_ root: String) throws {
        let k = FS.kind(root)
        if FS.isVolume(root) && k != "msdos" { throw Fail("This card is formatted as \(k == "exfat" ? "exFAT" : k.uppercased()). The car reads only FAT32: format it as FAT32 (MS-DOS) with one MBR partition first.") }
        let probe = FS.join(root, ".g80trim-test")
        do { try Files.writeText(probe, "x"); try FS.remove(probe) } catch { throw Fail("This card cannot be written. Is its lock switch on?") }
    }

    /// Makes the card hold exactly `items` where a map card's files belong. `wipe`: every other file goes, too.
    private static func put(_ items: [Item], on root: String, wipe: Bool, note: Marker?, _ job: Job) throws {
        let c = Catalog.shared
        let trigger = Set(c.trigger.map { $0.lowercased() })
        let want = Dictionary(uniqueKeysWithValues: items.map { ($0.to.lowercased(), $0) })
        // 1. nothing may start an update from a half-written card
        for t in c.trigger { try FS.remove(FS.join(root, t)) }
        FS.syncVolume(root)
        var open = note ?? Marker(); open.state = "writing"; try open.write(root)      // a restore that stops halfway must not look finished either
        // 2. what does not belong there goes
        for e in try FS.files(root) {
            let role = c.part(e.path).role
            if want[e.path.lowercased()] == nil && role != "marker" && role != "junk" && (wipe || role != "other") { try FS.remove(FS.join(root, e.path)) }
        }
        try removeEmptyFolders(root)
        // 3. copy what is new; a file that is already there, byte for byte, stays
        let first = items.filter { !trigger.contains($0.to.lowercased()) }, last = items.filter { trigger.contains($0.to.lowercased()) }
        let missing = items.reduce(Int64(0)) { $0 + max(0, $1.size - FS.size(FS.join(root, $1.to))) }
        if FS.diskUsage(root).free < missing + spare { throw Fail("The card is too small: \(formatBytes(missing + spare - FS.diskUsage(root).free)) more are needed.") }
        let total = items.reduce(Int64(0)) { $0 + $1.size }
        var sha: [String: String] = [:]
        func copy(_ i: Item) throws {
            let to = FS.join(root, i.to)
            if FS.isFile(to) && FS.size(to) == i.size, try Files.same(i.from, to, job) {
                sha[i.to] = try Files.hash(i.from); try job.add(Int(i.size)); return
            }
            try FS.remove(to)
            sha[i.to] = try Files.copy(i.from, to, time: i.time, job)
            if let s = i.sha, s != sha[i.to] { throw Fail("\(i.to) in the backup is damaged.") }
        }
        job.step("Writing the card", total: total)
        for i in first { try copy(i) }
        FS.syncVolume(root)
        // 4. read everything back from the card itself
        job.step("Checking the card", total: total)
        for i in first where try Files.hash(FS.join(root, i.to), fresh: true, job) != sha[i.to] { throw Fail("\(i.to) reads back wrong. The card may be worn out: try another one.") }
        // 5. only now the files that let the car offer the update
        for i in last { try copy(i); if try Files.hash(FS.join(root, i.to), fresh: true, job) != sha[i.to] { try? FS.remove(FS.join(root, i.to)); throw Fail("\(i.to) reads back wrong. The card may be worn out: try another one.") } }
        if let n = note { var w = n; w.state = "done"; try w.write(root) } else { try FS.remove(FS.join(root, Card.marker)) }
        for e in try FS.files(root) where e.path.split(separator: "/").last!.hasPrefix("._") { try? FS.remove(FS.join(root, e.path)) }
        FS.syncVolume(root)
    }

    private static func removeEmptyFolders(_ root: String) throws {
        func walk(_ p: String, _ top: Bool) throws -> Bool {      // true: empty
            var empty = true
            for n in try FS.listdir(p) {
                let q = FS.join(p, n)
                if n == ".DS_Store" { continue }
                if FS.isDir(q) && Catalog.shared.part(n).role != "junk", try walk(q, false) { try FS.remove(q) } else { empty = false }
            }
            return empty && !top
        }
        _ = try walk(root, true)
    }

    // MARK: restore

    /// The card becomes what the backup holds. Files that are not in the backup are deleted.
    static func restore(_ folder: String, to root: String, _ job: Job) throws {
        guard let b = BackupNote.read(folder) else { throw Fail("This folder is not a backup of this app.") }
        try checkTarget(root)
        let own = FS.join(folder, "card")
        if (root + "/").hasPrefix(folder + "/") { throw Fail("The backup cannot be restored into itself.") }
        // the whole backup is read before the first byte of the card changes
        job.step("Checking the backup", total: b.bytes)
        for f in b.files { guard FS.size(FS.join(own, f.path)) == f.size, try Files.hash(FS.join(own, f.path), job) == f.sha else { throw Fail("\(f.path) in the backup is missing or damaged. The card was not touched.") } }
        let u = FS.diskUsage(root)
        let there = try FS.files(root).reduce(Int64(0)) { $0 + $1.size }
        if u.free + there < b.bytes + spare { throw Fail("The card is too small for this backup: it needs \(formatBytes(b.bytes)).") }
        try put(b.files.map { Item(from: FS.join(own, $0.path), to: $0.path, size: $0.size, time: $0.time, sha: $0.sha) }, on: root, wipe: true, note: nil, job)
        if let m = Marker.read(own) { try m.write(root) }
    }

    /// Files on the card that a restore would delete although they are not part of a map card.
    static func lostByRestore(_ card: Card, _ b: BackupNote) -> [String] {
        let have = Set(b.files.map { $0.path.lowercased() })
        let lost = card.files.filter { !have.contains($0.path.lowercased()) && Catalog.shared.part($0.path).role == "other" }
        return Array(Set(lost.map { $0.path.components(separatedBy: "/")[0] })).sorted()
    }

    // MARK: trim

    /// Size of the new card, for the number under the options.
    static func estimate(_ src: Card, _ w: Wish, _ map: RoadMap, _ search: SearchData?) throws -> (bytes: Int64, plan: RoadMap.Plan) {
        let p = try map.plan(w.region)
        var n = w.region.isEmpty ? src.size("map") : p.bytes
        n += src.size("core") + (search?.estimate(w.search) ?? src.size("search"))
        for id in w.keep { n += src.size(id) }
        if w.other { n += src.size("other") }
        return (n, p)
    }

    static func trim(_ src: Card, _ w: Wish, to root: String, temp: String, app: String = "", _ job: Job) throws {
        guard src.isMap else { throw Fail("The source is not a complete map card. Missing: \(src.missing.prefix(3).joined(separator: ", "))") }
        if !FS.exists(root) { try FS.mkdirs(root) }
        let a = realpathOf(src.root), b = realpathOf(root)
        guard a != b, !(b + "/").hasPrefix(a + "/"), !(a + "/").hasPrefix(b + "/") else { throw Fail("The new card would overwrite its own source. Make a backup and trim from that.") }
        try checkTarget(root)
        let c = Catalog.shared, map = try RoadMap(FS.join(src.root, Card.mapFolder))
        let stage = FS.join(temp, "G80MapTrimmer-\(ProcessInfo.processInfo.processIdentifier)")
        try? FS.remove(stage)
        defer { try? FS.remove(stage) }
        try FS.mkdirs(stage)
        let plan = try map.plan(w.region)
        let need = (w.region.isEmpty ? 0 : plan.bytes) + 1_000_000_000
        if FS.diskUsage(stage).free < need { throw Fail("The work needs \(formatBytes(need)) free on this computer.") }

        var items: [Item] = []
        func take(_ e: Entry) { items.append(Item(from: FS.join(src.root, e.path), to: e.path, size: e.size, time: e.time, sha: nil)) }
        func made(_ dir: String, _ to: String) throws { for n in try FS.listdir(dir).sorted() { items.append(Item(from: FS.join(dir, n), to: to + "/" + n, size: FS.size(FS.join(dir, n)), time: Int64(Date().timeIntervalSince1970), sha: nil)) } }

        if w.region.isEmpty { src.entries("map").forEach(take) } else {
            let d = FS.join(stage, "map")
            job.step("Cutting the map", total: plan.bytes)
            try map.trim(w.region, to: d, job)
            job.step("Checking the cut map", total: plan.bytes)
            _ = try RoadMap.verify(d, against: map, w.region, job)
            try made(d, Card.mapFolder)
        }
        if w.search == SearchPlan() { src.entries("search").forEach(take) } else {
            let s = try SearchData(FS.join(src.root, Card.searchFolder)), d = FS.join(stage, "search")
            try s.build(w.search, to: d, job)
            try made(d, Card.searchFolder)
            let codes = Set(w.search.states.isEmpty ? s.states.map { $0.code } : w.search.states)
            for e in src.entries("search") where s.plain(FS.basename(e.path), codes) { take(e) }
        }
        src.entries("core").forEach(take)
        for o in c.options where w.keep.contains(o.id) { src.entries(o.id).forEach(take) }
        if w.other { for e in src.entries("other") where !FS.exists(FS.join(root, e.path)) { take(e) } }
        guard !items.contains(where: { c.part($0.to).role == "update" }) else { throw Fail("An update file got into the list. Nothing was written.") }
        let there = Set(items.map { $0.to.lowercased() })
        if let m = c.needed.first(where: { !there.contains($0.lowercased()) }) { throw Fail("\(m) would be missing. Nothing was written.") }
        let u = FS.diskUsage(root), total = items.reduce(Int64(0)) { $0 + $1.size }
        let old = try FS.files(root).filter { c.part($0.path).role != "other" }.reduce(Int64(0)) { $0 + $1.size }
        if u.free + old < total + spare { throw Fail("The card is too small: this needs \(formatBytes(total)).") }
        var m = Marker(); m.wish = w; m.mapDate = src.mapDate ?? ""; m.app = app
        // files taken along from the source stay on the card when they were there before: only the map's own places are made exact
        try put(items, on: root, wipe: false, note: m, job)
    }

    static func realpathOf(_ p: String) -> String { guard let r = realpath(p, nil) else { return p }; defer { free(r) }; return String(cString: r) }
}
