#if DEBUG
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Barotrauma;
#if CLIENT
using HarmonyLib;
#endif
using Microsoft.Xna.Framework;

namespace ImprovedBots;

/// <summary>
/// Loopback-only HTTP debug bridge active in DEBUG builds for inspecting game/AI state
/// and executing console commands without UI automation.
/// </summary>
internal sealed class DebugBridge : IDisposable
{
#if CLIENT
    public const int DefaultPort = 17777;
    private const string TargetName = "Client";
    private static readonly System.Reflection.FieldInfo? WaitForKeyHitField =
        typeof(GameMain).GetField("waitForKeyHit", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
    private static readonly System.Reflection.FieldInfo? CommandFrameField =
        AccessTools.Field(typeof(CrewManager), "commandFrame");
    private static readonly System.Reflection.FieldInfo? CharacterContextField =
        AccessTools.Field(typeof(CrewManager), "characterContext");
    private static readonly System.Reflection.FieldInfo? OptionNodesField =
        AccessTools.Field(typeof(CrewManager), "optionNodes");
    private static readonly System.Reflection.FieldInfo? ReturnNodeField =
        AccessTools.Field(typeof(CrewManager), "returnNode");
    private static readonly System.Reflection.FieldInfo? ReturnNodeHotkeyField =
        AccessTools.Field(typeof(CrewManager), "returnNodeHotkey");
    private static readonly System.Reflection.FieldInfo? ChatBoxListField =
        AccessTools.Field(typeof(ChatBox), "chatBox");
#else
    public const int DefaultPort = 17778;
    private const string TargetName = "Server";
#endif

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly Action<string>? ExecuteConsoleCommand = CreateConsoleCommandInvoker();

    /// <summary>Main thread only. Runs a console command; returns false if the console is unavailable.</summary>
    internal static bool TryExecuteConsoleCommand(string command)
    {
        if (ExecuteConsoleCommand == null) { return false; }
        ExecuteConsoleCommand(command);
        return true;
    }

    private static Action<string>? CreateConsoleCommandInvoker()
    {
        var type = typeof(GameMain).Assembly.GetType("Barotrauma.DebugConsole");
        var method = type?.GetMethod("ExecuteCommand", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, null, new[] { typeof(string) }, null);
        return method != null ? (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), method) : null;
    }

    private static readonly ConcurrentQueue<Action> MainThreadQueue = new();

    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
#if CLIENT
    private Harmony? _harmony;
#else
    private bool _serverHookRegistered;
#endif
    private Task? _listenTask;

    public string BaseUrl { get; } = $"http://127.0.0.1:{DefaultPort}/";

    public void Start()
    {
        try
        {
            Testing.Scenarios.SmokeScenarios.Register();
            Testing.Scenarios.LoadoutScenarios.Register();
            Testing.Scenarios.AutoBuildScenarios.Register();
            Testing.Scenarios.LootCorpsesScenarios.Register();
            Testing.Scenarios.LootScenarios.Register();
            Testing.Scenarios.MineResourcesScenarios.Register();
            Testing.Scenarios.OutsideNavScenarios.Register();
            Testing.Scenarios.AwayTeamScenarios.Register();
            Testing.Scenarios.AutoDeconstructScenarios.Register();
#if CLIENT
            _harmony = new Harmony($"ImprovedBots.DebugBridge.{TargetName}");
            var updateMethod = AccessTools.Method(typeof(GameMain), "Update", new[] { typeof(GameTime) });
            if (updateMethod != null)
            {
                _harmony.Patch(updateMethod, postfix: new HarmonyMethod(typeof(DebugBridge), nameof(OnGameUpdate)));
            }
#else
            Plugin.HookService.RegisterHook<PluginOnPostUpdateDelegate>(OnServerPostUpdate);
            _serverHookRegistered = true;
#endif

            _listener.Prefixes.Add(BaseUrl);
            _listener.Start();
            _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
            Plugin.DebugConsole.NewMessage($"[ImprovedBots] DebugBridge listening on {BaseUrl}", Color.Cyan);
        }
        catch (Exception ex)
        {
            Plugin.DebugConsole.NewMessage($"[ImprovedBots] DebugBridge failed to start on {BaseUrl}: {ex.Message}", Color.Orange);
        }
    }

#if !CLIENT
    private static void OnServerPostUpdate(float _) => OnGameUpdate();
#endif

    private static void OnGameUpdate()
    {
#if CLIENT
        if (GameMain.Instance?.LoadingScreenOpen == true)
        {
            WaitForKeyHitField?.SetValue(null, false);
        }
#endif
        while (MainThreadQueue.TryDequeue(out var action))
        {
            action();
        }
        Testing.GameTestRunner.Update();
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(context, ct), ct);
        }
    }

    private static async Task HandleRequestAsync(HttpListenerContext context, CancellationToken ct)
    {
        var req = context.Request;
        var res = context.Response;
        var path = req.Url?.AbsolutePath.TrimEnd('/').ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrEmpty(path)) path = "/";

        try
        {
            object payload;
            int statusCode = 200;

            switch ((req.HttpMethod.ToUpperInvariant(), path))
            {
                case ("GET", "/"):
                case ("GET", "/health"):
                    payload = new
                    {
                        status = "ok",
                        mod = "ImprovedBots",
                        target = TargetName,
                        port = DefaultPort,
                        endpoints = new[]
                        {
                            "GET /health",
                            "GET /status",
                            "GET /characters",
                            "POST /command",
                            "GET /test",
                            "POST /test",
#if CLIENT
                            "POST /quickstart",
                            "GET /commandmenu",
                            "POST /commandmenu/open",
                            "POST /commandmenu/click",
                            "POST /commandmenu/close",
                            "GET /chat"
#endif
                        }
                    };
                    break;

                case ("GET", "/status"):
                    payload = await RunOnMainThreadAsync(GetStatusSnapshot, ct).ConfigureAwait(false);
                    break;

                case ("GET", "/characters"):
                    payload = await RunOnMainThreadAsync(GetCharactersSnapshot, ct).ConfigureAwait(false);
                    break;

                case ("POST", "/command"):
                    using (var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
                    {
                        var body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                        var command = ExtractCommand(body);
                        if (string.IsNullOrWhiteSpace(command))
                        {
                            statusCode = 400;
                            payload = new { error = "Missing command. Send JSON {\"command\":\"...\"} or plain text." };
                        }
                        else
                        {
                            await RunOnMainThreadAsync(() =>
                            {
                                if (ExecuteConsoleCommand == null)
                                {
                                    throw new InvalidOperationException("Barotrauma.DebugConsole.ExecuteCommand not found.");
                                }
                                ExecuteConsoleCommand(command);
                                return true;
                            }, ct).ConfigureAwait(false);
                            payload = new { executed = command };
                        }
                    }
                    break;

#if CLIENT
                case ("POST", "/quickstart"):
                    using (var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
                    {
                        var body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                        var (fixedSeed, subName, difficulty) = ParseQuickStartArgs(body);
                        var subLoaded = await RunOnMainThreadAsync(() =>
                        {
                            return QuickStartRound(subName, fixedSeed, difficulty);
                        }, ct, LongMainThreadTimeoutSeconds).ConfigureAwait(false);
                        payload = new { started = true, submarine = subLoaded, fixedSeed, difficulty };
                    }
                    break;

                case ("GET", "/commandmenu"):
                    payload = await RunOnMainThreadAsync(GetCommandMenuSnapshot, ct).ConfigureAwait(false);
                    break;

                case ("POST", "/commandmenu/open"):
                    using (var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
                    {
                        var body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                        payload = await RunOnMainThreadAsync(() => OpenCommandMenuFromRequest(body), ct).ConfigureAwait(false);
                    }
                    break;

                case ("POST", "/commandmenu/click"):
                    using (var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
                    {
                        var body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                        payload = await RunOnMainThreadAsync(() => ClickCommandMenuFromRequest(body), ct).ConfigureAwait(false);
                    }
                    break;

                case ("POST", "/commandmenu/close"):
                    payload = await RunOnMainThreadAsync(() =>
                    {
                        GameMain.GameSession?.CrewManager?.DisableCommandUI();
                        return new { closed = true };
                    }, ct).ConfigureAwait(false);
                    break;

                case ("GET", "/chat"):
                    payload = await RunOnMainThreadAsync(GetChatSnapshot, ct).ConfigureAwait(false);
                    break;
#endif

                case ("GET", "/test"):
                    (statusCode, payload) = await GetTestsLongPollAsync(ParseWaitSeconds(req), ct).ConfigureAwait(false);
                    break;

                case ("POST", "/test"):
                    using (var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
                    {
                        var body = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                        (statusCode, payload) = await RunTestsFromRequestAsync(body, ParseWaitSeconds(req), ct).ConfigureAwait(false);
                    }
                    break;

                default:
                    statusCode = 404;
                    payload = new { error = "Not found", path };
                    break;
            }

            await WriteJsonAsync(res, statusCode, payload, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                await WriteJsonAsync(res, 500, new { error = ex.Message }, ct).ConfigureAwait(false);
            }
            catch
            {
                // Ignore response write errors on client disconnect.
            }
        }
    }

    private static string? ExtractCommand(string body)
    {
        var trimmed = body.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (trimmed.StartsWith('{'))
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.TryGetProperty("command", out var cmdProp) && cmdProp.ValueKind == JsonValueKind.String)
            {
                return cmdProp.GetString();
            }
            return null;
        }
        return trimmed;
    }

#if CLIENT
    /// <summary>Main thread only. Starts a DevSandbox round (synchronous) and returns the loaded sub name.</summary>
    internal static string QuickStartRound(string? subName, bool fixedSeed, float difficulty)
    {
        if (GameMain.MainMenuScreen == null)
        {
            throw new InvalidOperationException("MainMenuScreen is not initialized.");
        }
        GameMain.MainMenuScreen.QuickStart(
            fixedSeed: fixedSeed,
            sub: string.IsNullOrWhiteSpace(subName) ? Identifier.Empty : subName.ToIdentifier(),
            difficulty: difficulty);
        return GameMain.GameSession?.SubmarineInfo?.Name ?? subName ?? "random";
    }

    private static (bool fixedSeed, string? subName, float difficulty) ParseQuickStartArgs(string body)
    {
        bool fixedSeed = false;
        string? subName = null;
        float difficulty = 50f;

        var trimmed = body.Trim();
        if (string.IsNullOrEmpty(trimmed) || !trimmed.StartsWith('{'))
        {
            return (fixedSeed, subName, difficulty);
        }

        using var doc = JsonDocument.Parse(trimmed);
        var root = doc.RootElement;
        if (root.TryGetProperty("fixedSeed", out var fs) && (fs.ValueKind == JsonValueKind.True || fs.ValueKind == JsonValueKind.False))
        {
            fixedSeed = fs.GetBoolean();
        }
        if (root.TryGetProperty("sub", out var subProp) && subProp.ValueKind == JsonValueKind.String)
        {
            subName = subProp.GetString();
        }
        if (root.TryGetProperty("difficulty", out var diffProp) && diffProp.TryGetSingle(out var diffVal))
        {
            difficulty = diffVal;
        }
        return (fixedSeed, subName, difficulty);
    }

    private static object GetCommandMenuSnapshot()
    {
        var crewManager = GameMain.GameSession?.CrewManager;
        if (crewManager == null)
        {
            return new { isOpen = false, error = "No active CrewManager." };
        }

        var commandFrame = CommandFrameField?.GetValue(crewManager) as GUIFrame;
        if (commandFrame == null)
        {
            return new { isOpen = false };
        }

        var targetChar = CharacterContextField?.GetValue(crewManager) as Character;
        var returnHotkey = ReturnNodeHotkeyField?.GetValue(crewManager)?.ToString();
        var nodes = new List<object>();

        if (OptionNodesField?.GetValue(crewManager) is System.Collections.IList optionNodes)
        {
            for (int i = 0; i < optionNodes.Count; i++)
            {
                var entry = optionNodes[i];
                if (entry == null) { continue; }
                var button = entry.GetType().GetField("Button")?.GetValue(entry) as GUIButton;
                var keysObj = entry.GetType().GetField("Keys")?.GetValue(entry);
                var hotkeyStr = keysObj?.ToString() ?? "None";
                int? hotkeyDigit = hotkeyStr.Length == 2 && hotkeyStr[0] == 'D' && char.IsDigit(hotkeyStr[1])
                    ? hotkeyStr[1] - '0'
                    : null;

                string? tooltip = null;
                string? label = null;
                if (button != null)
                {
                    var colorSource = button.GetChildByUserData("colorsource");
                    tooltip = colorSource?.ToolTip?.SanitizedValue;
                    var textBlock = button.Children.OfType<GUITextBlock>().FirstOrDefault();
                    label = textBlock?.Text?.SanitizedValue;
                }

                nodes.Add(new
                {
                    index = i,
                    hotkey = hotkeyDigit,
                    key = hotkeyStr,
                    userDataType = button?.UserData?.GetType().Name,
                    userData = button?.UserData?.ToString(),
                    label,
                    tooltip,
                    canBeFocused = button?.CanBeFocused ?? false
                });
            }
        }

        return new
        {
            isOpen = true,
            targetCharacterId = targetChar?.ID,
            targetCharacterName = targetChar?.Name,
            targetIsBot = targetChar?.IsBot ?? false,
            returnNodeHotkey = returnHotkey,
            optionCount = nodes.Count,
            optionNodes = nodes
        };
    }

    private static object OpenCommandMenuFromRequest(string body)
    {
        var crewManager = GameMain.GameSession?.CrewManager
            ?? throw new InvalidOperationException("No active CrewManager.");

        Character? target = null;
        bool openWithoutCharacter = false;
        var trimmed = body.Trim();
        if (!string.IsNullOrEmpty(trimmed) && trimmed.StartsWith('{'))
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.TryGetProperty("character", out var charMode) && charMode.ValueKind == JsonValueKind.String)
            {
                var mode = charMode.GetString()?.ToLowerInvariant();
                if (mode == "none")
                {
                    openWithoutCharacter = true;
                }
                else if (mode == "player")
                {
                    target = Character.Controlled;
                }
            }
            if (!openWithoutCharacter && target == null && root.TryGetProperty("id", out var idProp) && idProp.TryGetUInt16(out var id))
            {
                target = Character.CharacterList.FirstOrDefault(c => !c.Removed && c.ID == id);
            }
            if (!openWithoutCharacter && target == null && root.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
            {
                var name = nameProp.GetString();
                target = Character.CharacterList.FirstOrDefault(c => !c.Removed && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (!openWithoutCharacter && target == null)
        {
            target = Character.CharacterList.FirstOrDefault(c => !c.Removed && !c.IsDead && c.IsBot);
        }

        crewManager.OpenCommandUI(openWithoutCharacter ? null : target);
        return GetCommandMenuSnapshot();
    }

    private static object ClickCommandMenuFromRequest(string body)
    {
        var crewManager = GameMain.GameSession?.CrewManager
            ?? throw new InvalidOperationException("No active CrewManager.");

        var commandFrame = CommandFrameField?.GetValue(crewManager) as GUIFrame;
        if (commandFrame == null)
        {
            throw new InvalidOperationException("Command menu is not open.");
        }

        bool clickReturn = false;
        int? targetHotkey = null;
        int? targetIndex = null;

        var trimmed = body.Trim();
        if (!string.IsNullOrEmpty(trimmed) && trimmed.StartsWith('{'))
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.TryGetProperty("return", out var retProp) && retProp.ValueKind == JsonValueKind.True)
            {
                clickReturn = true;
            }
            if (root.TryGetProperty("hotkey", out var hkProp) && hkProp.TryGetInt32(out var hk))
            {
                targetHotkey = hk;
            }
            if (root.TryGetProperty("index", out var idxProp) && idxProp.TryGetInt32(out var idx))
            {
                targetIndex = idx;
            }
        }

        GUIButton? buttonToClick = null;
        if (clickReturn)
        {
            buttonToClick = ReturnNodeField?.GetValue(crewManager) as GUIButton;
        }
        else if (OptionNodesField?.GetValue(crewManager) is System.Collections.IList optionNodes)
        {
            for (int i = 0; i < optionNodes.Count; i++)
            {
                var entry = optionNodes[i];
                if (entry == null) { continue; }
                var button = entry.GetType().GetField("Button")?.GetValue(entry) as GUIButton;
                var keysStr = entry.GetType().GetField("Keys")?.GetValue(entry)?.ToString() ?? string.Empty;
                int? digit = keysStr.Length == 2 && keysStr[0] == 'D' && char.IsDigit(keysStr[1])
                    ? keysStr[1] - '0'
                    : null;

                if ((targetHotkey.HasValue && digit == targetHotkey.Value) ||
                    (targetIndex.HasValue && i == targetIndex.Value))
                {
                    buttonToClick = button;
                    break;
                }
            }
        }

        if (buttonToClick == null)
        {
            throw new InvalidOperationException("Matching command menu button not found.");
        }

        bool handled = buttonToClick.OnClicked?.Invoke(buttonToClick, buttonToClick.UserData) ?? false;
        return new
        {
            clicked = handled,
            menu = GetCommandMenuSnapshot()
        };
    }

    private static object GetChatSnapshot()
    {
        var chatBox = ChatBox.GetChatBox();
        var listBox = chatBox != null ? ChatBoxListField?.GetValue(chatBox) as GUIListBox : null;
        var messages = new List<string>();

        if (listBox?.Content != null)
        {
            foreach (var child in listBox.Content.Children)
            {
                var parts = child.GetAllChildren<GUITextBlock>()
                    .Select(tb => tb.Text?.SanitizedValue?.Trim())
                    .Where(t => !string.IsNullOrEmpty(t));
                var line = string.Join(" ", parts);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    messages.Add(line);
                }
            }
        }

        return new { count = messages.Count, messages };
    }
#endif

    private static object GetStatusSnapshot()
    {
        var session = GameMain.GameSession;
#if CLIENT
        bool loadingScreenOpen = GameMain.Instance?.LoadingScreenOpen ?? false;
#else
        bool loadingScreenOpen = false;
#endif
        return new
        {
            target = TargetName,
            loadingScreenOpen,
            isSingleplayer = GameMain.IsSingleplayer,
            hasSession = session != null,
            isRunning = session?.IsRunning ?? false,
            roundDuration = session?.RoundDuration ?? 0f,
            characterCount = Character.CharacterList.Count
        };
    }

    private static object GetCharactersSnapshot()
    {
        var list = new List<object>(Character.CharacterList.Count);
        foreach (var c in Character.CharacterList)
        {
            if (c.Removed) continue;
            var humanAi = c.AIController as HumanAIController;
            list.Add(new
            {
                id = c.ID,
                name = c.Name,
                species = c.SpeciesName.Value,
                isDead = c.IsDead,
                isPlayer = c.IsPlayer,
                isBot = c.IsBot,
                aiType = c.AIController?.GetType().Name,
                currentOrder = humanAi?.ObjectiveManager?.CurrentOrder?.ToString(),
                currentObjective = humanAi?.ObjectiveManager?.CurrentObjective?.ToString()
            });
        }
        return new { count = list.Count, characters = list };
    }

    private static object GetTestsSnapshot()
    {
        var tests = Testing.GameTestRegistry.All.Select(t => new
        {
            name = t.Name,
            description = t.Description,
            timeoutSeconds = t.TimeoutSeconds
        }).ToList();

        return new
        {
            isRunning = Testing.GameTestRunner.IsRunning,
            count = tests.Count,
            tests,
            lastReport = Testing.GameTestRunner.LastReport
        };
    }

    private const int DefaultTestWaitSeconds = 25;
    private const int MaxTestWaitSeconds = 120;

    /// <summary>Reads the <c>wait</c> query parameter (seconds) used to long-poll test runs.</summary>
    private static int ParseWaitSeconds(HttpListenerRequest req)
    {
        var raw = req.QueryString["wait"];
        if (string.IsNullOrEmpty(raw) || !int.TryParse(raw, out var seconds)) { return DefaultTestWaitSeconds; }
        return Math.Clamp(seconds, 0, MaxTestWaitSeconds);
    }

    /// <summary>
    /// Long-polls the active run: waits up to <paramref name="waitSeconds"/> for it to finish, then returns
    /// 200 with the final report, or 202 with live progress if it is still running.
    /// </summary>
    private static async Task<(int statusCode, object payload)> WaitForRunAsync(Task<Testing.GameTestReport> run, int waitSeconds, CancellationToken ct)
    {
        if (!run.IsCompleted && waitSeconds > 0)
        {
            await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(waitSeconds), ct)).ConfigureAwait(false);
        }

        if (run.IsCompleted)
        {
            return (200, await run.ConfigureAwait(false));
        }

        var progress = await RunOnMainThreadAsync(Testing.GameTestRunner.GetProgress, ct, LongMainThreadTimeoutSeconds).ConfigureAwait(false);
        return (202, new { running = true, progress, poll = "GET /test?wait=N" });
    }

    private static async Task<(int statusCode, object payload)> GetTestsLongPollAsync(int waitSeconds, CancellationToken ct)
    {
        var run = await RunOnMainThreadAsync(() => Testing.GameTestRunner.CurrentRun, ct, LongMainThreadTimeoutSeconds).ConfigureAwait(false);
        if (run != null && waitSeconds > 0 && !run.IsCompleted)
        {
            await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(waitSeconds), ct)).ConfigureAwait(false);
        }
        return (200, await RunOnMainThreadAsync(GetTestsSnapshot, ct, LongMainThreadTimeoutSeconds).ConfigureAwait(false));
    }

    private static async Task<(int statusCode, object payload)> RunTestsFromRequestAsync(string body, int waitSeconds, CancellationToken ct)
    {
        var (names, prefixes) = ParseTestSelectionArgs(body);

        var selection = await RunOnMainThreadAsync(() =>
        {
            if (Testing.GameTestRunner.IsRunning)
            {
                return (status: 409, error: (object)new { error = "A test run is already in progress. Poll GET /test?wait=N." }, task: (Task<Testing.GameTestReport>?)null);
            }

            var selected = Testing.GameTestRegistry.Select(names, prefixes, out var unknownNames);
            if (unknownNames.Count > 0)
            {
                return (status: 400, error: (object)new { error = "Unknown test name(s).", unknownNames }, task: null);
            }

            if (selected.Count == 0)
            {
                return (status: 404, error: (object)new { error = "No matching tests found." }, task: null);
            }

            return (status: 200, error: null!, task: Testing.GameTestRunner.Start(selected));
        }, ct, LongMainThreadTimeoutSeconds).ConfigureAwait(false);

        if (selection.task == null)
        {
            return (selection.status, selection.error);
        }

        return await WaitForRunAsync(selection.task, waitSeconds, ct).ConfigureAwait(false);
    }

    private static (List<string> names, List<string> prefixes) ParseTestSelectionArgs(string body)
    {
        var names = new List<string>();
        var prefixes = new List<string>();

        var trimmed = body.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return (names, prefixes);
        }

        if (!trimmed.StartsWith('{'))
        {
            names.Add(trimmed);
            return (names, prefixes);
        }

        using var doc = JsonDocument.Parse(trimmed);
        var root = doc.RootElement;
        AddStrings(root, "name", names);
        AddStrings(root, "names", names);
        AddStrings(root, "prefix", prefixes);
        AddStrings(root, "prefixes", prefixes);
        return (names, prefixes);
    }

    /// <summary>Adds a JSON string, or an array of strings, to <paramref name="into"/> (lenient: both shapes accepted).</summary>
    private static void AddStrings(JsonElement root, string property, List<string> into)
    {
        if (!root.TryGetProperty(property, out var prop)) { return; }
        if (prop.ValueKind == JsonValueKind.String)
        {
            var val = prop.GetString();
            if (!string.IsNullOrWhiteSpace(val)) { into.Add(val); }
        }
        else if (prop.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in prop.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                {
                    into.Add(el.GetString()!);
                }
            }
        }
    }

    /// <summary>Main-thread timeout for endpoints that may overlap a synchronous round load (tests, quickstart).</summary>
    private const float LongMainThreadTimeoutSeconds = 120f;

    private static async Task<T> RunOnMainThreadAsync<T>(Func<T> func, CancellationToken ct, float timeoutSeconds = 5f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));

        MainThreadQueue.Enqueue(() =>
        {
            try
            {
                tcs.TrySetResult(func());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        return await tcs.Task.ConfigureAwait(false);
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, int statusCode, object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);
        res.StatusCode = statusCode;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
        res.Close();
    }

    public void Dispose()
    {
        _cts.Cancel();
        Testing.GameTestRunner.Abort("DebugBridge disposed");
        Testing.GameTestRegistry.Clear();
#if CLIENT
        _harmony?.UnpatchSelf();
        _harmony = null;
#else
        if (_serverHookRegistered)
        {
            _serverHookRegistered = false;
            try
            {
                Plugin.HookService.DeregisterHook<PluginOnPostUpdateDelegate>(OnServerPostUpdate);
            }
            catch
            {
                // Ignore if already deregistered during plugin shutdown.
            }
        }
#endif
        MainThreadQueue.Clear();
        try
        {
            if (_listener.IsListening)
            {
                _listener.Stop();
            }
            _listener.Close();
        }
        catch
        {
            // Ignore shutdown errors during plugin unload.
        }
        _cts.Dispose();
    }
}
#endif
