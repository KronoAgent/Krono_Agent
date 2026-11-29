using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Krono_Agent;

public sealed partial class MainPage
{
    readonly Dictionary<string, JsonArray> discoveredModels = new(StringComparer.Ordinal);
    readonly Dictionary<string, long> modelCatalogRequests = new(StringComparer.Ordinal);
    long modelCatalogRequest;
    readonly DispatcherTimer modelDiscoveryTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    bool discoveringChatModel;
    (string Provider, string Model)? absentLocalModel;
    string reasoningEffort = "";

    HashSet<string> HiddenModels(string providerId)
    {
        var stored = workspace.Setting("native.hiddenModels." + providerId);
        return stored.Length == 0 ? [] : JsonSerializer.Deserialize<HashSet<string>>(stored) ?? [];
    }

    string ChatReasoningKey => $"native.reasoning.{provider}.{model}";
    string? ComposerProject => chatId is null ? draftProject :
        workspace.Query("SELECT project_id FROM chats WHERE id=$p0", chatId).FirstOrDefault()?["project_id"]?.ToString();

    static string ComposerDefaultsKey(string? project) => "native.composerDefaults." + (project ?? "unassigned");

    Workspace.ChatOptions CurrentChatOptions() => new(provider, model, mode, permissions, reasoningEffort,
        workspace.Setting("native.chatContext"), workspace.Setting(ChatFastModeKey) == "true");

    void RememberChatChoices()
    {
        if (workspace.AccountId.Length == 0) return;
        var options = CurrentChatOptions();
        workspace.SetSetting(ComposerDefaultsKey(ComposerProject), JsonSerializer.Serialize(options));
        if (chatId is not null) workspace.SaveChatOptions(chatId, options);
    }

    Workspace.ChatOptions? ComposerDefaults(string? project)
    {
        var stored = workspace.Setting(ComposerDefaultsKey(project));
        if (stored.Length > 0) return JsonSerializer.Deserialize<Workspace.ChatOptions>(stored);
        var recent = workspace.Query("""
            SELECT c.id FROM chats c JOIN settings s ON s.key='native.chatOptions.' || c.id
            WHERE c.account_id=$p0 AND c.project_id IS $p1 AND c.deleted_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM side_chats sc WHERE sc.chat_id=c.id)
            ORDER BY c.updated_at DESC,c.id LIMIT 1
            """, workspace.AccountId, project).FirstOrDefault()?["id"]?.ToString();
        return recent is null ? null : workspace.GetChatOptions(recent);
    }
    string ChatFastModeKey => $"native.fastMode.{provider}.{model}";
    static bool IsReasoningEffort(string? value) => value is "none" or "low" or "medium" or "high" or "xhigh" or "max";

    bool IsLocalModelProvider(string id) => ProviderCatalog.AutomaticLocal(id) || Uri.TryCreate(
        ModelEndpoint(id),
        UriKind.Absolute, out var endpoint) && ProviderCatalog.Local(endpoint);

    string ModelEndpoint(string id) => workspace.Setting("native.endpoint." + id) is { Length: > 0 } custom
        ? custom : ProviderCatalog.Endpoint(id);

    (string Source, string Model) ModelIdentity(string id, string name)
    {
        if (id == "local") {
            foreach (var (suffix, port) in new[] { ("Ollama", 11434), ("LM Studio", 1234), ("Jan", 1337) }) {
                var label = " · " + suffix;
                if (name.EndsWith(label, StringComparison.Ordinal))
                    return ($"loopback:{port}", name[..^label.Length]);
            }
        }
        if (Uri.TryCreate(ModelEndpoint(id), UriKind.Absolute, out var endpoint) && ProviderCatalog.Local(endpoint) &&
            endpoint.Scheme == "http" && endpoint.AbsolutePath.TrimEnd('/') == "/v1")
            return ($"loopback:{endpoint.Port}", name);
        return (id, name);
    }


    IEnumerable<string> ChatProviders() => new[] { provider, workspace.Setting("native.catalogProvider"), "local" }
        .Concat(ProviderCatalog.Ids.Where(id => workspace.Key(id).Length > 0 || workspace.Setting("native.catalogEnabled." + id) == "true"))
        .Where(id => id.Length > 0).Distinct(StringComparer.Ordinal);

    async void RetryChatModel(object? sender, object args)
    {
        if (choosingModel || discoveringChatModel || runId is not null || !ReferenceEquals(Body.Content, chatView)) return;
        if (model.Length == 0) await SelectInitialModel();
        else if (IsLocalModelProvider(provider)) await RefreshLocalChatModels();
    }

    async Task<JsonArray> RefreshLocalChatModels()
    {
        var id = provider;
        var previousModel = model;
        var initialChat = chatId;
        var generation = sessionGeneration;
        if (discoveringChatModel) return discoveredModels.GetValueOrDefault(id) ?? [];
        discoveringChatModel = true;
        try {
            JsonArray available;
            try { available = await DiscoverModels(id, refresh: true); }
            catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException) { available = []; }
            if (generation == sessionGeneration && id == provider && model == previousModel && chatId == initialChat &&
                runId is null && ReferenceEquals(Body.Content, chatView) &&
                !available.Any(entry => entry?["id"]?.ToString() == model)) {
                absentLocalModel = (id, model);
                model = "";
                ChooseDefaultModel(available);
                RefreshChatModelLabel();
            }
            return available;
        } finally { discoveringChatModel = false; }
    }

    void RefreshChatModelLabel()
    {
        var label = model.Length == 0 ? "Choose model" : model;
        modelChoice.Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetName(modelChoice, label);
        KronoToolTips.Set(modelChoice, model.Length == 0 ? label : ProviderCatalog.Name(provider) + " / " + model);
    }

    async Task<JsonArray> DiscoverModels(string id, bool refresh = false)
    {
        var endpoint = workspace.Setting("native.endpoint." + id) is { Length: > 0 } custom ? custom : ProviderCatalog.Endpoint(id);
        var key = workspace.Key(id);
        if (key.Length == 0 && ProviderCatalog.RequiresKey(id, endpoint)) return [];
        if (!refresh && !ProviderCatalog.AutomaticLocal(id) && discoveredModels.TryGetValue(id, out var cached) && cached.Count > 0) return cached;
        if (worker is null) return [];
        var generation = sessionGeneration;
        var request = ++modelCatalogRequest;
        modelCatalogRequests[id] = request;
        var result = await worker.Request(Guid.NewGuid().ToString(), "models",
            new { providerId = id, apiKey = key, endpoint, toolsEnabled = false });
        var models = result?.AsArray() ?? [];
        if (generation == sessionGeneration && modelCatalogRequests.GetValueOrDefault(id) == request)
            discoveredModels[id] = models;
        return models;
    }

    string[] ModelChoices(string id, JsonArray available, string selected, bool honorHidden = true)
    {
        var hidden = honorHidden ? HiddenModels(id).Select(name => ModelIdentity(id, name)).ToHashSet() : [];
        if (honorHidden && (IsLocalModelProvider(id) || id == "local"))
            foreach (var alias in new[] { "local", "ollama", "lmstudio" }.Where(alias => alias != id))
                hidden.UnionWith(HiddenModels(alias).Select(name => ModelIdentity(alias, name)));
        var offered = available.Select(entry => entry?["id"]?.ToString() ?? "")
            .Where(IsConversationModel).ToHashSet(StringComparer.Ordinal);
        return offered.Append(selected).Where(IsConversationModel).Distinct(StringComparer.Ordinal)
            .Where(name => name == selected || (!HasModelAlias(name, offered) &&
                (!honorHidden || !hidden.Contains(ModelIdentity(id, name)))))
            .OrderByDescending(name => ModelDate(available, name))
            .ThenByDescending(name => name, Comparer<string>.Create(StrCmpLogicalW)).ToArray();
    }

    static readonly Regex SpecializedModel = new(
        @"(?:^|[-_.:/])(?:audio|speech|tts|stt|asr|transcribe|transcription|realtime|live|image|imagen\d*|video|veo\d*|sora\d*|whisper|search|research|embedding|embeddings|embed|rerank|reranker|moderation|guard|healthcare|music|lyria|sonic|nano-banana|computer-use|diffusion|flux\d*|dall-e)(?:$|[-_.:/])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex ModelDatePattern = new(@"(?<!\d)(20\d{2}-\d{2}-\d{2}|20\d{6})(?!\d)");

    static bool HasModelAlias(string name, HashSet<string> offered)
    {
        var match = ModelDatePattern.Match(name);
        return match.Success && match.Index > 0 && name[match.Index - 1] == '-' &&
            match.Index + match.Length == name.Length &&
            DateTimeOffset.TryParseExact(match.Value, ["yyyy-MM-dd", "yyyyMMdd"],
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _) &&
            offered.Contains(name[..(match.Index - 1)]);
    }

    static bool IsConversationModel(string name) => name.Length > 0 && !SpecializedModel.IsMatch(name);

    static long ModelDate(JsonArray available, string name)
    {
        var match = ModelDatePattern.Match(name);
        if (match.Success && DateTimeOffset.TryParseExact(match.Value, ["yyyy-MM-dd", "yyyyMMdd"],
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            return date.ToUnixTimeMilliseconds();
        var entry = available.FirstOrDefault(candidate => candidate?["id"]?.ToString() == name);
        return entry?["createdAt"] is JsonValue value && value.TryGetValue<long>(out var timestamp) ? timestamp : 0;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int StrCmpLogicalW(string left, string right);

    async Task SelectInitialModel()
    {
        var initialProvider = provider;
        var generation = sessionGeneration;
        var initialChat = chatId;
        var origin = loadedContext;
        bool Current() => generation == sessionGeneration && provider == initialProvider && model.Length == 0 &&
            chatId == initialChat && origin == loadedContext && ReferenceEquals(Body.Content, chatView);
        if (discoveringChatModel || worker is null || !Current()) return;
        discoveringChatModel = true;
        try {
            var candidates = absentLocalModel is { } absent && absent.Provider == initialProvider
                ? [initialProvider] : ChatProviders().ToArray();
            foreach (var candidate in candidates) {
                JsonArray available;
                try { available = await DiscoverModels(candidate, refresh: IsLocalModelProvider(candidate)); }
                catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException) { continue; }
                if (!Current()) return;
                if (ModelChoices(candidate, available, "").Length == 0) continue;
                provider = candidate;
                ChooseDefaultModel(available);
                return;
            }
        } finally { discoveringChatModel = false; }
    }

    void ChooseDefaultModel(JsonArray available)
    {
        if (model.Length != 0) return;
        var choices = ModelChoices(provider, available, "");
        var remembered = absentLocalModel is { } absent && absent.Provider == provider
            ? absent.Model : workspace.Setting("native.model." + provider);
        var first = choices.Contains(remembered, StringComparer.Ordinal) ? remembered : choices.FirstOrDefault();
        if (first is null) return;
        model = first;
        absentLocalModel = null;
        if (emptyReasoningFlyout) reasoningFlyout?.Hide();
        RefreshChatModelLabel();
    }

    void SelectChatModel(string selected)
    {
        if (selected.Length == 0) return;
        model = selected;
        absentLocalModel = null;
        RememberChatChoices();
        RefreshChatModelLabel();
    }

    Flyout? reasoningFlyout;
    bool emptyReasoningFlyout;
    bool choosingModel;
    async Task ChooseChatModel()
    {
        if (runId is not null || worker is null || choosingModel) return;
        if (reasoningFlyout is not null) { reasoningFlyout.Hide(); return; }
        choosingModel = true;
        try {
            var generation = sessionGeneration;
            if (model.Length == 0) await SelectInitialModel();
            var id = provider;
            var available = discoveredModels.GetValueOrDefault(id) ?? [];
            if (model.Length > 0 && IsLocalModelProvider(id)) available = await RefreshLocalChatModels();
            else if (model.Length > 0 && available.Count == 0) {
                try { available = await DiscoverModels(id); }
                catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException) { }
            }
            if (generation != sessionGeneration || id != provider || !ReferenceEquals(Body.Content, chatView) || !modelChoice.IsLoaded) return;
            var panel = new StackPanel { Width = 270, Spacing = 10 };
            if (model.Length == 0) {
                panel.Children.Add(new TextBlock { Text = "No models available", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                panel.Children.Add(new TextBlock { Text = "Add a model in Settings to start a conversation.", TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(Button("Model settings", () => {
                    reasoningFlyout?.Hide();
                    OpenModelSettings();
                }));
                ShowChatModelFlyout(panel, empty: true);
                return;
            }
            var capabilities = available.FirstOrDefault(item => item?["id"]?.ToString() == model)?["capabilities"];
            var supportsEffort = capabilities?["supportsReasoningEffort"]?.GetValue<bool>() == true;
            var levels = capabilities?["reasoningEfforts"]?.AsArray().Select(entry => entry?.ToString())
                .Where(IsReasoningEffort).Select(entry => entry!).ToArray() ?? ["low", "medium", "high"];
            var efforts = new[] { "default" }.Concat(levels).ToArray();
            var labels = efforts.Select(level => level switch {
                "xhigh" => "Extra high", "max" => "Maximum", _ => char.ToUpperInvariant(level[0]) + level[1..]
            }).ToArray();
            var saved = reasoningEffort;
            var initial = Array.FindIndex(efforts, name => name.Equals(saved, StringComparison.OrdinalIgnoreCase));
            var advanced = Button("Advanced…", async () => {
                reasoningFlyout?.Hide();
                await ChooseAdvancedModel(id, generation);
            });
            if (supportsEffort) panel.Children.Add(KronoDesign.DiscreteSlider("Reasoning effort", labels, Math.Max(0, initial),
                index => { reasoningEffort = efforts[index]; RememberChatChoices(); }));
            else panel.Children.Add(new TextBlock { Text = "This model manages its reasoning effort.", TextWrapping = TextWrapping.Wrap });
            if (capabilities?["supportsFastMode"]?.GetValue<bool>() == true) {
                var fast = KronoDesign.Toggle("Fast mode", workspace.Setting(ChatFastModeKey) == "true");
                KronoToolTips.Set(fast, "Uses the provider’s higher-priced priority processing tier.");
                fast.Toggled += (_, _) => workspace.SetSetting(ChatFastModeKey, fast.IsOn ? "true" : "false");
                panel.Children.Add(fast);
            }
            panel.Children.Add(advanced);
            ShowChatModelFlyout(panel);
        } finally { choosingModel = false; }
    }

    void ShowChatModelFlyout(StackPanel panel, bool empty = false)
    {
        var picker = new KronoComboBox { Header = "Model", IsEnabled = false, PlaceholderText = "Loading models…" };
        AutomationProperties.SetAutomationId(picker, "QuickChatModelPicker");
        panel.Children.Insert(0, picker);
        ShowReasoningFlyout(panel, empty);
        var flyout = reasoningFlyout;
        var generation = sessionGeneration;
        var origin = loadedContext;
        _ = Populate();

        bool Current() => generation == sessionGeneration && origin == loadedContext &&
            ReferenceEquals(Body.Content, chatView) && ReferenceEquals(reasoningFlyout, flyout);

        async Task Populate()
        {
            try {
                var entries = await ChatModelEntries();
                if (!Current()) return;
                picker.ItemsSource = ChatModelLabels(entries);
                picker.SelectedIndex = Array.FindIndex(entries, entry => entry.Provider == provider && entry.Name == model);
                picker.PlaceholderText = entries.Length == 0 ? "No models available" : "Choose an available model";
                picker.IsEnabled = entries.Length > 0;
                picker.SelectionChanged += (_, _) => {
                    if (!Current() || picker.SelectedIndex < 0) return;
                    var selected = entries[picker.SelectedIndex];
                    flyout?.Hide();
                    provider = selected.Provider;
                    SelectChatModel(selected.Name);
                };
            } catch (Exception error) { if (Current()) Error(error); }
        }
    }

    void ShowReasoningFlyout(StackPanel panel, bool empty = false)
    {
        AutomationProperties.SetAutomationId(panel, "ReasoningPanel");
        var flyout = new Flyout {
            Content = panel,
            FlyoutPresenterStyle = (Style)Application.Current.Resources["KronoPopoverPresenter"],
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft
        };
        flyout.Closed += (_, _) => {
            if (!ReferenceEquals(reasoningFlyout, flyout)) return;
            reasoningFlyout = null;
            emptyReasoningFlyout = false;
        };
        reasoningFlyout = flyout;
        emptyReasoningFlyout = empty;
        KronoDesign.RefreshTypography(panel);
        flyout.ShowAt(modelChoice);
    }

    sealed record ChatModelEntry(string Provider, string Name, long Date);

    async Task<ChatModelEntry[]> ChatModelEntries()
    {
        var optionsByProvider = await Task.WhenAll(ChatProviders().Select(async candidate => {
            try {
                var catalog = await DiscoverModels(candidate);
                return ModelChoices(candidate, catalog, "").Select(name => new ChatModelEntry(candidate, name, ModelDate(catalog, name))).ToArray();
            } catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException) { return []; }
        }));
        return optionsByProvider.SelectMany(group => group)
            .GroupBy(entry => ModelIdentity(entry.Provider, entry.Name))
            .Select(group => group.FirstOrDefault(entry => entry.Provider == provider && entry.Name == model)
                ?? group.OrderBy(entry => entry.Provider == "local").First())
            .OrderByDescending(entry => entry.Date)
            .ThenByDescending(entry => entry.Name, Comparer<string>.Create(StrCmpLogicalW))
            .ToArray();
    }

    static string[] ChatModelLabels(ChatModelEntry[] entries) => entries.Select(entry =>
        entries.Count(other => other.Name == entry.Name) > 1
            ? entry.Name + " · " + ProviderCatalog.Name(entry.Provider) : entry.Name).ToArray();

    async Task ChooseAdvancedModel(string id, int generation)
    {
        if (generation != sessionGeneration || id != provider) return;
        var origin = loadedContext;
        var entries = await ChatModelEntries();
        if (generation != sessionGeneration || origin != loadedContext || !ReferenceEquals(Body.Content, chatView)) return;
        var labels = ChatModelLabels(entries);
        var options = new StackPanel { Width = 330, Spacing = 12 };
        var picker = new KronoComboBox { Header = "Model", ItemsSource = labels, SelectedIndex = Array.FindIndex(entries, entry => entry.Provider == id && entry.Name == model),
            PlaceholderText = "Choose an available model" };
        AutomationProperties.SetAutomationId(picker, "ChatModelPicker");
        options.Children.Add(picker);
        var contextOptions = new[] { "Full conversation", "Recent messages" };
        var contextChoice = workspace.Setting("native.chatContext") == contextOptions[1] ? contextOptions[1] : contextOptions[0];
        var scope = Choices("Conversation context", contextOptions, contextChoice, value => contextChoice = value);
        options.Children.Add(scope);
        var settings = new KronoDialog { XamlRoot = XamlRoot, Title = "Advanced model options", Content = options,
            PrimaryButtonText = "Apply", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = picker.SelectedItem is string };
        picker.SelectionChanged += (_, _) => settings.IsPrimaryButtonEnabled = picker.SelectedItem is string;
        if (await settings.ShowAsync() != ContentDialogResult.Primary || generation != sessionGeneration || origin != loadedContext || picker.SelectedIndex < 0) return;
        var selected = entries[picker.SelectedIndex];
        provider = selected.Provider;
        workspace.SetSetting("native.chatContext", contextChoice);
        SelectChatModel(selected.Name);
    }
}
