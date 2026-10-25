using System.Net;
using Microsoft.AspNetCore.Http;
using PersonalRSS.Web;

namespace PersonalRSS.Tests;

public class StartupControlServiceTests
{
    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1:5187", true)]
    [InlineData("::1", "localhost:5187", true)]
    [InlineData("::ffff:127.0.0.1", "localhost:5187", true)]
    [InlineData("192.168.1.10", "localhost:5187", false)]
    [InlineData("127.0.0.1", "attacker.example:5187", false)]
    public void Startup_requires_local_connection_and_loopback_host(string address, string host, bool allowed)
    {
        var request = Request(address, host);
        Assert.Equal(allowed, StartupControlService.IsLocalRequest(request, false));
    }

    [Theory]
    [InlineData("http://localhost:5187", "1", true)]
    [InlineData("http://localhost:5187", "", false)]
    [InlineData("https://attacker.example", "1", false)]
    [InlineData("http://localhost:9999", "1", false)]
    [InlineData("null", "1", false)]
    [InlineData("", "1", false)]
    public void Changes_require_same_origin_and_explicit_UI_header(string origin, string header, bool allowed)
    {
        var request = Request("127.0.0.1", "localhost:5187");
        request.Headers.Origin = origin;
        request.Headers["X-PersonalRSS-Startup"] = header;
        Assert.Equal(allowed, StartupControlService.IsLocalRequest(request, true));
    }

    private static HttpRequest Request(string address, string host)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        context.Request.Scheme = "http";
        context.Request.Host = new HostString(host);
        return context.Request;
    }
}
