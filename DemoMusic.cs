using System;
using System.IO;

namespace Afterglow;

internal static class DemoMusic
{
    public const double Length = 47.5;
    private const int Rate = 22050;
    private const double Tau = 2 * Math.PI;
    private const double Beat = 0.625;
    private static readonly int[][] Chords =
    [
        [45, 52, 55, 59, 64], [41, 48, 52, 55, 60],
        [48, 55, 59, 62, 67], [43, 50, 53, 57, 62]
    ];
    private static readonly int[] Arp = [0,2,4,3,1,3,4,2];
    private static double Hz(int note) => 440 * Math.Pow(2, (note - 69) / 12.0);
    private static readonly double[][] Frequencies = Array.ConvertAll(Chords, values => Array.ConvertAll(values, Hz));
    public static string EnsureFile()
    {
        Directory.CreateDirectory(SceneSettings.DataPath);
        var path = Path.Combine(SceneSettings.DataPath, "Midnight-Frequency-v1.wav");
        int samples = (int)(Length * Rate);
        if (File.Exists(path) && new FileInfo(path).Length == 44 + samples * 4) return path;
        string temp = path + "." + Environment.ProcessId + ".tmp";
        try
        {
            using (var output = new BinaryWriter(File.Create(temp)))
            {
                var head = System.Text.Encoding.ASCII;
                output.Write(head.GetBytes("RIFF")); output.Write(36 + samples * 4);
                output.Write(head.GetBytes("WAVEfmt ")); output.Write(16);
                output.Write((short)1); output.Write((short)2); output.Write(Rate);
                output.Write(Rate * 4); output.Write((short)4); output.Write((short)16);
                output.Write(head.GetBytes("data")); output.Write(samples * 4);

                var rng = new Random(9041);
                var delay = new double[(int)(0.28 * Rate)];
                double noisePrev = 0;
                for (int i = 0; i < samples; i++)
                {
                    double t = i / (double)Rate, tick = t / Beat;
                    int chord = ((int)tick / 8) % Frequencies.Length;
                    var freqs = Frequencies[chord];
                    double step = (tick % 8) * Beat;
                    int previous = (chord + Frequencies.Length - 1) % Frequencies.Length;
                    double blend = Math.Clamp(step * 1.8, 0, 1);
                    if (t < Beat * 8) blend = 1;
                    double pad = Pad(freqs, t) * blend + Pad(Frequencies[previous], t) * (1 - blend);
                    double arpT = (tick * 2 % 1) * Beat * 0.5;
                    double arpf = freqs[Arp[(int)(tick * 2) % Arp.Length]] * 2;
                    double arp = SoftPluck(arpf, arpT) * (t > 9.9 ? 0.088 : 0.061);
                    double bassR = (tick % 2) * Beat;
                    double bass = (Math.Sin(Tau * freqs[0] * 0.5 * bassR) * 0.9 + Math.Sin(Tau * freqs[0] * bassR) * 0.13)
                                    * Gate(bassR, BassLife(t)) * 0.103;
                    double kickT = (tick % 1) * Beat;
                    double kick = Math.Sin(Tau * (46 * kickT + 0.95 * (1 - Math.Exp(-kickT * 29))))
                                  * Gate(kickT, 15.5) * (t >= 4.9 ? 0.19 : 0.05);
                    double noise = rng.NextDouble() * 2 - 1;
                    double high = noise - noisePrev; noisePrev = noise;
                    double hatT = (tick * 2 % 1) * Beat * 0.5;
                    double hat = high * Gate(hatT, 71) * (t > 4.9 ? 0.055 : 0.017);
                    int beat = (int)tick % 4;
                    double clap = (beat == 1 || beat == 3) && t > 9.9 ? high * Gate(kickT, 28) * 0.042 : 0;
                    double fade = Math.Clamp(t / 0.75, 0, 1) * Math.Clamp((Length - t) / 2.1, 0, 1);
                    int d = i % delay.Length;
                    double tail = delay[d];
                    delay[d] = arp + tail * 0.30;
                    double mid = pad + bass + kick + hat + clap + arp * 0.64 + tail * 0.23;
                    double side = (arp * Math.Sin(tick * Math.PI / 4) + tail * 0.56) * 0.24 + Math.Sin(Tau * freqs[3] * 1.0018 * t) * 0.024 * blend;
                    output.Write(Sample((mid + side) * fade)); output.Write(Sample((mid - side) * fade));
                }
            }
            File.Move(temp, path, overwrite: true);
            return path;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    private static double BassLife(double t) => t > 5 ? 5.0 : 7.2;
    private static double Gate(double t, double decay) => Math.Min(1, t * 265) * Math.Exp(-decay * t);
    private static short Sample(double value) => (short)Math.Round(Math.Clamp(value * 1.24, -0.97, 0.97) * short.MaxValue);
    private static double SoftPluck(double f, double t) =>
        (Math.Sin(Tau * f * t) + 0.28 * Math.Sin(Tau * f * 2 * t) + 0.10 * Math.Sin(Tau * f * 3 * t)) * Gate(t, 8.5);
    private static double Pad(double[] frequencies, double t)
    {
        double lfo = Math.Sin(t * 2.6) * 0.3;
        double mix = 0;
        foreach (double f in frequencies)
        {
            mix += Math.Sin(Tau * f * t + lfo) * 0.012
                 + Math.Sin(Tau * f * 1.002 * t - lfo) * 0.011
                 + Math.Sin(Tau * f * 2.001 * t) * 0.004;
        }
        return mix;
    }
}