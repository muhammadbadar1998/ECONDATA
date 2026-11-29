using System.Net.Security;
using EconData.Core.Net;

namespace EconData.Tests;

public class LoopbackPolicyTests
{
    [Theory]
    [InlineData("https://127.0.0.1:7047")]
    [InlineData("https://localhost:7047")]
    [InlineData("http://127.0.0.1:5000")]
    public void LoopbackBypassesProxy(string url)
    {
        Assert.True(LoopbackPolicy.BypassProxy(new Uri(url)));
    }

    [Fact]
    public void RemoteHostKeepsProxyAndCertificateValidation()
    {
        var remote = new Uri("https://econdata.example.com");

        Assert.False(LoopbackPolicy.BypassProxy(remote));
        Assert.False(LoopbackPolicy.AcceptCertificate(remote, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(LoopbackPolicy.AcceptCertificate(remote, SslPolicyErrors.RemoteCertificateNameMismatch));
    }

    [Fact]
    public void LoopbackAcceptsDevelopmentCertificate()
    {
        var loopback = new Uri("https://127.0.0.1:7047");

        Assert.True(LoopbackPolicy.AcceptCertificate(loopback, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.True(LoopbackPolicy.AcceptCertificate(loopback, SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.True(LoopbackPolicy.AcceptCertificate(null, SslPolicyErrors.None));
    }
}
