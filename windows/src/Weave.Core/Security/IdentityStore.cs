using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Weave.Core.Security;

/// <summary>
/// The host's long-lived TLS identity: ECDSA P-256 self-signed certificate,
/// stored as PFX encrypted with DPAPI (CurrentUser).
/// </summary>
public static class IdentityStore
{
    private static readonly byte[] Entropy = "weave-identity-v1"u8.ToArray();

    public static X509Certificate2 LoadOrCreate(string path, string subjectName)
    {
        byte[] pfx;
        if (File.Exists(path))
        {
            pfx = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
        }
        else
        {
            pfx = Create(subjectName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, ProtectedData.Protect(pfx, Entropy, DataProtectionScope.CurrentUser));
        }

        // SChannel cannot use ephemeral keys for a TLS server, so the key goes to the user key store
        // for the lifetime of the process.
        return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
    }

    internal static byte[] Create(string subjectName)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest($"CN={subjectName}", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], critical: false));
        var now = DateTimeOffset.UtcNow;
        using var cert = req.CreateSelfSigned(now.AddDays(-1), now.AddYears(30));
        return cert.Export(X509ContentType.Pfx);
    }
}
