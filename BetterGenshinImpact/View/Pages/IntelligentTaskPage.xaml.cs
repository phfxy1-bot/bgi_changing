using System.Windows.Controls;
using BetterGenshinImpact.ViewModel.Pages;

namespace BetterGenshinImpact.View.Pages;

public partial class IntelligentTaskPage : UserControl
{
    public IntelligentTaskPage(IntelligentTaskPageViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
    }
}
