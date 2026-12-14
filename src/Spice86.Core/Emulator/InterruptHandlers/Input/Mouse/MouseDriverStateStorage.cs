namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;

using Spice86.Core.Emulator.Devices.Input.Mouse;
using Spice86.Core.Emulator.Memory.ReaderWriter;
using Spice86.Core.Emulator.ReverseEngineer.DataStructure;

/// <summary>
/// The mouse driver state buffer that INT 33h functions 0x16 and 0x17 save and restore.
/// The buffer lives in host memory, not in emulated memory.
/// </summary>
/// <param name="driver">The mouse driver whose state is captured and restored.</param>
/// <param name="device">The mouse device whose state is captured and restored.</param>
public sealed class MouseDriverStateStorage(IMouseDriver driver, IMouseDevice device)
    : MemoryBasedDataStructure(new ByteArrayReaderWriter(new byte[Size]), 0) {

    /// <summary>
    /// The size, in bytes, of the driver state buffer.
    /// </summary>
    public const ushort Size = 6 * (sizeof(int) + 2 * sizeof(double)) +
        6 * sizeof(int) + 3 * sizeof(ushort) + 6 * sizeof(double) + 3 * sizeof(int);

    /// <summary>
    /// Serializes the driver and device state into the host buffer.
    /// </summary>
    /// <returns>The host buffer holding the serialized state.</returns>
    public byte[] Capture() {
        MouseDriverState state = driver.CaptureState();
        MouseDeviceState mouse = device.CaptureState();
        using MemoryStream stream = new(((ByteArrayReaderWriter)ByteReaderWriter).Array);
        using BinaryWriter writer = new(stream);
        WriteCounters(writer, state.ButtonPresses);
        WriteCounters(writer, state.ButtonReleases);
        writer.Write(state.CursorHiddenCounter);
        writer.Write((ushort)state.UserCallback.TriggerMask);
        writer.Write(state.UserCallback.Segment);
        writer.Write(state.UserCallback.Offset);
        writer.Write(state.ScreenHeight);
        writer.Write(state.MinX);
        writer.Write(state.MaxX);
        writer.Write(state.MinY);
        writer.Write(state.MaxY);
        writer.Write(mouse.MouseXRelative);
        writer.Write(mouse.MouseYRelative);
        writer.Write(mouse.PreviousMouseXRelative);
        writer.Write(mouse.PreviousMouseYRelative);
        writer.Write(mouse.DeltaX);
        writer.Write(mouse.DeltaY);
        writer.Write(mouse.DoubleSpeedThreshold);
        writer.Write(mouse.HorizontalMickeysPerPixel);
        writer.Write(mouse.VerticalMickeysPerPixel);
        return ((ByteArrayReaderWriter)ByteReaderWriter).Array;
    }

    /// <summary>
    /// Restores the driver and device state from a buffer laid out like the host buffer.
    /// </summary>
    /// <param name="buffer">The buffer holding the serialized state.</param>
    public void Restore(byte[] buffer) {
        using MemoryStream stream = new(buffer, writable: false);
        using BinaryReader reader = new(stream);
        MouseDriverState current = driver.CaptureState();
        MouseDriverState state = current with {
            ButtonPresses = ReadCounters(reader),
            ButtonReleases = ReadCounters(reader),
            CursorHiddenCounter = reader.ReadInt32(),
            UserCallback = new MouseUserCallback((MouseEventMask)reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16()),
            ScreenHeight = reader.ReadInt32(),
            MinX = reader.ReadInt32(),
            MaxX = reader.ReadInt32(),
            MinY = reader.ReadInt32(),
            MaxY = reader.ReadInt32()
        };
        MouseDeviceState mouse = device.CaptureState() with {
            MouseXRelative = reader.ReadDouble(),
            MouseYRelative = reader.ReadDouble(),
            PreviousMouseXRelative = reader.ReadDouble(),
            PreviousMouseYRelative = reader.ReadDouble(),
            DeltaX = reader.ReadDouble(),
            DeltaY = reader.ReadDouble(),
            DoubleSpeedThreshold = reader.ReadInt32(),
            HorizontalMickeysPerPixel = reader.ReadInt32(),
            VerticalMickeysPerPixel = reader.ReadInt32()
        };
        device.RestoreState(mouse);
        driver.RestoreState(state);
    }

    private static void WriteCounters(BinaryWriter writer, MouseButtonCountersState counters) {
        WriteCounter(writer, counters.Left);
        WriteCounter(writer, counters.Right);
        WriteCounter(writer, counters.Middle);
    }

    private static void WriteCounter(BinaryWriter writer, MouseButtonCounterState counter) {
        writer.Write(counter.Count);
        writer.Write(counter.LastX);
        writer.Write(counter.LastY);
    }

    private static MouseButtonCountersState ReadCounters(BinaryReader reader) =>
        new(ReadCounter(reader), ReadCounter(reader), ReadCounter(reader));

    private static MouseButtonCounterState ReadCounter(BinaryReader reader) =>
        new(reader.ReadInt32(), reader.ReadDouble(), reader.ReadDouble());
}
