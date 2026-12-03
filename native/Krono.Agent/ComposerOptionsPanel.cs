using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Krono_Agent;

// Let the project and model labels set their preferred widths, then shrink them evenly.
sealed class ComposerOptionsPanel : Panel
{
    const double Spacing = 5;
    const double PickerWidthFloor = 56;
    readonly List<(Control Control, double Width, bool IsPicker)> options = new(5);

    protected override Size MeasureOverride(Size available)
    {
        options.Clear();
        foreach (var control in Children.OfType<Control>()) {
            if (control.Visibility == Visibility.Collapsed) continue;
            var isPicker = control is Button;
            if (isPicker) control.Measure(new Size(double.PositiveInfinity, available.Height));
            options.Add((control, isPicker ? control.DesiredSize.Width : control.MaxWidth, isPicker));
        }

        var width = 0d;
        var height = 0d;
        var (gap, pickerReduction, scale) = Fit(available.Width);
        foreach (var (control, preferredWidth, isPicker) in options) {
            var slot = WidthFor(preferredWidth, isPicker, pickerReduction, scale);
            if (!isPicker || slot < preferredWidth)
                control.Measure(new Size(slot, available.Height));
            width += slot;
            height = Math.Max(height, control.DesiredSize.Height);
        }
        return new Size(Math.Min(available.Width, width + gap * Math.Max(0, options.Count - 1)), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (gap, pickerReduction, scale) = Fit(finalSize.Width);
        var x = 0d;
        foreach (var (control, preferredWidth, isPicker) in options) {
            var width = WidthFor(preferredWidth, isPicker, pickerReduction, scale);
            control.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width + gap;
        }
        return finalSize;
    }

    (double Gap, double PickerReduction, double Scale) Fit(double available)
    {
        var gaps = Spacing * Math.Max(0, options.Count - 1);
        var preferred = 0d;
        var totalCapacity = 0d;
        var smallestCapacity = double.PositiveInfinity;
        foreach (var (_, width, isPicker) in options) {
            preferred += width;
            if (!isPicker) continue;
            var capacity = Math.Max(0, width - PickerWidthFloor);
            totalCapacity += capacity;
            smallestCapacity = Math.Min(smallestCapacity, capacity);
        }
        var shortage = Math.Max(0, preferred + gaps - available);
        if (shortage <= totalCapacity) {
            // Split the loss evenly, with any unused share going to the longer label.
            var loss = Math.Max(shortage / 2, shortage - smallestCapacity);
            return (Spacing, loss, 1);
        }
        var remaining = preferred + gaps - totalCapacity;
        var scale = available / remaining;
        return (Spacing * scale, double.PositiveInfinity, scale);
    }

    static double WidthFor(double width, bool isPicker, double reduction, double scale) =>
        (isPicker ? width - Math.Min(reduction, Math.Max(0, width - PickerWidthFloor)) : width) * scale;
}
