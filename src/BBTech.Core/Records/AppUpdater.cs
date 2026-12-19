using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace BBTech.Core.Records
{
    /// <summary>A desktop release as the bbtech Inspection Hub describes it. The hash is computed by the Hub when the file is published.</summary>
    public sealed class ReleaseInfo
    {
        public string Version { get; set; }
        public string Channel { get; set; }
        public string Sha256 { get; set; }
        public long SizeBytes { get; set; }
        public string Notes { get; set; }
        public string PublishedAt { get; set; }
        /// <summary>The version this USB runs has been withdrawn by an administrator: the release offered is a rollback.</summary>
        public bool CurrentWithdrawn { get; set; }
    }

    public sealed class UpdateVerificationException : Exception
    {
        public UpdateVerificationException(string message) : base(message) { }
    }

    /// <summary>
    /// Installs desktop updates on the USB. A download is written to a staging folder and checked against the
    /// size and SHA-256 the Hub published; a file that does not match is deleted and never run. Installing keeps
    /// the replaced EXE as "&lt;name&gt;.previous" so the last version can be restored. Windows allows a running
    /// EXE to be renamed, so the new version takes effect at the next start. Every step is written to the
    /// update history on the USB.
    /// </summary>
    public sealed class AppUpdater
    {
        private readonly string _exePath;
        private readonly string _stagingRoot;
        private readonly string _historyFile;
        private readonly Func<DateTime> _clock;

        private readonly Func<string, BBTech.Core.Security.AuthenticodeResult> _inspect;

        /// <param name="inspect">How a program's digital signature is read; by default the full check, which on Windows includes the system's own verdict.</param>
        public AppUpdater(string exePath, string usbRoot, Func<DateTime> clock = null, Func<string, BBTech.Core.Security.AuthenticodeResult> inspect = null)
        {
            _inspect = inspect ?? (x => BBTech.Core.Security.Authenticode.Inspect(x));
            _exePath = Path.GetFullPath(exePath);
            _stagingRoot = Path.Combine(usbRoot, "updates");
            _historyFile = Path.Combine(_stagingRoot, "update-history.jsonl");
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        public string PreviousPath => _exePath + ".previous";
        public bool CanRollBack => File.Exists(PreviousPath);

        /// <summary>True when <paramref name="candidate"/> is a higher x.y.z version than <paramref name="current"/>.</summary>
        public static bool IsNewer(string candidate, string current) =>
            TryParse(candidate, out var a) && (!TryParse(current, out var b) || a > b);

        public static bool TryParse(string v, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(v)) return false;
            string s = v.Trim().TrimStart('v', 'V');
            int plus = s.IndexOfAny(new[] { '+', '-' });
            if (plus >= 0) s = s.Substring(0, plus);
            if (!Version.TryParse(s, out var p)) return false;
            version = new Version(p.Major, p.Minor, Math.Max(0, p.Build));
            return true;
        }

        private string StagedPath(ReleaseInfo r) => Path.Combine(_stagingRoot, Safe(r.Version), Path.GetFileName(_exePath));

        private static string Safe(string version)
        {
            if (!TryParse(version, out var v)) throw new UpdateVerificationException("The release has no valid version number.");
            return v.ToString(3);
        }

        /// <summary>Writes a download to the staging folder and verifies it. Returns the verified file path.</summary>
        public string Stage(Stream download, ReleaseInfo release)
        {
            if (release == null || string.IsNullOrEmpty(release.Sha256) || release.Sha256.Length != 64) throw new UpdateVerificationException("The release has no published SHA-256.");
            string final = StagedPath(release), temp = final + ".download";
            Directory.CreateDirectory(Path.GetDirectoryName(final));
            string hash; long size;
            using (var sha = SHA256.Create())
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var crypto = new CryptoStream(file, sha, CryptoStreamMode.Write))
            {
                // Never more than one block beyond the published size, so a wrong download cannot fill the USB.
                var block = new byte[81920]; int n; size = 0;
                while (size <= release.SizeBytes && (n = download.Read(block, 0, block.Length)) > 0) { crypto.Write(block, 0, n); size += n; }
                crypto.FlushFinalBlock();
                hash = Hex(sha.Hash);
            }
            if (size != release.SizeBytes || !string.Equals(hash, release.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(temp);
                Log("REJECTED", release.Version, "downloaded file does not match the published size and SHA-256");
                throw new UpdateVerificationException("The downloaded update does not match what the bbtech Inspection Hub published. It was deleted and not installed.");
            }
            // A signed program is replaced only by a program signed by the same publisher. (An unsigned program has no
            // publisher to compare with; the Hub's stable channel refuses unsigned files at publication.)
            string signer = "";
            var mine = File.Exists(_exePath) ? _inspect(_exePath) : null;
            if (mine != null && mine.Valid)
            {
                var next = _inspect(temp);
                if (!next.Valid || !next.IsBy(mine.Publisher))
                {
                    string why = !next.Signed ? "it is not digitally signed" : !next.Valid ? "its digital signature does not hold (" + next.Problem + ")" : "it is signed by \"" + next.Publisher + "\", not by \"" + mine.Publisher + "\"";
                    TryDelete(temp);
                    Log("REJECTED", release.Version, "signature: " + why);
                    throw new UpdateVerificationException("The update was not installed: " + why + ". This program is signed by " + mine.Publisher + " and only takes updates from the same publisher. The file was deleted.");
                }
                signer = "; signed by " + next.Publisher;
            }
            if (File.Exists(final)) File.Delete(final);
            File.Move(temp, final);
            Log("STAGED", release.Version, "verified sha256 " + hash + signer);
            return final;
        }

        /// <summary>
        /// Replaces the running EXE with the verified staged file. The file is hashed again just before, so a file
        /// changed on the USB after staging is refused.
        /// </summary>
        public void Install(ReleaseInfo release)
        {
            string staged = StagedPath(release);
            if (!File.Exists(staged)) throw new UpdateVerificationException("The update has not been downloaded.");
            string hash = HashFile(staged);
            if (!string.Equals(hash, release.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                Log("REJECTED", release.Version, "staged file changed after verification");
                throw new UpdateVerificationException("The downloaded update changed after it was checked. It was not installed.");
            }
            if (File.Exists(PreviousPath)) File.Delete(PreviousPath);
            if (File.Exists(_exePath)) File.Move(_exePath, PreviousPath);
            try
            {
                File.Copy(staged, _exePath);
                // What counts is the file that will be started, not the one that was checked before the copy.
                if (!string.Equals(HashFile(_exePath), release.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(_exePath);
                    Log("REJECTED", release.Version, "installed file did not match");
                    throw new UpdateVerificationException("The update changed while it was being installed. The previous version was put back.");
                }
            }
            catch
            {
                if (!File.Exists(_exePath) && File.Exists(PreviousPath)) File.Move(PreviousPath, _exePath);
                throw;
            }
            Log("INSTALLED", release.Version, "sha256 " + hash + "; previous kept for rollback");
        }

        /// <summary>Restores the EXE that the last install replaced.</summary>
        public void RollBack(string currentVersion)
        {
            if (!CanRollBack) throw new InvalidOperationException("There is no previous version on this USB to go back to.");
            string aside = _exePath + ".rolledback";
            if (File.Exists(aside)) File.Delete(aside);
            if (File.Exists(_exePath)) File.Move(_exePath, aside);
            File.Move(PreviousPath, _exePath);
            Log("ROLLED_BACK", currentVersion, "restored the previous EXE");
        }

        public List<string> History() => File.Exists(_historyFile) ? File.ReadAllLines(_historyFile).Where(l => l.Length > 0).ToList() : new List<string>();

        private void Log(string action, string version, string detail)
        {
            Directory.CreateDirectory(_stagingRoot);
            File.AppendAllText(_historyFile, CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["at"] = RecordTime.Utc(_clock()), ["action"] = action, ["version"] = version ?? "", ["detail"] = detail ?? "",
            }) + "\n");
        }

        public static string HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(path)) return Hex(sha.ComputeHash(f));
        }

        private static string Hex(byte[] b) => BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
        private static void TryDelete(string p) { try { File.Delete(p); } catch { } }
    }
}
