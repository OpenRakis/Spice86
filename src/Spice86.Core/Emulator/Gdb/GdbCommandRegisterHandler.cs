using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.Gdb;

using Spice86.Core.Emulator.CPU;
using Spice86.Shared.Interfaces;
using Spice86.Shared.Utils;

using System.Diagnostics;
using System.Text;

/// <summary>
/// Handles GDB commands related to reading and writing CPU registers.
/// </summary>
public class GdbCommandRegisterHandler {
    private const int RegisterCount = 16;
    private const int RegisterSize = 4;
    private const int HexDigitsPerRegister = 2 * RegisterSize;
    private const int ProgramCounterIndex = 8;
    private const int CodeSegmentIndex = 10;
    private static readonly uint HighestProgramCounter = MemoryUtils.ToPhysicalAddress(ushort.MaxValue, ushort.MaxValue);

    private readonly ILogger _loggerService;
    private readonly GdbFormatter _gdbFormatter = new();
    private readonly GdbIo _gdbIo;
    private readonly State _state;

    /// <summary>
    /// Initializes a new instance of the GdbCommandRegisterHandler class
    /// </summary>
    /// <param name="state">The CPU state.</param>
    /// <param name="gdbIo">The GdbIo object to use for communication with GDB.</param>
    /// <param name="loggerService">The logger implementation.</param>
    public GdbCommandRegisterHandler(State state, GdbIo gdbIo, ILogger loggerService) {
        _loggerService = loggerService;
        _state = state;
        _gdbIo = gdbIo;
    }

    /// <summary>
    /// Handles the GDB command to read all registers and returns their values as a response string.
    /// </summary>
    /// <returns>A string containing the response to the GDB command.</returns>
    public string ReadAllRegisters() {
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("Reading all registers");
        }
        StringBuilder response = new(2 * RegisterSize * RegisterCount);
        for (int i = 0; i < RegisterCount; i++) {
            string regValue = _gdbFormatter.FormatValueAsHex32(GetRegisterValue(i));
            response.Append(regValue);
        }

        return _gdbIo.GenerateResponse(response.ToString());
    }

    /// <summary>
    /// Reads the value of a register specified by the given command content in hex format.
    /// </summary>
    /// <param name="commandContent">The content of the command specifying the register index in hex format.</param>
    /// <returns>The hex representation of the value of the specified register.</returns>
    public string ReadRegister(string commandContent) {
        try {
            int index = ParseRegisterIndex(commandContent);
            if (_loggerService.IsEnabled(LogLevel.Trace)) {
                _loggerService.LogTrace("Reading register {RegisterIndex}", index);
            }
            return _gdbIo.GenerateResponse(_gdbFormatter.FormatValueAsHex32(GetRegisterValue(index)));
        } catch (Exception e) when (e is FormatException or OverflowException) {
            if (_loggerService.IsEnabled(LogLevel.Error)) {
                _loggerService.LogError(e, "Register read requested but could not understand the request {CommandContent}", commandContent);
            }
            return _gdbIo.GenerateUnsupportedResponse();
        }
    }

    /// <summary>
    /// Writes the values of all registers specified by the given command content in hex format.
    /// </summary>
    /// <param name="commandContent">The content of the command specifying the values of all registers in hex format.</param>
    /// <returns>OK, or an error when a register is missing or CS:IP cannot hold a value. An error changes no register.</returns>
    public string WriteAllRegisters(string commandContent) {
        try {
            if (commandContent.Length % 2 != 0 || commandContent.Length < RegisterCount * HexDigitsPerRegister) {
                return RefuseWrite(commandContent);
            }
            byte[] data = ConvertUtils.HexToByteArray(commandContent);
            if (!CanWrite(ProgramCounterIndex, ReadValue(data, ProgramCounterIndex))
                || !CanWrite(CodeSegmentIndex, ReadValue(data, CodeSegmentIndex))) {
                return RefuseWrite(commandContent);
            }
            // From the last register to the first: $pc must win over CS, which has a higher index.
            for (int i = RegisterCount - 1; i >= 0; i--) {
                SetRegisterValue(i, ReadValue(data, i));
            }

            return _gdbIo.GenerateResponse("OK");
        } catch (FormatException nfe) {
            if (_loggerService.IsEnabled(LogLevel.Error)) {
                _loggerService.LogError(nfe, "Register write requested but could not understand the request {CommandContent}", commandContent);
            }
            return _gdbIo.GenerateUnsupportedResponse();
        }
    }

    /// <summary>
    /// Handles the GDB command to write a value to a specific register.
    /// </summary>
    /// <param name="commandContent">The content of the GDB command containing the register index and value to be written.</param>
    /// <returns>OK, or an error when the command is malformed or CS:IP cannot hold the value. An error changes no register.</returns>
    public string WriteRegister(string commandContent) {
        string[] split = commandContent.Split("=");
        if (split.Length != 2 || split[1].Length != HexDigitsPerRegister) {
            return RefuseWrite(commandContent);
        }
        try {
            int registerIndex = ParseRegisterIndex(split[0]);
            uint registerValue = ConvertUtils.Swap32(ConvertUtils.ParseHex32(split[1]));
            if (!CanWrite(registerIndex, registerValue)) {
                return RefuseWrite(commandContent);
            }
            SetRegisterValue(registerIndex, registerValue);
            return _gdbIo.GenerateResponse("OK");
        } catch (Exception e) when (e is FormatException or OverflowException) {
            return RefuseWrite(commandContent);
        }
    }

    private string RefuseWrite(string commandContent) {
        if (_loggerService.IsEnabled(LogLevel.Error)) {
            _loggerService.LogError("Refused a register write that is malformed or that CS:IP cannot hold: {CommandContent}", commandContent);
        }
        return _gdbIo.GenerateResponse("E01");
    }

    private static uint ReadValue(byte[] data, int regIndex) =>
        ConvertUtils.Swap32(ConvertUtils.BytesToInt32(data, regIndex * RegisterSize));

    /// <summary>
    /// Every unknown register gets the same index, which reads as 0 and ignores writes.
    /// </summary>
    private static int ParseRegisterIndex(string index) =>
        (int)Math.Min(ConvertUtils.ParseHex32(index), RegisterCount);

    /// <summary>
    /// A truncated $pc or $cs would make the CPU resume at another address than the client asked for.
    /// </summary>
    private static bool CanWrite(int regIndex, uint value) => regIndex switch {
        ProgramCounterIndex => value <= HighestProgramCounter,
        CodeSegmentIndex => value <= ushort.MaxValue,
        _ => true
    };

    private uint GetRegisterValue(int regIndex) {
        if (regIndex < 8) {
            return _state.GeneralRegisters.UInt16[regIndex];
        }

        if (regIndex == ProgramCounterIndex) {
            uint value = _state.IpPhysicalAddress;
            Debug.WriteLine($"{value:X}");
            return value;
        }

        if (regIndex == 9) {
            return _state.Flags.FlagRegister;
        }

        if (regIndex < 16) {
            return _state.SegmentRegisters.UInt16[GetSegmentRegisterIndex(regIndex)];
        }

        return 0;
    }

    private int GetSegmentRegisterIndex(int gdbRegisterIndex) {
        int registerIndex = gdbRegisterIndex - 10;
        if (registerIndex < 3) {
            return registerIndex + 1;
        }

        if (registerIndex == 3) {
            return 0;
        }

        return registerIndex;
    }

    private void SetRegisterValue(int regIndex, uint value) {
        if (regIndex < 8) {
            _state.GeneralRegisters.UInt16[regIndex] = (ushort)value;
        } else if (regIndex == ProgramCounterIndex) {
            SetInstructionPointer(value);
        } else if (regIndex == 9) {
            _state.Flags.FlagRegister = (ushort)value;
        } else if (regIndex == CodeSegmentIndex) {
            SetCodeSegment((ushort)value);
        } else if (regIndex < 16) {
            _state.SegmentRegisters.UInt16[GetSegmentRegisterIndex(regIndex)] = (ushort)value;
        }
    }

    /// <summary>
    /// GDB sees $pc and $cs as two registers, so $pc keeps its value when the new segment can reach it. A client can
    /// then write them in any order.
    /// </summary>
    private void SetCodeSegment(ushort segment) {
        uint programCounter = _state.IpPhysicalAddress;
        _state.CS = segment;
        if (IsInCodeSegment(programCounter)) {
            SetInstructionPointer(programCounter);
        }
    }

    /// <summary>
    /// GDB sees CS:IP as one physical address. CS changes only when the address is outside its segment.
    /// </summary>
    private void SetInstructionPointer(uint physicalAddress) {
        if (!IsInCodeSegment(physicalAddress)) {
            _state.CS = (ushort)Math.Min(physicalAddress >> 4, ushort.MaxValue);
        }
        _state.IP = (ushort)(physicalAddress - MemoryUtils.ToPhysicalAddress(_state.CS, 0));
    }

    private bool IsInCodeSegment(uint physicalAddress) =>
        physicalAddress >= MemoryUtils.ToPhysicalAddress(_state.CS, 0)
        && physicalAddress <= MemoryUtils.ToPhysicalAddress(_state.CS, ushort.MaxValue);
}
