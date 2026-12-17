using System.Net;
using System.Net.Http;

namespace SkinPlayer.Spotify;

/// <summary>"--apicheck &lt;file&gt;": reads made-up Spotify answers through the real code, without the internet, and writes what came out.</summary>
static class ApiCheck
{
    sealed class Fake : HttpMessageHandler
    {
        public readonly List<string> Asked = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Asked.Add(r.Method + " " + r.RequestUri!.PathAndQuery + (r.Content != null ? " " + r.Content.ReadAsStringAsync().Result : ""));
            string path = r.RequestUri.AbsolutePath, body = path switch
            {
                "/v1/me/player" when r.Method == HttpMethod.Get => """{"device":{"id":"k1","name":"Kitchen speaker","type":"Speaker","volume_percent":35},"shuffle_state":true,"repeat_state":"context","progress_ms":61000,"is_playing":true,"context":{"uri":"spotify:album:A1"},"item":{"uri":"spotify:track:T1","name":"Remote Song","duration_ms":200000,"artists":[{"name":"One"},{"name":"Two"}],"album":{"name":"Far Album","images":[{"url":"https://i.scdn.co/image/big","width":640},{"url":"https://i.scdn.co/image/small","width":64}]}}}""",
                "/v1/me/player/devices" => """{"devices":[{"id":"pc1","name":"Desk PC","type":"Computer","is_active":false},{"id":"k1","name":"Kitchen speaker","type":"Speaker","is_active":true}]}""",
                _ => "",
            };
            return Task.FromResult(new HttpResponseMessage(body == "" ? HttpStatusCode.NoContent : HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    public static async Task RunAsync(string file)
    {
        var fake = new Fake(); var api = new SpotifyWebApi(() => Task.FromResult<string?>("test"), fake); var o = new System.Text.StringBuilder();
        var p = await api.GetPlayerAsync();
        o.AppendLine($"player: {p?.Title} by {p?.Artist} on {p?.Album}, art {p?.ArtUrl}, device {p?.Device}, {p?.Position}/{p?.Duration}, shuffle {p?.Shuffle} repeat {p?.Repeat} vol {p?.Volume} playing {p?.IsPlaying} context {p?.ContextUri}");
        o.AppendLine("devices: " + string.Join(", ", (await api.GetDevicesAsync()).Select(d => $"{d.Name} ({d.Type}{(d.Active ? ", active" : "")})")));
        await api.ResumeAsync(); await api.PauseAsync(); await api.NextAsync(); await api.PreviousAsync(); await api.SeekAsync(TimeSpan.FromSeconds(42)); await api.TransferAsync("pc1"); await api.QueueAsync("spotify:track:T9");
        o.AppendLine("asked: " + string.Join(" | ", fake.Asked));
        File.WriteAllText(file, o.ToString());
    }
}
