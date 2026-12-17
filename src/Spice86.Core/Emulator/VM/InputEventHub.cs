namespace Spice86.Core.Emulator.VM;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Core.Emulator.VM.Input.Events;
using Spice86.Core.Emulator.VM.Input.Recording;
using Spice86.Shared.Emulator.Keyboard;
using Spice86.Shared.Emulator.Mouse;
using Spice86.Shared.Interfaces;

using System;
using System.Collections.Concurrent;

/// <summary>
/// Represents a queue for handling and processing host input events. <br/>
/// Used by the emulation loop thread to avoid the UI thread modifying emulator input state directly
/// while the emulation thread is running.
/// </summary>
/// <remarks>This class wraps implementations of <see cref="IGuiKeyboardEvents"/> and <see cref="IGuiMouseEvents"/>
/// to capture and queue their events as <see cref="IInputEvent"/> items, then applies them on the emulation
/// thread via <see cref="ProcessAllPendingInputEvents"/>.</remarks>
public class InputEventHub : IKeyboardInputEvents, IGuiMouseEvents, ITimeMultiplier {
    private sealed record EmulationAction(Action Run) : IInputEvent;

    // A thread-safe queue shared by UI producers and the emulation thread.
    private readonly ConcurrentQueue<IInputEvent> _eventQueue = new();
    private readonly IEmulatedClock _clock;
    private readonly State _state;
    private readonly InputRecording _recording;
    private readonly InputReplay _replay;
    private readonly IGuiMouseEvents? _mouseEvents;
    private readonly IGuiKeyboardEvents? _keyboardEvents;

    /// <inheritdoc/>
    public event EventHandler<KeyboardEventArgs>? KeyUp;

    /// <inheritdoc/>
    public event EventHandler<KeyboardEventArgs>? KeyDown;

    /// <inheritdoc/>
    public event EventHandler? AllKeysReleased;

    /// <inheritdoc/>
    public event EventHandler<MouseMoveEventArgs>? MouseMoved;

    /// <inheritdoc/>
    public event EventHandler<MouseButtonEventArgs>? MouseButtonDown;

    /// <inheritdoc/>
    public event EventHandler<MouseButtonEventArgs>? MouseButtonUp;

    /// <summary>
    /// Initializes a new instance of the <see cref="InputEventHub"/> class.
    /// </summary>
    public InputEventHub(IEmulatedClock clock, State state, InputRecording recording, InputReplay replay,
        IGuiKeyboardEvents? keyboardEvents = null, IGuiMouseEvents? mouseEvents = null) {
        _clock = clock;
        _state = state;
        _recording = recording;
        _replay = replay;
        if (keyboardEvents is not null) {
            _keyboardEvents = keyboardEvents;
            _keyboardEvents.KeyDown += OnKeyDown;
            _keyboardEvents.KeyUp += OnKeyUp;
        }
        if (mouseEvents is not null) {
            _mouseEvents = mouseEvents;
            _mouseEvents.MouseMoved += OnMouseMoved;
            _mouseEvents.MouseButtonDown += OnMouseButtonDown;
            _mouseEvents.MouseButtonUp += OnMouseButtonUp;
        }
    }

    private void Enqueue(IInputEvent inputEvent) {
        if (!_replay.IsReplaying) {
            _eventQueue.Enqueue(inputEvent);
        }
    }

    // Host cleanup is not guest input: it must not be recorded or suppressed during replay.
    internal void PostToEmulationThread(Action action) => _eventQueue.Enqueue(new EmulationAction(action));

    /// <summary>
    /// Thread-safe request to release every key the keyboard device still believes is down, emitting a
    /// proper BREAK frame for each one. Call this when the host's key state can no longer be trusted
    /// (for example, when the window lost activation or emulation paused), so the guest does not keep a
    /// modifier latched. The release is enqueued and runs on the emulator thread with the rest of the input.
    /// </summary>
    public void ReleaseAllKeys() => Enqueue(new ReleaseAllKeysInput());

    /// <summary>
    /// Thread-safe request to change the emulated clock time multiplier on the emulation thread.
    /// </summary>
    public void SetTimeMultiplier(double value) => Enqueue(new TimeMultiplierInput(value));

    /// <summary>
    /// Enqueues a keyboard event to be fired on the emulator thread, following
    /// the same path as UI keyboard events.
    /// </summary>
    public void PostKeyboardEvent(KeyboardEventArgs e) => Enqueue(e);

    /// <summary>
    /// Enqueues a mouse move event to be fired on the emulator thread, following the same
    /// path as UI pointer events. Coordinates are normalized (0.0-1.0 relative to the screen).
    /// </summary>
    public void PostMouseMoveEvent(MouseMoveEventArgs e) => Enqueue(e);

    /// <summary>
    /// Enqueues a mouse button event to be fired on the emulator thread, following the same
    /// path as UI pointer events.
    /// </summary>
    public void PostMouseButtonEvent(MouseButtonEventArgs e) => Enqueue(e);

    private void OnMouseMoved(object? sender, MouseMoveEventArgs e) => Enqueue(e);

    private void OnMouseButtonUp(object? sender, MouseButtonEventArgs e) => Enqueue(e);

    private void OnMouseButtonDown(object? sender, MouseButtonEventArgs e) => Enqueue(e);

    private void OnKeyUp(object? sender, KeyboardEventArgs e) => Enqueue(e);

    private void OnKeyDown(object? sender, KeyboardEventArgs e) => Enqueue(e);

    internal void ProcessAllPendingInputEvents() {
        while (_eventQueue.TryDequeue(out IInputEvent? inputEvent)) {
            if (inputEvent is EmulationAction action) {
                action.Run();
                continue;
            }
            ApplyAndRecord(inputEvent);
        }
    }

    internal void ApplyAndRecord(IInputEvent inputEvent) {
        long cycle = _state.Cycles;
        double timeMs = _clock.ElapsedTimeMs;
        Apply(inputEvent);
        _recording.Add(new RecordedInputEvent(cycle, timeMs, inputEvent));
    }

    private void Apply(IInputEvent inputEvent) {
        switch (inputEvent) {
            case KeyboardEventArgs { IsPressed: true } key:
                KeyDown?.Invoke(this, key);
                break;
            case KeyboardEventArgs { IsPressed: false } key:
                KeyUp?.Invoke(this, key);
                break;
            case MouseMoveEventArgs move:
                MouseMoved?.Invoke(this, move);
                break;
            case MouseButtonEventArgs { ButtonDown: true } button:
                MouseButtonDown?.Invoke(this, button);
                break;
            case MouseButtonEventArgs { ButtonDown: false } button:
                MouseButtonUp?.Invoke(this, button);
                break;
            case ReleaseAllKeysInput:
                AllKeysReleased?.Invoke(this, EventArgs.Empty);
                break;
            case TimeMultiplierInput multiplier:
                _clock.SetTimeMultiplier(multiplier.Multiplier);
                break;
        }
    }

    public double MouseX {
        get => _mouseEvents?.MouseX ?? 0;
        set { if (_mouseEvents is not null) { _mouseEvents.MouseX = value; } }
    }

    public double MouseY {
        get => _mouseEvents?.MouseY ?? 0;
        set { if (_mouseEvents is not null) { _mouseEvents.MouseY = value; } }
    }

    public void HideMouseCursor() => _mouseEvents?.HideMouseCursor();

    public void ShowMouseCursor() => _mouseEvents?.ShowMouseCursor();
}