using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace IpTrxCtrl.Core
{
    /// <summary>
    /// 0.5.0: registro verboso per il debug («debug.log» nella cartella dei dati). Raccoglie quello che sessioni.log
    /// non dice: pacchetti dei protocolli delle radio in rete (Icom LAN, Kenwood KNS), byte del CAT, comandi TCI,
    /// statistiche dell'audio ogni 10 secondi. Ora al millisecondo e numero del thread. Scrittura in coda (non rallenta
    /// l'audio), due file da 10 MB a rotazione (debug.log e debug.1.log). Si spegne nelle Impostazioni.
    /// </summary>
    public static class DebugLog
    {
        public static string FilePath => Path.Combine(AppSettings.Folder, "debug.log");
        public static string OldPath => Path.Combine(AppSettings.Folder, "debug.1.log");
        private const long MaxBytes = 10L * 1024 * 1024;
        private static readonly ConcurrentQueue<string> Queue = new();
        private static readonly SemaphoreSlim Signal = new(0);
        private static int _started;
        private static volatile bool _enabled = true;

        /// <summary>Acceso di serie dalla 0.5.0 (impostazione «Registro verboso per il debug»).</summary>
        public static bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                Enqueue("DEBUG", value ? "registro verboso acceso" : "registro verboso spento", true);
            }
        }

        public static void Write(string area, string line)
        {
            if (!_enabled) return;
            Enqueue(area, line, false);
        }

        /// <summary>Byte in esadecimale (al massimo «max» byte, poi «…»).</summary>
        public static string Hex(ReadOnlySpan<byte> d, int max = 96)
        {
            var sb = new StringBuilder(Math.Min(d.Length, max) * 3 + 8);
            for (int i = 0; i < d.Length && i < max; i++) { if (i > 0) sb.Append(' '); sb.Append(d[i].ToString("X2")); }
            if (d.Length > max) sb.Append($" … ({d.Length} byte)");
            return sb.ToString();
        }

        /// <summary>Testo del CAT leggibile (i caratteri di controllo come \xNN).</summary>
        public static string Ascii(ReadOnlySpan<byte> d, int max = 200)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < d.Length && i < max; i++)
            {
                byte b = d[i];
                if (b >= 32 && b < 127) sb.Append((char)b); else sb.Append("\\x").Append(b.ToString("X2"));
            }
            if (d.Length > max) sb.Append($"… ({d.Length} byte)");
            return sb.ToString();
        }

        private static void Enqueue(string area, string line, bool force)
        {
            if (!_enabled && !force) return;
            Queue.Enqueue($"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff}Z [{Environment.CurrentManagedThreadId,3}] {area,-10} {line}");
            if (Interlocked.Exchange(ref _started, 1) == 0) _ = Task.Run(WriterAsync);
            Signal.Release();
        }

        private static async Task WriterAsync()
        {
            var sb = new StringBuilder();
            while (true)
            {
                await Signal.WaitAsync();
                await Task.Delay(200);   // si scrive a blocchi
                sb.Clear();
                while (Queue.TryDequeue(out var l)) sb.Append(l).Append(Environment.NewLine);
                while (Signal.CurrentCount > 0) Signal.Wait(0);
                if (sb.Length == 0) continue;
                try
                {
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        try { File.Delete(OldPath); } catch { }
                        try { File.Move(FilePath, OldPath); } catch { }
                    }
                    File.AppendAllText(FilePath, sb.ToString());
                }
                catch { }
            }
        }
    }
}
