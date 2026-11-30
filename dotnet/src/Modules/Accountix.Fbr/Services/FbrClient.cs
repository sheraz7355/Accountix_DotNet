using System.Net.Http.Headers;
using System.Text;

namespace Accountix.Fbr.Services;

/// <summary>What one call gave. Status 0: nothing came back; NotSent then says the request never reached FBR.</summary>
public sealed record FbrAnswer(int Status, string Body, string? Error = null, bool NotSent = false);

/// <summary>
/// PRAL's Digital Invoicing gateway (DI API v1.12). Sandbox and production share the host; posting differs by the
/// _sb suffix and the token. Network failures come back as an answer, never as an exception.
/// Uses the named HttpClient; tests replace its handler, so they never reach FBR.
/// </summary>
public sealed class FbrClient(IHttpClientFactory factory, FbrConfigs configs)
{
    public const string HttpClientName = "fbr";
    public const string Gateway = "https://gw.fbr.gov.pk";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public Task<FbrAnswer> PostInvoiceAsync(FbrConfig c, string json) =>
        SendAsync(c, HttpMethod.Post, "/di_data/v1/di/postinvoicedata" + (FbrConfigs.IsSandbox(c) ? "_sb" : ""), json);

    public Task<FbrAnswer> ValidateInvoiceAsync(FbrConfig c, string json) =>
        SendAsync(c, HttpMethod.Post, "/di_data/v1/di/validateinvoicedata" + (FbrConfigs.IsSandbox(c) ? "_sb" : ""), json);

    public Task<FbrAnswer> GetAsync(FbrConfig c, string path) => SendAsync(c, HttpMethod.Get, path, null);

    /// <summary>The buyer checks: the specification says GET with a JSON body; a gateway that refuses that is asked by POST.</summary>
    public async Task<FbrAnswer> LookupAsync(FbrConfig c, string path, string json)
    {
        var a = await SendAsync(c, HttpMethod.Get, path, json);
        return a.Status is 400 or 404 or 405 or 411 or 415 or 500 or 501 ? await SendAsync(c, HttpMethod.Post, path, json) : a;
    }

    private async Task<FbrAnswer> SendAsync(FbrConfig c, HttpMethod method, string path, string? json)
    {
        string? token = configs.Token(c);
        if (token is null)
            return new FbrAnswer(0, "", "No access token for this environment. Enter it again in FBR settings.", NotSent: true);
        try
        {
            var client = factory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(method, Gateway + path);
            if (!request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token))
                return new FbrAnswer(0, "", "The access token contains characters that cannot be sent.", NotSent: true);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (json is not null)
            {
                request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(json));
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }
            // Never tied to the browser's request: once FBR has the invoice, its answer must be kept.
            using var r = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, CancellationToken.None);
            string body = await r.Content.ReadAsStringAsync();
            return new FbrAnswer((int)r.StatusCode, body.TrimStart('﻿'));
        }
        catch (HttpRequestException e)
        {
            // Only failures that happen before a byte of the request is sent are safe to send again.
            bool notSent = e.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError;
            return new FbrAnswer(0, "", notSent ? "FBR could not be reached: " + e.Message : "The connection to FBR broke: " + e.Message, notSent);
        }
        catch (OperationCanceledException)
        {
            return new FbrAnswer(0, "", $"FBR did not answer within {(int)Timeout.TotalSeconds} seconds.");
        }
        catch (Exception e) when (e is InvalidOperationException or IOException)
        {
            return new FbrAnswer(0, "", "The call to FBR failed: " + e.Message);
        }
    }
}
