using System;
using System.IO;
using Timberborn.GameSaveRepositorySystem;
using UnityEngine;

namespace TimberbornAutomation
{
    /// <summary>Actions every scenario can use, whichever mods are under test.</summary>
    internal static class BuiltInActions
    {
        public const string DefaultSettlement = "Automation";
        public const string DefaultSave = "scenario";

        public static void Register()
        {
            Automation.RegisterAction("log", ctx =>
            {
                Automation.Log(ctx.Args.Value<string>("message") ?? "");
                return null;
            });

            // End the run with a status (default "completed").
            Automation.RegisterAction("finish", ctx =>
            {
                string status = ctx.Args.Value<string>("status") ?? "completed";
                string detail = ctx.Args.Value<string>("detail") ?? $"Finished by trigger at {ctx.Checkpoint} (epoch {ctx.Epoch}, tick {ctx.Tick})";
                Results.Finish(status, detail);
                return null;
            });

            // Load a save from the main menu (single-player). The runner
            // copies the scenario's "save" to Saves/Automation/scenario.timber.
            Automation.RegisterAction("loadSave", ctx =>
            {
                var menu = MainMenuService.Current ?? throw new Exception("loadSave only works in the main menu");
                string settlement = ctx.Args.Value<string>("settlement") ?? DefaultSettlement;
                string save = ctx.Args.Value<string>("save") ?? DefaultSave;
                menu.LoadSave(FindSave(menu.SaveRepository, settlement, save));
                return null;
            });

            // Change game speed as a player would (0 pauses).
            Automation.RegisterAction("setSpeed", ctx =>
            {
                var game = GameService.Current ?? throw new Exception("setSpeed needs a loaded game");
                game.SpeedManager.ChangeSpeed(ctx.Args.Value<float?>("speed") ?? 1f);
                return null;
            });

            // Draw from Unity's RNG; on one instance of a lockstep game this
            // forces a desync (for testing desync handling).
            Automation.RegisterAction("advanceRandom", ctx =>
            {
                int count = ctx.Args.Value<int?>("count") ?? 1;
                Automation.LogWarning($"Advancing the RNG {count} time(s) at tick {ctx.Tick}");
                for (int i = 0; i < count; i++) _ = UnityEngine.Random.value;
                return null;
            });

            // Save a screenshot as OUT/NAME-ROLE.png. It's written at the end of
            // the frame, so the action waits one frame.
            Automation.RegisterAction("screenshot", ctx =>
            {
                string dir = AutomationArgs.OutDir ?? Application.persistentDataPath;
                string name = ctx.Args.Value<string>("name") ?? $"epoch{ctx.Epoch}-tick{ctx.Tick}";
                string path = Path.Combine(dir, $"{name}-{AutomationArgs.Role}.png");
                Directory.CreateDirectory(dir);
                ScreenCapture.CaptureScreenshot(path);
                Automation.Log($"Screenshot -> {path}");
                int frame = Time.frameCount;
                return () => Time.frameCount > frame + 1;
            });

            // Cap this instance's frame rate (0 = uncapped), and keep it
            // capped across scene loads. Instances at different frame rates
            // expose code that depends on frame timing (a desync source in
            // lockstep multiplayer).
            Automation.RegisterAction("setFrameRate", ctx =>
            {
                int fps = ctx.Args.Value<int?>("fps") ?? 0;
                Automation.FrameRateOverride = fps > 0 ? fps : -1;
                Automation.Log($"Frame rate capped at {(fps > 0 ? fps.ToString() : "unlimited")}");
                return null;
            });

            // Wait until a condition holds; "ticks": N ticks since load.
            Automation.RegisterAction("waitTicks", ctx =>
            {
                int target = Automation.Tick + (ctx.Args.Value<int?>("ticks") ?? 1);
                return () => Automation.Tick >= target;
            });
        }

        public static SaveReference FindSave(GameSaveRepository repository, string settlement, string save)
        {
            var settlementRef = new SettlementReference(settlement, repository.DefaultSaveDirectory);
            foreach (SaveReference s in repository.GetSaves(settlementRef))
            {
                if (s.SaveName == save) return s;
            }
            throw new Exception($"Save not found: {settlement}/{save}");
        }
    }
}
