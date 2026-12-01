using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Weave.Core.Security;

public static class Fingerprint
{
    /// <summary>SHA-256 of the DER certificate as 64 lowercase hex chars (PROTOCOL.md §2).</summary>
    public static string Of(X509Certificate2 cert) => Of(cert.RawData);

    public static string Of(byte[] der) => Convert.ToHexStringLower(SHA256.HashData(der));

    /// <summary>Groups a fingerprint for humans: "3a07 0168 …".</summary>
    public static string Pretty(string fp, int groups = 4) =>
        string.Join(' ', Enumerable.Range(0, Math.Min(groups, fp.Length / 4)).Select(i => fp.Substring(i * 4, 4)));
}

/// <summary>Pairing proofs (PROTOCOL.md §4).</summary>
public static class PairingCrypto
{
    public static string ClientProof(byte[] secret, string clientFp, string hostFp) =>
        Hmac(secret, $"weave-pair-v1|client|{clientFp}|{hostFp}");

    public static string HostProof(byte[] secret, string hostFp, string clientFp) =>
        Hmac(secret, $"weave-pair-v1|host|{hostFp}|{clientFp}");

    public static bool Verify(string expectedHex, string actualHex)
    {
        try
        {
            var a = Convert.FromHexString(expectedHex);
            var b = Convert.FromHexString(actualHex);
            return CryptographicOperations.FixedTimeEquals(a, b);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string Hmac(byte[] key, string data) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data)));
}
