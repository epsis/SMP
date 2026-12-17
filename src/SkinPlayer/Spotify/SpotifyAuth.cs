using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SkinPlayer.Spotify;

/// <summary>
/// Spotify sign-in with Authorization Code + PKCE (no client secret). Opens the browser once,
/// catches the redirect on http://127.0.0.1:8888/callback, then keeps a refresh token encrypted
/// with Windows DPAPI so later launches sign in silently.
/// </summary>
public sealed class SpotifyAuth
{
    /// <summary>
    /// The user's own Spotify app (see SpotifyIdPanel), kept in a file of its own next to the settings; "" when there is none yet.
    /// None comes with the program. One in spotify-client-id.txt beside the program is taken over once.
    /// </summary>
    public static string ClientId
    {
        get => _clientId ??= Load();
        set
        {
            if (value == ClientId) return; _clientId = value;
            try { Directory.CreateDirectory(Log.Folder); if (value == "") File.Delete(IdFile); else File.WriteAllText(IdFile, value); } catch (Exception ex) { Log.Write("client id: " + ex.Message); }
            ClientIdChanged?.Invoke();
        }
    }
    static string? _clientId;
    static readonly string IdFile = Path.Combine(Log.Folder, "spotify-client-id.txt");
    static event Action? ClientIdChanged;
    public static bool Valid(string id) => id.Length == 32 && id.All(char.IsAsciiHexDigit);
    static string Load()
    {
        string Read(string f) { try { var t = File.Exists(f) ? File.ReadAllText(f).Trim() : ""; return Valid(t) ? t : ""; } catch { return ""; } }
        var id = Read(IdFile); if (id != "" || Environment.GetEnvironmentVariable("SKINPLAYER_DATA") != null) return id;
        id = Read(Path.Combine(AppContext.BaseDirectory, "spotify-client-id.txt"));
        if (id != "") try { Directory.CreateDirectory(Log.Folder); File.WriteAllText(IdFile, id); } catch { }
        return id;
    }
    public const string RedirectUri = "http://127.0.0.1:8888/callback";
    const string Scopes = "user-read-playback-state user-modify-playback-state user-read-currently-playing user-library-read user-library-modify playlist-read-private playlist-read-collaborative user-follow-read user-read-recently-played";

    static readonly string TokenFile = Path.Combine(Log.Folder, "spotify-token.bin");
    readonly HttpClient _http = new();
    string? _access, _refresh;
    DateTimeOffset _expires;
    readonly SemaphoreSlim _lock = new(1, 1);

    public bool IsSignedIn => _refresh != null;
    /// <summary>Signed in with an older version, which didn't ask to see private playlists yet.</summary>
    public bool NeedsNewSignIn { get; private set; }

    public SpotifyAuth()
    {
        ClientIdChanged += SignOut; // a sign-in belongs to the app it was made with
        try
        {
            if (File.Exists(TokenFile))
                _refresh = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) { Log.Write("token load: " + ex.Message); }
    }

    CancellationTokenSource? _signing;
    public async Task SignInAsync()
    {
        if (!Valid(ClientId)) throw new InvalidOperationException("there is no Spotify app ID yet");
        if (_signing is { } old) { old.Cancel(); await Task.Delay(300); } // started again: the old try is over
        using var stop = new CancellationTokenSource(); _signing = stop; var ct = stop.Token;
        try { await SignInAsync(ct); } finally { if (_signing == stop) _signing = null; }
    }

    async Task SignInAsync(CancellationToken ct)
    {
        var verifier = B64Url(RandomNumberGenerator.GetBytes(64));
        var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = B64Url(RandomNumberGenerator.GetBytes(16));

        using var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:8888/callback/");
        listener.Start();

        var url = "https://accounts.spotify.com/authorize?" + Query(new()
        {
            ["client_id"] = ClientId, ["response_type"] = "code", ["redirect_uri"] = RedirectUri,
            ["code_challenge_method"] = "S256", ["code_challenge"] = challenge, ["state"] = state, ["scope"] = Scopes,
        });
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

        var ctxTask = listener.GetContextAsync();
        var done = await Task.WhenAny(ctxTask, Task.Delay(TimeSpan.FromMinutes(5), ct));
        ct.ThrowIfCancellationRequested();
        if (done != ctxTask) throw new TimeoutException("Spotify sign-in timed out.");
        var ctx = ctxTask.Result;
        var q = ctx.Request.QueryString;
        bool ok = q["state"] == state && q["code"] != null;
        var page = Encoding.UTF8.GetBytes(ok
            ? "<html><body style='font-family:sans-serif'><h2>Signed in to Spotify.</h2>You can close this tab and go back to SMP.</body></html>"
            : $"<html><body style='font-family:sans-serif'><h2>Sign-in failed</h2>{WebUtility.HtmlEncode(q["error"] ?? "state mismatch")}</body></html>");
        ctx.Response.ContentType = "text/html; charset=utf-8";
        await ctx.Response.OutputStream.WriteAsync(page, ct);
        ctx.Response.Close();
        if (!ok) throw new InvalidOperationException("Spotify sign-in failed: " + (q["error"] ?? "state mismatch"));

        await TokenRequestAsync(new()
        {
            ["grant_type"] = "authorization_code", ["code"] = q["code"]!, ["redirect_uri"] = RedirectUri,
            ["client_id"] = ClientId, ["code_verifier"] = verifier,
        });
    }

    /// <summary>Signed out, or Spotify took the permission back: everything kept from Spotify goes (SpotifyBridge).</summary>
    public event Action? SignedOut;
    public void SignOut()
    {
        bool was = _refresh != null || File.Exists(TokenFile);
        _access = _refresh = null;
        try { File.Delete(TokenFile); } catch { }
        if (was) SignedOut?.Invoke();
    }

    public async Task<string?> GetAccessTokenAsync()
    {
        if (_refresh == null) return null;
        await _lock.WaitAsync();
        try
        {
            if (_access == null || DateTimeOffset.Now > _expires - TimeSpan.FromMinutes(1))
                await TokenRequestAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = _refresh, ["client_id"] = ClientId });
            return _access;
        }
        catch (Exception ex) { Log.Write("token refresh: " + ex.Message); return null; }
        finally { _lock.Release(); }
    }

    async Task TokenRequestAsync(Dictionary<string, string> form)
    {
        using var resp = await _http.PostAsync("https://accounts.spotify.com/api/token", new FormUrlEncodedContent(form));
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            if (body.Contains("invalid_grant")) SignOut();
            throw new HttpRequestException($"token endpoint {(int)resp.StatusCode}: {body}");
        }
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        _access = root.GetProperty("access_token").GetString();
        _expires = DateTimeOffset.Now.AddSeconds(root.GetProperty("expires_in").GetInt32());
        if (root.TryGetProperty("scope", out var sc)) NeedsNewSignIn = !(sc.GetString() ?? "").Contains("user-read-recently-played"); // browsing needs the newest permissions
        if (root.TryGetProperty("refresh_token", out var r) && r.GetString() is { } rt)
        {
            _refresh = rt;
            Directory.CreateDirectory(Log.Folder);
            File.WriteAllBytes(TokenFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(rt), null, DataProtectionScope.CurrentUser));
        }
    }

    static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    static string Query(Dictionary<string, string> d) => string.Join("&", d.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
}
