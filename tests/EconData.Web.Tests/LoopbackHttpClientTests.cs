using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EconData.Core.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EconData.Web.Tests;

/// <summary>
/// Proves the server-side client can call the app's own HTTPS endpoint when the
/// certificate is not in the machine trust store (the dev-cert failure behind the
/// Data page's "SSL connection could not be established").
/// </summary>
public class LoopbackHttpClientTests
{
    [Fact]
    public async Task SelfSignedLoopbackHttpsIsAcceptedByTheInternalClient()
    {
        using var certificate = CreateSelfSignedCertificate();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        await using var app = builder.Build();
        app.MapGet("/ping", () => Results.Text("pong"));
        await app.StartAsync();

        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!;
        var baseUri = new Uri(addresses.Addresses.Single());

        var handler = new HttpClientHandler
        {
            UseProxy = !LoopbackPolicy.BypassProxy(baseUri),
            ServerCertificateCustomValidationCallback = (request, _, _, errors) =>
                LoopbackPolicy.AcceptCertificate(request.RequestUri ?? baseUri, errors),
        };
        using var client = new HttpClient(handler) { BaseAddress = baseUri };

        var response = await client.GetAsync("/ping");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("pong", await response.Content.ReadAsStringAsync());
        await app.StopAsync();
    }

    [Fact]
    public async Task HttpsBaseUriBuildsTheInternalClientForPagesThatUseIt()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });

        // Data reads in-process now; Chat still injects the scoped loopback HttpClient,
        // so rendering it exercises the HTTPS branch of the client registration.
        var data = await client.GetAsync("/data");
        Assert.Equal(HttpStatusCode.OK, data.StatusCode);

        var chat = await client.GetAsync("/chat");
        Assert.Equal(HttpStatusCode.OK, chat.StatusCode);
    }

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=localhost",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(
            new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(
            certificate.Export(X509ContentType.Pfx),
            password: null);
    }
}
