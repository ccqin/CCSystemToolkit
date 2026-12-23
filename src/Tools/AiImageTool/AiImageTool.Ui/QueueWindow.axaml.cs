using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AiImageTool.Ui;

public partial class QueueWindow : Window
{
    public QueueWindow()
    {
        InitializeComponent();
        Closed += (_, _) => { };
    }

    private void Dismiss(object? sender, RoutedEventArgs e) => Close();
}
