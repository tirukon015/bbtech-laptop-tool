using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BBTech.Core.Models;
using BBTech.Core.Parsing;
using BBTech.Core.Storage;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.Detect
{
    /// <summary>
    /// Thread-safe in-memory cache for stable hardware specifications that do not change during an application session
    /// (e.g. CPU, RAM, Serial Number, UUID, Board Serial, Model, Manufacturer).
    /// Dynamic hardware (Battery, Storage drives, SSD Health) is re-scanned when requested.
    /// </summary>
    public static class HardwareCache
    {
        private static readonly object _sync = new object();
        private static CachedHardware _cached;

        public sealed class CachedHardware
        {
            public SystemDetails System { get; set; }
            public string Brand { get; set; }
            public string Model { get; set; }
            public string ModelNumber { get; set; }
            public string Cpu { get; set; }
            public string Generation { get; set; }
            public CpuDetails CpuDetails { get; set; }
            public MemoryDetails Memory { get; set; }
            public string Ram { get; set; }
            public List<GpuDetails> Gpus { get; set; }
            public DisplayDetails Display { get; set; }
            public PeripheralDetails Peripherals { get; set; }
            public FirmwareDetails Firmware { get; set; }
        }

        public static CachedHardware Get() { lock (_sync) return _cached; }
        public static void Set(CachedHardware val) { lock (_sync) _cached = val; }
        public static void Clear() { lock (_sync) _cached = null; }
    }

    /// <summary>
    /// DETECT orchestration. Each step is isolated: a failure in one step is logged,
    /// turned into a friendly warning, and the field is left as "Unknown".
    /// Concurrent queries and session caching ensure high speed and non-blocking UI.
    /// </summary>
    public static class HardwareDetector
    {
        public static async Task<DetectionResult> DetectAsync(IProgress<string> progress, bool forceRefresh = false)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = new DetectionResult { ToolVersion = AppPaths.Version, DetectedAt = DateTime.Now };
            AppLog.Info("Detection started" + (forceRefresh ? " (force refresh)" : ""));
            progress?.Report("Scanning hardware specifications...");

            var cached = !forceRefresh ? HardwareCache.Get() : null;
            if (cached != null)
            {
                ApplyCached(r, cached);
                progress?.Report("Refreshing battery and storage...");

                var tFastStorage = Task.Run(() =>
                {
                    var ssw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        StorageProvider.Fill(r);
                        ssw.Stop();
                        AppLog.Info(string.Format("[Timing] Storage completed in {0} ms", ssw.ElapsedMilliseconds));
                    }
                    catch (Exception ex)
                    {
                        ssw.Stop();
                        AppLog.Error("Storage detection failed", ex);
                        r.AddWarning("Storage information unavailable.");
                    }
                });

                var tFastBattery = Task.Run(() =>
                {
                    var bsw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        BatteryProvider.Fill(r);
                        bsw.Stop();
                        AppLog.Info(string.Format("[Timing] Battery completed in {0} ms", bsw.ElapsedMilliseconds));
                    }
                    catch (Exception ex)
                    {
                        bsw.Stop();
                        AppLog.Error("Battery detection failed", ex);
                        r.AddWarning("Battery information is currently unavailable.");
                    }
                });

                var tFastSsd = tFastStorage.ContinueWith(_ =>
                {
                    var ssw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        SsdHealthEngine.InspectAsync(r).GetAwaiter().GetResult();
                        ssw.Stop();
                        AppLog.Info(string.Format("[Timing] SSD health completed in {0} ms", ssw.ElapsedMilliseconds));
                    }
                    catch (Exception ex)
                    {
                        ssw.Stop();
                        AppLog.Warn("Automatic SSD health inspection encountered an issue", ex);
                        r.AddWarning("SSD health diagnosis unavailable.");
                    }
                });

                await Task.WhenAll(tFastSsd, tFastBattery).ConfigureAwait(false);
                sw.Stop();
                AppLog.Info(string.Format("Detection (cached session) finished in {0} ms: {1} | {2} | {3} | {4} | {5} | {6} | {7} | battery {8} | ssd {9}",
                    sw.ElapsedMilliseconds, r.Brand, r.Model, r.ModelNumber, r.Cpu, r.Generation, r.Ram, r.Storage, r.BatteryHealth, r.SsdHealth));
                return r;
            }

            int completedStages = 0;
            const int totalStages = 10;
            // What is still being read, by name, so the screen never just says "8/9" while one slow part holds it up.
            var reading = new List<string> { "System", "CPU", "Memory", "Storage", "Battery", "GPU", "Display", "Peripherals", "Firmware", "SSD health" };
            var label = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["System"] = "brand and model", ["CPU"] = "processor", ["Memory"] = "memory", ["Storage"] = "drives", ["Battery"] = "battery health", ["GPU"] = "graphics",
                ["Display"] = "display", ["Peripherals"] = "Wi-Fi, Bluetooth and audio", ["Firmware"] = "firmware security", ["SSD health"] = "SSD health",
            };
            Func<int, string> describe = done =>
            {
                // Only what has really been read is named; nothing is shown before Windows has answered.
                var lines = new List<string>();
                lock (reading)
                {
                    string machine = string.Join(" ", new[] { r.Brand, r.Model, r.ModelNumber }.Where(Known));
                    if (!reading.Contains("System") && machine.Length > 0) lines.Add("Found: " + machine);
                    string parts = string.Join("  ·  ", new[] { reading.Contains("CPU") ? null : string.Join(" ", new[] { r.Cpu, r.Generation }.Where(Known)), reading.Contains("Memory") ? null : r.Ram, reading.Contains("Storage") ? null : r.Storage }.Where(Known));
                    if (parts.Length > 0) lines.Add(parts);
                    lines.Add(reading.Count == 0 ? "Finishing…" : "Reading " + string.Join(", ", reading.Select(n => label[n])) + "… (" + done + " of " + totalStages + " done)");
                }
                return string.Join("\n", lines);
            };

            Action<string, Action, string> runStep = (name, action, failureMsg) =>
            {
                var stepSw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    action();
                    stepSw.Stop();
                    AppLog.Info(string.Format("[Timing] {0} completed in {1} ms", name, stepSw.ElapsedMilliseconds));
                }
                catch (Exception ex)
                {
                    stepSw.Stop();
                    AppLog.Error(string.Format("Detection step failed ({0}) after {1} ms", name, stepSw.ElapsedMilliseconds), ex);
                    r.AddWarning(failureMsg);
                }
                finally
                {
                    int done = System.Threading.Interlocked.Increment(ref completedStages);
                    lock (reading) reading.Remove(name);
                    progress?.Report(describe(done));
                }
            };

            // Execute all independent hardware probes concurrently
            var tSystem = Task.Run(() => runStep("System", () => SystemInfoProvider.Fill(r), "System model information unavailable."));
            var tCpu = Task.Run(() => runStep("CPU", () => CpuProvider.Fill(r), "Processor information unavailable."));
            var tMemory = Task.Run(() => runStep("Memory", () => MemoryProvider.Fill(r), "Memory information unavailable."));
            var tStorage = Task.Run(() => runStep("Storage", () => StorageProvider.Fill(r), "Storage information unavailable."));
            var tBattery = Task.Run(() => runStep("Battery", () => BatteryProvider.Fill(r), "Battery information is currently unavailable."));
            var tGpu = Task.Run(() => runStep("GPU", () => GpuProvider.Fill(r), "Graphics adapter information unavailable."));
            var tDisplay = Task.Run(() => runStep("Display", () => DisplayProvider.Fill(r), "Display information unavailable."));
            var tPeripherals = Task.Run(() => runStep("Peripherals", () => PeripheralProvider.Fill(r), "Peripheral device information unavailable."));
            var tFirmware = Task.Run(() => runStep("Firmware", () => FirmwareProvider.Fill(r), "Firmware security information unavailable."));

            var tStorageWithSsd = tStorage.ContinueWith(_ =>
            {
                runStep("SSD health", () =>
                {
                    try { SsdHealthEngine.InspectAsync(r).GetAwaiter().GetResult(); }
                    catch (Exception ex) { AppLog.Warn("Automatic SSD health inspection encountered an issue", ex); }
                    // 2.13: the health step can prove a drive is an NVMe SSD. The summary and the interface follow it,
                    // so "512 GB" does not stay behind when the drive is now known to be "512 GB SSD".
                    foreach (var dev in r.StorageDevices)
                        if (dev.BusType == "NVMe" && dev.Interface != "NVMe") dev.Interface = "NVMe";
                    string summary = CapacityFormatter.StorageSummary(r.StorageDevices);
                    if (summary != DetectionResult.Unknown) r.Storage = summary;
                }, "SSD health diagnosis unavailable.");
            });

            await Task.WhenAll(tSystem, tCpu, tMemory, tStorageWithSsd, tBattery, tGpu, tDisplay, tPeripherals, tFirmware).ConfigureAwait(false);

            // Save stable hardware snapshot to cache for subsequent rescans in this application session
            HardwareCache.Set(new HardwareCache.CachedHardware
            {
                System = r.System,
                Brand = r.Brand,
                Model = r.Model,
                ModelNumber = r.ModelNumber,
                Cpu = r.Cpu,
                Generation = r.Generation,
                CpuDetails = r.CpuDetails,
                Memory = r.Memory,
                Ram = r.Ram,
                Gpus = r.Gpus,
                Display = r.Display,
                Peripherals = r.Peripherals,
                Firmware = r.Firmware,
            });

            sw.Stop();
            AppLog.Info(string.Format("Detection finished in {0} ms: {1} | {2} | {3} | {4} | {5} | {6} | {7} | battery {8} | ssd {9}{10}",
                sw.ElapsedMilliseconds, r.Brand, r.Model, r.ModelNumber, r.Cpu, r.Generation, r.Ram, r.Storage, r.BatteryHealth, r.SsdHealth,
                r.Warnings.Count > 0 ? " | warnings: " + r.Warnings.Count : ""));
            return r;
        }

        private static bool Known(string value) => !string.IsNullOrWhiteSpace(value) && value != DetectionResult.Unknown;

        private static void ApplyCached(DetectionResult r, HardwareCache.CachedHardware cached)
        {
            r.Brand = cached.Brand;
            r.Model = cached.Model;
            r.ModelNumber = cached.ModelNumber;
            r.Cpu = cached.Cpu;
            r.Generation = cached.Generation;
            r.Ram = cached.Ram;

            r.System = new SystemDetails
            {
                RawManufacturer = cached.System.RawManufacturer,
                RawModel = cached.System.RawModel,
                SystemFamily = cached.System.SystemFamily,
                ProductVersion = cached.System.ProductVersion,
                SystemSku = cached.System.SystemSku,
                ProductCode = cached.System.ProductCode,
                SerialNumber = cached.System.SerialNumber,
                SystemUuid = cached.System.SystemUuid,
                BoardSerial = cached.System.BoardSerial,
                BiosVersion = cached.System.BiosVersion,
                BiosReleaseDate = cached.System.BiosReleaseDate,
                FirmwareAssetTag = cached.System.FirmwareAssetTag,
                ComputerName = cached.System.ComputerName,
                ChassisType = cached.System.ChassisType,
                IsPortable = cached.System.IsPortable,
                OperatingSystem = cached.System.OperatingSystem,
                WindowsVersion = cached.System.WindowsVersion,
                WindowsBuild = cached.System.WindowsBuild,
            };

            r.CpuDetails = new CpuDetails
            {
                FullName = cached.CpuDetails.FullName,
                Vendor = cached.CpuDetails.Vendor,
                ModelCode = cached.CpuDetails.ModelCode,
                Cores = cached.CpuDetails.Cores,
                LogicalProcessors = cached.CpuDetails.LogicalProcessors,
                MaxClockMhz = cached.CpuDetails.MaxClockMhz,
            };

            r.Memory = new MemoryDetails
            {
                TotalBytes = cached.Memory.TotalBytes,
                FromModules = cached.Memory.FromModules,
                Modules = cached.Memory.Modules.Select(m => new MemoryModule
                {
                    CapacityBytes = m.CapacityBytes,
                    SpeedMhz = m.SpeedMhz,
                    RatedMts = m.RatedMts,
                    ConfiguredMts = m.ConfiguredMts,
                    Type = m.Type,
                    Slot = m.Slot,
                    Manufacturer = m.Manufacturer,
                    PartNumber = m.PartNumber,
                }).ToList()
            };

            r.Gpus = cached.Gpus.Select(g => new GpuDetails
            {
                Name = g.Name,
                Manufacturer = g.Manufacturer,
                DedicatedVramBytes = g.DedicatedVramBytes,
                DedicatedVramLabel = g.DedicatedVramLabel,
                DriverVersion = g.DriverVersion,
            }).ToList();

            r.Display = new DisplayDetails
            {
                Resolution = cached.Display.Resolution,
                RefreshRateHz = cached.Display.RefreshRateHz,
                DisplayCount = cached.Display.DisplayCount,
                PhysicalSizeInches = cached.Display.PhysicalSizeInches,
                PanelModel = cached.Display.PanelModel,
                TouchscreenSupported = cached.Display.TouchscreenSupported,
                PenSupported = cached.Display.PenSupported,
            };

            r.Peripherals = new PeripheralDetails
            {
                WebcamName = cached.Peripherals.WebcamName,
                MicrophoneName = cached.Peripherals.MicrophoneName,
                SpeakerName = cached.Peripherals.SpeakerName,
                WifiAdapter = cached.Peripherals.WifiAdapter,
                BluetoothAdapter = cached.Peripherals.BluetoothAdapter,
                EthernetAdapter = cached.Peripherals.EthernetAdapter,
                FingerprintReader = cached.Peripherals.FingerprintReader,
                TpmPresent = cached.Peripherals.TpmPresent,
                TpmVersion = cached.Peripherals.TpmVersion,
                SecureBootEnabled = cached.Peripherals.SecureBootEnabled,
            };

            r.Firmware = new FirmwareDetails
            {
                BiosVendor = cached.Firmware.BiosVendor,
                BiosVersion = cached.Firmware.BiosVersion,
                BiosReleaseDate = cached.Firmware.BiosReleaseDate,
                SecureBoot = cached.Firmware.SecureBoot,
                TpmReady = cached.Firmware.TpmReady,
                TpmVersion = cached.Firmware.TpmVersion,
            };
        }
    }

    internal static class SystemInfoProvider
    {
        /// <summary>Asked by the system stage and by the memory stage: Windows answers it once per detection.</summary>
        internal const string ComputerSystemQuery = "SELECT Manufacturer, Model, SystemFamily, SystemSKUNumber, TotalPhysicalMemory FROM Win32_ComputerSystem";

        // SMBIOS chassis types that indicate a portable computer.
        private static readonly int[] PortableChassis = { 8, 9, 10, 11, 12, 14, 18, 21, 30, 31, 32 };
        internal static bool IsPortableChassis(int type) => PortableChassis.Contains(type);

        public static void Fill(DetectionResult r)
        {
            var s = r.System;

            // Execute all 6 independent system WMI queries concurrently
            var tCs = Task.Run(() => Wmi.Shared(ComputerSystemQuery, timeoutSeconds: 3).FirstOrDefault()
                                     ?? Wmi.Query("SELECT * FROM Win32_ComputerSystem", timeoutSeconds: 3).FirstOrDefault());
            var tProd = Task.Run(() => Wmi.Query("SELECT Vendor, Name, Version, UUID FROM Win32_ComputerSystemProduct", timeoutSeconds: 3).FirstOrDefault());
            var tBios = Task.Run(() => Wmi.Query("SELECT SerialNumber, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS", timeoutSeconds: 3).FirstOrDefault());
            var tBoard = Task.Run(() => Wmi.Query("SELECT SerialNumber FROM Win32_BaseBoard", timeoutSeconds: 3).FirstOrDefault());
            var tEnc = Task.Run(() => Wmi.Query("SELECT ChassisTypes, SMBIOSAssetTag FROM Win32_SystemEnclosure", timeoutSeconds: 3).FirstOrDefault());
            var tOs = Task.Run(() => Wmi.Query("SELECT Caption, Version FROM Win32_OperatingSystem", timeoutSeconds: 3).FirstOrDefault());

            Task.WaitAll(tCs, tProd, tBios, tBoard, tEnc, tOs);
            var cs = tCs.Result;
            var prod = tProd.Result;
            var bios = tBios.Result;
            var board = tBoard.Result;
            var enc = tEnc.Result;
            var os = tOs.Result;

            if (cs != null)
            {
                s.RawManufacturer = Wmi.Str(cs, "Manufacturer");
                s.RawModel = Wmi.Str(cs, "Model");
                s.SystemFamily = Wmi.Str(cs, "SystemFamily");
                s.SystemSku = Wmi.Str(cs, "SystemSKUNumber");
            }
            if (prod != null)
            {
                s.ProductVersion = Wmi.Str(prod, "Version");
                if (s.RawManufacturer.Length == 0) s.RawManufacturer = Wmi.Str(prod, "Vendor");
                if (s.RawModel.Length == 0) s.RawModel = Wmi.Str(prod, "Name");
            }
            if (bios != null)
            {
                string serial = Wmi.Str(bios, "SerialNumber");
                s.SerialNumber = BrandCatalog.IsPlaceholder(serial) ? "" : serial;
                s.BiosVersion = Wmi.Str(bios, "SMBIOSBIOSVersion");
                s.BiosReleaseDate = Wmi.Str(bios, "ReleaseDate");
            }
            // Stable identifiers for physical-device identity (placeholders are discarded).
            if (prod != null) s.SystemUuid = BBTech.Core.Identity.DeviceIdentity.CleanUuid(Wmi.Str(prod, "UUID")) ?? "";
            if (board != null) s.BoardSerial = BBTech.Core.Identity.DeviceIdentity.CleanSerial(Wmi.Str(board, "SerialNumber")) ?? "";
            if (enc != null)
            {
                s.FirmwareAssetTag = Wmi.Str(enc, "SMBIOSAssetTag");
                if (Wmi.Raw(enc, "ChassisTypes") is ushort[] types && types.Length > 0)
                {
                    int t = types[0];
                    s.ChassisType = ChassisName(t);
                    s.IsPortable = PortableChassis.Contains(t);
                }
            }
            if (os != null) s.OperatingSystem = (Wmi.Str(os, "Caption") + " " + Wmi.Str(os, "Version")).Trim();
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    s.WindowsVersion = k?.GetValue("DisplayVersion") as string ?? k?.GetValue("ReleaseId") as string ?? "";
                    string build = k?.GetValue("CurrentBuildNumber") as string ?? "";
                    s.WindowsBuild = build.Length > 0 && k.GetValue("UBR") is int ubr ? build + "." + ubr : build;
                }
            }
            catch (Exception ex) { AppLog.Warn("Windows version not readable from the registry: " + ex.Message); }
            s.ComputerName = Environment.MachineName;

            var parsed = ModelParser.Parse(s.RawManufacturer, s.RawModel, s.SystemFamily, s.ProductVersion);
            r.Brand = parsed.Brand;
            r.Model = parsed.Model;
            r.ModelNumber = parsed.ModelNumber == DetectionResult.Unknown ? "" : (parsed.ModelNumber ?? "");
            s.ProductCode = parsed.ProductCode;

            if (r.Brand == DetectionResult.Unknown) r.AddWarning("Laptop manufacturer could not be identified.");
            if (r.Model == DetectionResult.Unknown) r.AddWarning("Laptop model name could not be identified from firmware.");
            if (s.IsPortable == false) r.AddWarning("This computer reports a desktop chassis (" + s.ChassisType + ").");
        }

        private static string ChassisName(int t)
        {
            switch (t)
            {
                case 3: return "Desktop"; case 4: return "Low-profile desktop"; case 6: return "Mini tower"; case 7: return "Tower";
                case 8: return "Portable"; case 9: return "Laptop"; case 10: return "Notebook"; case 11: return "Handheld";
                case 13: return "All-in-one"; case 14: return "Sub-notebook"; case 30: return "Tablet"; case 31: return "Convertible";
                case 32: return "Detachable"; case 35: return "Mini PC"; case 36: return "Stick PC";
                default: return "Type " + t;
            }
        }
    }

    internal static class CpuProvider
    {
        public static void Fill(DetectionResult r)
        {
            var cpu = Wmi.Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor").FirstOrDefault();
            if (cpu == null) { r.AddWarning("Processor information unavailable."); return; }

            string name = Wmi.Str(cpu, "Name");
            var p = CpuParser.Parse(name);
            r.Cpu = p.Family;
            r.Generation = p.Generation;
            r.CpuDetails.FullName = p.CleanName.Length > 0 ? p.CleanName : name;
            r.CpuDetails.Vendor = p.Vendor;
            r.CpuDetails.ModelCode = p.ModelCode;
            r.CpuDetails.Cores = Wmi.Int(cpu, "NumberOfCores");
            r.CpuDetails.LogicalProcessors = Wmi.Int(cpu, "NumberOfLogicalProcessors");
            r.CpuDetails.MaxClockMhz = Wmi.Int(cpu, "MaxClockSpeed");

            if (r.Cpu == DetectionResult.Unknown) r.AddWarning("Processor family not recognised (see details).");
            AppLog.Info("CPU raw: " + name);
        }
    }

    internal static class MemoryProvider
    {
        public static void Fill(DetectionResult r)
        {
            var modules = Wmi.Query("SELECT Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, MemoryType, DeviceLocator, Manufacturer, PartNumber FROM Win32_PhysicalMemory");
            if (modules.Count == 0) modules = Wmi.Query("SELECT * FROM Win32_PhysicalMemory");

            foreach (var m in modules)
            {
                long cap = Wmi.Long(m, "Capacity");
                if (cap <= 0) continue;
                int speed = Wmi.Int(m, "ConfiguredClockSpeed");
                if (speed <= 0) speed = Wmi.Int(m, "Speed");
                r.Memory.Modules.Add(new MemoryModule
                {
                    CapacityBytes = cap,
                    SpeedMhz = speed,
                    RatedMts = Wmi.Int(m, "Speed"),
                    ConfiguredMts = Wmi.Int(m, "ConfiguredClockSpeed"),
                    Type = HardwareFacts.MemoryGeneration(Wmi.Int(m, "SMBIOSMemoryType"), Wmi.Int(m, "MemoryType")),
                    Slot = Wmi.Str(m, "DeviceLocator"),
                    Manufacturer = Wmi.Str(m, "Manufacturer"),
                    PartNumber = Wmi.Str(m, "PartNumber"),
                });
            }

            // 2.13: how many slots the laptop has. A separate, short question; no answer leaves the total "not reported".
            try
            {
                var arrays = Wmi.Query("SELECT Use, MemoryDevices FROM Win32_PhysicalMemoryArray", timeoutSeconds: 3)
                    .Select(a => new KeyValuePair<int, int>(Wmi.Int(a, "Use"), Wmi.Int(a, "MemoryDevices"))).ToList();
                r.Memory.TotalSlots = HardwareFacts.TotalMemorySlots(arrays, r.Memory.Modules.Count);
                AppLog.Info("Memory slots: " + (r.Memory.TotalSlots.HasValue ? r.Memory.Modules.Count + " of " + r.Memory.TotalSlots.Value + " used" : "total not reported (" + arrays.Count + " array(s))"));
            }
            catch (Exception ex) { AppLog.Warn("Memory slot count not read: " + ex.Message); }

            long sum = r.Memory.Modules.Sum(m => m.CapacityBytes);
            if (sum > 0)
            {
                r.Memory.TotalBytes = sum;
                r.Memory.FromModules = true;
                r.Ram = CapacityFormatter.FormatRamFromModules(sum);
                return;
            }

            // Fallback: OS-visible memory (virtual machines / unusual firmware).
            var cs = Wmi.Shared(SystemInfoProvider.ComputerSystemQuery, timeoutSeconds: 3).FirstOrDefault();
            long visible = cs == null ? 0 : Wmi.Long(cs, "TotalPhysicalMemory");
            r.Memory.TotalBytes = visible;
            r.Ram = CapacityFormatter.FormatRamFromVisible(visible);
            if (visible <= 0) r.AddWarning("Memory size could not be read.");
        }
    }

    internal static class StorageProvider
    {
        private const string StorageNs = @"root\Microsoft\Windows\Storage";

        public static void Fill(DetectionResult r)
        {
            // Which disk Windows runs from is a separate question to Windows: asked at the same time as the drive list.
            var systemDisksTask = Task.Run(() => WindowsSystemDiskNumbers());
            // The drives' health counters are a third separate question; the SSD health step that follows this one
            // uses this answer (same detection, at most 20 seconds old) instead of asking after the drive list is in.
            Task.Run(() => Wmi.Shared(ReliabilityQuery, StorageNs, seconds: 20));
            // 2.13: the drive's own device id and maker from Win32_DiskDrive, asked at the same time. It tells an NVMe drive
            // behind a RAID controller (Intel RST) from a SATA one, which the storage service alone does not.
            var driveInfoTask = Task.Run(() =>
            {
                try { return Wmi.Query("SELECT Index, PNPDeviceID, InterfaceType, Manufacturer FROM Win32_DiskDrive", timeoutSeconds: 4); }
                catch (Exception ex) { AppLog.Warn("Drive device ids not read: " + ex.Message); return new List<System.Management.ManagementBaseObject>(); }
            });
            var disks = Wmi.Query("SELECT FriendlyName, Manufacturer, SerialNumber, MediaType, BusType, Size, HealthStatus, SpindleSpeed, DeviceId FROM MSFT_PhysicalDisk", StorageNs);
            if (disks.Count == 0) disks = Wmi.Query("SELECT FriendlyName, SerialNumber, MediaType, BusType, Size, HealthStatus, SpindleSpeed, DeviceId FROM MSFT_PhysicalDisk", StorageNs);
            foreach (var d in disks)
            {
                int bus = Wmi.Int(d, "BusType");
                // Skip SD/MMC cards and virtual disks entirely; mark USB drives (incl. this pendrive) as external.
                if (bus == 12 || bus == 13 || bus == 14 || bus == 15) continue;

                long size = Wmi.Long(d, "Size");
                if (size <= 0) continue;
                string model = Wmi.Str(d, "FriendlyName");
                string serial = Wmi.Str(d, "SerialNumber");

                r.StorageDevices.Add(new StorageDevice
                {
                    Model = model,
                    SerialNumber = serial,
                    CapacityBytes = size,
                    CapacityLabel = CapacityFormatter.FormatDrive(size),
                    BusType = BusName(bus),
                    MediaType = MediaTypeName(Wmi.Int(d, "MediaType"), bus, Wmi.Long(d, "SpindleSpeed"), model),
                    WindowsHealth = HealthName(Wmi.Int(d, "HealthStatus")),
                    IsExternal = bus == 7, // USB (includes the BBTech pendrive itself)
                    DeviceId = Wmi.Str(d, "DeviceId"),
                    Manufacturer = Wmi.Str(d, "Manufacturer"),
                });
            }

            if (r.StorageDevices.Count == 0) FillFromDiskDrive(r);

            // Interface and maker of every drive, from both answers. Nothing is assumed when neither says it.
            var driveInfo = driveInfoTask.GetAwaiter().GetResult();
            foreach (var dev in r.StorageDevices)
            {
                var info = driveInfo.FirstOrDefault(x => Wmi.Str(x, "Index") == dev.DeviceId || dev.DeviceId.EndsWith("PHYSICALDRIVE" + Wmi.Str(x, "Index"), StringComparison.OrdinalIgnoreCase));
                dev.Interface = HardwareFacts.StorageInterface(dev.BusType, info == null ? null : Wmi.Str(info, "PNPDeviceID"), info == null ? null : Wmi.Str(info, "InterfaceType"), dev.Model);
                dev.Manufacturer = HardwareFacts.StorageManufacturer(!string.IsNullOrWhiteSpace(dev.Manufacturer) ? dev.Manufacturer : info == null ? "" : Wmi.Str(info, "Manufacturer"), dev.Model);
                if (dev.Interface == "NVMe" && string.IsNullOrEmpty(dev.MediaType)) dev.MediaType = "SSD";   // NVMe is solid state
            }

            // Which disk Windows runs from (evidence from Windows itself, never "the first / largest drive").
            var systemDisks = systemDisksTask.GetAwaiter().GetResult();
            StorageOrdering.MarkSystemDisk(r.StorageDevices, systemDisks);
            if (systemDisks.Count == 0) AppLog.Warn("Storage: Windows did not report which disk hosts the Windows partition; system disk not determined.");

            // Order: the Windows system disk first, then other internal drives by size, then external drives.
            r.StorageDevices = StorageOrdering.ForDisplay(r.StorageDevices);
            r.Storage = CapacityFormatter.StorageSummary(r.StorageDevices);
            if (r.Storage == DetectionResult.Unknown) r.AddWarning("No internal storage drive was detected.");
            foreach (var d in r.StorageDevices) AppLog.Info("Drive: " + d.DisplayValue + " bus=" + d.BusType + " interface=" + d.Interface + " maker=" + d.Manufacturer + " external=" + d.IsExternal + " system=" + (d.IsSystemDisk.HasValue ? d.IsSystemDisk.Value.ToString() : "not determined") + " health=" + d.WindowsHealth);
        }

        /// <summary>
        /// Disk numbers Windows reports as hosting the Windows partition: MSFT_Disk.IsBoot (the disk with the
        /// boot volume, i.e. the Windows directory), falling back to the disk behind the Windows drive letter
        /// (Win32_LogicalDisk -> Win32_DiskPartition.DiskIndex). Empty when neither answers.
        /// </summary>
        private static HashSet<int> WindowsSystemDiskNumbers()
        {
            var numbers = new HashSet<int>();
            foreach (var disk in Wmi.Query("SELECT Number, IsBoot FROM MSFT_Disk", StorageNs))
            {
                var isBoot = Wmi.Raw(disk, "IsBoot");
                if (isBoot is bool b && b) numbers.Add(Wmi.Int(disk, "Number"));
            }
            if (numbers.Count > 0) return numbers;

            try
            {
                string root = System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "";
                string letter = root.TrimEnd('\\');
                if (letter.Length == 2 && letter[1] == ':')
                {
                    string wql = "ASSOCIATORS OF {Win32_LogicalDisk.DeviceID='" + letter + "'} WHERE AssocClass=Win32_LogicalDiskToPartition";
                    foreach (var part in Wmi.Query(wql))
                    {
                        if (Wmi.Raw(part, "DiskIndex") != null) numbers.Add(Wmi.Int(part, "DiskIndex"));
                    }
                }
            }
            catch (Exception ex) { AppLog.Warn("Storage: Windows drive to disk lookup failed", ex); }
            return numbers;
        }

        private static void FillFromDiskDrive(DetectionResult r)
        {
            foreach (var d in Wmi.Query("SELECT Model, SerialNumber, Size, InterfaceType, MediaType, PNPDeviceID, DeviceID FROM Win32_DiskDrive"))
            {
                long size = Wmi.Long(d, "Size");
                if (size <= 0) continue;
                string iface = Wmi.Str(d, "InterfaceType");
                string pnp = Wmi.Str(d, "PNPDeviceID");
                string model = Wmi.Str(d, "Model");
                string serial = Wmi.Str(d, "SerialNumber");
                string devId = Wmi.Str(d, "DeviceID");
                bool usb = iface.Equals("USB", StringComparison.OrdinalIgnoreCase) || pnp.StartsWith("USBSTOR", StringComparison.OrdinalIgnoreCase);
                bool nvme = pnp.IndexOf("NVME", StringComparison.OrdinalIgnoreCase) >= 0;
                r.StorageDevices.Add(new StorageDevice
                {
                    Model = model,
                    SerialNumber = serial,
                    CapacityBytes = size,
                    CapacityLabel = CapacityFormatter.FormatDrive(size),
                    BusType = usb ? "USB" : nvme ? "NVMe" : iface,
                    // Win32_DiskDrive has no media-type evidence besides the NVMe bus and the model name.
                    MediaType = DriveMediaType.Classify(0, nvme ? 17 : 0, 0, model),
                    IsExternal = usb || Wmi.Str(d, "MediaType").IndexOf("External", StringComparison.OrdinalIgnoreCase) >= 0,
                    DeviceId = devId,
                });
            }
        }

        /// <summary>
        /// Windows-native drive health counters (no third-party tool). Returns false when Windows does not
        /// provide them (typically without administrator rights, or unsupported drives). Values are only
        /// filled when actually reported; nothing is estimated.
        /// </summary>
        private const string ReliabilityQuery = "SELECT DeviceId, Wear, PowerOnHours, Temperature FROM MSFT_StorageReliabilityCounter";

        /// <param name="fresh">A rescan asked for by the user: the counters are read again now, never taken from the
        /// read that the same detection started a moment ago.</param>
        public static bool ReadReliability(List<StorageDevice> devices, bool fresh = false)
        {
            var rows = fresh ? Wmi.Query(ReliabilityQuery, StorageNs) : Wmi.Shared(ReliabilityQuery, StorageNs, seconds: 20);
            if (rows.Count == 0) return false;
            foreach (var row in rows)
            {
                var dev = devices.FirstOrDefault(d => d.DeviceId == Wmi.Str(row, "DeviceId"));
                if (dev == null) continue;
                object wear = Wmi.Raw(row, "Wear"), hours = Wmi.Raw(row, "PowerOnHours"), temp = Wmi.Raw(row, "Temperature");
                // NVMe "percentage used" is reliable; SATA drives often report 0 = not supported.
                if (wear != null && (dev.BusType == "NVMe" || Convert.ToInt32(wear) > 0)) dev.WearPercentUsed = Convert.ToInt32(wear);
                if (hours != null && Convert.ToInt64(hours) > 0) dev.PowerOnHours = Convert.ToInt64(hours);
                if (temp != null && Convert.ToInt32(temp) > 0) dev.TemperatureC = Convert.ToInt32(temp);
            }
            return true;
        }

        /// <summary>
        /// Evidence-based drive type; "" when not reliably known (never defaults to SSD). The decision lives in
        /// BBTech.Core (DriveMediaType.Classify) so it is unit-tested; notably a reported spindle speed (HDD)
        /// now wins over a model name that mentions SSD.
        /// </summary>
        public static string MediaTypeName(int mediaType, int bus, long spindle, string model) =>
            DriveMediaType.Classify(mediaType, bus, spindle, model);

        private static string BusName(int bus)
        {
            switch (bus)
            {
                case 1: return "SCSI"; case 2: return "ATAPI"; case 3: return "ATA"; case 6: return "Fibre Channel";
                case 7: return "USB"; case 8: return "RAID"; case 9: return "iSCSI"; case 10: return "SAS";
                case 11: return "SATA"; case 12: return "SD"; case 13: return "MMC"; case 17: return "NVMe"; case 18: return "SCM";
                case 19: return "UFS";
                default: return "";
            }
        }

        private static string HealthName(int h)
        {
            switch (h)
            {
                case 0: return "Healthy"; case 1: return "Warning"; case 2: return "Unhealthy";
                default: return "Unknown";
            }
        }
    }

    internal static class BatteryProvider
    {
        public static void Fill(DetectionResult r)
        {
            var power = PowerStatus.Read();
            if (power.NoSystemBattery)
            {
                r.Battery = new BatteryDetails { Present = false };
                r.BatteryHealth = DetectionResult.Unknown;
                r.AddWarning("No battery detected (desktop PC, or battery removed/disconnected).");
                return;
            }

            BatteryDetails b = null;
            var notes = new List<string>();

            // 1. BatteryInfoView (reused tool) - most complete, no admin required.
            var biv = Tools.BatteryInfoViewTool.Read();
            if (biv.Ok && biv.Value.Present) b = biv.Value;
            else if (biv.Message != null) notes.Add(biv.Message);

            if (b == null || b.HealthPercent == null)
            {
                // 2. Windows battery WMI classes (fallback if the tool is missing or failed).
                // 3. powercfg battery report (fallback; built into Windows), used only when WMI gives no health.
                // The order of preference is unchanged. When WMI has not answered after half a second, the battery
                // report is started beside it instead of after it, so a slow WMI answer no longer delays the report.
                var wmi = Task.Run(() => BatteryFallbacks.FromWmi());
                Task<BatteryDetails> report = wmi.Wait(500) ? null : Task.Run(() => BatteryFallbacks.FromPowercfg());
                b = Merge(b, wmi.GetAwaiter().GetResult());
                if (b == null || b.HealthPercent == null) b = Merge(b, (report ?? Task.Run(() => BatteryFallbacks.FromPowercfg())).GetAwaiter().GetResult());
            }

            if (b == null || !b.Present)
            {
                r.Battery = b ?? new BatteryDetails();
                r.BatteryHealth = DetectionResult.Unknown;
                r.AddWarning("Battery information is currently unavailable.");
                return;
            }

            b.AcAdapterConnected = power.AcOnline;
            b.ChargingStatus = power.Charging ? "Charging" : power.AcOnline == true ? "AC Connected" : "On Battery";
            if (power.ChargePercent.HasValue && !b.ChargePercent.HasValue)
            {
                b.ChargePercent = power.ChargePercent.Value;
            }

            r.Battery = b;
            r.BatteryHealth = BatteryHealth.Format(b.HealthPercent);
            if (b.HealthPercent == null) r.AddWarning("Battery found, but its health could not be determined.");
        }

        private static BatteryDetails Merge(BatteryDetails primary, BatteryDetails fallback)
        {
            if (fallback == null || !fallback.Present) return primary;
            if (primary == null || !primary.Present) return fallback;
            primary.DesignCapacityMWh = primary.DesignCapacityMWh ?? fallback.DesignCapacityMWh;
            primary.FullChargeCapacityMWh = primary.FullChargeCapacityMWh ?? fallback.FullChargeCapacityMWh;
            primary.CycleCount = primary.CycleCount ?? fallback.CycleCount;
            primary.HealthPercent = BatteryHealth.Compute(primary.DesignCapacityMWh, primary.FullChargeCapacityMWh) ?? fallback.HealthPercent;
            primary.Source += " + " + fallback.Source;
            return primary;
        }
    }

    internal static class GpuProvider
    {
        /// <summary>Asked by the graphics stage and by the display stage: Windows answers it once per detection.</summary>
        internal const string VideoControllerQuery = "SELECT Name, AdapterCompatibility, AdapterRAM, DriverVersion, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController";

        public static void Fill(DetectionResult r)
        {
            var driverMemory = InventoryCollector.DedicatedMemory();
            var rows = Wmi.Shared(VideoControllerQuery);
            foreach (var row in rows)
            {
                string name = Wmi.Str(row, "Name");
                if (string.IsNullOrWhiteSpace(name)) continue;

                // The driver's own registry value first: WMI's AdapterRAM cannot show more than 4 GB.
                long vram = driverMemory.TryGetValue(Wmi.Str(row, "Name"), out long real) ? real : Wmi.Long(row, "AdapterRAM");
                string vramLabel = vram > 0 ? CapacityFormatter.FormatDrive(vram) : "";

                r.Gpus.Add(new GpuDetails
                {
                    Name = name,
                    Manufacturer = Wmi.Str(row, "AdapterCompatibility"),
                    DedicatedVramBytes = vram > 0 ? (long?)vram : null,
                    DedicatedVramLabel = vramLabel,
                    DriverVersion = Wmi.Str(row, "DriverVersion"),
                });
            }
        }
    }

    internal static class DisplayProvider
    {
        public static void Fill(DetectionResult r)
        {
            var vc = Wmi.Shared(GpuProvider.VideoControllerQuery).FirstOrDefault();
            if (vc != null)
            {
                int h = Wmi.Int(vc, "CurrentHorizontalResolution");
                int v = Wmi.Int(vc, "CurrentVerticalResolution");
                int rate = Wmi.Int(vc, "CurrentRefreshRate");

                if (h > 0 && v > 0)
                {
                    r.Display.Resolution = h + " x " + v;
                }
                if (rate > 0)
                {
                    r.Display.RefreshRateHz = rate;
                }
            }

            var desktopMonitors = Wmi.Query("SELECT MonitorType, ScreenHeight, ScreenWidth FROM Win32_DesktopMonitor");
            if (desktopMonitors.Count > 0)
            {
                r.Display.DisplayCount = Math.Max(1, desktopMonitors.Count);
            }
        }
    }

    internal static class PeripheralProvider
    {
        public static void Fill(DetectionResult r)
        {
            var tAudio = Task.Run(() =>
            {
                try
                {
                    var audio = Wmi.Query("SELECT Name, Manufacturer FROM Win32_SoundDevice", timeoutSeconds: 2).FirstOrDefault();
                    if (audio != null)
                    {
                        r.Peripherals.SpeakerName = Wmi.Str(audio, "Name");
                    }
                }
                catch { }
            });

            var tNet = Task.Run(() =>
            {
                try
                {
                    var netAdapters = Wmi.Query("SELECT Name, AdapterType, NetConnectionID, PhysicalAdapter FROM Win32_NetworkAdapter", timeoutSeconds: 3);
                    foreach (var net in netAdapters)
                    {
                        string name = Wmi.Str(net, "Name");
                        string conn = Wmi.Str(net, "NetConnectionID");
                        if (conn.IndexOf("Wi-Fi", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Wireless", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Wi-Fi", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("802.11", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (string.IsNullOrEmpty(r.Peripherals.WifiAdapter)) r.Peripherals.WifiAdapter = name;
                        }
                        else if (conn.IndexOf("Bluetooth", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Bluetooth", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (string.IsNullOrEmpty(r.Peripherals.BluetoothAdapter)) r.Peripherals.BluetoothAdapter = name;
                        }
                        else if (conn.IndexOf("Ethernet", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Ethernet", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("Gigabit", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (string.IsNullOrEmpty(r.Peripherals.EthernetAdapter)) r.Peripherals.EthernetAdapter = name;
                        }
                    }
                }
                catch { }
            });

            var tPnp = Task.Run(() =>
            {
                try
                {
                    var pnp = Wmi.Query("SELECT Name, Description FROM Win32_PnPEntity WHERE Service = 'WbioSrvc' OR Description LIKE '%Fingerprint%' OR Description LIKE '%Biometric%'", timeoutSeconds: 2);
                    if (pnp.Count > 0)
                    {
                        r.Peripherals.FingerprintReader = Wmi.Str(pnp[0], "Name");
                    }
                }
                catch { }
            });

            Task.WaitAll(tAudio, tNet, tPnp);
        }
    }

    internal static class FirmwareProvider
    {
        public static void Fill(DetectionResult r)
        {
            try
            {
                // Present only on UEFI systems; readable without administrator rights. Missing = not reported (stays null).
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                    if (k?.GetValue("UEFISecureBootEnabled") is int on) r.Firmware.SecureBoot = r.Peripherals.SecureBootEnabled = on == 1;
            }
            catch (Exception ex) { AppLog.Warn("Secure Boot state not readable: " + ex.Message); }
            try
            {
                // root\CIMV2\Security\MicrosoftTpm is restricted to Windows Administrators.
                // Standard user tokens trigger a 5+ second DCOM RPC authentication retry that always returns Access Denied.
                if (!ElevationHelper.IsAdministrator) return;

                var tpm = Wmi.Query("SELECT IsActivated_InitialValue, IsEnabled_InitialValue, SpecVersion FROM Win32_Tpm", @"root\CIMV2\Security\MicrosoftTpm", timeoutSeconds: 2).FirstOrDefault();
                if (tpm != null)
                {
                    r.Firmware.TpmReady = true;
                    r.Firmware.TpmVersion = Wmi.Str(tpm, "SpecVersion");
                    r.Peripherals.TpmPresent = true;
                    r.Peripherals.TpmVersion = r.Firmware.TpmVersion;
                }
            }
            catch { }
        }
    }
}

