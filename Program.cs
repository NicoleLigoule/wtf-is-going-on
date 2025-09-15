using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;

class Program
{
    static async Task Main(string[] args)
    {
        // Paths
        string basePath = AppContext.BaseDirectory;
        string mp3Path = Path.Combine(basePath, "music", "september.mp3");
        string lrcPath = Path.Combine(basePath, "music", "september.lrc");

        // Logs utiles
        Console.WriteLine("BaseDir: " + basePath);
        Console.WriteLine("MP3 path: " + mp3Path);
        Console.WriteLine("LRC path: " + lrcPath);

        if (!File.Exists(mp3Path))
        {
            Console.WriteLine($"MP3 no encontrado: {mp3Path}");
            return;
        }

        // LRC opcional: si no existe, sigo sin letras
        List<(TimeSpan t, string line)> captions = new();
        if (File.Exists(lrcPath))
        {
            try
            {
                captions = ParseLrc(lrcPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error leyendo LRC: {ex.Message}");
            }
        }

        using var audio = new AudioFileReader(mp3Path);
        using var output = new WaveOutEvent();

        output.Init(audio);
        output.Play();

        Console.Clear();
        Console.WriteLine("Reproduciendo… (presiona Q para salir)\n");

        // letras
        using var cts = new CancellationTokenSource();
        Task? displayTask = null;
        if (captions.Count > 0)
            displayTask = DisplayLyricsAsync(audio, captions, cts.Token);

        // Loop principal: actualiza HUD (contador + barra) y escucha tecla Q
        while (output.PlaybackState == PlaybackState.Playing)
        {
            DrawHud(audio);               // <-- contador + barra de progreso

            if (Console.KeyAvailable &&
                char.ToUpperInvariant(Console.ReadKey(true).KeyChar) == 'Q')
                break;

            await Task.Delay(200);
        }

        cts.Cancel();
        output.Stop();
        if (displayTask != null) await displayTask;

        // Una última actualización de HUD al finalizar
        DrawHud(audio);
        Console.WriteLine("\nFinalizado.");
    }

    // ---------- LRC ----------
    static List<(TimeSpan t, string line)> ParseLrc(string path)
    {
        var result = new List<(TimeSpan t, string line)>();
        var lines = File.ReadAllLines(path);

        foreach (var raw in lines)
        {
            var s = raw.Trim();
            if (s.Length == 0) continue;

            int idx = 0;
            var stamps = new List<TimeSpan>();
            while (idx < s.Length && s[idx] == '[')
            {
                int end = s.IndexOf(']', idx + 1);
                if (end < 0) break;

                var tag = s.Substring(idx + 1, end - (idx + 1)); // mm:ss[.ff]
                if (TryParseLrcTime(tag, out var ts)) stamps.Add(ts);

                idx = end + 1;
            }

            var text = s.Substring(idx).Trim();
            foreach (var ts in stamps)
                result.Add((ts, text));
        }

        return result.OrderBy(x => x.t).ToList();
    }

    static bool TryParseLrcTime(string tag, out TimeSpan ts)
    {
        ts = default;
        var parts = tag.Split(':');
        if (parts.Length != 2) return false;

        if (!int.TryParse(parts[0], out int mm)) return false;

        if (double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec))
        {
            ts = TimeSpan.FromMinutes(mm) + TimeSpan.FromSeconds(sec);
            return true;
        }
        return false;
    }

    // ---------- Mostrar letras sincronizadas ----------
    static async Task DisplayLyricsAsync(AudioFileReader audio,
                                         List<(TimeSpan t, string line)> caps,
                                         CancellationToken ct)
    {
        int i = 0;
        while (!ct.IsCancellationRequested && i < caps.Count)
        {
            var currentPos = audio.CurrentTime;
            var (target, text) = caps[i];

            if (currentPos >= target)
            {
                Console.SetCursorPosition(0, 3);
                PrintLyricLine(text);
                i++;
            }
            else
            {
                await Task.Delay(20, ct);
            }
        }
    }

    static void PrintLyricLine(string text)
    {
        Console.Write(new string(' ', Math.Max(0, Console.WindowWidth - 1)));
        Console.SetCursorPosition(0, Console.CursorTop);
        Console.Write("♪ " + text);
    }

    // ---------- HUD: contador + barra de progreso ----------
    static void DrawHud(AudioFileReader audio)
    {
        var elapsed = audio.CurrentTime;
        var total = audio.TotalTime;
        double pct = (total.TotalSeconds > 0) ? elapsed.TotalSeconds / total.TotalSeconds : 0.0;

        // barra
        int width = Math.Max(20, Console.WindowWidth - 20);
        int barWidth = Math.Min(50, width);
        int filled = (int)Math.Round(pct * barWidth);

        string bar = "[" + new string('=', Math.Max(0, filled))
                        + new string(' ', Math.Max(0, barWidth - filled)) + "]";

        // Linea 0: tiempo
        Console.SetCursorPosition(0, 0);
        var header = $"⏱ {elapsed:mm\\:ss} / {total:mm\\:ss}  ({pct * 100:0}%)";
        Console.Write(header.PadRight(Console.WindowWidth - 1));

        // Linea 1: barra
        Console.SetCursorPosition(0, 1);
        Console.Write(bar.PadRight(Console.WindowWidth - 1));

        // Linea 2: instruccion
        Console.SetCursorPosition(0, 2);
        Console.Write("Presiona Q para salir".PadRight(Console.WindowWidth - 1));

        Console.SetCursorPosition(0, 3);
    }
}
