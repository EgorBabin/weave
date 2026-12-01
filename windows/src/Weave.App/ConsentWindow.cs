using System.Windows;
using System.Windows.Controls;
using Weave.Core.Features;

namespace Weave.App;

/// <summary>"Let {phone} see your screen?" — shown the first time a phone opens the remote screen.</summary>
public sealed class ConsentWindow : Window
{
    public RemoteAccess Result { get; private set; } = RemoteAccess.Deny;

    public ConsentWindow(string deviceName)
    {
        Title = "Weave";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = true;

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.Format("Consent_Title", deviceName), FontSize = 18, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        });
        panel.Children.Add(new TextBlock { Text = Loc.Get("Consent_Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 20) });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(Button("Consent_Deny", RemoteAccess.Deny, false));
        buttons.Children.Add(Button("Consent_View", RemoteAccess.View, false));
        buttons.Children.Add(Button("Consent_Control", RemoteAccess.Control, true));
        panel.Children.Add(buttons);
        Content = panel;
    }

    private Button Button(string key, RemoteAccess value, bool accent)
    {
        var b = new Button { Content = Loc.Get(key), Margin = new Thickness(8, 0, 0, 0), MinWidth = 90 };
        if (accent) b.Style = (Style)Application.Current.FindResource("AccentButtonStyle");
        b.Click += (_, _) => { Result = value; DialogResult = true; };
        return b;
    }
}
