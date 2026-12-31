// Files, hashes, bytes and the shared catalog. Nothing here knows what a map is.
import CommonCrypto
import Foundation

struct Fail: Error, CustomStringConvertible {
    let description: String
    init(_ d: String) { description = d }
}

/// The person pressed Cancel.
struct Cancelled: Error, CustomStringConvertible { var description: String { return "Cancelled" } }

func sysFail(_ what: String, _ path: String) -> Fail { return Fail("\(what) \(path): \(String(cString: strerror(errno)))") }

func formatBytes(_ n: Int64) -> String {
    let d = Double(n)
    if d >= 999.5e6 { return String(format: "%.1f GB", d / 1e9) }
    if d >= 999.5e3 { return String(format: "%.0f MB", d / 1e6) }
    return n == 0 ? "0" : String(format: "%.0f kB", max(1, d / 1e3))
}

enum FS {
    static func isDir(_ p: String) -> Bool { var s = stat(); return stat(p, &s) == 0 && s.st_mode & S_IFMT == S_IFDIR }
    static func isFile(_ p: String) -> Bool { var s = stat(); return stat(p, &s) == 0 && s.st_mode & S_IFMT == S_IFREG }
    static func exists(_ p: String) -> Bool { var s = stat(); return lstat(p, &s) == 0 }
    static func size(_ p: String) -> Int64 { var s = stat(); return stat(p, &s) == 0 ? Int64(s.st_size) : 0 }
    static func listdir(_ p: String) throws -> [String] { return try FileManager.default.contentsOfDirectory(atPath: p) }
    static func join(_ parts: String...) -> String {
        return parts.dropFirst().reduce(parts[0]) { $0.hasSuffix("/") ? $0 + $1 : $0 + "/" + $1 }
    }
    static func dirname(_ p: String) -> String { return (p as NSString).deletingLastPathComponent }
    static func basename(_ p: String) -> String { return (p as NSString).lastPathComponent }
    static func mkdirs(_ p: String) throws { try FileManager.default.createDirectory(atPath: p, withIntermediateDirectories: true) }
    static func remove(_ p: String) throws { if exists(p) { try FileManager.default.removeItem(atPath: p) } }
    static func rename(_ a: String, _ b: String) throws { if Darwin.rename(a, b) != 0 { throw sysFail("cannot rename", a) } }
    static func readData(_ p: String) throws -> Data { return try Data(contentsOf: URL(fileURLWithPath: p)) }

    static func diskUsage(_ p: String) -> (total: Int64, free: Int64) {
        var s = statfs()
        guard statfs(p, &s) == 0 else { return (0, 0) }
        return (Int64(s.f_blocks) * Int64(s.f_bsize), Int64(s.f_bavail) * Int64(s.f_bsize))
    }

    /// "msdos", "exfat", "apfs" ...
    static func kind(_ p: String) -> String {
        var s = statfs()
        guard statfs(p, &s) == 0 else { return "" }
        return withUnsafePointer(to: &s.f_fstypename) { $0.withMemoryRebound(to: CChar.self, capacity: 16) { String(cString: $0) } }
    }

    /// Is this folder the top of a volume (a card), and not a folder on one?
    static func isVolume(_ p: String) -> Bool {
        var s = statfs()
        guard statfs(p, &s) == 0, let r = realpath(p, nil) else { return false }
        defer { free(r) }
        return withUnsafePointer(to: &s.f_mntonname) { $0.withMemoryRebound(to: CChar.self, capacity: Int(MAXPATHLEN)) { strcmp($0, r) == 0 } }
    }

    /// Get everything written to this volume onto the device, and wait. Only that volume, never a slow network drive.
    static func syncVolume(_ p: String) {
        if sync_volume_np(p, SYNC_VOLUME_FULLSYNC | SYNC_VOLUME_WAIT) != 0 && errno != ENOENT { sync() }
    }

    /// Every file under root with its size and time, "/" between the parts. Links are not followed.
    static func files(_ root: String) throws -> [Entry] {
        var out: [Entry] = []
        func walk(_ rel: String) throws {
            for n in try listdir(rel.isEmpty ? root : join(root, rel)) {
                let r = rel.isEmpty ? n : rel + "/" + n
                var s = stat()
                if lstat(join(root, r), &s) != 0 { throw sysFail("cannot read", r) }
                if s.st_mode & S_IFMT == S_IFDIR {
                    if Catalog.shared.part(r).role == "junk" { continue }
                    try walk(r)
                } else if s.st_mode & S_IFMT == S_IFREG { out.append(Entry(path: r, size: Int64(s.st_size), time: Int64(s.st_mtimespec.tv_sec))) }
            }
        }
        try walk("")
        return out.sorted { $0.path.unicodeScalars.lexicographicallyPrecedes($1.path.unicodeScalars) }
    }
}

struct Entry: Equatable { let path: String; let size: Int64; let time: Int64 }

/// Read-only file with reads at any place.
final class Reader {
    let path: String, size: Int
    private let fd: Int32
    init(_ p: String) throws {
        fd = open(p, O_RDONLY)
        if fd < 0 { throw sysFail("cannot open", p) }
        path = p; size = Int(FS.size(p))
    }
    deinit { close(fd) }
    func read(_ off: Int, _ n: Int) throws -> [UInt8] {
        if off < 0 || n < 0 || off + n > size { throw Fail("\(FS.basename(path)): reading past the end (\(off) + \(n) of \(size))") }
        return try [UInt8](unsafeUninitializedCapacity: n) { b, got in
            got = 0
            while got < n {
                let k = pread(fd, b.baseAddress! + got, n - got, off_t(off + got))
                if k < 0 && errno == EINTR { continue }
                if k <= 0 { throw sysFail("cannot read", path) }
                got += k
            }
        }
    }
}

/// Buffered writing, and going back to change a few bytes.
final class Writer {
    let path: String
    private(set) var pos = 0
    private let fd: Int32
    private var buf = [UInt8]()
    init(_ p: String) throws {
        path = p; fd = open(p, O_WRONLY | O_CREAT | O_TRUNC, 0o644)
        if fd < 0 { throw sysFail("cannot write", p) }
        buf.reserveCapacity(1 << 21)
    }
    deinit { Darwin.close(fd) }
    func write(_ b: [UInt8]) throws { buf += b; pos += b.count; if buf.count >= 1 << 20 { try flush() } }
    func write(_ b: UnsafeRawBufferPointer) throws { buf.append(contentsOf: b); pos += b.count; if buf.count >= 1 << 20 { try flush() } }
    func align4() throws { let k = (4 - pos % 4) % 4; if k > 0 { try write([UInt8](repeating: 0, count: k)) } }
    func flush() throws {
        var o = 0
        while o < buf.count {
            let k = buf.withUnsafeBytes { Darwin.write(fd, $0.baseAddress! + o, buf.count - o) }
            if k < 0 && errno == EINTR { continue }
            if k <= 0 { throw sysFail("cannot write", path) }
            o += k
        }
        buf.removeAll(keepingCapacity: true)
    }
    func patch(_ off: Int, _ b: [UInt8]) throws {
        try flush()
        if b.withUnsafeBytes({ pwrite(fd, $0.baseAddress!, b.count, off_t(off)) }) != b.count { throw sysFail("cannot write", path) }
    }
    func finish() throws { try flush(); if fsync(fd) != 0 { throw sysFail("cannot write", path) } }
}

struct Sha {
    private var c = CC_SHA256_CTX()
    init() { CC_SHA256_Init(&c) }
    mutating func add(_ b: UnsafeRawBufferPointer) { CC_SHA256_Update(&c, b.baseAddress, CC_LONG(b.count)) }
    mutating func hex() -> String {
        var d = [UInt8](repeating: 0, count: 32)
        CC_SHA256_Final(&d, &c)
        return d.map { String(format: "%02x", $0) }.joined()
    }
}

/// Progress and Cancel of one long job. `total` is bytes; every step that moves bytes calls add().
final class Job {
    private let lock = NSLock()
    private var _cancel = false, _done: Int64 = 0, _total: Int64 = 1, _text = ""
    var onChange: (() -> Void)?
    var cancelled: Bool { lock.lock(); defer { lock.unlock() }; return _cancel }
    var fraction: Double { lock.lock(); defer { lock.unlock() }; return min(1, Double(_done) / Double(max(1, _total))) }
    var text: String { lock.lock(); defer { lock.unlock() }; return _text }
    func cancel() { lock.lock(); _cancel = true; lock.unlock() }
    func step(_ t: String, total: Int64) { lock.lock(); _text = t; _total = total; _done = 0; lock.unlock(); onChange?() }
    func add(_ n: Int) throws { lock.lock(); _done += Int64(n); let c = _cancel; lock.unlock(); onChange?(); if c { throw Cancelled() } }
}

enum Files {
    static let chunk = 4 << 20

    /// SHA-256 of a file. fresh: past the computer's own cache, so that the card itself answers.
    static func hash(_ p: String, fresh: Bool = false, _ job: Job? = nil) throws -> String {
        let fd = open(p, O_RDONLY)
        if fd < 0 { throw sysFail("cannot open", p) }
        defer { close(fd) }
        if fresh { _ = fcntl(fd, F_NOCACHE, 1) }
        var h = Sha()
        let b = UnsafeMutableRawBufferPointer.allocate(byteCount: chunk, alignment: 16384)
        defer { b.deallocate() }
        while true {
            let k = Darwin.read(fd, b.baseAddress!, chunk)
            if k < 0 && errno == EINTR { continue }
            if k < 0 { throw sysFail("cannot read", p) }
            if k == 0 { return h.hex() }
            h.add(UnsafeRawBufferPointer(start: b.baseAddress!, count: k))
            try job?.add(k)
        }
    }

    /// Copy a file (no "._" companion, no attributes), keep its time, flush it. Returns the SHA-256 of what was read.
    static func copy(_ from: String, _ to: String, time: Int64, _ job: Job? = nil) throws -> String {
        try FS.mkdirs(FS.dirname(to))
        let r = open(from, O_RDONLY)
        if r < 0 { throw sysFail("cannot open", from) }
        defer { close(r) }
        let w = open(to, O_WRONLY | O_CREAT | O_TRUNC, 0o644)
        if w < 0 { throw sysFail("cannot write", to) }
        defer { close(w) }
        _ = fcntl(w, F_NOCACHE, 1)
        var h = Sha()
        let b = UnsafeMutableRawBufferPointer.allocate(byteCount: chunk, alignment: 16384)
        defer { b.deallocate() }
        while true {
            let k = Darwin.read(r, b.baseAddress!, chunk)
            if k < 0 && errno == EINTR { continue }
            if k < 0 { throw sysFail("cannot read", from) }
            if k == 0 { break }
            h.add(UnsafeRawBufferPointer(start: b.baseAddress!, count: k))
            var o = 0
            while o < k {
                let n = Darwin.write(w, b.baseAddress! + o, k - o)
                if n < 0 && errno == EINTR { continue }
                if n <= 0 { throw sysFail("cannot write", to) }
                o += n
            }
            try job?.add(k)
        }
        if fsync(w) != 0 { throw sysFail("cannot write", to) }
        var t = [timeval(tv_sec: Int(time), tv_usec: 0), timeval(tv_sec: Int(time), tv_usec: 0)]
        futimes(w, &t)
        return h.hex()
    }

    static func same(_ a: String, _ b: String, _ job: Job? = nil) throws -> Bool {
        let x = open(a, O_RDONLY), y = open(b, O_RDONLY)
        defer { if x >= 0 { close(x) }; if y >= 0 { close(y) } }
        if x < 0 || y < 0 { return false }
        let p = UnsafeMutableRawBufferPointer.allocate(byteCount: chunk, alignment: 16384), q = UnsafeMutableRawBufferPointer.allocate(byteCount: chunk, alignment: 16384)
        defer { p.deallocate(); q.deallocate() }
        while true {
            let k = Darwin.read(x, p.baseAddress!, chunk), l = Darwin.read(y, q.baseAddress!, chunk)
            if k != l || k < 0 { return false }
            if k == 0 { return true }
            if memcmp(p.baseAddress!, q.baseAddress!, k) != 0 { return false }
            try job?.add(0)
        }
    }

    static func writeText(_ p: String, _ s: String) throws {
        let w = try Writer(p)
        try w.write([UInt8](s.utf8)); try w.finish()
    }
}

// MARK: catalog

struct Part { let id: String, role: String, title: String, note: String; let keep: Bool; let match: [NSRegularExpression] }
struct Option { let id: String, title: String, note: String; let keep: Bool }

final class Catalog {
    static var folder = Bundle.main.resourcePath ?? "."      // tests and the command line set it to shared/
    static let shared = Catalog()
    let parts: [Part], searchOptions: [Option], needed: [String], trigger: [String]

    private init() {
        guard let d = try? FS.readData(FS.join(Catalog.folder, "catalog.json")), let j = (try? JSONSerialization.jsonObject(with: d)) as? [String: Any] else { fatalError("no catalog.json in \(Catalog.folder)") }
        func s(_ o: [String: Any], _ k: String) -> String { return o[k] as? String ?? "" }
        parts = (j["parts"] as! [[String: Any]]).map { o in
            Part(id: s(o, "id"), role: s(o, "role"), title: s(o, "title"), note: s(o, "note"), keep: o["keep"] as? Bool ?? true,
                 match: (o["match"] as! [String]).map { try! NSRegularExpression(pattern: $0, options: .caseInsensitive) })
        }
        searchOptions = (j["searchOptions"] as! [[String: Any]]).map { Option(id: s($0, "id"), title: s($0, "title"), note: s($0, "note"), keep: $0["keep"] as? Bool ?? true) }
        needed = j["needed"] as! [String]; trigger = j["trigger"] as! [String]
    }

    func part(_ path: String) -> Part {
        let r = NSRange(location: 0, length: (path as NSString).length)
        return parts.first { $0.match.contains { $0.firstMatch(in: path, range: r) != nil } }!
    }
    /// The parts a person can switch on and off.
    var options: [Option] { return parts.filter { $0.role == "option" }.map { Option(id: $0.id, title: $0.title, note: $0.note, keep: $0.keep) } }
}
