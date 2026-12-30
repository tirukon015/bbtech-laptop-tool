import Foundation

/// Turns raw drive logs and names into report values. Pure functions, covered by AgentCoreTests.
public enum Parse {
    static func le(_ b: [UInt8], _ at: Int, _ n: Int) -> UInt64 { (0..<n).reduce(0) { $0 | UInt64(b[at + $1]) << (8 * UInt64($1)) } }

    /// NVMe SMART/Health Information log (NVMe Base Specification, log page 02h).
    public static func nvme(_ b: [UInt8]) -> [String: String]? {
        guard b.count >= 512, b[1] != 0 || b[2] != 0 else { return nil } // a real drive always reports its temperature
        return [
            "critical_warning": "\(b[0])", "composite_temperature_k": "\(le(b, 1, 2))", "available_spare_percent": "\(b[3])", "available_spare_threshold_percent": "\(b[4])", "percentage_used": "\(b[5])",
            "data_units_read": "\(le(b, 32, 8))", "data_units_written": "\(le(b, 48, 8))", "power_cycles": "\(le(b, 112, 8))", "power_on_hours": "\(le(b, 128, 8))", "unsafe_shutdowns": "\(le(b, 144, 8))",
            "media_and_data_integrity_errors": "\(le(b, 160, 8))",
        ]
    }

    /// ATA SMART attribute table: 30 entries of 12 bytes from byte 2.
    public static func ata(_ b: [UInt8]) -> [String: String]? {
        guard b.count >= 512 else { return nil }
        var raw: [UInt8: UInt64] = [:]
        for n in 0..<30 { let at = 2 + n * 12; if b[at] != 0 { raw[b[at]] = le(b, at + 5, 6) } }
        var out: [String: String] = [:]
        if let v = raw[5] { out["reallocated_sector_count"] = "\(v)" }
        if let v = raw[197] { out["current_pending_sector_count"] = "\(v)" }
        if let v = raw[198] { out["offline_uncorrectable_sector_count"] = "\(v)" }
        // Some makers put minimum and maximum into the upper bytes.
        if let v = raw[194] ?? raw[190], (1...110).contains(v & 0xFF) { out["temperature_c"] = "\(v & 0xFF)" }
        if let v = raw[9], v & 0xFFFF_FFFF < 200_000 { out["power_on_hours"] = "\(v & 0xFFFF_FFFF)" }
        return out.isEmpty ? nil : out
    }

    /// "MacBook Pro (13-inch, M1, 2020)" is a MacBook Pro.
    public static func modelName(_ marketing: String?) -> String? {
        guard let m = marketing?.trimmingCharacters(in: .whitespaces), !m.isEmpty else { return nil }
        return m.components(separatedBy: " (").first
    }
    public static func chassis(_ name: String?) -> String {
        let n = (name ?? "").replacingOccurrences(of: " ", with: "").lowercased()
        return n.contains("macbook") ? "laptop" : n.contains("imac") ? "all_in_one" : n.contains("macmini") || n.contains("macstudio") || n.contains("macpro") ? "desktop" : "unknown"
    }
    /// macOS writes "unknown" for a value it does not know. That is a missing value, not a type or a maker.
    public static func known(_ s: String?) -> String? { s.flatMap { ["", "unknown", "empty", "n/a"].contains($0.trimmingCharacters(in: .whitespaces).lowercased()) ? nil : $0 } }
    /// "8 GB", "1536 MB"
    public static func bytes(_ s: String?) -> Int? {
        let p = (s ?? "").split(separator: " ")
        guard p.count == 2, let v = Double(p[0]), let u = ["MB": 1 << 20, "GB": 1 << 30, "TB": 1 << 40][String(p[1])] else { return nil }
        return Int(v * Double(u))
    }
    public static func leadingInt(_ s: String?) -> Int? { Int((s ?? "").prefix { $0.isNumber }) }
}
