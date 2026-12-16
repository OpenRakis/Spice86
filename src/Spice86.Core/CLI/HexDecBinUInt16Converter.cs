namespace Spice86.Core.CLI;

using System.ComponentModel;
using System.Globalization;

/// <summary>
/// Converts command line strings to <see cref="ushort"/>, accepting decimal, 0x-prefixed hexadecimal and 0b-prefixed binary.
/// </summary>
public class HexDecBinUInt16Converter : TypeConverter {
    /// <inheritdoc />
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) {
        return sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);
    }

    /// <inheritdoc />
    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value) {
        return value is string text ? CommandLineParser.ParseHexDecBinUInt16(text) : base.ConvertFrom(context, culture, value);
    }
}
