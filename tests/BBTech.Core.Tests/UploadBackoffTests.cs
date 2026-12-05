using System;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>Uploads back off after failures instead of being re-sent on every sync pass.</summary>
    public sealed class UploadBackoffTests
    {
        private static readonly DateTime T = new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc);

        private static DeliveryLedger Ledger()
        {
            var l = new DeliveryLedger(SealedInspection.Seal(InspectionDocumentTests.NewHardwareDocument()));
            l.RecordSavedOnUsb(T, "A");
            return l;
        }

        [Fact]
        public void ANewRecord_MayBeSentNow() => Assert.True(Ledger().UploadDue(T));

        [Fact]
        public void TransientFailures_WaitLonger_EachTime_UpToThirtyMinutes()
        {
            var l = Ledger();
            l.RecordBackupFailed(T, "Server not reachable: timeout");
            Assert.False(l.UploadDue(T.AddSeconds(30)));
            Assert.True(l.UploadDue(T.AddMinutes(1)));
            l.RecordBackupFailed(T.AddMinutes(1), "HTTP 503: unavailable");
            Assert.Equal(T.AddMinutes(3), l.NextUploadAttemptUtc());              // 2 minutes after the second failure
            for (int i = 0; i < 10; i++) l.RecordBackupFailed(T.AddHours(1), "HTTP 500: error");
            Assert.Equal(T.AddHours(1).AddMinutes(30), l.NextUploadAttemptUtc()); // capped
        }

        [Fact]
        public void ARefusal_IsRetriedDaily_NotEveryPass()
        {
            var l = Ledger();
            l.RecordBackupFailed(T, "HTTP 422 USB_UNKNOWN: unknown USB");
            Assert.False(l.UploadDue(T.AddHours(23)));
            Assert.True(l.UploadDue(T.AddHours(24)));
        }
    }
}
