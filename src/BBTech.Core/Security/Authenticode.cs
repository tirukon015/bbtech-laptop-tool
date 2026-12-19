using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;

namespace BBTech.Core.Security
{
    /// <summary>What a Windows program's digital signature says, and whether it holds.</summary>
    public sealed class AuthenticodeResult
    {
        /// <summary>The file carries a signature block at all.</summary>
        public bool Signed { get; internal set; }
        /// <summary>The signature covers this exact file (SHA-256) and was made with the certificate inside it.</summary>
        public bool Intact { get; internal set; }
        /// <summary>A trusted timestamp is attached and its own signature holds.</summary>
        public bool Timestamped { get; internal set; }
        public DateTime? TimestampUtc { get; internal set; }
        /// <summary>The certificate was within its validity at the timestamp (or now, without one).</summary>
        public bool CertificateInTime { get; internal set; }
        /// <summary>Windows trusts the chain for code signing. Null where that cannot be asked (not Windows).</summary>
        public bool? TrustedByWindows { get; internal set; }
        public string Subject { get; internal set; } = "";
        /// <summary>The organisation (O=) of the certificate, else its common name (CN=): what Windows shows as the publisher.</summary>
        public string Publisher { get; internal set; } = "";
        public string Issuer { get; internal set; } = "";
        public string Thumbprint { get; internal set; } = "";
        public DateTime? NotAfterUtc { get; internal set; }
        public string DigestAlgorithm { get; internal set; } = "";
        /// <summary>Why the signature does not hold, in plain words. Empty when it holds.</summary>
        public string Problem { get; internal set; } = "";

        /// <summary>Signed, intact, timestamped, certificate valid at signing, and not refused by Windows.</summary>
        public bool Valid => Signed && Intact && Timestamped && CertificateInTime && TrustedByWindows != false;

        public bool IsBy(string expectedPublisher) =>
            !string.IsNullOrWhiteSpace(expectedPublisher) && string.Equals((Publisher ?? "").Trim(), expectedPublisher.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads and checks the Authenticode signature of a Windows program without running it. The same code decides in the
    /// desktop updater, in the Hub when a release is published, and in the release check. On Windows the system's own
    /// verdict (WinVerifyTrust) is asked as well.
    /// </summary>
    public static class Authenticode
    {
        private const string SpcIndirectData = "1.3.6.1.4.1.311.2.1.4", Rfc3161Token = "1.3.6.1.4.1.311.3.3.1", CounterSignature = "1.2.840.113549.1.9.6";
        private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";

        public static AuthenticodeResult Inspect(string path, bool askWindows = true)
        {
            var r = Inspect(File.ReadAllBytes(path));
            if (askWindows && r.Signed && IsWindows) r.TrustedByWindows = WinTrust.Verify(path, out string why) ? true : Fail(r, "Windows does not trust this signature: " + why);
            return r;
        }

        private static bool Fail(AuthenticodeResult r, string why) { if (r.Problem.Length == 0) r.Problem = why; return false; }

        public static AuthenticodeResult Inspect(byte[] pe)
        {
            var r = new AuthenticodeResult();
            try
            {
                if (!Locate(pe, out int checksumAt, out int dirAt, out int certAt, out int certLen)) { r.Problem = "This is not a Windows program file."; return r; }
                if (certAt == 0 || certLen < 16) { r.Problem = "The file has no digital signature."; return r; }
                if (certAt + certLen > pe.Length || certAt + certLen < pe.Length - 7) { r.Signed = true; r.Problem = "The signature block is damaged or data follows it."; return r; }
                int len = BitConverter.ToInt32(pe, certAt); ushort type = BitConverter.ToUInt16(pe, certAt + 6);
                if (type != 2 || len < 9 || len > certLen) { r.Signed = true; r.Problem = "The signature block has an unknown form."; return r; }
                r.Signed = true;
                var blob = new byte[len - 8]; Buffer.BlockCopy(pe, certAt + 8, blob, 0, blob.Length);
                var cms = new SignedCms(); cms.Decode(blob);
                if (cms.ContentInfo.ContentType.Value != SpcIndirectData || cms.SignerInfos.Count != 1) { r.Problem = "The signature is not an Authenticode signature."; return r; }
                var signer = cms.SignerInfos[0]; var cert = signer.Certificate;
                if (cert == null) { r.Problem = "The signature does not contain its certificate."; return r; }
                r.Subject = cert.Subject; r.Issuer = cert.Issuer; r.Thumbprint = cert.Thumbprint; r.NotAfterUtc = cert.NotAfter.ToUniversalTime();
                r.Publisher = NamePart(cert.SubjectName, "O") ?? NamePart(cert.SubjectName, "CN") ?? "";
                r.DigestAlgorithm = signer.DigestAlgorithm.Value == Sha256Oid ? "SHA-256" : (signer.DigestAlgorithm.FriendlyName ?? signer.DigestAlgorithm.Value);

                // 1. The signature covers this file: the SHA-256 written into the signature equals the file's own.
                byte[] content = cms.ContentInfo.Content, mine = PeDigest(pe, checksumAt, dirAt, certAt, certLen);
                bool sha256 = signer.DigestAlgorithm.Value == Sha256Oid && content.Length > 34 && content[content.Length - 34] == 0x04 && content[content.Length - 33] == 0x20;
                bool same = sha256 && content.Skip(content.Length - 32).SequenceEqual(mine);
                // 2. That statement was signed with the certificate inside the signature.
                bool made = true; try { signer.CheckSignature(true); } catch (CryptographicException) { made = false; }
                r.Intact = same && made;
                if (!sha256) Fail(r, "The signature does not use SHA-256.");
                else if (!same) Fail(r, "The file was changed after it was signed.");
                else if (!made) Fail(r, "The signature was not made with the certificate it names.");

                // 3. A timestamp, so the signature stays valid after the certificate expires.
                r.TimestampUtc = Timestamp(signer, out bool stampHolds);
                r.Timestamped = r.TimestampUtc != null && stampHolds;
                if (!r.Timestamped) Fail(r, "The signature has no valid timestamp.");
                var at = r.TimestampUtc ?? DateTime.UtcNow;
                r.CertificateInTime = at >= cert.NotBefore.ToUniversalTime() && at <= cert.NotAfter.ToUniversalTime();
                if (!r.CertificateInTime) Fail(r, "The certificate was not valid when the file was signed.");
            }
            catch (Exception e) when (e is CryptographicException || e is ArgumentException || e is IndexOutOfRangeException || e is InvalidOperationException || e is OverflowException)
            {
                r.Intact = false; Fail(r, "The signature cannot be read.");
            }
            return r;
        }

        /// <summary>Finds the checksum field, the certificate-table entry and the table itself. False when the bytes are not a PE file.</summary>
        private static bool Locate(byte[] pe, out int checksumAt, out int dirAt, out int certAt, out int certLen)
        {
            checksumAt = dirAt = certAt = certLen = 0;
            if (pe == null || pe.Length < 0x100 || pe[0] != 'M' || pe[1] != 'Z') return false;
            int nt = BitConverter.ToInt32(pe, 0x3C);
            if (nt <= 0 || nt > pe.Length - 0x108 || pe[nt] != 'P' || pe[nt + 1] != 'E' || pe[nt + 2] != 0 || pe[nt + 3] != 0) return false;
            int opt = nt + 24; ushort magic = BitConverter.ToUInt16(pe, opt);
            if (magic != 0x10b && magic != 0x20b) return false;
            checksumAt = opt + 64; dirAt = opt + (magic == 0x10b ? 96 : 112) + 4 * 8;
            if (dirAt + 8 > pe.Length) return false;
            uint at = BitConverter.ToUInt32(pe, dirAt), size = BitConverter.ToUInt32(pe, dirAt + 4);
            if (at > int.MaxValue || size > int.MaxValue) return false;
            certAt = (int)at; certLen = (int)size;
            return true;
        }

        /// <summary>The Authenticode SHA-256: the file without its checksum, its certificate-table entry and the table.</summary>
        private static byte[] PeDigest(byte[] pe, int checksumAt, int dirAt, int certAt, int certLen)
        {
            using (var sha = SHA256.Create())
            {
                sha.TransformBlock(pe, 0, checksumAt, null, 0);
                sha.TransformBlock(pe, checksumAt + 4, dirAt - checksumAt - 4, null, 0);
                sha.TransformBlock(pe, dirAt + 8, certAt - dirAt - 8, null, 0);
                int after = certAt + certLen;
                sha.TransformFinalBlock(pe, Math.Min(after, pe.Length), Math.Max(0, pe.Length - after));
                return sha.Hash;
            }
        }

        private static DateTime? Timestamp(SignerInfo signer, out bool holds)
        {
            holds = false;
            foreach (CryptographicAttributeObject a in signer.UnsignedAttributes)
            {
                if (a.Oid.Value == Rfc3161Token && a.Values.Count > 0)
                {
                    var token = new SignedCms(); token.Decode(a.Values[0].RawData);
                    try { token.CheckSignature(true); holds = true; } catch (CryptographicException) { holds = false; }
                    // The token must be about this signature: it carries the SHA-256 of the signature value.
                    byte[] info = token.ContentInfo.Content;
                    byte[] value = SignatureValue(signer);
                    if (value != null) using (var sha = SHA256.Create()) holds &= Contains(info, sha.ComputeHash(value));
                    return GeneralizedTime(info);
                }
            }
            foreach (SignerInfo c in signer.CounterSignerInfos)
            {
                try { c.CheckSignature(true); holds = true; } catch (CryptographicException) { holds = false; }
                foreach (CryptographicAttributeObject a in c.SignedAttributes)
                    if (a.Values.Count > 0 && a.Values[0] is Pkcs9SigningTime t) return t.SigningTime.ToUniversalTime();
            }
            return null;
        }

        /// <summary>The raw signature bytes of a signer, read from its DER form (the last OCTET STRING before any unsigned attributes).</summary>
        private static byte[] SignatureValue(SignerInfo signer)
        {
// Present on .NET Framework 4.8 and on .NET; where it is missing the caller skips this one cross-check.
            var f = typeof(SignerInfo).GetMethod("GetSignature", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public, null, Type.EmptyTypes, null);
            return f == null ? null : (byte[])f.Invoke(signer, null);
        }

        private static bool Contains(byte[] hay, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= hay.Length; i++)
            {
                int j = 0; while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return true;
            }
            return false;
        }

        /// <summary>The first GeneralizedTime (yyyyMMddHHmmss[.f]Z) in a DER structure.</summary>
        private static DateTime? GeneralizedTime(byte[] der)
        {
            for (int i = 0; i + 17 <= der.Length; i++)
            {
                if (der[i] != 0x18 || der[i + 1] < 15 || der[i + 1] > 23 || i + 2 + der[i + 1] > der.Length) continue;
                string s = System.Text.Encoding.ASCII.GetString(der, i + 2, 14);
                if (s.All(char.IsDigit) && DateTime.TryParseExact(s, "yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var t)) return t;
            }
            return null;
        }

        private static string NamePart(X500DistinguishedName name, string key)
        {
            foreach (string line in name.Decode(X500DistinguishedNameFlags.UseNewLines | X500DistinguishedNameFlags.DoNotUsePlusSign).Split('\n'))
            {
                string l = line.Trim();
                if (l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) { string v = l.Substring(key.Length + 1).Trim().Trim('"'); if (v.Length > 0) return v; }
            }
            return null;
        }

        private static bool IsWindows => Path.DirectorySeparatorChar == '\\';

        /// <summary>The operating system's own answer, the one Explorer and SmartScreen start from.</summary>
        private static class WinTrust
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct FileInfo { public uint cb; public string path; public IntPtr hFile; public IntPtr subject; }
            [StructLayout(LayoutKind.Sequential)]
            private struct Data
            {
                public uint cb; public IntPtr policy, sip; public uint ui, revocation, union; public IntPtr file; public uint stateAction; public IntPtr state;
                public IntPtr url; public uint flags, uiContext; public IntPtr sig;
            }
            [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
            private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref Data data);

            public static bool Verify(string path, out string why)
            {
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");   // WINTRUST_ACTION_GENERIC_VERIFY_V2
                var file = new FileInfo { cb = (uint)Marshal.SizeOf(typeof(FileInfo)), path = path };
                IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(FileInfo)));
                try
                {
                    Marshal.StructureToPtr(file, pFile, false);
                    // No window (ui 2), whole-chain revocation from cache only (0x1000 | 0x80): an offline laptop still gets an answer.
                    var data = new Data { cb = (uint)Marshal.SizeOf(typeof(Data)), ui = 2, revocation = 0, union = 1, file = pFile, stateAction = 1, flags = 0x1000 | 0x80 };
                    int hr = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
                    data.stateAction = 2; WinVerifyTrust(IntPtr.Zero, ref action, ref data);
                    why = hr == 0 ? "" : hr == unchecked((int)0x800B0100) ? "no signature" : hr == unchecked((int)0x800B0109) ? "the certificate's issuer is not trusted" :
                          hr == unchecked((int)0x80096010) ? "the file was changed after signing" : hr == unchecked((int)0x800B0101) ? "the certificate has expired" :
                          hr == unchecked((int)0x800B010C) ? "the certificate was revoked" : "code 0x" + hr.ToString("X8");
                    return hr == 0;
                }
                catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException) { why = "Windows trust check unavailable"; return false; }
                finally { Marshal.DestroyStructure(pFile, typeof(FileInfo)); Marshal.FreeHGlobal(pFile); }
            }
        }
    }
}
