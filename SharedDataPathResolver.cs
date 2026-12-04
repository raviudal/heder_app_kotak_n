using System;
using System.IO;

namespace FyersDesktopApp
{
    public static class SharedDataPathResolver
    {
        private static readonly string _sharedDataPath;

        static SharedDataPathResolver()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string resolvedPath = baseDir;

            // Search up to 5 levels of parent directories for settings.json or fyers_access_token.txt
            for (int i = 0; i < 5; i++)
            {
                string tokenTest = Path.Combine(baseDir, "fyers_access_token.txt");
                string settingsTest = Path.Combine(baseDir, "settings.json");
                string csvTest = Path.Combine(baseDir, "fyers_instrument_token_file.csv");

                if (File.Exists(tokenTest) || File.Exists(settingsTest) || File.Exists(csvTest))
                {
                    resolvedPath = baseDir;
                    Console.WriteLine(string.Format("[INFO] SharedDataPathResolver: Found token/settings files at: {0}", resolvedPath));
                    break;
                }

                var parent = Directory.GetParent(baseDir);
                if (parent == null) break;
                baseDir = parent.FullName;
            }

            _sharedDataPath = resolvedPath;
        }

        public static string SharedDataPath
        {
            get { return _sharedDataPath; }
        }

        public static string GetTokenFilePath()
        {
            return Path.Combine(_sharedDataPath, "fyers_access_token.txt");
        }

        public static string GetInstrumentTokensFilePath()
        {
            return Path.Combine(_sharedDataPath, "fyers_instrument_token_file.csv");
        }

        public static string GetSettingsFilePath()
        {
            return Path.Combine(_sharedDataPath, "settings.json");
        }

        public static string GetDatabaseDirectory()
        {
            string dbDir = Path.Combine(_sharedDataPath, "strategy_data");
            if (!Directory.Exists(dbDir))
            {
                Directory.CreateDirectory(dbDir);
            }
            return dbDir;
        }

        public static string GetDatabaseFilePath(string name)
        {
            return Path.Combine(GetDatabaseDirectory(), string.Format("{0}.db", name));
        }
    }
}
