using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace EveConsole.Mobile;

public class PhoneApp : Application
{
    /// <summary>Set by the program around it before it starts.</summary>
    public static IPhone? Phone { get; set; }

    public PhoneViewModel? Model { get; private set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (Phone is { } phone)
        {
            Model = new(phone);
            // Android makes the screen anew when it likes, and it is the same app behind it.
            if (ApplicationLifetime is IActivityApplicationLifetime android) android.MainViewFactory = MainView;
            else if (ApplicationLifetime is ISingleViewApplicationLifetime single) single.MainView = MainView();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private Control MainView() => new PhoneView { DataContext = Model };
}
