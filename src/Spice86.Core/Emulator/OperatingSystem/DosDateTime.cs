namespace Spice86.Core.Emulator.OperatingSystem;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.VM.Clock;

/// <summary>
/// The one DOS date and time model: reads and sets the date and time of the emulated clock,
/// shared by the INT 21h services (functions 2Ah to 2Dh) and the batch DATE and TIME commands,
/// so both always agree.
/// </summary>
public class DosDateTime {
    private readonly IEmulatedClock _emulatedClock;
    private readonly ILogger _loggerService;

    /// <summary>
    /// Initializes a new instance.
    /// </summary>
    /// <param name="emulatedClock">The emulated clock the DOS date and time come from.</param>
    /// <param name="loggerService">The logger service implementation.</param>
    public DosDateTime(IEmulatedClock emulatedClock, ILogger loggerService) {
        _emulatedClock = emulatedClock;
        _loggerService = loggerService;
    }

    /// <summary>
    /// Gets the current DOS date and time.
    /// </summary>
    public DateTimeOffset CurrentDateTime => _emulatedClock.CurrentDateTime;

    /// <summary>Returns the DOS date (day of week, year, month, day) from the emulated clock;
    /// AH stays <paramref name="previousAh"/>.</summary>
    public (ushort ax, ushort year, ushort monthDay) ReadDate(byte previousAh) {
        DateTimeOffset now = _emulatedClock.CurrentDateTime;
        int dosDayOfWeek = (int)now.DayOfWeek;

        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("GET DOS DATE from the emulated clock: {Year}-{Month:D2}-{Day:D2} (day of week: {DayOfWeek})",
                now.Year, now.Month, now.Day, dosDayOfWeek);
        }
        return ((ushort)((previousAh << 8) | (byte)dosDayOfWeek), (ushort)now.Year,
            (ushort)((now.Month << 8) | now.Day));
    }

    /// <summary>Returns the DOS time (hour, minute, second, hundredths) from the emulated clock.</summary>
    public (ushort hourMinute, ushort secondHundredths) ReadTime() {
        DateTimeOffset now = _emulatedClock.CurrentDateTime;
        byte hour = (byte)now.Hour;
        byte minute = (byte)now.Minute;
        byte second = (byte)now.Second;
        byte hundredths = (byte)(now.Millisecond / 10);

        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("GET DOS TIME from the emulated clock: {Hour:D2}:{Minute:D2}:{Second:D2}.{Hundredths:D2}",
                hour, minute, second, hundredths);
        }
        return ((ushort)((hour << 8) | minute), (ushort)((second << 8) | hundredths));
    }

    /// <summary>Sets the DOS date to <paramref name="year"/>-<paramref name="month"/>-<paramref name="day"/>,
    /// keeping the time of day; returns 0 on success or 0xFF on an invalid date.</summary>
    public byte SetDate(ushort year, byte month, byte day) {
        bool valid = year is >= 1980 and <= 2099 && month is >= 1 and <= 12 &&
                     day >= 1 && day <= DateTime.DaysInMonth(year, month);

        if (!valid) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning("SET DOS DATE called with invalid date: {Year}-{Month:D2}-{Day:D2}",
                    year, month, day);
            }
            return 0xFF;
        }

        DateTimeOffset now = _emulatedClock.CurrentDateTime;
        DateTimeOffset newValue = new(year, month, day,
            now.Hour, now.Minute, now.Second, now.Millisecond, now.Offset);
        _emulatedClock.SetCurrentDateTime(newValue);

        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("SET DOS DATE: {Year}-{Month:D2}-{Day:D2}",
                year, month, day);
        }
        return 0;
    }

    /// <summary>Sets the DOS time to <paramref name="hour"/>:<paramref name="minutes"/>:
    /// <paramref name="seconds"/>.<paramref name="hundredths"/>, keeping the date;
    /// returns 0 on success or 0xFF on an invalid time.</summary>
    public byte SetTime(byte hour, byte minutes, byte seconds, byte hundredths) {
        bool valid = hour <= 23 &&
                     minutes <= 59 &&
                     seconds <= 59 &&
                     hundredths <= 99;

        if (!valid) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning("SET DOS TIME called with invalid time: {Hour:D2}:{Minutes:D2}:{Seconds:D2}.{Hundredths:D2}",
                    hour, minutes, seconds, hundredths);
            }
            return 0xFF;
        }

        DateTimeOffset now = _emulatedClock.CurrentDateTime;
        DateTimeOffset newValue = new(now.Year, now.Month, now.Day,
            hour, minutes, seconds, hundredths * 10, now.Offset);
        _emulatedClock.SetCurrentDateTime(newValue);

        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("SET DOS TIME: {Hour:D2}:{Minutes:D2}:{Seconds:D2}.{Hundredths:D2}",
                hour, minutes, seconds, hundredths);
        }
        return 0;
    }
}
