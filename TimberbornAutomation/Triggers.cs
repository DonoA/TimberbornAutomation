using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TimberbornAutomation
{
    /// <summary>What an action gets when it runs.</summary>
    public class ActionContext
    {
        public Trigger Trigger { get; internal set; }
        public string Checkpoint { get; internal set; }
        public int Tick { get; internal set; }
        public int Epoch { get; internal set; }
        public JObject Args => Trigger.args ?? new JObject();
    }

    /// <summary>
    /// An action. Returns null when it is done, or a poll function for a
    /// long-running action: it is called once per frame until it returns
    /// true, and later actions wait for it.
    /// </summary>
    public delegate Func<bool> AutomationAction(ActionContext context);

    /// <summary>
    /// Fires scenario triggers at checkpoints. Actions for the "tick"
    /// checkpoint run immediately, inside the tick (so they happen at the
    /// same simulation point on every instance). Every other action is
    /// queued and run in order from the next frame's Update, never in the
    /// middle of whatever raised the checkpoint.
    /// </summary>
    internal static class Triggers
    {
        private class Pending
        {
            public ActionContext Context;
            public float NotBefore;
            /// <summary>Already started (a long-running tick action): just poll it.</summary>
            public Func<bool> Started;
        }

        private static readonly Dictionary<string, AutomationAction> actions =
            new Dictionary<string, AutomationAction>(StringComparer.OrdinalIgnoreCase);
        private static readonly Queue<Pending> queue = new Queue<Pending>();
        private static Func<bool> running;
        private static ActionContext runningContext;
        private static bool validated = false;

        public static Scenario Scenario { get; private set; } = new Scenario();

        public static void Register(string name, AutomationAction action)
        {
            if (actions.ContainsKey(name)) Automation.LogWarning($"Action '{name}' registered again; replacing it");
            actions[name] = action;
        }

        public static void Load(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                Automation.LogWarning("No -automationScenario given; nothing will happen");
                return;
            }
            Scenario = Scenario.Load(path);
            Automation.Log($"Scenario '{Scenario.name}': {Scenario.triggers.Count} trigger(s), " +
                $"ticks={Scenario.ticks?.ToString() ?? "none"}, timeout={Scenario.timeoutSec}s");
        }

        /// <summary>
        /// Checks every trigger names a known action. Run at the first main
        /// menu, when every mod has had the chance to register its actions.
        /// </summary>
        public static void Validate()
        {
            if (validated) return;
            validated = true;
            foreach (var t in Scenario.triggers)
            {
                if (string.IsNullOrEmpty(t.at) || !actions.ContainsKey(t.action ?? ""))
                {
                    Results.Finish("error", $"Scenario trigger '{t}': unknown action '{t.action}' or missing 'at'. " +
                        $"Known actions: {string.Join(", ", actions.Keys)}");
                    return;
                }
            }
        }

        public static void Raise(string checkpoint, bool immediate)
        {
            if (Results.Finished) return;
            int tick = Automation.Tick, epoch = Automation.Epoch;
            if (checkpoint != Checkpoints.Tick)
            {
                // The runner can wait for these lines.
                Automation.Log($"Checkpoint: {checkpoint} (epoch {epoch}, tick {tick})");
            }
            foreach (var trigger in Scenario.triggers)
            {
                if (!Matches(trigger, checkpoint, tick, epoch)) continue;
                trigger.fired++;
                var ctx = new ActionContext { Trigger = trigger, Checkpoint = checkpoint, Tick = tick, Epoch = epoch };
                Results.RecordCheckpoint(checkpoint, tick, epoch, trigger.action);
                if (immediate && trigger.delaySec <= 0)
                {
                    Func<bool> poll = Run(ctx);
                    if (poll != null) queue.Enqueue(new Pending { Context = ctx, Started = poll });
                }
                else
                {
                    queue.Enqueue(new Pending { Context = ctx, NotBefore = Time.realtimeSinceStartup + trigger.delaySec });
                }
            }
        }

        /// <summary>Runs queued actions in order; called once per frame.</summary>
        public static void Update()
        {
            while (!Results.Finished)
            {
                if (running != null)
                {
                    if (!Poll()) return;
                    continue;
                }
                if (queue.Count == 0 || queue.Peek().NotBefore > Time.realtimeSinceStartup) return;
                var next = queue.Dequeue();
                running = next.Started ?? Run(next.Context);
                runningContext = next.Context;
            }
        }

        private static bool Poll()
        {
            try
            {
                if (!running()) return false;
            }
            catch (Exception e)
            {
                Results.Finish("error", $"Action '{runningContext.Trigger.action}' failed: {e}");
            }
            running = null;
            runningContext = null;
            return true;
        }

        private static bool Matches(Trigger t, string checkpoint, int tick, int epoch)
        {
            if (!string.Equals(t.at, checkpoint, StringComparison.OrdinalIgnoreCase)) return false;
            if (t.times > 0 && t.fired >= t.times) return false;
            if (t.epoch.HasValue && t.epoch.Value != epoch) return false;
            if (checkpoint == Checkpoints.Tick && t.tick.HasValue && t.tick.Value != tick) return false;
            string role = t.role ?? "any";
            return role.Equals("any", StringComparison.OrdinalIgnoreCase) ||
                role.Equals(AutomationArgs.Role, StringComparison.OrdinalIgnoreCase);
        }

        private static Func<bool> Run(ActionContext ctx)
        {
            Automation.Log($"Trigger {ctx.Trigger} (epoch {ctx.Epoch}, tick {ctx.Tick})");
            try
            {
                if (!actions.TryGetValue(ctx.Trigger.action ?? "", out var action))
                {
                    throw new Exception($"unknown action '{ctx.Trigger.action}'");
                }
                return action(ctx);
            }
            catch (Exception e)
            {
                Results.Finish("error", $"Action '{ctx.Trigger.action}' failed: {e}");
                return null;
            }
        }
    }
}
