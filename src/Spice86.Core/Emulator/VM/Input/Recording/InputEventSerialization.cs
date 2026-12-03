namespace Spice86.Core.Emulator.VM.Input.Recording;

using Spice86.Core.Emulator.VM.Input.Events;
using Spice86.Shared.Emulator.Keyboard;
using Spice86.Shared.Emulator.Mouse;
using Spice86.Shared.Interfaces;

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

/// <summary>Shared JSON serializer options for input event recordings.</summary>
public static class InputEventSerialization {
    /// <summary>JSON options using web defaults, string enum names and a "kind" discriminator for input events.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) {
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { DescribeInputEventKinds } }
    };

    /// <summary>Registers the queued input kinds on <see cref="IInputEvent"/>, which lives in
    /// Spice86.Shared and cannot name the Core command records in attributes.</summary>
    private static void DescribeInputEventKinds(JsonTypeInfo typeInfo) {
        if (typeInfo.Type != typeof(IInputEvent)) {
            return;
        }
        typeInfo.PolymorphismOptions = new JsonPolymorphismOptions {
            TypeDiscriminatorPropertyName = "kind",
            DerivedTypes = {
                new JsonDerivedType(typeof(KeyboardEventArgs), "key"),
                new JsonDerivedType(typeof(MouseMoveEventArgs), "mouseMove"),
                new JsonDerivedType(typeof(MouseButtonEventArgs), "mouseButton"),
                new JsonDerivedType(typeof(ReleaseAllKeysInput), "releaseAllKeys"),
                new JsonDerivedType(typeof(TimeMultiplierInput), "timeMultiplier")
            }
        };
    }
}
