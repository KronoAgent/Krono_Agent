using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Concurrent;

namespace Krono_Agent;

public sealed partial class Workspace : IDisposable
{
    public static readonly string Home = Environment.GetEnvironmentVariable("KRONO_USER_DATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "krono-agent");
    static readonly Lazy<string> schema = new(() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Engine", "schema.sql")));
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
    private string url = "", key = "", access = "", refresh = "";
    public string AccountId { get; private set; } = "";
    public string Email { get; private set; } = "";
    public bool IsOfflineSession { get; private set; }
    private SqliteConnection? db;
    readonly string dataHome;
    int sessionEpoch;
    public Workspace(string? dataDirectory = null) { dataHome = dataDirectory ?? Home; Directory.CreateDirectory(dataHome); }
    private string SessionFile => Path.Combine(dataHome, "native-session.bin");
    const string ConfirmationRedirect = "https://kronoagent.github.io/Krono_Agent/";
    public sealed class EmailConfirmationRequiredException : Exception;
    public static void Protect(string file, string value) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); var temporary = file + "." + Guid.NewGuid() + ".tmp"; File.WriteAllBytes(temporary, ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser)); File.Move(temporary, file, true); }
    public static string? Unprotect(string file) { if (!File.Exists(file)) return null; return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser)); }
    private void Configure()
    {
        var configFile = Path.Combine(dataHome, "account-service.json");
        var config = File.Exists(configFile) ? JsonNode.Parse(File.ReadAllText(configFile))! : new JsonObject();
        url = Environment.GetEnvironmentVariable("SUPABASE_URL") ?? config["url"]?.GetValue<string>() ?? throw new InvalidOperationException("Create account-service.json in %APPDATA%/krono-agent with your Supabase project URL and publishable key.");
        key = Environment.GetEnvironmentVariable("SUPABASE_ANON_KEY") ?? config["anonKey"]?.GetValue<string>() ?? throw new InvalidOperationException("Add the publishable key to account-service.json.");
        var uri = new Uri(url);
        if ((uri.Scheme != "https" && !(uri.IsLoopback && uri.Scheme == "http")) || !string.IsNullOrEmpty(uri.UserInfo) || uri.Query.Length > 0 || uri.Fragment.Length > 0 || key.StartsWith("sb_secret_")) throw new InvalidOperationException("Use an HTTPS project URL and a publishable key in account-service.json.");
        if (key.Split('.').Length == 3) { try { var token = key.Split('.')[1].Replace('-', '+').Replace('_', '/'); token = token.PadRight((token.Length + 3) / 4 * 4, '='); if (JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(token)))?["role"]?.ToString() == "service_role") throw new InvalidOperationException("Administrative keys cannot be used in the desktop application."); } catch (FormatException) { throw new InvalidOperationException("Invalid public key."); } }
    }
    private async Task<JsonNode> Auth(string endpoint, object? body = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, url.TrimEnd('/') + "/auth/v1/" + endpoint);
        request.Headers.Add("apikey", key);
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        if ((int)response.StatusCode >= 500 || (int)response.StatusCode == 429) throw new HttpRequestException("Account service temporarily unavailable.", null, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var result = string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text)!;
        if (!response.IsSuccessStatusCode) {
            if (result["error_code"]?.ToString() == "email_not_confirmed")
                throw new EmailConfirmationRequiredException();
            throw new InvalidOperationException(result["msg"]?.ToString() ?? result["message"]?.ToString() ?? result["error_description"]?.ToString() ?? "Account request failed.");
        }
        return result;
    }
    public async Task<bool> Login(string email, string password, bool register = false, CancellationToken cancellation = default)
    {
        Configure();
        var epoch = ++sessionEpoch;
        if (password.Length < 8) throw new InvalidOperationException("Use a password of at least eight characters.");
        var endpoint = register ? "signup?redirect_to=" + Uri.EscapeDataString(ConfirmationRedirect) : "token?grant_type=password";
        var result = await Auth(endpoint, new { email, password });
        cancellation.ThrowIfCancellationRequested();
        if (epoch != sessionEpoch) throw new OperationCanceledException();
        if (result["access_token"] is null) {
            if (register) return false;
            throw new InvalidOperationException("The account service did not return a session.");
        }
        Accept(result);
        return true;
    }
    public async Task ResendConfirmation(string email)
    {
        Configure();
        await Auth("resend?redirect_to=" + Uri.EscapeDataString(ConfirmationRedirect), new { type = "signup", email });
    }
    private void Accept(JsonNode session)
    {
        SaveSession(session);
        Open(session["user"]!);
    }
    private void SaveSession(JsonNode session)
    {
        if (session is JsonObject data) {
            data.Remove("provider_token");
            data.Remove("provider_refresh_token");
        }
        var newAccess = session["access_token"]!.GetValue<string>();
        var newRefresh = session["refresh_token"]!.GetValue<string>();
        Protect(SessionFile, session.ToJsonString());
        IsOfflineSession = false;
        access = newAccess;
        refresh = newRefresh;
    }
    public async Task<bool> Restore()
    {
        if (!File.Exists(SessionFile)) return false;
        Configure();
        var saved = JsonNode.Parse(Unprotect(SessionFile)!)!;
        var epoch = sessionEpoch;
        refresh = saved["refresh_token"]!.GetValue<string>();
        try { var renewed = await Auth("token?grant_type=refresh_token", new { refresh_token = refresh }); if (epoch != sessionEpoch) return false; Accept(renewed); return true; }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException) { if (epoch != sessionEpoch) return false; IsOfflineSession = true; Open(saved["user"]!); return true; }
        catch { if (epoch == sessionEpoch) File.Delete(SessionFile); return false; }
    }
    public async Task Logout(bool allDevices = false)
    {
        sessionEpoch++;
        try { if (access.Length > 0) await Auth("logout?scope=" + (allDevices ? "global" : "local"), new { }, access); }
        finally { if (File.Exists(SessionFile)) File.Delete(SessionFile); access = refresh = ""; db?.Dispose(); db = null; AccountId = Email = ""; GoogleEmail = null; }
    }
    private void Open(JsonNode user)
    {
        var account = Guid.Parse(user["id"]!.GetValue<string>()).ToString();
        var email = user["email"]!.GetValue<string>();
        GoogleEmail = ReadGoogleEmail(user);
        if (db is not null && db.State == System.Data.ConnectionState.Open && AccountId == account) {
            if (Email != email) {
                Execute("UPDATE accounts SET email=$p0 WHERE id=$p1", email, account);
                Email = email;
            }
            return;
        }
        AccountId = account; Email = email;
        db?.Dispose(); Directory.CreateDirectory(Path.Combine(dataHome, "databases"));
        db = new SqliteConnection($"Data Source={Path.Combine(dataHome, "databases", AccountId + ".db")}"); db.Open();
        Execute("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;");
        Execute(schema.Value);
        if (Query("SELECT name FROM pragma_table_info('messages') WHERE name='model'").Count == 0)
            Execute("ALTER TABLE messages ADD COLUMN model TEXT");
        if (Query("SELECT name FROM pragma_table_info('messages') WHERE name='attachment_display'").Count == 0)
            Execute("ALTER TABLE messages ADD COLUMN attachment_display TEXT");
        if (Query("SELECT name FROM pragma_table_info('chats') WHERE name='archived_at'").Count == 0)
            Execute("ALTER TABLE chats ADD COLUMN archived_at INTEGER");
        Execute("UPDATE chats SET archived_at=updated_at WHERE account_id=$p0 AND archived=1 AND archived_at IS NULL", AccountId);
        Execute("INSERT INTO accounts(id,email,created_at) VALUES($p0,$p1,$p2) ON CONFLICT(id) DO UPDATE SET email=excluded.email", AccountId, Email, Now);
        PurgeExpiredSideChats();
    }
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public int Execute(string sql, params object?[] args) { using var command = Command(sql, args); return command.ExecuteNonQuery(); }
    private SqliteCommand Command(string sql, object?[] args) { var command = (db ?? throw new InvalidOperationException("Sign in first.")).CreateCommand(); command.CommandText = sql; for (var i = 0; i < args.Length; i++) command.Parameters.AddWithValue("$p" + i, args[i] ?? DBNull.Value); return command; }
    public List<JsonObject> Query(string sql, params object?[] args)
    {
        using var command = Command(sql, args);
        using var rows = command.ExecuteReader();
        var result = new List<JsonObject>();
        var columns = new string[rows.FieldCount];
        for (var i = 0; i < columns.Length; i++) columns[i] = rows.GetName(i);
        while (rows.Read()) {
            var row = new JsonObject();
            for (var i = 0; i < columns.Length; i++) {
                row[columns[i]] = rows.GetValue(i) switch {
                    DBNull => null,
                    string value => JsonValue.Create(value),
                    long value => JsonValue.Create(value),
                    double value => JsonValue.Create(value),
                    byte[] value => JsonValue.Create(Convert.ToBase64String(value)),
                    var value => JsonSerializer.SerializeToNode(value)
                };
            }
            result.Add(row);
        }
        return result;
    }
    public string Setting(string name)
    {
        using var command = Command("SELECT value FROM settings WHERE key=$p0", [name]);
        return command.ExecuteScalar() as string ?? "";
    }
    public void SetSetting(string name, string value) => Execute("INSERT INTO settings(key,value) VALUES($p0,$p1) ON CONFLICT(key) DO UPDATE SET value=excluded.value WHERE settings.value IS NOT excluded.value", name, value);
    public JsonObject ProjectPreferences(string id) { var value = Setting("project." + id); if (value.Length == 0) return new(); try { return JsonNode.Parse(value) as JsonObject ?? new(); } catch (JsonException) { return new(); } }
    internal string[] ProjectDirectories(string? project) => project is null ? [] : Query(
        "SELECT path FROM project_directories WHERE project_id=$p0 ORDER BY rowid", project)
        .Select(row => row["path"]!.ToString()).ToArray();
    internal string Instructions(string? project) => string.Join("\n\n", new[] {
        Setting("instructions.global").Trim(),
        project is null ? "" : ProjectPreferences(project)["instructions"]?.ToString().Trim() ?? ""
    }.Where(text => text.Length > 0));
    public void SaveKey(string provider, string secret) => Protect(Path.Combine(dataHome, "native-credentials", AccountId, provider + ".bin"), secret);
    public string Key(string provider) => Unprotect(Path.Combine(dataHome, "native-credentials", AccountId, provider + ".bin")) ?? "";
    public string CreateChat(string? project = null, string name = "New chat") {
        var id = Guid.NewGuid().ToString("N");
        Execute("INSERT INTO chats(id,account_id,project_id,name,created_at,updated_at) VALUES($p0,$p1,$p2,$p3,$p4,$p4)", id, AccountId, project, name, Now);
        return id;
    }
    internal static string ConversationTitle(string? prompt)
    {
        var normalized = System.Text.RegularExpressions.Regex.Replace(prompt?.Trim() ?? "", @"[\s\p{Cc}]+", " ").Trim();
        if (normalized.Length == 0) return "Conversation";
        normalized = LocalTitleModel.Summarize(normalized);
        var elements = new System.Globalization.StringInfo(normalized);
        return elements.SubstringByTextElements(0, Math.Min(56, elements.LengthInTextElements));
    }
    internal void NameUntitledChats()
    {
        foreach (var chat in Query("""
            SELECT c.id,(SELECT m.content FROM messages m WHERE m.chat_id=c.id AND m.role='user' AND m.deleted_at IS NULL
                ORDER BY m.created_at,m.rowid LIMIT 1) AS prompt
            FROM chats c WHERE c.account_id=$p0 AND c.deleted_at IS NULL AND (c.name IS NULL OR trim(c.name) IN ('','New chat'))
              AND NOT EXISTS (SELECT 1 FROM settings WHERE key='native.manualChatTitle.' || c.id)
              AND EXISTS (SELECT 1 FROM messages m WHERE m.chat_id=c.id AND m.deleted_at IS NULL)
            """, AccountId))
            Execute("UPDATE chats SET name=$p0,updated_at=$p1 WHERE id=$p2",
                ConversationTitle(chat["prompt"]?.ToString()), Now, chat["id"]!.ToString());
    }
    public string AddMessage(string chat, string role, string content, string? model = null, string? attachmentDisplay = null) {
        if (Query("SELECT id FROM chats WHERE id=$p0 AND deleted_at IS NULL", chat).Count == 0 || Query("SELECT chat_id FROM side_chats WHERE chat_id=$p0 AND expires_at<=$p1", chat, Now).Count > 0) throw new InvalidOperationException("This conversation is no longer available.");
        var id = Guid.NewGuid().ToString("N");
        Execute("INSERT INTO messages(id,chat_id,role,content,created_at,model,attachment_display) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)", id, chat, role, content, Now, model, attachmentDisplay); Execute("UPDATE chats SET updated_at=$p0 WHERE id=$p1", Now, chat);
        if (role is "user" or "assistant") Execute("UPDATE side_chats SET expires_at=$p0 WHERE chat_id=$p1", Now + SideLifetime, chat);
        return id;
    }
    public void Dispose() { db?.Dispose(); http.Dispose(); }
}
