namespace DeviceMaster.Devices.Elgato;

/// <summary>
/// The Wave Neo's settings block: 19 bytes that Wave Link reads with the audio-class request
/// GET_MEM (0xA1/0x85) and writes with SET_MEM (0x21/0x05), to entity 0x33 on interface 0
/// (wValue 0, wIndex 0x3300). Decoded from a USBPcap capture of Wave Link's light slider (#76):
/// byte 4 is mute, bytes 16 and 17 are the two LED levels (0x00..0xFF; Wave Link always writes
/// them equal). Everything else (gain and the rest) is written back exactly as read.
/// </summary>
public static class WaveNeoLight
{
    public const byte Entity = 0x33;
    public const byte GetMem = 0x85;
    public const byte SetMem = 0x05;
    public const int BlockLength = 19;
    public const int MuteByte = 4;
    public const int LedByteA = 16;
    public const int LedByteB = 17;

    /// <summary>A block we recognise: the right length and the header every captured block had.</summary>
    public static bool IsValid(ReadOnlySpan<byte> block) =>
        block.Length == BlockLength && block[0] == 0x00 && block[1] == 0x1B;

    /// <summary>The LED level now (the brighter of the two bytes).</summary>
    public static byte Level(ReadOnlySpan<byte> block) => Math.Max(block[LedByteA], block[LedByteB]);

    /// <summary>A copy of <paramref name="block"/> with both LED bytes set to <paramref name="level"/>
    /// and every other byte (mute included) unchanged.</summary>
    public static byte[] WithLevel(ReadOnlySpan<byte> block, byte level)
    {
        if (!IsValid(block))
        {
            throw new ArgumentException("Not a Wave Neo settings block.", nameof(block));
        }

        var copy = block.ToArray();
        copy[LedByteA] = level;
        copy[LedByteB] = level;
        return copy;
    }

    /// <summary>The light is white (red when muted), so it takes the fleet colour's strength:
    /// its brightest channel. Black (Off, Blackout) turns it off.</summary>
    public static byte LevelFor(byte r, byte g, byte b) => Math.Max(r, Math.Max(g, b));
}
