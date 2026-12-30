import Foundation

public let agentVersion = "1.0.0"

/// The report "bbtech.diag-agent/1" (diag/web/src/lib/core/report.ts). A value the Mac does not expose stays nil and is
/// left out of the JSON; it is never guessed. Property names become snake_case.
public struct Report: Codable {
    public var format = "bbtech.diag-agent/1"
    public var agent: AgentInfo
    public var collectedAt: String
    public var system = System()
    public var cpu = Cpu()
    public var memory = Memory()
    public var storage: [Drive] = []
    public var battery: Battery?
    public var gpus: [Gpu] = []
    public var displays: [Display] = []
    public var peripherals = Peripherals()
    public var security = Security()
    public var thermal = Thermal()
    public var diagnostics: [Diagnostic] = []
    public var issues: [Issue] = []

    public init(arch: String, translated: Bool, at: Date = Date()) {
        agent = AgentInfo(version: agentVersion, platform: "macos", arch: arch, translated: translated)
        collectedAt = isoTime(at)
    }

    public struct AgentInfo: Codable { public var version, platform, arch: String; public var translated: Bool }
    public struct System: Codable {
        public var manufacturer, modelName, marketingName, modelIdentifier, modelNumber, serialNumber, systemUuid, boardSerial, boardId: String?
        public var chassis = "unknown"
        public var osName, osVersion, osBuild, firmwareVersion, computerName: String?
        public var virtualMachine = false
    }
    public struct Cpu: Codable { public var name, vendor, architecture: String?; public var cores, performanceCores, efficiencyCores, threads, maxClockMhz: Int? }
    public struct Memory: Codable {
        public var totalBytes: Int?; public var type, manufacturer: String?; public var totalSlots: Int?; public var upgradeable: Bool?; public var modules: [Module] = []
        public struct Module: Codable { public var slot: String?; public var capacityBytes, speedMhz: Int?; public var type, manufacturer, partNumber: String?; public init() {} }
    }
    public struct Drive: Codable {
        public var model, serialNumber, firmwareVersion: String?; public var capacityBytes, freeBytes: Int?; public var mediaType, busType: String?
        public var isExternal = false; public var isSystemDisk: Bool?; public var deviceId, smartStatus, healthSource: String?; public var rawHealth: [String: String] = [:]
        public init() {}
    }
    public struct Battery: Codable {
        public var present: Bool; public var name, manufacturer, serialNumber: String?
        public var designCapacityMah, fullChargeCapacityMah, currentCapacityMah, voltageMv, chargePercent, cycleCount: Int?
        public var isCharging, externalConnected, fullyCharged: Bool?; public var condition: String?; public var maximumCapacityPercent: Int?; public var temperatureC: Double?
        public var adapterWatts: Int?; public var adapterName: String?
        public init(present: Bool) { self.present = present }
    }
    public struct Gpu: Codable { public var name, vendor: String?; public var cores, vramBytes: Int?; public init() {} }
    public struct Display: Codable { public var name: String?; public var builtin: Bool; public var widthPx, heightPx: Int?; public var refreshHz, sizeInches: Double?; public init(builtin: Bool) { self.builtin = builtin } }
    public struct Device: Codable, Hashable { public var name: String; public var builtin: Bool?; public init(name: String, builtin: Bool?) { self.name = name; self.builtin = builtin } }
    public struct Pointer: Codable, Hashable { public var name: String; public var builtin: Bool?; public var kind: String; public init(name: String, builtin: Bool?, kind: String) { self.name = name; self.builtin = builtin; self.kind = kind } }
    public struct Usb: Codable { public var name: String; public var vendor, speed: String?; public init(name: String, vendor: String?, speed: String?) { self.name = name; self.vendor = vendor; self.speed = speed } }
    public struct Radio: Codable { public var present: Bool; public var name: String?; public var powered: Bool?; public init(present: Bool, name: String? = nil, powered: Bool? = nil) { self.present = present; self.name = name; self.powered = powered } }
    public struct Peripherals: Codable {
        public var cameras: [Device] = [], microphones: [Device] = [], speakers: [Device] = [], keyboards: [Device] = [], pointingDevices: [Pointer] = [], usbDevices: [Usb] = []
        public var wifi, bluetooth: Radio?; public var ethernet: [String] = []; public var touchId: Bool?; public var thunderboltPorts: Int?
    }
    public struct Security: Codable { public var secureBoot: String?; public var filevault, activationLock, sip: Bool? }
    public struct Thermal: Codable { public var state: String?; public var cpuSpeedLimitPercent: Int?; public init() {} }
    public struct Issue: Codable { public var field, status, reason: String; public init(_ field: String, _ status: String, _ reason: String) { self.field = field; self.status = status; self.reason = reason } }
    public struct Diagnostic: Codable {
        public var id, result, startedAt: String; public var durationMs: Int; public var detail: String; public var measurements: [String: Measurement]
        public init(id: String, result: String, started: Date, detail: String, measurements: [String: Measurement]) {
            self.id = id; self.result = result; startedAt = isoTime(started); durationMs = max(0, Int(Date().timeIntervalSince(started) * 1000)); self.detail = detail; self.measurements = measurements
        }
    }
    public enum Measurement: Codable, ExpressibleByIntegerLiteral, ExpressibleByStringLiteral {
        case int(Int), text(String)
        public init(integerLiteral v: Int) { self = .int(v) }
        public init(stringLiteral v: String) { self = .text(v) }
        public func encode(to e: Encoder) throws { var c = e.singleValueContainer(); switch self { case .int(let v): try c.encode(v); case .text(let v): try c.encode(v) } }
        public init(from d: Decoder) throws { let c = try d.singleValueContainer(); if let v = try? c.decode(Int.self) { self = .int(v) } else { self = .text(try c.decode(String.self)) } }
    }

    public func json(pretty: Bool = false) throws -> Data {
        let e = JSONEncoder()
        e.keyEncodingStrategy = .convertToSnakeCase
        e.outputFormatting = pretty ? [.sortedKeys, .prettyPrinted, .withoutEscapingSlashes] : [.sortedKeys, .withoutEscapingSlashes]
        return try e.encode(self)
    }
}

public func isoTime(_ d: Date) -> String { ISO8601DateFormatter().string(from: d) }
