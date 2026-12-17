using Bindito.Core;
using Timberborn.GameSaveRepositorySystem;
using Timberborn.GameSceneLoading;
using Timberborn.ModManagerScene;
using Timberborn.SingletonSystem;
using Timberborn.TickSystem;
using Timberborn.TimeSystem;
using UnityEngine;

namespace TimberbornAutomation
{
    public class AutomationStarter : IModStarter
    {
        public void StartMod(IModEnvironment modEnvironment)
        {
            Automation.Install();
        }
    }

    [Context("MainMenu")]
    public class MainMenuConfigurator : IConfigurator
    {
        public void Configure(IContainerDefinition containerDefinition)
        {
            if (Automation.Enabled) containerDefinition.Bind<MainMenuService>().AsSingleton();
        }
    }

    [Context("Game")]
    public class GameConfigurator : IConfigurator
    {
        public void Configure(IContainerDefinition containerDefinition)
        {
            if (Automation.Enabled) containerDefinition.Bind<GameService>().AsSingleton();
        }
    }

    /// <summary>Raises "mainMenu" and runs queued actions while in the main menu.</summary>
    public class MainMenuService : IUpdatableSingleton
    {
        // Give the menu a moment to finish initializing before acting.
        private const float StartDelaySeconds = 2f;

        public static MainMenuService Current { get; internal set; }

        public GameSaveRepository SaveRepository { get; }
        private readonly GameSceneLoader _gameSceneLoader;
        private float firstUpdate = -1;
        private bool raised = false;

        public MainMenuService(GameSceneLoader gameSceneLoader, GameSaveRepository gameSaveRepository)
        {
            _gameSceneLoader = gameSceneLoader;
            SaveRepository = gameSaveRepository;
            Current = this;
            GameService.Current = null;
        }

        public void LoadSave(SaveReference save)
        {
            Automation.Log($"Loading {save.SettlementReference.SettlementName}/{save.SaveName}");
            _gameSceneLoader.StartSaveGame(save);
        }

        public void UpdateSingleton()
        {
            if (firstUpdate < 0) firstUpdate = Time.realtimeSinceStartup;
            if (!raised && Time.realtimeSinceStartup - firstUpdate >= StartDelaySeconds)
            {
                raised = true;
                Triggers.Validate();
                Triggers.Raise(Checkpoints.MainMenu, false);
            }
            Automation.Update();
        }
    }

    /// <summary>
    /// Counts ticks, raises "gameLoaded" and "tick", ends the run after the
    /// scenario's tick count, and runs queued actions while in a game.
    /// A new instance (and epoch) for every game load.
    /// </summary>
    public class GameService : IUpdatableSingleton, ITickableSingleton, IPostLoadableSingleton
    {
        public static GameService Current { get; internal set; }

        public SpeedManager SpeedManager { get; }
        private bool loaded = false;

        public GameService(SpeedManager speedManager)
        {
            SpeedManager = speedManager;
            Current = this;
            MainMenuService.Current = null;
            Automation.OnGameCreated();
        }

        public void PostLoad()
        {
            loaded = true;
            Triggers.Raise(Checkpoints.GameLoaded, false);
        }

        public void Tick()
        {
            Automation.Tick++;
            Triggers.Raise(Checkpoints.Tick, true);
        }

        public void UpdateSingleton()
        {
            int? limit = Triggers.Scenario.ticks;
            if (loaded && limit.HasValue && Automation.Tick >= limit.Value && !Results.Finished)
            {
                Results.Finish("completed", $"Reached tick {Automation.Tick} (epoch {Automation.Epoch})");
            }
            Automation.Update();
        }
    }
}
