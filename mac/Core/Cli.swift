// The command line, the same words in both apps (windows/Core/Cli.cs). For tests and agents.
import Foundation

enum Cli {
    static let help = """
    inspect <card>                                what is on it
    plan    <card> <area>                         bytes and tiles that stay
    trim    <card> <target folder or card> <area> [--places 0|1] [--addresses 0|1] [--states IL,IN|all] [--keep id,id] [--other 0|1]
    search  <card> <folder> [--places 0|1] [--addresses 0|1] [--states IL,IN|all]     only the search files that are made new
    backup  <card> <folder>                       restore <backup> <card>
    area:   box:lat0,lon0,lat1,lon1  state:IL  margin:50  all        any number of them
    """

    static func area(_ a: [String]) throws -> Region {
        var r = Region()
        for x in a {
            if x.hasPrefix("box:") {
                let v = x.dropFirst(4).split(separator: ",").compactMap { Double($0) }
                guard v.count == 4 else { throw Fail("box needs four numbers") }
                func u(_ d: Double) -> Int { return Int((d * unit + 0.5).rounded(.down)) }
                r.boxes.append(Box(x0: u(v[1]), y0: u(v[0]), x1: u(v[3]), y1: u(v[2])))
            } else if x.hasPrefix("state:") {
                let c = String(x.dropFirst(6)); guard Geo.shared.byCode[c] != nil else { throw Fail("no state \(c)") }
                r.states.append(c)
            } else if x.hasPrefix("margin:"), let m = Int(x.dropFirst(7)) { r.marginKm = m } else if x != "all" { throw Fail("what is \(x)?") }
        }
        return r
    }

    static func run(_ args: [String]) -> Int32 {
        var pos: [String] = [], opt: [String: String] = [:], i = 0
        while i < args.count { if args[i].hasPrefix("--"), i + 1 < args.count { opt[String(args[i].dropFirst(2))] = args[i + 1]; i += 2 } else { pos.append(args[i]); i += 1 } }
        if let c = opt["catalog"] { Catalog.folder = c }
        guard pos.count >= 2 else { print(help); return 2 }
        let job = Job(); var last = ""
        job.onChange = { let t = job.text; if t != last { last = t; print("..", t) } }
        do {
            switch pos[0] {
            case "inspect":
                let c = try Card(pos[1])
                print("kind \(c.kind)\nmap \(c.mapDate ?? "-")\nsoftware \(c.software ?? "-")\nfiles \(c.files.count)\nbytes \(c.bytes)")
                for p in Catalog.shared.parts where c.size(p.id) > 0 { print("part \(p.id) \(c.size(p.id))") }
                for m in c.missing { print("missing \(m)") }
            case "plan":
                let m = try RoadMap(FS.join(pos[1], Card.mapFolder)), r = try area(Array(pos[2...])), p = try m.plan(r)
                print("bytes \(p.bytes)\ntiles \(p.tiles)\nstates \(r.touchedStates().joined(separator: ","))")
            case "trim":
                guard pos.count > 3 else { print(help); return 2 }
                var w = Wish(); w.region = try area(Array(pos[3...]))
                w.search = SearchPlan(states: w.region.touchedStates(), places: opt["places"] != "0", addresses: opt["addresses"] != "0")
                if let s = opt["states"] { w.search.states = s == "all" ? [] : s.components(separatedBy: ",") }
                if let k = opt["keep"] { w.keep = Set(k.split(separator: ",").map(String.init)) }
                w.other = opt["other"] == "1"
                let c = try Card(pos[1])
                try Work.trim(c, w, to: pos[2], temp: opt["temp"] ?? NSTemporaryDirectory(), job)
                print("done")
            case "search":
                let s = try SearchData(FS.join(pos[1], Card.searchFolder)), p = SearchPlan(states: opt["states"].map { $0 == "all" ? [] : $0.components(separatedBy: ",") } ?? [], places: opt["places"] != "0", addresses: opt["addresses"] != "0")
                print("estimate \(s.estimate(p))")
                try s.build(p, to: pos[2], job)
                print("built \(try FS.files(pos[2]).reduce(Int64(0)) { $0 + $1.size })")
            case "digest":      // same content, same line in both apps: search files are hashed unpacked, because two compressors never agree
                for e in try FS.files(pos[1]) where e.path != Card.marker {
                    let p = FS.join(pos[1], e.path)
                    if !e.path.hasSuffix(".ihafsz") { print(try Files.hash(p), e.path); continue }
                    let f = try SearchFile(p); var h = Sha()
                    for i in 0..<f.count { let b = try f.block(i); b.withUnsafeBytes { h.add($0) }; f.forget() }
                    print(h.hex(), e.path)
                }
            case "backup": print("backup", try Work.backup(try Card(pos[1]), into: pos[2], job))
            case "restore": guard pos.count > 2 else { print(help); return 2 }; try Work.restore(pos[1], to: pos[2], job); print("done")
            default: print(help); return 2
            }
            return 0
        } catch { print("error: \(error)"); return 1 }
    }
}
