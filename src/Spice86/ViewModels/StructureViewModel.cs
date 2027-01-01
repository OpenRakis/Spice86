namespace Spice86.ViewModels;

using Avalonia.Collections;
using Avalonia.Controls;

using AvaloniaHex.Document;

using CommunityToolkit.Mvvm.ComponentModel;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.VM;
using Spice86.ViewModels.DataModels;
using Spice86.ViewModels.Messages;
using Spice86.ViewModels.Services;

using Structurizer;
using Structurizer.Types;

/// <summary>
/// ViewModel for handling the structure view in the application. It manages the display and interaction
/// with memory structures, including selection, filtering, and updating the view based on the selected structure.
/// </summary>
public partial class StructureViewModel : ViewModelBase, IDisposable {
    private readonly State _state;
    private readonly Hydrator _hydrator;
    private readonly IBinaryDocument _originalMemory;
    private readonly StructureInformation? _structureInformation;

    [ObservableProperty]
    private AvaloniaList<StructType> _availableStructures;

    [ObservableProperty]
    private bool _isAddressableMemory;

    private string? _memoryAddress;

    public string? MemoryAddress {
        get => _memoryAddress;
        set {
            ValidateAddressProperty(value, _state);
            SetProperty(ref _memoryAddress, value);
            OnMemoryAddressChanged(value);
        }
    }

    [ObservableProperty]
    private StructType? _selectedStructure;

    [ObservableProperty]
    private AvaloniaList<StructureMemberNode> _structureMembers = new() { ResetBehavior = ResetBehavior.Remove };

    [ObservableProperty]
    private IBinaryDocument _structureMemory;

    [ObservableProperty]
    private bool _isPaused;

    private readonly IPauseHandler _pauseHandler;
    private readonly IUIDispatcher _uiDispatcher;

    /// <summary>
    /// Initializes a new instance of the <see cref="StructureViewModel" /> class.
    /// </summary>
    /// <param name="structureInformation">The structure information containing available structures.</param>
    /// <param name="state">The emulated CPU registers and flags.</param>
    /// <param name="hydrator">The hydrator used for creating structure members from binary data.</param>
    /// <param name="data">The binary document representing the memory to be displayed and interacted with.</param>
    /// <param name="pauseHandler">The pause handler for the emulator</param>
    /// <param name="uiDispatcher">The dispatcher of the UI thread.</param>
    public StructureViewModel(StructureInformation structureInformation, State state,
        Hydrator hydrator, IBinaryDocument data, IPauseHandler pauseHandler,
        IUIDispatcher uiDispatcher) {
        _state = state;
        _structureInformation = structureInformation;
        _hydrator = hydrator;
        _structureMemory = data;
        _originalMemory = data;
        _availableStructures = new AvaloniaList<StructType>(structureInformation.Structs.Values);
        _isAddressableMemory = data is DataMemoryDocument;
        _pauseHandler = pauseHandler;
        _uiDispatcher = uiDispatcher;
        _pauseHandler.Paused += OnPaused;
        _pauseHandler.Resumed += PostIsPaused;
        // After the subscriptions, so that no change is missed.
        _isPaused = pauseHandler.IsPaused;
    }

    /// <summary>
    /// Create the text that is displayed in the textbox when a structure is selected.
    /// </summary>
    public AutoCompleteSelector<object>? StructItemSelector { get; } = (_, item) => ((StructType)item).Name;

    /// <summary>
    /// Defines a filter for the autocomplete functionality, filtering structures based on the search text and their size.
    /// </summary>
    public AutoCompleteFilterPredicate<object?> StructFilter => (search, item) => search != null
        && item is StructType structType
        && structType.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
        && structType.Size <= (int)StructureMemory.Length;

    /// <summary>
    /// Event that is raised to request scrolling to a specific address in the memory view.
    /// This event can be subscribed to by UI components or other parts of the application
    /// that are responsible for displaying the memory content. When raised, it provides
    /// an <see cref="AddressChangedMessage" /> containing the physical address to scroll to,
    /// allowing the subscriber to react and adjust the view accordingly.
    /// </summary>
    public event EventHandler<AddressChangedMessage>? RequestScrollToAddress;

    /// <summary>
    /// Event that is raised when the view model is disposed, so that its creator can release it.
    /// </summary>
    public event EventHandler? Disposed;

    /// <summary>
    /// Handles changes to the structure information, updating the available structures and re-selecting the previously
    /// selected structure if it still exists.
    /// </summary>
    /// <param name="sender">The sender of the event. Not used in this method.</param>
    /// <param name="e">The event arguments. Not used in this method.</param>
    public void OnStructureInformationChanged(object? sender, EventArgs e) {
        if (_structureInformation == null) {
            AvailableStructures.Clear();
            SelectedStructure = null;

            return;
        }
        AvailableStructures = new AvaloniaList<StructType>(_structureInformation.Structs.Values);
        SelectedStructure = AvailableStructures.FirstOrDefault(structType => structType.Name.Equals(SelectedStructure?.Name));
    }

    partial void OnSelectedStructureChanged(StructType? value) {
        if (value is null) {
            StructureMemory = _originalMemory;
            if (AddressAndValueParser.TryParseAddressString(MemoryAddress, _state, out uint? address)) {
                RequestScrollToAddress?.Invoke(this, new AddressChangedMessage(address.Value));
            }
        }
        Update();
    }

    private void OnMemoryAddressChanged(string? value) {
        if (AddressAndValueParser.TryParseAddressString(value, _state, out uint? address)) {
            RequestScrollToAddress?.Invoke(this, new AddressChangedMessage(address.Value));
        }
        Update();
    }

    /// <summary>
    /// Update the view when the application is paused.
    /// </summary>
    private void OnPaused() {
        PostIsPaused();
        Update();
    }

    private void PostIsPaused() => _uiDispatcher.Post(() => IsPaused = _pauseHandler.IsPaused);

    /// <summary>
    /// Updates the view based on the current selection and state, such as the selected structure and memory address.
    /// It refreshes the structure members displayed according to the selected structure.
    /// </summary>
    private void Update() {
        StructureMembers.Clear();

        if (SelectedStructure is null) {
            return;
        }

        // Calculate the offset into the viewed memory.
        uint offset = IsAddressableMemory && AddressAndValueParser.TryParseAddressString(MemoryAddress, _state,
            out uint? address)
            ? address.Value
            : 0;

        byte[] data = new byte[SelectedStructure.Size];
        _originalMemory.ReadBytes(offset, data);

        List<StructureMember> members = PopulateMembers(SelectedStructure.Members, data);
        StructureMembers.AddRange(members.Select(m => new StructureMemberNode(m)));

        // This "zooms" the hex view to the selected structure data.
        StructureMemory = new MemoryBinaryDocument(data);
    }

    private List<StructureMember> PopulateMembers(IEnumerable<TypeDefinition> selectedStructure, byte[] data) {
        int index = 0;
        var members = new List<StructureMember>();
        foreach (TypeDefinition typeDefinition in selectedStructure) {
            var slice = new ReadOnlySpan<byte>(data, index, typeDefinition.Length);
            StructureMember member = _hydrator.Hydrate(typeDefinition, slice);
            members.Add(member);
            index += typeDefinition.Length;
        }

        return members;
    }

    /// <summary>
    /// Disposes of the resources used by the <see cref="StructureViewModel" />.
    /// </summary>
    public void Dispose() {
        _pauseHandler.Paused -= OnPaused;
        _pauseHandler.Resumed -= PostIsPaused;
        Disposed?.Invoke(this, EventArgs.Empty);
        GC.SuppressFinalize(this);
    }
}