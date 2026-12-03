namespace Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;

using Spice86.Core.Emulator.Devices.Input.Mouse;

internal sealed class MouseDriverStateStorage(IMouseDriver driver, IMouseDevice device) {
    internal const ushort Size = 6 * (sizeof(int) + 2 * sizeof(double)) +
        6 * sizeof(int) + 3 * sizeof(ushort) + 4 * sizeof(double) + 3 * sizeof(int);

    internal byte[] Capture() {
        MouseDriverState state = driver.CaptureState();
        MouseDeviceState mouse = device.CaptureState();
        byte[] buffer = new byte[Size];
        using MemoryStream stream = new(buffer);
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
        writer.Write(mouse.DeltaX);
        writer.Write(mouse.DeltaY);
        writer.Write(mouse.DoubleSpeedThreshold);
        writer.Write(mouse.HorizontalMickeysPerPixel);
        writer.Write(mouse.VerticalMickeysPerPixel);
        return buffer;
    }

    internal void Restore(byte[] buffer) {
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
        double mouseXRelative = reader.ReadDouble();
        double mouseYRelative = reader.ReadDouble();
        MouseDeviceState mouse = device.CaptureState() with {
            MouseXRelative = mouseXRelative,
            MouseYRelative = mouseYRelative,
            PreviousMouseXRelative = mouseXRelative,
            PreviousMouseYRelative = mouseYRelative,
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
