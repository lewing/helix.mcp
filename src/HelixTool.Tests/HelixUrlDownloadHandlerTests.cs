using System.Net;
using System.Net.Sockets;
using System.Text;
using HelixTool.Core.Helix;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Xunit;

namespace HelixTool.Tests;

public sealed class HelixUrlDownloadHandlerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProductionDirectDownloadClients_DoNotRequestRedirectTarget(bool stdio)
    {
        using var redirectListener = new TcpListener(IPAddress.Loopback, 0);
        using var targetListener = new TcpListener(IPAddress.Loopback, 0);
        redirectListener.Start();
        targetListener.Start();
        var redirectPort = ((IPEndPoint)redirectListener.LocalEndpoint).Port;
        var targetPort = ((IPEndPoint)targetListener.LocalEndpoint).Port;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var targetRequests = 0;

        var redirectResponse = Task.Run(async () =>
        {
            using var connection = await redirectListener.AcceptTcpClientAsync(cancellation.Token);
            await using var stream = connection.GetStream();
            var request = new byte[4096];
            var received = 0;
            while (received < request.Length)
            {
                var count = await stream.ReadAsync(request.AsMemory(received), cancellation.Token);
                if (count == 0)
                    break;
                received += count;
                if (Encoding.ASCII.GetString(request, 0, received).Contains("\r\n\r\n", StringComparison.Ordinal))
                    break;
            }

            var response = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{targetPort}/disallowed\r\n" +
                "Content-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(response, cancellation.Token);
        }, cancellation.Token);

        var targetRequest = Task.Run(async () =>
        {
            using var connection = await targetListener.AcceptTcpClientAsync(cancellation.Token);
            Interlocked.Increment(ref targetRequests);
        }, cancellation.Token);

        var services = new ServiceCollection();
        if (stdio)
            Commands.ConfigureStdioMcpServices(services, evalSnapshotDir: null);
        else
            Commands.ConfigureUrlDownloadClient(services);
        using var provider = services.BuildServiceProvider();
        var clientFactory = provider.GetRequiredService<IHttpClientFactory>();
        using var client = clientFactory.CreateClient("HelixUrlDownload");

        using var response = await client.GetAsync($"http://127.0.0.1:{redirectPort}/start", cancellation.Token);
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        await redirectResponse;
        await Task.Delay(TimeSpan.FromMilliseconds(150));
        Assert.Equal(0, Volatile.Read(ref targetRequests));

        cancellation.Cancel();
        try
        {
            await targetRequest;
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException)
        {
        }
    }

    [Fact]
    public void DirectDownloadHandler_DisablesAutomaticRedirects()
    {
        using var handler = Assert.IsType<HttpClientHandler>(HelixUrlDownloadHandler.Create());

        Assert.False(handler.AllowAutoRedirect);
    }
}
