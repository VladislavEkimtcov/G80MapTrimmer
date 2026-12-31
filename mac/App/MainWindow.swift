// The one window: the map on the left, the card and what stays on the right.
import AppKit

/// A solid ground for controls next to or on the map: nothing of the map shows through. Follows light and dark.
final class Solid: NSView {
    private let round: CGFloat
    init(round: CGFloat = 0) { self.round = round; super.init(frame: .zero); translatesAutoresizingMaskIntoConstraints = false }
    required init?(coder: NSCoder) { fatalError("not used") }
    override var isOpaque: Bool { return round == 0 }
    override func draw(_ r: NSRect) {
        NSColor.windowBackgroundColor.setFill()
        if round == 0 { bounds.fill(); return }
        let p = NSBezierPath(roundedRect: bounds.insetBy(dx: 0.5, dy: 0.5), xRadius: round, yRadius: round); p.fill()
        NSColor.separatorColor.setStroke(); p.stroke()
    }
    override func mouseDown(with e: NSEvent) {}          // a click beside a button is not a click on the map
}

final class Flipped: NSView { override var isFlipped: Bool { return true } }

final class MainWindow: NSWindowController, NSWindowDelegate {
    let model: Model
    let map = MapView()
    private let cardPop = NSPopUpButton(), fromPop = NSPopUpButton()
    private let cardInfo = label("", 12, .secondaryLabelColor), areaInfo = label("", 13), marginInfo = label("", 12, .secondaryLabelColor)
    private let backupBtn = NSButton(), restoreBtn = NSButton(), writeBtn = NSButton(), cancelBtn = NSButton(), clearBtn = NSButton()
    private let margin = NSSlider(value: 50, minValue: 0, maxValue: 200, target: nil, action: nil)
    private let totalInfo = label("", 20, .labelColor, .semibold), status = label("", 12, .secondaryLabelColor), footer = label("", 11, .tertiaryLabelColor)
    private let bar = NSProgressIndicator()
    private var boxes: [String: NSButton] = [:], sizes: [String: NSTextField] = [:]
    private var otherRow: NSView!
    private var timer: Timer?

    init(_ m: Model) {
        model = m
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1140, height: 780), styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        w.title = "G80 Map Trimmer"; w.contentMinSize = NSSize(width: 900, height: 600); w.center()
        super.init(window: w)
        w.delegate = self
        build()
        m.onChange = { [weak self] _ in self?.show() }
        show()
        timer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in self?.model.refresh() }
        m.refresh()
    }
    required init?(coder: NSCoder) { fatalError("not used") }

    // MARK: building

    static func label(_ s: String, _ size: CGFloat, _ c: NSColor = .labelColor, _ w: NSFont.Weight = .regular) -> NSTextField {
        let l = NSTextField(wrappingLabelWithString: s)
        l.font = .systemFont(ofSize: size, weight: w); l.textColor = c; l.isSelectable = false
        l.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        return l
    }
    private func button(_ b: NSButton, _ t: String, _ a: Selector) { b.title = t; b.bezelStyle = .rounded; b.target = self; b.action = a }
    private func column(_ v: [NSView], _ gap: CGFloat) -> NSStackView {
        let s = NSStackView(views: v); s.orientation = .vertical; s.alignment = .leading; s.spacing = gap; s.translatesAutoresizingMaskIntoConstraints = false
        return s
    }
    private func row(_ v: [NSView]) -> NSStackView { let s = NSStackView(views: v); s.spacing = 8; return s }
    private func head(_ t: String) -> NSTextField { return MainWindow.label(t, 13, .labelColor, .semibold) }

    private func option(_ id: String, _ title: String, _ note: String) -> NSView {
        let b = NSButton(checkboxWithTitle: title, target: self, action: #selector(toggled(_:)))
        b.identifier = NSUserInterfaceItemIdentifier(id); b.font = .systemFont(ofSize: 13)
        let z = MainWindow.label("", 12, .secondaryLabelColor), gap = NSView(); z.alignment = .right
        z.setContentCompressionResistancePriority(.required, for: .horizontal)
        gap.setContentHuggingPriority(.init(1), for: .horizontal)
        boxes[id] = b; sizes[id] = z
        let top = row([b, gap, z]), n = MainWindow.label(note, 11, .secondaryLabelColor)
        let c = column([top, n], 1)
        n.leadingAnchor.constraint(equalTo: c.leadingAnchor, constant: 20).isActive = true
        top.widthAnchor.constraint(equalTo: c.widthAnchor).isActive = true
        return c
    }

    private func build() {
        let root = NSView(); window!.contentView = root
        map.model = model; map.translatesAutoresizingMaskIntoConstraints = false
        button(backupBtn, "Back Up…", #selector(backUp)); button(restoreBtn, "Restore…", #selector(restore)); button(clearBtn, "Clear", #selector(clear))
        button(writeBtn, "Write Card…", #selector(write)); button(cancelBtn, "Cancel", #selector(cancel))
        writeBtn.keyEquivalent = "\r"; writeBtn.controlSize = .large
        cardPop.target = self; cardPop.action = #selector(pickCard); fromPop.target = self; fromPop.action = #selector(pickFrom)
        margin.target = self; margin.action = #selector(marginMoved)
        bar.isIndeterminate = false; bar.maxValue = 1

        let c = Catalog.shared
        otherRow = option("other", "Apps and other files", "Copied along if the card does not have them.")
        let list = c.searchOptions.map { option($0.id, $0.title, $0.note) } + c.options.map { option($0.id, $0.title, $0.note) } + [otherRow!]
        let gap = NSView(); gap.setContentHuggingPriority(.init(1), for: .horizontal)
        let areaRow = row([areaInfo, gap, clearBtn])
        let hint = MainWindow.label("Click a state, or drag a box on the map.", 11, .secondaryLabelColor)
        let side = column([head("Card"), cardPop, cardInfo, row([backupBtn, restoreBtn]), head("Take the map from"), fromPop,
                           head("Area that stays"), areaRow, hint, margin, marginInfo, head("What stays")] + list, 8)
        for (i, v) in side.arrangedSubviews.enumerated() where (v as? NSTextField)?.font?.fontDescriptor.symbolicTraits.contains(.bold) == true && i > 0 { side.setCustomSpacing(18, after: side.arrangedSubviews[i - 1]) }
        for v in [cardPop, cardInfo, fromPop, areaRow, margin, marginInfo] + list { v.widthAnchor.constraint(equalTo: side.widthAnchor).isActive = true }

        let doc = Flipped(); doc.translatesAutoresizingMaskIntoConstraints = false; doc.addSubview(side)
        let scroll = NSScrollView(); scroll.translatesAutoresizingMaskIntoConstraints = false
        scroll.documentView = doc; scroll.hasVerticalScroller = true; scroll.autohidesScrollers = true; scroll.drawsBackground = false
        let bottom = column([totalInfo, status, bar, writeBtn, cancelBtn, footer], 8)
        for v in [status, bar, writeBtn, cancelBtn, footer] { v.widthAnchor.constraint(equalTo: bottom.widthAnchor).isActive = true }
        let line = NSBox(); line.boxType = .separator; line.translatesAutoresizingMaskIntoConstraints = false
        let zoom = NSSegmentedControl(labels: ["−", "+", "Fit"], trackingMode: .momentary, target: self, action: #selector(zoomed(_:)))
        zoom.translatesAutoresizingMaskIntoConstraints = false
        let panel = Solid(), plate = Solid(round: 8)
        plate.addSubview(zoom)
        for v in [map, plate, panel, scroll, line, bottom] as [NSView] { root.addSubview(v) }
        NSLayoutConstraint.activate([
            map.leadingAnchor.constraint(equalTo: root.leadingAnchor), map.topAnchor.constraint(equalTo: root.topAnchor), map.bottomAnchor.constraint(equalTo: root.bottomAnchor),
            map.trailingAnchor.constraint(equalTo: scroll.leadingAnchor),
            scroll.widthAnchor.constraint(equalToConstant: 350), scroll.trailingAnchor.constraint(equalTo: root.trailingAnchor), scroll.topAnchor.constraint(equalTo: root.topAnchor),
            scroll.bottomAnchor.constraint(equalTo: line.topAnchor),
            doc.widthAnchor.constraint(equalTo: scroll.contentView.widthAnchor), doc.topAnchor.constraint(equalTo: scroll.contentView.topAnchor), doc.leadingAnchor.constraint(equalTo: scroll.contentView.leadingAnchor),
            side.leadingAnchor.constraint(equalTo: doc.leadingAnchor, constant: 18), side.trailingAnchor.constraint(equalTo: doc.trailingAnchor, constant: -22),
            side.topAnchor.constraint(equalTo: doc.topAnchor, constant: 16), side.bottomAnchor.constraint(equalTo: doc.bottomAnchor, constant: -16),
            line.leadingAnchor.constraint(equalTo: scroll.leadingAnchor), line.trailingAnchor.constraint(equalTo: root.trailingAnchor), line.bottomAnchor.constraint(equalTo: bottom.topAnchor, constant: -12),
            bottom.leadingAnchor.constraint(equalTo: scroll.leadingAnchor, constant: 18), bottom.trailingAnchor.constraint(equalTo: root.trailingAnchor, constant: -22), bottom.bottomAnchor.constraint(equalTo: root.bottomAnchor, constant: -12),
            panel.leadingAnchor.constraint(equalTo: scroll.leadingAnchor), panel.trailingAnchor.constraint(equalTo: root.trailingAnchor), panel.topAnchor.constraint(equalTo: root.topAnchor), panel.bottomAnchor.constraint(equalTo: root.bottomAnchor),
            plate.trailingAnchor.constraint(equalTo: map.trailingAnchor, constant: -12), plate.bottomAnchor.constraint(equalTo: map.bottomAnchor, constant: -12),
            zoom.leadingAnchor.constraint(equalTo: plate.leadingAnchor, constant: 6), zoom.trailingAnchor.constraint(equalTo: plate.trailingAnchor, constant: -6),
            zoom.topAnchor.constraint(equalTo: plate.topAnchor, constant: 5), zoom.bottomAnchor.constraint(equalTo: plate.bottomAnchor, constant: -5),
        ])
    }

    func setFooter(_ s: String?) { footer.stringValue = s ?? ""; footer.isHidden = s == nil }

    // MARK: showing

    private func fill(_ p: NSPopUpButton, _ items: [Place], _ now: Place?, _ none: String, _ more: String) {
        p.removeAllItems()
        let m = p.menu!
        if items.isEmpty { m.addItem(withTitle: none, action: nil, keyEquivalent: "").isEnabled = false }
        for i in items { let it = NSMenuItem(title: i.line, action: nil, keyEquivalent: ""); it.representedObject = i.path; m.addItem(it); if let n = now, n.path == i.path, n.kind == i.kind { p.select(it) } }
        m.addItem(.separator()); m.addItem(withTitle: more, action: nil, keyEquivalent: "").tag = 99
        if now == nil { p.selectItem(at: 0) }
    }
    private var cards: [Place] { return model.drives + (model.target?.kind == .folder ? [model.target!] : []) }

    static func km(_ k: Int) -> String { return "\(k) km (\(Int((Double(k) / 1.609344).rounded())) miles)" }

    func areaText() -> String {
        let r = model.wish.region
        if r.isEmpty { return "The whole map" }
        var s = r.states.prefix(3).compactMap { Geo.shared.byCode[$0]?.name }.joined(separator: ", ")
        if r.states.count > 3 { s += " and \(r.states.count - 3) more" }
        if !r.boxes.isEmpty { s += (s.isEmpty ? "" : " + ") + (r.boxes.count == 1 ? "1 box" : "\(r.boxes.count) boxes") }
        return s
    }

    func show() {
        let busy = model.busy, src = model.source, t = model.target
        fill(cardPop, cards, t, "No card in this computer", "Write to a folder…"); fill(fromPop, model.sources, src, "No complete map found", "Other folder…")
        if let c = t?.card {
            var s = "\(formatBytes(c.bytes))" + (c.mapDate.map { ", map of \($0)" } ?? "")
            switch c.kind {
            case .unfinished: s += ". Writing it was interrupted. Write or restore it again before it goes into the car."
            case .foreign: s += ". Missing: \(c.missing.prefix(2).map { FS.basename($0) }.joined(separator: ", "))"
            case .other: s += ". It holds other files; they stay."
            default: break
            }
            cardInfo.stringValue = c.files.isEmpty ? "Empty" : s
        } else { cardInfo.stringValue = t == nil ? "Put the navigation card in this computer." : "A new folder" }
        areaInfo.stringValue = areaText()
        margin.integerValue = model.wish.region.marginKm
        marginInfo.stringValue = model.wish.region.marginKm == 0 ? "and nothing around it: routes near the edge can fail" : "and \(MainWindow.km(model.wish.region.marginKm)) around it, so that routes near the edge work"
        for (id, b) in boxes {
            b.state = (id == "places" ? model.wish.search.places : id == "addresses" ? model.wish.search.addresses : id == "other" ? model.wish.other : model.wish.keep.contains(id)) ? .on : .off
            let z = model.size(of: id); sizes[id]!.stringValue = z.map(formatBytes) ?? ""
            b.isEnabled = !busy && ((z ?? 1) > 0 || id == "places" || id == "addresses")
        }
        otherRow.isHidden = (src?.card?.size("other") ?? 0) == 0
        if let n = model.total, let c = src?.card { totalInfo.stringValue = "\(formatBytes(n)) of \(formatBytes(c.bytes))" } else { totalInfo.stringValue = src == nil ? "" : model.problem == nil ? "…" : "" }
        let itself = model.need() == .backupFirst
        writeBtn.title = t?.kind == .folder ? "Write Folder" : itself ? "Back Up and Trim…" : "Write Card…"
        for v in [cardPop, fromPop, margin, clearBtn] as [NSControl] { v.isEnabled = !busy }
        clearBtn.isHidden = model.wish.region.isEmpty
        backupBtn.isEnabled = !busy && t?.kind == .drive && t?.card?.files.isEmpty == false && t?.card?.kind != .unfinished
        restoreBtn.isEnabled = !busy && t?.kind == .drive
        writeBtn.isEnabled = !busy && src != nil && t != nil && model.total != nil && model.problem == nil
        writeBtn.isHidden = busy; cancelBtn.isHidden = !busy; bar.isHidden = !busy
        if let j = model.job { bar.doubleValue = j.fraction; status.stringValue = j.cancelled ? "Stopping…" : "\(j.text) (\(Int(j.fraction * 100)) %)"; status.textColor = .secondaryLabelColor } else {
            status.stringValue = model.problem ?? model.message; status.textColor = model.problem != nil || model.failed ? .systemRed : .secondaryLabelColor
        }
        status.isHidden = status.stringValue.isEmpty
        map.modelChanged()
    }

    // MARK: actions

    @objc private func toggled(_ b: NSButton) {
        switch b.identifier!.rawValue {
        case "places": model.wish.search.places.toggle()
        case "addresses": model.wish.search.addresses.toggle()
        case "other": model.wish.other.toggle()
        case let id: model.toggle(part: id)
        }
    }
    @objc private func marginMoved() { let v = (margin.integerValue + 2) / 5 * 5; if v != model.wish.region.marginKm { model.wish.region.marginKm = v } }
    @objc private func clear() { model.clearArea() }
    @objc private func zoomed(_ s: NSSegmentedControl) { switch s.selectedSegment { case 0: map.zoom(1 / 1.5); case 1: map.zoom(1.5); default: map.fitChoice() } }
    @objc private func cancel() { model.cancel(); show() }

    private func folder(_ text: String, _ start: String? = nil) -> String? {
        let p = NSOpenPanel(); p.canChooseFiles = false; p.canChooseDirectories = true; p.canCreateDirectories = true; p.message = text; p.prompt = "Choose"
        if let s = start { p.directoryURL = URL(fileURLWithPath: s) }
        return p.runModal() == .OK ? p.url?.path : nil
    }
    private func tell(_ title: String, _ text: String, _ buttons: [String] = ["OK"], _ extra: NSView? = nil) -> Int {
        let a = NSAlert(); a.messageText = title; a.informativeText = text; a.accessoryView = extra
        for b in buttons { a.addButton(withTitle: b) }
        return a.runModal().rawValue - NSApplication.ModalResponse.alertFirstButtonReturn.rawValue
    }

    @objc private func pickCard() {
        if cardPop.selectedItem?.tag == 99 {
            if let p = folder("Choose an empty folder for the new card's files.") {
                let own = ((try? FS.listdir(p)) ?? []).filter { !$0.hasPrefix(".") }
                if own.isEmpty || FS.isFile(FS.join(p, Card.marker)) { model.choose(target: Place(kind: .folder, path: p, label: FS.basename(p), card: nil)) } else { _ = tell("This folder is not empty", "Choose an empty folder, or make a new one.") }
            }
        } else if let p = cardPop.selectedItem?.representedObject as? String, let c = cards.first(where: { $0.path == p }) { model.choose(target: c) }
        show()
    }
    @objc private func pickFrom() {
        if fromPop.selectedItem?.tag == 99 {
            if let p = folder("Choose a backup, or a folder with the files of a complete card.", model.settings.backupFolder) { do { try model.addFolder(p) } catch { _ = tell("No map here", "\(error)") } }
        } else if let p = fromPop.selectedItem?.representedObject as? String, let c = model.sources.first(where: { $0.path == p }) { model.choose(source: c) }
        show()
    }

    @objc private func backUp() {
        guard let t = model.target, let c = t.card else { return }
        switch tell("Back up \(t.label)?", "All \(c.files.count) files (\(formatBytes(c.bytes))) are copied to\n\(model.settings.backupFolder)\nand checked. The card is not changed.", ["Back Up", "Cancel", "Other Folder…"]) {
        case 0: model.backup(t)
        case 2: if let p = folder("Where should backups go?", model.settings.backupFolder) { model.settings.backupFolder = p; model.settings.save(); model.backup(t) }
        default: break
        }
    }

    @objc private func restore() {
        guard let t = model.target, t.kind == .drive else { return }
        let pop = NSPopUpButton(frame: NSRect(x: 0, y: 0, width: 330, height: 26))
        for b in model.backups { pop.addItem(withTitle: "\(b.label)  (\(formatBytes(b.card?.bytes ?? 0)))"); pop.lastItem?.representedObject = b.path }
        var chosen: Place?
        if model.backups.isEmpty {
            if tell("No backups found", "There is none in \(model.settings.backupFolder).", ["Choose a Folder…", "Cancel"]) != 0 { return }
        } else {
            switch tell("Restore \(t.label) from a backup", "The card becomes exactly what it was when the backup was made.", ["Continue", "Cancel", "Other Folder…"], pop) {
            case 0: chosen = model.backups[pop.indexOfSelectedItem]
            case 1: return
            default: break
            }
        }
        if chosen == nil {
            guard let p = folder("Choose the folder of a backup.", model.settings.backupFolder) else { return }
            guard BackupNote.read(p) != nil, let c = try? Card(p) else { _ = tell("Not a backup", "This folder has no backup.json made by this app."); return }
            chosen = Place(kind: .backup, path: p, label: FS.basename(p), card: c)
        }
        guard let b = chosen, let note = b.card?.backup else { return }
        let lost = t.card.map { Work.lostByRestore($0, note) } ?? []
        var text = "\(b.label), \(formatBytes(note.bytes)). Everything on \(t.label) is replaced."
        if !lost.isEmpty { text += "\n\nThese are on the card but not in the backup, and will be deleted: \(lost.prefix(8).joined(separator: ", "))\(lost.count > 8 ? " and \(lost.count - 8) more" : "")." }
        if tell("Replace what is on \(t.label)?", text, ["Restore", "Cancel"]) == 0 { model.restore(b, to: t) }
    }

    @objc func write() {
        guard let t = model.target, let total = model.total else { return }
        if t.kind == .folder { model.write(); return }
        let what = "\(areaText()), \(formatBytes(total))."
        let rest = "Apps and other files on the card stay. The car's system update is not put on a trimmed card."
        if model.need() == .backupFirst {
            let c = t.card!, itself = model.source?.path == t.path
            let k = tell("Back up \(t.label) first?", "This is the only copy of its map that the app knows. The backup needs \(formatBytes(c.bytes)) in\n\(model.settings.backupFolder)\n\nThen the card is trimmed: \(what) \(rest)", itself ? ["Back Up and Trim", "Cancel"] : ["Back Up and Trim", "Cancel", "Trim Without a Backup"])
            if k == 0 { let from = model.source; model.backup(t) { [weak self] b in guard let s = self else { return }; if !itself, let f = from { s.model.choose(source: f) }; s.writeWhenReady() } }
            if k == 2 { model.write() }
            return
        }
        if tell("Write \(t.label)?", "\(what) \(rest)", ["Write", "Cancel"]) == 0 { model.write() }
    }
    private func writeWhenReady() { model.write() }

    // MARK: window

    func windowShouldClose(_ sender: NSWindow) -> Bool {
        if !model.busy { return true }
        if tell("Stop the work?", "An unfinished card does not work in the car until it is written again.", ["Keep Going", "Stop"]) == 1 { model.cancel() }
        return false
    }
    func windowWillClose(_ n: Notification) { timer?.invalidate() }
}
