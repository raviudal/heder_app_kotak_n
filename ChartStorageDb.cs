using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FyersDesktopApp
{
    public static class ChartStorageDb
    {
        private static readonly object _lock = new object();
        private static bool _initialized = false;

        private static string GetConnectionString()
        {
            string dbDir = SharedDataPathResolver.GetDatabaseDirectory();
            if (!Directory.Exists(dbDir))
            {
                Directory.CreateDirectory(dbDir);
            }
            string dbPath = Path.Combine(dbDir, "underlying_chart_storage.db");
            return "Data Source=" + dbPath + ";Version=3;BusyTimeout=5000;";
        }

        public static void InitializeDatabase()
        {
            if (_initialized) return;
            lock (_lock)
            {
                if (_initialized) return;
                try
                {
                    using (var conn = new SQLiteConnection(GetConnectionString()))
                    {
                        conn.Open();

                        // Table 1: Global tool settings, drawing properties, favorites
                        string sqlSettings = @"
                            CREATE TABLE IF NOT EXISTS chart_settings (
                                key TEXT PRIMARY KEY,
                                value TEXT,
                                updated_at TEXT
                            );";
                        using (var cmd = new SQLiteCommand(sqlSettings, conn))
                        {
                            cmd.ExecuteNonQuery();
                        }

                        // Table 2: Underlying chart states & annotations per underlying symbol (e.g. NIFTY, BANKNIFTY)
                        string sqlStates = @"
                            CREATE TABLE IF NOT EXISTS underlying_chart_states (
                                symbol TEXT PRIMARY KEY,
                                state_json TEXT,
                                drawings_json TEXT,
                                updated_at TEXT
                            );";
                        using (var cmd = new SQLiteCommand(sqlStates, conn))
                        {
                            cmd.ExecuteNonQuery();
                        }

                        // Table 3: Scalper multi-chart states & annotations per symbol
                        string sqlScalper = @"
                            CREATE TABLE IF NOT EXISTS scalper_chart_states (
                                symbol TEXT PRIMARY KEY,
                                state_json TEXT,
                                drawings_json TEXT,
                                updated_at TEXT
                            );";
                        using (var cmd = new SQLiteCommand(sqlScalper, conn))
                        {
                            cmd.ExecuteNonQuery();
                        }
                    }
                    _initialized = true;
                    Console.WriteLine("[INFO] ChartStorageDb initialized successfully.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[ERROR] ChartStorageDb.InitializeDatabase failed: " + ex.Message);
                }
            }
        }

        public static void SaveChartSetting(string key, string value)
        {
            if (string.IsNullOrEmpty(key)) return;
            InitializeDatabase();
            lock (_lock)
            {
                try
                {
                    using (var conn = new SQLiteConnection(GetConnectionString()))
                    {
                        conn.Open();
                        string sql = @"
                            INSERT INTO chart_settings (key, value, updated_at)
                            VALUES (@key, @value, @updated_at)
                            ON CONFLICT(key) DO UPDATE SET
                                value = excluded.value,
                                updated_at = excluded.updated_at;";
                        using (var cmd = new SQLiteCommand(sql, conn))
                        {
                            cmd.Parameters.AddWithValue("@key", key);
                            cmd.Parameters.AddWithValue("@value", value ?? string.Empty);
                            cmd.Parameters.AddWithValue("@updated_at", DateTime.UtcNow.ToString("o"));
                            cmd.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[DB ERR] SaveChartSetting: " + ex.Message);
                }
            }
        }

        public static void RemoveChartSetting(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            InitializeDatabase();
            lock (_lock)
            {
                try
                {
                    using (var conn = new SQLiteConnection(GetConnectionString()))
                    {
                        conn.Open();
                        string sql = "DELETE FROM chart_settings WHERE key = @key;";
                        using (var cmd = new SQLiteCommand(sql, conn))
                        {
                            cmd.Parameters.AddWithValue("@key", key);
                            cmd.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[DB ERR] RemoveChartSetting: " + ex.Message);
                }
            }
        }

        public static Dictionary<string, string> GetAllChartSettings()
        {
            InitializeDatabase();
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            lock (_lock)
            {
                try
                {
                    using (var conn = new SQLiteConnection(GetConnectionString()))
                    {
                        conn.Open();
                        string sql = "SELECT key, value FROM chart_settings;";
                        using (var cmd = new SQLiteCommand(sql, conn))
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string k = reader["key"] != DBNull.Value ? reader["key"].ToString() : null;
                                string v = reader["value"] != DBNull.Value ? reader["value"].ToString() : null;
                                if (!string.IsNullOrEmpty(k))
                                {
                                    dict[k] = v ?? string.Empty;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[DB ERR] GetAllChartSettings: " + ex.Message);
                }
            }
            return dict;
        }

        public static void SaveChartState(string symbol, string stateJson)
        {
            if (string.IsNullOrEmpty(symbol) || string.IsNullOrEmpty(stateJson)) return;
            InitializeDatabase();
            string sym = symbol.Trim().ToUpperInvariant();

            string drawingsJson = "[]";
            try
            {
                var parsed = JObject.Parse(stateJson);
                var charts = parsed["charts"] as JArray;
                var firstChart = (charts != null && charts.Count > 0) ? charts[0] as JObject : null;
                var panes = firstChart != null ? firstChart["panes"] as JArray : null;
                if (panes != null)
                {
                    var drawings = new JArray();
                    foreach (var pane in panes)
                    {
                        var sources = pane["sources"] as JArray;
                        if (sources == null) continue;
                        foreach (var src in sources)
                        {
                            string srcType = (string)src["type"];
                            if (!string.IsNullOrEmpty(srcType) && srcType.StartsWith("LineTool"))
                            {
                                drawings.Add(src);
                            }
                        }
                    }
                    drawingsJson = drawings.ToString(Formatting.None);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[DB ERR] SaveChartState extract drawings: " + ex.Message);
            }

            lock (_lock)
            {
                try
                {
                    using (var conn = new SQLiteConnection(GetConnectionString()))
                    {
                        conn.Open();
                        string sql = @"
                            INSERT INTO underlying_chart_states (symbol, state_json, drawings_json, updated_at)
                            VALUES (@symbol, @state_json, @drawings_json, @updated_at)
                            ON CONFLICT(symbol) DO UPDATE SET
                                state_json = excluded.state_json,
                                drawings_json = excluded.drawings_json,
                                updated_at = excluded.updated_at;";
                        using (var cmd = new SQLiteCommand(sql, conn))
                        {
                            cmd.Parameters.AddWithValue("@symbol", sym);
                            cmd.Parameters.AddWithValue("@state_json", stateJson);
                            cmd.Parameters.AddWithValue("@drawings_json", drawingsJson);
                            cmd.Parameters.AddWithValue("@updated_at", DateTime.UtcNow.ToString("o"));
                            cmd.ExecuteNonQuery();
                        }

                        // Also update GLOBAL state as fallback template for other underlyings
                        if (sym != "GLOBAL")
                        {
                            using (var cmdGlobal = new SQLiteCommand(sql, conn))
                            {
                                cmdGlobal.Parameters.AddWithValue("@symbol", "GLOBAL");
                                cmdGlobal.Parameters.AddWithValue("@state_json", stateJson);
                                cmdGlobal.Parameters.AddWithValue("@drawings_json", drawingsJson);
                                cmdGlobal.Parameters.AddWithValue("@updated_at", DateTime.UtcNow.ToString("o"));
                                cmdGlobal.ExecuteNonQuery();
                            }
                        }
                    }
                    Console.WriteLine(string.Format("[INFO] ChartStorageDb: Persisted chart state and drawings for symbol={0}", sym));
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[DB ERR] SaveChartState: " + ex.Message);
                }
            }
        }

        public static string GetChartState(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return null;
            InitializeDatabase();
            string sym = symbol.Trim().ToUpperInvariant();
            lock (_lock)
            {
                try
                {
                    using (var conn = new SQLiteConnection(GetConnectionString()))
                    {
                        conn.Open();
                        string sql = "SELECT state_json FROM underlying_chart_states WHERE symbol = @symbol LIMIT 1;";
                        using (var cmd = new SQLiteCommand(sql, conn))
                        {
                            cmd.Parameters.AddWithValue("@symbol", sym);
                            var result = cmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value)
                            {
                                return result.ToString();
                            }
                        }

                        // Fallback to GLOBAL template if symbol-specific state is not found
                        if (sym != "GLOBAL")
                        {
                            string sqlGlobal = "SELECT state_json FROM underlying_chart_states WHERE symbol = 'GLOBAL' LIMIT 1;";
                            using (var cmdGlobal = new SQLiteCommand(sqlGlobal, conn))
                            {
                                var resGlobal = cmdGlobal.ExecuteScalar();
                                if (resGlobal != null && resGlobal != DBNull.Value)
                                {
                                    return resGlobal.ToString();
                                }
                            }
                        }
                        return null;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[DB ERR] GetChartState: " + ex.Message);
                    return null;
                }
            }
        }

        public static string GetStockDrawings(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return null;
            InitializeDatabase();
            string sym = symbol.Trim().ToUpperInvariant();
            lock (_lock)
            {
                try
                {
                    using (var conn = new SQLiteConnection(GetConnectionString()))
                    {
                        conn.Open();
                        string sql = "SELECT drawings_json FROM underlying_chart_states WHERE symbol = @symbol LIMIT 1;";
                        using (var cmd = new SQLiteCommand(sql, conn))
                        {
                            cmd.Parameters.AddWithValue("@symbol", sym);
                            var result = cmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value)
                            {
                                return result.ToString();
                            }
                        }

                        // Fallback to GLOBAL template if symbol-specific state is not found
                        if (sym != "GLOBAL")
                        {
                            string sqlGlobal = "SELECT drawings_json FROM underlying_chart_states WHERE symbol = 'GLOBAL' LIMIT 1;";
                            using (var cmdGlobal = new SQLiteCommand(sqlGlobal, conn))
                            {
                                var resGlobal = cmdGlobal.ExecuteScalar();
                                if (resGlobal != null && resGlobal != DBNull.Value)
                                {
                                    return resGlobal.ToString();
                                }
                            }
                        }
                        return null;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[DB ERR] GetStockDrawings: " + ex.Message);
                    return null;
                }
            }
        }

        public static void SaveScalperChartState(string symbol, string stateJson)
        {
            if (string.IsNullOrEmpty(symbol) || string.IsNullOrEmpty(stateJson)) return;
            InitializeDatabase();
            string sym = symbol.Trim().ToUpperInvariant();

            lock (_lock)
            {
                try
                {
                    using (var conn = new SQLiteConnection(GetConnectionString()))
                    {
                        conn.Open();
                        string sql = @"
                            INSERT INTO scalper_chart_states (symbol, state_json, drawings_json, updated_at)
                            VALUES (@symbol, @state_json, '', @updated_at)
                            ON CONFLICT(symbol) DO UPDATE SET
                                state_json = excluded.state_json,
                                updated_at = excluded.updated_at;";
                        using (var cmd = new SQLiteCommand(sql, conn))
                        {
                            cmd.Parameters.AddWithValue("@symbol", sym);
                            cmd.Parameters.AddWithValue("@state_json", stateJson);
                            cmd.Parameters.AddWithValue("@updated_at", DateTime.UtcNow.ToString("o"));
                            cmd.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[DB ERR] SaveScalperChartState: " + ex.Message);
                }
            }
        }

        public static string GetScalperChartState(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return null;
            InitializeDatabase();
            string sym = symbol.Trim().ToUpperInvariant();
            lock (_lock)
            {
                try
                {
                    using (var conn = new SQLiteConnection(GetConnectionString()))
                    {
                        conn.Open();
                        string sql = "SELECT state_json FROM scalper_chart_states WHERE symbol = @symbol LIMIT 1;";
                        using (var cmd = new SQLiteCommand(sql, conn))
                        {
                            cmd.Parameters.AddWithValue("@symbol", sym);
                            var result = cmd.ExecuteScalar();
                            if (result != null && result != DBNull.Value)
                            {
                                return result.ToString();
                            }
                        }

                        if (sym != "GLOBAL")
                        {
                            string sqlGlobal = "SELECT state_json FROM scalper_chart_states WHERE symbol = 'GLOBAL' LIMIT 1;";
                            using (var cmdGlobal = new SQLiteCommand(sqlGlobal, conn))
                            {
                                var resGlobal = cmdGlobal.ExecuteScalar();
                                if (resGlobal != null && resGlobal != DBNull.Value)
                                {
                                    return resGlobal.ToString();
                                }
                            }
                        }
                        return null;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[DB ERR] GetScalperChartState: " + ex.Message);
                    return null;
                }
            }
        }
    }
}
