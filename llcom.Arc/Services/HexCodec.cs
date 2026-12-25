namespace Llcom.Arc.Services;

public static class HexCodec
{
    public static byte[] Parse(string text)
    {
        var cleaned = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (cleaned.Length == 0) return Array.Empty<byte>();
        if (cleaned.Length % 2 != 0) throw new FormatException("Hex payload must contain an even number of digits");

        var result = new byte[cleaned.Length / 2];
        for (var i = 0; i < result.Length; i++)
            result[i] = Convert.ToByte(cleaned.Substring(i * 2, 2), 16);
        return result;
    }

    public static string ToHex(IEnumerable<byte> data) =>
        string.Join(" ", data.Select(b => b.ToString("X2")));
}
