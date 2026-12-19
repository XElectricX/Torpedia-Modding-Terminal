using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TorpediaModdingTerminal;

public sealed partial class ConfirmDialog : Window
{
    public bool Confirmed { get; private set; }

    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public ConfirmDialog(string title, string body, string confirmLabel = "Delete") : this()
    {
        Title = title;
        TitleText.Text = title;
        BodyText.Text = body;
        ConfirmBtn.Content = confirmLabel;
    }

    private void OnConfirm(object? sender, RoutedEventArgs e)
    {
        Confirmed = true;
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        Confirmed = false;
        Close();
    }
}
