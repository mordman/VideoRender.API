using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;
using VideoRender.Client.ViewModels;

namespace VideoRender.Client;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit()
            .UseMauiCommunityToolkitMediaElement()
            .ConfigureFonts(fonts =>
            {
                // Системные шрифты используются по умолчанию; моноширинный
                // FontFamily="Mono" в Editor разрешается встроенным fallback MAUI.
            });

        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<Pages.MainPage>();

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
