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
    public string TabHome => L("Главное", "Home");
    public string TabPower => L("Питание", "Power");
    public string TabSystem => L("Система", "System");
    public string TabWindows => L("Система", "System");
    public string TabHardware => L("Главное", "Home");
    public string TooltipSettings => L("Параметры пульта", "Control Deck settings");
    public string TooltipHide => L("Скрыть в трей (Esc)", "Hide to tray (Esc)");
    public string TooltipCaffeine => L("Режим «Не давать ПК уснуть» активен", "Keep PC awake is on");
    public string TooltipEco => L("Игровой эко-режим: снижен приоритет и освобождена память", "Game eco mode: lowered priority and freed memory");
    public string BadgeEco => L("Эко", "Eco");

    // Onboarding
    public string OnboardingDetectingTitle => L("Определяем ваше устройство", "Detecting your device");
    public string SpecCpu => L("Процессор", "Processor");
    public string SpecGpu => L("Видеокарта", "Graphics");
    public string SpecRam => L("Оперативная память", "Memory (RAM)");
    public string SpecStorage => L("Накопители", "Storage");
    public string SpecMonitors => L("Мониторы", "Displays");
    public string SpecWindows => L("Система", "Operating system");
    public string SpecLanguage => L("Язык системы", "System language");
    public string OnboardingStartWork => L("Начать работу", "Get started");

    // Power Page
    public string LateNightHeader => L("Вы заработались — пора отдохнуть", "Working late — time to rest");
    public string DontAskAgain => L("Больше не предлагать", "Don't ask again");
    public string EnableSmartShutdown => L("Включить умное выключение", "Enable smart shutdown");
    public string Decline => L("Отказаться", "Dismiss");

    public string InstantActionsHeader => L("Быстрое питание", "Quick power");
    public string MorePowerActionsHeader => L("Ещё действия", "More actions");
    public string ActionLock => L("Блокировка", "Lock");
    public string ActionSleep => L("Сон", "Sleep");
    public string ActionHibernate => L("Глубокий сон", "Hibernate");
    public string ActionSignOut => L("Выход из аккаунта", "Sign out");
    public string ActionRestart => L("Перезагрузка", "Restart");
    public string ActionShutdown => L("Выключение", "Shut down");
    public string TooltipConfirmRequired => L("Запросит подтверждение", "Will ask for confirmation");

    public string SmartShutdownSection => L("Выключить, когда всё докачается", "Shut down when finished");
    public string SmartIdleTitle => L("Автовыключение после загрузки или работы", "Auto shut down after downloads or tasks");
    public string SmartIdleSubtitle => L("Подождёт окончания загрузки или тяжёлой работы и выполнит действие", "Waits for downloads or heavy tasks to finish, then runs your chosen action");
    public string SmartStartButton => L("Найти активную задачу", "Find active task");
    public string SmartScanningTitle => L("Поиск активных задач…", "Scanning for active tasks…");
    public string SmartScanningSubtitle => L("Проверка загрузок, записи на диск и нагрузки CPU", "Checking downloads, disk activity, and CPU usage");
    public string Cancel => L("Отмена", "Cancel");
    public string SmartConfirmTitle => L("Найдены активные процессы — всё верно?", "Active tasks found — look right?");
    public string SmartConfirmPrefix => L("После подтверждения остальные окна свернутся, а по окончании выполнится: ", "Other windows will minimize. When finished, this will run: ");
    public string SmartConfirmYes => L("Да, запустить", "Yes, start");
    public string TooltipRescan => L("Повторить поиск", "Scan again");
    public string SmartNotFoundTitle => L("Активных процессов не найдено", "No active tasks found");
    public string SmartNotFoundBody => L("Не обнаружено активного скачивания или рендеринга. Установить обычный таймер выключения?", "No active downloads or rendering detected. Set a regular timer instead?");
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

    public string StayAwakeSection => L("Не засыпать", "Stay awake");
    public string CaffeineHeader => L("Не давать ПК уснуть", "Keep PC awake");
    public string Off => L("Выкл", "Off");
    public string On => L("Вкл", "On");
    public string OneHour => L("1 час", "1 hour");
    public string TwoHours => L("2 часа", "2 hours");
    public string Indefinite => L("Всегда", "Always");
    public string LidKeepAwakeHeader => L("Не засыпать при закрытой крышке", "Stay awake when lid is closed");

    // Windows / System Page
    public string WindowManagementSection => L("Окна", "Windows");
    public string QuickHelpSection => L("Скорая помощь", "Quick fixes");
    public string SoftCloseTitle => L("Закрыть все окна", "Close all windows");
    public string SoftCloseButton => L("Закрыть окна", "Close all");
    public string HungWindowsHeader => L("Не закрылись (ждут сохранения или зависли)", "Still open (waiting to save or unresponsive)");
    public string ForceKillAll => L("Завершить все", "Force close all");
    public string ForceKill => L("Завершить принудительно", "Force close");
    public string HideListTooltip => L("Скрыть список", "Dismiss list");
    public string RestartExplorerHeader => L("Перезапустить рабочий стол", "Restart desktop");
    public string RestartExplorerDesc => L("Помогает, если зависла панель задач или меню Пуск", "Fixes a frozen taskbar or Start menu");
    public string RestartButton => L("Перезапустить", "Restart");

    public string WhitelistHeader => L("Не закрывать эти программы", "Keep these apps open");
    public string WhitelistDesc => L("Программы, которые останутся открытыми при закрытии всех окон", "Apps to skip when closing all windows");
    public string WhitelistPlaceholder => L("Название программы (например, chrome)", "App name (e.g., chrome)");
    public string AddButton => L("Добавить", "Add");
    public string RemoveWhitelistTooltip => L("Убрать из списка", "Remove from list");
    public string QuickAddFromOpen => L("Добавить из открытых программ:", "Add from open apps:");
    public string AddToListButton => L("+ Оставить", "+ Keep");

    public string HeavyProcessesSection => L("Что сильнее всего грузит ПК", "Top resource users");
    public string SortByRam => L("По памяти", "By memory");
    public string SortByCpu => L("По процессору", "By CPU");
    public string RefreshProcessesTooltip => L("Обновить список", "Refresh list");
    public string TerminateProcessTooltip => L("Закрыть программу", "Close app");
    public string MbUnit => L(" МБ", " MB");

    // Hardware / Home Page
    public string AudioSection => L("Звук", "Audio");
    public string RefreshAllTooltip => L("Обновить", "Refresh");
    public string MuteTooltip => L("Включить / выключить звук", "Mute / unmute");
    public string OutputDeviceLabel => L("Куда выводить звук", "Sound output");
    public string MicrophoneLabel => L("Микрофон", "Microphone");
    public string MicrophoneMuteTooltip => L("Включить / выключить микрофон", "Mute / unmute microphone");
    public string MicrophoneMutedBadge => L("Выкл", "Muted");
    public string InputDeviceLabel => L("Какой микрофон использовать", "Microphone input");
    public string DisplaySection => L("Экран", "Display");
    public string BrightnessTitle => L("Яркость экрана", "Screen brightness");
    public string NightLightHeader => L("Ночной свет", "Night light");
    public string NightLightDesc => L("Тёплые цвета экрана для глаз вечером", "Warmer screen colors for evening use");
    public string EnergySaverBadge => L("Экономия", "Saver");
    public string PlanSaver => L("Экономия", "Power saver");
    public string PlanBalanced => L("Баланс", "Balanced");
    public string PlanHigh => L("Максимум", "High performance");
    public string TelemetrySection => L("Нагрузка ПК сейчас", "PC load right now");
    public string CpuLabel => L("Процессор", "CPU");
    public string RamLabel => L("Память", "Memory");

    // Settings Dialog
    public string SettingsTitle => L("Параметры пульта", "Control Deck settings");
    public string Save => L("Сохранить", "Save");
    public string HotkeySection => L("Клавиши для открытия пульта", "Shortcut to open Control Deck");
    public string CurrentHotkeyPrefix => L("Текущая комбинация: ", "Current shortcut: ");
    public string WindowBehaviorSection => L("Поведение окна", "Window behavior");
    public string HideOnEscHeader => L("Скрывать при нажатии Esc", "Hide when pressing Esc");
    public string HideOnFocusLossHeader => L("Скрывать при клике вне окна", "Hide when clicking outside");
    public string AlwaysOnTopHeader => L("Показывать поверх всех окон", "Always on top");
    public string StartWithWindowsHeader => L("Запускать вместе с Windows (в трее)", "Start with Windows (in tray)");
    public string LateNightToggleHeader => L("Ночные предложения выключения (после 23:00)", "Late-night shutdown prompts (after 11 PM)");
    public string GameOptToggleHeader => L("Игровой режим (экономия памяти и процессора)", "Game mode (reduce memory and CPU usage)");
    public string ShowMonitorMapSingleHeader => L("Показывать схему окон на 1 мониторе", "Show window map on a single display");
    public string TaskbarAccessSection => L("Значок в панели задач", "Taskbar icon");
    public string PinTrayButton => L("Закрепить значок рядом с часами", "Pin icon near the clock");
    public string SoftCloseWaitHeader => L("Сколько секунд ждать закрытия окон", "Seconds to wait before force close");
    public string AppearanceSection => L("Оформление и язык", "Appearance & language");
    public string ThemeHeader => L("Тема", "Theme");
    public string ThemeSystem => L("Системная", "System");
    public string ThemeLight => L("Светлая", "Light");
    public string ThemeDark => L("Тёмная", "Dark");
    public string BackdropHeader => L("Фон окна", "Window background");
    public string BackdropNormal => L("Обычный", "Standard");
    public string BackdropContrast => L("Контрастный", "Contrast");
    public string LanguageHeader => L("Язык интерфейса", "Interface language");
    public string LanguageSystem => L("Системный (авто)", "System (auto)");
    public string DiagnosticsSection => L("Для поддержки (настройки и логи)", "Support (settings & logs)");
    public string OpenConfigFolder => L("Открыть папку настроек и логов", "Open settings and logs folder");
    public string ReplayOnboarding => L("Показать экран приветствия снова", "Show welcome screen again");

    // OTA Updates
    public string UpdatesSection => L("Обновления программы", "App updates");
    public string AutoCheckUpdatesHeader => L("Автоматически проверять обновления", "Automatically check for updates");
    public string CheckUpdatesButton => L("Проверить обновления", "Check for updates");
    public string CheckingUpdates => L("Проверяем обновления…", "Checking for updates…");
    public string UpdateNowButton => L("Обновить сейчас", "Update now");
    public string RemindTomorrowButton => L("Завтра", "Tomorrow");
    public string SkipVersionButton => L("Пропустить", "Skip");
    public string DownloadingUpdate => L("Загрузка обновления…", "Downloading update…");
    public string CurrentVersionPrefix => L("Текущая версия: ", "Current version: ");

    // VPN
    public string VpnSection => L("Быстрый VPN", "Quick VPN");
    public string VpnSetupTitle => L("Быстрый VPN", "Quick VPN");
    public string VpnSetupSubtitle => L("Нажмите, чтобы найти VPN-приложения на этом ПК", "Click to find VPN apps on this PC");
    public string VpnSetupButton => L("Найти VPN", "Find VPN");
    public string VpnScanningTitle => L("Ищем установленные VPN…", "Scanning for installed VPNs…");
    public string VpnScanningSubtitle => L("Проверяем приложения, процессы и подключения Windows", "Checking apps, running processes, and Windows VPNs");
    public string VpnChooseTitle => L("Выберите VPN для быстрого доступа", "Choose your VPN");
    public string VpnSelectButton => L("Выбрать", "Select");
    public string VpnChangeTooltip => L("Сменить VPN", "Change VPN");
    public string VpnOpenAppTooltip => L("Открыть приложение VPN", "Open VPN app");
    public string VpnNotFound => L("VPN-приложения не найдены", "No VPN apps found");
    public string VpnOpenWindowsSettings => L("Открыть параметры VPN Windows", "Open Windows VPN settings");
    public string VpnRescanButton => L("Искать снова", "Scan again");

    // Network Repair
    public string NetworkRepairHeader => L("Починить интернет", "Fix internet");
    public string NetworkRepairDesc => L("Обновит сетевые настройки и проверит подключение", "Refreshes network settings and checks your connection");
    public string NetworkRepairButton => L("Починить", "Fix now");

    // Monitor & Window Mini-Map
    public string MonitorMapSection => L("Мониторы и окна", "Displays & windows");
    public string MonitorMapHint => L("Тяните окно для переноса • угол для размера • × закрыть", "Drag to move • corner to resize • × to close");
    public string MonitorMapCloseWindowTooltip => L("Закрыть окно", "Close window");
}
