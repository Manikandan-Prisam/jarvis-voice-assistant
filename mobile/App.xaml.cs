namespace JarvisMobile;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Dark;
    }

    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new NavigationPage(new MainPage())
        {
            BarBackgroundColor = Color.FromArgb("#0A0F1A"),
            BarTextColor = Color.FromArgb("#22D3EE"),
        });
}
