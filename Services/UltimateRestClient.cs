using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace C64UViewer.Services;

/// <summary>
/// Minimal client for the Ultimate REST API (/v1/streams). Since firmware 3.12 the
/// Ultimate can require a "Network Password", sent as the X-Password header on
/// every request; a missing or wrong password is answered with 403 Forbidden.
/// </summary>
public static class UltimateRestClient
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static Task StartStreamAsync(string host, string? password, string stream, string destination,
        CancellationToken token) =>
        // Keep the ':' of "ip:port" literal (valid in a query); the firmware's parser may not decode %3A.
        SendAsync(host, password,
            $"/v1/streams/{stream}:start?ip={Uri.EscapeDataString(destination).Replace("%3A", ":")}", token);

    public static Task StopStreamAsync(string host, string? password, string stream, CancellationToken token) =>
        SendAsync(host, password, $"/v1/streams/{stream}:stop", token);

    /// <summary>Accepts "192.168.1.64", "c64u.local:80" or "http://192.168.1.64/".</summary>
    public static Uri? BuildBaseUri(string? host)
    {
        host = host?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(host))
            return null;

        if (!host.Contains("://", StringComparison.Ordinal))
            host = "http://" + host;

        return Uri.TryCreate(host, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? new Uri(uri.GetLeftPart(UriPartial.Authority))
            : null;
    }

    private static async Task SendAsync(string host, string? password, string pathAndQuery, CancellationToken token)
    {
        var baseUri = BuildBaseUri(host) ?? throw new UltimateRestException("Invalid C64U address.");
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(baseUri, pathAndQuery));
        if (!string.IsNullOrEmpty(password))
            request.Headers.TryAddWithoutValidation("X-Password", password);

        HttpResponseMessage response;
        try
        {
            response = await Client.SendAsync(request, token);
        }
        catch (HttpRequestException ex)
        {
            throw new UltimateRestException($"C64U not reachable ({ex.Message}).", ex);
        }
        catch (TaskCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new UltimateRestException("C64U did not answer (timeout).", ex);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new UltimateRestException(string.IsNullOrEmpty(password)
                    ? "C64U requires a network password."
                    : "C64U rejected the network password.");

            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync(token);
                // The firmware answers 404 when it cannot find the destination's MAC address,
                // typically when Wi-Fi and wired Ethernet are both enabled on the C64U.
                if (response.StatusCode == HttpStatusCode.NotFound &&
                    body.Contains("Resolve", StringComparison.OrdinalIgnoreCase))
                    throw new UltimateRestException(
                        "C64U cannot reach this PC via its Ethernet port. Disable Wi-Fi on the C64U and try again.");

                throw new UltimateRestException(
                    $"C64U error {(int)response.StatusCode}: {Shorten(body)}".TrimEnd(' ', ':'));
            }
        }
    }

    private static string Shorten(string text)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length <= 120 ? text : text[..120] + "…";
    }
}

public sealed class UltimateRestException(string message, Exception? inner = null) : Exception(message, inner);
