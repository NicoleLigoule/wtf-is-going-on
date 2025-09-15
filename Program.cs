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
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        while (true)
        {
            // Elegir track
            var tracks = GetTracks();
            if (tracks.Count == 0)
            {
                Console.WriteLine("No se encontraron .mp3 en la carpeta 'content/music'.");
                return;
            }

            int choice = ShowMenuAndPick(tracks);
            if (choice == -1) return; // salir

            await PlayTrack(tracks[choice]);
        }
    }

    static async Task PlayTrack(string mp3Path)
    {
        string? lrcPath = FindLrcFor(mp3Path);

        Console.WriteLine();
        Console.WriteLine("MP3 path: " + mp3Path);
        Console.WriteLine("LRC path: " + (lrcPath ?? "(no encontrado)"));

        List<(TimeSpan t, string line)> captions = new();
        if (!string.IsNullOrEmpty(lrcPath) && File.Exists(lrcPath))
        {
            try { captions = ParseLrc(lrcPath); }
            catch (Exception ex) { Console.WriteLine($"Error leyendo LRC: {ex.Message}"); }
        }

        using var audio = new AudioFileReader(mp3Path);
        using var output = new WaveOutEvent();
        output.Init(audio);
        output.Play();

        Console.Clear();
        Console.WriteLine("Reproduciendo… (Q = volver al menú)\n");

        using var cts = new CancellationTokenSource();
        Task? displayTask = captions.Count > 0
            ? DisplayLyricsAsync(audio, captions, cts.Token)
            : null;

        while (output.PlaybackState == PlaybackState.Playing)
        {
            DrawHud(audio);

            if (Console.KeyAvailable &&
                char.ToUpperInvariant(Console.ReadKey(true).KeyChar) == 'Q')
                break;

            await Task.Delay(200);
        }

        cts.Cancel();
        output.Stop();
        if (displayTask != null)
        {
            try { await displayTask; }
            catch (TaskCanceledException) { }
        }

        DrawHud(audio);
        Console.WriteLine("\nFinalizado. Presiona ENTER para volver al menú...");
        Console.ReadLine();
    }

    // ============ MENU & TRACKS ============

    static int ShowMenuAndPick(List<string> tracks)
    {
        Console.Clear();
        Console.WriteLine("Elige un track para reproducir:\n");

        for (int i = 0; i < tracks.Count; i++)
        {
            string name = Path.GetFileNameWithoutExtension(tracks[i]);
            Console.WriteLine($"{i + 1}. {name}");
        }
        Console.WriteLine($"{tracks.Count + 1}. Salir");

        Console.WriteLine("\nIngresa un número: ");

        while (true)
        {
            Console.Write("> ");
            string? input = Console.ReadLine();
            if (string.IsNullOrWhiteSpace(input)) continue;

            if (int.TryParse(input, out int idx))
            {
                if (idx >= 1 && idx <= tracks.Count) return idx - 1;
                if (idx == tracks.Count + 1) return -1;
            }

            Console.WriteLine("Opción inválida. Probá de nuevo.");
        }
    }

    static List<string> GetTracks()
    {
        var musicDir = ResolveContentMusicDir();
        var files = Directory.Exists(musicDir)
            ? Directory.EnumerateFiles(musicDir, "*.mp3", SearchOption.TopDirectoryOnly)
                       .OrderBy(Path.GetFileNameWithoutExtension)
                       .ToList()
            : new List<string>();
        return files;
    }

    // ============ PATH HELPERS ============

    static string FindProjectRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 10; i++)
        {
            if (Directory.EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly).Any())
                return dir;
            var parent = Directory.GetParent(dir);
            if (parent == null) break;
            dir = parent.FullName;
        }
        return AppContext.BaseDirectory;
    }

    static string ResolveContentMusicDir()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "content", "music"),
            Path.Combine(FindProjectRoot(), "content", "music"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "content", "music"))
        };

        foreach (var d in candidates.Distinct())
            if (Directory.Exists(d))
                return d;

        return candidates.First();
    }

    static string? FindLrcFor(string mp3Path)
    {
        var name = Path.GetFileNameWithoutExtension(mp3Path);
        var root = FindProjectRoot();
        var ltrRoot = Path.Combine(root, "content", "ltr");
        var ltrBin = Path.Combine(AppContext.BaseDirectory, "content", "ltr");

        var candidates = new[]
        {
            Path.Combine(ltrRoot, name + ".lrc"),
            Path.Combine(ltrBin,  name + ".lrc"),
            Path.Combine(Path.GetDirectoryName(mp3Path) ?? "", name + ".lrc")
        };

        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        return null;
    }

    // ============ LRC PARSER ============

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

                var tag = s.Substring(idx + 1, end - (idx + 1));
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

    // ============ LETRAS & HUD ============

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
                try
                {
                    await Task.Delay(20, ct);
                }
                catch (TaskCanceledException) { break; }
            }
        }
    }

    static void PrintLyricLine(string text)
    {
        Console.Write(new string(' ', Math.Max(0, Console.WindowWidth - 1)));
        Console.SetCursorPosition(0, Console.CursorTop);
        Console.Write("♪ " + text);
    }

    static void DrawHud(AudioFileReader audio)
    {
        var elapsed = audio.CurrentTime;
        var total = audio.TotalTime;
        double pct = (total.TotalSeconds > 0) ? elapsed.TotalSeconds / total.TotalSeconds : 0.0;

        int width = Math.Max(20, Console.WindowWidth - 20);
        int barWidth = Math.Min(50, width);
        int filled = (int)Math.Round(pct * barWidth);

        string bar = "[" + new string('=', Math.Max(0, filled))
                        + new string(' ', Math.Max(0, barWidth - filled)) + "]";

        Console.SetCursorPosition(0, 0);
        var header = $"⏱ {elapsed:mm\\:ss} / {total:mm\\:ss}  ({pct * 100:0}%)";
        Console.Write(header.PadRight(Console.WindowWidth - 1));

        Console.SetCursorPosition(0, 1);
        Console.Write(bar.PadRight(Console.WindowWidth - 1));

        Console.SetCursorPosition(0, 2);
        Console.Write("Presiona Q para salir".PadRight(Console.WindowWidth - 1));

        Console.SetCursorPosition(0, 3);
    }
}
