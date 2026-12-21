using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace ControlDeck.App.Helpers;

public sealed class NotificationService : IDisposable
{
    public const string ActionExtend15 = "extend15";
    public const string ActionCancelTimer = "cancelTimer";
    public const string ActionCancelSmartShutdown = "cancelSmartShutdown";
    public const string ActionLateNightAccept = "lateNightAccept";
    public const string ActionLateNightDecline = "lateNightDecline";
    public const string ActionLateNightNever = "lateNightNever";

    private readonly AppLogger _logger;
    private bool _registered;
    private bool _disposed;

    public event EventHandler? Extend15MinutesRequested;
    public event EventHandler? CancelTimerRequested;
    public event EventHandler? CancelSmartShutdownRequested;
    public event EventHandler? LateNightAcceptRequested;
    public event EventHandler? LateNightDeclineRequested;
    public event EventHandler? LateNightNeverRequested;
    public event EventHandler<string>? FallbackAlertRaised;

    public NotificationService(AppLogger logger)
    {
        _logger = logger;
    }

    public void Initialize()
    {
        try
        {
            var manager = AppNotificationManager.Default;
            manager.NotificationInvoked += OnNotificationInvoked;
            manager.Register();
            _registered = true;
            _logger.Info(nameof(NotificationService), "AppNotificationManager успешно зарегистрирован.");
        }
        catch (Exception ex)
        {
            _registered = false;
            _logger.Warning(nameof(NotificationService), "Тост-уведомления Windows недоступны в текущем окружении; используется встроенное предупреждение.", ex);
        }
    }

    public void ShowTimerOneMinuteWarning(PowerTimerState state)
    {
        string actionName = state.Action.ToDisplayName();
        string fallbackText = $"До действия «{actionName}» осталась 1 минута. Вы можете продлить таймер на +15 мин или отменить.";

        if (!_registered)
        {
            FallbackAlertRaised?.Invoke(this, fallbackText);
            return;
        }

        try
        {
            var notification = new AppNotificationBuilder()
                .AddArgument("action", "open")
                .AddText($"Пульт управления — {actionName} через 1 мин")
                .AddText("Нажмите, чтобы продлить таймер на 15 минут или отменить действие.")
                .AddButton(new AppNotificationButton("+15 мин")
                    .AddArgument("action", ActionExtend15))
                .AddButton(new AppNotificationButton("Отменить")
                    .AddArgument("action", ActionCancelTimer))
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(NotificationService), "Не удалось показать AppNotification.", ex);
            FallbackAlertRaised?.Invoke(this, fallbackText);
        }
    }

    public void ShowSmartShutdownFinalWarning(SmartShutdownState state)
    {
        string actionName = state.TargetAction.ToDisplayName();
        string fallbackText = $"Задачи завершены! ПК выполнит «{actionName}» через {state.WarningSecondsRemaining} сек.";

        if (!_registered)
        {
            FallbackAlertRaised?.Invoke(this, fallbackText);
            return;
        }

        try
        {
            var notification = new AppNotificationBuilder()
                .AddArgument("action", "open")
                .AddText($"Умное выключение — {actionName} через {state.WarningSecondsRemaining} сек")
                .AddText("Отслеживаемые процессы завершились. Нажмите «Отменить», чтобы прервать.")
                .AddButton(new AppNotificationButton("Отменить")
                    .AddArgument("action", ActionCancelSmartShutdown))
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(NotificationService), "Не удалось показать AppNotification для умного выключения.", ex);
            FallbackAlertRaised?.Invoke(this, fallbackText);
        }
    }

    public void ShowLateNightSuggestion(DetectedActivity primaryActivity)
    {
        string category = primaryActivity.Category.ToDisplayName().ToLowerInvariant();
        string body = $"Идёт {category} ({primaryActivity.DisplayTitle}). Лучше пойти спать, а процесс завершится сам — включить умное выключение?";
        string fallbackText = $"Вы заработались — пора отдохнуть. {body}";

        if (!_registered)
        {
            FallbackAlertRaised?.Invoke(this, fallbackText);
            return;
        }

        try
        {
            var acceptButton = new AppNotificationButton("Включить умное выключение")
                .SetButtonStyle(AppNotificationButtonStyle.Success)
                .AddArgument("action", ActionLateNightAccept);

            var notification = new AppNotificationBuilder()
                .AddArgument("action", "open")
                .AddText("Вы заработались — пора отдохнуть")
                .AddText(body)
                .AddButton(acceptButton)
                .AddButton(new AppNotificationButton("Отказаться")
                    .AddArgument("action", ActionLateNightDecline))
                .AddButton(new AppNotificationButton("Больше не предлагать")
                    .AddArgument("action", ActionLateNightNever))
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(NotificationService), "Не удалось показать ночное предложение через AppNotification.", ex);
            FallbackAlertRaised?.Invoke(this, fallbackText);
        }
    }

    public void ShowLowBatterySleepNotice(BatteryStatusInfo info)
    {
        string text = $"Заряд батареи упал до {info.ChargePercent}%. Ноутбук переходит в спящий режим для защиты от разряда.";
        if (!_registered)
        {
            FallbackAlertRaised?.Invoke(this, text);
            return;
        }

        try
        {
            var notification = new AppNotificationBuilder()
                .AddArgument("action", "open")
                .AddText("Низкий заряд батареи — переход в сон")
                .AddText(text)
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(NotificationService), "Не удалось показать уведомление о низком заряде батареи.", ex);
        }
    }

    private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        if (args.Arguments.TryGetValue("action", out var action))
        {
            if (string.Equals(action, ActionExtend15, StringComparison.OrdinalIgnoreCase))
            {
                Extend15MinutesRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (string.Equals(action, ActionCancelTimer, StringComparison.OrdinalIgnoreCase))
            {
                CancelTimerRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (string.Equals(action, ActionCancelSmartShutdown, StringComparison.OrdinalIgnoreCase))
            {
                CancelSmartShutdownRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (string.Equals(action, ActionLateNightAccept, StringComparison.OrdinalIgnoreCase))
            {
                LateNightAcceptRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (string.Equals(action, ActionLateNightDecline, StringComparison.OrdinalIgnoreCase))
            {
                LateNightDeclineRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (string.Equals(action, ActionLateNightNever, StringComparison.OrdinalIgnoreCase))
            {
                LateNightNeverRequested?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_registered)
        {
            try
            {
                AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
                AppNotificationManager.Default.Unregister();
            }
            catch
            {
                // Ignore unregister errors on shutdown.
            }
        }
    }
}
