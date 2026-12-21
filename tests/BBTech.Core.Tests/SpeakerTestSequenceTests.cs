using System;
using System.IO;
using System.Linq;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>2.14: the speaker test sequence the program makes itself (the fix for "BBTech test media is unavailable").</summary>
    public sealed class SpeakerTestSequenceTests
    {
        [Fact]
        public void Wav_IsACompleteStereoFile()
        {
            byte[] wav = SpeakerTestSequence.Wav();
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
            Assert.Equal(2, BitConverter.ToInt16(wav, 22));                       // stereo
            Assert.Equal(SpeakerTestSequence.SampleRate, BitConverter.ToInt32(wav, 24));
            Assert.Equal(16, BitConverter.ToInt16(wav, 34));
            Assert.Equal(wav.Length - 44, BitConverter.ToInt32(wav, 40));
            Assert.Equal(44 + (long)Math.Round(SpeakerTestSequence.TotalSeconds * SpeakerTestSequence.SampleRate) * 4, wav.Length);
            Assert.InRange(SpeakerTestSequence.TotalSeconds, 20, 60);
        }

        [Fact]
        public void LeftOnlyPart_IsSilentOnTheRight_AndTheOtherWayRound()
        {
            short[] s = SpeakerTestSequence.Samples();
            foreach (var part in SpeakerTestSequence.Parts)
            {
                int from = (int)(part.StartSeconds * SpeakerTestSequence.SampleRate), n = (int)(part.Seconds * SpeakerTestSequence.SampleRate);
                int left = 0, right = 0;
                for (int i = from; i < from + n; i++) { left = Math.Max(left, Math.Abs((int)s[2 * i])); right = Math.Max(right, Math.Abs((int)s[2 * i + 1])); }
                if (part.Channels == "L") { Assert.True(left > 3000, part.Label); Assert.Equal(0, right); }
                if (part.Channels == "R") { Assert.True(right > 3000, part.Label); Assert.Equal(0, left); }
                if (part.Channels == "LR") { Assert.True(left > 3000, part.Label); Assert.Equal(left, right); }
            }
        }

        [Fact]
        public void NeverClips_AndEveryPartStartsAndEndsQuietly()
        {
            short[] s = SpeakerTestSequence.Samples();
            Assert.True(s.Max(v => Math.Abs((int)v)) < short.MaxValue * 0.5);
            foreach (var part in SpeakerTestSequence.Parts)
            {
                int first = (int)(part.StartSeconds * SpeakerTestSequence.SampleRate);
                Assert.True(Math.Abs((int)s[2 * first]) < 200 && Math.Abs((int)s[2 * first + 1]) < 200, part.Label);
            }
        }

        [Fact]
        public void PartAt_NamesWhatIsPlaying()
        {
            Assert.Equal("Left speaker only", SpeakerTestSequence.PartAt(0).Label);
            Assert.Equal("Right speaker only", SpeakerTestSequence.PartAt(3.5).Label);
            Assert.Equal("Both speakers", SpeakerTestSequence.PartAt(11).Label);
            Assert.Null(SpeakerTestSequence.PartAt(SpeakerTestSequence.TotalSeconds + 1));
            Assert.Null(SpeakerTestSequence.PartAt(-1));
            Assert.Equal(Enumerable.Range(0, SpeakerTestSequence.Parts.Count).Select(i => SpeakerTestSequence.Parts.Take(i).Sum(p => p.Seconds)), SpeakerTestSequence.Parts.Select(p => p.StartSeconds));
        }

        [Fact]
        public void IsValidFile_AcceptsOnlyTheCompleteFile()
        {
            string dir = Path.Combine(Path.GetTempPath(), "bbtech-seq-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string good = Path.Combine(dir, "a.wav"), cut = Path.Combine(dir, "b.wav"), other = Path.Combine(dir, "c.wav");
                byte[] wav = SpeakerTestSequence.Wav();
                File.WriteAllBytes(good, wav);
                File.WriteAllBytes(cut, wav.Take(wav.Length / 2).ToArray());
                var wrong = (byte[])wav.Clone(); wrong[0] = (byte)'X';
                File.WriteAllBytes(other, wrong);
                Assert.True(SpeakerTestSequence.IsValidFile(good));
                Assert.False(SpeakerTestSequence.IsValidFile(cut));
                Assert.False(SpeakerTestSequence.IsValidFile(other));
                Assert.False(SpeakerTestSequence.IsValidFile(Path.Combine(dir, "missing.wav")));
                Assert.False(SpeakerTestSequence.IsValidFile(null));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void Labels_HaveNoLongDashes() =>
            Assert.DoesNotContain(SpeakerTestSequence.Parts, p => p.Label.Contains('\u2014') || p.Label.Contains('\u2013'));
    }
}
