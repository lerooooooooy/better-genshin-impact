using BetterGenshinImpact.ViewModel.Pages;

namespace BetterGenshinImpact.View.Pages;

public partial class HsrStartPage
{
    private HsrStartPageViewModel ViewModel { get; }

    public HsrStartPage(HsrStartPageViewModel viewModel)
    {
        DataContext = ViewModel = viewModel;
        InitializeComponent();
    }
}
