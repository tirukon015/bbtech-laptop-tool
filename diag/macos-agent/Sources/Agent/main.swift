import AgentCore
import AppKit

/// The websites this app may give a report to. Fixed when the app is built (Info.plist).
let allowedOrigins = Bundle.main.object(forInfoDictionaryKey: "BBTechAllowedOrigins") as? [String] ?? ["https://diag.bbtech.com.my"]

func makeReport(diagnose: Bool, progress: @escaping (String) -> Void) -> Report {
    progress("Reading the hardware…")
    var r = Collector.collect()
    if diagnose { (r.diagnostics, r.thermal) = Diagnostics.runAll(progress: progress) }
    return r
}

// For testing and support: the same report on the command line.
let args = CommandLine.arguments
if args.contains("--version") { print(agentVersion); exit(0) }
if args.contains("--json") { FileHandle.standardOutput.write(try makeReport(diagnose: args.contains("--diagnose")) { _ in }.json(pretty: true)); print(); exit(0) }
if let n = args.firstIndex(of: "--print-answer"), n + 1 < args.count {
    do {
        guard let url = URL(string: args[n + 1]) else { throw ScanRequest.Failure.notARequest }
        let q = try ScanRequest(url: url, allowedOrigins: allowedOrigins)
        print(q.answer(try makeReport(diagnose: q.mode == .diagnose) { _ in }.json())!.absoluteString); exit(0)
    } catch { FileHandle.standardError.write(Data("Refused: \(error)\n".utf8)); exit(2) }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    private let title = NSTextField(labelWithString: "BBTECH DIAG"), status = NSTextField(wrappingLabelWithString: ""), spinner = NSProgressIndicator()
    private lazy var openSite = NSButton(title: "Open BBTECH DIAG", target: self, action: #selector(visit))
    private lazy var save = NSButton(title: "Save report…", target: self, action: #selector(saveReport))
    private var window: NSWindow!, busy = false, report: Report?

    func applicationWillFinishLaunching(_: Notification) {
        window = NSWindow(contentRect: .init(x: 0, y: 0, width: 440, height: 210), styleMask: [.titled, .closable], backing: .buffered, defer: false)
        window.title = "BBTECH DIAG"; window.isReleasedWhenClosed = false
        title.font = .boldSystemFont(ofSize: 20); spinner.style = .spinning; spinner.isDisplayedWhenStopped = false; openSite.keyEquivalent = "\r"
        status.preferredMaxLayoutWidth = 390
        let buttons = NSStackView(views: [openSite, save, spinner]), stack = NSStackView(views: [title, status, buttons])
        stack.orientation = .vertical; stack.alignment = .leading; stack.spacing = 16; stack.edgeInsets = .init(top: 24, left: 24, bottom: 24, right: 24)
        window.contentView = stack; window.center()
        let menu = NSMenu(), item = NSMenuItem(), sub = NSMenu(); sub.addItem(withTitle: "Quit BBTECH DIAG", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q"); item.submenu = sub; menu.addItem(item); NSApp.mainMenu = menu
        say("This app reads the hardware of this Mac for BBTECH DIAG. It changes nothing. Start the inspection on the website; it opens this app when needed.")
    }
    func applicationDidFinishLaunching(_: Notification) { window.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true) }
    func applicationShouldTerminateAfterLastWindowClosed(_: NSApplication) -> Bool { true }
    private func say(_ s: String) { status.stringValue = s }

    func application(_: NSApplication, open urls: [URL]) {
        guard let url = urls.first, !busy else { return }
        do {
            let q = try ScanRequest(url: url, allowedOrigins: allowedOrigins)
            run(diagnose: q.mode == .diagnose) { self.deliver(q, $0) }
        } catch ScanRequest.Failure.unknownWebsite { say("A website that is not BBTECH DIAG asked for a report. It was refused; nothing was read.") }
        catch { say("This request was not understood. Start the scan again on the website, and update this app if it happens again.") }
    }
    private func run(diagnose: Bool, then done: @escaping (Report) -> Void) {
        busy = true; spinner.startAnimation(nil); openSite.isEnabled = false; save.isEnabled = false
        DispatchQueue.global(qos: .userInitiated).async {
            let r = makeReport(diagnose: diagnose) { s in DispatchQueue.main.async { self.say(s) } }
            DispatchQueue.main.async { self.busy = false; self.report = r; self.spinner.stopAnimation(nil); self.openSite.isEnabled = true; self.save.isEnabled = true; done(r) }
        }
    }
    private func deliver(_ q: ScanRequest, _ r: Report) {
        guard let data = try? r.json(), let url = q.answer(data) else { return say("The report could not be prepared. Use “Save report…” and import the file on the website.") }
        let finish: (Bool) -> Void = { ok in DispatchQueue.main.async {
            if ok { self.say("Done. The report is open in your browser."); DispatchQueue.main.asyncAfter(deadline: .now() + 2) { if !self.busy { NSApp.terminate(nil) } } }
            else { self.say("The browser could not be opened. Use “Save report…” and import the file on the website.") }
        } }
        if let id = q.browserBundleId, let app = NSWorkspace.shared.urlForApplication(withBundleIdentifier: id) { NSWorkspace.shared.open([url], withApplicationAt: app, configuration: .init()) { _, e in finish(e == nil) } }
        else { finish(NSWorkspace.shared.open(url)) }
    }
    @objc private func visit() { if let s = allowedOrigins.first, let u = URL(string: s) { NSWorkspace.shared.open(u) } }
    @objc private func saveReport() { if let r = report { write(r) } else { run(diagnose: true, then: write) } }
    private func write(_ r: Report) {
        let p = NSSavePanel(); p.nameFieldStringValue = "bbtech-diag-\(r.system.serialNumber ?? "report").json"
        p.beginSheetModal(for: window) { a in
            guard a == .OK, let u = p.url else { return self.say("Not saved.") }
            do { try r.json(pretty: true).write(to: u, options: .atomic); self.say("Saved. On the website, choose “Import report file”.") } catch { self.say("The file could not be saved: \(error.localizedDescription)") }
        }
    }
}

let app = NSApplication.shared, delegate = AppDelegate()
app.delegate = delegate; app.setActivationPolicy(.regular); app.run()
