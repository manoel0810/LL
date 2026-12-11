using Avalonia;
using Avalonia.Controls;

namespace LL.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Every section opens at its top instead of keeping the previous section's scroll position.
        MainContent.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty)
            {
                MainScroll.Offset = default(Vector);
            }
        };
    }
}
