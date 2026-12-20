using HexCasa.Mobile.Models;
using HexCasa.Mobile.Services;

namespace HexCasa.Mobile.Pages;

public partial class ServerSetupPage : ContentPage
{
    private readonly ServerProfileStore _store;
    private readonly ConnectionResolver _resolver;
    private string? _editingId;

    public ServerSetupPage(ServerProfileStore store, ConnectionResolver resolver)
    {
        InitializeComponent();
        _store = store;
        _resolver = resolver;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RenderSavedServers();
    }

    private void RenderSavedServers()
    {
        var profiles = _store.GetAll();
        SavedServersList.Children.Clear();
        SavedServersCard.IsVisible = profiles.Count > 0;

        foreach (var profile in profiles)
        {
            var card = new Border
            {
                BackgroundColor = Color.FromArgb("#0F0E18"),
                Stroke = Color.FromArgb("#2D2B42"),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                Padding = new Thickness(12)
            };

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                RowDefinitions = new RowDefinitionCollection
                {
                    new RowDefinition(GridLength.Auto),
                    new RowDefinition(GridLength.Auto)
                },
                RowSpacing = 6,
                ColumnSpacing = 8
            };

            var info = new VerticalStackLayout { Spacing = 2 };
            info.Children.Add(new Label
            {
                Text = profile.Name,
                FontSize = 14.5,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb("#F8FAFC")
            });
            info.Children.Add(new Label
            {
                Text = profile.SummaryLine,
                FontSize = 11.5,
                TextColor = Color.FromArgb("#94A3B8"),
                LineBreakMode = LineBreakMode.TailTruncation
            });

            var connectBtn = new Button
            {
                Text = "Connect",
                BackgroundColor = Color.FromArgb("#7C3AED"),
                TextColor = Colors.White,
                CornerRadius = 9,
                HeightRequest = 36,
                Padding = new Thickness(14, 0),
                FontSize = 12.5,
                FontAttributes = FontAttributes.Bold
            };
            connectBtn.Clicked += async (_, _) => await OpenProfileAsync(profile);

            var actionsRow = new HorizontalStackLayout { Spacing = 8 };
            var editBtn = new Button
            {
                Text = "Edit",
                BackgroundColor = Color.FromArgb("#232136"),
                TextColor = Color.FromArgb("#E2E8F0"),
                CornerRadius = 8,
                HeightRequest = 30,
                Padding = new Thickness(10, 0),
                FontSize = 11.5
            };
            editBtn.Clicked += (_, _) => LoadForEdit(profile);

            var delBtn = new Button
            {
                Text = "Delete",
                BackgroundColor = Color.FromArgb("#3B1822"),
                TextColor = Color.FromArgb("#F87171"),
                CornerRadius = 8,
                HeightRequest = 30,
                Padding = new Thickness(10, 0),
                FontSize = 11.5
            };
            delBtn.Clicked += (_, _) =>
            {
                _store.Delete(profile.Id);
                if (_editingId == profile.Id) ResetForm();
                RenderSavedServers();
            };

            actionsRow.Children.Add(editBtn);
            actionsRow.Children.Add(delBtn);

            Grid.SetRow(info, 0);
            Grid.SetColumn(info, 0);
            Grid.SetRow(connectBtn, 0);
            Grid.SetColumn(connectBtn, 1);
            Grid.SetRow(actionsRow, 1);
            Grid.SetColumn(actionsRow, 0);
            Grid.SetColumnSpan(actionsRow, 2);

            grid.Children.Add(info);
            grid.Children.Add(connectBtn);
            grid.Children.Add(actionsRow);

            card.Content = grid;
            SavedServersList.Children.Add(card);
        }
    }

    private void LoadForEdit(ServerProfile profile)
    {
        _editingId = profile.Id;
        FormTitleLabel.Text = $"Edit {profile.Name}";
        NameEntry.Text = profile.Name;
        LocalUrlEntry.Text = profile.LocalUrl;
        RemoteUrlEntry.Text = profile.RemoteUrl;
        PreferLanSwitch.IsToggled = profile.PreferLocalLan;
        CancelEditButton.IsVisible = true;
        TestResultBox.IsVisible = false;
    }

    private void ResetForm()
    {
        _editingId = null;
        FormTitleLabel.Text = "Add HexCasa Server";
        NameEntry.Text = string.Empty;
        LocalUrlEntry.Text = string.Empty;
        RemoteUrlEntry.Text = string.Empty;
        PreferLanSwitch.IsToggled = true;
        CancelEditButton.IsVisible = false;
        TestResultBox.IsVisible = false;
    }

    private void OnCancelEditClicked(object? sender, EventArgs e) => ResetForm();

    private async void OnTestClicked(object? sender, EventArgs e)
    {
        var local = ServerProfile.NormalizeUrl(LocalUrlEntry.Text);
        var remote = ServerProfile.NormalizeUrl(RemoteUrlEntry.Text);

        if (string.IsNullOrWhiteSpace(local) && string.IsNullOrWhiteSpace(remote))
        {
            TestResultBox.IsVisible = true;
            TestResultLabel.Text = "Enter at least a Local LAN IP or Remote URL to test.";
            return;
        }

        TestButton.IsEnabled = false;
        TestButton.Text = "Testing...";
        TestResultBox.IsVisible = true;
        TestResultLabel.Text = "Probing /health endpoints...";

        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(local))
        {
            var r = await _resolver.ProbeEndpointAsync(local, TimeSpan.FromSeconds(2));
            lines.Add(r.IsReachable
                ? $"✓ Local LAN: Reachable ({r.LatencyMs} ms){(r.Version is not null ? $" • v{r.Version}" : "")}"
                : $"✗ Local LAN: {r.Error}");
        }
        if (!string.IsNullOrWhiteSpace(remote))
        {
            var r = await _resolver.ProbeEndpointAsync(remote, TimeSpan.FromSeconds(5));
            lines.Add(r.IsReachable
                ? $"✓ Remote: Reachable ({r.LatencyMs} ms){(r.Version is not null ? $" • v{r.Version}" : "")}"
                : $"✗ Remote: {r.Error}");
        }

        TestResultLabel.Text = string.Join("\n", lines);
        TestButton.Text = "Test URLs";
        TestButton.IsEnabled = true;
    }

    private async void OnSaveAndConnectClicked(object? sender, EventArgs e)
    {
        var local = ServerProfile.NormalizeUrl(LocalUrlEntry.Text);
        var remote = ServerProfile.NormalizeUrl(RemoteUrlEntry.Text);

        if (string.IsNullOrWhiteSpace(local) && string.IsNullOrWhiteSpace(remote))
        {
            TestResultBox.IsVisible = true;
            TestResultLabel.Text = "Please enter a Local LAN IP (e.g. 192.168.0.102) or a Remote URL.";
            return;
        }

        var profile = new ServerProfile
        {
            Id = _editingId ?? Guid.NewGuid().ToString("N")[..10],
            Name = string.IsNullOrWhiteSpace(NameEntry.Text) ? "Home Server" : NameEntry.Text.Trim(),
            LocalUrl = local,
            RemoteUrl = remote,
            PreferLocalLan = PreferLanSwitch.IsToggled,
            LastConnectedUtc = DateTime.UtcNow
        };

        _store.Save(profile);
        ResetForm();
        await OpenProfileAsync(profile);
    }

    private async Task OpenProfileAsync(ServerProfile profile)
    {
        _store.SetActive(profile.Id);
        var deckPage = new DeckWebViewPage(_store, _resolver, profile);
        if (Application.Current?.Windows.FirstOrDefault() is Window win)
        {
            win.Page = new NavigationPage(deckPage)
            {
                BarBackgroundColor = Color.FromArgb("#0D0C14"),
                BarTextColor = Colors.White
            };
        }
        else
        {
            await Navigation.PushAsync(deckPage);
        }
    }
}
