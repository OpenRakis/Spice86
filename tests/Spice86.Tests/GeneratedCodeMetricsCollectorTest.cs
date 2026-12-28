namespace Spice86.Tests;

using FluentAssertions;
using FluentAssertions.Execution;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model;
using Spice86.Core.Emulator.ReverseEngineer.FunctionPartitioning.Model;

using Spice86.Tests.AsmFixtures;

using System.Linq;

using Xunit;

public class GeneratedCodeMetricsCollectorTest {
    [Fact]
    public void CountsInvocationsOnEveryAluWidth() {
        // Arrange
        string body = """
            Alu8.Sub(AL, 1);
            AX = Alu16.Add(AX, 2);
            Alu32.UpdateFlags(EAX);
            Stack.Push16(AX);
            ((dynamic)Alu16).Add(AX, 3);
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.AluCalls.Should().Be(3);
    }

    [Fact]
    public void CountsStatusFlagReadsButNotAssignments() {
        // Arrange
        string body = """
            if (ZeroFlag) { }
            CarryFlag = true;
            CarryFlag = !CarryFlag;
            bool less = SignFlag != OverflowFlag;
            bool parity = State.ParityFlag;
            State.AuxiliaryFlag = AuxiliaryFlag;
            bool notCounted = InterruptFlag && DirectionFlag;
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.StatusFlagReads.Should().Be(6);
    }

    [Fact]
    public void CountsFlagParameterReadsButNotTheOnesACallPassesOn() {
        // Arrange: Typed reads its flag parameter in the condition and passes it on to Other.
        string members = """
            public ushort Typed(ushort word1, bool flag1) {
                CarryFlag = flag1;
                if (flag1) { word1++; }
                AX = NearCall(0xF000, 0x0010, () => Other(word1, flag1));
                return AX;
            }
            public ushort Other(ushort word1, bool flag1) => word1;
            public Action Typed_Asm() {
                AX = Typed(AX, CarryFlag);
                return NearRet();
            }
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMembers(members);

        // Assert
        metrics.StatusFlagReads.Should().Be(1);
    }

    [Fact]
    public void DoesNotCountTheFlagATailCallToAVoidMethodPassesOn() {
        // Arrange: the tail call of a void method prints as a statement, without return or lambda.
        string members = """
            public void Typed(bool flag1) {
                CarryFlag = flag1;
                Other(CarryFlag);
                return;
            }
            public void Other(bool flag1) {
                if (flag1) { AX = 1; }
            }
            public Action Other_Asm() {
                Other(CarryFlag);
                return NearRet();
            }
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMembers(members);

        // Assert
        metrics.StatusFlagReads.Should().Be(1);
    }

    [Fact]
    public void DoesNotCountReadsOfAnAssignedFlagParameter() {
        // Arrange: the parameter is assigned, so it is a register local with an entry value.
        string members = """
            public void Typed(ushort word1, bool flag1) {
                if (word1 != 0) { flag1 = false; }
                AL = (byte)(flag1 ? 1 : 0);
            }
            public Action Typed_Asm() {
                Typed(CX, CarryFlag);
                return NearRet();
            }
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMembers(members);

        // Assert
        metrics.StatusFlagReads.Should().Be(0);
    }

    [Fact]
    public void CountsStackPushAndPopCalls() {
        // Arrange
        string body = """
            Stack.Push16(AX);
            Stack.Pop16();
            Stack.Push32(EAX);
            Stack.Pop32();
            Stack.Peek16(0);
            Alu8.Sub(AL, 1);
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.StackCalls.Should().Be(4);
    }

    [Fact]
    public void CountsMergedStackCalls() {
        // Arrange
        string body = """
            Stack.Save(BX, CX);
            (CX, BX) = Stack.Restore2();
            Stack.Release(2);
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.StackCalls.Should().Be(3);
    }

    [Fact]
    public void CountsStatusFlagAssignmentsSeparatelyFromReads() {
        // Arrange
        string body = """
            CarryFlag = true;
            ZeroFlag = AX == 0;
            CarryFlag &= ZeroFlag;
            InterruptFlag = false;
            bool read = ParityFlag;
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.FlagAssignments.Should().Be(3);
        metrics.StatusFlagReads.Should().Be(2);
    }

    [Fact]
    public void CountsOnlyLocalDeclarationsDirectlyInTheMethodBody() {
        // Arrange
        string body = """
            ushort flagOperand_0001 = UInt8[DS, 0x0401];
            AX += flagOperand_0001;
            if (ZeroFlag) { ushort nested = 1; AX += nested; }
            while (true) { ushort alsoNested = 2; AX += alsoNested; }
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.MethodVariables.Should().Be(1);
    }

    [Fact]
    public void CountsCompoundAndTupleAssignments() {
        // Arrange
        string body = """
            DX += 1;
            CX -= 2;
            AX &= 0xFF;
            BX |= CX;
            DI ^= 3;
            SI <<= 4;
            DX >>= 1;
            AX /= 2;
            (BX, AX) = (AX, BX);
            AX = BX;
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.CompoundAssignments.Should().Be(7);
        metrics.TupleSwaps.Should().Be(1);
    }

    [Fact]
    public void CountsStructuredStatements() {
        // Arrange
        string body = """
            do { break; } while (CX != 0);
            while (CX != 0) { }
            if (ZeroFlag) { } else if (CarryFlag) { }
            switch (AX) { case 1: break; }
            while (true) { continue; }
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.DoLoops.Should().Be(1);
        metrics.WhileTrueLoops.Should().Be(1);
        metrics.IfStatements.Should().Be(2);
        metrics.BreakStatements.Should().Be(2);
        metrics.ContinueStatements.Should().Be(1);
    }

    [Fact]
    public void CountsRegisterAndLocalTrafficBySymbol() {
        // Arrange
        string body = """
            ushort value = AX;
            BX = value;
            CX += AX;
            DX++;
            (SI, DI) = (BX, CX);
            State.AX = State.DX;
            if (value != 0) {
                ushort nested = value;
                BX = nested;
            }
            """;

        // Act
        GeneratedCompilation compilation = CompileMethodBody(body);
        using MemoryStream stream = compilation.PeStream;
        GeneratedCodeMetrics metrics = GeneratedCodeMetricsCollector.Collect("test", compilation);

        // Assert
        using (new AssertionScope()) {
            metrics.RegisterReads.Should().Be(7);
            metrics.RegisterWrites.Should().Be(7);
            metrics.PlainRegisterAssignments.Should().Be(3);
            metrics.LocalVariables.Should().Be(2);
            metrics.LocalReads.Should().Be(4);
            metrics.LocalWrites.Should().Be(2);
            metrics.WriteBacks.Should().Be(2);
            metrics.Statements.Should().Be(9);
        }
    }

    [Theory]
    [InlineData("value", "nested")]
    [InlineData("unrelated", "other")]
    [InlineData("ax1", "bx99")]
    public void RenamingLocalsDoesNotChangeTrafficMetrics(string first, string second) {
        // Arrange
        string body = $$"""
            ushort {{first}} = AX;
            BX = {{first}};
            if ({{first}} != 0) {
                ushort {{second}} = {{first}};
                CX = (ushort){{second}};
            }
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        using (new AssertionScope()) {
            metrics.RegisterReads.Should().Be(1);
            metrics.RegisterWrites.Should().Be(2);
            metrics.PlainRegisterAssignments.Should().Be(2);
            metrics.LocalVariables.Should().Be(2);
            metrics.LocalReads.Should().Be(4);
            metrics.LocalWrites.Should().Be(2);
            metrics.WriteBacks.Should().Be(2);
            metrics.Statements.Should().Be(5);
        }
    }

    [Fact]
    public void LocalNamedAxIsNotACpuRegister() {
        // Arrange
        string body = """
            ushort AX = State.AX;
            AX++;
            State.AX = AX;
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.RegisterReads.Should().Be(1);
        metrics.RegisterWrites.Should().Be(1);
        metrics.PlainRegisterAssignments.Should().Be(1);
        metrics.LocalVariables.Should().Be(1);
        metrics.LocalReads.Should().Be(2);
        metrics.LocalWrites.Should().Be(2);
        metrics.WriteBacks.Should().Be(1);
    }

    [Fact]
    public void CountsEachDeclaredLocalAndEachTupleDestination() {
        // Arrange
        string body = """
            ushort a = 1, b;
            b = a;
            { ushort nested = b; AX = nested; }
            (ushort c, ushort d) = (a, b);
            (ushort e, _) = (c, d);
            for (int i = 0; i < 1; i++) { AX = (ushort)i; }
            ushort.TryParse("1", out ushort parsed);
            BX = parsed;
            CX = e;
            (SI, DI) = (BX, CX);
            (BX, CX) = (CX, BX);
            (AX, DX, CarryFlag) = Dos.SeekFile(SeekOrigin.Begin, 1, 0, 7);
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        using (new AssertionScope()) {
            metrics.LocalVariables.Should().Be(8);
            metrics.LocalReads.Should().Be(12);
            metrics.LocalWrites.Should().Be(9);
            metrics.RegisterReads.Should().Be(4);
            metrics.RegisterWrites.Should().Be(10);
            metrics.PlainRegisterAssignments.Should().Be(4);
            metrics.TupleSwaps.Should().Be(1);
            metrics.WriteBacks.Should().Be(4);
        }
    }

    [Fact]
    public void CountsReferenceArgumentsAndSkipsNameof() {
        // Arrange
        string body = """
            ushort value = AX;
            Change(ref value, out ushort output, in value);
            BX = output;
            UInt16[DS, SI] = value;
            string name = nameof(State.AX);
            string other = nameof(value);
            Console.WriteLine(name + other);
            static void Change(ref ushort input, out ushort result, in ushort source) {
                result = source;
                input++;
            }
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.RegisterReads.Should().Be(3);
        metrics.RegisterWrites.Should().Be(1);
        metrics.LocalVariables.Should().Be(4);
        metrics.LocalReads.Should().Be(6);
        metrics.LocalWrites.Should().Be(5);
        metrics.WriteBacks.Should().Be(1);
    }

    [Fact]
    public void CountsPatternCatchAndForeachLocals() {
        // Arrange
        string body = """
            object candidate = AX;
            if (candidate is ushort number) { BX = number; }
            foreach (ushort item in new ushort[] { 1, 2 }) { CX = item; }
            try { Console.WriteLine(candidate); }
            catch (Exception error) { Console.WriteLine(error.Message); }
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.LocalVariables.Should().Be(4);
        metrics.LocalWrites.Should().Be(4);
        metrics.LocalReads.Should().Be(5);
        metrics.RegisterReads.Should().Be(1);
        metrics.RegisterWrites.Should().Be(2);
    }

    [Fact]
    public void DistinguishesOperationsFromBookkeepingAndPortCalls() {
        // Arrange
        string body = """
            (AX, DX, CarryFlag) = this.Dos.SeekFile(SeekOrigin.Begin, 1, 0, 7);
            this.Dos.RecordCallerStack(SS, SP);
            this.Vga.SetPaletteEntry(1, 2, 3, 4);
            Pit.ProgramChannel(0, 0x34, 1);
            Opl.WriteRegister(0x388, 1, 2);
            VgaPorts.WriteDacData(4);
            Out8(0x3C9, 4);
            Machine.IoPortDispatcher.WriteByte(0x3C9, 4);
            // Dos.SeekFile; Vga.SetPaletteEntry; Out8
            Console.WriteLine("Dos.SeekFile; Vga.SetPaletteEntry; Out8");
            OtherOperations Dos = new OtherOperations();
            OtherOperations Vga = Dos;
            Dos.SeekFile();
            Vga.SetPaletteEntry();
            Dos.WriteDacData();
            Dos.Out8();
            Dos.AX++;
            """;
        string members = """
            private sealed class OtherOperations {
                public ushort AX { get; set; }
                public void SeekFile() { }
                public void SetPaletteEntry() { }
                public void WriteDacData() { }
                public void Out8() { }
            }
            """;

        // Act
        GeneratedCompilation compilation = CompileMethodBody(body, members);
        using MemoryStream stream = compilation.PeStream;
        GeneratedCodeMetrics metrics = GeneratedCodeMetricsCollector.Collect("operations", compilation);

        // Assert
        using (new AssertionScope()) {
            metrics.ServiceCallsByReceiver.Should().BeEquivalentTo(new Dictionary<string, int> { ["Dos"] = 1 });
            metrics.ServiceCallsByOperation.Should().BeEquivalentTo(new Dictionary<string, int> { ["Dos.SeekFile"] = 1 });
            metrics.DeviceCallsByReceiver.Should().BeEquivalentTo(new Dictionary<string, int> {
                ["Vga"] = 1, ["Pit"] = 1, ["Opl"] = 1
            });
            metrics.DeviceCallsByOperation.Should().BeEquivalentTo(new Dictionary<string, int> {
                ["Vga.SetPaletteEntry"] = 1, ["Pit.ProgramChannel"] = 1, ["Opl.WriteRegister"] = 1
            });
            metrics.BookkeepingCalls.Should().Be(1);
            metrics.PortWrapperCalls.Should().Be(1);
            metrics.RawIoCalls.Should().Be(2);
            metrics.InterruptCalls.Should().Be(0);
            metrics.RegisterReads.Should().Be(2);
            metrics.RegisterWrites.Should().Be(2);
        }
    }

    [Fact]
    public void CountsImplementationsDeclaredOnPrivateInterruptWrappers() {
        // Arrange
        string body = """
            AX = Equipment.GetEquipmentList();
            AX = MemorySize.GetConventionalMemorySize();
            (BX, ES) = Dos.ReadListOfListsAddress();
            (AL, SI, DS, CarryFlag) = Dos.ReadLeadByteTable(0, SI, DS, CarryFlag);
            AL = Dos.FcbOpenFile(DS, DX);
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.ServiceCallsByReceiver.Should().BeEquivalentTo(new Dictionary<string, int> {
            ["Equipment"] = 1, ["MemorySize"] = 1, ["Dos"] = 3
        });
        metrics.ServiceCallsByOperation.Should().BeEquivalentTo(new Dictionary<string, int> {
            ["Equipment.GetEquipmentList"] = 1, ["MemorySize.GetConventionalMemorySize"] = 1,
            ["Dos.ReadListOfListsAddress"] = 1, ["Dos.ReadLeadByteTable"] = 1, ["Dos.FcbOpenFile"] = 1
        });
    }

    [Fact]
    public void ParametersAndFieldsAreNotLocalWriteBacks() {
        // Arrange
        GeneratedCompilation compilation = CompileMethodBody("AX = (ushort)(BX + CX);", """
            private readonly ushort cs1 = 0x1234;
            public void Entry(ushort ax) { AX = ax; CS = cs1; }
            """);
        using MemoryStream stream = compilation.PeStream;

        // Act
        GeneratedCodeMetrics metrics = GeneratedCodeMetricsCollector.Collect("writebacks", compilation);

        // Assert
        metrics.WriteBacks.Should().Be(0);
        metrics.RegisterWrites.Should().Be(3);
        metrics.PlainRegisterAssignments.Should().Be(3);
        metrics.LocalVariables.Should().Be(0);
        metrics.LocalReads.Should().Be(0);
        CollectFromMethodBody("ushort ax = AX; AX += ax;").WriteBacks.Should().Be(0);
    }

    [Theory]
    [InlineData("ushort", "byte", "AL", "AH", "BL", "CL", 8, "packed")]
    [InlineData("uint", "ushort", "AX", "DX", "BX", "CX", 16, "value1")]
    [InlineData("ulong", "uint", "EAX", "EDX", "EBX", "ECX", 32, "unrelated")]
    public void PackedLocalHalvesRemainWriteBacks(string wideType, string narrowType,
        string low, string high, string shifted, string computed, int width, string name) {
        // Arrange
        string body = $$"""
            {{wideType}} {{name}} = 0x1234;
            {{low}} = ({{narrowType}}){{name}};
            {{high}} = ({{narrowType}})({{name}} >> {{width}});
            {{shifted}} = ({{narrowType}})({{name}} >> 1);
            {{computed}} = ({{narrowType}})({{name}} + 1);
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        using (new AssertionScope()) {
            metrics.WriteBacks.Should().Be(2);
            metrics.RegisterWrites.Should().Be(4);
            metrics.PlainRegisterAssignments.Should().Be(4);
            metrics.LocalVariables.Should().Be(1);
            metrics.LocalReads.Should().Be(4);
            metrics.LocalWrites.Should().Be(1);
            metrics.Statements.Should().Be(5);
        }
    }

    [Fact]
    public void NarrowingBeforeAShiftIsNotAnUpperHalfWriteBack() {
        // Arrange
        const string body = """
            uint value = 0x12345678;
            AX = (ushort)((ushort)value >> 16);
            """;

        // Act
        GeneratedCodeMetrics metrics = CollectFromMethodBody(body);

        // Assert
        metrics.WriteBacks.Should().Be(0);
        metrics.RegisterWrites.Should().Be(1);
        metrics.LocalReads.Should().Be(1);
    }

    [Fact]
    public void GenericInterruptReplacementFailsReadabilityGates() {
        // Arrange
        GeneratedCodeMetrics before = CollectFromMethodBody(
            "(AX, DX, CarryFlag) = Dos.SeekFile(SeekOrigin.Begin, 1, 0, 7);");
        GeneratedCodeMetrics after = CollectFromMethodBody(
            "AH = 0x42; AL = 0; BX = 1; CX = 0; DX = 7; InterruptCall(0, 0, 0x21);");
        Dictionary<string, int> minimum = new() { ["serviceCalls.Dos"] = 1 };
        Dictionary<string, int> maximum = new() { ["InterruptCalls"] = 0 };

        // Act
        IReadOnlyList<string> failures = GeneratedCodeMetricsAssertions.FindReadabilityRegressions(after, "program", minimum, maximum);

        // Assert
        GeneratedCodeMetricsAssertions.FindReadabilityRegressions(before, "program", minimum, maximum).Should().BeEmpty();
        failures.Should().HaveCount(2);
        failures.Should().Contain("test program: serviceCalls.Dos minimum=1, actual=0, delta=-1.");
        failures.Should().Contain("test program: InterruptCalls maximum=0, actual=1, delta=+1.");
    }

    [Fact]
    public void DeviceSequenceExpansionFailsReadabilityGates() {
        // Arrange
        GeneratedCodeMetrics before = CollectFromMethodBody("Vga.SetPaletteEntry(1, 2, 3, 4);");
        GeneratedCodeMetrics after = CollectFromMethodBody("""
            VgaPorts.WriteDacWriteIndex(1);
            VgaPorts.WriteDacData(2);
            VgaPorts.WriteDacData(3);
            VgaPorts.WriteDacData(4);
            """);
        Dictionary<string, int> minimum = new() { ["deviceCalls.Vga"] = 1 };
        Dictionary<string, int> maximum = new() { ["PortWrapperCalls"] = 0 };

        // Act
        IReadOnlyList<string> failures = GeneratedCodeMetricsAssertions.FindReadabilityRegressions(after, "program", minimum, maximum);

        // Assert
        GeneratedCodeMetricsAssertions.FindReadabilityRegressions(before, "program", minimum, maximum).Should().BeEmpty();
        failures.Should().HaveCount(2);
        failures.Should().Contain("test program: deviceCalls.Vga minimum=1, actual=0, delta=-1.");
        failures.Should().Contain("test program: PortWrapperCalls maximum=0, actual=4, delta=+4.");
    }

    [Fact]
    public void FixtureResultsCannotCompensateForEachOther() {
        // Arrange
        GeneratedCodeMetrics loss = CollectFromMethodBody("InterruptCall(0, 0, 0x21);") with { Fixture = "loss" };
        GeneratedCodeMetrics gain = CollectFromMethodBody("""
            (AX, DX, CarryFlag) = Dos.SeekFile(SeekOrigin.Begin, 1, 0, 7);
            (AX, DX, CarryFlag) = Dos.SeekFile(SeekOrigin.Begin, 1, 0, 7);
            """) with { Fixture = "gain" };
        Dictionary<string, int> minimum = new() { ["serviceCalls.Dos"] = 1 };
        Dictionary<string, int> maximum = new() { ["InterruptCalls"] = 0 };

        // Act
        IReadOnlyList<string> failures = GeneratedCodeMetricsAssertions.FindReadabilityRegressions(loss, "program", minimum, maximum);
        IReadOnlyList<string> improvements = GeneratedCodeMetricsAssertions.FindReadabilityRegressions(gain, "program", minimum, maximum);

        // Assert
        improvements.Should().BeEmpty();
        failures.Should().HaveCount(2).And.OnlyContain(message => message.StartsWith("loss program:", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingBaselineEntryIsAnError() {
        // Arrange
        IReadOnlyDictionary<string, GeneratedCodeMetricsAssertions.ReadabilityBaseline> entries =
            GeneratedCodeMetricsAssertions.ParseBaseline(ValidBaselineTable());

        // Act
        Action read = () => GeneratedCodeMetricsAssertions.GetBaseline("missing", entries);

        // Assert
        read.Should().Throw<InvalidDataException>().WithMessage("*missing*");
    }

    [Theory]
    [InlineData("missingColumn")]
    [InlineData("unknownColumn")]
    [InlineData("wrongFieldCount")]
    [InlineData("missingRow")]
    [InlineData("duplicateRow")]
    [InlineData("negative")]
    [InlineData("notANumber")]
    [InlineData("unknownMetric")]
    [InlineData("direction")]
    [InlineData("mandatoryMaximumInOther")]
    [InlineData("malformedOther")]
    public void RejectsInvalidBaseline(string defect) {
        // Arrange
        string table = ValidBaselineTable();
        string[] lines = table.Split('\n');
        switch (defect) {
            case "missingColumn":
                table = table.Replace("\tCasts\tother", "\tother", StringComparison.Ordinal);
                break;
            case "unknownColumn":
                table = table.Replace("\tCasts\tother", "\tMadeUpCount\tother", StringComparison.Ordinal);
                break;
            case "wrongFieldCount":
                lines[1] = string.Join('\t', lines[1].Split('\t').SkipLast(1));
                table = string.Join('\n', lines);
                break;
            case "missingRow":
                table = string.Join('\n', lines.Where((_, index) => index != 2));
                break;
            case "duplicateRow":
                table = string.Join('\n', [lines[0], lines[1], lines[1], lines[2], lines[3]]);
                break;
            case "negative":
                table = table.Replace("test\tprogram\t0\t", "test\tprogram\t-1\t", StringComparison.Ordinal);
                break;
            case "notANumber":
                table = table.Replace("test\tprogram\t0\t", "test\tprogram\tx\t", StringComparison.Ordinal);
                break;
            case "unknownMetric":
                table = ReplaceFirst(table, "\t-\n", "\tMadeUpCount<=0\n");
                break;
            case "direction":
                table = ReplaceFirst(table, "\t-\n", "\tserviceCalls.Dos<=0\n");
                break;
            case "mandatoryMaximumInOther":
                table = ReplaceFirst(table, "\t-\n", "\tRegisterReads<=0\n");
                break;
            case "malformedOther":
                table = ReplaceFirst(table, "\t-\n", "\tserviceCalls.Dos>1\n");
                break;
        }

        // Act
        Action read = () => GeneratedCodeMetricsAssertions.ParseBaseline(table);

        // Assert
        read.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void ParsedTableKeepsMinimumsAndOptionalBounds() {
        // Arrange
        string table = ValidBaselineTable("Labels<=0 serviceCalls.Dos>=1");
        IReadOnlyDictionary<string, GeneratedCodeMetricsAssertions.ReadabilityBaseline> parsed =
            GeneratedCodeMetricsAssertions.ParseBaseline(table);
        GeneratedCodeMetrics metrics = CollectFromMethodBody("AX = BX;") with { Fixture = "test" };

        // Act
        IReadOnlyList<string> supportFailures = GeneratedCodeMetricsAssertions.FindReadabilityRegressions(
            metrics, "support", parsed["test"].Support.Minimum, new Dictionary<string, int>());

        // Assert
        parsed["test"].Program.Minimum["serviceCalls.Dos"].Should().Be(1);
        parsed["test"].Program.Maximum["Labels"].Should().Be(0);
        supportFailures.Should().BeEmpty();
        GeneratedCodeMetricsAssertions.FormatBaseline(parsed).Should().Be(table);
    }

    [Fact]
    public void BindingErrorsCannotBecomeZeroCounts() {
        // Arrange
        GeneratedCompilation compilation = new GeneratedOverrideCompiler().Compile(["class Broken { void M() { AX = missing; } }"]);
        using MemoryStream stream = compilation.PeStream;

        // Act
        Action collect = () => GeneratedCodeMetricsCollector.Collect("broken", compilation);

        // Assert
        collect.Should().Throw<InvalidOperationException>().WithMessage("*Cannot measure unbound*");
    }

    [Fact]
    public void MethodRowsIncludeConstructorsAndNestedBodiesWithoutDuplicatingInitializers() {
        // Arrange
        GeneratedCompilation compilation = CompileMethodBody("""
            Action action = () => { AX = BX; };
            void Nested() { CX = DX; }
            action();
            Nested();
            """, """
            private static Spice86.Core.Emulator.CPU.State Cpu => null;
            private static readonly ushort Initial = Cpu.SI;
            public ushort Value => Cpu.DI;
            public void Method(int value) { AX = (ushort)value; }
            """);
        using MemoryStream stream = compilation.PeStream;

        // Act
        GeneratedCodeMetrics total = GeneratedCodeMetricsCollector.Collect("methods", compilation);
        IReadOnlyDictionary<string, GeneratedCodeMetrics> methods = GeneratedCodeMetricsCollector.CollectMethods("methods", compilation);

        // Assert
        methods.Keys.Should().BeEquivalentTo(["Generated.Generated()", "Generated.Method()", "Generated.Method(int)"]);
        methods["Generated.Method()"].RegisterReads.Should().Be(2);
        methods["Generated.Method()"].RegisterWrites.Should().Be(2);
        methods["Generated.Method()"].LocalVariables.Should().Be(1);
        methods["Generated.Method(int)"].RegisterWrites.Should().Be(1);
        total.RegisterReads.Should().Be(4);
        methods.Values.Sum(row => row.RegisterReads).Should().Be(2, "field initializers and accessors remain in fixture totals");
        methods.Values.Should().OnlyContain(row => row.SourceLocation.StartsWith("file=tree=0,line=", StringComparison.Ordinal));
        methods.Keys.Should().BeInAscendingOrder(StringComparer.Ordinal);
    }

    [Fact]
    public void NormalAssertionsNeverWriteTheBaseline() {
        // Arrange
        Dictionary<string, byte[]> before = Directory.EnumerateFiles(GeneratedCodeMetricsAssertions.BaselineDirectory)
            .ToDictionary(path => path, File.ReadAllBytes, StringComparer.Ordinal);
        GeneratedCodeMetrics metrics = CollectFromMethodBody("AX = BX;");

        // Act
        Action assert = () => GeneratedCodeMetricsAssertions.AssertInvariants(
            new GeneratedCodeMetricsCollector.GeneratedCodePartMetrics(metrics, metrics), "AX = BX;",
            new Dictionary<string, GeneratedCodeMetrics>());

        // Assert
        assert.Should().Throw<InvalidDataException>().WithMessage("*test*");
        Directory.EnumerateFiles(GeneratedCodeMetricsAssertions.BaselineDirectory).Should().BeEquivalentTo(before.Keys);
        foreach ((string path, byte[] bytes) in before) {
            File.ReadAllBytes(path).Should().Equal(bytes);
        }
    }

    [Fact]
    public void ProgramAndSupportPartsAreMeasuredSeparately() {
        // Arrange
        GeneratedCompilation compilation = CompileProgramWithParts("AX = BX;", "CX = BX;");
        using MemoryStream stream = compilation.PeStream;

        // Act
        GeneratedCodeMetricsCollector.GeneratedCodePartMetrics parts =
            GeneratedCodeMetricsCollector.CollectParts("test", compilation);

        // Assert
        parts.Program.Methods.Should().Be(1);
        parts.Support.Methods.Should().Be(1);
        parts.Program.RegisterWrites.Should().Be(1);
        parts.Support.RegisterWrites.Should().Be(1);
    }

    [Fact]
    public void ProgramMutationFailsTheProgramBoundButNotTheSupportBound() {
        // Arrange
        GeneratedCompilation original = CompileProgramWithParts("AX = BX;", "CX = BX;");
        using MemoryStream originalStream = original.PeStream;
        GeneratedCodeMetricsCollector.GeneratedCodePartMetrics before =
            GeneratedCodeMetricsCollector.CollectParts("test", original);
        Dictionary<string, int> programMaximum = new() { [nameof(GeneratedCodeMetrics.RegisterReads)] = 1 };
        Dictionary<string, int> supportMaximum = new() { [nameof(GeneratedCodeMetrics.RegisterReads)] = 1 };
        GeneratedCompilation mutated = CompileProgramWithParts("AX = BX; CX = AX;", "CX = BX;");
        using MemoryStream mutatedStream = mutated.PeStream;

        // Act
        GeneratedCodeMetricsCollector.GeneratedCodePartMetrics after =
            GeneratedCodeMetricsCollector.CollectParts("test", mutated);

        // Assert
        GeneratedCodeMetricsAssertions.FindReadabilityRegressions(before.Program, "program",
            new Dictionary<string, int>(), programMaximum).Should().BeEmpty();
        IReadOnlyList<string> programFailures = GeneratedCodeMetricsAssertions.FindReadabilityRegressions(
            after.Program, "program", new Dictionary<string, int>(), programMaximum);
        programFailures.Should().ContainSingle().Which.Should().Contain("test program: RegisterReads");
        GeneratedCodeMetricsAssertions.FindReadabilityRegressions(after.Support, "support",
            new Dictionary<string, int>(), supportMaximum).Should().BeEmpty();
    }

    [Fact]
    public void SupportMutationFailsTheSupportBoundButNotTheProgramBound() {
        // Arrange
        GeneratedCompilation original = CompileProgramWithParts("AX = BX;", "CX = BX;");
        using MemoryStream originalStream = original.PeStream;
        GeneratedCodeMetricsCollector.GeneratedCodePartMetrics before =
            GeneratedCodeMetricsCollector.CollectParts("test", original);
        Dictionary<string, int> programMaximum = new() { [nameof(GeneratedCodeMetrics.RegisterReads)] = 1 };
        Dictionary<string, int> supportMaximum = new() { [nameof(GeneratedCodeMetrics.RegisterReads)] = 1 };
        GeneratedCompilation mutated = CompileProgramWithParts("AX = BX;", "CX = BX; DX = CX;");
        using MemoryStream mutatedStream = mutated.PeStream;

        // Act
        GeneratedCodeMetricsCollector.GeneratedCodePartMetrics after =
            GeneratedCodeMetricsCollector.CollectParts("test", mutated);

        // Assert
        GeneratedCodeMetricsAssertions.FindReadabilityRegressions(before.Support, "support",
            new Dictionary<string, int>(), supportMaximum).Should().BeEmpty();
        IReadOnlyList<string> supportFailures = GeneratedCodeMetricsAssertions.FindReadabilityRegressions(
            after.Support, "support", new Dictionary<string, int>(), supportMaximum);
        supportFailures.Should().ContainSingle().Which.Should().Contain("test support: RegisterReads");
        GeneratedCodeMetricsAssertions.FindReadabilityRegressions(after.Program, "program",
            new Dictionary<string, int>(), programMaximum).Should().BeEmpty();
    }

    private static GeneratedCompilation CompileProgramWithParts(string programBody, string supportBody) {
        string programSource = $$"""
            using Spice86.Core.Emulator.ReverseEngineer;
            partial class CfgGeneratedOverrides : CSharpOverrideHelper {
                protected CfgGeneratedOverrides() : base(null, null, null, null) { }
                public void ProgramMethod() {
                    {{programBody}}
                }
            }
            """;
        string supportSource = $$"""
            using Spice86.Core.Emulator.ReverseEngineer;
            partial class CfgGeneratedOverrides {
                public void SupportMethod() {
                    {{supportBody}}
                }
            }
            """;
        GeneratedCSharpProgram program = new() {
            Manifest = new GeneratedCodeManifest([]),
            Files = [
                new GeneratedSourceFile("CfgGeneratedOverrides.016D.cs", programSource),
                new GeneratedSourceFile("CfgGeneratedOverrides.Support.Wiring.cs", supportSource)
            ]
        };
        GeneratedCompilation compilation = new GeneratedOverrideCompiler().Compile(program);
        compilation.Compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Should().BeEmpty();
        return compilation;
    }

    private static string ReplaceFirst(string text, string oldValue, string newValue) {
        int index = text.IndexOf(oldValue, StringComparison.Ordinal);
        return text[..index] + newValue + text[(index + oldValue.Length)..];
    }

    private static string ValidBaselineTable(string programOther = "-") {
        string header = string.Join('\t', new[] { "key", "part" }
            .Concat(GeneratedCodeMetricsAssertions.MandatoryMaximumMetrics).Append("other"));
        string zeros = string.Join('\t', Enumerable.Repeat("0", GeneratedCodeMetricsAssertions.MandatoryMaximumMetrics.Count));
        return $"{header}\ntest\tprogram\t{zeros}\t{programOther}\ntest\tsupport\t{zeros}\t-\n";
    }

    private static GeneratedCompilation CompileMethodBody(string body) => CompileMethodBody(body, "");

    private static GeneratedCompilation CompileMethodBody(string body, string members) {
        string source = $$"""
            using System;
            using System.IO;
            using Spice86.Core.Emulator.ReverseEngineer;
            abstract class Generated : CSharpOverrideHelper {
                protected Generated() : base(null, null, null, null) { }
                public void Method() {
                    {{body}}
                }
                {{members}}
            }
            """;
        GeneratedCompilation compilation = new GeneratedOverrideCompiler().Compile([source]);
        // Minimal counter probes can leave unused values. Real generated programs keep warnings as errors.
        CSharpCompilation binding = compilation.Compilation.WithOptions(
            compilation.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Default));
        compilation = new GeneratedCompilation([source], binding, compilation.EmitResult, compilation.PeStream);
        binding.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Should().BeEmpty();
        return compilation;
    }

    private static GeneratedCodeMetrics CollectFromMethodBody(string body) => CollectFrom(body, "");

    private static GeneratedCodeMetrics CollectFromMembers(string members) => CollectFrom("", members);

    private static GeneratedCodeMetrics CollectFrom(string body, string members) {
        GeneratedCompilation compilation = CompileMethodBody(body, members);
        using MemoryStream stream = compilation.PeStream;
        return GeneratedCodeMetricsCollector.Collect("test", compilation);
    }

    [Fact]
    public void RemovingTheCheckAfterAnStiFailsTheAssertion() {
        // Arrange: tickwait has an sti whose check the generator moves to the fallthrough
        // block; without it the assertion must fail.
        using AsmRunScope scope = new(AsmFixtureCatalog.TickWait());
        (CfgPartitionedProgram program, _) = GeneratedCodeMachineTestRunner.GenerateProgram(scope);
        GeneratedCSharpProgram generated = new CfgCSharpGenerator(collectCensuses: false,
            verify: false, printAsmComments: false,
            scope.Fixture.Settings.GenerationPolicy).Generate(program);

        // Act + Assert: the program examines interrupt-enabling instructions and passes.
        int examined = GeneratedCodeMetricsAssertions
            .AssertEventCheckFollowsInterruptEnablingInstructions("tickwait", program, generated);
        examined.Should().BeGreaterThan(0, "the catalogue fixture must contain interrupt-enabling instructions");

        GeneratedCSharpProgram withoutChecks = new() {
            Files = [.. generated.Files.Select(file => file with {
                Text = string.Join('\n',
                    file.Text.Replace("\r\n", "\n").Split('\n')
                        .Select(line => line.Contains("CheckExternalEvents(") ? "" : line))
            })],
            Manifest = generated.Manifest
        };
        Action assert = () => GeneratedCodeMetricsAssertions
            .AssertEventCheckFollowsInterruptEnablingInstructions("tickwait", program, withoutChecks);
        assert.Should().Throw<Exception>().WithMessage("*CheckExternalEvents*");
    }
}
