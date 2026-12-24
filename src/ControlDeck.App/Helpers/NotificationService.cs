using ControlDeck.Core.Localization;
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
    public const string ActionUpdateNow = "updateNow";
    public const string ActionUpdateTomorrow = "updateTomorrow";
    public const string ActionUpdateSkip = "updateSkip";

    private const string LateNightToastTag = "late_night_10s";
    private const string ToastGroup = "ControlDeck";

    private readonly AppLogger _logger;
    private CancellationTokenSource? _lateNightDismissCts;
    private bool _registered;
    private bool _disposed;

    public event EventHandler? Extend15MinutesRequested;
    public event EventHandler? CancelTimerRequested;
    public event EventHandler? CancelSmartShutdownRequested;
    public event EventHandler? LateNightAcceptRequested;
    public event EventHandler? LateNightDeclineRequested;
    public event EventHandler? LateNightNeverRequested;
    public event EventHandler? UpdateNowRequested;
    public event EventHandler? UpdateTomorrowRequested;
    public event EventHandler? UpdateSkipRequested;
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
        string fallbackText = Loc.Pick(
            $"До действия «{actionName}» осталась 1 минута. Вы можете продлить таймер на +15 мин или отменить.",
            $"1 minute left before {actionName}. Extend by 15 min or cancel.");

        if (!_registered)
        {
            FallbackAlertRaised?.Invoke(this, fallbackText);
            return;
        }

        try
        {
            var notification = new AppNotificationBuilder()
                .AddArgument("action", "open")
                .AddText(Loc.Pick($"Пульт управления — {actionName} через 1 мин", $"Control Deck — {actionName} in 1 min"))
                .AddText(Loc.Pick("Нажмите, чтобы продлить таймер на 15 минут или отменить действие.", "Choose to extend by 15 minutes or cancel."))
                .AddButton(new AppNotificationButton(Loc.Pick("+15 мин", "+15 min"))
                    .AddArgument("action", ActionExtend15))
                .AddButton(new AppNotificationButton(Loc.Pick("Отменить", "Cancel"))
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
        string fallbackText = Loc.Pick(
            $"Задачи завершены! ПК выполнит «{actionName}» через {state.WarningSecondsRemaining} сек.",
            $"Tasks complete! Your PC will run {actionName} in {state.WarningSecondsRemaining}s.");

        if (!_registered)
        {
            FallbackAlertRaised?.Invoke(this, fallbackText);
            return;
        }

        try
        {
            var notification = new AppNotificationBuilder()
                .AddArgument("action", "open")
                .AddText(Loc.Pick($"Умное выключение — {actionName} через {state.WarningSecondsRemaining} сек", $"Smart shutdown — {actionName} in {state.WarningSecondsRemaining}s"))
                .AddText(Loc.Pick("Отслеживаемые процессы завершились. Нажмите «Отменить», чтобы прервать.", "Tracked tasks have finished. Select Cancel to stop."))
                .AddButton(new AppNotificationButton(Loc.Pick("Отменить", "Cancel"))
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
        string body = Loc.Pick(
            $"Идёт {category} ({primaryActivity.DisplayTitle}). Лучше пойти спать, а процесс завершится сам — включить умное выключение?",
            $"Active {category} ({primaryActivity.DisplayTitle}). Get some rest — your task will finish on its own. Enable smart shutdown?");
        string fallbackText = Loc.Pick(
            $"Вы заработались — пора отдохнуть. {body}",
            $"Working late — time to rest. {body}");

        if (!_registered)
        {
            FallbackAlertRaised?.Invoke(this, fallbackText);
            return;
        }

        try
        {
            var acceptButton = new AppNotificationButton(Loc.Pick("Включить умное выключение", "Enable smart shutdown"))
                .SetButtonStyle(AppNotificationButtonStyle.Success)
                .AddArgument("action", ActionLateNightAccept);

            var notification = new AppNotificationBuilder()
                .AddArgument("action", "open")
                .MuteAudio()
                .SetDuration(AppNotificationDuration.Long)
                .SetTag(LateNightToastTag)
                .SetGroup(ToastGroup)
                .AddText(Loc.Pick("Вы засиделись — пора отдохнуть", "Up late — time to rest"))
                .AddText(body)
                .AddButton(acceptButton)
                .AddButton(new AppNotificationButton(Loc.Pick("Отказаться", "Dismiss"))
                    .AddArgument("action", ActionLateNightDecline))
                .AddButton(new AppNotificationButton(Loc.Pick("Больше не предлагать", "Don't ask again"))
                    .AddArgument("action", ActionLateNightNever))
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
            ScheduleLateNightAutoDismiss(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(NotificationService), "Не удалось показать ночное предложение через AppNotification.", ex);
            FallbackAlertRaised?.Invoke(this, fallbackText);
        }
    }

    private void ScheduleLateNightAutoDismiss(TimeSpan duration)
    {
        _lateNightDismissCts?.Cancel();
        _lateNightDismissCts?.Dispose();
        var cts = new CancellationTokenSource();
        _lateNightDismissCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(duration, cts.Token).ConfigureAwait(false);
                if (_registered && !cts.IsCancellationRequested)
                {
                    await AppNotificationManager.Default.RemoveByTagAndGroupAsync(LateNightToastTag, ToastGroup);
                }
            }
            catch (OperationCanceledException)
            {
                // Dismissed or replaced early.
            }
            catch (Exception ex)
            {
                _logger.Warning(nameof(NotificationService), "Не удалось автоматически убрать ночное уведомление через 10 сек.", ex);
            }
        });
    }

    public void ShowLowBatterySleepNotice(BatteryStatusInfo info)
    {
        string text = Loc.Pick(
            $"Заряд батареи упал до {info.ChargePercent}%. Ноутбук переходит в спящий режим для защиты от разряда.",
            $"Battery dropped to {info.ChargePercent}%. Entering sleep mode to protect your laptop.");
        if (!_registered)
        {
            FallbackAlertRaised?.Invoke(this, text);
            return;
        }

        try
        {
            var notification = new AppNotificationBuilder()
                .AddArgument("action", "open")
                .AddText(Loc.Pick("Низкий заряд батареи — переход в сон", "Low battery — entering sleep"))
                .AddText(text)
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(NotificationService), "Не удалось показать уведомление о низком заряде батареи.", ex);
        }
    }

    public void ShowUpdateAvailable(UpdateReleaseInfo release)
    {
        string title = Loc.Pick(
            $"Доступно обновление {release.TagName}",
            $"Update {release.TagName} is available");
        string body = Loc.Pick(
            "Вышла новая версия Пульта управления на GitHub. Установить сейчас или напомнить завтра?",
            "A new version of Control Deck is available on GitHub. Install now or be reminded tomorrow?");

        if (!_registered)
        {
            FallbackAlertRaised?.Invoke(this, $"{title} — {body}");
            return;
        }

        try
        {
            var updateNowBtn = new AppNotificationButton(Loc.Pick("Обновить сейчас", "Update now"))
                .SetButtonStyle(AppNotificationButtonStyle.Success)
                .AddArgument("action", ActionUpdateNow);

            var notification = new AppNotificationBuilder()
                .AddArgument("action", "open")
                .AddText(title)
                .AddText(body)
                .AddButton(updateNowBtn)
                .AddButton(new AppNotificationButton(Loc.Pick("Напомнить завтра", "Remind tomorrow"))
                    .AddArgument("action", ActionUpdateTomorrow))
                .AddButton(new AppNotificationButton(Loc.Pick("Пропустить", "Skip"))
                    .AddArgument("action", ActionUpdateSkip))
                .BuildNotification();

            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(NotificationService), "Не удалось показать уведомление об обновлении.", ex);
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
            else if (string.Equals(action, ActionUpdateNow, StringComparison.OrdinalIgnoreCase))
            {
                UpdateNowRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (string.Equals(action, ActionUpdateTomorrow, StringComparison.OrdinalIgnoreCase))
            {
                UpdateTomorrowRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (string.Equals(action, ActionUpdateSkip, StringComparison.OrdinalIgnoreCase))
            {
                UpdateSkipRequested?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lateNightDismissCts?.Cancel();
        _lateNightDismissCts?.Dispose();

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
