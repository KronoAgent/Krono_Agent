using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Krono_Agent;

public sealed partial class MainPage
{
    readonly Dictionary<string, JsonArray> discoveredModels = new(StringComparer.Ordinal);
    readonly Dictionary<string, long> modelCatalogRequests = new(StringComparer.Ordinal);
    readonly Dictionary<string, (string Endpoint, Task<JsonArray> Request)> pendingModelCatalogs = new(StringComparer.Ordinal);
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
        if (discoveringChatModel || runId is not null || !ReferenceEquals(Body.Content, chatView)) return;
        if (model.Length == 0) {
            await RefreshModelCatalogs();
            await SelectInitialModel();
        }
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
            catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException) {
                return discoveredModels.GetValueOrDefault(id) ?? [];
            }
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

    string ModelCatalogCacheKey(string id) => "native.cachedModels." + id + "." +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ModelEndpoint(id))));

    void RestoreModelCatalogs()
    {
        foreach (var id in ChatProviders()) {
            if (ProviderCatalog.RequiresKey(id, ModelEndpoint(id)) && workspace.Key(id).Length == 0) continue;
            try {
                if (JsonNode.Parse(workspace.Setting(ModelCatalogCacheKey(id))) is JsonArray catalog)
                    discoveredModels[id] = catalog;
            } catch (JsonException) { }
        }
    }

    async Task RefreshModelCatalogs(Action? onCatalogLoaded = null)
    {
        await Task.WhenAll(ChatProviders().Select(async id => {
            try { await DiscoverModels(id, refresh: true); }
            catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException) { }
            onCatalogLoaded?.Invoke();
        }));
    }

    async Task<JsonArray> DiscoverModels(string id, bool refresh = false)
    {
        var endpoint = ModelEndpoint(id);
        var key = workspace.Key(id);
        if (key.Length == 0 && ProviderCatalog.RequiresKey(id, endpoint)) return [];
        if (!refresh && discoveredModels.TryGetValue(id, out var cached)) return cached;
        if (worker is null) return [];
        if (pendingModelCatalogs.TryGetValue(id, out var pending) && pending.Endpoint == endpoint) return await pending.Request;
        var generation = sessionGeneration;
        var request = ++modelCatalogRequest;
        modelCatalogRequests[id] = request;
        var reply = worker.Request(Guid.NewGuid().ToString(), "models",
            new { providerId = id, apiKey = key, endpoint, toolsEnabled = false });
        var load = StoreCatalog();
        pendingModelCatalogs[id] = (endpoint, load);
        try { return await load; }
        finally {
            if (modelCatalogRequests.GetValueOrDefault(id) == request) pendingModelCatalogs.Remove(id);
        }

        async Task<JsonArray> StoreCatalog()
        {
            var models = (await reply)?.AsArray() ?? [];
            if (generation == sessionGeneration && modelCatalogRequests.GetValueOrDefault(id) == request && endpoint == ModelEndpoint(id)) {
                discoveredModels[id] = models;
                var cacheKey = ModelCatalogCacheKey(id);
                var serialized = models.ToJsonString();
                if (workspace.Setting(cacheKey) != serialized) workspace.SetSetting(cacheKey, serialized);
            }
            return models;
        }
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
            foreach (var candidate in candidates.Where(discoveredModels.ContainsKey).Concat(candidates).Distinct()) {
                JsonArray available;
                try { available = await DiscoverModels(candidate); }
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
    void ChooseChatModel()
    {
        if (runId is not null || worker is null || !ReferenceEquals(Body.Content, chatView) || !modelChoice.IsLoaded) return;
        if (reasoningFlyout is { IsOpen: true }) { reasoningFlyout.Hide(); return; }
        var panel = new StackPanel { Width = 270, Spacing = 10 };
        var options = new StackPanel { Spacing = 10 };
        panel.Children.Add(options);
        RenderModelOptions(options, discoveredModels.GetValueOrDefault(provider) ?? []);
        ShowChatModelFlyout(panel, options);
    }

    void RenderModelOptions(StackPanel panel, JsonArray available)
    {
        panel.Children.Clear();
        if (model.Length == 0) {
            panel.Children.Add(new TextBlock { Text = "Add a model in Settings to start a conversation.", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(Button("Model settings", OpenModelSettings));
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
        if (supportsEffort) panel.Children.Add(KronoDesign.DiscreteSlider("Reasoning effort", labels, Math.Max(0, initial),
            index => { reasoningEffort = efforts[index]; RememberChatChoices(); }));
        else panel.Children.Add(new TextBlock { Text = "This model manages its reasoning effort.", TextWrapping = TextWrapping.Wrap });
        if (capabilities?["supportsFastMode"]?.GetValue<bool>() == true) {
            var fast = KronoDesign.Toggle("Fast mode", workspace.Setting(ChatFastModeKey) == "true");
            KronoToolTips.Set(fast, "Uses the provider’s higher-priced priority processing tier.");
            fast.Toggled += (_, _) => workspace.SetSetting(ChatFastModeKey, fast.IsOn ? "true" : "false");
            panel.Children.Add(fast);
        }
    }

    void ShowChatModelFlyout(StackPanel panel, StackPanel options)
    {
        var picker = new KronoComboBox { Header = "Model", IsEnabled = false, PlaceholderText = "Loading models…" };
        AutomationProperties.SetAutomationId(picker, "QuickChatModelPicker");
        var generation = sessionGeneration;
        var origin = loadedContext;
        Flyout? flyout = null;
        var contextOptions = new[] { "Full conversation", "Recent messages" };
        var contextChoice = workspace.Setting("native.chatContext") == contextOptions[1] ? contextOptions[1] : contextOptions[0];
        var context = Choices("Conversation context", contextOptions, contextChoice, value => {
            if (flyout is null || !Current()) return;
            workspace.SetSetting("native.chatContext", value);
            RememberChatChoices();
        });
        panel.Children.Insert(0, context);
        panel.Children.Insert(0, picker);
        ShowReasoningFlyout(panel);
        flyout = reasoningFlyout;
        var entries = ChatModelEntries();
        var refreshing = true;
        UpdatePicker(entries);
        picker.SelectionChanged += (_, _) => {
            if (!Current() || picker.SelectedIndex < 0) return;
            var selected = entries[picker.SelectedIndex];
            provider = selected.Provider;
            SelectChatModel(selected.Name);
            RenderModelOptions(options, discoveredModels.GetValueOrDefault(provider) ?? []);
        };
        _ = Populate();

        bool Current() => generation == sessionGeneration && origin == loadedContext &&
            ReferenceEquals(Body.Content, chatView) && ReferenceEquals(reasoningFlyout, flyout);

        async Task Populate()
        {
            try {
                var refreshSelected = model.Length > 0 && IsLocalModelProvider(provider)
                    ? RefreshLocalChatModels() : Task.CompletedTask;
                await Task.WhenAll(refreshSelected, RefreshModelCatalogs(RefreshPicker));
                if (!Current()) return;
                await SelectInitialModel();
                if (!Current()) return;
                refreshing = false;
                RefreshPicker();
            } catch (Exception error) { if (Current()) Error(error); }
        }

        void RefreshPicker()
        {
            if (!Current() || picker.IsDropDownOpen) return;
            var updated = ChatModelEntries();
            if (!entries.SequenceEqual(updated) ||
                picker.SelectedIndex != Array.FindIndex(updated, entry => entry.Provider == provider && entry.Name == model)) {
                entries = updated;
                UpdatePicker(entries);
            }
            if (!refreshing && entries.Length == 0) {
                picker.PlaceholderText = "No models available";
                AutomationProperties.SetName(picker, picker.PlaceholderText);
            }
            RenderModelOptions(options, discoveredModels.GetValueOrDefault(provider) ?? []);
        }

        picker.DropDownClosed += (_, _) => RefreshPicker();

        void UpdatePicker(ChatModelEntry[] models)
        {
            picker.ItemsSource = ChatModelLabels(models);
            picker.SelectedIndex = Array.FindIndex(models, entry => entry.Provider == provider && entry.Name == model);
            picker.PlaceholderText = models.Length == 0 ? "Loading models…" : "Choose an available model";
            picker.IsEnabled = models.Length > 0;
            AutomationProperties.SetName(picker, models.Length == 0 ? picker.PlaceholderText : "Model");
        }
    }

    void ShowReasoningFlyout(StackPanel panel)
    {
        AutomationProperties.SetAutomationId(panel, "ReasoningPanel");
        var flyout = new Flyout {
            Content = panel,
            FlyoutPresenterStyle = (Style)Application.Current.Resources["KronoPopoverPresenter"],
            OverlayInputPassThroughElement = XamlRoot?.Content,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedLeft
        };
        flyout.Closed += (_, _) => {
            if (!ReferenceEquals(reasoningFlyout, flyout)) return;
            reasoningFlyout = null;
        };
        reasoningFlyout = flyout;
        KronoDesign.RefreshTypography(panel);
        flyout.ShowAt(modelChoice);
    }

    sealed record ChatModelEntry(string Provider, string Name, long Date);

    ChatModelEntry[] ChatModelEntries()
    {
        return ChatProviders().SelectMany(candidate => {
                var catalog = discoveredModels.GetValueOrDefault(candidate) ?? [];
                return ModelChoices(candidate, catalog, catalog.Count == 0 && candidate == provider ? model : "")
                    .Select(name => new ChatModelEntry(candidate, name, ModelDate(catalog, name)));
            })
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
}
