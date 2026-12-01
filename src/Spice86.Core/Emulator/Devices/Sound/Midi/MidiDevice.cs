namespace Spice86.Core.Emulator.Devices.Sound.Midi;

using System;

/// <summary>
/// The base class for all classes talking to an external MIDI device.
/// </summary>
public abstract class MidiDevice : IDisposable {
    private const byte StatusBit = 0x80;
    private const byte ProgramChange = 0xC0;
    private const byte PitchBend = 0xE0;
    private const byte SystemExclusive = 0xF0;
    private const byte TimeCodeQuarterFrame = 0xF1;
    private const byte SongPositionPointer = 0xF2;
    private const byte SongSelect = 0xF3;
    private const byte TuneRequest = 0xF6;
    private const byte EndOfExclusive = 0xF7;
    private const byte FirstRealTimeStatus = 0xF8;
    private const byte NoStatus = 0;
    private const int BitsPerByte = 8;

    private byte _status = NoStatus;
    private int _messageLength;
    private int _messagePosition;
    private uint _currentMessage;
    private byte[] _currentSysex = new byte[128];
    private int _sysexLength;

    /// <summary>
    /// Sends a byte to the MIDI device. A real-time byte is played at once and changes nothing else.
    /// After a channel message, data bytes without a status byte reuse its status (running status).
    /// A status byte other than a real-time byte ends a system exclusive message.
    /// </summary>
    /// <param name="value">The value to send.</param>
    public void SendByte(byte value) {
        if (value >= FirstRealTimeStatus) {
            PlayShortMessage(value);
            return;
        }

        bool isStatus = (value & StatusBit) != 0;
        if (_status == SystemExclusive) {
            if (!isStatus) {
                AppendToSysex(value);
                return;
            }
            EndSysex();
        }

        if (isStatus) {
            StartMessage(value);
        }

        if (_messageLength > 0) {
            AppendToMessage(value);
        }
    }

    private void StartMessage(byte status) {
        _status = status;
        _messageLength = GetMessageLength(status);
        _messagePosition = 0;
        _currentMessage = 0;
        if (status == SystemExclusive) {
            _sysexLength = 0;
            AppendToSysex(status);
        }
    }

    private void AppendToMessage(byte value) {
        _currentMessage |= (uint)value << (_messagePosition * BitsPerByte);
        _messagePosition++;
        if (_messagePosition < _messageLength) {
            return;
        }

        PlayShortMessage(_currentMessage);
        if (_status < SystemExclusive) {
            _currentMessage = _status;
            _messagePosition = 1;
        } else {
            _status = NoStatus;
            _messageLength = 0;
        }
    }

    private void AppendToSysex(byte value) {
        if (_sysexLength >= _currentSysex.Length) {
            Array.Resize(ref _currentSysex, _currentSysex.Length * 2);
        }
        _currentSysex[_sysexLength++] = value;
    }

    private void EndSysex() {
        AppendToSysex(EndOfExclusive);
        PlaySysex(_currentSysex.AsSpan(0, _sysexLength));
        _status = NoStatus;
    }

    /// <summary>
    /// The length of a message, status byte included, or 0 for a status that does not start a short message.
    /// </summary>
    private static int GetMessageLength(byte status) {
        return status switch {
            >= ProgramChange and < PitchBend => 2,
            < SystemExclusive => 3,
            SongPositionPointer => 3,
            TimeCodeQuarterFrame or SongSelect => 2,
            TuneRequest => 1,
            _ => 0
        };
    }

    /// <inheritdoc/>
    public void Dispose() {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Plays a short MIDI message.
    /// </summary>
    /// <param name="message">The message to play.</param>
    protected abstract void PlayShortMessage(uint message);

    
    /// <summary>
    /// Plays a SysEx MIDI message.
    /// </summary>
    /// <param name="data">The data to play.</param>
    protected abstract void PlaySysex(ReadOnlySpan<byte> data);

    /// <summary>
    /// Releases the unmanaged resources used by the MIDI device and optionally releases the managed resources.
    /// </summary>
    /// <param name="disposing">true to release both managed and unmanaged resources; false to release only unmanaged resources.</param>
    protected virtual void Dispose(bool disposing) {
    }
}