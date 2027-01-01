namespace Spice86.ViewModels.Services;

using AvaloniaHex.Document;

using Microsoft.Extensions.Logging;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.VM;
using Spice86.Shared.Interfaces;
using Spice86.ViewModels;

using Structurizer;
using Structurizer.Types;

public interface IStructureViewModelFactory {
    bool IsInitialized { get; }
    StructureViewModel CreateNew(IBinaryDocument data);
    void Parse(string headerFilePath);
}

public class StructureViewModelFactory : IStructureViewModelFactory {
    private readonly Hydrator? _hydrator;
    private readonly Parser? _parser;
    private readonly State _state;
    private readonly StructurizerSettings _structurizerSettings = new();
    private StructureInformation? _structureInformation;
    private readonly Configuration _configuration;
    private readonly ILogger _logger;
    private readonly IPauseHandler _pauseHandler;
    private readonly IUIDispatcher _uiDispatcher;

    public event EventHandler? StructureInformationChanged;

    public StructureViewModelFactory(Configuration configuration, State state, ILogger logger, IPauseHandler pauseHandler,
        IUIDispatcher uiDispatcher) {
        _logger = logger;
        _state = state;
        _configuration = configuration;
        _pauseHandler = pauseHandler;
        _uiDispatcher = uiDispatcher;

        if (!TryGetHeaderFilePath(out string headerFilePath)) {
            return;
        }
        _parser = new Parser(_structurizerSettings);
        _hydrator = new Hydrator(_structurizerSettings);

        Parse(headerFilePath);
        var poller = new FilePoller(headerFilePath, () => Parse(headerFilePath));
        poller.Start();
    }

    public bool IsInitialized => _structureInformation != null && _hydrator != null;

    public StructureViewModel CreateNew(IBinaryDocument data) {
        if (_structureInformation == null || _hydrator == null) {
            throw new InvalidOperationException("Factory not initialized.");
        }

        var viewModel = new StructureViewModel(_structureInformation, _state, _hydrator, data, _pauseHandler,
            _uiDispatcher);
        StructureInformationChanged += viewModel.OnStructureInformationChanged;
        viewModel.Disposed += (_, _) => StructureInformationChanged -= viewModel.OnStructureInformationChanged;

        return viewModel;
    }

    public void Parse(string headerFilePath) {
        _logger.LogInformation("Parsing {HeaderFilePath} for structure information", headerFilePath);
        if (_parser == null) {
            throw new InvalidOperationException("Factory not initialized.");
        }
        if (!File.Exists(headerFilePath)) {
            throw new FileNotFoundException($"Specified structure file not found: '{headerFilePath}'");
        }

        string source = File.ReadAllText(headerFilePath);

        _structureInformation = _parser.ParseSource(source);
        StructureInformationChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool TryGetHeaderFilePath(out string headerFilePath) {
        headerFilePath = string.Empty;
        if (string.IsNullOrWhiteSpace(_configuration.StructureFile)) {
            return false;
        }
        headerFilePath = _configuration.StructureFile;

        return true;
    }
}