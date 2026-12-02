namespace Spice86.Core.Emulator.VM;

using Spice86.Core.Emulator.VM.Clock;
using Spice86.Core.Emulator.VM.Input.Events;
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
/// to capture and queue their events as typed <see cref="InputEvent"/> records, then applies them on the emulation
/// thread via <see cref="ProcessAllPendingInputEvents"/>.</remarks>
public class InputEventHub : IKeyboardInputEvents, IGuiMouseEvents, ITimeMultiplier {
    // A thread-safe queue shared by UI producers and the emulation thread.
    private readonly ConcurrentQueue<InputEvent> _eventQueue = new();
    private readonly IEmulatedClock _clock;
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
    public InputEventHub(IEmulatedClock clock, IGuiKeyboardEvents? keyboardEvents = null,
        IGuiMouseEvents? mouseEvents = null) {
        _clock = clock;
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

    private void Enqueue(InputEvent inputEvent) {
        _eventQueue.Enqueue(inputEvent);
    }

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
    public void PostKeyboardEvent(KeyboardEventArgs e) => Enqueue(new KeyboardInput(e));

    /// <summary>
    /// Enqueues a mouse move event to be fired on the emulator thread, following the same
    /// path as UI pointer events. Coordinates are normalized (0.0-1.0 relative to the screen).
    /// </summary>
    public void PostMouseMoveEvent(MouseMoveEventArgs e) => Enqueue(new MouseMoveInput(e));

    /// <summary>
    /// Enqueues a mouse button event to be fired on the emulator thread, following the same
    /// path as UI pointer events.
    /// </summary>
    public void PostMouseButtonEvent(MouseButtonEventArgs e) => Enqueue(new MouseButtonInput(e));

    private void OnMouseMoved(object? sender, MouseMoveEventArgs e) => Enqueue(new MouseMoveInput(e));

    private void OnMouseButtonUp(object? sender, MouseButtonEventArgs e) => Enqueue(new MouseButtonInput(e));

    private void OnMouseButtonDown(object? sender, MouseButtonEventArgs e) => Enqueue(new MouseButtonInput(e));

    private void OnKeyUp(object? sender, KeyboardEventArgs e) => Enqueue(new KeyboardInput(e));

    private void OnKeyDown(object? sender, KeyboardEventArgs e) => Enqueue(new KeyboardInput(e));

    internal void ProcessAllPendingInputEvents() {
        while (_eventQueue.TryDequeue(out InputEvent? inputEvent)) {
            Apply(inputEvent);
        }
    }

    private void Apply(InputEvent inputEvent) {
        switch (inputEvent) {
            case KeyboardInput { Args.IsPressed: true } key:
                KeyDown?.Invoke(this, key.Args);
                break;
            case KeyboardInput key:
                KeyUp?.Invoke(this, key.Args);
                break;
            case MouseMoveInput move:
                MouseMoved?.Invoke(this, move.Args);
                break;
            case MouseButtonInput { Args.ButtonDown: true } button:
                MouseButtonDown?.Invoke(this, button.Args);
                break;
            case MouseButtonInput button:
                MouseButtonUp?.Invoke(this, button.Args);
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