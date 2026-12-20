using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;

namespace BDM.Desktop;

public sealed partial class XamlProbeWindow : Window
{
    public XamlProbeWindow()
    {
        App.WriteStartupDiagnostic("XamlProbeWindow constructor entered; loading a minimal XAML string.");
        try
        {
            Title = "BDM XAML Probe";
            Content = (UIElement)XamlReader.Load("<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><TextBlock Text=\"Dynamic XAML loaded\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" /></Grid>");
            App.WriteStartupDiagnostic("Minimal dynamic XAML loaded successfully.");
            DiagnoseDynamicXamlCandidates();
        }
        catch (Exception exception)
        {
            App.WriteStartupDiagnostic($"Minimal dynamic XAML failed: {App.DescribeStartupException(exception)}");
            throw;
        }
    }

    private static void DiagnoseDynamicXamlCandidates()
    {
        const string ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        const string xns = "http://schemas.microsoft.com/winfx/2006/xaml";
        var candidates = new Dictionary<string, string>
        {
            ["Grid background"] = $"<Grid xmlns=\"{ns}\" Background=\"#FF07182D\" />",
            ["Grid RequestedTheme"] = $"<Grid xmlns=\"{ns}\" RequestedTheme=\"Dark\" />",
            ["Grid resources"] = $"<Grid xmlns=\"{ns}\"><Grid.Resources><Style TargetType=\"TextBlock\"><Setter Property=\"FontFamily\" Value=\"{{StaticResource BDMFontFamily}}\" /></Style></Grid.Resources><TextBlock Text=\"test\" /></Grid>",
            ["Border"] = $"<Grid xmlns=\"{ns}\"><Border /></Grid>",
            ["Button"] = $"<Grid xmlns=\"{ns}\"><Button /></Grid>",
            ["TextBlock"] = $"<Grid xmlns=\"{ns}\"><TextBlock /></Grid>",
            ["TextBox"] = $"<Grid xmlns=\"{ns}\"><TextBox /></Grid>",
            ["ListView"] = $"<Grid xmlns=\"{ns}\"><ListView /></Grid>",
            ["StackPanel"] = $"<Grid xmlns=\"{ns}\"><StackPanel /></Grid>",
            ["ToggleSwitch"] = $"<Grid xmlns=\"{ns}\"><ToggleSwitch /></Grid>",
            ["ComboBox"] = $"<Grid xmlns=\"{ns}\"><ComboBox /></Grid>",
            ["Grid row definitions"] = $"<Grid xmlns=\"{ns}\"><Grid.RowDefinitions><RowDefinition Height=\"58\" /><RowDefinition Height=\"*\" /></Grid.RowDefinitions></Grid>",
            ["Hidden named controls"] = $"<Grid xmlns=\"{ns}\" xmlns:x=\"{xns}\"><Grid Visibility=\"Collapsed\"><TextBlock x:Name=\"sampleText\" /><Button x:Name=\"sampleButton\" /><ToggleSwitch x:Name=\"sampleToggle\" /><ComboBox x:Name=\"sampleCombo\" /><ListView x:Name=\"sampleList\" /></Grid></Grid>",
        };

        foreach (var candidate in candidates)
        {
            App.WriteStartupDiagnostic($"XAML candidate starting: {candidate.Key}.");
            try
            {
                _ = XamlReader.Load(candidate.Value);
                App.WriteStartupDiagnostic($"XAML candidate passed: {candidate.Key}.");
            }
            catch (Exception exception)
            {
                App.WriteStartupDiagnostic($"XAML candidate failed: {candidate.Key}: {App.DescribeStartupException(exception)}");
            }
        }
    }

}
