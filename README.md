# TimberbornAutomation

A Timberborn mod for **testing and debugging other mods**: it runs scripted,
unattended games from a scenario file, so a mod can be tested end to end with
one command. Not for normal play. It does nothing unless the game is started
with `-automation`.

- **Scenarios** say what to do and when: *triggers* run *actions* at
  *checkpoints* (main menu ready, game loaded, tick N, or any checkpoint a mod
  under test raises).
- **Several instances** can run at once on one PC, each with its own role,
  for example a multiplayer host and client.
- **Results** for each instance (status, logged errors, checkpoints hit,
  counters, sampled values) go to a JSON file. The runner checks them against
  the scenario's expectations and can compare sampled values between
  instances tick by tick.
- **Other mods** add their own actions, checkpoints, counters and samples
  through a small API, without having to depend on this mod (see
  [Hooking up a mod](#hooking-up-a-mod)).

Windows only: the runner script, and the code that lets several game
instances run at once, use Windows APIs.

## Setup

1. Build and install: `dotnet build TimberbornAutomation -c Release`. This
   copies the mod to `Documents\Timberborn\Mods\TimberbornAutomation`. If the
   paths differ on your machine, copy
   `TimberbornAutomation/env.props.windows-template` to `env.props` and edit it.
2. Leave it enabled in the game's mod manager. Without `-automation` it only
   logs one line.

## Running a scenario

```powershell
./tools/Run-Scenario.ps1 -Scenario examples/smoke.json
```

The runner:
1. Builds any `-Build` projects.
2. Checks that the required mods are each installed exactly once.
3. Copies the scenario's save to `Saves\Automation\scenario.timber`.
4. Starts each instance and clicks past the mod manager. The mouse jumps
   briefly while each instance starts, so don't type until "Running..." is
   printed.
5. Waits for the instances to finish, stops the ones it started, and checks
   the results.

Exit code: 0 = pass, 1 = fail, 2 = setup problem. Output goes to
`automation-results\<time>-<name>\`: a log and `result-<role>.json` for each
instance, any screenshots, and `summary.txt`.

| Option | Meaning |
|---|---|
| `-Scenario` | Scenario file (required) |
| `-Build a.csproj, b.csproj` | Build these first (`dotnet build -c Release`) |
| `-ResultsDir` | Where results go (default `.\automation-results`) |
| `-TimeoutSec` | Override the scenario's timeout |
| `-AllowErrors` | Don't fail on logged errors |
| `-IgnoreErrors 'regex', ...` | Ignore errors matching these (added to the scenario's `ignoreErrors`) |
| `-GameDir`, `-WorkshopDir` | Non-default Steam install locations |

Instances are started directly rather than through Steam. A temporary
`steam_appid.txt` in the game folder makes that work, and it is removed
afterwards. The instances still connect to Steam and load Workshop mods.

## Scenario format

```jsonc
{
  "name": "smoke",
  "description": "What this checks",
  "save": "MySettlement/MySave.timber", // relative to the scenario file or Documents/Timberborn/Saves
  "ticks": 200,          // finish ("completed") after this many ticks in a loaded game (per load)
  "timeoutSec": 300,     // finish ("timeout") after this many seconds
  "requiresMods": ["Harmony"],        // mod ids that must be installed exactly once
  "ignoreErrors": ["Some known noise"],
  "instances": [         // default: one instance with role "main"
    { "role": "host", "keepAlive": true, "waitFor": "Host listening", "args": [] },
    { "role": "client" }
  ],
  "expect": { ... },     // see Expectations
  "triggers": [
    { "at": "mainMenu", "action": "loadSave" },
    { "at": "gameLoaded", "delaySec": 2, "action": "setSpeed", "args": { "speed": 3 } },
    { "at": "tick", "tick": 100, "role": "main", "action": "screenshot" }
  ]
}
```

### Instances

Instances start in order. Each one is started only once the previous one's log
matches its `waitFor` regex (by default, once it reaches the main menu).

| Field | Meaning |
|---|---|
| `role` | Name passed as `-automationRole`; triggers can target it |
| `waitFor` | Regex to wait for in this instance's log before starting the next one |
| `keepAlive` | Don't quit when finished; the runner stops it once every other instance is done. Use it for instances the others depend on, such as a server |
| `args` | Extra command-line arguments |

### Triggers

| Field | Meaning |
|---|---|
| `at` | Checkpoint name |
| `tick` | For `tick`: which tick (1 = first tick after the load) |
| `epoch` | Only in this epoch (0 = first game load in the process; each reload adds 1) |
| `role` | Only in this instance; `any` (default) for all |
| `action` | Action name |
| `args` | Action arguments (object) |
| `times` | How often it may fire; default 1, 0 = unlimited |
| `delaySec` | Wait this long (real time) before running |

Actions at `tick` run immediately, inside the tick, so they happen at the same
point in the simulation on every instance. All other actions run in order from
the next frame. A long-running action, such as waiting for a connection,
holds back the actions queued after it.

### Checkpoints raised by this mod

| Name | When |
|---|---|
| `mainMenu` | The main menu is ready (each time it is entered) |
| `gameLoaded` | A game finished loading; each load starts a new epoch |
| `tick` | Every game tick |

Mods under test add their own, prefixed with the mod's name (for example
`bb.desync`).

### Built-in actions

| Name | Args | Does |
|---|---|---|
| `loadSave` | `settlement` (`Automation`), `save` (`scenario`) | Main menu: load a save (the runner puts the scenario's save there) |
| `setSpeed` | `speed` | Change game speed as a player would (0 pauses) |
| `advanceRandom` | `count` (1) | Draw from Unity's RNG. On one instance of a lockstep game this causes a desync, to test desync handling |
| `screenshot` | `name` | Save `OUT/<name>-<role>.png` |
| `waitTicks` | `ticks` | Hold back later actions for N ticks |
| `setFrameRate` | `fps` (0 = uncapped) | Cap this instance's frame rate, kept across loads. Running instances at different frame rates exposes code that depends on frame timing |
| `log` | `message` | Write to the game log |
| `finish` | `status` (`completed`), `detail` | End the run now with this status |

### Expectations

```jsonc
"expect": {
  "status": "completed",                         // or { "host": "completed", "client": "desync" }
  "counters": { "bb.resyncs": 1 },               // or { "host": { ... }, "client": { ... } }; a missing counter counts as 0
  "compare": [
    { "series": "bb.hashes", "between": ["host", "client"], "mode": "match" }
  ]
}
```

Logged errors fail the run unless they match `ignoreErrors` or the runner is
given `-AllowErrors`.

A `compare` entry compares the samples of a series between two instances,
sample by sample, matched on epoch and tick:

| `mode` | Passes when |
|---|---|
| `match` | Every compared tick matches, in every epoch |
| `mismatch` | At least one tick differs (to test that a difference is detected) |
| `matchFinalEpoch` | The last epoch matches; earlier epochs may differ (for example, a desync that was then resynced) |

## Hooking up a mod

The API is the static class `TimberbornAutomation.Automation`. Every call
does nothing when automation is off.

| Member | Use |
|---|---|
| `Enabled`, `Role`, `Epoch`, `Tick`, `Finished` | Current state |
| `RegisterAction(string name, Func<string, Func<bool>> action)` | Add an action. It gets the trigger's `args` as JSON and returns `null` when done, or a poll function called each frame until it returns `true` |
| `Raise(string checkpoint)` | Raise a checkpoint (prefix the name with your mod's name) |
| `Sample(string series, int tick, object values)` | Record values for a series that the runner can `compare`; `values` is serialized to JSON, so anonymous objects work |
| `Increment(string counter, int amount)` | Add to a counter that `expect.counters` can check |
| `Finish(string status, string detail)` | End the run |

Register actions from a `MainMenu` configurator or later, once every mod has
started. Scenarios are checked for unknown actions when the main menu first
opens.

**Without a hard dependency:** to keep your mod building and running when
this mod isn't installed, look the class up by reflection and bind delegates
to the members above, which use only .NET types. BeaverBuddies does this in
[`AutomationBridge.cs`](https://github.com/DonoA/BeaverBuddies/blob/main/BeaverBuddies/TestAutomation/AutomationBridge.cs):

```csharp
Type api = AppDomain.CurrentDomain.GetAssemblies()
    .Select(a => a.GetType("TimberbornAutomation.Automation", false))
    .FirstOrDefault(t => t != null);
if (api != null && (bool)api.GetProperty("Enabled").GetValue(null))
{
    var raise = (Action<string>)api.GetMethod("Raise", new[] { typeof(string) })
        .CreateDelegate(typeof(Action<string>));
    raise("mymod.somethingHappened");
}
```

## Command-line switches

The runner passes these; you only need them to start an instance yourself.

| Switch | Meaning |
|---|---|
| `-automation` | Turn the mod on |
| `-automationScenario <path>` | Scenario file |
| `-automationRole <name>` | This instance's role (default `main`) |
| `-automationOut <dir>` | Where `result-<role>.json` and screenshots go |
| `-automationKeepAlive` | Don't quit when finished |

Put new test behavior in scenario actions, not in new switches.
