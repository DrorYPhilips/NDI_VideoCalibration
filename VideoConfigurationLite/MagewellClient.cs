using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VideoConfigurationLite;

internal sealed class MagewellClient : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false
    }) { Timeout = TimeSpan.FromSeconds(5) };

    private Uri? endpoint;
    private string? session;

    public async Task<(int Brightness, int Contrast)> ConnectAsync(string address, string username, string password)
    {
        Disconnect();

        if (!string.Equals(username, "Admin", StringComparison.Ordinal))
            throw new ArgumentException("This device integration supports only the Admin account.");
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Enter the frame grabber password.");
        if (password.Any(c => c > 255))
            throw new ArgumentException("The password must contain only characters supported by the grabber.");

        if (!Uri.TryCreate("http://" + address.Trim() + "/", UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttp || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("Enter a valid grabber IP address or hostname, optionally with a port.");

        endpoint = uri;
        try
        {
            var bytes = Encoding.Latin1.GetBytes(password);
            string hash;
            try
            {
                hash = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }

            using var login = await SendAsync("login&id=Admin&pass=" + hash, false);
            if (!login.RootElement.TryGetProperty("sid", out var sid)
                || sid.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(sid.GetString())
                || sid.GetString()!.Any(c => c <= 0x20 || c >= 0x7f
                    || c is '"' or ',' or ';' or '\\'))
                throw new InvalidOperationException("The grabber did not return a valid session ID.");
            session = sid.GetString();
            return await ReadSettingsAsync();
        }
        catch
        {
            Disconnect();
            throw;
        }
    }

    public async Task<(int Brightness, int Contrast)> ReadSettingsAsync()
    {
        using var response = await SendAsync("get-video-config", true);
        if (!response.RootElement.TryGetProperty("brightness", out var brightness)
            || !brightness.TryGetInt32(out int b)
            || !response.RootElement.TryGetProperty("contrast", out var contrast)
            || !contrast.TryGetInt32(out int c)
            || b < -100 || b > 100 || c < 50 || c > 200)
            throw new InvalidOperationException("The grabber returned invalid or unsupported video settings.");
        return (b, c);
    }

    public async Task<(int Brightness, int Contrast)> ApplyAsync(int brightness, int contrast)
    {
        if (brightness is < -100 or > 100 || contrast is < 50 or > 200)
            throw new ArgumentOutOfRangeException(nameof(brightness), "Video settings are outside the supported range.");

        string query = string.Format(CultureInfo.InvariantCulture,
            "set-video-config&brightness={0}&contrast={1}", brightness, contrast);
        using var response = await SendAsync(query, true);
        var result = await ReadSettingsAsync();
        if (result != (brightness, contrast))
            throw new InvalidOperationException("The grabber did not report the requested settings after applying them.");
        return result;
    }

    public void Disconnect()
    {
        endpoint = null;
        session = null;
    }

    private async Task<JsonDocument> SendAsync(string query, bool authenticated)
    {
        if (endpoint is null || (authenticated && session is null))
            throw new InvalidOperationException("Connect to the grabber first.");

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, "mwapi?method=" + query));
        if (authenticated)
            request.Headers.Add("Cookie", "sid=" + session);
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        if (!json.RootElement.TryGetProperty("status", out var status)
            || !status.TryGetInt32(out int code))
        {
            json.Dispose();
            throw new InvalidOperationException("The grabber returned an invalid response.");
        }
        if (code != 0)
        {
            json.Dispose();
            throw new InvalidOperationException(code == 36
                ? "Authentication failed. Check the Admin password."
                : $"The grabber returned error {code}.");
        }
        return json;
    }

    public void Dispose() => http.Dispose();
}
