using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Afterglow;

/// <summary>A word recognized in the sound, and when it began.</summary>
internal readonly record struct HeardWord(string Text, double Seconds);

/// <summary>Recognizes sung words on this PC with whisper.cpp. Nothing leaves the computer.</summary>
internal static class WordListener
{
    // The model places words a little after they begin. Measured against speech with known word times.
    private const double Late = .32;
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Listen");
    private static readonly string Program = Path.Combine(Folder, "whisper-cli.exe");
    private static readonly string Model = Path.Combine(Folder, "ggml-base-q5_1.bin");

    public static bool Available { get; } = File.Exists(Program) && File.Exists(Model);

    /// <returns>Words timed from the start of the samples, and the language they seem to be in.</returns>
    public static async Task<(List<HeardWord> Words, string Language)> ListenAsync(short[] samples, string language, CancellationToken cancellationToken)
    {
        string result = Path.Combine(Path.GetTempPath(), "afterglow-" + Guid.NewGuid().ToString("N"));
        var start = new ProcessStartInfo(Program)
        {
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Folder,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        int threads = Math.Clamp(Environment.ProcessorCount / 4, 2, 6);
        foreach (string part in new[] { "-m", Model, "-f", "-", "-l", language, "-np", "-t", threads.ToString(CultureInfo.InvariantCulture), "-nfa", "-dtw", "base", "-ojf", "-of", result })
            start.ArgumentList.Add(part);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The listener did not start.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(40));
        try
        {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await process.StandardInput.BaseStream.WriteAsync(Wave(samples), limit.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await Task.WhenAll(output, errors).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException("The listener stopped: " + process.ExitCode);
            return Read(await File.ReadAllBytesAsync(result + ".json", limit.Token).ConfigureAwait(false));
        }
        finally
        {
            try { if (!process.HasExited) { process.Kill(); process.WaitForExit(1000); } } catch (Exception) { }
            try { File.Delete(result + ".json"); } catch (Exception) { }
        }
    }

    internal static (List<HeardWord>, string) Read(byte[] json)
    {
        // A token can hold part of a character, so the text is not always valid UTF-8.
        using var document = JsonDocument.Parse(Encoding.UTF8.GetString(json));
        var words = new List<HeardWord>();
        string language = document.RootElement.GetProperty("result").GetProperty("language").GetString() ?? "auto";
        foreach (var segment in document.RootElement.GetProperty("transcription").EnumerateArray())
        {
            string whole = segment.GetProperty("text").GetString()?.Trim() ?? "";
            if (whole.StartsWith('[') || whole.StartsWith('(')) continue; // "[Music]"
            var text = new StringBuilder();
            double at = -1, sure = 0;
            int tokens = 0;
            foreach (var token in segment.GetProperty("tokens").EnumerateArray())
            {
                string part = token.GetProperty("text").GetString() ?? "";
                if (part.StartsWith("[_")) continue;
                if (part.StartsWith(' ') || part.Length > 0 && SongMatch.IsCjk(part[0])) Finish();
                if (text.Length == 0) at = token.TryGetProperty("t_dtw", out var dtw) ? dtw.GetDouble() / 100 : -1;
                text.Append(part);
                sure += token.GetProperty("p").GetDouble();
                tokens++;
            }
            Finish();

            void Finish()
            {
                if (text.Length > 0 && at >= 0 && sure / tokens > .25) words.Add(new HeardWord(text.ToString().Trim(), Math.Max(0, at - Late)));
                text.Clear();
                sure = tokens = 0;
            }
        }
        return (words, language);
    }

    private static byte[] Wave(short[] samples)
    {
        using var stream = new MemoryStream(44 + samples.Length * 2);
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8); w.Write(36 + samples.Length * 2); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(PlayerSound.Rate); w.Write(PlayerSound.Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples.Length * 2);
        foreach (short sample in samples) w.Write(sample);
        w.Flush();
        return stream.ToArray();
    }
}
