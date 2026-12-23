using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace IpTrxCtrl.Core
{
    /// <summary>
    /// 0.6.0 (Claude, richiesta di IC8TEM): ogni QSO va anche direttamente nel database SQLite di QLog (qlog.db),
    /// senza passare dall'UDP di WSJT-X. Schema letto dal sorgente di QLog (res/sql/migration_*.sql, core/Migration.cpp):
    /// - tabella «contacts»: start_time/end_time come testo ISO UTC con millisecondi e «Z» (come li scrive Qt);
    /// - il trigger «insert_contacts_autovalue» di QLog usa la funzione REGEXP, che QLog registra da sé
    ///   (QSQLITE_ENABLE_REGEXP): qui va registrata anche sulla nostra connessione, altrimenti l'inserimento fallisce;
    /// - DXCC, paese, continente, zone CQ e ITU si cercano nelle tabelle di prefissi di QLog stesso
    ///   (dxcc_prefixes_ad1c / dxcc_entities_ad1c, o i nomi vecchi senza «_ad1c»), come fa QLog quando si inserisce a mano;
    /// - si scrivono solo le colonne che il database ha davvero (PRAGMA table_info), così regge versioni diverse di QLog;
    /// - doppione (stesso nominativo, banda e modo entro 30 minuti, la regola di QLog) → non si inserisce.
    /// QLog può restare aperto: SQLite gestisce l'accesso; il nuovo QSO compare in QLog al prossimo aggiornamento della lista.
    /// </summary>
    public static class QLogDb
    {
        /// <summary>Percorso predefinito di qlog.db (QStandardPaths::AppLocalDataLocation, organizzazione «hamradio», programma «QLog»).</summary>
        public static string DefaultPath()
        {
            foreach (var p in Candidates()) if (File.Exists(p)) return p;
            return Candidates().FirstOrDefault() ?? "";
        }

        private static IEnumerable<string> Candidates()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (OperatingSystem.IsWindows())
            {
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "hamradio", "QLog", "qlog.db");
            }
            else if (OperatingSystem.IsMacOS())
            {
                yield return Path.Combine(home, "Library", "Application Support", "hamradio", "QLog", "qlog.db");
            }
            else
            {
                string xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? "";
                if (xdg.Length == 0) xdg = Path.Combine(home, ".local", "share");
                yield return Path.Combine(xdg, "hamradio", "QLog", "qlog.db");
                // QLog installato da Flathub
                yield return Path.Combine(home, ".var", "app", "io.github.foldynl.QLog", "data", "hamradio", "QLog", "qlog.db");
            }
        }

        /// <summary>Inserisce il QSO. Ritorna un messaggio per il registro della sessione (mai eccezioni).</summary>
        public static string Insert(Qso q, string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) path = DefaultPath();
                if (!File.Exists(path)) return "QLOG database non trovato: " + path;
                var csb = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, DefaultTimeout = 10, Pooling = false };
                using var db = new SqliteConnection(csb.ToString());
                db.Open();
                db.CreateFunction("regexp", (string? pattern, string? input) =>
                    pattern != null && input != null && Regex.IsMatch(input, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(200)));
                using (var busy = db.CreateCommand()) { busy.CommandText = "PRAGMA busy_timeout = 10000"; busy.ExecuteNonQuery(); }

                var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var ti = db.CreateCommand())
                {
                    ti.CommandText = "PRAGMA table_info(contacts)";
                    using var r = ti.ExecuteReader();
                    while (r.Read()) cols.Add(r.GetString(1));
                }
                if (!cols.Contains("callsign") || !cols.Contains("start_time")) return "QLOG il file non è un database di QLog: " + path;

                string call = q.Call.Trim().ToUpperInvariant();
                var (mode, sub) = QsoLog.AdifMode(q.Mode);
                string band = q.Band.Length > 0 ? q.Band : QsoLog.BandOf(q.FreqHz);
                string start = Iso(q.OnUtc), end = Iso(q.OffUtc == DateTime.MinValue ? q.OnUtc : q.OffUtc);

                // doppione: stesso nominativo, banda e modo entro 30 minuti (come il controllo dell'importazione di QLog)
                using (var dup = db.CreateCommand())
                {
                    dup.CommandText = "SELECT COUNT(*) FROM contacts WHERE upper(callsign) = $c AND band = $b AND mode = $m "
                                    + "AND ABS(JULIANDAY(start_time) - JULIANDAY($t)) * 24 * 60 < 30";
                    dup.Parameters.AddWithValue("$c", call);
                    dup.Parameters.AddWithValue("$b", band);
                    dup.Parameters.AddWithValue("$m", mode);
                    dup.Parameters.AddWithValue("$t", q.OnUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                    if (Convert.ToInt64(dup.ExecuteScalar(), CultureInfo.InvariantCulture) > 0) return $"QLOG {call} già presente (doppione entro 30 minuti): non inserito";
                }

                var v = new Dictionary<string, object?>
                {
                    ["start_time"] = start, ["end_time"] = end, ["callsign"] = call,
                    ["rst_sent"] = Null(q.RstSent), ["rst_rcvd"] = Null(q.RstRcvd),
                    ["freq"] = q.FreqHz > 0 ? q.FreqHz / 1e6 : null, ["band"] = Null(band),
                    ["mode"] = Null(mode), ["submode"] = Null(sub),
                    ["name"] = Null(q.Name), ["qth"] = Null(q.Qth), ["gridsquare"] = Null(q.Grid.ToUpperInvariant()),
                    ["comment"] = Null(q.Comment), ["operator"] = Null(q.Operator.ToUpperInvariant()),
                    ["station_callsign"] = Null(q.StationCall.ToUpperInvariant()), ["my_gridsquare"] = Null(q.MyGrid.ToUpperInvariant()),
                };
                var dx = LookupDxcc(db, call);
                if (dx != null)
                {
                    v["dxcc"] = dx.Value.id; v["country"] = dx.Value.name; v["cont"] = dx.Value.cont;
                    v["cqz"] = dx.Value.cqz; v["ituz"] = dx.Value.ituz;
                }

                var use = v.Where(kv => cols.Contains(kv.Key) && kv.Value != null).ToList();
                using var ins = db.CreateCommand();
                ins.CommandText = $"INSERT INTO contacts ({string.Join(", ", use.Select(kv => "\"" + kv.Key + "\""))}) "
                                + $"VALUES ({string.Join(", ", use.Select((_, i) => "$p" + i))})";
                for (int i = 0; i < use.Count; i++) ins.Parameters.AddWithValue("$p" + i, use[i].Value);
                ins.ExecuteNonQuery();
                return $"QLOG {call} inserito in {path}" + (dx == null ? " (DXCC non trovato: lo completa QLog con «Aggiorna DXCC»)" : $" ({dx.Value.name})");
            }
            catch (Exception ex)
            {
                return "QLOG inserimento non riuscito: " + ex.Message;
            }
        }

        private static string Iso(DateTime utc) =>
            DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        private static object? Null(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        /// <summary>DXCC dalle tabelle di QLog: prima il nominativo esatto, poi il prefisso più lungo.</summary>
        private static (long id, string name, string cont, long cqz, long ituz)? LookupDxcc(SqliteConnection db, string call)
        {
            string pfxT, entT;
            if (TableExists(db, "dxcc_prefixes_ad1c") && TableExists(db, "dxcc_entities_ad1c")) { pfxT = "dxcc_prefixes_ad1c"; entT = "dxcc_entities_ad1c"; }
            else if (TableExists(db, "dxcc_prefixes") && TableExists(db, "dxcc_entities")) { pfxT = "dxcc_prefixes"; entT = "dxcc_entities"; }
            else return null;

            string sql = $"SELECT e.id, e.name, COALESCE(p.cont, e.cont), "
                       + $"CASE WHEN p.cqz != 0 THEN p.cqz ELSE e.cqz END, CASE WHEN p.ituz != 0 THEN p.ituz ELSE e.ituz END "
                       + $"FROM {pfxT} p INNER JOIN {entT} e ON p.dxcc = e.id WHERE p.prefix = $p AND p.exact = $x LIMIT 1";
            (long, string, string, long, long)? Find(string prefix, int exact)
            {
                using var c = db.CreateCommand();
                c.CommandText = sql;
                c.Parameters.AddWithValue("$p", prefix);
                c.Parameters.AddWithValue("$x", exact);
                using var r = c.ExecuteReader();
                if (!r.Read()) return null;
                return (r.GetInt64(0), r.IsDBNull(1) ? "" : r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2),
                        r.IsDBNull(3) ? 0 : r.GetInt64(3), r.IsDBNull(4) ? 0 : r.GetInt64(4));
            }

            var exactHit = Find(call, 1);
            if (exactHit != null) return exactHit;
            string b = BaseForPrefix(call);
            for (int len = b.Length; len >= 1; len--)
            {
                var hit = Find(b[..len], 0);
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>Parte del nominativo da cui cercare il prefisso: «EA8/IC8TEM» → EA8, «IC8TEM/P» → IC8TEM.</summary>
        private static string BaseForPrefix(string call)
        {
            var parts = call.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 1) return call;
            string[] suffixes = { "P", "M", "MM", "AM", "QRP", "A", "LH", "B" };
            var keep = parts.Where(x => !suffixes.Contains(x)).ToList();
            if (keep.Count == 0) return parts[0];
            if (keep.Count == 1) return keep[0];
            // prefisso di un altro paese davanti o dietro: si prende la parte più corta (es. «F/IC8TEM», «IC8TEM/F»)
            return keep.OrderBy(x => x.Length).First();
        }

        private static bool TableExists(SqliteConnection db, string name)
        {
            using var c = db.CreateCommand();
            c.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $n";
            c.Parameters.AddWithValue("$n", name);
            return c.ExecuteScalar() != null;
        }
    }
}
