namespace Spice86.ViewModels.DataModels;

using AvaloniaHex.Document;

using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.VM;

/// <inheritdoc cref="IBinaryDocument" />
public sealed class DataMemoryDocument : IBinaryDocument {
    private readonly IMemory _memory;
    private readonly IPauseHandler _pauseHandler;
    private readonly uint _startAddress;
    private readonly uint _endAddress;

    public DataMemoryDocument(IMemory memory, IPauseHandler pauseHandler, uint startAddress, uint endAddress) {
        IsReadOnly = false;
        CanInsert = false;
        CanRemove = false;
        _startAddress = startAddress;
        _endAddress = endAddress;
        _memory = memory;
        _pauseHandler = pauseHandler;
        ValidRanges = new MemoryReadOnlyBitRangeUnion(0, _endAddress - _startAddress);
    }

    public event Action<Exception>? MemoryReadInvalidOperation;

    public ulong Length => _endAddress - _startAddress;
    public bool IsReadOnly { get; }
    public bool CanInsert { get; }
    public bool CanRemove { get; }
    public IReadOnlyBitRangeUnion ValidRanges { get; }

#pragma warning disable CS0067 // Binary document is write-through; UI listens to memory polling instead
    public event EventHandler<BinaryDocumentChange>? Changed;
#pragma warning restore CS0067

    public void InsertBytes(ulong offset, ReadOnlySpan<byte> buffer) {
        throw new NotSupportedException();
    }

    public void ReadBytes(ulong offset, Span<byte> buffer) {
        if (buffer.Length == 0) {
            return;
        }
        try {
            Span<byte> memRange = _memory.ReadRam((uint)buffer.Length, (uint)(_startAddress + offset));
            memRange.CopyTo(buffer);
        } catch (Exception e) when (e is ArgumentException or InvalidOperationException) {
            MemoryReadInvalidOperation?.Invoke(e);
        }
    }

    public void RemoveBytes(ulong offset, ulong length) {
        throw new NotSupportedException();
    }

    /// <summary>
    /// Writes to memory while the emulator is paused. The editor is disabled shortly after a resume, so an edit
    /// can still come in then: it is ignored.
    /// </summary>
    public void WriteBytes(ulong address, ReadOnlySpan<byte> buffer) {
        byte[] bytes = buffer.ToArray();
        _pauseHandler.TryRunWhilePaused(() => _memory.WriteRam(bytes, (uint)address));
    }

    /// <summary>
    /// Does nothing
    /// </summary>
    public void Flush() {
        //NOP
    }

    /// <summary>
    /// Does nothing
    /// </summary>
    public void Dispose() {
        //NOP
    }
}