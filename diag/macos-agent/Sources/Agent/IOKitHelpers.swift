import Foundation
import IOKit

/// Small wrappers so that every IOKit object is released exactly once.
enum Registry {
    static func forEach(_ className: String, _ body: (io_registry_entry_t) -> Void) {
        var it: io_iterator_t = 0
        guard IOServiceGetMatchingServices(0, IOServiceMatching(className), &it) == KERN_SUCCESS else { return } // 0 = the default main port
        defer { IOObjectRelease(it) }
        while case let e = IOIteratorNext(it), e != 0 { body(e); IOObjectRelease(e) }
    }
    static func property(_ e: io_registry_entry_t, _ key: String) -> Any? { IORegistryEntryCreateCFProperty(e, key as CFString, kCFAllocatorDefault, 0)?.takeRetainedValue() }
    static func inherited(_ e: io_registry_entry_t, _ key: String) -> Any? {
        IORegistryEntrySearchCFProperty(e, kIOServicePlane, key as CFString, kCFAllocatorDefault, IOOptionBits(kIORegistryIterateRecursively | kIORegistryIterateParents))
    }
    static func all(_ e: io_registry_entry_t) -> [String: Any] {
        var p: Unmanaged<CFMutableDictionary>?
        guard IORegistryEntryCreateCFProperties(e, &p, kCFAllocatorDefault, 0) == KERN_SUCCESS else { return [:] }
        return p?.takeRetainedValue() as? [String: Any] ?? [:]
    }
    /// Device-tree values are text or zero-terminated bytes.
    static func text(_ v: Any?) -> String? {
        let s: String?
        if let d = v as? Data { s = String(decoding: d.prefix { $0 != 0 }, as: UTF8.self) } else { s = v as? String }
        let t = s?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return t.isEmpty ? nil : t
    }
    static func atPath(_ path: String, _ key: String) -> String? {
        let e = IORegistryEntryFromPath(0, path); guard e != 0 else { return nil }
        defer { IOObjectRelease(e) }
        return text(property(e, key))
    }
    /// The entry and its ancestors, nearest first, until `body` returns a value.
    static func climb<T>(_ e: io_registry_entry_t, _ body: (io_registry_entry_t) -> T?) -> T? {
        var now = e; IOObjectRetain(now)
        while now != 0 {
            if let v = body(now) { IOObjectRelease(now); return v }
            var parent: io_registry_entry_t = 0
            let r = IORegistryEntryGetParentEntry(now, kIOServicePlane, &parent)
            IOObjectRelease(now); now = r == KERN_SUCCESS ? parent : 0
        }
        return nil
    }
}

enum Sysctl {
    static func text(_ n: String) -> String? {
        var size = 0; guard sysctlbyname(n, nil, &size, nil, 0) == 0, size > 1 else { return nil }
        var b = [CChar](repeating: 0, count: size); return sysctlbyname(n, &b, &size, nil, 0) == 0 ? String(cString: b) : nil
    }
    static func int(_ n: String) -> Int? {
        var v: Int64 = 0, size = MemoryLayout<Int64>.size
        guard sysctlbyname(n, &v, &size, nil, 0) == 0 else { return nil }
        return size == 4 ? Int(Int32(truncatingIfNeeded: v)) : Int(v)
    }
}

/// Apple's own read-only tools, by fixed path with fixed arguments. Used only for values without a public API.
enum Tool {
    static func run(_ path: String, _ args: [String], timeout: TimeInterval = 25) -> Data? {
        let p = Process(), out = Pipe()
        p.executableURL = URL(fileURLWithPath: path); p.arguments = args; p.standardOutput = out; p.standardError = FileHandle.nullDevice; p.standardInput = FileHandle.nullDevice
        guard (try? p.run()) != nil else { return nil }
        let stop = DispatchWorkItem { if p.isRunning { p.terminate() } }
        DispatchQueue.global().asyncAfter(deadline: .now() + timeout, execute: stop)
        let data = out.fileHandleForReading.readDataToEndOfFile(); p.waitUntilExit(); stop.cancel()
        return p.terminationStatus == 0 ? data : nil
    }
    static func text(_ path: String, _ args: [String]) -> String? { run(path, args).map { String(decoding: $0, as: UTF8.self) } }
    static func profiler(_ types: [String]) -> [String: [[String: Any]]] {
        guard let d = run("/usr/sbin/system_profiler", ["-json"] + types), let j = try? JSONSerialization.jsonObject(with: d) as? [String: Any] else { return [:] }
        return j.compactMapValues { $0 as? [[String: Any]] }
    }
}
