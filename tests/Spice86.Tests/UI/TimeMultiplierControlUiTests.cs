namespace Spice86.Tests.UI;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

using FluentAssertions;

using Spice86.Views;

using System.Collections.Generic;
using System.Linq;

using Xunit;

/// <summary>
/// Regression tests for the Time Modifier NumericUpDown of the main window: a spin click must step
/// the value by 0.25 exactly once, the value must stop at 0, focus must be back on the video Image
/// after the pointer is released, and keys must not be swallowed by the control.
/// Uses the real <see cref="MainWindow"/> without a DataContext: its constructor only wires events,
/// and the Loaded handler starts the emulator session only when the DataContext is a view model.
/// </summary>
public class TimeMultiplierControlUiTests {
    private static (MainWindow window, NumericUpDown numericUpDown, Image image) CreateWindow() {
        MainWindow window = new() {
            Width = 1600
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        NumericUpDown numericUpDown = window.FindControl<NumericUpDown>("TimeMultiplierNumericUpDown")
            ?? throw new System.InvalidOperationException("TimeMultiplierNumericUpDown not found");
        Image image = window.FindControl<Image>("Image")
            ?? throw new System.InvalidOperationException("Image not found");
        return (window, numericUpDown, image);
    }

    private static List<RepeatButton> SpinButtons(Visual control) =>
        control.GetVisualDescendants().OfType<RepeatButton>().ToList();

    private static Point CenterInWindow(Visual visual, Window window) {
        Point center = new(visual.Bounds.Width / 2, visual.Bounds.Height / 2);
        return visual.TranslatePoint(center, window) ?? center;
    }

    private static void Click(Window window, Visual target) {
        // Recompute the position each time: the control grows when the text widens, so the buttons move.
        Dispatcher.UIThread.RunJobs();
        Point point = CenterInWindow(target, window);
        window.MouseDown(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void OneIncreaseClickStepsValueByQuarter() {
        (MainWindow window, NumericUpDown numericUpDown, _) = CreateWindow();
        numericUpDown.Value = 1;
        RepeatButton increase = SpinButtons(numericUpDown).First(b => b.Name?.Contains("ncrease") == true);

        Click(window, increase);

        numericUpDown.Value.Should().Be(1.25m);
        window.Close();
    }

    [AvaloniaFact]
    public void ThreeIncreaseClicksStepValueByThreeQuarters() {
        (MainWindow window, NumericUpDown numericUpDown, _) = CreateWindow();
        numericUpDown.Value = 1;
        RepeatButton increase = SpinButtons(numericUpDown).First(b => b.Name?.Contains("ncrease") == true);
        Click(window, increase);
        Click(window, increase);
        Click(window, increase);

        numericUpDown.Value.Should().Be(1.75m);
        window.Close();
    }

    [AvaloniaFact]
    public void DecreaseClickStopsAtZero() {
        (MainWindow window, NumericUpDown numericUpDown, _) = CreateWindow();
        numericUpDown.Value = 0.25m;
        RepeatButton decrease = SpinButtons(numericUpDown).First(b => b.Name?.Contains("ecrease") == true);
        Click(window, decrease);
        numericUpDown.Value.Should().Be(0m);

        Click(window, decrease);
        numericUpDown.Value.Should().Be(0m);
        window.Close();
    }

    [AvaloniaFact]
    public void FocusIsOnVideoImageAfterIncreaseClickRelease() {
        (MainWindow window, NumericUpDown numericUpDown, Image image) = CreateWindow();
        numericUpDown.Value = 1;
        RepeatButton increase = SpinButtons(numericUpDown).First(b => b.Name?.Contains("ncrease") == true);

        Click(window, increase);

        object? focused = window.FocusManager?.GetFocusedElement();
        focused.Should().BeSameAs(image, "focus must return to the video buffer after the click");
        window.Close();
    }

    [AvaloniaFact]
    public void KeyPressAfterClickIsNotSwallowedByTheControl() {
        (MainWindow window, NumericUpDown numericUpDown, _) = CreateWindow();
        numericUpDown.Value = 1;
        RepeatButton increase = SpinButtons(numericUpDown).First(b => b.Name?.Contains("ncrease") == true);
        Click(window, increase);

        bool handledInsideControl = false;
        numericUpDown.KeyDown += (_, e) => {
            if (e.Handled) {
                handledInsideControl = true;
            }
        };
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Dispatcher.UIThread.RunJobs();

        object? focused = window.FocusManager?.GetFocusedElement();
        focused.Should().NotBeOfType<TextBox>("no keyboard focus may rest inside the control");
        handledInsideControl.Should().BeFalse("the control must not swallow keys");
        window.Close();
    }
}
