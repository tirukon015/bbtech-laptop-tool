using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BBTech.Core.Export;
using BBTech.Core.Identity;
using BBTech.Core.Models;
using BBTech.Core.Parsing;
using BBTech.Core.Storage;
using BBTech.Core.Testing;

namespace BBTech.Core.Integration
{
    /// <summary>Result of sending a device to ITMS.</summary>
    public sealed class ItmsSubmitResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        /// <summary>ITMS identifier of the created device, when the API returns one.</summary>
        public string DeviceId { get; set; } = "";
        /// <summary>Human-readable request number assigned by ITMS (e.g. 1002).</summary>
        public long RequestNo { get; set; }
        /// <summary>Idempotency UUID sent to ITMS.</summary>
        public string RequestId { get; set; } = "";
        /// <summary>Submission status returned by ITMS (e.g. "queued" or "already_received").</summary>
        public string Status { get; set; } = "";
    }

    /// <summary>
    /// Service contract for submitting detected laptops to the ITMS review queue.
    /// </summary>
    public interface IItmsClient
    {
        bool IsConfigured { get; }
        Task<ItmsSubmitResult> SubmitNewDeviceAsync(DetectionResult detection);
    }

    public sealed class NotConfiguredItmsClient : IItmsClient
    {
        public bool IsConfigured => false;

        public Task<ItmsSubmitResult> SubmitNewDeviceAsync(DetectionResult detection) =>
            Task.FromResult(new ItmsSubmitResult
            {
                Success = false,
                Message = "ITMS integration is not configured yet."
            });
    }

    /// <summary>
    /// Real HTTP client that submits detection records to the ITMS review queue API.
    /// Fully idempotent using detection.SubmissionId.
    /// </summary>
    public sealed class HttpItmsClient : IItmsClient
    {
        private readonly Func<string> _baseUrlProvider;
        private readonly Func<string> _apiKeyProvider;
        private readonly HttpMessageHandler _customHandler;

        public HttpItmsClient(Func<string> baseUrlProvider, Func<string> apiKeyProvider, HttpMessageHandler customHandler = null)
        {
            _baseUrlProvider = baseUrlProvider ?? (() => "");
            _apiKeyProvider = apiKeyProvider ?? (() => "");
            _customHandler = customHandler;
        }

        public bool IsConfigured
        {
            get
            {
                var url = _baseUrlProvider();
                var key = _apiKeyProvider();
                return !string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(key);
            }
        }

        public async Task<ItmsSubmitResult> SubmitNewDeviceAsync(DetectionResult detection)
        {
            if (detection == null)
            {
                return new ItmsSubmitResult { Success = false, Message = "No detection result available to submit." };
            }

            var baseUrl = (_baseUrlProvider() ?? "").Trim().TrimEnd('/');
            var apiKey = (_apiKeyProvider() ?? "").Trim();

            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
            {
                return new ItmsSubmitResult
                {
                    Success = false,
                    Message = "ITMS is not configured. Set the ITMS Server URL and API key in Settings or environment variables (ITMS_URL, ITMS_API_KEY)."
                };
            }

            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri baseUri))
            {
                return new ItmsSubmitResult
                {
                    Success = false,
                    Message = "Invalid ITMS Server URL: \"" + baseUrl + "\". Please enter a valid HTTP or HTTPS address."
                };
            }

            var endpoint = baseUrl + "/api/devices/requests";
            var requestId = detection.SubmissionId;
            var jsonPayload = ItmsPayload.BuildInspectionPayload(detection, requestId);

            try
            {
                // Force TLS 1.2 compatibility on .NET 4.7.2
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }

                using (var client = _customHandler != null ? new HttpClient(_customHandler, false) : new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(15);
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "BBTech-LaptopTool/" + (string.IsNullOrEmpty(detection.ToolVersion) ? "1.0.0" : detection.ToolVersion));
                    client.DefaultRequestHeaders.TryAddWithoutValidation("x-itms-api-key", apiKey);

                    var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

                    using (var response = await client.PostAsync(endpoint, content).ConfigureAwait(false))
                    {
                        var responseBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                        if (response.IsSuccessStatusCode)
                        {
                            long reqNo = 0;
                            string devId = "";
                            string status = "";

                            var reqNoMatch = Regex.Match(responseBody, @"""request_no""\s*:\s*(\d+)");
                            if (reqNoMatch.Success) long.TryParse(reqNoMatch.Groups[1].Value, out reqNo);

                            var itemIdMatch = Regex.Match(responseBody, @"""item_id""\s*:\s*""([^""]+)""");
                            if (itemIdMatch.Success) devId = itemIdMatch.Groups[1].Value;

                            var statusMatch = Regex.Match(responseBody, @"""status""\s*:\s*""([^""]+)""");
                            if (statusMatch.Success) status = statusMatch.Groups[1].Value;

                            string msg = reqNo > 0
                                ? (status == "already_received" ? "Already received by ITMS as Request #" + reqNo : "Queued in ITMS as Request #" + reqNo)
                                : "Successfully received by ITMS.";

                            return new ItmsSubmitResult
                            {
                                Success = true,
                                RequestNo = reqNo,
                                RequestId = requestId,
                                DeviceId = devId,
                                Status = status,
                                Message = msg
                            };
                        }

                        if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                        {
                            return new ItmsSubmitResult
                            {
                                Success = false,
                                RequestId = requestId,
                                Message = "ITMS authentication failed. Verify the API key in Settings."
                            };
                        }

                        if ((int)response.StatusCode == 400 || (int)response.StatusCode == 413 || (int)response.StatusCode == 422)
                        {
                            var errMsgMatch = Regex.Match(responseBody, @"""error""\s*:\s*""([^""]+)""");
                            string errDetail = errMsgMatch.Success ? errMsgMatch.Groups[1].Value : "Validation rejected by ITMS.";
                            return new ItmsSubmitResult
                            {
                                Success = false,
                                RequestId = requestId,
                                Message = "ITMS validation failed: " + errDetail
                            };
                        }

                        return new ItmsSubmitResult
                        {
                            Success = false,
                            RequestId = requestId,
                            Message = "ITMS responded with HTTP " + (int)response.StatusCode + " (" + response.ReasonPhrase + ")."
                        };
                    }
                }
            }
            catch (TaskCanceledException)
            {
                return new ItmsSubmitResult
                {
                    Success = false,
                    RequestId = requestId,
                    Message = "Connection timed out connecting to ITMS (" + baseUrl + "). Check your network and try again."
                };
            }
            catch (HttpRequestException ex)
            {
                return new ItmsSubmitResult
                {
                    Success = false,
                    RequestId = requestId,
                    Message = "Network error connecting to ITMS: " + ex.Message
                };
            }
            catch (Exception ex)
            {
                return new ItmsSubmitResult
                {
                    Success = false,
                    RequestId = requestId,
                    Message = "Unexpected submission error: " + ex.Message
                };
            }
        }
    }

    /// <summary>
    /// Future synchronisation of the laptop's local QC history to ITMS.
    /// </summary>
    public interface ISyncService
    {
        bool IsEnabled { get; }
        Task<Storage.SyncRecord> SyncInspectionAsync(Storage.DeviceRecord device, Storage.InspectionView inspection, Storage.SyncRecord current);
    }

    public sealed class LocalOnlySyncService : ISyncService
    {
        public bool IsEnabled => false;

        public Task<Storage.SyncRecord> SyncInspectionAsync(Storage.DeviceRecord device, Storage.InspectionView inspection, Storage.SyncRecord current) =>
            Task.FromResult(current);
    }

    public static class ItmsPayload
    {
        /// <summary>The JSON body agreed for ITMS (the eight primary fields).</summary>
        public static string Build(DetectionResult detection) => JsonWriter.Serialize(DetectionExporter.ToItmsObject(detection));

        /// <summary>
        /// Builds a compact, high-efficiency UTF-8 inspection payload designed specifically
        /// for single-screen QR codes scannable by physical 2D barcode scanners and cameras.
        /// Retains all essential ITMS Contract v1.0 fields while stripping verbose diagnostic dumps.
        /// Typical size: 500-750 bytes (fits comfortably in QR Version 13-16).
        /// </summary>
        public static string BuildCompactInspectionPayload(
            DetectionResult detection,
            string requestId,
            string testedBy = null,
            string overallResult = "DETECTED")
        {
            var d = detection ?? new DetectionResult();

            string brand = !string.IsNullOrWhiteSpace(d.Brand) ? d.Brand : "Unknown Brand";
            string model = !string.IsNullOrWhiteSpace(d.Model) ? d.Model : "Unknown Model";
            string serial = !string.IsNullOrWhiteSpace(d.System?.SerialNumber) ? d.System.SerialNumber : DetectionResult.Unknown;

            // 1. Device object (Canonical ITMS Contract)
            var dev = new JsonObject
            {
                { "brand", brand },
                { "model", model },
            };

            if (!string.IsNullOrWhiteSpace(d.ModelNumber) && d.ModelNumber != DetectionResult.Unknown)
                dev.Add("model_number", d.ModelNumber.Trim());

            dev.Add("serial_number", serial);

            if (!string.IsNullOrWhiteSpace(d.System?.SystemUuid))
                dev.Add("system_uuid", d.System.SystemUuid);

            if (!string.IsNullOrWhiteSpace(d.System?.BoardSerial))
                dev.Add("board_serial", d.System.BoardSerial);

            if (!string.IsNullOrWhiteSpace(d.Cpu))
                dev.Add("cpu", d.Cpu);

            if (!string.IsNullOrWhiteSpace(d.Generation))
                dev.Add("generation", d.Generation);

            if (!string.IsNullOrWhiteSpace(d.Ram))
                dev.Add("ram", d.Ram);

            if (!string.IsNullOrWhiteSpace(d.Storage))
                dev.Add("storage", d.Storage);

            if (!string.IsNullOrWhiteSpace(d.BatteryHealth))
                dev.Add("battery_health", d.BatteryHealth);

            // SSD health for quick lookup in ITMS: the health of the Windows system disk (evidence-based, see
            // StorageOrdering), never the "first" drive by position. Only measured values are sent; a missing
            // assessment is "Unknown", never a default percentage or a default "healthy" word.
            var primeDisk = StorageOrdering.Primary(d.StorageDevices);
            string ssdHealthText = SsdHealthTextFor(d.SsdHealth, primeDisk);

            if (!string.IsNullOrWhiteSpace(ssdHealthText))
            {
                dev.Add("ssd_health", ssdHealthText);
            }

            // 2. Root Payload
            var root = new JsonObject
            {
                { "schema_version", "1.0" },
                { "request_id", !string.IsNullOrEmpty(requestId) ? requestId : (d.SubmissionId ?? Guid.NewGuid().ToString("D")) },
                { "source", "bbtech-qr-import" },
                { "inspection_date", d.DetectedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                { "overall_result", overallResult ?? "DETECTED" },
            };

            if (!string.IsNullOrWhiteSpace(testedBy))
                root.Add("tested_by", testedBy);

            root.Add("device", dev);

            // 3. Primary Storage Device Summary
            if (primeDisk != null)
            {
                var diskObj = new JsonObject
                {
                    // The drive's own model text; never an invented "Internal SSD" (the type may be unknown).
                    { "model", !string.IsNullOrWhiteSpace(primeDisk.Model) ? primeDisk.Model : DetectionResult.Unknown },
                    { "capacity_label", primeDisk.CapacityLabel ?? d.Storage ?? "" },
                };
                // 2.13: what the drive is, when known (SSD or HDD, NVMe or SATA). Never a default.
                if (!string.IsNullOrEmpty(primeDisk.MediaType)) diskObj.Add("media_type", primeDisk.MediaType);
                if (!string.IsNullOrEmpty(primeDisk.InterfaceOrBus)) diskObj.Add("interface", primeDisk.InterfaceOrBus);
                if (!string.IsNullOrEmpty(primeDisk.Kind)) diskObj.Add("storage_type", primeDisk.Kind);
                if (primeDisk.IsSystemDisk.HasValue) diskObj.Add("is_system_disk", primeDisk.IsSystemDisk.Value);
                int? hp = primeDisk.HealthPercent ?? (primeDisk.WearPercentUsed.HasValue ? Math.Max(0, 100 - primeDisk.WearPercentUsed.Value) : (int?)null);
                if (hp.HasValue) diskObj.Add("health_percent", hp.Value);
                diskObj.Add("health_assessment", SsdHealthStatusText.Normalize(primeDisk.HealthAssessment));

                // The other internal drives, each with only what it is (the code must stay small).
                var all = new List<object> { diskObj };
                foreach (var other in StorageOrdering.SystemDiskFirst(d.StorageDevices).Where(x => x != primeDisk && !x.IsExternal))
                {
                    var o = new JsonObject { { "capacity_label", other.CapacityLabel ?? "" } };
                    if (!string.IsNullOrEmpty(other.InterfaceOrBus)) o.Add("interface", other.InterfaceOrBus);
                    if (!string.IsNullOrEmpty(other.Kind)) o.Add("storage_type", other.Kind);
                    all.Add(o);
                }
                root.Add("storage_devices", all);
            }

            // 2.13: the memory summary and each module's size, generation and speed (no makers: the code must stay small).
            if (d.Memory?.Modules != null && d.Memory.Modules.Count > 0)
            {
                var mem = new JsonObject { { "total_bytes", d.Memory.TotalBytes }, { "populated_slots", d.Memory.PopulatedSlots } };
                if (d.Memory.TotalSlots.HasValue) { mem.Add("total_slots", d.Memory.TotalSlots.Value); mem.Add("empty_slots", d.Memory.EmptySlots ?? 0); }
                string generation = BBTech.Core.Parsing.HardwareFacts.MemoryGenerationOf(d.Memory);
                if (generation.Length > 0) mem.Add("type", generation);
                int speed = BBTech.Core.Parsing.HardwareFacts.OperatingSpeedOf(d.Memory);
                if (speed > 0) mem.Add("speed_mhz", speed);
                mem.Add("modules", d.Memory.Modules.Select(m =>
                {
                    var o = new JsonObject { { "capacity_bytes", m.CapacityBytes } };
                    if (!string.IsNullOrEmpty(m.Type)) o.Add("type", m.Type);
                    if (m.SpeedMhz > 0) o.Add("speed_mhz", m.SpeedMhz);
                    return (object)o;
                }).ToList());
                root.Add("memory_details", mem);
            }

            return JsonWriter.Serialize(root, indent: false);
        }

        /// <summary>
        /// The "ssd_health" text sent to ITMS: "&lt;percent&gt;% (&lt;status&gt;)" when a health percentage was measured
        /// (or derived from measured wear), otherwise the status alone. The status is always one of
        /// Healthy / Warning / Critical / Unknown / Not Supported / Read Error; labels stored by older versions
        /// ("OPTIMAL", "GOOD", "FAILED") are rewritten, and placeholders such as "Operational" become "Unknown".
        /// No percentage is ever invented.
        /// </summary>
        /// <param name="detectionSsdHealth">DetectionResult.SsdHealth (already describes the system disk when set by the SSD health engine).</param>
        /// <param name="primeDisk">The system disk (StorageOrdering.Primary), used when the detection has no SSD health text.</param>
        public static string SsdHealthTextFor(string detectionSsdHealth, StorageDevice primeDisk)
        {
            string text = (detectionSsdHealth ?? "").Trim();
            if (text.Length > 0 && !text.Equals(DetectionResult.Unknown, StringComparison.OrdinalIgnoreCase))
            {
                var withLabel = System.Text.RegularExpressions.Regex.Match(text, @"^(\d{1,3})\s*%\s*\((.*)\)$");
                if (withLabel.Success) return withLabel.Groups[1].Value + "% (" + SsdHealthStatusText.Normalize(withLabel.Groups[2].Value) + ")";
                var percentOnly = System.Text.RegularExpressions.Regex.Match(text, @"^(\d{1,3})\s*%$");
                if (percentOnly.Success) return percentOnly.Groups[1].Value + "%";
                return SsdHealthStatusText.Normalize(text);
            }

            if (primeDisk == null) return SsdHealthStatusText.Unknown;
            string label = SsdHealthStatusText.Normalize(primeDisk.HealthAssessment);
            int? hp = primeDisk.HealthPercent
                ?? (primeDisk.WearPercentUsed.HasValue ? Math.Max(0, Math.Min(100, 100 - primeDisk.WearPercentUsed.Value)) : (int?)null);
            return hp.HasValue ? hp.Value + "% (" + label + ")" : label;
        }

        /// <summary>Builds the full inspection payload complying with ITMS contract version 1.0.</summary>
        public static string BuildInspectionPayload(
            DetectionResult detection,
            string requestId,
            string testedBy = null,
            string overallResult = "DETECTED",
            IEnumerable<TestItem> testItems = null,
            PhysicalConditionDetails condition = null,
            AccessoryDetails accessories = null,
            bool indent = true,
            JsonObject traceability = null,
            string salesChannel = null,
            string updatesRequestId = null)
        {
            var d = detection ?? new DetectionResult();
            var deviceObj = DetectionExporter.ToItmsObject(d);
            deviceObj.Add("serial_number", string.IsNullOrWhiteSpace(d.System?.SerialNumber) ? DetectionResult.Unknown : d.System.SerialNumber);
            if (!string.IsNullOrWhiteSpace(d.System?.SystemUuid))
                deviceObj.Add("system_uuid", d.System.SystemUuid);
            else if (indent)
                deviceObj.Add("system_uuid", "");

            if (!string.IsNullOrWhiteSpace(d.System?.BoardSerial))
                deviceObj.Add("board_serial", d.System.BoardSerial);
            else if (indent)
                deviceObj.Add("board_serial", "");

            var root = new JsonObject
            {
                { "schema_version", "1.0" },
                { "request_id", !string.IsNullOrEmpty(requestId) ? requestId : d.SubmissionId },
                { "source", "bbtech-laptop-tool" },
                { "tool_version", d.ToolVersion ?? "1.0.0" },
                { "inspection_date", d.DetectedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                { "inspection_time", d.DetectedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture) },
                { "overall_result", overallResult ?? "DETECTED" },
            };

            if (!string.IsNullOrEmpty(testedBy)) root.Add("tested_by", testedBy);
            // 2.13: the sales channel QC chose, under the name of the ITMS field it fills (FC/SHP). Left out when QC has
            // not chosen one: ITMS then asks its reviewer, exactly as before. Never a default.
            string channel = BBTech.Core.Testing.SalesChannels.Normalize(salesChannel);
            if (channel != null) root.Add("fc_shp", channel);
            // 2.14: this request replaces an earlier one of the same laptop (the employee chose "Update the request in
            // ITMS"). ITMS puts it in the place of that request when it is still waiting, and marks it as an update.
            if (!string.IsNullOrWhiteSpace(updatesRequestId) && updatesRequestId.Trim() != requestId) root.Add("updates_request_id", updatesRequestId.Trim());

            root.Add("device", deviceObj);

            // 1. System Identity
            var sysObj = new JsonObject();
            void AddSys(string key, string val)
            {
                if (indent)
                {
                    sysObj.Add(key, val ?? "");
                }
                else if (!string.IsNullOrWhiteSpace(val) && !BrandCatalog.IsPlaceholder(val))
                {
                    sysObj.Add(key, val);
                }
            }
            AddSys("manufacturer", d.System?.RawManufacturer);
            AddSys("model", d.System?.RawModel);
            AddSys("system_family", d.System?.SystemFamily);
            AddSys("product_version", d.System?.ProductVersion);
            AddSys("product_code", d.System?.ProductCode);
            AddSys("system_sku", d.System?.SystemSku);
            AddSys("serial_number", d.System?.SerialNumber);
            AddSys("system_uuid", d.System?.SystemUuid);
            AddSys("board_serial", d.System?.BoardSerial);
            AddSys("bios_version", d.System?.BiosVersion);
            AddSys("bios_release_date", d.System?.BiosReleaseDate);
            AddSys("firmware_asset_tag", d.System?.FirmwareAssetTag);
            AddSys("computer_name", d.System?.ComputerName);
            AddSys("chassis_type", d.System?.ChassisType);
            if (d.System?.IsPortable.HasValue == true) sysObj.Add("is_portable", d.System.IsPortable.Value);
            else if (indent) sysObj.Add("is_portable", null);
            AddSys("os", d.System?.OperatingSystem);
            AddSys("operating_system", d.System?.OperatingSystem);
            root.Add("system_details", sysObj);

            // 2. CPU Details
            root.Add("cpu_details", new JsonObject
            {
                { "full_name", d.CpuDetails?.FullName ?? "" },
                { "vendor", d.CpuDetails?.Vendor ?? "" },
                { "model_code", d.CpuDetails?.ModelCode ?? "" },
                { "cores", d.CpuDetails?.Cores ?? 0 },
                { "threads", d.CpuDetails?.LogicalProcessors ?? 0 },
                { "max_clock_mhz", d.CpuDetails?.MaxClockMhz ?? 0 },
            });

            // 3. Memory Details
            var memObj = new JsonObject
            {
                { "total_bytes", d.Memory?.TotalBytes ?? 0 },
                { "from_modules", d.Memory?.FromModules ?? false },
            };
            // 2.13: slots, generation and speed as the laptop reports them. A total the laptop does not report is left
            // out (ITMS then says "Not reported"); it is never a guess.
            if (d.Memory != null && d.Memory.Modules != null && d.Memory.Modules.Count > 0)
            {
                memObj.Add("populated_slots", d.Memory.PopulatedSlots);
                if (d.Memory.TotalSlots.HasValue) { memObj.Add("total_slots", d.Memory.TotalSlots.Value); memObj.Add("empty_slots", d.Memory.EmptySlots ?? 0); }
                memObj.Add("type", BBTech.Core.Parsing.HardwareFacts.MemoryGenerationOf(d.Memory));
                memObj.Add("speed_mhz", BBTech.Core.Parsing.HardwareFacts.OperatingSpeedOf(d.Memory));
            }
            if (d.Memory?.Modules != null)
            {
                memObj.Add("modules", d.Memory.Modules.Select(m => new JsonObject
                {
                    { "capacity_bytes", m.CapacityBytes },
                    { "speed_mhz", m.SpeedMhz },
                    { "rated_speed_mhz", m.RatedMts },
                    { "configured_speed_mhz", m.ConfiguredMts },
                    { "type", m.Type },
                    { "slot", m.Slot },
                    { "manufacturer", m.Manufacturer },
                    { "part_number", m.PartNumber },
                }).ToList());
            }
            root.Add("memory_details", memObj);
            if (d.StorageDevices != null) root.Add("storage_device_count", BBTech.Core.Parsing.HardwareFacts.InternalDriveCount(d.StorageDevices));

            // 4. Storage Devices: the Windows system disk first (by evidence: IsSystemDisk, see StorageOrdering),
            //    every other drive in detection order. The health assessment is one of the six status words.
            if (d.StorageDevices != null)
            {
                root.Add("storage_devices", StorageOrdering.SystemDiskFirst(d.StorageDevices).Select(s =>
                {
                    string diag = s.DiagnosticDetails;
                    if (!indent && diag != null && diag.Length > 140)
                    {
                        diag = diag.Substring(0, 137) + "...";
                    }

                    var driveObj = new JsonObject
                    {
                        { "model", s.Model },
                        { "capacity_bytes", s.CapacityBytes },
                        { "capacity_label", s.CapacityLabel },
                        { "media_type", s.MediaType },
                        { "bus_type", s.BusType },
                        { "interface", s.InterfaceOrBus },
                        { "storage_type", s.Kind },
                        { "manufacturer", s.Manufacturer },
                        { "firmware_version", s.FirmwareVersion },
                        { "serial_number", s.SerialNumber },
                        { "partitions_summary", s.PartitionsSummary },
                        { "windows_health", s.WindowsHealth },
                        { "is_external", s.IsExternal },
                        { "is_system_disk", (object)s.IsSystemDisk },
                        { "device_id", s.DeviceId },
                        { "wear_percent", (object)s.WearPercentUsed },
                        { "power_on_hours", (object)s.PowerOnHours },
                        { "temperature_c", (object)s.TemperatureC },
                        { "health_percent", (object)s.HealthPercent },
                        { "performance_percent", (object)s.PerformancePercent },
                        { "health_assessment", SsdHealthStatusText.Normalize(s.HealthAssessment) },
                        { "diagnostic_details", diag },
                        { "health_source", s.HealthSource },
                    };

                    if (indent || !string.IsNullOrEmpty(s.PowerOnTime)) driveObj.Add("power_on_time", s.PowerOnTime);
                    if (indent || !string.IsNullOrEmpty(s.Temperature)) driveObj.Add("temperature", s.Temperature);

                    return driveObj;
                }).ToList());
            }

            // 5. Battery Details
            root.Add("battery_details", new JsonObject
            {
                { "present", d.Battery?.Present ?? false },
                { "battery_count", d.Battery?.BatteryCount ?? 0 },
                { "name", d.Battery?.Name ?? "" },
                { "manufacturer", d.Battery?.Manufacturer ?? "" },
                { "chemistry", d.Battery?.Chemistry ?? "" },
                { "power_state", d.Battery?.PowerState ?? "" },
                { "design_capacity_mwh", (object)d.Battery?.DesignCapacityMWh },
                { "full_charge_capacity_mwh", (object)d.Battery?.FullChargeCapacityMWh },
                { "current_capacity_mwh", (object)d.Battery?.CurrentCapacityMWh },
                { "charge_percent", (object)d.Battery?.ChargePercent },
                { "cycle_count", (object)d.Battery?.CycleCount },
                { "health_percent", (object)d.Battery?.HealthPercent },
                { "ac_adapter_connected", (object)d.Battery?.AcAdapterConnected },
                { "charging_status", d.Battery?.ChargingStatus ?? "" },
                { "source", d.Battery?.Source ?? "" },
            });

            // 6. Graphics
            if (d.Gpus != null)
            {
                root.Add("gpus", d.Gpus.Select(g => new JsonObject
                {
                    { "name", g.Name },
                    { "manufacturer", g.Manufacturer },
                    { "dedicated_vram_bytes", (object)g.DedicatedVramBytes },
                    { "dedicated_vram_label", g.DedicatedVramLabel },
                    { "driver_version", g.DriverVersion },
                }).ToList());
            }

            // 7. Display
            root.Add("display", new JsonObject
            {
                { "display_count", d.Display?.DisplayCount ?? 1 },
                { "resolution", d.Display?.Resolution ?? "" },
                { "refresh_rate_hz", (object)d.Display?.RefreshRateHz },
                { "physical_size_inches", (object)d.Display?.PhysicalSizeInches },
                { "panel_model", d.Display?.PanelModel ?? "" },
                { "touchscreen", (object)d.Display?.TouchscreenSupported },
                { "pen", (object)d.Display?.PenSupported },
            });

            // 8. Peripherals & Firmware Security
            var periphObj = new JsonObject();
            void AddPeriph(string key, object val)
            {
                if (indent) periphObj.Add(key, val ?? "");
                else if (val is string s && !string.IsNullOrWhiteSpace(s)) periphObj.Add(key, s);
                else if (val != null && !(val is string)) periphObj.Add(key, val);
            }
            AddPeriph("webcam", d.Peripherals?.WebcamName);
            AddPeriph("microphone", d.Peripherals?.MicrophoneName);
            AddPeriph("speaker", d.Peripherals?.SpeakerName);
            AddPeriph("wifi_adapter", d.Peripherals?.WifiAdapter);
            AddPeriph("bluetooth_adapter", d.Peripherals?.BluetoothAdapter);
            AddPeriph("ethernet_adapter", d.Peripherals?.EthernetAdapter);
            AddPeriph("fingerprint_reader", d.Peripherals?.FingerprintReader);
            AddPeriph("tpm_present", (object)d.Peripherals?.TpmPresent);
            AddPeriph("tpm_version", d.Peripherals?.TpmVersion);
            AddPeriph("secure_boot_enabled", (object)d.Peripherals?.SecureBootEnabled);
            root.Add("peripherals", periphObj);

            // 9. Physical Condition
            var cond = condition ?? d.Condition;
            if (cond != null && cond.HasValues)
            {
                root.Add("condition", new JsonObject
                {
                    { "grade", cond.Grade ?? "" },
                    { "screen", cond.ScreenCondition ?? "" },
                    { "lid_cover", cond.LidCover ?? "" },
                    { "palm_rest", cond.PalmRest ?? "" },
                    { "keyboard", cond.KeyboardCondition ?? "" },
                    { "bottom_cover", cond.BottomCover ?? "" },
                    { "hinges", cond.Hinges ?? "" },
                    { "missing_screws", cond.MissingScrews ?? "" },
                    { "rubber_feet", cond.RubberFeet ?? "" },
                    { "port_damage", cond.PortDamage ?? "" },
                    { "missing_keys", cond.MissingKeys ?? "" },
                    { "notes", cond.Notes ?? "" },
                });
            }
            else if (indent)
            {
                root.Add("condition", new JsonObject());
            }

            // 10. Accessories
            var acc = accessories ?? d.Accessories;
            if (acc != null && acc.HasValues)
            {
                root.Add("accessories", new JsonObject
                {
                    { "charger_included", (object)acc.ChargerIncluded },
                    { "charger_manufacturer", acc.ChargerManufacturer ?? "" },
                    { "charger_model", acc.ChargerModel ?? "" },
                    { "charger_wattage", (object)acc.ChargerWattage },
                    { "charger_voltage", (object)acc.ChargerVoltage },
                    { "charger_amperage", (object)acc.ChargerAmperage },
                    { "connector_type", acc.ConnectorType ?? "" },
                    { "bag_included", (object)acc.BagIncluded },
                    { "stylus_included", (object)acc.StylusIncluded },
                    { "dongle_included", (object)acc.DongleIncluded },
                    { "notes", acc.Notes ?? "" },
                });
            }
            else if (indent)
            {
                root.Add("accessories", new JsonObject());
            }

            // 11. Individual QC Tests
            if (testItems != null)
            {
                root.Add("tests", testItems.Select(t => new JsonObject
                {
                    { "test_id", t.Kind.ToString() },
                    { "name", t.Name },
                    { "status", t.StateLabel },
                    { "required", t.Required },
                    { "mandatory", t.Mandatory },
                    { "notes", t.Notes ?? "" },
                    { "completed_at", t.CompletedAt.HasValue ? t.CompletedAt.Value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) : null },
                }).ToList());
            }

            // 12. Field Qualities
            if (d.FieldQualities != null && d.FieldQualities.Count > 0)
            {
                root.Add("field_qualities", d.FieldQualities.Select(q => new JsonObject
                {
                    { "field", q.FieldName },
                    { "status", q.Status },
                    { "source", q.Source },
                    { "reason", q.Reason },
                }).ToList());
            }

            // 13. Backwards-compatible "details" block (only if indent == true)
            if (indent)
            {
                root.Add("details", new JsonObject
                {
                    { "os", d.System?.OperatingSystem ?? "" },
                    { "bios_version", d.System?.BiosVersion ?? "" },
                    { "product_code", d.System?.ProductCode ?? "" },
                    { "warnings", d.Warnings ?? new List<string>() }
                });
            }

            // 14. BBTech traceability: permanent device id, lifecycle, technical inventory (raw values + sources),
            //     full test / repair / software / QC history. See ItmsTraceability.
            if (traceability != null)
            {
                root.Add("bbtech_traceability", traceability);
                root.Add("traceability_sha256", ItmsTraceability.Sha256(traceability));
            }

            return JsonWriter.Serialize(root, indent);
        }
    }
}
