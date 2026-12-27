// FlowForge MAUI (§6): bootstrap — C#-only (без XAML), переносимая логика в ClientCore.
using FlowForge.ClientCore;

namespace FlowForge.Maui;

public static class MauiProgram
{
    public static MauiApp Create()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        return builder.Build();
    }
}
