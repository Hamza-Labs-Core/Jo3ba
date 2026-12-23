using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MakeItOffline.Avalonia.Exceptions;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Global exception handler for unhandled exceptions
/// </summary>
public class GlobalExceptionHandler
{
    private readonly IErrorTrackingService _errorTrackingService;
    private readonly ILoggerService _logger;

    public GlobalExceptionHandler(
        IErrorTrackingService errorTrackingService,
        ILoggerService logger)
    {
        _errorTrackingService = errorTrackingService;
        _logger = logger;
    }

    /// <summary>
    /// Handle an unhandled exception
    /// </summary>
    public async Task HandleExceptionAsync(Exception exception)
    {
        try
        {
            _logger.LogFatal(exception, "Unhandled exception occurred");

            // Track error in database
            if (exception is MakeItOfflineException makeItOfflineEx)
            {
                await _errorTrackingService.TrackErrorAsync(makeItOfflineEx);
            }
            else
            {
                await _errorTrackingService.TrackGenericErrorAsync(
                    exception,
                    "Unhandled exception");
            }

            // Show error dialog to user
            await ShowErrorDialogAsync(exception);
        }
        catch (Exception ex)
        {
            // Last resort: log to console if everything else fails
            Console.WriteLine($"CRITICAL: Exception handler failed: {ex.Message}");
            Console.WriteLine($"Original exception: {exception.Message}");
        }
    }

    private async Task ShowErrorDialogAsync(Exception exception)
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                ErrorDialogViewModel viewModel;

                if (exception is MakeItOfflineException makeItOfflineEx)
                {
                    viewModel = new ErrorDialogViewModel(makeItOfflineEx);
                }
                else
                {
                    viewModel = new ErrorDialogViewModel(
                        Loc.T("ErrorDialog.UnexpectedError"),
                        Loc.T("ErrorDialog.AnUnexpectedErrorOccurred"),
                        Loc.T("ErrorDialog.UnexpectedErrorSuggestions"),
                        $"{exception.GetType().Name}: {exception.Message}\n\n{exception.StackTrace}");
                }

                var dialog = new ErrorDialog(viewModel);

                if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
                    desktop.MainWindow != null)
                {
                    await dialog.ShowDialog(desktop.MainWindow);
                }
                else
                {
                    dialog.Show();
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to show error dialog");
        }
    }
}
