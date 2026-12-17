using System;

namespace TimberbornAutomation
{
    /// <summary>
    /// Command-line switches. The mod does nothing unless -automation is given.
    /// Everything else about a run belongs in the scenario file, not in new switches.
    ///
    ///   Timberborn.exe -automation -automationScenario C:\s\basic.json
    ///     -automationRole host -automationOut C:\results [-automationKeepAlive]
    /// </summary>
    public static class AutomationArgs
    {
        private static readonly string[] args = Environment.GetCommandLineArgs();

        public static bool Enabled { get; } = Has("automation");

        /// <summary>Scenario JSON file (see Scenario).</summary>
        public static string ScenarioPath { get; } = GetString("automationScenario", null);

        /// <summary>
        /// Which instance this is ("main" by default). Triggers can be limited
        /// to a role, so one scenario can drive several cooperating instances.
        /// </summary>
        public static string Role { get; } = GetString("automationRole", "main");

        /// <summary>Directory the result-ROLE.json file is written to.</summary>
        public static string OutDir { get; } = GetString("automationOut", null);

        /// <summary>
        /// Don't quit after finishing (the runner stops this instance once the
        /// others are done). For instances others depend on, such as a server.
        /// </summary>
        public static bool KeepAlive { get; } = Has("automationKeepAlive");

        private static int IndexOf(string key) => Array.IndexOf(args, "-" + key);

        private static bool Has(string key) => IndexOf(key) >= 0;

        private static string GetString(string key, string fallback)
        {
            int i = IndexOf(key);
            if (i < 0 || i + 1 >= args.Length) return fallback;
            return args[i + 1];
        }
    }
}
