using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Krono_Agent;

internal sealed class AgentRunCancelledException() : OperationCanceledException("Stopped by you.") { }
internal sealed class AgentRequestException(string message, string? detail) : InvalidOperationException(message)
{
    internal string? Detail { get; } = detail;
}

public sealed class AgentWorker : IDisposable
{
    private readonly Process process;
    sealed class PendingRequest(string? operation)
    {
        internal readonly TaskCompletionSource<JsonNode?> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly string? Operation = operation;
        internal string Stage = "starting";
    }
    private readonly ConcurrentDictionary<string, PendingRequest> pending = new();
    internal bool HasPendingRequests => !pending.IsEmpty;
    public event Action<string, string, JsonNode?>? Event;
    internal Func<string, JsonNode, Task<object>>? BrowserRequest { get; set; }
    internal Action<JsonNode>? PluginCredentialsChanged { get; set; }
    private readonly SemaphoreSlim writer = new(1);
    private readonly Microsoft.UI.Dispatching.DispatcherQueue dispatcher;
    private readonly Task output;
    private readonly Task diagnostics;
    private volatile bool disposed;
    private volatile bool stopped;
    public AgentWorker() : this(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
        ?? throw new InvalidOperationException("Create the worker on the UI thread.")) { }

    internal AgentWorker(Microsoft.UI.Dispatching.DispatcherQueue dispatcher)
    {
        this.dispatcher = dispatcher;
        var folder = Path.Combine(AppContext.BaseDirectory, "Engine");
        process = new Process { StartInfo = new ProcessStartInfo(Path.Combine(folder, "node.exe")) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, WorkingDirectory = folder, StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        } };
        process.StartInfo.ArgumentList.Add(Path.Combine(folder, "engine.cjs"));
        try { process.Start(); }
        catch (Exception error) { App.RecordFault("Starting agent worker", error); throw; }
        output = Task.Run(ReadOutput);
        diagnostics = Task.Run(DrainDiagnostics);
    }

    async Task ReadOutput()
    {
        try {
            while (await process.StandardOutput.ReadLineAsync() is { } line) {
                var message = JsonNode.Parse(line);
                if (message?["id"] is not { } requestId) continue;
                var id = requestId.ToString();
                if (message["event"] is { } type) {
                    if (pending.TryGetValue(id, out var active) && active.Operation == "run")
                        TrackRunStage(active, type.ToString(), message["data"]);
                    try { await Deliver(id, type.ToString(), message["data"]); }
                    catch (Exception error) {
                        App.RecordFault("Agent event", error);
                        if (pending.TryRemove(id, out var failed)) {
                            RecordOutcome(id, failed, "ui-event-failed");
                            failed.Result.TrySetException(new IOException("The app could not display an agent update."));
                        }
                    }
                } else if (pending.TryRemove(id, out var waiter)) {
                    var result = message["result"];
                    var diagnostic = message["diagnostic"] ?? (waiter.Operation == "test" ? result?["diagnostic"] : null);
                    var failedTest = waiter.Operation == "test" && result?["success"]?.GetValue<bool>() == false;
                    var cancelled = waiter.Operation == "run" && diagnostic?["code"]?.ToString() == "cancelled";
                    RecordOutcome(id, waiter, cancelled ? "cancelled" : message["error"] is null && !failedTest ? "completed" : "failed", diagnostic);
                    if (cancelled) waiter.Result.TrySetException(new AgentRunCancelledException());
                    else if (message["error"] is { } error)
                        waiter.Result.TrySetException(new AgentRequestException(error.ToString(), diagnostic?["detail"]?.ToString()));
                    else waiter.Result.TrySetResult(result);
                }
            }
        } catch (Exception error) {
            if (!disposed) App.RecordFault("Agent transport", error);
        } finally {
            stopped = true;
            if (!disposed) App.RecordAgentDiagnostic(process.HasExited ? $"worker exited (code {process.ExitCode})" : "worker output closed");
            foreach (var (id, _) in pending) {
                if (pending.TryRemove(id, out var waiter)) {
                    RecordOutcome(id, waiter, disposed ? "worker-disposed" : "worker-disconnected");
                    waiter.Result.TrySetException(new IOException("The local agent engine disconnected before returning a result."));
                }
            }
        }
    }

    static void TrackRunStage(PendingRequest request, string type, JsonNode? data)
    {
        request.Stage = type switch {
            "approval" => "waiting for approval",
            "tool-activity" when data?["succeeded"]?.GetValue<bool>() == false => "tool failed or was declined",
            "tool-activity" when data?["succeeded"]?.GetValue<bool>() == true => "tool completed",
            "tool-activity" => "receiving tool call",
            "chunk" when data?["type"]?.ToString() == "tool_call" => "executing tool",
            "chunk" when data?["type"]?.ToString() is "text" or "reasoning" => "receiving model output",
            _ => request.Stage
        };
    }

    static void RecordOutcome(string id, PendingRequest request, string outcome, JsonNode? diagnostic = null)
    {
        if (request.Operation is not { } operation) return;
        var code = diagnostic?["code"]?.ToString();
        var status = diagnostic?["status"]?.GetValue<int>();
        var reason = code is { Length: > 0 and <= 48 } && code.All(c => char.IsAsciiLetterLower(c) || c == '-') ? $" reason={code}" : "";
        var http = status is >= 400 and <= 599 ? $" http={status}" : "";
        var message = diagnostic?["message"]?.ToString();
        var detail = diagnostic?["detail"]?.ToString();
        var explanation = string.Join(" | ", new[] { message, detail }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (explanation.Length > 0) explanation = " — " + explanation.ReplaceLineEndings(" ");
        App.RecordAgentDiagnostic($"{operation} {id} {outcome} stage={request.Stage}{reason}{http}{explanation}");
    }

    async Task DrainDiagnostics()
    {
        try { await process.StandardError.BaseStream.CopyToAsync(Stream.Null); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }
    // Drain each event on the UI thread before accepting the following completion.
    // Otherwise a fast response can finish while its text is still queued, losing it.
    private Task Deliver(string id, string type, JsonNode? data)
    {
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!dispatcher.TryEnqueue(() => {
            try {
                if (!disposed) {
                    if (type == "plugin:credentials" && data is not null) PluginCredentialsChanged?.Invoke(data);
                    else if (type == "browser" && data is not null) _ = AnswerBrowser(id, data);
                    else Event?.Invoke(id, type, data);
                }
                delivered.TrySetResult();
            } catch (Exception error) { delivered.TrySetException(error); }
        })) delivered.TrySetException(new IOException("The UI dispatcher has stopped."));
        return delivered.Task;
    }

    async Task AnswerBrowser(string run, JsonNode request)
    {
        object result;
        try {
            result = BrowserRequest is { } handler
                ? await handler(run, request)
                : new { success = false, error = "Open the browser workspace to use the agent browser." };
        } catch (Exception error) {
            App.RecordFault("Agent browser", error);
            result = new { success = false, error = "The browser could not complete that action." };
        }
        try { await Send(Guid.NewGuid().ToString(), "browser:result", new { run, id = request["id"]?.ToString(), result }); }
        catch (Exception error) when (error is IOException or InvalidOperationException) { }
    }
    public async Task Send(string id, string method, object data)
    {
        await writer.WaitAsync().ConfigureAwait(false);
        try {
            if (disposed || stopped) throw new IOException("The local agent engine is no longer available.");
            var request = new { id, method, data };
            var line = method == "run"
                ? await Task.Run(() => JsonSerializer.Serialize(request)).ConfigureAwait(false)
                : JsonSerializer.Serialize(request);
            await process.StandardInput.WriteLineAsync(line).ConfigureAwait(false);
        } finally { writer.Release(); }
    }

    public async Task<JsonNode?> Request(string id, string method, object data)
    {
        if (method == "run" && BrowserRequest is not null) {
            var request = data as JsonObject ?? JsonSerializer.SerializeToNode(data)!.AsObject();
            request["browserEnabled"] = true;
            data = request;
        }
        var waiter = new PendingRequest(method is "run" or "test" or "models" ? method : null);
        if (!pending.TryAdd(id, waiter)) throw new InvalidOperationException("Request already pending.");
        if (waiter.Operation is not null) {
            var providerId = (data as JsonObject)?["providerId"]?.ToString() ?? data.GetType().GetProperty("providerId")?.GetValue(data) as string;
            var provider = ProviderCatalog.Ids.Contains(providerId ?? "") ? providerId : "unknown";
            App.RecordAgentDiagnostic($"{method} {id} started provider={provider}");
        }
        try {
            try { await Send(id, method, data).ConfigureAwait(false); }
            catch { if (pending.TryRemove(id, out _)) RecordOutcome(id, waiter, "send-failed"); throw; }
            return await waiter.Result.Task.ConfigureAwait(false);
        } finally { pending.TryRemove(id, out _); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Event = null;
        BrowserRequest = null;
        PluginCredentialsChanged = null;
        _ = Task.Run(Stop);
    }

    async Task Stop()
    {
        try {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
            await writer.WaitAsync(timeout.Token);
            try { process.StandardInput.Close(); }
            finally { writer.Release(); }
            await process.WaitForExitAsync(timeout.Token);
        } catch (OperationCanceledException) {
            try { process.Kill(true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception error) { App.RecordFault("Stopping agent worker", error); }
        } catch (Exception error) when (error is InvalidOperationException or IOException) {
            App.RecordFault("Stopping agent worker", error);
        } finally {
            try { await Task.WhenAll(output, diagnostics).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (TimeoutException) { }
            process.Dispose();
        }
    }
}
