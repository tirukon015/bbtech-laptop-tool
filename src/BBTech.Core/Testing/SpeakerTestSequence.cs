using System;
using System.Collections.Generic;
using System.IO;

namespace BBTech.Core.Testing
{
    /// <summary>
    /// 2.14: the BBTech speaker test sequence, made by the program itself (sine tones only, no recording), so the
    /// speaker and headphone tests always have test media. The public download has no bundled video clip; before 2.14
    /// that showed "BBTech test media is unavailable." The sequence says on screen which part is playing.
    /// </summary>
    public static class SpeakerTestSequence
    {
        public const int SampleRate = 44100;
        public const string FileName = "BBTech-Speaker-Test.wav";

        public sealed class Part
        {
            public string Label { get; set; }
            public double Seconds { get; set; }
            /// <summary>"L", "R" or "LR".</summary>
            public string Channels { get; set; }
            /// <summary>Tone in Hz; 0 with <see cref="SweepToHz"/> 0 is silence.</summary>
            public double Hz { get; set; }
            /// <summary>When above 0 the tone glides from <see cref="Hz"/> to this pitch.</summary>
            public double SweepToHz { get; set; }
            public double StartSeconds { get; set; }
        }

        /// <summary>The parts in order: each side alone, both, then low, middle and high pitch and a glide for rattles.</summary>
        public static IReadOnlyList<Part> Parts { get; } = Build();

        public static double TotalSeconds
        {
            get { var last = Parts[Parts.Count - 1]; return last.StartSeconds + last.Seconds; }
        }

        private static List<Part> Build()
        {
            var parts = new List<Part>
            {
                new Part { Label = "Left speaker only", Seconds = 3, Channels = "L", Hz = 523.25 },
                new Part { Label = "Right speaker only", Seconds = 3, Channels = "R", Hz = 783.99 },
                new Part { Label = "Left speaker only", Seconds = 2, Channels = "L", Hz = 523.25 },
                new Part { Label = "Right speaker only", Seconds = 2, Channels = "R", Hz = 783.99 },
                new Part { Label = "Both speakers", Seconds = 3, Channels = "LR", Hz = 659.25 },
                new Part { Label = "Low tone, both speakers (listen for rattling)", Seconds = 3, Channels = "LR", Hz = 110 },
                new Part { Label = "Middle tone, both speakers", Seconds = 3, Channels = "LR", Hz = 1000 },
                new Part { Label = "High tone, both speakers", Seconds = 3, Channels = "LR", Hz = 6000 },
                new Part { Label = "Rising tone, both speakers (listen for buzzing or distortion)", Seconds = 6, Channels = "LR", Hz = 100, SweepToHz = 8000 },
                new Part { Label = "Left, then right, one more time", Seconds = 1.5, Channels = "L", Hz = 523.25 },
                new Part { Label = "Left, then right, one more time", Seconds = 1.5, Channels = "R", Hz = 783.99 },
            };
            double t = 0;
            foreach (var p in parts) { p.StartSeconds = t; t += p.Seconds; }
            return parts;
        }

        /// <summary>The part playing at a position; null before the start and after the end.</summary>
        public static Part PartAt(double seconds)
        {
            if (seconds < 0) return null;
            foreach (var p in Parts) if (seconds < p.StartSeconds + p.Seconds) return p;
            return null;
        }

        /// <summary>Interleaved stereo samples (left, right) of the whole sequence. A side that is not named stays silent.</summary>
        public static short[] Samples()
        {
            int total = (int)Math.Round(TotalSeconds * SampleRate);
            var data = new short[total * 2];
            int fade = SampleRate / 50;   // 20 ms in and out: no clicks, and a short gap between parts
            foreach (var p in Parts)
            {
                int start = (int)Math.Round(p.StartSeconds * SampleRate), n = (int)Math.Round(p.Seconds * SampleRate);
                int gap = SampleRate / 5;   // the last 0.2 s of each part is silence
                int sounding = Math.Max(0, n - gap);
                double phase = 0;
                // High pitches sound louder: they are played softer.
                for (int i = 0; i < sounding && start + i < total; i++)
                {
                    double f = p.SweepToHz > 0 ? p.Hz * Math.Pow(p.SweepToHz / p.Hz, (double)i / sounding) : p.Hz;
                    phase += 2 * Math.PI * f / SampleRate;
                    double level = f >= 3000 ? 0.18 : f <= 200 ? 0.45 : 0.35;
                    double env = i < fade ? (double)i / fade : i > sounding - fade ? Math.Max(0, (double)(sounding - i) / fade) : 1;
                    short v = (short)(Math.Sin(phase) * level * short.MaxValue * env);
                    int idx = (start + i) * 2;
                    if (p.Channels.IndexOf('L') >= 0) data[idx] = v;
                    if (p.Channels.IndexOf('R') >= 0) data[idx + 1] = v;
                }
            }
            return data;
        }

        /// <summary>The sequence as a 16-bit stereo WAV file.</summary>
        public static byte[] Wav()
        {
            short[] samples = Samples();
            using (var ms = new MemoryStream(44 + samples.Length * 2))
            using (var w = new BinaryWriter(ms))
            {
                int bytes = samples.Length * 2;
                w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + bytes);
                w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' }); w.Write(16);
                w.Write((short)1); w.Write((short)2); w.Write(SampleRate); w.Write(SampleRate * 4); w.Write((short)4); w.Write((short)16);
                w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(bytes);
                var raw = new byte[bytes];
                Buffer.BlockCopy(samples, 0, raw, 0, bytes);
                w.Write(raw);
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>True when the file is a complete copy of the sequence (right size, RIFF/WAVE header).</summary>
        public static bool IsValidFile(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
                long expected = 44 + (long)Math.Round(TotalSeconds * SampleRate) * 4;
                if (new FileInfo(path).Length != expected) return false;
                var h = new byte[12];
                using (var f = File.OpenRead(path)) if (f.Read(h, 0, 12) < 12) return false;
                return h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F' && h[8] == 'W' && h[9] == 'A' && h[10] == 'V' && h[11] == 'E';
            }
            catch (Exception) { return false; }
        }
    }
}
