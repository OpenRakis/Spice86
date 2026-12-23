namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;

using System.Text.RegularExpressions;

/// <summary>
/// Single source of truth for the names the C# generator bakes into its output: the generated namespace,
/// the supplier class, the override class, and the dump file name. Centralized so the emitter, the dumper,
/// and the state-dump file naming cannot drift out of sync.
/// </summary>
internal static partial class GeneratedOverrideNames {
    public const string GeneratedNamespace = "Spice86.Generated";
    public const string SupplierClassName = "CfgGeneratedOverrideSupplier";
    public const string OverrideClassName = "CfgGeneratedOverrides";

    /// <summary>The dump file (without directory) holding the fields and constructor of the override class.</summary>
    public const string DumpFileSuffix = OverrideClassName + ".cs";

    /// <summary>The file (without directory) holding the generated override supplier class.</summary>
    public const string SupplierFileName = SupplierClassName + ".cs";

    /// <summary>Whether <paramref name="fileName"/> is a source file name the generator uses: an
    /// override file, or a globals or tables class of a segment register or of a known segment.</summary>
    public static bool IsGeneratedSourceFile(string fileName) =>
        IsOverrideSourceFile(fileName) || DataClassFileName().IsMatch(fileName);

    /// <summary>Whether <paramref name="fileName"/> is a name the generator uses for the supplier or
    /// for a part of the override class.</summary>
    public static bool IsOverrideSourceFile(string fileName) =>
        fileName == SupplierFileName || OverridePartFileName().IsMatch(fileName);

    [GeneratedRegex("^" + OverrideClassName
        + @"(\.[0-9A-F]{4}(\.[0-9]+)?|\.Support\.(Wiring|Guards|Stubs(\.[0-9]+)?))?\.cs$")]
    private static partial Regex OverridePartFileName();

    [GeneratedRegex(@"^([C-G]s|Image(Minus)?[0-9A-F]{4}|Segment[0-9A-F]{4})(Globals|Tables)\.cs$")]
    private static partial Regex DataClassFileName();

    /// <summary>The support file (without directory) holding the class declaration, segment
    /// fields, entry delegates and constructor registrations of the override class.</summary>
    public const string SupportWiringFileName = OverrideClassName + ".Support.Wiring.cs";

    /// <summary>The support file (without directory) holding the <c>Signature_*</c> and
    /// <c>SpeculativeRun_*</c> guard arrays of the override class.</summary>
    public const string SupportGuardsFileName = OverrideClassName + ".Support.Guards.cs";

    /// <summary>The file (without directory) holding every support method - routines the
    /// emulator wrote itself, ordered by address and split on the line limit.</summary>
    public static string SupportStubsFileName(int part, int partCount) {
        if (partCount == 1) {
            return OverrideClassName + ".Support.Stubs.cs";
        }
        return $"{OverrideClassName}.Support.Stubs.{part}.cs";
    }

    /// <summary>The instance field holding the <c>Func&lt;int, Action&gt;</c> a single-entry
    /// delegate is converted to once in the generated constructor, so every site (registrations,
    /// call helpers, jump dispatch) shares the same delegate identity.</summary>
    public static string EntryFieldNameOf(string delegateName) => delegateName + "Entry";

    /// <summary>The cached delegate of a secondary entry in a multi-entry method.</summary>
    public static string EntryFieldNameOf(string methodName, int loadOffset) => $"{methodName}Entry_{loadOffset:X4}";
}
