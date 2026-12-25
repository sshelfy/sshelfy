using System.Buffers.Binary;
using System.Text;

namespace Sshelfy.Core.Tests;

/// <summary>Certificates with any content, without ssh-keygen; the signature is left empty.</summary>
internal static class TestCertificates
{
    /// <param name="publicKey">"ssh-ed25519 AAAA… comment".</param>
    public static string For(string publicKey, string keyId, DateTimeOffset? validBefore = null, DateTimeOffset? validAfter = null, uint kind = 1)
    {
        var parts = publicKey.Split(' ');
        var blob = Convert.FromBase64String(parts[1]);
        var fields = blob[(4 + parts[0].Length)..];
        var type = parts[0] + "-cert-v01@openssh.com";
        var certificate = Concat(
            String(Encoding.ASCII.GetBytes(type)),
            String(new byte[32]), // nonce
            fields,
            new byte[8], // serial
            UInt32(kind),
            String(Encoding.UTF8.GetBytes(keyId)),
            String(String("deploy"u8.ToArray())),
            UInt64(validAfter is { } after ? (ulong)after.ToUnixTimeSeconds() : 0),
            UInt64(validBefore is { } before ? (ulong)before.ToUnixTimeSeconds() : ulong.MaxValue),
            String([]), String([]), String([]), String([]), String([]));
        return $"{type} {Convert.ToBase64String(certificate)} test";
    }

    private static byte[] String(byte[] value) => Concat(UInt32((uint)value.Length), value);

    private static byte[] UInt32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] UInt64(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}
