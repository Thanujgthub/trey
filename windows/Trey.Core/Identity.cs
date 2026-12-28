using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Trey.Core;

/// <summary>This laptop's P-256 key (Windows software key store, not exportable) and its certificate.</summary>
internal sealed class Identity : IDisposable
{
    public required X509Certificate2 Certificate { get; init; }
    public required string Pin { get; init; }
    public string Id => Pin[..16];

    public static string PinOf(X509Certificate certificate)
    {
        using var copy = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return Convert.ToHexStringLower(SHA256.HashData(copy.PublicKey.ExportSubjectPublicKeyInfo()));
    }

    static string KeyName(string dataFolder) =>
        "Trey " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataFolder).ToLowerInvariant())))[..12];

    public static Identity LoadOrCreate(string dataFolder)
    {
        var name = KeyName(dataFolder);
        var file = Path.Combine(dataFolder, "identity.cer");
        for (var tries = 0; tries < Store.ReadTries; tries++)
        {
            try
            {
                if (File.Exists(file) && CngKey.Exists(name))
                {
                    using var bare = X509CertificateLoader.LoadCertificateFromFile(file);
                    using var ecdsa = new ECDsaCng(CngKey.Open(name));
                    if (bare.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(ecdsa.ExportSubjectPublicKeyInfo()))
                        return From(bare.CopyWithPrivateKey(ecdsa));
                }
                break;
            }
            // Locked for a moment is not lost: a new key would end the pairing.
            catch (CryptographicException) { Thread.Sleep(100); }
        }

        using var key = CngKey.Create(CngAlgorithm.ECDsaP256, name, new CngKeyCreationParameters
        {
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Signing,
            KeyCreationOptions = CngKeyCreationOptions.OverwriteExistingKey,
        });
        using var signer = new ECDsaCng(CngKey.Open(name));
        var request = new CertificateRequest("CN=Trey", signer, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2099, 12, 31, 0, 0, 0, TimeSpan.Zero));
        File.WriteAllBytes(file, made.RawData);
        using var saved = X509CertificateLoader.LoadCertificate(made.RawData);
        return From(saved.CopyWithPrivateKey(signer));
    }

    static Identity From(X509Certificate2 certificate) => new() { Certificate = certificate, Pin = PinOf(certificate) };

    public static void Delete(string dataFolder)
    {
        var name = KeyName(dataFolder);
        if (CngKey.Exists(name)) CngKey.Open(name).Delete();
    }

    public void Dispose() => Certificate.Dispose();
}
