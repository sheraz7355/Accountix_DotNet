using System.Net;
using System.Text;

namespace Accountix.E2E.Harness;

/// <summary>FBR's gateway as the browser tests see it: accepts every invoice, unless its JSON says "REFUSE ME" or "NO CONNECTION".</summary>
internal sealed class FakeFbrHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        string path = request.RequestUri!.AbsolutePath;
        if (body.Contains("NO CONNECTION"))
            throw new HttpRequestException(HttpRequestError.ConnectionError, "no route");
        string answer;
        if (path.Contains("/di/"))
        {
            string number = path.Contains("postinvoicedata") ? $"\"invoiceNumber\":\"7000007DI{Random.Shared.NextInt64(1_000_000_000_000, 9_999_999_999_999)}\"," : "";
            answer = body.Contains("REFUSE ME")
                ? """{"dated":"2026-05-13 13:09:05","validationResponse":{"statusCode":"01","status":"Invalid","errorCode":"0052","error":"Provide proper HS Code","invoiceStatuses":null}}"""
                : "{" + number + """ "dated":"2026-05-13 12:01:41","validationResponse":{"statusCode":"00","status":"Valid","error":"","invoiceStatuses":[{"itemSNo":"1","statusCode":"00","status":"Valid"}]}}""";
        }
        else
            answer = "[]";
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer, Encoding.UTF8, "application/json"), RequestMessage = request };
    }
}
