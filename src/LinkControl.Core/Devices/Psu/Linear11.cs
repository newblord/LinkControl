namespace LinkControl.Core.Devices.Psu;

/// <summary>PMBus LINEAR11: 16-bit little-endian word, 5-bit signed exponent (bits 15..11), 11-bit signed mantissa.</summary>
public static class Linear11
{
    public static double Decode(byte lo, byte hi)
    {
        int word = lo | (hi << 8);
        int exp = word >> 11;
        int mantissa = word & 0x7FF;
        if (mantissa > 1023) mantissa -= 2048;
        if (exp > 15) exp -= 32;
        return mantissa * Math.Pow(2, exp);
    }

    public static double Decode(ReadOnlySpan<byte> bytes) => Decode(bytes[0], bytes[1]);
}
