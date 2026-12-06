using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BBTech.Core.Records
{
    public sealed class RecoveryReport
    {
        public int OnServer { get; set; }
        public int Restored { get; set; }
        public int AlreadyPresent { get; set; }
        public List<string> Problems { get; } = new List<string>();
        public string Summary => "Restored " + Restored + " of " + OnServer + " inspection record(s) from the bbtech Inspection Hub" +
                                 (AlreadyPresent > 0 ? " (" + AlreadyPresent + " were already on the USB)" : "") +
                                 (Problems.Count > 0 ? "; " + Problems.Count + " could not be restored" : "") + ".";
    }

    /// <summary>
    /// Brings a USB's inspection history back from the server after it was formatted or replaced. Only records the
    /// server holds a receipt for can come back; each is checked against the hash the server listed before it is
    /// written. Records that existed only on the erased USB are gone and are not invented.
    /// </summary>
    public static class UsbRecovery
    {
        public static async Task<RecoveryReport> RestoreHistoryAsync(PlatformSyncClient client, UsbRecordStore store, CancellationToken ct = default(CancellationToken))
        {
            var report = new RecoveryReport();
            var manifest = await client.ManifestAsync(ct).ConfigureAwait(false);
            report.OnServer = manifest.Count;
            foreach (var (id, revision, sha) in manifest.OrderBy(m => m.Revision))
            {
                var existing = store.Find(id, revision);
                if (existing != null && existing.Record.Sha256 == sha) { report.AlreadyPresent++; continue; }
                try
                {
                    var rec = await client.DownloadAsync(id, revision, ct).ConfigureAwait(false);
                    if (!string.Equals(rec.Sha256, sha, StringComparison.Ordinal)) { report.Problems.Add(id + " r" + revision + ": hash differs from the server's list"); continue; }
                    store.Restore(rec);
                    report.Restored++;
                }
                catch (Exception ex) when (ex is SyncRefusedException || ex is FormatException || ex is System.Net.Http.HttpRequestException)
                {
                    report.Problems.Add(id + " r" + revision + ": " + ex.Message);
                }
            }
            return report;
        }
    }
}
