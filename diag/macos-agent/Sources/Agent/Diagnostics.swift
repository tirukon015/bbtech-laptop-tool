import AgentCore
import CryptoKit
import Foundation
import IOKit.pwr_mgt

/// Short checks that really run on this Mac. Each verifies its own work; none changes a setting or keeps a file.
enum Diagnostics {
    static func thermal() -> Report.Thermal {
        var t = Report.Thermal()
        switch ProcessInfo.processInfo.thermalState { case .nominal: t.state = "nominal"; case .fair: t.state = "fair"; case .serious: t.state = "serious"; case .critical: t.state = "critical"; @unknown default: break }
        var d: Unmanaged<CFDictionary>?
        if IOPMCopyCPUPowerStatus(&d) == kIOReturnSuccess, let p = d?.takeRetainedValue() as? [String: Any] { t.cpuSpeedLimitPercent = (p["CPU_Speed_Limit"] as? NSNumber)?.intValue }
        return t
    }

    static func runAll(progress: @escaping (String) -> Void) -> ([Report.Diagnostic], Report.Thermal) {
        progress("Checking the processor under load…"); let cpu = processor(seconds: 10)
        let after = thermal(), hot = after.state == "serious" || after.state == "critical", limit = after.cpuSpeedLimitPercent
        let heat = Report.Diagnostic(id: "Thermal", result: after.state == nil ? "NOT AVAILABLE" : hot ? "FAIL" : "PASS", started: Date(),
                                     detail: "Thermal state \(after.state ?? "unknown") after 10 s of full load." + (limit.map { $0 < 100 ? " Processor limited to \($0)%." : "" } ?? ""),
                                     measurements: ["state": .text(after.state ?? "unknown")].merging(limit.map { ["cpu_speed_limit_percent": .int($0)] } ?? [:]) { $1 })
        progress("Checking memory…"); let ram = memory()
        progress("Checking storage speed…"); let disk = storage()
        return ([cpu, heat, ram, disk], after)
    }

    /// Every core repeats a calculation whose answer is known. One wrong answer is a failure.
    static func processor(seconds: Double) -> Report.Diagnostic {
        func work() -> [UInt8] { var h = Data("BBTECH DIAG".utf8); for _ in 0..<2000 { h = Data(SHA256.hash(data: h)) }; return Array(h) }
        let started = Date(), expected = work(), end = started.addingTimeInterval(seconds), threads = ProcessInfo.processInfo.activeProcessorCount, lock = NSLock()
        var rounds = 0, errors = 0
        DispatchQueue.concurrentPerform(iterations: threads) { _ in
            var n = 0, bad = 0
            while Date() < end { if work() != expected { bad += 1 }; n += 1 }
            lock.lock(); rounds += n; errors += bad; lock.unlock()
        }
        return .init(id: "Cpu", result: errors == 0 && rounds > 0 ? "PASS" : "FAIL", started: started, detail: errors == 0 ? "\(threads) threads for \(Int(seconds)) s, every calculation correct." : "\(errors) wrong calculation(s).", measurements: ["threads": .int(threads), "rounds": .int(rounds), "errors": .int(errors)])
    }

    /// Writes and verifies four patterns in up to 2 GB of memory. Not a complete memory test, and says so.
    static func memory() -> Report.Diagnostic {
        let started = Date(), bytes = min(2 << 30, Int(ProcessInfo.processInfo.physicalMemory / 8)), words = bytes / 8
        guard let raw = mmap(nil, bytes, PROT_READ | PROT_WRITE, MAP_ANON | MAP_PRIVATE, -1, 0), raw != MAP_FAILED else { return .init(id: "Memory", result: "NOT AVAILABLE", started: started, detail: "Not enough free memory for the check.", measurements: [:]) }
        defer { munmap(raw, bytes) }
        let p = raw.bindMemory(to: UInt64.self, capacity: words), threads = max(1, ProcessInfo.processInfo.activeProcessorCount), part = words / threads, lock = NSLock()
        var errors = 0
        for seed: UInt64 in [0, .max, 0xAAAA_AAAA_AAAA_AAAA, 0x9E37_79B9_7F4A_7C15] {
            let mixed = seed == 0x9E37_79B9_7F4A_7C15 // the last pattern is different in every word, so wrong addresses are found too
            DispatchQueue.concurrentPerform(iterations: threads) { t in for i in (t * part)..<((t + 1) * part) { p[i] = mixed ? seed &* UInt64(i + 1) : seed } }
            DispatchQueue.concurrentPerform(iterations: threads) { t in
                var bad = 0; for i in (t * part)..<((t + 1) * part) where p[i] != (mixed ? seed &* UInt64(i + 1) : seed) { bad += 1 }
                if bad > 0 { lock.lock(); errors += bad; lock.unlock() }
            }
        }
        let mb = (part * threads * 8) >> 20
        guard mb > 0 else { return .init(id: "Memory", result: "NOT AVAILABLE", started: started, detail: "Not enough free memory for the check.", measurements: [:]) }
        return .init(id: "Memory", result: errors == 0 ? "PASS" : "FAIL", started: started, detail: errors == 0 ? "\(mb) MB written and verified. Not a complete memory test." : "\(errors) word(s) came back different.", measurements: ["tested_mb": .int(mb), "errors": .int(errors)])
    }

    /// Writes 512 MB past the cache, reads it back, compares, and removes the file.
    static func storage() -> Report.Diagnostic {
        let started = Date(), block = 8 << 20, count = 64
        func none(_ s: String) -> Report.Diagnostic { .init(id: "StoragePerformance", result: "NOT AVAILABLE", started: started, detail: s, measurements: [:]) }
        let dir = FileManager.default.temporaryDirectory, free = (try? dir.resourceValues(forKeys: [.volumeAvailableCapacityKey]))?.volumeAvailableCapacity ?? 0
        guard free > 5 << 30 else { return none("Less than 5 GB free: the speed was not measured.") }
        let path = dir.appendingPathComponent("bbtech-diag-\(UUID().uuidString)").path, fd = open(path, O_RDWR | O_CREAT | O_EXCL, 0o600)
        guard fd >= 0 else { return none("No temporary file could be created.") }
        unlink(path) // the space is given back even if the agent is closed now
        defer { close(fd) }
        _ = fcntl(fd, F_NOCACHE, 1)
        var buffer: UnsafeMutableRawPointer?; guard posix_memalign(&buffer, 16384, block) == 0, let b = buffer else { return none("Not enough free memory for the check.") }
        defer { free_(b) }
        arc4random_buf(b, block)
        var wrote = SHA256(), read = SHA256()
        var t = Date(), writing = 0.0, reading = 0.0
        for n in 0..<count {
            b.storeBytes(of: UInt64(n), as: UInt64.self); wrote.update(bufferPointer: .init(start: b, count: block))
            t = Date(); guard pwrite(fd, b, block, off_t(n * block)) == block else { return none("The temporary file could not be written completely.") }; writing += Date().timeIntervalSince(t)
        }
        t = Date(); _ = fcntl(fd, F_FULLFSYNC); writing += Date().timeIntervalSince(t)
        for n in 0..<count {
            t = Date(); guard pread(fd, b, block, off_t(n * block)) == block else { return .init(id: "StoragePerformance", result: "FAIL", started: started, detail: "The drive could not read back what was written.", measurements: [:]) }; reading += Date().timeIntervalSince(t)
            read.update(bufferPointer: .init(start: b, count: block))
        }
        let same = Array(wrote.finalize()) == Array(read.finalize()), mb = Double(count * block) / 1e6, w = Int(mb / max(writing, 0.001)), r = Int(mb / max(reading, 0.001))
        return .init(id: "StoragePerformance", result: same ? "PASS" : "FAIL", started: started, detail: same ? "Write \(w) MB/s, read \(r) MB/s, contents verified." : "The data read back is not the data written.", measurements: ["write_mb_s": .int(w), "read_mb_s": .int(r), "tested_mb": .int(Int(mb))])
    }
    private static func free_(_ p: UnsafeMutableRawPointer) { Foundation.free(p) }
}
