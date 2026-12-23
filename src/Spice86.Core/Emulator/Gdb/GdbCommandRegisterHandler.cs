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
            long index = ConvertUtils.ParseHex32(commandContent);
            if (_loggerService.IsEnabled(LogLevel.Trace)) {
                _loggerService.LogTrace("Reading register {RegisterIndex}", index);
            }
            return _gdbIo.GenerateResponse(_gdbFormatter.FormatValueAsHex32(GetRegisterValue((int)index)));
        } catch (FormatException nfe) {
            if (_loggerService.IsEnabled(LogLevel.Error)) {
                _loggerService.LogError(nfe, "Register read requested but could not understand the request {CommandContent}", commandContent);
            }
            return _gdbIo.GenerateUnsupportedResponse();
        }
    }

    /// <summary>
    /// Writes the values of all registers specified by the given command content in hex format.
    /// </summary>
    /// <param name="commandContent">The content of the command specifying the values of all registers in hex format.</param>
    /// <returns>OK, or an error when a register is missing. In that case no register changes.</returns>
    public string WriteAllRegisters(string commandContent) {
        try {
            byte[] data = ConvertUtils.HexToByteArray(commandContent);
            if (data.Length < RegisterCount * RegisterSize) {
                if (_loggerService.IsEnabled(LogLevel.Error)) {
                    _loggerService.LogError("Register write requested with {ByteCount} bytes, which is not all registers", data.Length);
                }
                return _gdbIo.GenerateResponse("E01");
            }
            // From the last register to the first: $pc must win over CS, which has a higher index.
            for (int i = RegisterCount - 1; i >= 0; i--) {
                uint value = ConvertUtils.Swap32(ConvertUtils.BytesToInt32(data, i * RegisterSize));
                SetRegisterValue(i, value);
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
    /// <returns>A string containing the response to the GDB command.</returns>
    public string WriteRegister(string commandContent) {
        string[] split = commandContent.Split("=");
        int registerIndex = (int)ConvertUtils.ParseHex32(split[0]);
        uint registerValue = ConvertUtils.Swap32(ConvertUtils.ParseHex32(split[1]));
        SetRegisterValue(registerIndex, registerValue);
        return _gdbIo.GenerateResponse("OK");
    }

    private uint GetRegisterValue(int regIndex) {
        if (regIndex < 8) {
            return _state.GeneralRegisters.UInt16[regIndex];
        }

        if (regIndex == 8) {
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
        } else if (regIndex == 8) {
            SetInstructionPointer(value);
        } else if (regIndex == 9) {
            _state.Flags.FlagRegister = (ushort)value;
        } else if (regIndex == 10) {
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
