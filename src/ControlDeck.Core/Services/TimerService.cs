using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class TimerService : ITimerService
{
    private readonly IPowerService _powerService;
    private readonly AppLogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _sync = new();

    private ITimer? _tickTimer;
    private PowerTimerState _state = PowerTimerState.Inactive;
    private bool _disposed;

    public PowerTimerState CurrentState
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public event EventHandler<PowerTimerState>? StateChanged;
    public event EventHandler<PowerTimerState>? OneMinuteWarning;
    public event EventHandler<OperationResult>? TimerExecuted;

    public TimerService(IPowerService powerService, AppLogger logger, TimeProvider? timeProvider = null)
    {
        _powerService = powerService;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public OperationResult Start(PowerAction action, TimeSpan duration)
    {
        if (duration < TimeSpan.FromSeconds(5))
            return OperationResult.Fail("Укажите время таймера не меньше 1 минуты (или 5 секунд).");

        if (duration > TimeSpan.FromHours(24))
            return OperationResult.Fail("Максимальная длительность таймера — 24 часа.");

        PowerTimerState snapshot;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _tickTimer?.Dispose();

            var now = _timeProvider.GetUtcNow();
            var endsAt = now + duration;
            bool warningAlreadySkipped = duration <= TimeSpan.FromMinutes(1);

            _state = new PowerTimerState(
                IsActive: true,
                Action: action,
                Remaining: duration,
                EndsAt: endsAt,
                WarningSent: warningAlreadySkipped);

            snapshot = _state;
            _tickTimer = _timeProvider.CreateTimer(OnTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }

        _logger.Info(nameof(TimerService), $"Запущен таймер: {action.ToDisplayName()} через {duration}.");
        StateChanged?.Invoke(this, snapshot);
        return OperationResult.Ok(Loc.Pick(
            $"Таймер запущен: {action.ToDisplayName()} через {FormatReadable(duration)}.",
            $"Timer started: {action.ToDisplayName()} in {FormatReadable(duration)}."));
    }

    public OperationResult Extend(TimeSpan additionalTime)
    {
        if (additionalTime <= TimeSpan.Zero)
            return OperationResult.Fail("Время продления должно быть положительным.");

        PowerTimerState snapshot;
        lock (_sync)
        {
            if (!_state.IsActive || _state.EndsAt is null)
                return OperationResult.Fail("Нет активного таймера для продления.");

            var now = _timeProvider.GetUtcNow();
            var newEndsAt = _state.EndsAt.Value + additionalTime;
            var newRemaining = newEndsAt - now;
            if (newRemaining < TimeSpan.Zero)
                newRemaining = additionalTime;

            // Re-arm the 1-minute warning if extended back above 1 minute.
            bool warningSent = newRemaining <= TimeSpan.FromMinutes(1);

            _state = _state with
            {
                EndsAt = newEndsAt,
                Remaining = newRemaining,
                WarningSent = warningSent
            };
            snapshot = _state;
        }

        _logger.Info(nameof(TimerService), $"Таймер продлён на +{additionalTime.TotalMinutes:0} мин.");
        StateChanged?.Invoke(this, snapshot);
        return OperationResult.Ok(Loc.Pick(
            $"Таймер продлён на +{Math.Round(additionalTime.TotalMinutes)} мин.",
            $"Timer extended by +{Math.Round(additionalTime.TotalMinutes)} min."));
    }

    public OperationResult Cancel()
    {
        PowerTimerState snapshot;
        lock (_sync)
        {
            if (!_state.IsActive)
                return OperationResult.Ok("Активный таймер отсутствует.");

            _tickTimer?.Dispose();
            _tickTimer = null;
            _state = PowerTimerState.Inactive;
            snapshot = _state;
        }

        _logger.Info(nameof(TimerService), "Таймер питания отменён пользователем.");
        StateChanged?.Invoke(this, snapshot);
        return OperationResult.Ok(Loc.Pick("Таймер отменён.", "Timer cancelled."));
    }

    private void OnTick(object? _)
    {
        PowerTimerState? stateToEmit = null;
        PowerTimerState? warningToEmit = null;
        PowerAction? actionToExecute = null;

        lock (_sync)
        {
            if (_disposed || !_state.IsActive || _state.EndsAt is null)
                return;

            var now = _timeProvider.GetUtcNow();
            var remaining = _state.EndsAt.Value - now;

            if (remaining <= TimeSpan.Zero)
            {
                actionToExecute = _state.Action;
                _tickTimer?.Dispose();
                _tickTimer = null;
                _state = PowerTimerState.Inactive;
                stateToEmit = _state;
            }
            else
            {
                bool shouldWarn = !_state.WarningSent && remaining <= TimeSpan.FromMinutes(1);
                _state = _state with
                {
                    Remaining = remaining,
                    WarningSent = _state.WarningSent || shouldWarn
                };
                stateToEmit = _state;
                if (shouldWarn)
                    warningToEmit = _state;
            }
        }

        if (stateToEmit is not null)
            StateChanged?.Invoke(this, stateToEmit);

        if (warningToEmit is not null)
        {
            _logger.Info(nameof(TimerService), $"Предупреждение за 1 минуту до {warningToEmit.Action}.");
            OneMinuteWarning?.Invoke(this, warningToEmit);
        }

        if (actionToExecute is not null)
        {
            var result = _powerService.ExecuteAction(actionToExecute.Value);
            TimerExecuted?.Invoke(this, result);
        }
    }

    private static string FormatReadable(TimeSpan ts)
    {
        int totalMinutes = (int)Math.Ceiling(ts.TotalMinutes);
        string minUnit = Loc.Pick("мин", "min");
        string hrUnit = Loc.Pick("ч", "h");
        if (totalMinutes < 60)
            return $"{totalMinutes} {minUnit}";

        int hours = totalMinutes / 60;
        int minutes = totalMinutes % 60;
        return minutes == 0 ? $"{hours} {hrUnit}" : $"{hours} {hrUnit} {minutes} {minUnit}";
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _tickTimer?.Dispose();
            _tickTimer = null;
            _state = PowerTimerState.Inactive;
        }
    }
}
