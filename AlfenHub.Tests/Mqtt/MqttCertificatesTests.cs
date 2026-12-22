using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AlfenHub.Infrastructure.Mqtt;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

/// <summary>
/// The trust decision, with certificates made in memory. What the platform reports
/// (<see cref="SslPolicyErrors"/>) is given by the test; a real TLS handshake is checked by hand.
/// </summary>
public sealed class MqttCertificatesTests : IDisposable
{
    private readonly X509Certificate2 _ca = CreateCa("CN=Test CA");
    private readonly X509Certificate2 _otherCa = CreateCa("CN=Another CA");
    private readonly X509Certificate2 _brokerCertificate;
    private readonly List<string> _files = [];

    public MqttCertificatesTests()
    {
        _brokerCertificate = CreateLeaf(_ca, "CN=broker.example.lan");
    }

    public void Dispose()
    {
        _ca.Dispose();
        _otherCa.Dispose();
        _brokerCertificate.Dispose();
        foreach (var file in _files)
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void IsTrusted_WhenThePlatformFoundNothingWrong()
    {
        Assert.True(MqttCertificates.IsTrusted(_brokerCertificate, SslPolicyErrors.None, trustedCa: null, allowUntrusted: false));
    }

    [Fact]
    public void IsNotTrusted_ForAPrivateCaByDefault()
    {
        Assert.False(MqttCertificates.IsTrusted(
            _brokerCertificate, SslPolicyErrors.RemoteCertificateChainErrors, trustedCa: null, allowUntrusted: false));
    }

    [Fact]
    public void IsTrusted_ForAPrivateCaGivenInCaCertificatePath()
    {
        Assert.True(MqttCertificates.IsTrusted(
            _brokerCertificate, SslPolicyErrors.RemoteCertificateChainErrors, [_ca], allowUntrusted: false));
    }

    [Fact]
    public void IsNotTrusted_WhenSignedByAnotherCaThanTheOneGiven()
    {
        Assert.False(MqttCertificates.IsTrusted(
            _brokerCertificate, SslPolicyErrors.RemoteCertificateChainErrors, [_otherCa], allowUntrusted: false));
    }

    [Fact]
    public void IsNotTrusted_ForAnotherHostName_EvenWithItsCa()
    {
        const SslPolicyErrors errors =
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch;

        Assert.False(MqttCertificates.IsTrusted(_brokerCertificate, errors, [_ca], allowUntrusted: false));
        Assert.False(MqttCertificates.IsTrusted(
            _brokerCertificate, SslPolicyErrors.RemoteCertificateNameMismatch, trustedCa: null, allowUntrusted: false));
    }

    [Fact]
    public void IsNotTrusted_WithoutACertificate()
    {
        Assert.False(MqttCertificates.IsTrusted(
            null, SslPolicyErrors.RemoteCertificateNotAvailable, [_ca], allowUntrusted: false));
    }

    [Fact]
    public void IsTrusted_WithTheLastResortOption_WhateverIsWrong()
    {
        const SslPolicyErrors errors =
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch;

        Assert.True(MqttCertificates.IsTrusted(_brokerCertificate, errors, trustedCa: null, allowUntrusted: true));
    }

    [Fact]
    public void LoadCa_ReadsAPemFile()
    {
        var path = TempFile(_ca.ExportCertificatePem());

        var loaded = MqttCertificates.LoadCa(path);

        Assert.Equal(_ca.Thumbprint, Assert.Single(loaded).Thumbprint);
    }

    [Fact]
    public void LoadCa_ReadsAPemBundle()
    {
        var path = TempFile(_ca.ExportCertificatePem() + "\n" + _otherCa.ExportCertificatePem());

        Assert.Equal(2, MqttCertificates.LoadCa(path).Count);
    }

    [Fact]
    public void LoadCa_ReadsADerFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"alfenhub-test-{Guid.NewGuid():N}.cer");
        File.WriteAllBytes(path, _ca.RawData);
        _files.Add(path);

        Assert.Equal(_ca.Thumbprint, Assert.Single(MqttCertificates.LoadCa(path)).Thumbprint);
    }

    [Fact]
    public void LoadCa_ThrowsForAMissingFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"alfenhub-test-{Guid.NewGuid():N}.crt");

        Assert.ThrowsAny<Exception>(() => MqttCertificates.LoadCa(path));
    }

    [Fact]
    public void LoadCa_ThrowsForAFileThatIsNotACertificate()
    {
        var path = TempFile("this is not a certificate");

        Assert.ThrowsAny<Exception>(() => MqttCertificates.LoadCa(path));
    }

    private string TempFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"alfenhub-test-{Guid.NewGuid():N}.crt");
        File.WriteAllText(path, content);
        _files.Add(path);
        return path;
    }

    internal static X509Certificate2 CreateCa(string subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));

        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
    }

    private static X509Certificate2 CreateLeaf(X509Certificate2 ca, string subject)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));

        var now = DateTimeOffset.UtcNow;
        return request.Create(ca, now.AddDays(-1), now.AddDays(29), RandomNumberGenerator.GetBytes(8));
    }
}
