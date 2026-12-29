using System.Security.Cryptography;
using System.Text;

namespace TempoDesktop.Helpers;

/// <summary>
/// P-256 ECDH key exchange matching Android's EcdhKeyExchange.kt byte-for-byte.
/// Public key wire format: SEC1 uncompressed point (0x04 || X(32) || Y(32)), base64url no padding.
/// </summary>
public static class EcdhHelper
{
    private const byte Sec1UncompressedPrefix = 0x04;
    private const int CoordinateSize = 32;
    private const int Sec1UncompressedLength = 1 + CoordinateSize + CoordinateSize;
    private const int AuthTokenByteLength = 32;

    private static readonly byte[] HkdfSalt = Encoding.UTF8.GetBytes("tempo-ecdh-salt-v1");
    private static readonly byte[] HkdfInfo = Encoding.UTF8.GetBytes("tempo-sync-auth-v3");

    public static ECDiffieHellman GenerateKeyPair()
    {
        return ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    }

    public static string ExportPublicKeySec1Base64Url(ECDiffieHellman ecdh)
    {
        var parameters = ecdh.ExportParameters(includePrivateParameters: false);
        byte[] x = PadToCoordinateSize(parameters.Q.X ?? throw new CryptographicException("Missing EC X coordinate."));
        byte[] y = PadToCoordinateSize(parameters.Q.Y ?? throw new CryptographicException("Missing EC Y coordinate."));

        byte[] sec1 = new byte[Sec1UncompressedLength];
        sec1[0] = Sec1UncompressedPrefix;
        Buffer.BlockCopy(x, 0, sec1, 1, CoordinateSize);
        Buffer.BlockCopy(y, 0, sec1, 1 + CoordinateSize, CoordinateSize);

        return Base64UrlEncode(sec1);
    }

    public static ECDiffieHellmanPublicKey? ImportPublicKeySec1Base64Url(string? base64Url)
    {
        if (string.IsNullOrWhiteSpace(base64Url))
            return null;

        try
        {
            byte[] bytes = Base64UrlDecodeFlexible(base64Url);
            if (bytes.Length != Sec1UncompressedLength || bytes[0] != Sec1UncompressedPrefix)
                return null;

            byte[] x = new byte[CoordinateSize];
            byte[] y = new byte[CoordinateSize];
            Buffer.BlockCopy(bytes, 1, x, 0, CoordinateSize);
            Buffer.BlockCopy(bytes, 1 + CoordinateSize, y, 0, CoordinateSize);

            var parameters = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = x, Y = y }
            };

            parameters.Validate();
            using var temp = ECDiffieHellman.Create(parameters);
            return temp.PublicKey;
        }
        catch
        {
            return null;
        }
    }

    public static string DeriveAuthToken(ECDiffieHellman localPrivate, ECDiffieHellmanPublicKey remotePublic)
    {
        byte[] sharedSecret = localPrivate.DeriveRawSecretAgreement(remotePublic);
        try
        {
            byte[] okm = HKDF.DeriveKey(
                HashAlgorithmName.SHA256,
                sharedSecret,
                AuthTokenByteLength,
                HkdfSalt,
                HkdfInfo);

            try
            {
                return Convert.ToHexString(okm).ToLowerInvariant();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(okm);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
        }
    }

    private static byte[] PadToCoordinateSize(byte[] input)
    {
        // Strip leading sign/padding zeroes
        int start = 0;
        while (start < input.Length - 1 && input[start] == 0)
            start++;

        int strippedLen = input.Length - start;
        if (strippedLen > CoordinateSize)
        {
            byte[] trimmed = new byte[CoordinateSize];
            Buffer.BlockCopy(input, input.Length - CoordinateSize, trimmed, 0, CoordinateSize);
            return trimmed;
        }

        byte[] padded = new byte[CoordinateSize];
        Buffer.BlockCopy(input, start, padded, CoordinateSize - strippedLen, strippedLen);
        return padded;
    }

    private static string Base64UrlEncode(byte[] data)
    {
        return Convert.ToBase64String(data)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private static byte[] Base64UrlDecodeFlexible(string base64)
    {
        string normalized = base64.Trim()
            .TrimEnd('=')
            .Replace('-', '+')
            .Replace('_', '/');

        int paddingNeeded = (4 - (normalized.Length % 4)) % 4;
        if (paddingNeeded > 0)
        {
            normalized += new string('=', paddingNeeded);
        }

        return Convert.FromBase64String(normalized);
    }
}
