namespace Spice86.Core.Emulator.Function;

using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Utils;

/// <summary>
/// Centralizes all the known information about a machine code function.
/// </summary>
public record FunctionInformation : IComparable<FunctionInformation> {
    private readonly SegmentedAddress _address;

    /// <summary>
    /// Gets the C# override of the machine code.
    /// </summary>
    public Func<int, Action>? FunctionOverride { get; }

    /// <summary>
    /// Gets a value indicating whether this override owns the complete control flow of its code, so a
    /// control transfer of its action must land on another override or end the call at its expected return
    /// address, where the caller continues; it must never hand control to the interpreter anywhere else.
    /// Registration sets it from the registering helper's <c>ObservedTransfersOnly</c>. Hand-written
    /// overrides keep it false: after their action, the interpreter continues at whatever CS:IP it left.
    /// </summary>
    public bool ForbidsInterpreterFallback { get; init; }

    /// <summary>
    /// Initializes a new instance.
    /// </summary>
    /// <param name="address">The address of the function in memory.</param>
    /// <param name="name">The name of the function.</param>
    public FunctionInformation(SegmentedAddress address, string name) : this(address, name, null) {
    }

    /// <summary>
    /// Initializes a new instance.
    /// </summary>
    /// <param name="address">The address of the function in memory.</param>
    /// <param name="name">The name of the function.</param>
    /// <param name="functionOverride">The C# function override of machine code.</param>
    public FunctionInformation(SegmentedAddress address, string name, Func<int, Action>? functionOverride) {
        _address = address;
        Name = name;
        FunctionOverride = functionOverride;
    }

    /// <summary>
    /// Gets or creates the dictionary of returns for the function.
    /// </summary>
    public Dictionary<FunctionReturn, HashSet<SegmentedAddress>> Returns {
        get {
            field ??= new();
            return field;
        }
    }

    /// <summary>
    /// Gets or creates the dictionary of unaligned returns for the function.
    /// </summary>
    public Dictionary<FunctionReturn, HashSet<SegmentedAddress>> UnalignedReturns {
        get {
            field ??= new();
            return field;
        }
    }

    
    /// <summary>
    /// Adds the specified function return and target to the <see cref="Returns"/> dictionary property.
    /// </summary>
    /// <param name="functionReturn">The function return to add to the Returns dictionary.</param>
    /// <param name="target">The target address to add to the Returns dictionary.</param>
    public void AddReturn(FunctionReturn functionReturn, SegmentedAddress? target) {
        AddReturn(Returns, functionReturn, target);
    }

    /// <summary>
    /// Adds the specified function return and target to the <see cref="UnalignedReturns"/> dictionary property.
    /// </summary>
    /// <param name="functionReturn">The function return to add to the UnalignedReturns dictionary.</param>
    /// <param name="target">The target address to add to the UnalignedReturns dictionary.</param>
    public void AddUnalignedReturn(FunctionReturn functionReturn, SegmentedAddress? target) {
        AddReturn(UnalignedReturns, functionReturn, target);
    }

    /// <inheritdoc />
    public int CompareTo(FunctionInformation? other) {
        return Address.CompareTo(other?.Address);
    }

    /// <summary>
    /// Adds the caller to the <see cref="Callers"/> if not null, and increments <see cref="CalledCount"/>
    /// </summary>
    /// <param name="caller">The caller to the function</param>
    public void Enter(FunctionInformation? caller) {
        if (caller != null) {
            Callers.Add(caller);
        }

        CalledCount++;
    }

    /// <summary>
    /// The <see cref="SegmentedAddress"/> of the function in memory.
    /// </summary>
    public SegmentedAddress Address => _address;

    /// <summary>
    /// The number of times the function was called. <br/>
    /// <remarks>
    /// Incremented each time <see cref="Enter"/> is invoked.
    /// </remarks>
    /// </summary>
    public int CalledCount { get; private set; }

    /// <summary>
    /// Contains all the callers to the function, registered by <see cref="Enter"/>
    /// </summary>
    public ISet<FunctionInformation> Callers {
        get {
            field ??= new HashSet<FunctionInformation>();
            return field;
        }
    }

    /// <summary>
    /// Returns the hash code of the function's <see cref="Address"/>
    /// </summary>
    /// <returns>The hash code of the function's <see cref="Address"/></returns>
    public override int GetHashCode() {
        return _address.GetHashCode();
    }

    /// <summary>
    /// The name of the function.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets whether the machine code was overriden by C# code.
    /// </summary>
    public bool HasOverride => FunctionOverride != null;

    /// <inheritdoc />
    public override string ToString() {
        return $"{Name}_{ConvertUtils.ToCSharpStringWithPhysical(_address)}";
    }

    private static void AddReturn(Dictionary<FunctionReturn, HashSet<SegmentedAddress>> returnsMap, FunctionReturn functionReturn, SegmentedAddress? target) {
        if (target == null) {
            return;
        }
        returnsMap.TryGetValue(functionReturn, out HashSet<SegmentedAddress>? addresses);
        if (addresses == null) {
            addresses = new HashSet<SegmentedAddress>();
            returnsMap.Add(functionReturn, addresses);
        }
        addresses.Add(target.Value);
    }
}