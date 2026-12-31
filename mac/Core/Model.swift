// What the window shows and does, without a window: cards, backups, the choice, its size, and the one running job.
// Everything public is used on the main thread; slow work runs on two queues.
import Foundation

struct Place: Equatable {
    enum Kind { case drive, backup, folder }
    let kind: Kind, path: String, label: String
    var card: Card?
    static func == (a: Place, b: Place) -> Bool { return a.kind == b.kind && a.path == b.path && a.label == b.label && a.card === b.card }
    /// "Illinois card, trimmed card, map 2023-11-22"
    var line: String {
        var s = kind == .backup ? "Backup: \(label)" : label
        if let c = card, kind != .backup { s += " (\(c.kind.rawValue))" }
        return s
    }
}

struct Settings {
    var path: String, backupFolder: String
    static func load(_ folder: String) -> Settings {
        let p = FS.join(folder, "settings.json")
        let j = (try? FS.readData(p)).flatMap { (try? JSONSerialization.jsonObject(with: $0)) as? [String: Any] } ?? [:]
        return Settings(path: p, backupFolder: j["backupFolder"] as? String ?? FS.join(NSHomeDirectory(), "G80 Map Backups"))
    }
    func save() {
        guard let d = try? JSONSerialization.data(withJSONObject: ["backupFolder": backupFolder], options: [.prettyPrinted]) else { return }
        try? FS.mkdirs(FS.dirname(path)); try? d.write(to: URL(fileURLWithPath: path))
    }
}

final class Model {
    enum Change { case places, choice, size, job, message }
    var onChange: ((Change) -> Void)?
    var settings: Settings
    private(set) var drives: [Place] = [], backups: [Place] = [], folders: [Place] = []
    private(set) var source: Place?, target: Place?
    private(set) var map: RoadMap?, search: SearchData?
    var wish = Wish() { didSet { if wish != oldValue { choiceChanged() } } }
    private(set) var plan: RoadMap.Plan?, total: Int64?, problem: String?, searchStates: [String] = []
    private(set) var job: Job?
    private(set) var message = "", failed = false
    let version: String
    private let listDrives: () throws -> [Drive], ejectDrive: (String) throws -> Void
    private let slow = DispatchQueue(label: "g80trim.slow", qos: .userInitiated), calc = DispatchQueue(label: "g80trim.calc", qos: .userInitiated)
    private var cache: [String: (key: String, card: Card)] = [:]
    private var token = 0, listing = false, targetChosen = false, sourceChosen = false

    init(settings: Settings, version: String, list: @escaping () throws -> [Drive] = Drives.list, eject: @escaping (String) throws -> Void = Drives.eject) {
        self.settings = settings; self.version = version; listDrives = list; ejectDrive = eject
    }

    var busy: Bool { return job != nil }
    var sources: [Place] { return drives.filter { $0.card?.isMap == true } + folders.filter { $0.card?.isMap == true } + backups.filter { $0.card?.isMap == true } }

    // MARK: cards

    func refresh(wait: Bool = false) {
        if busy || listing { return }
        listing = true
        let work = { [self] in
            let ds = (try? listDrives()) ?? []
            var found: [Place] = [], fresh: [String: (key: String, card: Card)] = [:]
            for d in ds {
                let key = "\(d.sizeBytes) \(d.freeBytes) \(d.label)"
                var c = cache[d.mount].flatMap { $0.key == key ? $0.card : nil }
                if c == nil { c = try? Card(d.mount) }
                if let c = c { fresh[d.mount] = (key, c) }
                found.append(Place(kind: .drive, path: d.mount, label: d.label.isEmpty ? FS.basename(d.mount) : d.label, card: c))
            }
            var kept: [Place] = []
            for n in ((try? FS.listdir(settings.backupFolder)) ?? []).sorted(by: >) where !n.hasSuffix(".partial") {
                let p = FS.join(settings.backupFolder, n)
                if !FS.isFile(FS.join(p, "backup.json")) { continue }
                let key = "\(FS.size(FS.join(p, "backup.json")))"
                if let c = cache[p].flatMap({ $0.key == key ? $0.card : nil }) ?? (try? Card(p)), c.backup != nil { fresh[p] = (key, c); kept.append(Place(kind: .backup, path: p, label: n, card: c)) }
            }
            DispatchQueue.main.async { self.cache = fresh; self.listing = false; self.arrived(found, kept) }
        }
        if wait { work() } else { slow.async(execute: work) }
    }

    private func arrived(_ d: [Place], _ b: [Place]) {
        if d == drives && b == backups && (source != nil || sources.isEmpty) { return }
        drives = d; backups = b
        let s = source.flatMap { o in sources.first { $0.kind == o.kind && $0.path == o.path } }
        if s == nil { sourceChosen = false }
        // a full map is the best source, and a backup of it is better than the card, which may be the one to be written
        let best = sources.first { p in p.kind == .drive && p.card!.kind == .factory && fullBackup(of: p.card!) == nil } ?? sources.first { $0.kind == .backup && $0.card?.backup?.full == true } ?? sources.first
        if !(target.map { t in t.kind == .folder || drives.contains { $0.path == t.path } } ?? false) { targetChosen = false }
        if !targetChosen {
            func first(_ k: Card.Kind) -> Place? { return drives.first { $0.card?.kind == k } }
            target = first(.unfinished) ?? first(.trimmed) ?? first(.blank) ?? first(.factory) ?? first(.foreign) ?? drives.first
        } else if target?.kind == .drive { target = drives.first { $0.path == target!.path } }
        setSource(sourceChosen ? s : best)
        onChange?(.places)
    }

    func choose(source p: Place) { sourceChosen = true; setSource(p); onChange?(.places) }
    func choose(target p: Place) { targetChosen = true; target = p; onChange?(.places) }
    func addFolder(_ path: String) throws {
        let c = try Card(path)
        guard c.isMap else { throw Fail("There is no complete map in this folder.") }
        let p = Place(kind: c.backup != nil ? .backup : .folder, path: path, label: FS.basename(path), card: c)
        if p.kind == .folder { folders.removeAll { $0.path == path }; folders.append(p) } else { backups.append(p) }
        choose(source: p)
    }

    private func setSource(_ p: Place?) {
        if source == p { return }
        source = p; map = nil; search = nil; plan = nil; total = nil; problem = nil
        // the last choice of a trimmed card is the starting point
        if let m = target?.card?.note ?? p?.card?.note, wish == Wish() { wish = m.wish }
        choiceChanged()
    }

    // MARK: the choice

    func toggle(state c: String) { if let i = wish.region.states.firstIndex(of: c) { wish.region.states.remove(at: i) } else { wish.region.states.append(c) } }
    func toggle(part id: String) { if wish.keep.contains(id) { wish.keep.remove(id) } else { wish.keep.insert(id) } }
    func clearArea() { wish.region.boxes = []; wish.region.states = [] }

    private func choiceChanged() {
        token += 1
        let mine = token
        guard let src = source?.card else { onChange?(.choice); return }
        let w0 = wish, known = map, knownSearch = search
        plan = nil
        onChange?(.choice)
        calc.async { [self] in
            var isLast = false
            DispatchQueue.main.sync { isLast = mine == self.token }
            if !isLast { return }
            var err: String?, m = known, s = knownSearch, out: (Int64, RoadMap.Plan)?, w = w0
            do {
                if m == nil { m = try RoadMap(FS.join(src.root, Card.mapFolder)) }
                if s == nil { s = try SearchData(FS.join(src.root, Card.searchFolder)) }
                w = Model.resolved(w0, s!)
                let e = try Work.estimate(src, w, m!, s); out = (e.bytes, e.plan)
            } catch { err = "\(error)" }
            DispatchQueue.main.async {
                if self.source?.card === src { self.map = m; self.search = s }
                guard mine == self.token else { return }
                self.plan = out?.1; self.total = out?.0; self.problem = err
                self.searchStates = w.search.states
                self.onChange?(.size)
            }
        }
    }
    /// The search follows the area: the states it touches, as far as the card knows them. No area: all.
    private static func resolved(_ w: Wish, _ s: SearchData) -> Wish {
        var r = w; let codes = Set(s.states.map { $0.code })
        r.search.states = w.region.isEmpty ? [] : w.region.touchedStates().filter { codes.contains($0) }
        return r
    }

    /// Size of one line of the list, as it would be with today's area.
    func size(of id: String) -> Int64? {
        guard let c = source?.card else { return nil }
        if id == "places" || id == "addresses" {
            guard let s = search else { return nil }
            var a = SearchPlan(states: wish.region.isEmpty ? [] : searchStates, places: wish.search.places, addresses: wish.search.addresses), b = a
            if id == "places" { a.places = true; b.places = false } else { a.addresses = true; b.addresses = false }
            return max(0, s.estimate(a) - s.estimate(b))
        }
        return c.size(id)
    }

    // MARK: jobs

    /// A full backup of the same map that this app knows.
    func fullBackup(of c: Card) -> Place? { return backups.first { $0.card?.backup?.full == true && $0.card?.backup?.mapDate == (c.mapDate ?? "") } }

    enum Need { case nothing, backupFirst, sure }
    /// What to ask before the card is written.
    func need() -> Need {
        guard let s = source, let t = target else { return .nothing }
        if t.kind == .drive, s.kind == .drive, s.path == t.path { return .backupFirst }
        if let c = t.card, c.kind == .factory || c.kind == .foreign, fullBackup(of: c) == nil, s.card?.backup?.mapDate != c.mapDate { return .backupFirst }
        return .sure
    }

    private func start(_ body: @escaping (Job) throws -> String, then: (() -> Void)? = nil) {
        if busy { return }
        let j = Job(); job = j; message = ""; failed = false
        var last = 0.0
        j.onChange = { let now = Date.timeIntervalSinceReferenceDate; if now - last > 0.1 { last = now; DispatchQueue.main.async { self.onChange?(.job) } } }
        onChange?(.job)
        slow.async {
            var text = "", bad = false
            do { text = try body(j) } catch { bad = !(error is Cancelled); text = "\(error)" }
            DispatchQueue.main.async {
                self.job = nil; self.message = text; self.failed = bad; self.cache = [:]
                self.onChange?(.job); self.onChange?(.message)
                if !bad && text != "Cancelled" { then?() } else { self.refresh() }
            }
        }
    }
    func cancel() { job?.cancel() }

    func backup(_ p: Place, then: ((Place) -> Void)? = nil) {
        guard let c = p.card else { return }
        let into = settings.backupFolder
        var made = ""
        start({ j in made = try Work.backup(c, into: into, j); return "Backup is ready: \(made)" }, then: {
            if let c = try? Card(made) {
                let b = Place(kind: .backup, path: made, label: FS.basename(made), card: c)
                if FS.dirname(made) == into { self.backups.insert(b, at: 0); if c.isMap { self.choose(source: b) }; self.onChange?(.places); then?(b) }
            }
            if then == nil { self.refresh() }
        })
    }

    func restore(_ b: Place, to t: Place) {
        let eject = ejectDrive
        start({ j in
            try Work.restore(b.path, to: t.path, j)
            if t.kind == .drive { do { try eject(t.path) } catch { return "The card is restored. Eject it before you pull it out." } }
            return t.kind == .drive ? "The card is restored and ejected. You can take it out." : "Restored to \(t.path)"
        }, then: { self.refresh() })
    }

    func write() {
        guard let s = source?.card, let t = target else { return }
        let eject = ejectDrive, w0 = wish, v = version
        start({ j in
            let w = Model.resolved(w0, try SearchData(FS.join(s.root, Card.searchFolder)))
            if !w.region.isEmpty && w.search.states.isEmpty { throw Fail("The chosen area touches no state that is on this card.") }
            try Work.trim(s, w, to: t.path, temp: NSTemporaryDirectory(), app: v, j)
            if t.kind == .drive { do { try eject(t.path) } catch { return "The card is ready. Eject it before you pull it out." } }
            return t.kind == .drive ? "The card is ready and ejected. Put it in the car." : "Written to \(t.path)"
        }, then: { self.refresh() })
    }
}
