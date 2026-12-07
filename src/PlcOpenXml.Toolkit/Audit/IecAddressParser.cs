using System.Globalization;
using System.Text.RegularExpressions;

namespace PlcOpenXml.Toolkit.Audit;

public enum IecMemoryArea
{
    Input,   // %I
    Output,  // %Q
    Memory   // %M
}

public enum IecAddressSize
{
    Bit = 1,
    Byte = 8,
    Word = 16,
    DoubleWord = 32,
    LongWord = 64
}

/// <summary>
/// Controls how word/dword indices map onto the linear memory bit space.
/// </summary>
public enum IecAddressingProfile
{
    /// <summary>
    /// Standard IEC / CODESYS / EcoStruxure Machine Expert byte-oriented mapping:
    /// %MX0.0..%MX1.7 == %MB0..%MB1 == %MW0, %MD0 == %MW0..%MW1 (bytes 0..3).
    /// </summary>
    CodesysByteAddressed,

    /// <summary>
    /// Schneider Modicon / Unity Pro / Control Expert (M340/M580/Modbus register) mapping:
    /// %M0..%Mn are separate flat memory bits; %MW100 is 16-bit word 100; %MW100.2 is bit 2 of word 100;
    /// %MD100 / %MF100 occupy 32 bits across %MW100 and %MW101.
    /// </summary>
    ModiconWordAddressed
}

public sealed record ParsedIecAddress(
    string Raw,
    IecMemoryArea Area,
    IecAddressSize Size,
    string MemoryBank,
    long StartBit,
    long EndBitExclusive,
    int? BitOffset,
    bool IsTopologicalIo = false,
    string? TopologicalPath = null)
{
    public long BitWidth => EndBitExclusive - StartBit;

    public bool Overlaps(ParsedIecAddress other)
    {
        if (IsTopologicalIo || other.IsTopologicalIo)
            return IsTopologicalIo && other.IsTopologicalIo
                   && Area == other.Area
                   && string.Equals(TopologicalPath, other.TopologicalPath, StringComparison.OrdinalIgnoreCase);

        return Area == other.Area
               && string.Equals(MemoryBank, other.MemoryBank, StringComparison.OrdinalIgnoreCase)
               && StartBit < other.EndBitExclusive
               && other.StartBit < EndBitExclusive;
    }

    public bool IsExactSameLocation(ParsedIecAddress other)
    {
        if (IsTopologicalIo || other.IsTopologicalIo)
            return Overlaps(other);

        return Area == other.Area
               && string.Equals(MemoryBank, other.MemoryBank, StringComparison.OrdinalIgnoreCase)
               && StartBit == other.StartBit
               && EndBitExclusive == other.EndBitExclusive;
    }
}

/// <summary>
/// Parses IEC 61131-3 direct addresses (%IX0.0, %QX1.7, %MX15.2, %MB4, %MW100, %MD50, %ML0)
/// and Schneider Modicon addresses (%M1001, %MW23001.2, %MF100, %I0.1.0, %Q0.2.3)
/// into linear bit intervals for overlap analysis.
/// </summary>
public static partial class IecAddressParser
{
    // e.g. %IX0.0, %QX1.7, %MX15.2, %IB4, %MW100, %MW23001.2, %MD10, %MF10, %ML2, %M1001, %I0.1.0
    [GeneratedRegex(
        @"^%(?<area>[IQM])(?<size>[XBWDLF])?(?<idx1>\d+)(?:\.(?<idx2>\d+))?(?:\.(?<idx3>\d+))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AddressRegex();

    public static bool TryParse(
        string? rawAddress,
        IecAddressingProfile profile,
        out ParsedIecAddress? parsed)
    {
        parsed = null;
        if (string.IsNullOrWhiteSpace(rawAddress))
            return false;

        string trimmed = rawAddress.Trim();
        var match = AddressRegex().Match(trimmed);
        if (!match.Success)
            return false;

        IecMemoryArea area = char.ToUpperInvariant(match.Groups["area"].Value[0]) switch
        {
            'I' => IecMemoryArea.Input,
            'Q' => IecMemoryArea.Output,
            _ => IecMemoryArea.Memory
        };

        string sizeLetter = match.Groups["size"].Success
            ? match.Groups["size"].Value.ToUpperInvariant()
            : string.Empty;

        long idx1 = long.Parse(match.Groups["idx1"].Value, CultureInfo.InvariantCulture);
        bool hasIdx2 = match.Groups["idx2"].Success;
        long idx2 = hasIdx2 ? long.Parse(match.Groups["idx2"].Value, CultureInfo.InvariantCulture) : 0;
        bool hasIdx3 = match.Groups["idx3"].Success;
        long idx3 = hasIdx3 ? long.Parse(match.Groups["idx3"].Value, CultureInfo.InvariantCulture) : 0;

        // Topological rack.module.channel addressing (e.g. %I0.1.0, %Q0.2.3, %IW0.1.2)
        if (hasIdx3)
        {
            IecAddressSize topoSize = sizeLetter switch
            {
                "B" => IecAddressSize.Byte,
                "W" => IecAddressSize.Word,
                "D" or "F" => IecAddressSize.DoubleWord,
                "L" => IecAddressSize.LongWord,
                _ => IecAddressSize.Bit
            };
            string path = $"{idx1}.{idx2}.{idx3}";
            parsed = new ParsedIecAddress(
                Raw: trimmed,
                Area: area,
                Size: topoSize,
                MemoryBank: $"TOPO_{area}",
                StartBit: 0,
                EndBitExclusive: (long)topoSize,
                BitOffset: null,
                IsTopologicalIo: true,
                TopologicalPath: path);
            return true;
        }

        // Schneider bit-in-word: %MW23001.2 (bit 0..15 within word)
        if (sizeLetter == "W" && hasIdx2)
        {
            if (idx2 > 15)
                return false;

            long wordBaseBit = profile == IecAddressingProfile.CodesysByteAddressed
                ? idx1 * 16
                : idx1 * 16;

            long bit = wordBaseBit + idx2;
            string bank = profile == IecAddressingProfile.ModiconWordAddressed && area == IecMemoryArea.Memory
                ? "MW"
                : area.ToString();

            parsed = new ParsedIecAddress(trimmed, area, IecAddressSize.Bit, bank, bit, bit + 1, (int)idx2);
            return true;
        }

        // Bit addressing: %IX0.0, %QX1.7, %MX15.2, or flat %M1001 / %I10
        if (sizeLetter is "X" or "")
        {
            if (hasIdx2)
            {
                if (idx2 > 7)
                    return false;

                long startBit = (idx1 * 8) + idx2;
                string bank = profile == IecAddressingProfile.ModiconWordAddressed && area == IecMemoryArea.Memory
                    ? "M_BIT"
                    : area.ToString();
                parsed = new ParsedIecAddress(trimmed, area, IecAddressSize.Bit, bank, startBit, startBit + 1, (int)idx2);
                return true;
            }
            else
            {
                // Flat bit (%M1001 or %MX100)
                string bank = profile == IecAddressingProfile.ModiconWordAddressed && area == IecMemoryArea.Memory
                    ? "M_BIT"
                    : area.ToString();
                parsed = new ParsedIecAddress(trimmed, area, IecAddressSize.Bit, bank, idx1, idx1 + 1, null);
                return true;
            }
        }

        if (hasIdx2)
            return false; // %MB/%MD/%ML with dot suffix is invalid

        if (profile == IecAddressingProfile.ModiconWordAddressed && area == IecMemoryArea.Memory)
        {
            return sizeLetter switch
            {
                "B" => CreateOk(trimmed, area, IecAddressSize.Byte, "MW", idx1 * 8, 8, out parsed),
                "W" => CreateOk(trimmed, area, IecAddressSize.Word, "MW", idx1 * 16, 16, out parsed),
                // In Modicon M340/M580, %MD100 and %MF100 occupy words %MW100 and %MW101 (word-stepped!)
                "D" or "F" => CreateOk(trimmed, area, IecAddressSize.DoubleWord, "MW", idx1 * 16, 32, out parsed),
                "L" => CreateOk(trimmed, area, IecAddressSize.LongWord, "MW", idx1 * 16, 64, out parsed),
                _ => false
            };
        }

        // Standard IEC / CODESYS byte-oriented alignment:
        // %MBn -> byte n (8 bits)
        // %MWn -> bytes 2*n .. 2*n+1 (16 bits)
        // %MDn -> bytes 4*n .. 4*n+3 (32 bits)
        // %MLn -> bytes 8*n .. 8*n+7 (64 bits)
        string areaBank = area.ToString();
        return sizeLetter switch
        {
            "B" => CreateOk(trimmed, area, IecAddressSize.Byte, areaBank, idx1 * 8, 8, out parsed),
            "W" => CreateOk(trimmed, area, IecAddressSize.Word, areaBank, idx1 * 16, 16, out parsed),
            "D" or "F" => CreateOk(trimmed, area, IecAddressSize.DoubleWord, areaBank, idx1 * 32, 32, out parsed),
            "L" => CreateOk(trimmed, area, IecAddressSize.LongWord, areaBank, idx1 * 64, 64, out parsed),
            _ => false
        };
    }

    private static bool CreateOk(
        string raw,
        IecMemoryArea area,
        IecAddressSize size,
        string bank,
        long startBit,
        long bitWidth,
        out ParsedIecAddress parsed)
    {
        parsed = new ParsedIecAddress(raw, area, size, bank, startBit, startBit + bitWidth, null);
        return true;
    }
}
