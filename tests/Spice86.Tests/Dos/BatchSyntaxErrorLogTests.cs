namespace Spice86.Tests.Dos;

using FluentAssertions;

using Microsoft.Extensions.Logging;

using NSubstitute;

using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.InterruptHandlers.Mscdex;
using Spice86.Core.Emulator.OperatingSystem;
using Spice86.Core.Emulator.OperatingSystem.Batch;
using Spice86.Shared.Interfaces;
using Spice86.Tests.Utility;

using System;

using Xunit;

/// <summary>
/// A batch line with a syntax error runs nothing, like in COMMAND.COM. The log must name the line.
/// </summary>
public sealed class BatchSyntaxErrorLogTests : IDisposable {
    private sealed class WarningCapture : ILogger {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) {
            if (logLevel == LogLevel.Warning) {
                Messages.Add(formatter(state, exception));
            }
        }
    }

    private readonly TempFile _tempFile;
    private readonly WarningCapture _log = new();
    private readonly DosTestFixture _fixture;
    private readonly DosBatchExecutionEngine _engine;

    public BatchSyntaxErrorLogTests() {
        _tempFile = new TempFile("BatchSyntaxErrorLogTest");
        _fixture = new DosTestFixture(_tempFile.Path);
        IDriveActivityNotifier activityNotifier = Substitute.For<IDriveActivityNotifier>();
        _engine = new DosBatchExecutionEngine(_fixture.DosFileManager,
            _fixture.DriveManager,
            Substitute.For<IDriveStatusProvider>(),
            new Mscdex(_fixture.State, _fixture.Memory, _log, activityNotifier),
            Substitute.For<ISoundChannelCreator>(),
            activityNotifier,
            Substitute.For<IBatchDisplayCommandHandler>(),
            _fixture.ProcessManager,
            new DosDateTime(_fixture.EmulatedClock, _log),
            _fixture.EmulatedClock,
            _log);
    }

    public void Dispose() {
        _fixture.Dispose();
        _tempFile.Dispose();
    }

    [Theory]
    [InlineData("GAME.EXE >")]
    [InlineData("GAME.EXE > > OUT.TXT")]
    [InlineData("GAME.EXE |")]
    [InlineData("GAME.EXE | > OUT.TXT")]
    [InlineData("IF")]
    [InlineData("IF NOT")]
    [InlineData("IF A=A GAME.EXE")]
    [InlineData("IF A==")]
    [InlineData("IF A==A")]
    [InlineData("IF A==B")]
    [InlineData("IF ERRORLEVEL")]
    [InlineData("IF ERRORLEVEL 1")]
    [InlineData("IF EXIST")]
    [InlineData("IF A=A GAME.EXE > OUT.TXT")]
    [InlineData("if  a=a GAME.EXE >OUT.TXT")]
    [InlineData("for %c in (A) >>OUT.TXT game.exe")]
    [InlineData("FOR")]
    [InlineData("FOR C IN (A) DO GAME.EXE")]
    [InlineData("FOR % IN (A) DO GAME.EXE")]
    [InlineData("FOR %% IN (A) DO GAME.EXE")]
    [InlineData("FOR %C (A) DO GAME.EXE")]
    [InlineData("FOR %C IN A DO GAME.EXE")]
    [InlineData("FOR %C IN (A DO GAME.EXE")]
    [InlineData("FOR %C IN (A) GAME.EXE")]
    [InlineData("FOR %C IN (A) DO")]
    public void LineWithASyntaxErrorIsSkippedWithAWarning(string line) {
        bool launched = _engine.TryExecuteCommandLine(line, out _);

        launched.Should().BeFalse();
        _log.Messages.Should().ContainSingle().Which.Should().Contain("syntax error").And.Contain(line);
    }

    [Theory]
    [InlineData("> OUT.TXT", false)]
    [InlineData("", false)]
    [InlineData("GAME.EXE > OUT.TXT", true)]
    [InlineData("IF A==B GAME.EXE", false)]
    [InlineData("IF A==A GAME.EXE", true)]
    [InlineData("IF ERRORLEVEL 1 GAME.EXE", false)]
    [InlineData("IF EXIST NONE.TXT GAME.EXE", false)]
    [InlineData("IF NOT EXIST NONE.TXT", false)]
    [InlineData("FOR %C IN () DO GAME.EXE", false)]
    [InlineData("FOR %C IN (A) DO GAME.EXE", true)]
    public void ValidLineLogsNoWarning(string line, bool expectedLaunch) {
        bool launched = _engine.TryExecuteCommandLine(line, out _);

        launched.Should().Be(expectedLaunch);
        _log.Messages.Should().BeEmpty();
    }
}
