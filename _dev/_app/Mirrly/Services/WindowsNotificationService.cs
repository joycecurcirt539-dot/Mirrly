using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Mirrly.Services;

public sealed class WindowsNotificationService
{
    private bool _isRegistered;
    private bool _registrationFailed;

    public void TryRegister(ErrorLogService? errorLog = null)
    {
        if (_isRegistered || _registrationFailed)
        {
            return;
        }

        try
        {
            AppNotificationManager.Default.Register();
            _isRegistered = true;
        }
        catch (Exception ex)
        {
            _registrationFailed = true;
            errorLog?.LogError(
                "Windows notifications",
                "Mirrly не смог зарегистрировать системные уведомления Windows.",
                ex);
        }
    }

    public bool TryShow(
        string message,
        InfoBarSeverity severity = InfoBarSeverity.Informational,
        ErrorLogService? errorLog = null)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        if (severity == InfoBarSeverity.Informational)
        {
            return false;
        }

        TryRegister(errorLog);
        if (!_isRegistered)
        {
            return false;
        }

        try
        {
            var title = severity switch
            {
                InfoBarSeverity.Success => "Готово",
                InfoBarSeverity.Warning => "Нужно проверить",
                InfoBarSeverity.Error => "Что-то пошло не так",
                _ => "Mirrly",
            };

            var notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(message)
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
            return true;
        }
        catch (Exception ex)
        {
            errorLog?.LogError(
                "Windows notifications",
                "Mirrly не смог показать системное уведомление Windows.",
                ex,
                details: message);
            return false;
        }
    }
}
