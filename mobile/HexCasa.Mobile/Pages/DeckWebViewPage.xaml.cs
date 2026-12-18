using HexCasa.Mobile.Models;
using HexCasa.Mobile.Services;

namespace HexCasa.Mobile.Pages;

public partial class DeckWebViewPage : ContentPage
{
    private readonly ServerProfileStore _store;
    private readonly ConnectionResolver _resolver;
    private readonly ServerProfile _profile;

    private ConnectionMode _activeMode = ConnectionMode.None;
    private string _activeUrl = string.Empty;
    private bool _resolving;

    public DeckWebViewPage(ServerProfileStore store, ConnectionResolver resolver, ServerProfile profile)
    {
        InitializeComponent();
        _store = store;
        _resolver = resolver;
        _profile = profile;
        ServerTitleLabel.Text = profile.Name;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        Connectivity.Current.ConnectivityChanged += OnConnectivityChanged;

        if (string.IsNullOrWhiteSpace(_activeUrl))
        {
            await ResolveAndLoadAsync(showSpinner: true);
        }
        else if (_activeMode == ConnectionMode.Remote && _profile.PreferLocalLan && !string.IsNullOrWhiteSpace(_profile.LocalUrl))
        {
            // Returning to app while on Remote — silently check if we're back on home Wi-Fi!
            await TryUpgradeToLocalLanAsync();
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        Connectivity.Current.ConnectivityChanged -= OnConnectivityChanged;
    }

    private async void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
    {
        if (e.NetworkAccess != NetworkAccess.Internet && e.NetworkAccess != NetworkAccess.Local)
            return;

        var onWifi = e.ConnectionProfiles.Contains(ConnectionProfile.WiFi);

        if (onWifi && _activeMode == ConnectionMode.Remote && _profile.PreferLocalLan && !string.IsNullOrWhiteSpace(_profile.LocalUrl))
        {
            await MainThread.InvokeOnMainThreadAsync(TryUpgradeToLocalLanAsync);
        }
        else if (!onWifi && _activeMode == ConnectionMode.LocalLan && !string.IsNullOrWhiteSpace(_profile.RemoteUrl))
        {
            await MainThread.InvokeOnMainThreadAsync(() => ResolveAndLoadAsync(showSpinner: true));
        }
    }

    private async Task TryUpgradeToLocalLanAsync()
    {
        if (_resolving || string.IsNullOrWhiteSpace(_profile.LocalUrl)) return;
        var probe = await _resolver.ProbeEndpointAsync(_profile.LocalUrl, TimeSpan.FromMilliseconds(1500));
        if (probe.IsReachable)
        {
            _activeMode = ConnectionMode.LocalLan;
            _activeUrl = ServerProfile.NormalizeUrl(_profile.LocalUrl);
            UpdateModeBadge(ConnectionMode.LocalLan, probe.LatencyMs);
            HexWebView.Source = _activeUrl;
        }
    }

    private async Task ResolveAndLoadAsync(bool showSpinner)
    {
        if (_resolving) return;
        _resolving = true;
        ErrorOverlay.IsVisible = false;
        if (showSpinner)
        {
            LoadingOverlay.IsVisible = true;
            LoadingStatusLabel.Text = _profile.PreferLocalLan && !string.IsNullOrWhiteSpace(_profile.LocalUrl)
                ? $"Checking Local LAN ({_profile.LocalUrl})..."
                : $"Connecting to {_profile.Name}...";
        }

        try
        {
            var resolved = await _resolver.ResolveAsync(_profile);
            if (resolved.Success && !string.IsNullOrWhiteSpace(resolved.Url))
            {
                _activeMode = resolved.Mode;
                _activeUrl = resolved.Url;
                UpdateModeBadge(resolved.Mode, resolved.LatencyMs);
                HexWebView.Source = resolved.Url;
            }
            else
            {
                LoadingOverlay.IsVisible = false;
                ErrorOverlay.IsVisible = true;
                ErrorMessageLabel.Text = resolved.StatusMessage;
                UpdateModeBadge(ConnectionMode.None, 0);
            }
        }
        finally
        {
            _resolving = false;
        }
    }

    private void UpdateModeBadge(ConnectionMode mode, int latencyMs)
    {
        switch (mode)
        {
            case ConnectionMode.LocalLan:
                ModePill.BackgroundColor = Color.FromArgb("#143326");
                ModeLabel.TextColor = Color.FromArgb("#34D399");
                ModeLabel.Text = latencyMs > 0 ? $"● LAN {latencyMs}ms" : "● Local LAN";
                break;
            case ConnectionMode.Remote:
                ModePill.BackgroundColor = Color.FromArgb("#281A45");
                ModeLabel.TextColor = Color.FromArgb("#C4B5FD");
                ModeLabel.Text = latencyMs > 0 ? $"● Remote {latencyMs}ms" : "● Remote";
                break;
            default:
                ModePill.BackgroundColor = Color.FromArgb("#3B1822");
                ModeLabel.TextColor = Color.FromArgb("#F87171");
                ModeLabel.Text = "● Offline";
                break;
        }
    }

    private void OnWebViewNavigated(object? sender, WebNavigatedEventArgs e)
    {
        LoadingOverlay.IsVisible = false;
        if (e.Result != WebNavigationResult.Success && string.IsNullOrWhiteSpace(_activeUrl))
        {
            ErrorOverlay.IsVisible = true;
            ErrorMessageLabel.Text = $"Could not load page ({e.Result}).";
        }
    }

    private async void OnReprobeClicked(object? sender, EventArgs e)
    {
        await ResolveAndLoadAsync(showSpinner: true);
    }

    private void OnReloadClicked(object? sender, EventArgs e)
    {
        HexWebView.Reload();
    }

    private void OnServersClicked(object? sender, EventArgs e)
    {
        var setupPage = new ServerSetupPage(_store, _resolver);
        if (Application.Current?.Windows.FirstOrDefault() is Window win)
        {
            win.Page = new NavigationPage(setupPage)
            {
                BarBackgroundColor = Color.FromArgb("#0D0C14"),
                BarTextColor = Colors.White
            };
        }
    }
}
