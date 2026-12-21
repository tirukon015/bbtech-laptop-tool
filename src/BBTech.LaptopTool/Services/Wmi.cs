using System;
using System.Collections.Generic;
using System.Management;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.Services
{
    /// <summary>Why a query returned nothing: it failed (Status is a CollectionStatus), or null when it simply had no rows.</summary>
    public sealed class WmiFailure
    {
        public string Status { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>Read-only WMI queries that never throw.</summary>
    public static class Wmi
    {
        // One connection per WMI namespace for the whole run. Every query used to connect to its namespace again
        // (a local RPC connection and a security check each time); a detection makes about thirty queries.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ManagementScope> Scopes =
            new System.Collections.Concurrent.ConcurrentDictionary<string, ManagementScope>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Connects the namespaces a detection reads. Best effort; a failure only means the first query connects itself.</summary>
        public static void Warm()
        {
            foreach (string scope in new[] { @"root\cimv2", @"root\Microsoft\Windows\Storage", @"root\wmi" })
            {
                try { Connected(scope); } catch (Exception) { }
            }
        }

        private static ManagementScope Connected(string scope) => Scopes.GetOrAdd(scope, s => { var m = new ManagementScope(s); m.Connect(); return m; });

        // The same question asked by two detection stages within a few seconds is sent to Windows once.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Tuple<DateTime, Lazy<List<ManagementBaseObject>>>> Recent =
            new System.Collections.Concurrent.ConcurrentDictionary<string, Tuple<DateTime, Lazy<List<ManagementBaseObject>>>>(StringComparer.Ordinal);

        /// <summary>
        /// <see cref="Query(string,string,int)"/> for a question that several stages of one detection ask: stages that
        /// ask within <paramref name="seconds"/> of each other share one answer. A later detection asks Windows again.
        /// </summary>
        public static List<ManagementBaseObject> Shared(string wql, string scope = @"root\cimv2", int timeoutSeconds = 5, int seconds = 5)
        {
            string key = scope + "|" + wql;
            var now = DateTime.UtcNow;
            var entry = Recent.AddOrUpdate(key,
                k => Tuple.Create(now, new Lazy<List<ManagementBaseObject>>(() => Query(wql, scope, timeoutSeconds))),
                (k, old) => (now - old.Item1).TotalSeconds <= seconds ? old : Tuple.Create(now, new Lazy<List<ManagementBaseObject>>(() => Query(wql, scope, timeoutSeconds))));
            return entry.Item2.Value;
        }

        public static List<ManagementBaseObject> Query(string wql, string scope = @"root\cimv2", int timeoutSeconds = 5) =>
            Query(wql, out _, scope, timeoutSeconds);

        /// <summary>The same query, also telling whether it failed (an empty list alone does not say that the part is missing).</summary>
        public static List<ManagementBaseObject> Query(string wql, out WmiFailure failure, string scope = @"root\cimv2", int timeoutSeconds = 5)
        {
            failure = null;
            var list = new List<ManagementBaseObject>();
            try
            {
                // Forward-only: the rows are read once, so Windows need not keep them for a second pass.
                var options = new EnumerationOptions { Timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)), ReturnImmediately = true, Rewindable = false };
                using (var searcher = new ManagementObjectSearcher(Connected(scope), new ObjectQuery(wql), options))
                    foreach (ManagementBaseObject o in searcher.Get()) list.Add(o);
            }
            catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
            {
                failure = new WmiFailure { Status = BBTech.Core.Models.CollectionStatus.PermissionDenied, Detail = "WMI access denied" };
                AppLog.Warn("WMI access denied: " + wql);
            }
            catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.NotSupported || ex.ErrorCode == ManagementStatus.InvalidClass || ex.ErrorCode == ManagementStatus.InvalidNamespace)
            {
                failure = new WmiFailure { Status = BBTech.Core.Models.CollectionStatus.Unsupported, Detail = "WMI: " + ex.ErrorCode };
                AppLog.Warn("WMI not supported here: " + wql);
            }
            catch (Exception ex)
            {
                Scopes.TryRemove(scope, out _);   // the next query connects again (the WMI service may have restarted)
                failure = new WmiFailure { Status = BBTech.Core.Models.CollectionStatus.CollectionError, Detail = "WMI: " + ex.GetType().Name };
                AppLog.Warn("WMI query failed: " + wql, ex);
            }
            return list;
        }

        public static string Str(ManagementBaseObject o, string prop)
        {
            try { return (o[prop] ?? "").ToString().Trim(); }
            catch { return ""; } // property missing on older Windows versions
        }

        public static long Long(ManagementBaseObject o, string prop)
        {
            try { var v = o[prop]; return v == null ? 0 : Convert.ToInt64(v); }
            catch { return 0; }
        }

        public static int Int(ManagementBaseObject o, string prop)
        {
            try { var v = o[prop]; return v == null ? 0 : Convert.ToInt32(v); }
            catch { return 0; }
        }

        public static object Raw(ManagementBaseObject o, string prop)
        {
            try { return o[prop]; } catch { return null; }
        }
    }
}
