using HexCasa.Mobile.Pages;
using HexCasa.Mobile.Services;

namespace HexCasa.Mobile;

public partial class App : Application
{
    private readonly ServerProfileStore _store;
    private readonly ConnectionResolver _resolver;

    public App(ServerProfileStore store, ConnectionResolver resolver)
    {
        InitializeComponent();
        _store = store;
        _resolver = resolver;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var active = _store.GetActive();
        Page startPage = active is not null
            ? new DeckWebViewPage(_store, _resolver, active)
            : new ServerSetupPage(_store, _resolver);

        return new Window(new NavigationPage(startPage)
        {
            BarBackgroundColor = Color.FromArgb("#0D0C14"),
            BarTextColor = Colors.White
        });
    }
}
