using System.Buffers.Binary;

namespace Accountix.Core.Shared;

/// <summary>What an uploaded picture really is, read from its own bytes: the name and type a browser sends prove nothing.</summary>
public static class Picture
{
    /// <summary>The type and size of a PNG or JPEG; null for anything else.</summary>
    public static (string Type, int Width, int Height)? Read(ReadOnlySpan<byte> b)
    {
        if (b.Length > 24 && b[..8].SequenceEqual(PngMark))
            return ("image/png", BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..]));
        if (b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8)
            for (int i = 2; i + 9 < b.Length && b[i] == 0xFF;)
            {
                byte mark = b[i + 1];
                if (mark is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                    return ("image/jpeg", BinaryPrimitives.ReadUInt16BigEndian(b[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(b[(i + 5)..]));
                i += 2 + BinaryPrimitives.ReadUInt16BigEndian(b[(i + 2)..]);
            }
        return null;
    }

    private static ReadOnlySpan<byte> PngMark => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
}
