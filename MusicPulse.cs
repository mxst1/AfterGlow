using System;
using System.Collections.Generic;
using System.Linq;

namespace Afterglow;

/// <summary>
/// Turns the player's sound into things a scene can draw: drum hits, a spectrum, how full the song is, and its tempo.
/// Works relative to the song's own loudness, so the player's volume barely matters.
/// </summary>
internal sealed class MusicPulse
{
    public const int BandCount = 32;
    private const int Hop = 256, Frame = 1024;
    private const double HopRate = PlayerSound.Rate / (double)Hop;
    private static readonly double[] Window = Enumerable.Range(0, Frame).Select(i => .5 - .5 * Math.Cos(2 * Math.PI * i / (Frame - 1))).ToArray();
    private static readonly int[] Edges = Enumerable.Range(0, BandCount + 1).Select(i => Math.Max(2 + i, (int)Math.Round(45 * Math.Pow(7200 / 45.0, i / (double)BandCount) / PlayerSound.Rate * Frame))).ToArray();

    private readonly double[] recent = new double[Frame], onsets = new double[1024], re = new double[Frame], im = new double[Frame];
    private readonly Queue<short> waiting = new();
    private readonly List<double> hits = [];
    private PlayerSound? source;
    private long cursor, hops;
    private double low1, low2, bassMean, bassPeak, loudPeak, previousBass, lastHit = -1, loudSlow, bandPeak = .01, last, lastSound = -99, lastLevel;

    /// <summary>The spectrum from bass to treble, each from 0 to 1.</summary>
    public double[] Bands { get; } = new double[BandCount];
    /// <summary>Jumps toward 1 on a drum hit, then falls away.</summary>
    public double Kick { get; private set; }
    /// <summary>How full the song is right now compared with its loudest stretch. High in a chorus.</summary>
    public double Swell { get; private set; }
    /// <summary>Beats per minute, or 0 while unsure.</summary>
    public double Tempo { get; private set; }
    /// <summary>Clock times of recent hits, newest last.</summary>
    public IReadOnlyList<double> Hits => hits;
    public double Now { get; private set; }
    /// <summary>When the player was last heard.</summary>
    public double LastSound => lastSound;

    /// <param name="level">The output volume meter, used until the player itself can be heard.</param>
    public void Update(PlayerSound? sound, double clock, double level, bool playing)
    {
        double dt = Math.Clamp(clock - last, 0, .1);
        last = Now = clock;
        Kick *= Math.Exp(-dt / .13);
        hits.RemoveAll(t => clock - t > 3);
        if (!ReferenceEquals(sound, source)) { source = sound; cursor = -1; waiting.Clear(); }
        if (!playing) { Settle(dt); return; }

        sound?.Read(ref cursor, waiting);
        bool fresh = false;
        var block = new double[Hop];
        while (waiting.Count >= Hop)
        {
            for (int i = 0; i < Hop; i++) block[i] = waiting.Dequeue() / 32768.0;
            Listen(block, clock - waiting.Count / (double)PlayerSound.Rate);
            fresh = true;
        }
        if (fresh) Spectrum(dt);
        else if (clock - lastSound > .6)
        {
            // Not heard yet: lean on the volume meter so the scene still moves.
            if (level > lastLevel + .10 && clock - lastHit > .2) Hit(clock, Math.Min(1, (level - lastLevel) * 2.5));
            for (int i = 0; i < BandCount; i++)
            {
                double target = level * (.35 + .65 * Math.Pow(.5 + .5 * Math.Sin(clock * (2.1 + i * .37) + i * 1.9), 2)) * (1 - .4 * i / BandCount);
                Bands[i] += (target - Bands[i]) * (1 - Math.Exp(-dt / .09));
            }
            Swell += (level - Swell) * (1 - Math.Exp(-dt / 2));
        }
        lastLevel += (level - lastLevel) * (1 - Math.Exp(-dt / .12));
    }

    /// <summary>Forgets the last song's loudness and tempo.</summary>
    public void NewSong()
    {
        Array.Clear(onsets);
        hops = 0;
        Tempo = loudPeak = bassPeak = bassMean = 0;
        bandPeak = .01;
    }

    /// <summary>A fixed moment, for still previews.</summary>
    internal void Pose(double at)
    {
        Now = at;
        Kick = .55;
        Swell = .8;
        hits.Clear();
        hits.AddRange([at - .62, at - .12]);
        for (int i = 0; i < BandCount; i++)
            Bands[i] = Math.Clamp((.95 - .55 * i / BandCount) * (.45 + .55 * Math.Abs(Math.Sin(i * 1.37 + at * 2.1))), 0, 1);
    }

    private void Settle(double dt)
    {
        waiting.Clear();
        for (int i = 0; i < BandCount; i++) Bands[i] *= Math.Exp(-dt / .25);
        Swell *= Math.Exp(-dt / 1.5);
    }

    private void Hit(double at, double strength)
    {
        lastHit = at;
        Kick = Math.Max(Kick, strength);
        hits.Add(at);
        if (hits.Count > 24) hits.RemoveAt(0);
    }

    /// <summary>Takes 16 ms of sound.</summary>
    internal void Listen(double[] block, double at)
    {
        double bass = 0, all = 0;
        foreach (double x in block)
        {
            low1 += (x - low1) * .055; // About 140 Hz.
            low2 += (low1 - low2) * .055;
            bass += low2 * low2;
            all += x * x;
        }
        bass = Math.Sqrt(bass / block.Length);
        all = Math.Sqrt(all / block.Length);
        if (all > .0008) lastSound = at;
        Array.Copy(recent, Hop, recent, 0, Frame - Hop);
        Array.Copy(block, 0, recent, Frame - Hop, Hop);

        bassPeak = Math.Max(bassPeak * .9985, bass);
        double rise = Math.Max(0, bass - previousBass) / Math.Max(1e-5, bassPeak);
        onsets[hops++ % onsets.Length] = rise;
        if (bass > bassMean * 1.28 && rise > .10 && bass > bassPeak * .22 && at - lastHit > .17)
            Hit(at, Math.Clamp(.45 + 1.1 * rise, 0, 1));
        bassMean += (bass - bassMean) * .035;
        previousBass += (bass - previousBass) * .6;

        loudPeak = Math.Max(loudPeak * .99985, loudSlow);
        loudSlow += (all - loudSlow) * .010;
        Swell = loudPeak > 1e-5 ? Math.Clamp((loudSlow / loudPeak - .35) / .6, 0, 1) : 0;
        if (hops % 128 == 0 && hops >= 512) FindTempo();
    }

    private void FindTempo()
    {
        int count = (int)Math.Min(hops, onsets.Length);
        var line = new double[count];
        for (int i = 0; i < count; i++) line[i] = onsets[(hops - count + i) % onsets.Length];
        double mean = line.Average();
        for (int i = 0; i < count; i++) line[i] -= mean;
        double Match(int lag) { double sum = 0; for (int i = lag; i < count; i++) sum += line[i] * line[i - lag]; return sum / (count - lag); }
        double whole = Match(0), best = 0;
        if (whole <= 1e-9) { Tempo = 0; return; }
        int found = 0;
        for (int lag = 20; lag <= 64; lag++)
        {
            double bpm = 60 * HopRate / lag, score = (Match(lag) + .6 * Match(2 * lag)) / whole * Math.Exp(-Math.Pow(Math.Log2(bpm / 115), 2) / 1.6);
            if (score > best) { best = score; found = lag; }
        }
        Tempo = best > .16 ? 60 * HopRate / found : 0;
    }

    private void Spectrum(double dt)
    {
        for (int i = 0; i < Frame; i++) { re[i] = recent[i] * Window[i]; im[i] = 0; }
        Transform(re, im);
        double top = 0;
        Span<double> now = stackalloc double[BandCount];
        for (int b = 0; b < BandCount; b++)
        {
            double peak = 0;
            for (int k = Edges[b]; k < Math.Max(Edges[b] + 1, Edges[b + 1]); k++) peak = Math.Max(peak, re[k] * re[k] + im[k] * im[k]);
            now[b] = Math.Sqrt(peak) / Frame * Math.Sqrt(.6 + b * .36); // Treble is naturally quieter.
            top = Math.Max(top, now[b]);
        }
        bandPeak = Math.Max(Math.Max(.0004, top), bandPeak * Math.Exp(-dt / 9));
        for (int b = 0; b < BandCount; b++)
        {
            double target = Math.Pow(now[b] / bandPeak, .62);
            Bands[b] += (target - Bands[b]) * (1 - Math.Exp(-dt / (target > Bands[b] ? .022 : .14)));
        }
    }

    private static void Transform(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int size = 2; size <= n; size <<= 1)
        {
            double angle = -2 * Math.PI / size, stepR = Math.Cos(angle), stepI = Math.Sin(angle);
            for (int start = 0; start < n; start += size)
            {
                double wr = 1, wi = 0;
                for (int k = 0; k < size / 2; k++)
                {
                    int a = start + k, b = a + size / 2;
                    double tr = re[b] * wr - im[b] * wi, ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    (wr, wi) = (wr * stepR - wi * stepI, wr * stepI + wi * stepR);
                }
            }
        }
    }
}
