using System.ComponentModel;
using ControlDeck.Core.Localization;

namespace ControlDeck.App.Helpers;

/// <summary>
/// Live-updating localized string provider for WinUI 3 x:Bind expressions.
/// Raises PropertyChanged(string.Empty) when the active language changes so every open view updates immediately.
/// </summary>
public sealed class AppStrings : INotifyPropertyChanged
{
    public static AppStrings Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    private AppStrings()
    {
        Loc.LanguageChanged += (_, _) => NotifyAllChanged();
    }

    public void NotifyAllChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    private static string L(string ru, string en) => Loc.Pick(ru, en);

    // Window & Tabs
    public string AppTitle => L("Пульт управления", "Control Deck");
    public string TabPower => L("Питание", "Power");
    public string TabWindows => L("Окна и задачи", "Windows & Tasks");
    public string TabHardware => L("Звук и экран", "Audio & Display");
    public string TooltipSettings => L("Параметры пульта", "Control Deck settings");
    public string TooltipHide => L("Скрыть в трей (Esc)", "Hide to tray (Esc)");
    public string TooltipCaffeine => L("Режим «Не спать» активен", "Keep-awake (Caffeine) is active");
    public string TooltipEco => L("Игровой эко-режим: снижен приоритет и освобождена память", "Game eco mode: lowered priority and trimmed memory");
    public string BadgeEco => L("Эко", "Eco");

    // Onboarding
    public string OnboardingDetectingTitle => L("Определяем ваше устройство", "Detecting your device");
    public string SpecCpu => L("Процессор", "Processor");
    public string SpecGpu => L("Видеокарта", "Graphics");
    public string SpecRam => L("Оперативная память", "Memory (RAM)");
    public string SpecStorage => L("Накопители", "Storage");
    public string SpecWindows => L("Система", "Operating system");
    public string SpecLanguage => L("Язык системы", "System language");
    public string OnboardingStartWork => L("Начать работу", "Get started");

    // Power Page
    public string LateNightHeader => L("Вы заработались — пора отдохнуть", "Working late — time to rest");
    public string DontAskAgain => L("Больше не предлагать", "Don't ask again");
    public string EnableSmartShutdown => L("Включить умное выключение", "Enable smart shutdown");
    public string Decline => L("Отказаться", "Dismiss");

    public string InstantActionsHeader => L("Мгновенные действия", "Instant actions");
    public string ActionLock => L("Блокировка", "Lock");
    public string ActionSleep => L("Сон", "Sleep");
    public string ActionHibernate => L("Гибернация", "Hibernate");
    public string ActionSignOut => L("Выход", "Sign out");
    public string ActionRestart => L("Перезагрузка", "Restart");
    public string ActionShutdown => L("Выключение", "Shut down");
    public string TooltipConfirmRequired => L("Запросит подтверждение", "Will ask for confirmation");

    public string SmartShutdownSection => L("Сценарий умного выключения", "Smart shutdown");
    public string SmartIdleTitle => L("Выключение после загрузки / рендера", "Auto-action after download or render");
    public string SmartIdleSubtitle => L("Найдёт активный процесс и выполнит действие после его завершения", "Finds active downloads or rendering and runs the action once finished");
    public string SmartStartButton => L("Выполнить сценарий умного выключения", "Run smart shutdown");
    public string SmartScanningTitle => L("Поиск активных задач…", "Scanning for active tasks…");
    public string SmartScanningSubtitle => L("Проверка загрузок, записи на диск и нагрузки CPU", "Checking downloads, disk write rate and CPU load");
    public string Cancel => L("Отмена", "Cancel");
    public string SmartConfirmTitle => L("Найдены активные процессы — всё верно?", "Active tasks found — looks right?");
    public string SmartConfirmPrefix => L("После подтверждения остальные окна свернутся, а по окончании выполнится: ", "Other windows will minimize, and upon completion will run: ");
    public string SmartConfirmYes => L("Да, запустить", "Yes, start");
    public string TooltipRescan => L("Повторить поиск", "Scan again");
    public string SmartNotFoundTitle => L("Активных процессов не найдено", "No active tasks found");
    public string SmartNotFoundBody => L("Не обнаружено активного скачивания или рендеринга. Установить обычный таймер выключения?", "No active downloads or rendering detected. Would you like to set a regular timer instead?");
    public string SmartSetTimer => L("Установить таймер", "Set timer");
    public string SmartDoNothing => L("Ничего не делать", "Do nothing");
    public string SmartMonitoringTitle => L("Отслеживание активно", "Monitoring active");
    public string SmartCancelButton => L("Отменить умное выключение", "Cancel smart shutdown");
    public string SmartCompletedTitle => L("Процесс завершён!", "Task completed!");
    public string SmartCancelShutdown => L("Отменить выключение", "Cancel action");

    public string TimerPlus15 => L("+15 мин", "+15 min");
    public string TimerCancel => L("Отменить таймер", "Cancel timer");
    public string DelayedTimerSection => L("Отложенный таймер", "Delayed timer");
    public string TimerActionHeader => L("Действие по истечении", "Action when timer ends");
    public string TimerActionSub => L("Уведомление придёт за 1 минуту", "You'll get a 1-minute warning");
    public string Preset15 => L("15 мин", "15 min");
    public string Preset30 => L("30 мин", "30 min");
    public string Preset60 => L("60 мин", "60 min");
    public string Preset120 => L("120 мин", "120 min");
    public string MinutesPlaceholder => L("Минуты", "Minutes");
    public string StartButton => L("Запустить", "Start");

    public string StayAwakeSection => L("Поддержание активности", "Keep awake");
    public string CaffeineHeader => L("Не уходить в сон (Caffeine)", "Keep awake (Caffeine)");
    public string Off => L("Выкл", "Off");
    public string On => L("Вкл", "On");
    public string OneHour => L("1 час", "1 hour");
    public string TwoHours => L("2 часа", "2 hours");
    public string Indefinite => L("Бессрочно", "Indefinitely");
    public string LidKeepAwakeHeader => L("Не засыпать с опущенной крышкой", "Stay awake when lid is closed");

    // Windows Page
    public string WindowManagementSection => L("Управление окнами", "Window management");
    public string SoftCloseTitle => L("Мягкое закрытие всех окон", "Soft-close all windows");
    public string SoftCloseButton => L("Закрыть окна", "Close windows");
    public string HungWindowsHeader => L("Не закрылись (ждут сохранения или зависли)", "Still open (waiting to save or unresponsive)");
    public string ForceKillAll => L("Завершить все", "Force close all");
    public string ForceKill => L("Завершить принудительно", "Force close");
    public string HideListTooltip => L("Скрыть список", "Dismiss list");
    public string RestartExplorerHeader => L("Рестарт Проводника", "Restart Explorer");
    public string RestartExplorerDesc => L("Перезапустить explorer.exe и панель задач", "Restart explorer.exe and the taskbar");
    public string RestartButton => L("Перезапустить", "Restart");

    public string WhitelistHeader => L("Исключения (Whitelist)", "Exclusions (Whitelist)");
    public string WhitelistDesc => L("Процессы, которые не закрываются при мягком закрытии", "Processes skipped during soft-close");
    public string WhitelistPlaceholder => L("Имя процесса (например, chrome или code.exe)", "Process name (e.g., chrome or code.exe)");
    public string AddButton => L("Добавить", "Add");
    public string RemoveWhitelistTooltip => L("Удалить из исключений", "Remove from whitelist");
    public string QuickAddFromOpen => L("Быстро добавить из открытых окон:", "Quick-add from open windows:");
    public string AddToListButton => L("+ В список", "+ Whitelist");

    public string HeavyProcessesSection => L("Тяжёлые процессы", "Heavy processes");
    public string SortByRam => L("По RAM", "By RAM");
    public string SortByCpu => L("По CPU", "By CPU");
    public string RefreshProcessesTooltip => L("Обновить список процессов", "Refresh process list");
    public string TerminateProcessTooltip => L("Завершить процесс", "End process");
    public string MbUnit => L(" МБ", " MB");

    // Hardware Page
    public string AudioSection => L("Аудио-пульт", "Audio");
    public string RefreshAllTooltip => L("Обновить устройства и датчики", "Refresh devices and sensors");
    public string MuteTooltip => L("Включить / выключить звук", "Mute / unmute");
    public string OutputDeviceLabel => L("Устройство вывода", "Output device");
    public string DisplaySection => L("Экран", "Display");
    public string BrightnessTitle => L("Яркость дисплея", "Display brightness");
    public string NightLightHeader => L("Ночной свет", "Night light");
    public string NightLightDesc => L("Тёплая цветовая температура экрана", "Warmer display colors for evening use");
    public string EnergySaverBadge => L("Экономия", "Saver");
    public string PlanSaver => L("Экономия", "Power saver");
    public string PlanBalanced => L("Баланс", "Balanced");
    public string PlanHigh => L("Высокая", "High perf");
    public string TelemetrySection => L("Система сейчас", "System status");

    // Settings Dialog
    public string SettingsTitle => L("Параметры пульта", "Control Deck Settings");
    public string Save => L("Сохранить", "Save");
    public string HotkeySection => L("Глобальный хоткей вызова", "Global toggle hotkey");
    public string CurrentHotkeyPrefix => L("Текущая комбинация: ", "Current shortcut: ");
    public string WindowBehaviorSection => L("Поведение окна", "Window behavior");
    public string HideOnEscHeader => L("Скрывать при нажатии Esc", "Hide when pressing Esc");
    public string HideOnFocusLossHeader => L("Скрывать при потере фокуса", "Hide when focus is lost");
    public string AlwaysOnTopHeader => L("Показывать поверх всех окон", "Always on top");
    public string StartWithWindowsHeader => L("Запускать вместе с Windows (в трее)", "Start with Windows (in tray)");
    public string LateNightToggleHeader => L("Ночные предложения умного выключения (после 23:00)", "Late-night smart shutdown prompts (after 11 PM)");
    public string GameOptToggleHeader => L("Игровой режим (экономия RAM и CPU)", "Game mode (reduce RAM and CPU usage)");
    public string TaskbarAccessSection => L("Доступ из панели задач", "Taskbar access");
    public string PinTrayButton => L("Закрепить значок в панели задач", "Pin icon to taskbar");
    public string SoftCloseWaitHeader => L("Ожидание мягкого закрытия окон (сек)", "Soft-close wait timeout (sec)");
    public string AppearanceSection => L("Оформление и язык", "Appearance & language");
    public string ThemeHeader => L("Тема", "Theme");
    public string ThemeSystem => L("Системная", "System");
    public string ThemeLight => L("Светлая", "Light");
    public string ThemeDark => L("Тёмная", "Dark");
    public string BackdropHeader => L("Материал фона", "Backdrop material");
    public string LanguageHeader => L("Язык интерфейса", "Interface language");
    public string LanguageSystem => L("Системный (авто)", "System (auto)");
    public string DiagnosticsSection => L("Файлы конфигурации и журнал", "Configuration & logs");
    public string OpenConfigFolder => L("Открыть папку настроек и логов", "Open settings and logs folder");
    public string ReplayOnboarding => L("Показать экран определения устройства снова", "Show device detection screen again");

    // OTA Updates
    public string UpdatesSection => L("Обновления (GitHub OTA)", "Updates (GitHub OTA)");
    public string AutoCheckUpdatesHeader => L("Автоматически проверять обновления", "Automatically check for updates");
    public string CheckUpdatesButton => L("Проверить обновления", "Check for updates");
    public string CheckingUpdates => L("Проверяем GitHub…", "Checking GitHub…");
    public string UpdateNowButton => L("Обновить сейчас", "Update now");
    public string RemindTomorrowButton => L("Завтра", "Tomorrow");
    public string SkipVersionButton => L("Пропустить", "Skip");
    public string DownloadingUpdate => L("Загрузка обновления…", "Downloading update…");
    public string CurrentVersionPrefix => L("Текущая версия: ", "Current version: ");

    // VPN
    public string VpnSection => L("VPN", "VPN");
    public string VpnOpenAppTooltip => L("Открыть приложение VPN", "Open VPN app");
    public string VpnNotFound => L("VPN-приложения не найдены", "No VPN apps found");
    public string VpnOpenWindowsSettings => L("Открыть параметры VPN Windows", "Open Windows VPN settings");
}
