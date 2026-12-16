using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Themes.Fluent;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Tells the user why Jo3ba stopped before its window opened (see <see cref="DataFolderStart.Blocked"/>), in a small
/// window of its own on every system. It runs before the log and the app start, so it uses nothing of the app.
/// Without a window (--headless, or when <see cref="SystemShell.IsSuppressed"/>) the text only goes to the error
/// output.
/// </summary>
public static class StartupBlockedMessage
{
    public static void Show(string message, bool headless)
    {
        Console.Error.WriteLine($"Jo3ba: {message}");
        if (headless || SystemShell.IsSuppressed)
            return;

        try
        {
            MessageApp.Text = message;
            AppBuilder.Configure<MessageApp>()
                .UsePlatformDetect()
                .StartWithClassicDesktopLifetime(Array.Empty<string>());
        }
        catch (Exception ex)
        {
            // No display: the text is in the error output
            Console.Error.WriteLine($"Jo3ba: the message could not be shown in a window ({ex.GetType().Name})");
        }
    }

    private sealed class MessageApp : Application
    {
        internal static string Text = string.Empty;

        public override void Initialize()
        {
            Styles.Add(new FluentTheme());
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 80 };
                var window = new Window
                {
                    Title = "Jo3ba",
                    Width = 480,
                    SizeToContent = SizeToContent.Height,
                    CanResize = false,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Content = new StackPanel
                    {
                        Margin = new Thickness(24),
                        Spacing = 20,
                        Children =
                        {
                            new TextBlock { Text = "Jo3ba did not start", FontSize = 18, FontWeight = FontWeight.SemiBold },
                            new SelectableTextBlock { Text = Text, TextWrapping = TextWrapping.Wrap },
                            ok
                        }
                    }
                };
                ok.Click += (_, _) => window.Close();
                desktop.MainWindow = window;
            }

            base.OnFrameworkInitializationCompleted();
        }
    }
}
