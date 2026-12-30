using System.Net;
using System.Net.Sockets;
using System.Text;
using TunnelDesk.Core.SingBoxEngine;
using Xunit;

namespace TunnelDesk.Tests;

public class ClashApiTests
{
    [Theory]
    [InlineData(200, """{"meta":true,"version":"sing-box 1.12.14"}""", true)]
    [InlineData(200, """{"version":"other 1.0"}""", false)]
    [InlineData(200, """{"version":null}""", false)]
    [InlineData(200, "<html>OK</html>", false)]
    [InlineData(401, """{"version":"sing-box 1.12.14"}""", false)]
    public async Task ChecksAuthenticatedVersion(int status, string body, bool expected)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var api = new ClashApi(((IPEndPoint)listener.LocalEndpoint).Port, "test");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        var result = api.ReadyAsync(ct);
        using var peer = await listener.AcceptTcpClientAsync(ct);
        using var stream = peer.GetStream();
        using var reader = new StreamReader(stream);
        Assert.Equal("GET /version HTTP/1.1", await reader.ReadLineAsync(ct));
        var headers = new List<string>();
        while (await reader.ReadLineAsync(ct) is { Length: > 0 } header) headers.Add(header);
        Assert.Contains("Authorization: Bearer test", headers);
        var response = $"HTTP/1.1 {status} Test\r\nContent-Length: {body.Length}\r\n\r\n{body}";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), ct);
        Assert.Equal(expected, await result);
    }
}
