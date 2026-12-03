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

using System.Globalization;
using System.Linq;

using Xunit;

/// <summary>
/// Regression tests for the Time Modifier NumericUpDown of the main window: spin clicks step the value
/// by 0.25, the field has a fixed width so the spin buttons do not move as the value changes, typing a
/// number into the field works while focus is inside it, Enter or Escape commits by returning focus to
/// the video Image, and a spin click returns focus to the video Image after the pointer is released.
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

    private static RepeatButton IncreaseButton(Visual control) =>
        control.GetVisualDescendants().OfType<RepeatButton>().First(b => b.Name?.Contains("ncrease") == true);

    private static RepeatButton DecreaseButton(Visual control) =>
        control.GetVisualDescendants().OfType<RepeatButton>().First(b => b.Name?.Contains("ecrease") == true);

    private static TextBox InnerTextBox(Visual control) =>
        control.GetVisualDescendants().OfType<TextBox>().First();

    private static Point CenterInWindow(Visual visual, Window window) {
        Point center = new(visual.Bounds.Width / 2, visual.Bounds.Height / 2);
        return visual.TranslatePoint(center, window) ?? center;
    }

    private static void Click(Window window, Visual target) {
        Dispatcher.UIThread.RunJobs();
        Point point = CenterInWindow(target, window);
        window.MouseDown(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static object? Focused(Window window) => window.FocusManager?.GetFocusedElement();

    [AvaloniaFact]
    public void OneIncreaseClickStepsValueByQuarter() {
        (MainWindow window, NumericUpDown numericUpDown, _) = CreateWindow();
        numericUpDown.Value = 1;

        Click(window, IncreaseButton(numericUpDown));

        numericUpDown.Value.Should().Be(1.25m);
        window.Close();
    }

    [AvaloniaFact]
    public void ThreeIncreaseClicksAtFixedPositionStepValueByThreeQuarters() {
        (MainWindow window, NumericUpDown numericUpDown, _) = CreateWindow();
        numericUpDown.Value = 1;
        // Compute the position once: the fixed width must keep the buttons under the mouse across steps.
        Dispatcher.UIThread.RunJobs();
        Point point = CenterInWindow(IncreaseButton(numericUpDown), window);

        for (int i = 0; i < 3; i++) {
            window.MouseDown(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        numericUpDown.Value.Should().Be(1.75m);
        window.Close();
    }

    [AvaloniaFact]
    public void DecreaseClickStopsAtZero() {
        (MainWindow window, NumericUpDown numericUpDown, _) = CreateWindow();
        numericUpDown.Value = 0.25m;

        Click(window, DecreaseButton(numericUpDown));
        numericUpDown.Value.Should().Be(0m);

        Click(window, DecreaseButton(numericUpDown));
        numericUpDown.Value.Should().Be(0m);
        window.Close();
    }

    [AvaloniaFact]
    public void SpinButtonsDoNotMoveWhenValueWidthChanges() {
        (MainWindow window, NumericUpDown numericUpDown, _) = CreateWindow();
        decimal[] values = [1m, 1.25m, 10.25m, 1000.75m];
        Rect? firstButtonBounds = null;
        Rect? firstControlBounds = null;
        double firstButtonXInWindow = 0;
        foreach (decimal value in values) {
            numericUpDown.Value = value;
            Dispatcher.UIThread.RunJobs();
            RepeatButton increase = IncreaseButton(numericUpDown);
            Rect bounds = increase.Bounds;
            Point inWindow = increase.TranslatePoint(new Point(0, 0), window) ?? new Point(-1, -1);
            if (firstButtonBounds is null) {
                firstButtonBounds = bounds;
                firstControlBounds = numericUpDown.Bounds;
                firstButtonXInWindow = inWindow.X;
            } else {
                bounds.Width.Should().Be(firstButtonBounds.Value.Width, $"button width must not change at value {value}");
                numericUpDown.Bounds.Width.Should().Be(firstControlBounds!.Value.Width, $"control width must not change at value {value}");
                inWindow.X.Should().Be(firstButtonXInWindow, $"button must not move at value {value}");
            }
        }
        window.Close();
    }

    [AvaloniaFact]
    public void TypingInTheFieldUpdatesValueAndEnterCommitsFocusToImage() {
        (MainWindow window, NumericUpDown numericUpDown, Image image) = CreateWindow();
        numericUpDown.Value = 1;

        Click(window, InnerTextBox(numericUpDown));
        Focused(window).Should().BeOfType<TextBox>("a click into the text area must focus the inner TextBox");

        window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
        Dispatcher.UIThread.RunJobs();
        foreach (char c in 2.5m.ToString(CultureInfo.CurrentCulture)) {
            window.KeyTextInput(c.ToString());
            Dispatcher.UIThread.RunJobs();
        }

        Focused(window).Should().BeOfType<TextBox>("focus must stay in the field while typing");
        numericUpDown.Value.Should().Be(2.5m, "typed text is pushed to Value on each change");

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        Dispatcher.UIThread.RunJobs();

        Focused(window).Should().BeSameAs(image, "Enter must return focus to the video");
        numericUpDown.Value.Should().Be(2.5m);
        window.Close();
    }

    [AvaloniaFact]
    public void EscapeWhileEditingReturnsFocusToImage() {
        (MainWindow window, NumericUpDown numericUpDown, Image image) = CreateWindow();
        numericUpDown.Value = 1;

        Click(window, InnerTextBox(numericUpDown));
        Focused(window).Should().BeOfType<TextBox>();

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();

        Focused(window).Should().BeSameAs(image);
        window.Close();
    }

    [AvaloniaFact]
    public void FocusIsOnVideoImageAfterIncreaseClickReleaseAndKeyPressKeepsIt() {
        (MainWindow window, NumericUpDown numericUpDown, Image image) = CreateWindow();
        numericUpDown.Value = 1;

        Click(window, IncreaseButton(numericUpDown));

        Focused(window).Should().BeSameAs(image, "focus must return to the video buffer after a spin click");

        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Dispatcher.UIThread.RunJobs();

        Focused(window).Should().BeSameAs(image, "keys must not move focus back into the control");
        window.Close();
    }
}
