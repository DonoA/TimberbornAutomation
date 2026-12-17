using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.IO;

namespace TimberbornAutomation
{
    /// <summary>
    /// A scenario file. The mod reads the triggers, ticks and timeoutSec;
    /// tools/Run-Scenario.ps1 reads the rest (save, instances, requiresMods,
    /// expect). See README.md for the format.
    /// </summary>
    public class Scenario
    {
        public string name = "(none)";
        public string description;

        /// <summary>
        /// Finish with status "completed" once a loaded game has run this many
        /// ticks (counted per load). Null: no tick limit.
        /// </summary>
        public int? ticks;

        /// <summary>Wall-clock seconds from game start before finishing with "timeout".</summary>
        public int timeoutSec = 600;

        public List<Trigger> triggers = new List<Trigger>();

        public static Scenario Load(string path)
        {
            return JsonConvert.DeserializeObject<Scenario>(File.ReadAllText(path)) ?? new Scenario();
        }
    }

    /// <summary>Runs an action when a checkpoint is reached.</summary>
    public class Trigger
    {
        /// <summary>Checkpoint name (see Checkpoints, plus any a mod raises).</summary>
        public string at;

        /// <summary>For the "tick" checkpoint: the tick to fire at (1 = first tick after load).</summary>
        public int? tick;

        /// <summary>Only fire in this epoch (0 = first game load in this process).</summary>
        public int? epoch;

        /// <summary>Only fire in this instance (-automationRole); "any" (default) for all.</summary>
        public string role = "any";

        /// <summary>Action name (see README.md).</summary>
        public string action;

        /// <summary>Action-specific arguments.</summary>
        public JObject args = new JObject();

        /// <summary>How many times this trigger may fire; 0 = unlimited.</summary>
        public int times = 1;

        /// <summary>Wait this many real seconds before running the action.</summary>
        public float delaySec = 0;

        [JsonIgnore]
        public int fired = 0;

        public override string ToString()
        {
            string when = at == Checkpoints.Tick ? $"tick {tick}" : at;
            if (epoch.HasValue) when += $" (epoch {epoch})";
            if (delaySec > 0) when += $" +{delaySec}s";
            return $"{when} -> {action} [{role}]";
        }
    }

    /// <summary>Checkpoints raised by this mod. Other mods raise their own (prefix them, e.g. "bb.desync").</summary>
    public static class Checkpoints
    {
        /// <summary>Main menu is ready (raised each time it is entered).</summary>
        public const string MainMenu = "mainMenu";
        /// <summary>A game finished loading (each load starts a new epoch).</summary>
        public const string GameLoaded = "gameLoaded";
        /// <summary>A game tick; actions run immediately, inside the tick.</summary>
        public const string Tick = "tick";
    }
}
