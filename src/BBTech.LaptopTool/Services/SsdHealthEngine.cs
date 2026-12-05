using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Models;
using BBTech.Core.Parsing;
using BBTech.Core.Storage;
using BBTech.LaptopTool.Detect;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// Native integrated SSD Health Detection Engine inside BBTech Laptop Tool.
    /// Uses HD Sentinel Pro as the underlying diagnostic engine where available,
    /// with automatic fallback to Windows Native NVMe SMART reliability diagnostics.
    /// </summary>
    public static class SsdHealthEngine
    {
        private static readonly object Sync = new object();
        private static SsdHealthEngineResult _lastCachedResult;
        private static DetectionResult _lastDetection;
        private static DateTime _lastInspectTime = DateTime.MinValue;

        /// <summary>An existing HD Sentinel XML report younger than this may be used by an automatic scan.</summary>
        private static readonly TimeSpan ExistingReportMaxAge = TimeSpan.FromMinutes(15);

        /// <summary>
        /// Inspects all installed physical drives and produces a unified SSD health assessment.
        /// <paramref name="forceRefresh"/> = a user-requested rescan: nothing cached is reused (no cached
        /// result, no HD Sentinel report already on disk, no health value left from the previous scan);
        /// every value shown afterwards was read by this scan.
        /// </summary>
        public static async Task<SsdHealthEngineResult> InspectAsync(DetectionResult detection, bool forceRefresh = false)
        {
            if (detection == null) detection = new DetectionResult();

            // An automatic scan may reuse a very recent result of the SAME detection; a rescan never does.
            // (The cache was previously shared across detections, so a new DETECT run within 30 s
            //  silently got the previous run's result and its own drives were never read.)
            if (SsdScanPolicy.CanReuseCachedResult(forceRefresh, _lastCachedResult != null, ReferenceEquals(_lastDetection, detection), _lastInspectTime, DateTime.Now))
            {
                return _lastCachedResult;
            }

            return await Task.Run(() =>
            {
                lock (Sync)
                {
                    try
                    {
                        AppLog.Info("SSD Health Engine inspection started" + (forceRefresh ? " (user-requested rescan: re-reading every drive)" : ""));

                        // 1. Ensure physical storage devices are discovered (a rescan re-discovers them, so a
                        //    swapped / removed drive is not reported from the previous scan).
                        if (forceRefresh || detection.StorageDevices == null || detection.StorageDevices.Count == 0)
                        {
                            var fresh = new DetectionResult();
                            StorageProvider.Fill(fresh);
                            if (fresh.StorageDevices.Count > 0 || detection.StorageDevices == null)
                            {
                                detection.StorageDevices = fresh.StorageDevices;
                                detection.Storage = fresh.Storage;
                            }
                        }

                        // A rescan shows only what it reads now: forget health values from the previous scan.
                        if (forceRefresh)
                        {
                            foreach (var dev in detection.StorageDevices) SsdScanPolicy.ClearMeasuredHealth(dev);
                        }

                        // 2. Direct native kernel NVMe Log Page 0x02 and ATA SMART diagnostics (< 5ms)
                        try
                        {
                            NativeStorageDiagnostics.QueryAll(detection.StorageDevices);
                        }
                        catch (Exception ex)
                        {
                            AppLog.Warn("SSD Health Engine: Native storage diagnostics failed", ex);
                        }

                        // 3. HD Sentinel persistent telemetry parsing (.sta daily records & .hdd NVMe logs)
                        try
                        {
                            var extraDirs = new List<string>();
                            try
                            {
                                string toolDir = ToolBundle.GetToolDir(ToolBundle.HdSentinel);
                                if (!string.IsNullOrEmpty(toolDir)) extraDirs.Add(toolDir);
                            }
                            catch { }
                            if (!string.IsNullOrEmpty(AppPaths.BaseDir))
                            {
                                extraDirs.Add(AppPaths.BaseDir);
                                extraDirs.Add(Path.Combine(AppPaths.BaseDir, "tools", "HDSentinel"));
                            }
                            HdSentinelDataService.TryEnrichAll(detection.StorageDevices, extraDirs);
                        }
                        catch (Exception ex)
                        {
                            AppLog.Warn("SSD Health Engine: HD Sentinel data service enrichment failed", ex);
                        }

                        // 4. Read Windows-native NVMe & SMART reliability counters (MSFT_StorageReliabilityCounter)
                        try
                        {
                            StorageProvider.ReadReliability(detection.StorageDevices);
                        }
                        catch (Exception ex)
                        {
                            AppLog.Warn("SSD Health Engine: Storage reliability counter query failed", ex);
                        }

                        // 5. Attempt HD Sentinel XML report if any internal solid-state drive is still missing health
                        List<HdSentinelDisk> hdsDisks = null;
                        string providerName = null;

                        bool needsHdSentinel = forceRefresh || detection.StorageDevices.Any(d => !d.IsExternal && !d.HealthPercent.HasValue);
                        if (needsHdSentinel)
                        {
                            try
                            {
                                var hdsOutcome = ExecuteHdSentinelReport(forceRefresh);
                                if (hdsOutcome.Success && hdsOutcome.Disks != null && hdsOutcome.Disks.Count > 0)
                                {
                                    hdsDisks = hdsOutcome.Disks;
                                    providerName = "HD Sentinel Pro (v6.30)";
                                    AppLog.Info(string.Format("SSD Health Engine: HD Sentinel report successfully acquired for {0} drive(s).", hdsDisks.Count));
                                }
                                else if (!string.IsNullOrEmpty(hdsOutcome.ErrorMessage))
                                {
                                    AppLog.Info("SSD Health Engine: HD Sentinel notice: " + hdsOutcome.ErrorMessage);
                                }
                            }
                            catch (Exception ex)
                            {
                                AppLog.Warn("SSD Health Engine: HD Sentinel query failed, utilizing Windows diagnostics", ex);
                            }
                        }

                        // 6. Correlate and normalize into unified SsdHealthEngineResult
                        var engineResult = SsdHealthMatcher.Correlate(detection.StorageDevices, hdsDisks, providerName, detection);

                        _lastCachedResult = engineResult;
                        _lastDetection = detection;
                        _lastInspectTime = DateTime.Now;
                        engineResult.ScannedAt = _lastInspectTime;

                        AppLog.Info(string.Format("SSD Health Engine inspection complete: {0} drive(s), overall status={1}",
                            engineResult.Disks.Count, engineResult.OverallStatus));

                        return engineResult;
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error("SSD Health Engine execution failed", ex);
                        return new SsdHealthEngineResult
                        {
                            Success = false,
                            SummaryMessage = "SSD health analysis encountered an unexpected error: " + ex.Message,
                            OverallStatus = SsdHealthStatus.Unknown,
                            ProviderUsed = "Diagnostic Fallback",
                        };
                    }
                }
            });
        }

        private sealed class HdSentinelRunOutcome
        {
            public bool Success { get; set; }
            public List<HdSentinelDisk> Disks { get; set; }
            public string ErrorMessage { get; set; }
        }

        private static HdSentinelRunOutcome ExecuteHdSentinelReport(bool userRequestedRescan)
        {
            string exePath = FindHdSentinelExecutable();
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
            {
                return new HdSentinelRunOutcome
                {
                    Success = false,
                    ErrorMessage = "HD Sentinel is not installed or bundled in this environment. Falling back to Windows Storage Reliability API.",
                };
            }

            string folder = Path.GetDirectoryName(exePath);

            // An automatic scan may use a recent XML report already in the tool folder; a user-requested rescan
            // never does (it runs HD Sentinel again). Entries are attached to drives by serial number only.
            string existingReport = userRequestedRescan ? null : FindAlternativeReport(folder, DateTime.MinValue);
            if (!string.IsNullOrEmpty(existingReport) && File.Exists(existingReport))
            {
                var fi = new FileInfo(existingReport);
                if (fi.Length > 100 && SsdScanPolicy.CanUseExistingReport(userRequestedRescan, fi.LastWriteTime, DateTime.Now, ExistingReportMaxAge))
                {
                    try
                    {
                        string content = File.ReadAllText(existingReport);
                        var disks = HdSentinelReportParser.Parse(content);
                        if (disks != null && disks.Count > 0)
                        {
                            return new HdSentinelRunOutcome { Success = true, Disks = disks };
                        }
                    }
                    catch { }
                }
            }

            string reportXml = AppPaths.NewTempFile(".xml");
            try
            {
                bool isAdmin = IsProcessElevated();
                if (!isAdmin)
                {
                    return new HdSentinelRunOutcome
                    {
                        Success = false,
                        ErrorMessage = "Running as standard user; using Windows Storage Reliability API for non-blocking SSD detection."
                    };
                }

                string args = string.Format("/SILENT /XMLREPORT \"{0}\" /QUIT", reportXml);
                // Only a report written by THIS run counts (small allowance for file-time resolution).
                DateTime launchedAt = DateTime.Now.AddSeconds(-2);

                var psi = new ProcessStartInfo(exePath, args)
                {
                    WorkingDirectory = folder,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };

                AppLog.Info("SSD Health Engine starting HD Sentinel (elevated/hidden)");
                using (var proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        return new HdSentinelRunOutcome { Success = false, ErrorMessage = "Failed to launch HD Sentinel process." };
                    }

                    // Poll for report file creation up to 2 seconds for fast, non-blocking detection
                    var sw = Stopwatch.StartNew();
                    while (sw.Elapsed < TimeSpan.FromSeconds(2))
                    {
                        if (File.Exists(reportXml) && new FileInfo(reportXml).Length > 100)
                        {
                            Thread.Sleep(150);
                            break;
                        }

                        string alt = FindAlternativeReport(folder, launchedAt);
                        if (!string.IsNullOrEmpty(alt) && File.Exists(alt) && new FileInfo(alt).Length > 100)
                        {
                            reportXml = alt;
                            break;
                        }

                        if (proc.HasExited && sw.Elapsed > TimeSpan.FromMilliseconds(500))
                        {
                            Thread.Sleep(150);
                            if (File.Exists(reportXml) && new FileInfo(reportXml).Length > 100) break;
                            break;
                        }

                        Thread.Sleep(100);
                    }
                }

                // If explicit target file was not generated, check working directory for default HDSentinel.xml or report.xml
                string resolvedReport = reportXml;
                if (!File.Exists(resolvedReport) || new FileInfo(resolvedReport).Length < 100)
                {
                    resolvedReport = FindAlternativeReport(Path.GetDirectoryName(exePath), launchedAt);
                }

                if (string.IsNullOrEmpty(resolvedReport) || !File.Exists(resolvedReport) || new FileInfo(resolvedReport).Length < 100)
                {
                    return new HdSentinelRunOutcome
                    {
                        Success = false,
                        ErrorMessage = "HD Sentinel completed without generating an XML report.",
                    };
                }

                string content = File.ReadAllText(resolvedReport);
                var disks = HdSentinelReportParser.Parse(content);
                return new HdSentinelRunOutcome
                {
                    Success = disks != null && disks.Count > 0,
                    Disks = disks,
                };
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) // UAC cancelled by user
            {
                return new HdSentinelRunOutcome
                {
                    Success = false,
                    ErrorMessage = "Administrator permission was declined for HD Sentinel. Using native Windows SMART diagnostics.",
                };
            }
            catch (Exception ex)
            {
                return new HdSentinelRunOutcome
                {
                    Success = false,
                    ErrorMessage = "HD Sentinel execution exception: " + ex.Message,
                };
            }
            finally
            {
                AppPaths.TryDelete(reportXml);
            }
        }

        private static string FindHdSentinelExecutable()
        {
            // 1. Check embedded tool bundle extraction or external tools/ directory next to EXE
            try
            {
                string toolDir = ToolBundle.GetToolDir(ToolBundle.HdSentinel);
                if (!string.IsNullOrEmpty(toolDir))
                {
                    string candidate = Path.Combine(toolDir, "HDSentinel.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch { }

            // 2. Check standard system installation locations
            var standardPaths = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Hard Disk Sentinel", "HDSentinel.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Hard Disk Sentinel", "HDSentinel.exe"),
                Path.Combine(AppPaths.BaseDir ?? "", "HDSentinel.exe"),
                Path.Combine(AppPaths.BaseDir ?? "", "tools", "HDSentinel", "HDSentinel.exe"),
            };

            foreach (var p in standardPaths)
            {
                if (File.Exists(p)) return p;
            }

            // 3. Check active running process
            try
            {
                var procs = Process.GetProcessesByName("HDSentinel");
                if (procs.Length > 0 && procs[0].MainModule != null)
                {
                    string procPath = procs[0].MainModule.FileName;
                    if (File.Exists(procPath)) return procPath;
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// A report file HD Sentinel may have written under its default name. Only files written at or after
        /// <paramref name="notBefore"/> are returned, so an old report left in the folder is not read as this
        /// run's result.
        /// </summary>
        private static string FindAlternativeReport(string folder, DateTime notBefore)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
            try
            {
                var candidates = new[]
                {
                    Path.Combine(folder, "HDSentinel.xml"),
                    Path.Combine(folder, "HDSData", "HDSentinel.xml"),
                    Path.Combine(folder, "HDSentinel_report.xml"),
                };
                foreach (var c in candidates)
                {
                    if (File.Exists(c) && new FileInfo(c).Length > 100 && new FileInfo(c).LastWriteTime >= notBefore) return c;
                }

                // Check newest report file created in last 60 seconds (and not before notBefore)
                var cutoff = DateTime.Now.AddSeconds(-60);
                if (notBefore > cutoff) cutoff = notBefore;
                var newest = Directory.GetFiles(folder, "*.xml", SearchOption.AllDirectories)
                    .Select(f => new FileInfo(f))
                    .Where(fi => fi.Length > 100 && fi.LastWriteTime >= cutoff)
                    .OrderByDescending(fi => fi.LastWriteTime)
                    .FirstOrDefault();

                return newest != null ? newest.FullName : null;
            }
            catch { return null; }
        }

        private static bool IsProcessElevated() => ElevationHelper.IsAdministrator;
    }
}
