using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using MyDrawVector.Helpers;
using Windows.UI;

namespace MyDrawVector.Controls;

public sealed partial class ColorSwatchButton : UserControl
{
    private static readonly ResourceLoader SharedResources = new();
    private bool _presetsBuilt;
    private bool _isUpdating;

    public ColorSwatchButton()
    {
        InitializeComponent();
    }

    public event EventHandler<Color>? ColorChanged;

    public string Label
    {
        get => LabelText.Text;
        set
        {
            LabelText.Text = value;
            AutomationProperties.SetName(RootButton, value);
        }
    }

    public Brush? SwatchBrush
    {
        get => SwatchBorder.Background;
        set => SwatchBorder.Background = value;
    }

    public double SwatchOpacity
    {
        get => SwatchBorder.Opacity;
        set => SwatchBorder.Opacity = value;
    }

    public ElementTheme PickerTheme
    {
        get => Picker.RequestedTheme;
        set => Picker.RequestedTheme = value;
    }

    public Color SelectedColor
    {
        get => Picker.Color;
        set
        {
            _isUpdating = true;
            Picker.Color = value;
            _isUpdating = false;
        }
    }

    private void PickerFlyout_Opening(object? sender, object e)
    {
        if (_presetsBuilt)
        {
            return;
        }

        _presetsBuilt = true;
        for (var index = 0; index < FillColorPalette.All.Count; index++)
        {
            var option = FillColorPalette.All[index];
            var name = SharedResources.GetString(option.NameResourceKey);
            var button = new Button
            {
                Width = 32,
                Height = 32,
                Padding = new Thickness(6),
                Tag = option.Id,
                Content = new Border
                {
                    Width = 20,
                    Height = 20,
                    Background = ColorHelper.Brush(ColorHelper.ToHex(option.Color)),
                    CornerRadius = new CornerRadius(4),
                },
            };
            button.Click += PresetButton_Click;
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
            Grid.SetRow(button, index / 8);
            Grid.SetColumn(button, index % 8);
            PresetGrid.Children.Add(button);
        }
    }

    private void PresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } || FillColorPalette.Get(id) is not { } option)
        {
            return;
        }

        SelectedColor = option.Color;
        ColorChanged?.Invoke(this, option.Color);
    }

    private void Picker_ColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_isUpdating)
        {
            return;
        }

        ColorChanged?.Invoke(this, args.NewColor);
    }

    private void CloseFlyout_Click(object sender, RoutedEventArgs e)
    {
        PickerFlyout.Hide();
    }
}
