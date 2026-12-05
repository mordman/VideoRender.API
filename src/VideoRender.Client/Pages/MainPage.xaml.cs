using VideoRender.Client.ViewModels;

namespace VideoRender.Client.Pages;

public partial class MainPage : ContentPage
{
    private readonly MainViewModel _viewModel;

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = viewModel;
    }

    protected override async void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        base.OnNavigatedFrom(args);
        // Останавливаем воспроизведение при уходе со страницы.
        VideoPlayer.Stop();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        VideoPlayer.Handler?.DisconnectHandler();
    }
}
