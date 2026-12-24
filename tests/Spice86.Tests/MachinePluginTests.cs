namespace Spice86.Tests;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.LoadableFile;
using Spice86.Core.Emulator.StateSerialization;
using Spice86.Shared.Emulator.Errors;

using System.Runtime.CompilerServices;

using Xunit;

// Parses command lines, and CommandLineParserTests explains why such a class stays serial.
[TestClass(DisableParallelization = true)]
public sealed class MachinePluginTests : IDisposable {
    // mov byte [0110h],1 / mov ax,4C00h / int 21h
    private static readonly byte[] Program = [0xC6, 0x06, 0x10, 0x01, 0x01, 0xB8, 0x00, 0x4C, 0xCD, 0x21];

    private const string PatchingPlugin = """
        using Microsoft.Extensions.Logging;
        using Spice86.Core.Emulator.LoadableFile;
        using Spice86.Core.Emulator.Plugin;
        using Spice86.Core.Emulator.VM;

        public sealed class PatchingPlugin : IMachinePlugin {
            public void Attach(Machine machine, ILogger logger) {
                machine.LoadedImages.ImageLoaded += (_, image) => {
                    if (image.Kind == LoadedImageKind.DosProgram && image.Name.EndsWith("GAME.COM")) {
                        machine.Memory.UInt8[image.StartAddress + 4] = 0x2A;
                    }
                };
            }
        }
        """;

    // Plugin files stay locked until the process ends, so they go to the build output, where the next run replaces them.
    private readonly string _pluginFolder =
        Directory.CreateDirectory(Path.Join(AppContext.BaseDirectory, nameof(MachinePluginTests))).FullName;
    private readonly string _folder = Directory.CreateTempSubdirectory("Spice86PluginRun").FullName;

    [Fact]
    public void Plugin_PatchesProgramBeforeItsFirstInstruction_AndDumpStaysComplete() {
        // Arrange
        Configuration configuration = Parse("--Plugin", CompilePlugin(PatchingPlugin));
        using Spice86DependencyInjection spice86 = new(configuration);

        // Act
        spice86.ProgramExecutor.Run();

        // Assert
        LoadedImage image = spice86.Machine.LoadedImages.Images.Single(i => i.Name.EndsWith("GAME.COM"));
        spice86.Machine.Memory.UInt8[image.StartAddress + 0x10].Should().Be(0x2A);
        Directory.GetFiles(_folder, "spice86dumpCfgBlocks.json", SearchOption.AllDirectories).Should().ContainSingle();
    }

    [Fact]
    public void Plugin_FileWithoutPluginClass_IsRefused() {
        string path = CompilePlugin("public sealed class NotAPlugin { }");

        Action parse = () => Parse("--Plugin", path);

        parse.Should().Throw<UnrecoverableException>().WithMessage($"*{path}*IMachinePlugin*");
    }

    [Fact]
    public void Plugin_MissingFile_IsRefused() {
        string path = Path.Join(_pluginFolder, "missing.dll");

        Action parse = () => Parse("--Plugin", path);

        parse.Should().Throw<UnrecoverableException>().WithMessage($"*{path}*");
    }

    [Fact]
    public void Plugin_FileThatIsNotAnAssembly_IsRefused() {
        string path = Path.Join(_pluginFolder, "text.dll");
        File.WriteAllText(path, "text");

        Action parse = () => Parse("--Plugin", path);

        parse.Should().Throw<UnrecoverableException>().WithMessage($"*{path}*");
    }

    [Fact]
    public void Plugin_ConstructorThatThrows_IsRefusedWithItsMessage() {
        string path = CompilePlugin("""
            public sealed class ThrowingPlugin : Spice86.Core.Emulator.Plugin.IMachinePlugin {
                public ThrowingPlugin() => throw new System.InvalidOperationException("plugin failure");
                public void Attach(Spice86.Core.Emulator.VM.Machine machine, Microsoft.Extensions.Logging.ILogger logger) { }
            }
            """);

        Action parse = () => Parse("--Plugin", path);

        parse.Should().Throw<UnrecoverableException>().WithMessage($"*{path}*plugin failure*");
    }

    [Fact]
    public void Plugin_SameAssemblyGivenTwice_IsLoadedOnce() {
        string path = CompilePlugin(PatchingPlugin);

        Configuration configuration = Parse("--Plugin", path, "--Plugin", path);

        configuration.Plugins.Should().ContainSingle();
    }

    [Fact]
    public void Plugin_OptionGivenTwice_LoadsBothInOrder() {
        string first = CompilePlugin(PatchingPlugin.Replace("PatchingPlugin", "FirstPlugin"), "FirstPlugin");
        string second = CompilePlugin(PatchingPlugin.Replace("PatchingPlugin", "SecondPlugin"), "SecondPlugin");

        Configuration configuration = Parse("--Plugin", first, "--Plugin", second);

        configuration.Plugins.Select(plugin => plugin.GetType().Name).Should().Equal("FirstPlugin", "SecondPlugin");
    }

    [Fact]
    public void Plugin_ChangesDumpFolder() {
        string first = CompilePlugin(PatchingPlugin.Replace("0x2A", "0x2B"), "FirstPatch");
        string second = CompilePlugin(PatchingPlugin.Replace("0x2A", "0x2C"), "SecondPatch");

        string[] folders = [DumpFolder(), DumpFolder("--Plugin", first), DumpFolder("--Plugin", second)];

        folders.Should().OnlyHaveUniqueItems();
        DumpFolder("--Plugin", first).Should().Be(folders[1]);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string DumpFolder(params string[] pluginArguments) =>
        new EmulatorStateSerializationFolderFactory(NullLogger.Instance).ComputeFolder(Parse(pluginArguments)).Folder;

    private Configuration Parse(params string[] pluginArguments) {
        string program = Path.Join(_folder, "GAME.COM");
        File.WriteAllBytes(program, Program);
        return new CommandLineParser().ParseCommandLine([
            "-e", program, "-h", "Minimal", "-r", _folder, "--AudioEngine", "Dummy", "-i", "333333", "-s",
            "--GdbPort", "0", "--HttpApiPort", "0", "--McpHttpPort", "0", .. pluginArguments
        ]) ?? throw new InvalidOperationException("The command line was refused.");
    }

    private string CompilePlugin(string source, [CallerMemberName] string name = "") {
        GeneratedCompilation compilation = new GeneratedOverrideCompiler().Compile([source]);
        using MemoryStream image = compilation.PeStream;
        compilation.EmitResult.Diagnostics.Should().BeEmpty();
        string path = Path.Join(_pluginFolder, name + ".dll");
        File.WriteAllBytes(path, image.ToArray());
        return path;
    }
}
