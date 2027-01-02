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

    /// <summary>Beside the certificate, so that a folder that moves keeps its key.</summary>
    static string NameFile(string dataFolder) => Path.Combine(dataFolder, "identity.key");

    /// <summary>The key's name. Installs from before the file, or with nothing in it: the key is named after the folder.</summary>
    static string NameIn(string dataFolder, out bool kept)
    {
        var named = NameFile(dataFolder);
        var name = File.Exists(named) ? File.ReadAllText(named).Trim() : "";
        kept = name.Length > 0;
        return kept ? name : KeyName(dataFolder);
    }

    /// <summary>In one step, as <see cref="Store.Save"/> does: a laptop that goes off meanwhile leaves no empty file.</summary>
    static void SaveName(string dataFolder, string name)
    {
        var named = NameFile(dataFolder);
        using (var file = File.Create(named + ".tmp"))
        {
            file.Write(Encoding.UTF8.GetBytes(name));
            file.Flush(true);
        }
        File.Move(named + ".tmp", named, true);
    }

    public static Identity LoadOrCreate(string dataFolder)
    {
        var file = Path.Combine(dataFolder, "identity.cer");
        for (var tries = 1; tries <= Store.ReadTries; tries++)
        {
            try
            {
                var name = NameIn(dataFolder, out var kept);
                if (File.Exists(file) && CngKey.Exists(name))
                {
                    using var bare = X509CertificateLoader.LoadCertificateFromFile(file);
                    using var ecdsa = new ECDsaCng(CngKey.Open(name));
                    if (bare.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(ecdsa.ExportSubjectPublicKeyInfo()))
                    {
                        if (!kept)
                        {
                            try { SaveName(dataFolder, name); }
                            // The key is here all the same: the next start writes it down.
                            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        }
                        return From(bare.CopyWithPrivateKey(ecdsa));
                    }
                }
                break;
            }
            // Locked for a moment is not lost: a new key would end the pairing.
            catch (CryptographicException) { Thread.Sleep(100); }
            // The last time it is thrown: a file that cannot be read says nothing about the key.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < Store.ReadTries) { Thread.Sleep(100); }
        }

        // A name of its own: a copy of this folder never overwrites another one's key.
        var fresh = "Trey " + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        using var key = CngKey.Create(CngAlgorithm.ECDsaP256, fresh, new CngKeyCreationParameters
        {
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Signing,
        });
        using var signer = new ECDsaCng(CngKey.Open(fresh));
        var request = new CertificateRequest("CN=Trey", signer, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2099, 12, 31, 0, 0, 0, TimeSpan.Zero));
        SaveName(dataFolder, fresh);
        File.WriteAllBytes(file, made.RawData);
        using var saved = X509CertificateLoader.LoadCertificate(made.RawData);
        return From(saved.CopyWithPrivateKey(signer));
    }

    static Identity From(X509Certificate2 certificate) => new() { Certificate = certificate, Pin = PinOf(certificate) };

    public static void Delete(string dataFolder)
    {
        var name = NameIn(dataFolder, out _);
        if (CngKey.Exists(name)) CngKey.Open(name).Delete();
        File.Delete(NameFile(dataFolder));
    }

    public void Dispose() => Certificate.Dispose();
}
