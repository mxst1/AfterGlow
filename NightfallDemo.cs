using System;
using System.IO;
using System.Text;

namespace Afterglow;

/// <summary>Original instrumental and deliberately choreographed Enhanced LRC for Nightfall.</summary>
internal static class NightfallDemo
{
    public const string Title = "Night Signal";
    public const string Artist = "Afterglow original";
    public const double Length = 24;
    private const int Rate = 44100;
    private const double Beat = 0.6375;
    private const double Bar = 4 * Beat;
    private const double Tau = Math.PI * 2;
    private static readonly object FileGate = new();
    private static readonly int[][] Chords =
    [
        [53, 60, 63, 67, 68], [49, 56, 60, 63, 65],
        [48, 55, 58, 63, 65], [51, 58, 60, 65, 67]
    ];
    private static readonly int[] Bass = [29, 37, 36, 39];
    private static readonly double[][] Kicks =
    [
        [0, 1.75, 2.5, 3.5], [0, 1.5, 2.75, 3.25],
        [0, 1.25, 2.5, 3.75], [0, 1.75, 2.25, 3.5],
    ];
    private static readonly int[,] Lead =
    {
        { 72, 75, 77, 71 }, { 72, 68, 75, 67 },
        { 70, 75, 79, 75 }, { 70, 72, 67, 65 }
    };

    public static Lyrics TimedLyrics { get; } = Lyrics.Parse("""
        [00:02.550]<00:02.550>Rain <00:02.869>hits <00:03.188>glass
        [00:03.506]<00:03.506>Lights <00:03.825>bleed <00:04.144>gold
        [00:05.100]<00:05.100>Move <00:05.419>through <00:05.578>the <00:05.738>dark <00:06.375>like <00:06.694>smoke
        [00:07.650]<00:07.650>Heart <00:07.969>in <00:08.128>my <00:08.288>chest
        [00:08.925]<00:08.925>Bass <00:09.244>in <00:09.403>the <00:09.563>floor
        [00:10.200]<00:10.200>I <00:10.359>let <00:10.519>it <00:10.838>go
        [00:11.475]<00:11.475>I <00:11.634>let <00:11.794>it <00:12.113>glow
        [00:12.750]<00:12.750>No <00:13.069>map <00:13.388>no <00:13.706>moon
        [00:14.025]<00:14.025>Just <00:14.344>one <00:14.663>light
        [00:15.300]<00:15.300>Lines <00:15.619>flash <00:15.938>past
        [00:16.256]<00:16.256>Red <00:16.575>turns <00:16.894>blue
        [00:17.850]<00:17.850>Night <00:18.169>keeps <00:18.488>time
        [00:19.125]<00:19.125>I <00:19.284>fall <00:19.444>in <00:19.763>too
        [00:20.400]<00:20.400>Stay <00:20.719>till <00:20.878>the <00:21.038>last <00:21.356>light <00:21.994>fades
        [00:22.950]
        """);

    public static string EnsureFile()
    {
        lock (FileGate)
        {
            Directory.CreateDirectory(SceneSettings.DataPath);
            string final = Path.Combine(SceneSettings.DataPath, "Night-Signal-v1.wav");
            int length = (int)(Length * Rate);
            if (File.Exists(final) && new FileInfo(final).Length == 44 + length * 4) return final;
            string temp = final + "." + Environment.ProcessId + ".tmp";
            try
            {
                WriteWave(temp, length);
                File.Move(temp, final, overwrite: true);
                return final;
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }

    private static double Hz(int note) => 440 * Math.Pow(2, (note - 69) / 12.0);
    private static double Attack(double t, double seconds) => Math.Clamp(t / seconds, 0, 1);
    private static float SoftClip(double value) => (float)Math.Tanh(value * 1.28);
    private static double Osc(double cycles) => Math.Sin(Tau * cycles);

    private static void WriteWave(string path, int length)
    {
        var rng = new Random(1834);
        var left = new float[length];
        var right = new float[length];
        var attenuation = new float[length];
        int bars = (int)Math.Ceiling(Length / Bar);

        for (int measure = 0; measure < bars; measure++)
        {
            int harmony = measure % Chords.Length;
            double down = measure * Bar;
            Pad(left, right, down, Chords[harmony], measure % 2 == 0 ? -1 : 1);

            LeadTone(left, right, down + 0.18 * Beat, Lead[harmony, 0], -.24, .12);
            LeadTone(left, right, down + 1.50 * Beat, Lead[harmony, 1], .28, .12);
            if (measure > 2)
                LeadTone(left, right, down + 2.75 * Beat, Lead[harmony, 2], -.17, .085);
            if (measure % 2 == 1)
                LeadTone(left, right, down + 3.50 * Beat, Lead[harmony, 3], .32, .065);

            // Let the room establish itself for a bar before the drums arrive.
            if (measure == 0 || measure == bars - 1) continue;
            foreach (double step in Kicks[harmony])
                Kick(left, right, attenuation, down + step * Beat, step == 0 ? .37 : .29);
            Clap(left, right, rng, down + 2 * Beat, .11);
            if (measure % 2 != 0)
                Clap(left, right, rng, down + 3.76 * Beat, .031);
            for (int h = 0; h < 8; h++)
            {
                double at = down + (h / 2d + (h % 2 != 0 ? .046 : 0)) * Beat;
                Hat(left, right, rng, at, h % 4 == 0 ? .058 : .030 + .011 * rng.NextDouble(), h % 2 == 0 ? -.19 : .20);
            }
            if (measure % 2 != 0)
                for (int h = 0; h < 3; h++)
                    Hat(left, right, rng, down + (3.42 + .116 * h) * Beat, .037 - .007 * h, .26 + .09 * h);

            Sub(left, right, down + .02, Bass[harmony], 1.42 * Beat, .278, false);
            Sub(left, right, down + (measure % 2 == 0 ? 1.77 : 1.50) * Beat,
                Bass[harmony], .63 * Beat, .256, false);
            Sub(left, right, down + 2.60 * Beat, Bass[harmony] + (measure % 4 == 3 ? 3 : 0),
                .68 * Beat, .205, measure % 4 == 3);
            if (measure % 2 == 0)
                Sub(left, right, down + 3.54 * Beat, Bass[harmony] + 12, .34 * Beat, .104, true);
        }

        double peak = 0;
        for (int i = 0; i < length; i++)
        {
            double t = i / (double)Rate;
            double fade = Attack(t, .35) * Math.Clamp((Length - t) / 1.7, 0, 1);
            double duck = 1 - attenuation[i] * .19;
            float l = SoftClip(left[i] * duck * fade), r = SoftClip(right[i] * duck * fade);
            left[i] = l; right[i] = r;
            peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
        }
        double scale = .83 / Math.Max(.4, peak);

        using var file = new BinaryWriter(File.Create(path));
        file.Write(Encoding.ASCII.GetBytes("RIFF"));
        file.Write(36 + 4 * length);
        file.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        file.Write(16);
        file.Write((short)1);
        file.Write((short)2);
        file.Write(Rate);
        file.Write(Rate * 4);
        file.Write((short)4);
        file.Write((short)16);
        file.Write(Encoding.ASCII.GetBytes("data"));
        file.Write(4 * length);
        for (int i = 0; i < length; i++)
        {
            file.Write((short)Math.Round(left[i] * scale * short.MaxValue));
            file.Write((short)Math.Round(right[i] * scale * short.MaxValue));
        }
    }

    private static void Add(float[] l, float[] r, double start, double duration, double pan, Func<double,double> signal)
    {
        int first = (int)Math.Round(start * Rate);
        int stop = Math.Min(l.Length, first + (int)Math.Round(duration * Rate));
        double gainL = Math.Sqrt(1 - pan), gainR = Math.Sqrt(1 + pan);
        for (int i = Math.Max(0, first); i < stop; i++)
        {
            double y = signal((i - first) / (double)Rate);
            l[i] += (float)(gainL * y);
            r[i] += (float)(gainR * y);
        }
    }

    private static void Pad(float[] l, float[] r, double start, int[] notes, int stereo)
    {
        for (int n = 0; n < notes.Length; n++)
        {
            double f = Hz(notes[n]), phase = n * .08;
            double pan = stereo * (n % 2 == 0 ? .21 : -.23);
            Add(l, r, start, Bar + .60, pan, t =>
            {
                double env = Attack(t, .55) * Math.Clamp((Bar + .60 - t) / .7, 0, 1);
                double w = .14 * Math.Sin(2.8 * t + phase);
                double color = Osc(f * t + phase + .027 * w)
                             + .36 * Osc(f * 1.0035 * t + phase * 2)
                             + .13 * Osc(f * 2.007 * t - .10 * w)
                             + .045 * Osc(f * 3.01 * t + .13 * w);
                return color * env * (.034 + n * .0018);
            });
        }
    }

    private static void LeadTone(float[] l, float[] r, double start, int note, double pan, double level)
    {
        double f = Hz(note);
        void Tone(double at, double p, double gain, double decay)
        {
            Add(l, r, at, 1.25, p, t =>
            {
                double env = Attack(t, .011) * Math.Exp(-t * decay) * Math.Clamp((1.25 - t) / .14, 0, 1);
                double fm = Osc(2.01 * f * t) * Math.Exp(-t * 12) * .21;
                return env * gain * (Osc(f * t + fm) + .25 * Osc(2.006 * f * t) + .11 * Osc(3 * f * t) + .12 * Osc(f * 0.5 * t));
            });
        }
        Tone(start, pan, level, 5.1);
        Tone(start + .76 * Beat, -pan * 1.9, level * .38, 6.2);
        Tone(start + 1.51 * Beat, pan * 2, level * .16, 7.0);
    }

    private static void Kick(float[] l, float[] r, float[] attenuation, double start, double gain)
    {
        Add(l, r, start, .33, 0, t =>
            gain * Attack(t, .0022) * Math.Exp(-t * 12.6) *
            (Osc(47 * t + .77 * (1 - Math.Exp(-62 * t))) + .105 * Osc(141 * t) * Math.Exp(-82 * t)));
        int begin = (int)(start * Rate);
        int end = Math.Min(attenuation.Length, begin + (int)(.22 * Rate));
        for (int i = begin; i < end; i++)
            attenuation[i] = Math.Max(attenuation[i], (float)Math.Exp(-24 * (i - begin) / Rate));
    }

    private static void Clap(float[] l, float[] r, Random rng, double start, double gain)
    {
        double low = 0, warm = 0;
        Add(l, r, start, .26, .11, t =>
        {
            double white = rng.NextDouble() * 2 - 1;
            low += .063 * (white - low); warm += .23 * (white - warm);
            double env = (Math.Exp(-t * 48) + .4 * Math.Exp(-Math.Abs(t - .013) * 220)
                + .25 * Math.Exp(-Math.Abs(t - .027) * 170)) * Attack(t, .002);
            return gain * env * ((white - low) * .68 + (warm - low) * .58 + .20 * Osc(185 * t) * Math.Exp(-t * 29));
        });
    }

    private static void Hat(float[] l, float[] r, Random rng, double start, double gain, double pan)
    {
        double prev = 0;
        Add(l, r, start, .115, pan, t =>
        {
            double white = rng.NextDouble() * 2 - 1;
            double high = white - prev;
            prev = white;
            return gain * Attack(t, .0025) * Math.Exp(-t * 70) * (.52 * high + .14 * Osc(6700 * t));
        });
    }

    private static void Sub(float[] l, float[] r, double start, int note, double noteLength, double gain, bool glide)
    {
        double f = Hz(note);
        Add(l, r, start, noteLength + .10, 0, t =>
        {
            double cycles = f * t + (glide ? .022 * f * (1 - Math.Exp(-t * 14.4)) : 0);
            double env = Attack(t, .013) * Math.Exp(-t * 1.36) * Math.Clamp((noteLength + .10 - t) / .10, 0, 1);
            return gain * env * (Osc(cycles) + .32 * Osc(cycles * 2) + .11 * Osc(cycles * 3 + .04));
        });
    }
}

