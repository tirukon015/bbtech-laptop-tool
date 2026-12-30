import AgentCore
import AppKit
import AVFoundation
import CoreAudio
import CoreWLAN
import CSmart
import Foundation
import IOKit
import IOKit.pwr_mgt
import LocalAuthentication
import Metal
import SystemConfiguration

/// Reads what this Mac is made of. Everything here is read-only and needs no administrator rights.
/// A value that cannot be read stays empty and is listed in `issues` with the reason.
struct Collector {
    private var r: Report
    private let sp: [String: [[String: Any]]]

    static func collect() -> Report {
        let arm = Sysctl.int("hw.optional.arm64") == 1
        var c = Collector(r: Report(arch: arm ? "arm64" : "x86_64", translated: Sysctl.int("sysctl.proc_translated") == 1),
                          sp: Tool.profiler(["SPHardwareDataType", "SPMemoryDataType", "SPDisplaysDataType", "SPPowerDataType", "SPBluetoothDataType", "SPiBridgeDataType"]))
        c.system(arm); c.processor(arm); c.memory(); c.storage(); c.battery(); c.graphics(); c.peripherals(); c.security()
        c.r.thermal = Diagnostics.thermal()
        return c.r
    }

    private mutating func missing(_ field: String, _ value: Any?, _ reason: String, _ status: String = "UNAVAILABLE") { if value == nil { r.issues.append(.init(field, status, reason)) } }

    private mutating func system(_ arm: Bool) {
        let hw = sp["SPHardwareDataType"]?.first ?? [:]
        Registry.forEach("IOPlatformExpertDevice") { e in
            r.system.serialNumber = Registry.text(Registry.property(e, "IOPlatformSerialNumber"))
            r.system.systemUuid = Registry.text(Registry.property(e, "IOPlatformUUID"))
            r.system.manufacturer = Registry.text(Registry.property(e, "manufacturer"))
            r.system.boardId = Registry.text(Registry.property(e, "board-id"))
            r.system.modelNumber = Registry.text(Registry.property(e, "model-number"))
        }
        r.system.manufacturer = r.system.manufacturer ?? "Apple Inc."
        r.system.modelIdentifier = Sysctl.text("hw.model")
        r.system.marketingName = Registry.atPath("IODeviceTree:/product", "product-name")
        r.system.modelName = hw["machine_name"] as? String ?? Parse.modelName(r.system.marketingName)
        r.system.chassis = [r.system.modelName, r.system.marketingName, r.system.modelIdentifier].lazy.map(Parse.chassis).first { $0 != "unknown" } ?? "unknown"
        r.system.osName = "macOS"
        let v = ProcessInfo.processInfo.operatingSystemVersion
        r.system.osVersion = "\(v.majorVersion).\(v.minorVersion)" + (v.patchVersion > 0 ? ".\(v.patchVersion)" : "")
        r.system.osBuild = Sysctl.text("kern.osversion")
        r.system.firmwareVersion = hw["boot_rom_version"] as? String
        r.system.computerName = Host.current().localizedName
        r.system.virtualMachine = Sysctl.int("kern.hv_vmm_present") == 1
        missing("serial_number", r.system.serialNumber, "The Mac did not report a serial number. A replaced logic board may have none.")
        missing("system_uuid", r.system.systemUuid, "The Mac did not report a hardware UUID.")
        missing("board_serial", r.system.boardSerial, "macOS does not give the logic board's own serial number to apps.", "UNSUPPORTED")
        missing("marketing_name", r.system.marketingName, "This Mac does not store its full product name.", "UNSUPPORTED")
        switch hw["activation_lock_status"] as? String { case "activation_lock_enabled"?: r.security.activationLock = true; case "activation_lock_disabled"?: r.security.activationLock = false; default: break }
    }

    private mutating func processor(_ arm: Bool) {
        r.cpu.name = Sysctl.text("machdep.cpu.brand_string"); r.cpu.architecture = arm ? "arm64" : "x86_64"
        r.cpu.vendor = arm ? "Apple" : Sysctl.text("machdep.cpu.vendor").map { $0 == "GenuineIntel" ? "Intel" : $0 }
        r.cpu.cores = Sysctl.int("hw.physicalcpu"); r.cpu.threads = Sysctl.int("hw.logicalcpu")
        if arm { r.cpu.performanceCores = Sysctl.int("hw.perflevel0.physicalcpu"); r.cpu.efficiencyCores = Sysctl.int("hw.perflevel1.physicalcpu") }
        r.cpu.maxClockMhz = Sysctl.int("hw.cpufrequency_max").flatMap { $0 > 0 ? $0 / 1_000_000 : nil }
        missing("max_clock_mhz", r.cpu.maxClockMhz, "This Mac does not report the processor's clock speed.", "UNSUPPORTED")
    }

    private mutating func memory() {
        r.memory.totalBytes = Sysctl.int("hw.memsize")
        for bank in sp["SPMemoryDataType"] ?? [] {
            if let t = Parse.known(bank["dimm_type"] as? String) { r.memory.type = t }
            if let m = Parse.known(bank["dimm_manufacturer"] as? String) { r.memory.manufacturer = m }
            if let u = bank["is_memory_upgradeable"] as? String { r.memory.upgradeable = u == "Yes" }
            guard let slots = bank["_items"] as? [[String: Any]] else { continue }
            r.memory.totalSlots = (r.memory.totalSlots ?? 0) + slots.count
            for s in slots {
                guard let size = Parse.bytes(s["dimm_size"] as? String) else { continue } // an empty slot
                var m = Report.Memory.Module(); m.slot = s["_name"] as? String; m.capacityBytes = size; m.speedMhz = Parse.leadingInt(s["dimm_speed"] as? String); m.type = Parse.known(s["dimm_type"] as? String)
                m.manufacturer = Parse.known(s["dimm_manufacturer"] as? String); m.partNumber = Parse.known(s["dimm_part_number"] as? String); r.memory.modules.append(m)
            }
        }
        if r.cpu.architecture == "arm64" { r.memory.upgradeable = false } // part of the chip package
        if r.memory.type == nil { r.memory.type = r.memory.modules.first?.type }
    }

    private mutating func storage() {
        var root = statfs(), system: String?
        if statfs("/", &root) == 0 {
            let source = withUnsafePointer(to: &root.f_mntfromname) { $0.withMemoryRebound(to: CChar.self, capacity: Int(MAXPATHLEN)) { String(cString: $0) } }
            let volume = IOServiceGetMatchingService(0, IOBSDNameMatching(0, 0, source.replacingOccurrences(of: "/dev/", with: "")))
            if volume != 0 {
                // An APFS volume lives in a container on a partition of the physical drive.
                system = Registry.climb(volume) { e in Registry.property(e, "Whole") as? Bool == true && IOObjectConformsTo(e, "AppleAPFSMedia") == 0 ? Registry.text(Registry.property(e, "BSD Name")) : nil }
                IOObjectRelease(volume)
            }
        }
        Registry.forEach("IOMedia") { e in
            guard Registry.property(e, "Whole") as? Bool == true, IOObjectConformsTo(e, "AppleAPFSMedia") == 0, let bsd = Registry.text(Registry.property(e, "BSD Name")) else { return }
            let proto = Registry.inherited(e, "Protocol Characteristics") as? [String: Any] ?? [:], dev = Registry.inherited(e, "Device Characteristics") as? [String: Any] ?? [:]
            let bus = proto["Physical Interconnect"] as? String, model = Registry.text(dev["Product Name"]), size = (Registry.property(e, "Size") as? NSNumber)?.intValue ?? 0
            if bus == "Virtual Interface" && !r.system.virtualMachine || model == "Disk Image" || size == 0 { return } // disk images and empty card readers
            var d = Report.Drive()
            d.model = model; d.serialNumber = Registry.text(dev["Serial Number"]); d.firmwareVersion = Registry.text(dev["Product Revision Level"]); d.capacityBytes = size; d.busType = bus; d.deviceId = bsd
            d.mediaType = ["Solid State": "SSD", "Rotational": "HDD"][dev["Medium Type"] as? String ?? ""] ?? (bus == "Apple Fabric" ? "SSD" : nil)
            d.isExternal = (proto["Physical Interconnect Location"] as? String).map { $0 == "External" } ?? (Registry.property(e, "Removable") as? Bool ?? false)
            if let s = system { d.isSystemDisk = s == bsd }
            if d.isSystemDisk == true { d.freeBytes = (try? URL(fileURLWithPath: "/").resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey]))?.volumeAvailableCapacityForImportantUsage.map(Int.init) }
            if let p = Tool.run("/usr/sbin/diskutil", ["info", "-plist", bsd]), let j = try? PropertyListSerialization.propertyList(from: p, format: nil) as? [String: Any] { d.smartStatus = j["SMARTStatus"] as? String }
            health(of: e, into: &d)
            if d.rawHealth.isEmpty { r.issues.append(.init("storage_health (\(bsd))", "UNSUPPORTED", "The drive gave no detailed health values.")) }
            r.storage.append(d)
        }
        if system == nil { r.issues.append(.init("system_disk", "ERROR", "The drive macOS started from could not be determined.")) }
        if r.storage.isEmpty { r.issues.append(.init("storage", "ERROR", "No drive was reported.")) }
    }

    private func health(of media: io_registry_entry_t, into d: inout Report.Drive) {
        var log = [UInt8](repeating: 0, count: 512)
        let found: ([String: String], String)? = Registry.climb(media) { e in
            if Registry.property(e, "NVMe SMART Capable") as? Bool == true, bb_nvme_smart(e, &log) == 0, let v = Parse.nvme(log) { return (v, "NVMe SMART log") }
            if Registry.property(e, "SMART Capable") as? Bool == true, bb_ata_smart(e, &log) == 0, let v = Parse.ata(log) { return (v, "ATA SMART") }
            return nil
        }
        if let f = found { d.rawHealth = f.0; d.healthSource = f.1 } else if d.smartStatus != nil { d.healthSource = "macOS SMART status" }
    }

    private mutating func battery() {
        var b: Report.Battery?
        Registry.forEach("AppleSmartBattery") { e in
            let p = Registry.all(e); func int(_ k: String) -> Int? { (p[k] as? NSNumber)?.intValue }; func bool(_ k: String) -> Bool? { p[k] as? Bool }
            var x = Report.Battery(present: bool("BatteryInstalled") ?? (int("DesignCapacity") ?? 0 > 0))
            if x.present {
                x.name = Registry.text(p["DeviceName"]); x.manufacturer = Registry.text(p["Manufacturer"]); x.serialNumber = Registry.text(p["Serial"]) ?? Registry.text(p["BatterySerialNumber"])
                x.designCapacityMah = int("DesignCapacity")
                // On Apple silicon "MaxCapacity" is 100 (percent); the measured charge is in the raw value.
                x.fullChargeCapacityMah = int("AppleRawMaxCapacity") ?? int("MaxCapacity").flatMap { $0 > 100 ? $0 : nil }
                x.currentCapacityMah = int("AppleRawCurrentCapacity") ?? int("CurrentCapacity").flatMap { (int("MaxCapacity") ?? 0) > 100 ? $0 : nil }
                if let now = int("CurrentCapacity"), let max = int("MaxCapacity"), max > 0 { x.chargePercent = min(100, Int((Double(now) / Double(max) * 100).rounded())) }
                x.voltageMv = int("Voltage"); x.cycleCount = int("CycleCount"); x.temperatureC = int("Temperature").flatMap { (1...10_000).contains($0) ? Double($0) / 100 : nil }
            }
            x.isCharging = bool("IsCharging"); x.externalConnected = bool("ExternalConnected"); x.fullyCharged = bool("FullyCharged")
            if x.externalConnected == true, let a = p["AdapterDetails"] as? [String: Any] { x.adapterWatts = (a["Watts"] as? NSNumber)?.intValue; x.adapterName = Registry.text(a["Name"]) ?? Registry.text(a["Description"]) }
            b = x
        }
        for item in sp["SPPowerDataType"] ?? [] { if let h = item["sppower_battery_health_info"] as? [String: Any] { b?.condition = (h["sppower_battery_health"] as? String).map { $0 == "Good" ? "Normal" : $0 }; b?.maximumCapacityPercent = Parse.leadingInt(h["sppower_battery_health_maximum_capacity"] as? String) } }
        r.battery = b
        if r.system.chassis == "laptop" {
            if b?.present != true { r.issues.append(.init("battery", "ERROR", "No battery was reported by this laptop.")) }
            else { missing("battery_health", b?.fullChargeCapacityMah, "The battery did not report its full charge capacity.") }
        }
    }

    private mutating func graphics() {
        for g in sp["SPDisplaysDataType"] ?? [] {
            var x = Report.Gpu(); x.name = g["sppci_model"] as? String ?? g["_name"] as? String; x.cores = Parse.leadingInt(g["sppci_cores"] as? String)
            x.vendor = (g["spdisplays_vendor"] as? String).map { $0.replacingOccurrences(of: "sppci_vendor_", with: "").components(separatedBy: " (")[0] }
            x.vramBytes = Parse.bytes(g["spdisplays_vram"] as? String); r.gpus.append(x)
        }
        if r.gpus.isEmpty { r.gpus = MTLCopyAllDevices().map { var x = Report.Gpu(); x.name = $0.name; return x } }
        let ids = NSScreen.screens.compactMap { s in (s.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber).map { ($0.uint32Value, s.localizedName) } }
        for (id, name) in ids {
            var x = Report.Display(builtin: CGDisplayIsBuiltin(id) != 0); x.name = name
            let modes = CGDisplayCopyAllDisplayModes(id, [kCGDisplayShowDuplicateLowResolutionModes: true] as CFDictionary) as? [CGDisplayMode] ?? []
            // The panel's own resolution, not the scaled one in use.
            let native = modes.filter { $0.ioFlags & 0x0200_0000 != 0 }.max { $0.pixelWidth < $1.pixelWidth } ?? CGDisplayCopyDisplayMode(id)
            x.widthPx = native?.pixelWidth; x.heightPx = native?.pixelHeight
            x.refreshHz = CGDisplayCopyDisplayMode(id).flatMap { $0.refreshRate > 0 ? $0.refreshRate : nil }
            let mm = CGDisplayScreenSize(id); if mm.width > 0 { x.sizeInches = ((mm.width * mm.width + mm.height * mm.height).squareRoot() / 25.4 * 10).rounded() / 10 }
            r.displays.append(x)
        }
    }

    private mutating func peripherals() {
        var types: [AVCaptureDevice.DeviceType] = [.builtInWideAngleCamera]
        if #available(macOS 14, *) { types.append(.external) } else { types.append(.externalUnknown) }
        // Listing cameras does not open them and needs no permission.
        r.peripherals.cameras = AVCaptureDevice.DiscoverySession(deviceTypes: types, mediaType: .video, position: .unspecified).devices.map { .init(name: $0.localizedName, builtin: $0.deviceType == .builtInWideAngleCamera) }
        (r.peripherals.microphones, r.peripherals.speakers) = Audio.devices()
        var keyboards: [Report.Device] = [], pointers: [Report.Pointer] = []
        Registry.forEach("IOHIDDevice") { e in
            guard (Registry.property(e, "PrimaryUsagePage") as? NSNumber)?.intValue == 1, let name = Registry.text(Registry.property(e, "Product")) else { return }
            let builtin = Registry.property(e, "Built-In") as? Bool ?? name.contains("Internal")
            switch (Registry.property(e, "PrimaryUsage") as? NSNumber)?.intValue {
            case 6?: keyboards.append(.init(name: name, builtin: builtin))
            case 2?: pointers.append(.init(name: name, builtin: builtin, kind: name.localizedCaseInsensitiveContains("trackpad") ? "trackpad" : name.localizedCaseInsensitiveContains("mouse") ? "mouse" : "unknown"))
            default: break
            }
        }
        var seen = Set<String>(); r.peripherals.keyboards = keyboards.filter { seen.insert($0.name).inserted }; seen = []; r.peripherals.pointingDevices = pointers.filter { seen.insert($0.name).inserted }
        let speeds = [0: "1.5 Mb/s", 1: "12 Mb/s", 2: "480 Mb/s", 3: "5 Gb/s", 4: "10 Gb/s", 5: "20 Gb/s"]
        Registry.forEach("IOUSBHostDevice") { e in
            guard let name = Registry.text(Registry.property(e, "USB Product Name")), r.peripherals.usbDevices.count < 100 else { return }
            r.peripherals.usbDevices.append(.init(name: name, vendor: Registry.text(Registry.property(e, "USB Vendor Name")), speed: (Registry.property(e, "Device Speed") as? NSNumber).flatMap { speeds[$0.intValue] }))
        }
        let wifi = CWWiFiClient.shared().interface()
        r.peripherals.wifi = .init(present: wifi != nil, name: wifi.map { "Wi-Fi (\($0.interfaceName ?? "en"))" }, powered: wifi?.powerOn())
        if let c = sp["SPBluetoothDataType"]?.first?["controller_properties"] as? [String: Any] {
            r.peripherals.bluetooth = .init(present: true, name: (c["controller_chipset"] as? String)?.replacingOccurrences(of: "_", with: ""), powered: (c["controller_state"] as? String).map { $0 == "attrib_on" })
        } else {
            var found = false; Registry.forEach("IOBluetoothHCIController") { _ in found = true }
            if found { r.peripherals.bluetooth = .init(present: true) } else if sp["SPBluetoothDataType"] != nil { r.peripherals.bluetooth = .init(present: false) } else { r.issues.append(.init("bluetooth", "ERROR", "The Bluetooth controller could not be read.")) }
        }
        for i in SCNetworkInterfaceCopyAll() as? [SCNetworkInterface] ?? [] where SCNetworkInterfaceGetInterfaceType(i) == kSCNetworkInterfaceTypeEthernet {
            if let n = SCNetworkInterfaceGetLocalizedDisplayName(i) as String?, !n.contains("Thunderbolt") { r.peripherals.ethernet.append(n) }
        }
        let la = LAContext(); var why: NSError?; _ = la.canEvaluatePolicy(.deviceOwnerAuthenticationWithBiometrics, error: &why)
        r.peripherals.touchId = la.biometryType == .touchID && why?.code != LAError.biometryNotAvailable.rawValue
        var ports = 0; Registry.forEach("IOThunderboltPort") { e in if Registry.property(e, "Description") as? String == "Thunderbolt Port" { ports += 1 } }
        if ports > 0 { r.peripherals.thunderboltPorts = ports }
    }

    private mutating func security() {
        r.security.secureBoot = sp["SPiBridgeDataType"]?.compactMap { $0["ibridge_secure_boot"] as? String }.first
        let vault = Tool.text("/usr/bin/fdesetup", ["status"]) ?? ""; r.security.filevault = vault.contains("FileVault is On") ? true : vault.contains("FileVault is Off") ? false : nil
        let sip = Tool.text("/usr/bin/csrutil", ["status"]) ?? ""; r.security.sip = sip.contains("status: enabled") ? true : sip.contains("status: disabled") ? false : nil
        missing("activation_lock", r.security.activationLock, "This Mac does not report Activation Lock. Check it with the serial number at Apple.")
        missing("secure_boot", r.security.secureBoot, "This Mac has no T2 or Apple chip that reports startup security.", "UNSUPPORTED")
        missing("filevault", r.security.filevault, "The FileVault status could not be read.")
    }
}

enum Audio {
    private static func address(_ s: AudioObjectPropertySelector, _ scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal) -> AudioObjectPropertyAddress { .init(mSelector: s, mScope: scope, mElement: 0) }
    private static func has(_ id: AudioObjectID, _ scope: AudioObjectPropertyScope) -> Bool {
        var a = address(kAudioDevicePropertyStreams, scope), size: UInt32 = 0
        return AudioObjectGetPropertyDataSize(id, &a, 0, nil, &size) == noErr && size > 0
    }
    /// Microphones and speakers as macOS lists them. Nothing is opened or recorded.
    static func devices() -> ([Report.Device], [Report.Device]) {
        var a = address(kAudioHardwarePropertyDevices), size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(AudioObjectID(kAudioObjectSystemObject), &a, 0, nil, &size) == noErr, size > 0 else { return ([], []) }
        var ids = [AudioObjectID](repeating: 0, count: Int(size) / MemoryLayout<AudioObjectID>.size)
        guard AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &a, 0, nil, &size, &ids) == noErr else { return ([], []) }
        var mics: [Report.Device] = [], speakers: [Report.Device] = []
        for id in ids {
            var n = address(kAudioObjectPropertyName), ns = UInt32(MemoryLayout<Unmanaged<CFString>?>.size), name: Unmanaged<CFString>?
            guard AudioObjectGetPropertyData(id, &n, 0, nil, &ns, &name) == noErr, let text = name?.takeRetainedValue() as String? else { continue }
            var t = address(kAudioDevicePropertyTransportType), ts: UInt32 = 4, transport: UInt32 = 0; AudioObjectGetPropertyData(id, &t, 0, nil, &ts, &transport)
            if transport == kAudioDeviceTransportTypeAggregate || transport == kAudioDeviceTransportTypeVirtual { continue }
            let device = Report.Device(name: text, builtin: transport == kAudioDeviceTransportTypeBuiltIn)
            if has(id, kAudioObjectPropertyScopeInput) { mics.append(device) }
            if has(id, kAudioObjectPropertyScopeOutput) { speakers.append(device) }
        }
        return (mics, speakers)
    }
}
