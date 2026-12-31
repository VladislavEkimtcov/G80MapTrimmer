// Tests of the Mac app's core on the made-up card:  tests --repo <repo> [--app <G80 Map Trimmer.app>] [--disk-image] [--live]
// The same checks are in windows/Tests/Main.cs; tests/expected/*.txt is what both apps must write.
import Foundation
setvbuf(stdout, nil, _IOLBF, 0)

final class T {
    var good = 0, bad = 0
    func section(_ s: String) { print("== \(s)") }
    func ok(_ c: Bool, _ what: String) { if c { good += 1 } else { bad += 1; print("  FAILED: \(what)") } }
    func eq<X: Equatable>(_ a: X, _ b: X, _ what: String) { ok(a == b, "\(what): \(a) is not \(b)") }
    func fails(_ part: String, _ what: String, _ f: () throws -> Void) { do { try f(); ok(false, what + ": no error") } catch { ok("\(error)".contains(part), "\(what): \(error)") } }
    func must(_ what: String, _ f: () throws -> Void) { do { try f(); good += 1 } catch { bad += 1; print("  FAILED: \(what): \(error)") } }
}
let t = T()
func arg(_ n: String) -> String? { let a = CommandLine.arguments; return a.firstIndex(of: n).flatMap { $0 + 1 < a.count ? a[$0 + 1] : nil } }
func run(_ exe: String, _ a: [String]) -> (Int32, String) {
    let p = Process(), o = Pipe(); p.executableURL = URL(fileURLWithPath: exe); p.arguments = a; p.standardOutput = o; p.standardError = o
    do { try p.run() } catch { return (-1, "\(error)") }
    let d = o.fileHandleForReading.readDataToEndOfFile(); p.waitUntilExit(); return (p.terminationStatus, String(decoding: d, as: UTF8.self))
}
let repo = arg("--repo") ?? ".", work = FS.join(repo, "build", "test-mac"), full = FS.join(work, "card")
Catalog.folder = FS.join(repo, "shared")
try? FS.remove(work); try! FS.mkdirs(work)
let made = run("/usr/bin/env", ["python3", FS.join(repo, "tests", "make_card.py"), full])
if made.0 != 0 { print("cannot make the test card: \(made.1)"); exit(1) }

func clone(_ name: String) -> String { let p = FS.join(work, name); try? FS.remove(p); _ = run("/bin/cp", ["-Rcp", full, p]); return p }
func empty(_ name: String) -> String { let p = FS.join(work, name); try? FS.remove(p); try! FS.mkdirs(p); return p }
/// what is there, except the app's own note
func tree(_ p: String) -> [String] { return ((try? FS.files(p)) ?? []).filter { $0.path != Card.marker }.map { "\($0.path) \($0.size) \((try? Files.hash(FS.join(p, $0.path))) ?? "?")" } }
func digest(_ p: String) -> String {
    return ((try? FS.files(p)) ?? []).filter { $0.path != Card.marker }.map { e in
        let q = FS.join(p, e.path)
        if !e.path.hasSuffix(".ihafsz") { return "\((try? Files.hash(q)) ?? "?") \(e.path)\n" }
        guard let f = try? SearchFile(q) else { return "? \(e.path)\n" }
        var h = Sha(); for i in 0..<f.count { (try? f.block(i))?.withUnsafeBytes { h.add($0) }; f.forget() }
        return "\(h.hex()) \(e.path)\n"
    }.joined()
}
func wish(_ area: [String], _ states: [String], places: Bool = true, addresses: Bool = true, keep: [String]? = nil, other: Bool = false) -> Wish {
    var w = Wish(); w.region = try! Cli.area(area); w.search = SearchPlan(states: states, places: places, addresses: addresses); if let k = keep { w.keep = Set(k) }; w.other = other; return w
}
let tmp = FS.join(work, "tmp"); try! FS.mkdirs(tmp)
let IL = wish(["state:IL", "margin:50"], ["IL"])
let updates = ["HU/rootfs/part1.bin", "essentials/tool", "IBOX.tar", "AppUpgrade", "DH.ver", ".lge.upgrade.xml", ".lge.upgrade_enc.xml"]

t.section("reading a card")
do {
    let c = try! Card(full)
    t.eq(c.kind, .factory, "a complete card"); t.eq(c.mapDate, "2020-02-03", "its map date"); t.eq(c.software, "TEST.USA.SOP.00.001", "its software")
    t.eq(c.size("buildings"), 250000, "3D buildings"); t.eq(c.size("other"), 12010, "apps and other files"); t.ok(c.size("update") > 800000, "the update")
    t.eq(Card.Kind.blank, try! Card(empty("nothing")).kind, "an empty card")
    let x = clone("broken"); try! FS.remove(FS.join(x, "Lib/libiEngine2.so")); t.eq(try! Card(x).kind, .foreign, "a card without its engine"); t.eq(try! Card(x).missing, ["Lib/libiEngine2.so"], "says what is missing"); try? FS.remove(x)
}

t.section("trimming: the same bytes in both apps")
let jobs: [(String, Wish)] = [("A", IL), ("B", wish(["box:37.5,-90.5,41.0,-86.0", "margin:20"], ["IL", "IN"], places: false, keep: Catalog.shared.options.map { $0.id }, other: true)),
                              ("C", wish(["state:IN", "state:WI", "margin:0"], ["IN", "WI"], addresses: false, keep: [])), ("D", wish(["all"], [], places: false, addresses: false))]
let src = try! Card(full)
for (n, w) in jobs {
    let out = FS.join(work, "out" + n)
    t.must("trim \(n)") { try Work.trim(src, w, to: out, temp: tmp, app: "test", Job()) }
    let want = FS.join(repo, "tests", "expected", n + ".txt"), got = digest(out)
    if CommandLine.arguments.contains("--write-expected") { try! Files.writeText(want, got) }
    let e = (try? FS.readData(want)).map { String(decoding: $0, as: UTF8.self) } ?? ""
    t.ok(!got.isEmpty && got == e, "\(n): what is written is not tests/expected/\(n).txt")
    let c = try! Card(out)
    t.eq(c.kind, .trimmed, "\(n) reads as a trimmed card"); t.eq(c.size("update"), 0, "\(n) holds no update"); t.eq(c.note?.wish.region, w.region, "\(n) remembers its area")
    let m = try! RoadMap(FS.join(src.root, Card.mapFolder)), s = try! SearchData(FS.join(src.root, Card.searchFolder)), g = try! Work.estimate(src, w, m, s).bytes
    let real = c.bytes; t.ok(g > real / 2 && g < real * 5 + 5_000_000 && g <= src.bytes, "\(n): the estimate \(g) is near \(real)")
}
t.must("a trimmed card can be trimmed again") {
    let o = FS.join(work, "again"); try Work.trim(try Card(FS.join(work, "outC")), wish(["state:WI", "margin:0"], ["WI"], addresses: false, keep: []), to: o, temp: tmp, Job())
    let direct = FS.join(work, "direct"); try Work.trim(src, wish(["state:WI", "margin:0"], ["WI"], addresses: false, keep: []), to: direct, temp: tmp, Job())
    let a = tree(o).filter { $0.contains("hafp") }, b = tree(direct).filter { $0.contains("hafp") }; t.eq(a, b, "its roads are the same as cut from the full card")
}

t.section("backup and restore")
let safe = FS.join(work, "backups")
var note = ""
t.must("backup") { note = try Work.backup(src, into: safe, now: Date(timeIntervalSince1970: 1_600_000_000), Job()) }
t.eq(tree(FS.join(note, "card")), tree(full), "the backup is the card"); t.ok(FS.basename(note).hasPrefix("Full map 2020-09-13"), "its name: \(FS.basename(note))")
t.eq(try! Card(note).kind, .factory, "a backup can be the source")
do {
    let card = FS.join(work, "outA"); try! Files.writeText(FS.join(card, "holiday.txt"), "x")
    t.eq(Work.lostByRestore(try! Card(card), BackupNote.read(note)!), ["holiday.txt"], "what a restore deletes is named")
    t.must("restore over a trimmed card") { try Work.restore(note, to: card, Job()) }
    t.eq(tree(card), tree(full), "the card is what it was"); t.eq(try! Card(card).kind, .factory, "a full card again")
    // a damaged backup is found before the card is touched
    let bad = FS.join(safe, "bad"); _ = run("/bin/cp", ["-Rcp", note, bad]); let f = FS.join(bad, "card/Bin/AppNavi"); var d = try! FS.readData(f); d[1000] ^= 1; try! d.write(to: URL(fileURLWithPath: f))
    let before = tree(FS.join(work, "outC")); t.fails("damaged", "a damaged backup") { try Work.restore(bad, to: FS.join(work, "outC"), Job()) }; t.eq(tree(FS.join(work, "outC")), before, "the card was not touched"); try? FS.remove(bad)
    t.fails("into itself", "restore into the backup") { try Work.restore(note, to: FS.join(note, "card"), Job()) }
}

t.section("writing over a full card")
do {
    let card = clone("target")
    t.must("trim onto it") { try Work.trim(try Card(note), IL, to: card, temp: tmp, Job()) }
    for u in updates { t.ok(!FS.exists(FS.join(card, u)), "\(u) is gone") }
    t.ok(FS.isFile(FS.join(card, "g80apps/hello/app.bin")) && FS.isFile(FS.join(card, "Documents/note.txt")), "apps and other files stay"); t.ok(!FS.exists(FS.join(card, "HU")), "no empty folders")
    t.eq(digest(card).split(separator: "\n").filter { !$0.contains("g80apps") && !$0.contains("Documents") }.joined(separator: "\n") + "\n", String(decoding: try! FS.readData(FS.join(repo, "tests/expected/A.txt")), as: UTF8.self), "and it is card A")
    t.fails("own source", "a card trimmed from itself") { try Work.trim(try Card(card), IL, to: card, temp: tmp, Job()) }
    t.fails("own source", "a card below its source") { try Work.trim(src, IL, to: FS.join(full, "new"), temp: tmp, Job()) }
    t.ok(!FS.exists(FS.join(full, "new")) || (try! FS.listdir(FS.join(full, "new"))).isEmpty, "nothing was written there"); try? FS.remove(FS.join(full, "new"))
}

t.section("stopped halfway")
for what in ["trim", "restore"] {
    let card = what == "trim" ? clone("stop") : FS.join(work, "outB")
    for step in ["Writing the card", "Checking the card"] {
        let j = Job(); j.onChange = { if j.text == step && j.fraction > 0.3 { j.cancel() } }
        t.fails("Cancelled", "\(what) stopped at \(step)") { if what == "trim" { try Work.trim(try Card(note), IL, to: card, temp: tmp, j) } else { try Work.restore(note, to: card, j) } }
        t.eq(try! Card(card).kind, .unfinished, "\(what) at \(step): the card says so")
        for u in Catalog.shared.trigger { t.ok(!FS.exists(FS.join(card, u)), "\(what) at \(step): \(u) is not there, so no update can start") }
    }
    t.must("\(what) done again") { if what == "trim" { try Work.trim(try Card(note), IL, to: card, temp: tmp, Job()) } else { try Work.restore(note, to: card, Job()) } }
    t.eq(try! Card(card).kind, what == "trim" ? .trimmed : .factory, "\(what) done again: complete")
}
t.eq((try! FS.listdir(tmp)).count, 0, "no work files are left")

t.section("the window's model")
do {
    let fake = empty("fake"), cfg = empty("cfg"); _ = run("/bin/cp", ["-Rcp", full, FS.join(fake, "NAVI")])
    var ejected: [String] = []; var s = Settings.load(cfg); s.backupFolder = FS.join(cfg, "backups")
    let m = Model(settings: s, version: "test", list: { Drives.listFake(fake) }, eject: { ejected.append($0) })
    func wait(_ what: String, _ c: () -> Bool) { let end = Date() + 60; while !c() && Date() < end { RunLoop.main.run(until: Date() + 0.02) }; t.ok(c(), what) }
    m.refresh(); wait("the card is found") { m.total != nil }
    t.eq(m.target?.label, "NAVI", "the card is the target"); t.eq(m.source?.label, "NAVI", "and the source"); t.eq(m.need(), .backupFirst, "so a backup comes first")
    m.toggle(state: "IL"); wait("Illinois has a size") { m.plan?.tiles == 55 }
    let before = m.total!; m.wish.search.places = false; wait("without places it is smaller") { m.total! < before }; m.wish.search.places = true
    var then = false; m.backup(m.target!) { _ in then = true; m.write() }
    wait("backup, then trimmed") { then && !m.busy }
    t.ok(!m.failed, "no error: \(m.message)"); t.eq(m.source?.kind, .backup, "the backup is the source now"); t.eq(ejected.count, 1, "the card is ejected at the end")
    wait("the list shows it") { m.target?.card?.kind == .trimmed }; t.eq(m.need(), .sure, "next time no backup is needed")
    m.restore(m.backups[0], to: m.target!); wait("restored") { !m.busy }; t.eq(tree(FS.join(fake, "NAVI")), tree(full), "the card is back"); t.ok(!m.failed, "no error: \(m.message)")
}
updaterTests(t, app: arg("--app"), work: work, live: CommandLine.arguments.contains("--live"))
if CommandLine.arguments.contains("--disk-image") { diskTests(t) }
try? FS.remove(work)
print("\(t.good) checks passed, \(t.bad) failed")
exit(t.bad == 0 ? 0 : 1)
