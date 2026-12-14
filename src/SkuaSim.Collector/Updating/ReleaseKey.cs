using System.Security.Cryptography;

namespace SkuaSim.Collector.Updating;

/// <summary>
/// The key that signs Collector releases (ECDSA P-256, SHA-256). The private half exists only on the maintainer's PC, never in the
/// repository or on GitHub; the Collector test runner signs with it (<c>--sign-release</c>).
/// </summary>
public static class ReleaseKey
{
    /// <summary>Replacing it cuts every installed Collector off from updates: testers would have to install by hand once more.</summary>
    public const string Public = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE4OB30LRrDbkHaxEi8NHxum8zikrGqY2KJkPRqGgpeJesSqU0AFs8U7vGs+M/XgqAoJ/AE1crnd4mPfk5EKHU2A==";

    public static bool Verify(byte[] data, string signature, string publicKey)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            return key.VerifyData(data, Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }

    public static string Sign(byte[] data, string privateKeyPem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privateKeyPem);
        return Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256));
    }
}
