using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DeskNotifier.Plugins.Mail2000.Tests;

internal static class TestCertificate
{
    // 每次在記憶體裡產生，不留私鑰檔
    public static X509Certificate2 Create()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));

        // Windows 的 TLS 不能直接用記憶體裡的私鑰，要匯出再匯入一次
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
