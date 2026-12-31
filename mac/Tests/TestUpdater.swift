// The self-updater end to end, offline: a URLProtocol stub plays GitHub (302 for /releases/latest, the zip
// for the asset); a copy of the built app is replaced by a re-versioned, re-signed copy of itself.
import Foundation

final class StubGitHub: URLProtocol {
    static var latestTag = "v9.9.9"
    static var assetZip = Data()
    static var heads = 0
    static var gets = 0

    override class func canInit(with request: URLRequest) -> Bool { return true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { return request }

    override func startLoading() {
        let url = request.url!
        if url.path.hasSuffix("/releases/latest") {
            StubGitHub.heads += 1
            let r = HTTPURLResponse(url: url, statusCode: 302, httpVersion: "HTTP/1.1",
                                    headerFields: ["Location": "https://github.com/x/y/releases/tag/\(StubGitHub.latestTag)"])!
            client?.urlProtocol(self, didReceive: r, cacheStoragePolicy: .notAllowed)
            client?.urlProtocolDidFinishLoading(self)
        } else if url.path.hasSuffix("/G80MapTrimmer-macOS.zip") {
            StubGitHub.gets += 1
            let r = HTTPURLResponse(url: url, statusCode: 200, httpVersion: "HTTP/1.1",
                                    headerFields: ["Content-Length": "\(StubGitHub.assetZip.count)"])!
            client?.urlProtocol(self, didReceive: r, cacheStoragePolicy: .notAllowed)
            client?.urlProtocol(self, didLoad: StubGitHub.assetZip)
            client?.urlProtocolDidFinishLoading(self)
        } else {
            let r = HTTPURLResponse(url: url, statusCode: 404, httpVersion: "HTTP/1.1", headerFields: [:])!
            client?.urlProtocol(self, didReceive: r, cacheStoragePolicy: .notAllowed)
            client?.urlProtocolDidFinishLoading(self)
        }
    }

    override func stopLoading() {}
}

func bundleVersion(_ app: String) -> String? {
    return (NSDictionary(contentsOfFile: FS.join(app, "Contents", "Info.plist")) as? [String: Any])?["CFBundleShortVersionString"] as? String
}

/// A copy of `app` that says `version`, signed again (ad hoc), zipped as the release workflow does.
func makeReleaseZip(_ app: String, version: String, into dir: String) -> Data? {
    let stage = FS.join(dir, "stage-\(version)")
    try? FS.remove(stage)
    try? FS.mkdirs(stage)
    let copy = FS.join(stage, "G80 Map Trimmer.app")
    _ = run("/usr/bin/ditto", [app, copy])
    let plist = FS.join(copy, "Contents", "Info.plist")
    _ = run("/usr/bin/plutil", ["-replace", "CFBundleShortVersionString", "-string", version, plist])
    _ = run("/usr/bin/plutil", ["-replace", "CFBundleVersion", "-string", version, plist])
    let (rc, out) = run("/usr/bin/codesign", ["--force", "--sign", "-", "--timestamp=none", copy])
    if rc != 0 {
        print("    codesign: \(out)")
        return nil
    }
    let zip = FS.join(dir, "G80MapTrimmer-macOS-\(version).zip")
    _ = run("/usr/bin/ditto", ["-c", "-k", "--keepParent", copy, zip])
    return try? FS.readData(zip)
}

func updaterTests(_ t: T, app: String?, work: String, live: Bool) {
    t.section("self-updater (stubbed GitHub, a real app bundle)")
    guard let app = app, FS.isDir(app), let current = bundleVersion(app) else {
        print("  skipped: no --app (mac/build.sh passes the built app)")
        return
    }
    let work = FS.join(work, "updater")
    let installDir = FS.join(work, "Applications")
    try? FS.mkdirs(installDir)
    let installed = FS.join(installDir, "G80 Map Trimmer.app")
    _ = run("/usr/bin/ditto", [app, installed])
    guard let zip = makeReleaseZip(app, version: "9.9.9", into: work) else {
        t.ok(false, "a re-versioned release zip")
        return
    }
    let saved = HTTP.configuration
    let conf = URLSessionConfiguration.ephemeral
    conf.protocolClasses = [StubGitHub.self]
    HTTP.configuration = conf
    defer { HTTP.configuration = saved }
    StubGitHub.assetZip = zip
    StubGitHub.latestTag = "v9.9.9"

    let cfg = UpdaterConfig(latestURL: "https://github.com/x/y/releases/latest",
                            assetURLFormat: "https://github.com/x/y/releases/download/%@/G80MapTrimmer-macOS.zip",
                            appPath: installed, bundleId: "org.g80apps.maptrimmer", currentVersion: current)
    var u = Updater(cfg)
    u.start()
    t.eq(u.displayStatus, "Up to date (v\(current))", "status before a check")
    u.checkNow()
    t.ok(u.isUpdatePending, "9.9.9 found, downloaded, checked and staged")
    t.eq(u.displayStatus, "Updating on restart (v\(current) -> v9.9.9)", "the status line")
    t.ok(FS.isDir(u.newPath) && !FS.exists(u.downloadPath), "staged as .G80 Map Trimmer.app.new, download removed")
    t.eq(bundleVersion(installed), current, "the running copy is untouched until quit")
    u.applyPending()
    t.eq(bundleVersion(installed), "9.9.9", "on quit: the new version is in place")
    t.ok(FS.isDir(u.oldPath), "the old one kept as .G80 Map Trimmer.app.old")
    t.eq(run("/usr/bin/codesign", ["--verify", "--strict", installed]).0, 0, "the new copy's signature holds")

    // the next launch (as 9.9.9) cleans up and finds nothing newer
    u = Updater(UpdaterConfig(latestURL: cfg.latestURL, assetURLFormat: cfg.assetURLFormat, appPath: installed,
                              bundleId: cfg.bundleId, currentVersion: "9.9.9"))
    u.start()
    t.ok(!FS.exists(u.oldPath), "next launch deletes .old")
    let gets = StubGitHub.gets
    u.checkNow()
    t.ok(!u.isUpdatePending && StubGitHub.gets == gets, "same version: nothing downloaded")

    // a release whose app is not the version its tag says is not staged
    StubGitHub.latestTag = "v10.0.0"
    u.checkNow()
    t.ok(!u.isUpdatePending && !FS.exists(u.newPath), "tag 10.0.0 with a 9.9.9 app inside: refused")

    // a zip that is not an app
    StubGitHub.assetZip = Data("not a zip".utf8)
    u.checkNow()
    t.ok(!u.isUpdatePending && !FS.exists(u.newPath), "a broken download: refused, nothing left behind")
    t.ok(((try? FS.listdir(installDir)) ?? []) == ["G80 Map Trimmer.app"], "the folder holds only the app")

    // a copy it cannot replace (read-only folder) never downloads
    let ro = FS.join(work, "ReadOnly")
    try? FS.mkdirs(ro)
    let roApp = FS.join(ro, "G80 Map Trimmer.app")
    _ = run("/usr/bin/ditto", [app, roApp])
    chmod(ro, 0o555)
    let ur = Updater(UpdaterConfig(latestURL: cfg.latestURL, assetURLFormat: cfg.assetURLFormat, appPath: roApp,
                                   bundleId: cfg.bundleId, currentVersion: current))
    StubGitHub.latestTag = "v9.9.9"
    StubGitHub.assetZip = zip
    let g2 = StubGitHub.gets
    ur.checkNow()
    t.ok(!ur.isUpdatePending && StubGitHub.gets == g2, "read-only folder: updates stay off")
    chmod(ro, 0o755)

    if live {
        HTTP.configuration = saved
        let loc = HTTP.redirectLocation("https://github.com/VladislavEkimtcov/G80MapTrimmer/releases/latest", timeout: 15)
        print("    live: Location = \(loc ?? "none") -> version \(Updater.versionFromLocation(loc) ?? "none")")
        t.ok(loc != nil, "live: GitHub answers /releases/latest with a redirect")
    }
}

/// Real FAT32: a disk image stands in for the card. Trim, real unmount and eject, read again. And an exFAT one, which the car cannot read.
func diskTests(_ t: T) {
    t.section("disk images")
    setenv("G80TRIM_DISK_IMAGES", "1", 1)
    func attach(_ fs: String, _ name: String) -> (String, String) {
        let img = FS.join(work, name + ".dmg"); var (rc, out) = run("/usr/bin/hdiutil", ["create", "-size", "200m", "-fs", fs, "-volname", name, "-layout", "MBRSPUD", img]); t.eq(rc, 0, "\(name): \(out)")
        (rc, out) = run("/usr/bin/hdiutil", ["attach", img]); t.eq(rc, 0, "\(name) attached"); return (img, "/Volumes/" + name)
    }
    let id = getpid() % 10000, (img, v) = attach("MS-DOS FAT32", "G80T\(id)"), (_, x) = attach("ExFAT", "G80X\(id)")
    defer { for m in [v, x] where FS.isDir(m) { _ = run("/usr/bin/hdiutil", ["detach", m, "-force"]) } }
    t.ok(Drives.list().contains { $0.mount == v }, "the card is in the list")
    t.fails("exFAT", "an exFAT card") { try Work.trim(src, IL, to: x, temp: tmp, Job()) }
    t.must("trim onto FAT32") { try Work.trim(src, IL, to: v, temp: tmp, Job()) }
    t.must("eject") { try Drives.eject(v) }; t.ok(!FS.isDir(v), "ejected")
    t.eq(run("/usr/bin/hdiutil", ["attach", "-readonly", img]).0, 0, "attached again")
    t.eq(digest(v), String(decoding: (try? FS.readData(FS.join(repo, "tests/expected/A.txt"))) ?? Data(), as: UTF8.self), "card A is on it")
    t.ok(!((try? FileManager.default.subpathsOfDirectory(atPath: v)) ?? []).contains { FS.basename($0).hasPrefix("._") && !$0.hasPrefix(".") }, "no ._ files among the map files")
    t.fails("lock switch", "a card that cannot be written") { try Work.restore(note, to: v, Job()) }
}
