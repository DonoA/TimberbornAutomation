using Newtonsoft.Json.Linq;
using System;
using UnityEngine;

namespace TimberbornAutomation
{
    /// <summary>
    /// Public API for mods under test. Every member is safe to call when
    /// automation is off (they do nothing).
    ///
    /// Mods that must also run without this mod installed should call it
    /// through reflection, using only the members taking plain .NET types
    /// (RegisterAction(string, Func&lt;string, Func&lt;bool&gt;&gt;), Raise,
    /// Sample, Increment, Finish, Enabled, Role). See README.md.
    /// </summary>
    public static class Automation
    {
        private const string Prefix = "[Automation] ";
        private static int loads = 0;

        /// <summary>True when the game was started with -automation.</summary>
        public static bool Enabled => AutomationArgs.Enabled;

        /// <summary>This instance's role (-automationRole), "main" by default.</summary>
        public static string Role => AutomationArgs.Role;

        /// <summary>Game loads in this process so far, minus one (0 during the first game).</summary>
        public static int Epoch => Math.Max(0, loads - 1);

        /// <summary>Ticks since the current game loaded.</summary>
        public static int Tick { get; internal set; }

        /// <summary>Set by the setFrameRate action; enforced every frame (-1 = uncapped).</summary>
        internal static int? FrameRateOverride { get; set; }

        /// <summary>True once the run has finished (results written).</summary>
        public static bool Finished => Results.Finished;

        /// <summary>
        /// Registers an action scenarios can name. args is the trigger's
        /// "args" object as JSON. Return null when done, or a poll function
        /// that is called each frame until it returns true.
        /// </summary>
        public static void RegisterAction(string name, Func<string, Func<bool>> action)
        {
            Triggers.Register(name, ctx => action(ctx.Args.ToString(Newtonsoft.Json.Formatting.None)));
        }

        /// <summary>Registers an action that takes the full context.</summary>
        public static void RegisterAction(string name, AutomationAction action)
        {
            Triggers.Register(name, action);
        }

        /// <summary>
        /// Raises a checkpoint; matching triggers run from the next frame.
        /// Prefix your mod's checkpoint names (e.g. "bb.desync").
        /// </summary>
        public static void Raise(string checkpoint)
        {
            if (Enabled) Triggers.Raise(checkpoint, false);
        }

        /// <summary>
        /// Records one sample of a named series (e.g. per-tick hashes), tagged
        /// with the epoch. values is serialized to JSON (anonymous objects work).
        /// The runner can compare a series between instances.
        /// </summary>
        public static void Sample(string series, int tick, object values)
        {
            if (Enabled) Results.Sample(series, Epoch, tick, values);
        }

        /// <summary>Adds to a named counter in the results (scenarios can expect a value).</summary>
        public static void Increment(string counter, int amount)
        {
            if (Enabled) Results.Increment(counter, amount);
        }

        /// <summary>Ends the run now: writes results and quits (unless kept alive).</summary>
        public static void Finish(string status, string detail)
        {
            if (Enabled) Results.Finish(status, detail);
        }

        public static void Log(string message) => Debug.Log(Prefix + message);
        public static void LogWarning(string message) => Debug.LogWarning(Prefix + message);
        public static void LogError(string message) => Debug.LogError(Prefix + message);

        internal static void Install()
        {
            if (!Enabled)
            {
                Log("Installed but inactive (start the game with -automation to use it)");
                return;
            }
            // Instances share one machine; an unfocused one must keep running.
            Application.runInBackground = true;
            Results.Install();
            SingleInstanceReleaser.Release(name => name.IndexOf("SingleInstanceMutex", StringComparison.OrdinalIgnoreCase) >= 0);
            BuiltInActions.Register();
            try
            {
                Triggers.Load(AutomationArgs.ScenarioPath);
            }
            catch (Exception e)
            {
                Results.Finish("error", $"Could not load scenario {AutomationArgs.ScenarioPath}: {e.Message}");
                return;
            }
            // The runner waits for this line to know the mod manager was passed.
            Log($"Loaded: role={Role} scenario={AutomationArgs.ScenarioPath} out={AutomationArgs.OutDir}" +
                (AutomationArgs.KeepAlive ? " keepAlive" : ""));
        }

        internal static void OnGameCreated()
        {
            loads++;
            Tick = 0;
        }

        /// <summary>Shared per-frame work for the menu and game services.</summary>
        internal static void Update()
        {
            if (Results.Finished) return;
            // The game re-applies the player's settings on every scene load.
            Application.runInBackground = true;
            if (FrameRateOverride.HasValue)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = FrameRateOverride.Value;
            }
            if (Time.realtimeSinceStartup > Triggers.Scenario.timeoutSec)
            {
                Results.Finish("timeout", $"Timed out after {Triggers.Scenario.timeoutSec}s (epoch {Epoch}, tick {Tick})");
                return;
            }
            Triggers.Update();
        }
    }
}
