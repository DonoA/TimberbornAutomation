using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TimberbornAutomation
{
    /// <summary>
    /// Everything a run produces (status, logged errors, checkpoints, counters,
    /// sampled series), written to OUT/result-ROLE.json when the run finishes.
    /// Static so it survives scene changes.
    /// </summary>
    internal static class Results
    {
        private const int MaxErrors = 50;

        private static readonly object lockObj = new object();
        private static readonly List<string> errors = new List<string>();
        private static readonly List<JObject> checkpoints = new List<JObject>();
        private static readonly Dictionary<string, int> counters = new Dictionary<string, int>();
        private static readonly Dictionary<string, List<JObject>> series = new Dictionary<string, List<JObject>>();
        private static int errorCount = 0;
        private static volatile bool finished = false;

        public static bool Finished => finished;

        public static void Install()
        {
            Application.logMessageReceivedThreaded += OnLog;
        }

        private static void OnLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            lock (lockObj)
            {
                errorCount++;
                if (errors.Count >= MaxErrors) return;
                string entry = $"[{type}] {condition}";
                if (type == LogType.Exception && !string.IsNullOrEmpty(stackTrace)) entry += "\n" + stackTrace;
                errors.Add(entry);
            }
        }

        public static void RecordCheckpoint(string checkpoint, int tick, int epoch, string action)
        {
            lock (lockObj)
            {
                checkpoints.Add(new JObject
                {
                    ["epoch"] = epoch,
                    ["tick"] = tick,
                    ["checkpoint"] = checkpoint,
                    ["action"] = action,
                });
            }
        }

        public static void Increment(string counter, int amount)
        {
            lock (lockObj)
            {
                counters.TryGetValue(counter, out int v);
                counters[counter] = v + amount;
            }
        }

        public static void Sample(string name, int epoch, int tick, object values)
        {
            if (finished) return;
            JObject entry = values == null ? new JObject() : JObject.FromObject(values);
            entry["epoch"] = epoch;
            entry["tick"] = tick;
            lock (lockObj)
            {
                if (!series.TryGetValue(name, out var list)) series[name] = list = new List<JObject>();
                list.Add(entry);
            }
        }

        /// <summary>
        /// Writes the result file and, unless -automationKeepAlive, quits.
        /// Only the first call has any effect. Status is free-form; the
        /// built-in ones are completed, timeout and error.
        /// </summary>
        public static void Finish(string status, string detail)
        {
            lock (lockObj)
            {
                if (finished) return;
                finished = true;
            }
            Automation.Log($"Finished: {status} {detail}");
            Write(status, detail);

            if (AutomationArgs.KeepAlive)
            {
                Automation.Log("Keeping alive until the runner stops this instance");
                return;
            }
            int code = status == "completed" ? 0 : status == "timeout" ? 3 : 1;
            Automation.Log($"Quitting with code {code}");
            Application.Quit(code);
        }

        private static void Write(string status, string detail)
        {
            if (string.IsNullOrEmpty(AutomationArgs.OutDir))
            {
                Automation.LogWarning("No -automationOut directory; results not written");
                return;
            }
            try
            {
                Directory.CreateDirectory(AutomationArgs.OutDir);
                string json;
                lock (lockObj)
                {
                    json = JsonConvert.SerializeObject(new
                    {
                        role = AutomationArgs.Role,
                        status,
                        detail,
                        scenario = Triggers.Scenario.name,
                        epoch = Automation.Epoch,
                        lastTick = Automation.Tick,
                        realtimeSeconds = Time.realtimeSinceStartup,
                        counters,
                        checkpoints,
                        errorCount,
                        errors,
                        series,
                    }, Formatting.Indented);
                }
                string path = Path.Combine(AutomationArgs.OutDir, $"result-{AutomationArgs.Role}.json");
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, json);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
                Automation.Log($"Wrote {path}");
            }
            catch (Exception e)
            {
                Automation.LogError($"Failed to write results: {e}");
            }
        }
    }
}
