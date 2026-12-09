using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Content.Server.Administration.Managers;
using Robust.Server.Player;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;

namespace Content.Server.Sirena.StaffBridge;

public sealed class StaffBridgeSystem : EntitySystem
{
    [Dependency] private readonly IAdminManager _admins = default!;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private float _elapsed;
    private Task? _pending;
    private Uri? _url;
    private string? _key;
    public override void Initialize()
    {
        base.Initialize();
        _key = Environment.GetEnvironmentVariable("SS14_BRIDGE_KEY");
        if (Uri.TryCreate(Environment.GetEnvironmentVariable("SS14_BRIDGE_URL"), UriKind.Absolute, out var url)
            && url.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(_key) && _key.Length >= 32)
            _url = url;
    }
    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_url == null || _key == null) return;
        _elapsed += frameTime;
        if (_elapsed < 15 || (_pending != null && !_pending.IsCompleted)) return;
        _elapsed = 0;
        var players = _admins.AllAdmins.Where(p => p.Status == SessionStatus.Connected || p.Status == SessionStatus.InGame)
            .Select(p => new { uid = p.UserId.ToString(), ckey = p.Name, admin = _admins.IsAdmin(p) }).ToArray();
        _pending = Send(_url, _key, JsonSerializer.Serialize(new { players }));
    }
    private static async Task Send(Uri url, string key, string json)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) Console.Error.WriteLine($"StaffBridge HTTP {(int)response.StatusCode}");
        }
        catch (Exception e) { Console.Error.WriteLine($"StaffBridge: {e.GetType().Name}"); }
    }
}
