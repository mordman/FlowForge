// Список сценариев (§6): CollectionView + RefreshView; тап → редактор.
using FlowForge.ClientCore;
using Microsoft.Maui.Controls;

namespace FlowForge.Maui.Pages;

public sealed class WorkflowsPage : ContentPage
{
    private readonly ListView _list;

    public WorkflowsPage()
    {
        Title = Localization.T("nav.workflows");
        var refresh = new RefreshView();
        _list = new ListView(ListViewCachingStrategy.RecycleElement)
        {
            ItemTemplate = new DataTemplate(() => BuildItemTemplate()),
            IsPullToRefreshEnabled = false,
            HasUnevenRows = true,
            SeparatorVisibility = SeparatorVisibility.Default,
        };
        _list.Refreshing += (_, _) => _list.IsRefreshing = false;
        _list.ItemSelected += async (_, e) =>
        {
            if (e.SelectedItem is WorkflowListItem wf)
            {
                _list.SelectedItem = null;
                await Navigation.PushAsync(new EditorPage(wf.Id));
            }
        };
        refresh.Content = _list;
        refresh.Command = new Command(async () => await LoadAsync());
        Content = refresh;
    }

    private static View BuildItemTemplate()
    {
        var title = new Label { FontAttributes = FontAttributes.Bold, FontSize = 16 };
        title.SetBinding(Label.TextProperty, "Name");
        var sub = new Label { FontSize = 12, TextColor = Colors.Gray };
        sub.SetBinding(Label.TextProperty, "Id");
        return new ViewCell
        {
            View = new VerticalStackLayout { Padding = 10, Children = { title, sub } },
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var workflows = await AppState.Client.ListWorkflowsAsync();
            MainThread.BeginInvokeOnMainThread(() => _list.ItemsSource = workflows);
        }
        catch (Exception ex)
        {
            MainThread.BeginInvokeOnMainThread(() =>
                DisplayAlert("FlowForge", $"{Localization.T("err.network")}: {ex.Message}", "OK"));
        }
    }
}
