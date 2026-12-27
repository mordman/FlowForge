// App (§6): Flyout-навигация (RU/EN) — Сценарии/Запуски/Креды/Настройки.
using FlowForge.ClientCore;
using Microsoft.Maui.Controls;

namespace FlowForge.Maui;

public sealed class App : Application
{
    public App()
    {
        var nav = new NavigationMenu();
        MainPage = new FlyoutPage
        {
            Flyout = nav,
            Detail = new NavigationPage(new Pages.WorkflowsPage()),
        };
        nav.ItemSelected += id => ((FlyoutPage)MainPage).Detail =
            new NavigationPage(id switch
            {
                "workflows" => new Pages.WorkflowsPage(),
                "runs" => new Pages.RunsPage(),
                "credentials" => new Pages.CredentialsPage(),
                "settings" => new Pages.SettingsPage(),
                _ => new Pages.WorkflowsPage(),
            });
    }
}

internal sealed class NavigationMenu : ContentPage
{
    private readonly ListView _list;

    public event Action<string> ItemSelected = _ => { };

    public NavigationMenu()
    {
        Title = Localization.T("app.title");
        _list = new ListView(ListViewCachingStrategy.RecycleElement)
        {
            ItemsSource = new[]
            {
                new NavItem("workflows", "nav.workflows"),
                new NavItem("runs", "nav.runs"),
                new NavItem("credentials", "nav.credentials"),
                new NavItem("settings", "nav.settings"),
            },
            ItemTemplate = new DataTemplate(() =>
            {
                var label = new Label { FontSize = 16, Margin = new Thickness(14, 10) };
                label.SetBinding(Label.TextProperty, "Title");
                return new ViewCell { View = label };
            }),
        };
        _list.ItemSelected += (_, e) =>
        {
            if (e.SelectedItem is NavItem item)
            {
                ItemSelected(item.Id);
                _list.SelectedItem = null;
            }
        };
        IconImageSource = null;
        Content = _list;
    }

    private sealed record NavItem(string Id, string Key)
    {
        public string Title => Localization.T(Key);
    }
}
