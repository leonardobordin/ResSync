using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using ResolutionManager.Helpers;
using ResolutionManager.Models;
using ResolutionManager.Native;
using ResolutionManager.Services;

namespace ResolutionManager.ViewModels;

public sealed class MainViewModel : BaseViewModel
{
    // ─── Infrastructure ───────────────────────────────────────────────────────
    private readonly IDisplayService        _displaySvc;
    private readonly IProcessMonitorService _monitorSvc;
    private readonly IConfigurationService  _configSvc;
    private readonly IUpdateService         _updateSvc;
    private readonly IPowerPlanService      _powerSvc;
    private AppConfiguration _config;

    // ─── Observable state ─────────────────────────────────────────────────────
    private ProfileViewModel? _selectedProfile;
    private VibranceTargetOption? _selectedVibranceTarget;
    private string _vibranceMonitorNotice = string.Empty;
    private bool _powerApplied;
    private DisplayResolution? _selectedResolution;
    private DisplayResolution? _selectedExitResolution;
    private DisplayResolution? _currentResolution;
    private DisplayMonitor? _selectedMonitorForProfile;
    private string _statusMessage = "Bem-vindo ao ResSync";
    private string _updateStatusMessage = "Atualizações ainda não verificadas.";
    private bool _isMonitoring;
    private bool _isApplied;
    private bool _resolutionApplied;
    private bool _saturationApplied;
    private int _selectedTabIndex;

    // Settings tab
    private bool _startWithWindows;
    private bool _minimizeToTray;
    private bool _startMinimized;
    private bool _monitorExeAlwaysEnabled;
    private bool _checkForUpdatesOnStartup;
    private bool _suppressSelectionPersistence;

    private readonly record struct SaturationApplyResult(bool AnyApplied, string Message);

    /// <summary>A monitor that Digital Vibrance / Extra Saturation is applied to.</summary>
    private readonly record struct SaturationTarget(string DeviceName, string? StableId, string Label);

    // ─── Constructor ──────────────────────────────────────────────────────────
    public MainViewModel(
        IDisplayService displayService,
        IProcessMonitorService processMonitorService,
        IConfigurationService configurationService,
        IUpdateService updateService,
        IPowerPlanService powerPlanService)
    {
        AppLogger.Info("MainViewModel constructor begin");
        _displaySvc = displayService;
        _monitorSvc = processMonitorService;
        _configSvc  = configurationService;
        _updateSvc  = updateService;
        _powerSvc   = powerPlanService;

        _config = _configSvc.Load();
        _config.AppliedState ??= new AppliedDisplayState();
        AppLogger.Info(
            $"Configuration loaded. Profiles={_config.Profiles.Count}, MonitoringEnabled={_config.MonitoringEnabled}, AlwaysMonitor={_config.MonitorExeAlwaysEnabled}");

        // Load settings
        _startWithWindows        = _config.StartWithWindows;
        _minimizeToTray          = _config.MinimizeToTray;
        _startMinimized          = _config.StartMinimized;
        _monitorExeAlwaysEnabled = _config.MonitorExeAlwaysEnabled;
        _checkForUpdatesOnStartup = _config.CheckForUpdatesOnStartup;

        // Populate monitors and power plans
        RefreshMonitors();
        AppLogger.Info($"Monitors loaded. Count={Monitors.Count}");

        // Populate profiles
        foreach (var p in _config.Profiles)
            Profiles.Add(new ProfileViewModel(p));
        BackfillMonitorStableIds();
        AppLogger.Info($"Profiles loaded. Count={Profiles.Count}");
        RefreshPowerPlans();
        AppLogger.Info($"Power plans loaded. Count={OpenPowerPlans.Count - 1}");

        // Load available resolutions for primary monitor initially
        RefreshResolutions(null);
        AppLogger.Info($"Primary resolutions loaded. Count={AvailableResolutions.Count}, Current={CurrentResolution}");

        // Wire process events
        _monitorSvc.ProcessStarted += HandleProcessStarted;
        _monitorSvc.ProcessStopped += HandleProcessStopped;

        // Commands
        AddProfileCommand    = new RelayCommand(AddProfile);
        RemoveProfileCommand = new RelayCommand(RemoveProfile, () => SelectedProfile is not null);
        BrowseExeCommand     = new RelayCommand(BrowseExe,    () => SelectedProfile is not null);
        SaveCommand          = new RelayCommand(Save);
        ApplyNowCommand      = new RelayCommand(ApplyNow, CanApplyAnything);
        ApplyResolutionCommand = new RelayCommand(ApplyResolutionOnly,
            () => SelectedProfile?.TargetResolution is not null && IsResolutionEditable);
        ApplySaturationCommand = new RelayCommand(ApplySaturationOnly,
            () => SelectedProfile is not null && IsSaturationEditable);
        RevertNowCommand = new RelayCommand(RevertNow,
            () => SelectedProfile is not null && IsApplied);
        RevertResolutionCommand = new RelayCommand(RevertResolutionOnly,
            () => SelectedProfile is not null && _resolutionApplied);
        RevertSaturationCommand = new RelayCommand(RevertSaturationOnly,
            () => SelectedProfile is not null && IsNvidiaAvailable && _saturationApplied);
        ApplyPowerPlanCommand = new RelayCommand(ApplyPowerPlanOnly,
            () => IsPowerPlanEditable);
        RevertPowerPlanCommand = new RelayCommand(RevertPowerPlanOnly,
            () => SelectedProfile is not null && _powerApplied);
        ToggleMonitorCommand = new RelayCommand(ToggleMonitor);
        RedetectMonitorsCommand = new RelayCommand(RedetectMonitors);
        SaveSettingsCommand  = new RelayCommand(SaveSettings);
        FixNvidiaCommand     = new RelayCommand(FixNvidia);
        CheckForUpdatesCommand = new RelayCommand(CheckForUpdatesManually);

        SelectedProfile = Profiles.FirstOrDefault();

        // Apply startup behaviour
        ApplyStartWithWindows(_startWithWindows);

        // Auto-start if persisted
        if (_config.MonitoringEnabled || _config.MonitorExeAlwaysEnabled)
            StartMonitor();

        AppLogger.Info("MainViewModel constructor complete");
    }

    // ─── Collections ──────────────────────────────────────────────────────────
    public ObservableCollection<ProfileViewModel>  Profiles            { get; } = [];
    public ObservableCollection<DisplayResolution> AvailableResolutions { get; } = [];
    public ObservableCollection<DisplayMonitor>    Monitors             { get; } = [];

    /// <summary>Entries of the "monitor affected by Digital Vibrance" picker.</summary>
    public ObservableCollection<VibranceTargetOption> VibranceTargets   { get; } = [];

    /// <summary>Power plans for the "when the app opens" picker (first entry = do not change).</summary>
    public ObservableCollection<PowerPlan> OpenPowerPlans  { get; } = [];

    /// <summary>Power plans for the "when the app closes" picker (first entry = restore previous).</summary>
    public ObservableCollection<PowerPlan> ClosePowerPlans { get; } = [];

    public VibranceTargetOption? SelectedVibranceTarget
    {
        get => _selectedVibranceTarget;
        set
        {
            if (!Set(ref _selectedVibranceTarget, value)) return;
            if (_suppressSelectionPersistence || value is null || SelectedProfile is null) return;

            SelectedProfile.VibranceTargetMode = value.Mode;
            if (value.Mode == VibranceTargetMode.Specific && value.Monitor is not null)
            {
                SelectedProfile.VibranceMonitorDeviceName = value.Monitor.DeviceName;
                SelectedProfile.VibranceMonitorStableId =
                    string.IsNullOrWhiteSpace(value.Monitor.StableId) ? null : value.Monitor.StableId;
            }
            else
            {
                SelectedProfile.VibranceMonitorDeviceName = null;
                SelectedProfile.VibranceMonitorStableId = null;
            }

            UpdateVibranceNotice();
        }
    }

    /// <summary>Explains why Digital Vibrance may not reach the selected monitor(s); empty when fine.</summary>
    public string VibranceMonitorNotice
    {
        get => _vibranceMonitorNotice;
        private set
        {
            if (Set(ref _vibranceMonitorNotice, value))
                OnPropertyChanged(nameof(HasVibranceMonitorNotice));
        }
    }

    public bool HasVibranceMonitorNotice => !string.IsNullOrWhiteSpace(_vibranceMonitorNotice);

    // ─── Bindable Properties ──────────────────────────────────────────────────

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => Set(ref _selectedTabIndex, value);
    }

    public ProfileViewModel? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value)) return;

            OnPropertyChanged(nameof(IsProfileEditable));
            OnPropertyChanged(nameof(IsResolutionEditable));
            OnPropertyChanged(nameof(IsSaturationEditable));
            OnPropertyChanged(nameof(IsMonitorSelectionEditable));

            // Reset UI state, then detect whether this profile is already active.
            SetAppliedState(resolutionApplied: false, saturationApplied: false, powerApplied: false);
            OnPropertyChanged(nameof(ShowVibranceWarning));

            // Sync monitor picker
            RunWithoutSelectionPersistence(() =>
            {
                DisplayMonitor? monitor = ResolveProfileMonitor(value);
                Set(ref _selectedMonitorForProfile, monitor, nameof(SelectedMonitorForProfile));
                if (value is not null
                    && !ProfileTargetsPrimary(value.TargetMonitorStableId, value.TargetMonitorDeviceName)
                    && MonitorMatchesProfile(value, monitor))
                {
                    UpdateProfileMonitorIdentity(value, monitor);
                }

                SyncVibranceTargetSelection();

                // Refresh resolutions for the profile's chosen monitor
                RefreshResolutions(monitor?.DeviceName);
                SyncResolutionSelectionsFromProfile();
                DetectAppliedState(value, monitor?.DeviceName);
            });

            RelayCommand.Refresh();
        }
    }

    public DisplayMonitor? SelectedMonitorForProfile
    {
        get => _selectedMonitorForProfile;
        set
        {
            if (!Set(ref _selectedMonitorForProfile, value)) return;
            if (_suppressSelectionPersistence) return;

            if (SelectedProfile is not null)
                UpdateProfileMonitorIdentity(SelectedProfile, value, clearWhenNull: true);

            // Refresh available resolutions for newly selected monitor
            RunWithoutSelectionPersistence(() => RefreshResolutions(value?.DeviceName));
            SelectedResolution = null;
            SelectedExitResolution = null;
        }
    }

    public DisplayResolution? SelectedResolution
    {
        get => _selectedResolution;
        set
        {
            if (!Set(ref _selectedResolution, value)) return;
            if (_suppressSelectionPersistence) return;

            if (SelectedProfile is not null)
                SelectedProfile.TargetResolution = value;
        }
    }

    public DisplayResolution? SelectedExitResolution
    {
        get => _selectedExitResolution;
        set
        {
            if (!Set(ref _selectedExitResolution, value)) return;
            if (_suppressSelectionPersistence) return;

            if (SelectedProfile is not null)
                SelectedProfile.ExitResolution = value;
        }
    }

    public DisplayResolution? CurrentResolution
    {
        get => _currentResolution;
        private set { Set(ref _currentResolution, value); OnPropertyChanged(nameof(CurrentResolutionText)); }
    }

    public string CurrentResolutionText =>
        CurrentResolution is not null
            ? $"Resolução atual:  {CurrentResolution}"
            : "Resolução atual: desconhecida";

    public string StatusMessage
    {
        get => _statusMessage;
        private set => Set(ref _statusMessage, value);
    }

    public string UpdateStatusMessage
    {
        get => _updateStatusMessage;
        private set => Set(ref _updateStatusMessage, value);
    }

    public bool IsMonitoring
    {
        get => _isMonitoring;
        private set { Set(ref _isMonitoring, value); RelayCommand.Refresh(); }
    }

    /// <summary>True after any manual apply action, enabling the manual revert button.</summary>
    public bool IsApplied
    {
        get => _isApplied;
        private set
        {
            Set(ref _isApplied, value);
            OnPropertyChanged(nameof(IsProfileEditable));
            OnPropertyChanged(nameof(ShowVibranceWarning));
            RelayCommand.Refresh();
        }
    }

    /// <summary>Controls whether the profile config fields are interactive.</summary>
    public bool IsProfileEditable => SelectedProfile is not null;

    public bool IsResolutionEditable => SelectedProfile is not null && !_resolutionApplied;

    public bool IsSaturationEditable => SelectedProfile is not null && IsNvidiaAvailable && !_saturationApplied;

    public bool IsSaturationVisible => IsNvidiaAvailable;

    public bool IsMonitorSelectionEditable => SelectedProfile is not null && !_resolutionApplied && !_saturationApplied;

    /// <summary>True when the profile has an "on open" power plan that is not active yet.</summary>
    public bool IsPowerPlanEditable
        => SelectedProfile is not null
           && !_powerApplied
           && !string.IsNullOrWhiteSpace(SelectedProfile.PowerPlanOnOpen);

    /// <summary>The power plan pickers stay editable unless the plan is currently applied.</summary>
    public bool IsPowerPlanSelectionEditable => SelectedProfile is not null && !_powerApplied;

    // ─── Settings properties ──────────────────────────────────────────────────

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set => Set(ref _startWithWindows, value);
    }

    public bool MinimizeToTray
    {
        get => _minimizeToTray;
        set => Set(ref _minimizeToTray, value);
    }

    public bool StartMinimized
    {
        get => _startMinimized;
        set => Set(ref _startMinimized, value);
    }

    public bool MonitorExeAlwaysEnabled
    {
        get => _monitorExeAlwaysEnabled;
        set => Set(ref _monitorExeAlwaysEnabled, value);
    }

    public bool CheckForUpdatesOnStartup
    {
        get => _checkForUpdatesOnStartup;
        set => Set(ref _checkForUpdatesOnStartup, value);
    }

    public string CurrentAppVersion => _updateSvc.CurrentVersion;

    // ─── Commands ─────────────────────────────────────────────────────────────
    public ICommand AddProfileCommand    { get; }
    public ICommand RemoveProfileCommand { get; }
    public ICommand BrowseExeCommand     { get; }
    public ICommand SaveCommand          { get; }
    public ICommand ApplyNowCommand      { get; }
    public ICommand ApplyResolutionCommand { get; }
    public ICommand ApplySaturationCommand { get; }
    public ICommand RevertNowCommand { get; }
    public ICommand RevertResolutionCommand { get; }
    public ICommand RevertSaturationCommand { get; }
    public ICommand ApplyPowerPlanCommand { get; }
    public ICommand RevertPowerPlanCommand { get; }
    public ICommand ToggleMonitorCommand { get; }
    public ICommand RedetectMonitorsCommand { get; }
    public ICommand SaveSettingsCommand  { get; }
    public ICommand FixNvidiaCommand     { get; }
    public ICommand CheckForUpdatesCommand { get; }

    /// <summary>True when running on a system with NVIDIA NvAPI support.</summary>
    public bool IsNvidiaAvailable => NvApiService.IsAvailable;

    /// <summary>Human-readable NVIDIA status for display in the UI.</summary>
    public string NvApiStatus => NvApiService.IsAvailable
        ? "Digital Vibrance disponível"
        : $"Driver NVIDIA não detectado: {NvApiService.LastError}";

    /// <summary>Shown next to the vibrance toggle when NvAPI is not available.</summary>
    public bool ShowVibranceWarning => false;

    // ─── Command Handlers ─────────────────────────────────────────────────────

    private void AddProfile()
    {
        var model = new AppProfile { Name = "Novo Perfil" };
        var vm = new ProfileViewModel(model);
        Profiles.Add(vm);
        SelectedProfile = vm;
    }

    private void RemoveProfile()
    {
        if (SelectedProfile is null) return;
        Profiles.Remove(SelectedProfile);
        SelectedProfile = Profiles.FirstOrDefault();
        PersistConfig();
    }

    private void BrowseExe()
    {
        if (SelectedProfile is null) return;
        var dlg = new OpenFileDialog
        {
            Filter = "Executável (*.exe)|*.exe",
            Title  = "Selecionar o Executável do Jogo"
        };
        if (dlg.ShowDialog() != true) return;
        SelectedProfile.ExecutablePath = dlg.FileName;
        if (string.IsNullOrWhiteSpace(SelectedProfile.Name) || SelectedProfile.Name == "Novo Perfil")
            SelectedProfile.Name = Path.GetFileNameWithoutExtension(dlg.FileName);
    }

    private void Save()
    {
        PersistConfig();
        StatusMessage = "Configurações salvas!";
    }

    private void ApplyNow()
    {
        if (SelectedProfile is null) return;
        ProfileViewModel profile = SelectedProfile;

        if (!TryResolveProfileDeviceName(profile, out string? deviceName, out string? error))
        {
            StatusMessage = error;
            return;
        }

        bool resolutionOk = false;
        bool resolutionSkippedAsActive = !IsResolutionEditable;
        if (IsResolutionEditable)
            resolutionOk = ApplyResolution(profile, deviceName);

        var saturation = IsNvidiaAvailable
            ? IsSaturationEditable
                ? ApplySaturation(profile, deviceName)
                : new SaturationApplyResult(false, "Saturação: já aplicada")
            : new SaturationApplyResult(false, string.Empty);

        string powerMessage = string.Empty;
        bool powerOk = IsPowerPlanEditable && ApplyPowerPlan(profile.GetModel(), out powerMessage);

        if (resolutionOk) MarkResolutionApplied();
        if (saturation.AnyApplied) MarkSaturationApplied();
        if (powerOk) MarkPowerApplied();

        CurrentResolution = _displaySvc.GetCurrentResolution(deviceName);
        string resolutionInfo = profile.TargetResolution is null
            ? "Resolução: ignorada"
            : resolutionSkippedAsActive
                ? "Resolução: já aplicada"
            : resolutionOk
                ? $"Resolução: {CurrentResolution}"
                : "Resolução falhou";

        var parts = new List<string> { resolutionInfo };
        if (!string.IsNullOrWhiteSpace(saturation.Message)) parts.Add(saturation.Message);
        if (!string.IsNullOrWhiteSpace(powerMessage)) parts.Add(powerMessage);
        StatusMessage = string.Join(" | ", parts);
    }

    private void ApplyResolutionOnly()
    {
        if (SelectedProfile is null) return;

        if (!TryResolveProfileDeviceName(SelectedProfile, out string? deviceName, out string? error))
        {
            StatusMessage = error;
            return;
        }

        bool ok = ApplyResolution(SelectedProfile, deviceName);
        CurrentResolution = _displaySvc.GetCurrentResolution(deviceName);
        if (ok) MarkResolutionApplied();

        StatusMessage = ok
            ? $"Resolução aplicada: {CurrentResolution}"
            : "Não foi possível aplicar a resolução selecionada.";
    }

    private void ApplySaturationOnly()
    {
        if (SelectedProfile is null) return;
        if (!IsNvidiaAvailable)
        {
            StatusMessage = "Saturação disponível apenas em placas NVIDIA.";
            return;
        }

        if (!TryResolveProfileDeviceName(SelectedProfile, out string? deviceName, out string? error))
        {
            StatusMessage = error;
            return;
        }

        var result = ApplySaturation(SelectedProfile, deviceName);
        if (result.AnyApplied)
            MarkSaturationApplied();

        StatusMessage = result.Message;
    }

    private void ApplyPowerPlanOnly()
    {
        if (SelectedProfile is null) return;

        bool ok = ApplyPowerPlan(SelectedProfile.GetModel(), out string message);
        if (ok) MarkPowerApplied();

        StatusMessage = string.IsNullOrWhiteSpace(message)
            ? "Nenhum plano de energia configurado para aplicar."
            : message;
    }

    private void RevertNow()
    {
        if (SelectedProfile is null) return;
        ProfileViewModel profile = SelectedProfile;

        if (!TryResolveProfileDeviceName(profile, out string? deviceName, out string? error))
        {
            StatusMessage = error;
            return;
        }

        _displaySvc.RestoreResolution(deviceName, GetResolutionRestoreTarget(profile));
        if (IsNvidiaAvailable || _saturationApplied)
            RestoreSaturationTargets(profile.GetModel(), deviceName, useFallbackLevel: true);

        RestorePowerPlan(profile.GetModel(), out string powerMessage);

        CurrentResolution = _displaySvc.GetCurrentResolution(deviceName);
        DisplayResolution? restoredResolution = GetResolutionRestoreTarget(profile);
        string status = restoredResolution is not null
            ? $"Resolução aplicada ao reverter: {restoredResolution}"
            : "Configurações revertidas.";
        StatusMessage = string.IsNullOrWhiteSpace(powerMessage) ? status : $"{status} | {powerMessage}";
        ClearAppliedState();
    }

    private void RevertResolutionOnly()
    {
        if (SelectedProfile is null) return;

        if (!TryResolveProfileDeviceName(SelectedProfile, out string? deviceName, out string? error))
        {
            StatusMessage = error;
            return;
        }

        DisplayResolution? restoreTarget = GetResolutionRestoreTarget(SelectedProfile);
        bool ok = _displaySvc.RestoreResolution(deviceName, restoreTarget);
        CurrentResolution = _displaySvc.GetCurrentResolution(deviceName);
        _resolutionApplied = false;
        ClearPersistedAppliedFlag(resolution: true);
        RefreshAppliedState();

        StatusMessage = restoreTarget is not null
            ? $"Resolução aplicada ao reverter: {restoreTarget}"
            : ok
                ? $"Resolução restaurada: {CurrentResolution}"
                : "Nenhuma resolução aplicada para reverter.";
    }

    private void RevertSaturationOnly()
    {
        if (SelectedProfile is null) return;
        if (!IsNvidiaAvailable)
        {
            StatusMessage = "Saturação disponível apenas em placas NVIDIA.";
            return;
        }

        if (!TryResolveProfileDeviceName(SelectedProfile, out string? deviceName, out string? error))
        {
            StatusMessage = error;
            return;
        }

        RestoreSaturationTargets(SelectedProfile.GetModel(), deviceName, useFallbackLevel: true);
        _saturationApplied = false;
        ClearPersistedAppliedFlag(saturation: true);
        RefreshAppliedState();
        StatusMessage = "Saturação revertida.";
    }

    private void RevertPowerPlanOnly()
    {
        if (SelectedProfile is null) return;
        AppProfile model = SelectedProfile.GetModel();

        bool ok = RestorePowerPlan(model, out string message);
        _powerApplied = IsPowerPersistedFor(SelectedProfile);
        RefreshAppliedState();

        StatusMessage = ok
            ? message
            : string.IsNullOrWhiteSpace(message)
                ? "Nenhum plano de energia aplicado para reverter."
                : message;
    }

    private bool CanApplyAnything()
        => SelectedProfile is not null
           && (IsResolutionEditable || IsSaturationEditable || IsPowerPlanEditable);

    private bool ApplyResolution(ProfileViewModel profile, string? deviceName)
    {
        if (profile.TargetResolution is null)
            return false;

        DisplayResolution original = _displaySvc.GetCurrentResolution(deviceName);
        bool ok = _displaySvc.SetResolution(deviceName, profile.TargetResolution);
        if (ok)
            RememberResolutionApplied(profile, deviceName, original);

        return ok;
    }

    // ─── Digital Vibrance / saturation (per target monitor) ───────────────────

    /// <summary>
    /// Applies the profile's Digital Vibrance / Extra Saturation to its vibrance monitor(s)
    /// (same monitor as the resolution, one specific monitor, or all of them).
    /// </summary>
    private SaturationApplyResult ApplySaturation(ProfileViewModel profile, string? resolutionDeviceName)
    {
        if (!IsNvidiaAvailable)
            return new SaturationApplyResult(false, string.Empty);

        AppProfile model = profile.GetModel();
        if (!TryResolveSaturationTargets(model, resolutionDeviceName, out var targets, out string error))
            return new SaturationApplyResult(false, error);

        // Capture the original driver level of every target before touching it.
        var originals = new List<SavedVibranceLevel>();
        foreach (SaturationTarget target in targets)
        {
            if (_displaySvc.GetCurrentVibranceRawLevel(target.DeviceName) is int rawLevel)
            {
                originals.Add(new SavedVibranceLevel
                {
                    DeviceName = target.DeviceName,
                    StableId = target.StableId,
                    RawLevel = rawLevel
                });
            }
        }

        SaturationApplyResult result = ApplySaturationToTargets(model, targets);
        if (result.AnyApplied)
            RememberSaturationApplied(profile, resolutionDeviceName, originals);

        return result;
    }

    private SaturationApplyResult ApplySaturationToTargets(AppProfile profile, IReadOnlyList<SaturationTarget> targets)
    {
        bool vibranceEnabled = profile.DigitalVibrance >= 0;
        bool extraEnabled = profile.ExtraSaturation >= 0;

        var messages = new List<string>();
        bool anyApplied = false;

        foreach (SaturationTarget target in targets)
        {
            SaturationApplyResult result = ApplySaturation(
                target.DeviceName,
                vibranceEnabled,
                vibranceEnabled ? profile.DigitalVibrance : 0,
                extraEnabled,
                extraEnabled ? profile.ExtraSaturation : 0);

            anyApplied |= result.AnyApplied;
            if (string.IsNullOrWhiteSpace(result.Message))
                continue;

            messages.Add(targets.Count > 1 || profile.VibranceTargetMode != VibranceTargetMode.SameAsResolution
                ? $"{target.Label}: {result.Message}"
                : result.Message);
        }

        return new SaturationApplyResult(anyApplied, string.Join(" | ", messages));
    }

    private SaturationApplyResult ApplySaturation(
        string? deviceName,
        bool vibranceEnabled,
        int digitalVibrance,
        bool extraSaturationEnabled,
        int extraSaturation)
    {
        if (!IsNvidiaAvailable)
            return new SaturationApplyResult(false, string.Empty);

        var parts = new List<string>();
        bool anyApplied = false;
        int baseVibrance = vibranceEnabled ? digitalVibrance : 0;
        int extraVibrance = extraSaturationEnabled ? extraSaturation : 0;
        int requestedVibrance = baseVibrance + extraVibrance;
        int effectiveVibrance = Math.Clamp(requestedVibrance, 0, 100);

        _displaySvc.ResetExtraSaturation(deviceName);

        if (vibranceEnabled || extraSaturationEnabled)
        {
            if (!NvApiService.IsAvailable)
            {
                parts.Add("Digital Vibrance indisponível: driver NVIDIA/NvAPI não detectado");
            }
            else if (!_displaySvc.SupportsVibrance(deviceName))
            {
                parts.Add("Digital Vibrance indisponível: este monitor não está ligado à GPU NVIDIA");
            }
            else
            {
                bool vibranceOk = _displaySvc.SetVibrance(deviceName, effectiveVibrance);
                WriteNvApiLog(vibranceOk);
                parts.Add(vibranceOk
                    ? BuildVibranceStatus(baseVibrance, extraVibrance, requestedVibrance, effectiveVibrance)
                    : $"Digital Vibrance não aplicado: {NvApiService.LastError}");
                anyApplied |= vibranceOk;
            }
        }
        else
        {
            _displaySvc.RestoreVibrance(deviceName);
            parts.Add("Digital Vibrance: desligado");
        }

        int beyondDriverLimit = NvApiService.IsAvailable
            ? Math.Max(0, requestedVibrance - effectiveVibrance)
            : extraVibrance;

        if (beyondDriverLimit > 0)
        {
            bool extraOk = _displaySvc.SetExtraSaturation(deviceName, beyondDriverLimit);
            parts.Add(extraOk
                ? $"Extra além do limite: {beyondDriverLimit}%"
                : "Extra além do limite falhou: gamma ramp recusado");
            anyApplied |= extraOk;
        }

        return new SaturationApplyResult(anyApplied, string.Join(" | ", parts));
    }

    /// <summary>
    /// Resolves the monitor(s) the vibrance settings of a profile apply to. The check runs
    /// against the live monitor list: a saved monitor that is not connected is an error,
    /// never silently replaced by another one.
    /// </summary>
    private bool TryResolveSaturationTargets(
        AppProfile profile,
        string? resolutionDeviceName,
        out List<SaturationTarget> targets,
        out string error)
    {
        targets = [];
        error = string.Empty;

        switch (profile.VibranceTargetMode)
        {
            case VibranceTargetMode.All:
                foreach (DisplayMonitor monitor in Monitors)
                    targets.Add(ToSaturationTarget(monitor));

                if (targets.Count == 0)
                    error = "Nenhum monitor detectado para aplicar o Digital Vibrance.";
                return targets.Count > 0;

            case VibranceTargetMode.Specific:
            {
                DisplayMonitor? monitor = ResolveMonitor(
                    profile.VibranceMonitorStableId,
                    profile.VibranceMonitorDeviceName,
                    allowFallback: false);

                if (monitor is null)
                {
                    error = "Monitor do Digital Vibrance não encontrado. Use Redetectar e selecione o monitor novamente.";
                    return false;
                }

                profile.VibranceMonitorDeviceName = monitor.DeviceName;
                if (!string.IsNullOrWhiteSpace(monitor.StableId))
                    profile.VibranceMonitorStableId = monitor.StableId;

                targets.Add(ToSaturationTarget(monitor));
                return true;
            }

            default:
            {
                string? device = _displaySvc.ResolveDeviceName(resolutionDeviceName);
                if (string.IsNullOrWhiteSpace(device))
                {
                    error = "Não foi possível identificar o monitor principal.";
                    return false;
                }

                DisplayMonitor? monitor = Monitors.FirstOrDefault(m =>
                    m.DeviceName.Equals(device, StringComparison.OrdinalIgnoreCase));
                targets.Add(monitor is not null
                    ? ToSaturationTarget(monitor)
                    : new SaturationTarget(device, null, device));
                return true;
            }
        }
    }

    private static SaturationTarget ToSaturationTarget(DisplayMonitor monitor)
        => new(
            monitor.DeviceName,
            string.IsNullOrWhiteSpace(monitor.StableId) ? null : monitor.StableId,
            monitor.ShortLabel);

    /// <summary>
    /// Puts the vibrance (and gamma ramp) of every target monitor back to what it was before
    /// ResSync changed it.
    /// </summary>
    private void RestoreSaturationTargets(AppProfile profile, string? resolutionDeviceName, bool useFallbackLevel)
    {
        if (!IsNvidiaAvailable)
            return;

        if (!TryResolveSaturationTargets(profile, resolutionDeviceName, out var targets, out string error))
        {
            AppLogger.Warn($"Saturation restore: {error}");
            return;
        }

        foreach (SaturationTarget target in targets)
        {
            RestoreVibranceOn(target, useFallbackLevel);
            _displaySvc.ResetExtraSaturation(target.DeviceName);
        }
    }

    private void RestoreVibranceOn(SaturationTarget target, bool useFallbackLevel)
    {
        if (_displaySvc.RestoreVibrance(target.DeviceName))
            return;

        SavedVibranceLevel? saved = FindSavedVibrance(_config.AppliedState, target.DeviceName, target.StableId);
        if (saved is not null && _displaySvc.RestoreVibranceLevel(target.DeviceName, saved.RawLevel))
            return;

        if (useFallbackLevel)
            _displaySvc.SetVibrance(target.DeviceName, 0);
    }

    private static SavedVibranceLevel? FindSavedVibrance(AppliedDisplayState state, string? deviceName, string? stableId)
        => state.OriginalVibranceLevels.FirstOrDefault(level =>
            (!string.IsNullOrWhiteSpace(stableId)
             && !string.IsNullOrWhiteSpace(level.StableId)
             && level.StableId.Equals(stableId, StringComparison.OrdinalIgnoreCase))
            || (string.IsNullOrWhiteSpace(stableId)
                && !string.IsNullOrWhiteSpace(deviceName)
                && string.Equals(level.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)));

    // ─── Power plan ───────────────────────────────────────────────────────────

    private static bool SameGuid(string? left, string? right)
        => Guid.TryParse(left, out Guid a) && Guid.TryParse(right, out Guid b) && a == b;

    private string PowerPlanName(string id)
        => OpenPowerPlans.FirstOrDefault(p => SameGuid(p.Id, id))?.Name ?? id;

    /// <summary>Activates the profile's "on open" power plan, remembering the one to go back to.</summary>
    private bool ApplyPowerPlan(AppProfile profile, out string message)
    {
        message = string.Empty;

        string? target = profile.PowerPlanOnOpen;
        if (string.IsNullOrWhiteSpace(target))
            return false;

        if (!_powerSvc.PlanExists(target))
        {
            message = "Plano de energia ao abrir não encontrado neste computador";
            return false;
        }

        AppliedDisplayState state = _config.AppliedState;
        string? current = _powerSvc.GetActivePlanId();

        bool ok = SameGuid(current, target) || _powerSvc.SetActivePlan(target);
        if (!ok)
        {
            message = "Não foi possível trocar o plano de energia";
            return false;
        }

        // Keep the very first plan as the one to restore, even if another profile takes over.
        if (!state.PowerPlanApplied)
            state.OriginalPowerPlanId = current;

        state.PowerPlanApplied = true;
        state.PowerPlanProfileId = profile.Id;
        state.UpdatedAt = DateTime.Now;
        _configSvc.Save(_config);

        message = $"Plano de energia: {PowerPlanName(target)}";
        return true;
    }

    /// <summary>
    /// Activates the profile's "on close" power plan, or goes back to the plan that was active
    /// before the "on open" plan was applied.
    /// </summary>
    private bool RestorePowerPlan(AppProfile profile, out string message)
    {
        message = string.Empty;

        AppliedDisplayState state = _config.AppliedState;
        bool owner = state.PowerPlanApplied
            && string.Equals(state.PowerPlanProfileId, profile.Id, StringComparison.OrdinalIgnoreCase);
        bool anotherProfileOwnsIt = state.PowerPlanApplied && !owner;

        string? target = null;
        if (!string.IsNullOrWhiteSpace(profile.PowerPlanOnClose))
        {
            // Another profile (still running) set the current plan: do not override it.
            if (anotherProfileOwnsIt)
                return false;

            target = profile.PowerPlanOnClose;
        }
        else if (owner)
        {
            target = state.OriginalPowerPlanId;
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            if (owner) ClearPowerPlanState();
            return false;
        }

        if (!_powerSvc.PlanExists(target))
        {
            if (owner) ClearPowerPlanState();
            message = "Plano de energia ao fechar não encontrado neste computador";
            return false;
        }

        bool ok = SameGuid(_powerSvc.GetActivePlanId(), target) || _powerSvc.SetActivePlan(target);
        if (!ok)
        {
            message = "Não foi possível trocar o plano de energia";
            return false;
        }

        if (owner) ClearPowerPlanState();
        message = $"Plano de energia: {PowerPlanName(target)}";
        return true;
    }

    private void ClearPowerPlanState()
    {
        AppliedDisplayState state = _config.AppliedState;
        state.PowerPlanApplied = false;
        state.PowerPlanProfileId = null;
        state.OriginalPowerPlanId = null;

        if (!state.ResolutionApplied && !state.SaturationApplied)
            _config.AppliedState = new AppliedDisplayState();

        _configSvc.Save(_config);
    }

    private bool IsPowerPersistedFor(ProfileViewModel profile)
    {
        AppliedDisplayState state = _config.AppliedState;
        return state.PowerPlanApplied
               && state.PowerPlanProfileId?.Equals(profile.Id, StringComparison.OrdinalIgnoreCase) == true
               && !string.IsNullOrWhiteSpace(profile.PowerPlanOnOpen)
               && SameGuid(_powerSvc.GetActivePlanId(), profile.PowerPlanOnOpen);
    }

    /// <summary>(Re)loads the installed power plans into both pickers.</summary>
    private void RefreshPowerPlans()
    {
        IReadOnlyList<PowerPlan> plans = _powerSvc.GetPlans();

        OpenPowerPlans.Clear();
        ClosePowerPlans.Clear();
        OpenPowerPlans.Add(new PowerPlan { Id = PowerPlan.NoneId, Name = "Não alterar" });
        ClosePowerPlans.Add(new PowerPlan { Id = PowerPlan.NoneId, Name = "Restaurar o plano anterior" });

        foreach (PowerPlan plan in plans)
        {
            OpenPowerPlans.Add(plan);
            ClosePowerPlans.Add(plan);
        }

        // Keep saved choices visible even when their plan was deleted from Windows.
        foreach (ProfileViewModel profile in Profiles)
        {
            AddMissingPlanEntry(OpenPowerPlans, profile.PowerPlanOnOpen);
            AddMissingPlanEntry(ClosePowerPlans, profile.PowerPlanOnClose);
            profile.RaisePowerPlansChanged();
        }
    }

    private static void AddMissingPlanEntry(ObservableCollection<PowerPlan> list, string id)
    {
        if (string.IsNullOrWhiteSpace(id) || list.Any(p => SameGuid(p.Id, id)))
            return;

        list.Add(new PowerPlan { Id = id, Name = "(plano não encontrado)" });
    }

    private static string BuildVibranceStatus(
        int baseVibrance,
        int extraVibrance,
        int requestedVibrance,
        int effectiveVibrance)
    {
        string status = extraVibrance > 0
            ? $"Digital Vibrance: {baseVibrance}% + Extra: {extraVibrance}% = {effectiveVibrance}%"
            : $"Digital Vibrance: {effectiveVibrance}%";

        if (requestedVibrance > effectiveVibrance)
            status += " (limite do driver)";

        return status;
    }

    private static void WriteNvApiLog(bool vibranceOk)
    {
        string logDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ResSync");
        System.IO.Directory.CreateDirectory(logDir);
        System.IO.File.WriteAllText(
            System.IO.Path.Combine(logDir, "nvapi.log"),
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | IsAvailable={NvApiService.IsAvailable} | ok={vibranceOk} | {NvApiService.LastError}\n");
    }

    private void ToggleMonitor()
    {
        if (IsMonitoring) StopMonitor();
        else              StartMonitor();
    }

    private void SaveSettings()
    {
        _config.StartWithWindows        = _startWithWindows;
        _config.MinimizeToTray          = _minimizeToTray;
        _config.StartMinimized          = _startMinimized;
        _config.MonitorExeAlwaysEnabled = _monitorExeAlwaysEnabled;
        _config.CheckForUpdatesOnStartup = _checkForUpdatesOnStartup;
        ApplyStartWithWindows(_startWithWindows);
        PersistConfig();
        StatusMessage = "Configurações gerais salvas!";
    }

    public async Task CheckForUpdatesOnStartupAsync()
    {
        if (!CheckForUpdatesOnStartup)
            return;

        await CheckForUpdatesAsync(showUpToDateMessage: false);
    }

    private async void CheckForUpdatesManually()
        => await CheckForUpdatesAsync(showUpToDateMessage: true);

    private async Task CheckForUpdatesAsync(bool showUpToDateMessage)
    {
        try
        {
            UpdateStatusMessage = "Verificando atualizações...";
            StatusMessage = "Verificando atualizações...";

            UpdateInfo update = await _updateSvc.CheckForUpdatesAsync();
            if (!update.IsUpdateAvailable)
            {
                UpdateStatusMessage = $"Você está na versão mais recente ({CurrentAppVersion}).";
                StatusMessage = "Nenhuma atualização disponível.";
                if (showUpToDateMessage)
                {
                    MessageBox.Show(
                        $"Você já está usando a versão mais recente do ResSync.\n\nVersão atual: {CurrentAppVersion}",
                        "ResSync — Atualizações",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                return;
            }

            bool canInstall = !string.IsNullOrWhiteSpace(update.InstallerUrl);
            string updateText =
                $"Nova versão disponível: {update.TagName}\n\n" +
                $"Versão atual: {CurrentAppVersion}\n\n" +
                (canInstall
                    ? "Deseja baixar e instalar agora?\nO ResSync será fechado e aberto novamente automaticamente."
                    : "Esta versão não traz o instalador. Deseja abrir a página da versão?");
            UpdateStatusMessage = $"Nova versão disponível: {update.TagName}";
            StatusMessage = $"Atualização disponível: {update.TagName}";

            MessageBoxResult result = MessageBox.Show(
                updateText,
                "ResSync — Atualização disponível",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (result != MessageBoxResult.Yes)
                return;

            if (canInstall)
            {
                await InstallUpdateAsync(update);
                return;
            }

            OpenReleasePage(update);
        }
        catch (Exception ex)
        {
            AppLogger.Exception("Update check failed", ex);
            UpdateStatusMessage = "Não foi possível verificar atualizações.";
            StatusMessage = "Falha ao verificar atualizações.";
            if (showUpToDateMessage)
            {
                MessageBox.Show(
                    $"Não foi possível verificar atualizações agora.\n\n{ex.Message}",
                    "ResSync — Atualizações",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }

    /// <summary>
    /// Downloads the release installer and runs it. The installer replaces the app files and
    /// starts the new version, so this app exits as soon as the installer is running.
    /// </summary>
    private async Task InstallUpdateAsync(UpdateInfo update)
    {
        try
        {
            var progress = new Progress<int>(percent =>
            {
                UpdateStatusMessage = $"Baixando a atualização... {percent}%";
                StatusMessage = UpdateStatusMessage;
            });

            UpdateStatusMessage = "Baixando a atualização...";
            string installerPath = await _updateSvc.DownloadInstallerAsync(update, progress);

            UpdateStatusMessage = "Instalando a atualização...";
            StatusMessage = UpdateStatusMessage;

            if (!_updateSvc.LaunchInstaller(installerPath))
            {
                MessageBox.Show(
                    $"Não foi possível iniciar o instalador.\n\nVocê pode executá-lo manualmente:\n{installerPath}",
                    "ResSync — Atualizações",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            // Closing restores the display/power state and releases the files for the installer.
            ((App)Application.Current).ExitApplication();
        }
        catch (Exception ex)
        {
            AppLogger.Exception("Installing the update failed", ex);
            UpdateStatusMessage = "Falha ao baixar a atualização.";
            StatusMessage = "Falha ao baixar a atualização.";

            MessageBoxResult openPage = MessageBox.Show(
                $"Não foi possível baixar a atualização.\n\n{ex.Message}\n\nDeseja abrir a página da versão para baixar manualmente?",
                "ResSync — Atualizações",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (openPage == MessageBoxResult.Yes)
                OpenReleasePage(update);
        }
    }

    private static void OpenReleasePage(UpdateInfo update)
    {
        if (GitHubUpdateService.OpenUrl(update.ReleaseUrl))
            return;

        MessageBox.Show(
            $"Não foi possível abrir o link automaticamente.\n\nAcesse: {update.ReleaseUrl}",
            "ResSync — Atualizações",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void FixNvidia()
    {
        var result = MessageBox.Show(
            "Isso vai reiniciar o subsistema gráfico da NVIDIA (Win + Ctrl + Shift + B).\n\n" +
            "• A tela vai piscar brevemente\n" +
            "• Programas em tela cheia podem minimizar\n" +
            "• Configurações de vibrance aplicadas serão perdidas\n\n" +
            "Útil quando o Digital Vibrance não é aplicado ou o driver trava.\n\n" +
            "Deseja continuar?",
            "Fix NVIDIA — Reiniciar Driver",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes) return;

        // Win + Ctrl + Shift + B is the built-in Windows 8+ GPU driver reset shortcut.
        // It calls DxgkDdiResetFromTimeout internally — safe, no admin rights needed.
        NativeMethods.keybd_event(NativeMethods.VK_LWIN,    0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_CONTROL, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_SHIFT,   0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_B,       0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_B,       0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_SHIFT,   0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_CONTROL, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_LWIN,    0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);

        StatusMessage = "Driver NVIDIA reiniciado via atalho do sistema.";
    }

    // ─── Monitor Lifecycle ────────────────────────────────────────────────────

    private void StartMonitor()
    {
        AppLogger.Info("StartMonitor requested");
        var active = Profiles
            .Select(p => p.GetModel())
            .Where(p => p.IsEnabled && !string.IsNullOrWhiteSpace(p.ExecutableName))
            .ToList();

        if (active.Count == 0)
        {
            StatusMessage = "Adicione ao menos um perfil com executável para monitorar.";
            return;
        }

        _monitorSvc.StartMonitoring(active);
        AppLogger.Info($"Process monitoring started. ActiveProfiles={active.Count}");
        IsMonitoring  = true;
        StatusMessage = $"Monitorando {active.Count} aplicativo(s)…";
        PersistConfig(monitoringEnabled: true);
    }

    private void StopMonitor()
    {
        AppLogger.Info("StopMonitor requested");
        _monitorSvc.StopMonitoring();
        IsMonitoring  = false;
        StatusMessage = "Monitoramento pausado.";
        PersistConfig(monitoringEnabled: false);
    }

    // ─── Process Event Handlers ───────────────────────────────────────────────

    private void HandleProcessStarted(object? sender, AppProfile profile)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            AppLogger.Info($"Process started: {profile.Name} ({profile.ExecutableName})");
            EnsureMonitorsUpToDate();

            // Power plan first: it does not depend on any monitor being resolved.
            ApplyPowerPlan(profile, out string powerMessage);
            RefreshPowerAppliedFlag();

            if (!TryResolveProfileDeviceName(profile, out string? dev, out string? error))
            {
                StatusMessage = $"[{profile.Name}] {error}";
                return;
            }

            if (profile.TargetResolution is not null)
                _displaySvc.SetResolution(dev, profile.TargetResolution);

            var saturation = new SaturationApplyResult(false, string.Empty);
            if (IsNvidiaAvailable && (profile.DigitalVibrance >= 0 || profile.ExtraSaturation >= 0))
            {
                if (TryResolveSaturationTargets(profile, dev, out var targets, out string saturationError))
                    saturation = ApplySaturationToTargets(profile, targets);
                else
                    saturation = new SaturationApplyResult(false, saturationError);
            }

            CurrentResolution = _displaySvc.GetCurrentResolution(dev);
            var parts = new List<string>();
            if (profile.TargetResolution is not null)
                parts.Add(profile.TargetResolution.ToString());
            if (!string.IsNullOrWhiteSpace(saturation.Message))
                parts.Add(saturation.Message);
            if (!string.IsNullOrWhiteSpace(powerMessage))
                parts.Add(powerMessage);

            StatusMessage = parts.Count == 0
                ? $"[{profile.Name}] aberto"
                : $"[{profile.Name}] aberto → {string.Join(" | ", parts)}";
        });
    }

    private void HandleProcessStopped(object? sender, AppProfile profile)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            AppLogger.Info($"Process stopped: {profile.Name} ({profile.ExecutableName})");
            EnsureMonitorsUpToDate();

            RestorePowerPlan(profile, out string powerMessage);
            RefreshPowerAppliedFlag();

            if (!TryResolveProfileDeviceName(profile, out string? dev, out string? error))
            {
                StatusMessage = string.IsNullOrWhiteSpace(powerMessage)
                    ? $"[{profile.Name}] {error}"
                    : $"[{profile.Name}] {error} | {powerMessage}";
                return;
            }

            _displaySvc.RestoreResolution(dev, profile.ExitResolution);

            if (TryResolveSaturationTargets(profile, dev, out var targets, out _))
            {
                foreach (SaturationTarget target in targets)
                {
                    _displaySvc.RestoreVibrance(target.DeviceName);
                    _displaySvc.ResetExtraSaturation(target.DeviceName);
                }
            }

            CurrentResolution = _displaySvc.GetCurrentResolution(dev);
            string status = profile.ExitResolution is not null
                ? $"[{profile.Name}] fechado → {profile.ExitResolution}"
                : $"[{profile.Name}] fechado → resolução restaurada";
            StatusMessage = string.IsNullOrWhiteSpace(powerMessage) ? status : $"{status} | {powerMessage}";
        });
    }

    /// <summary>Keeps the "power plan applied" UI flag in sync after an automatic change.</summary>
    private void RefreshPowerAppliedFlag()
    {
        bool applied = SelectedProfile is not null && IsPowerPersistedFor(SelectedProfile);
        if (_powerApplied == applied)
            return;

        _powerApplied = applied;
        RefreshAppliedState();
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    public void RedetectMonitors()
        => RedetectMonitors(updateStatus: true);

    public void RefreshDisplayTopology()
        => RedetectMonitors(updateStatus: false);

    private void RedetectMonitors(bool updateStatus)
    {
        var profile = SelectedProfile;
        string? savedProfileMonitor = profile?.TargetMonitorDeviceName;
        string? savedProfileStableId = profile?.TargetMonitorStableId;
        var savedTargetResolution = profile?.TargetResolution;
        var savedExitResolution = profile?.ExitResolution;
        bool matchedSavedMonitor = false;

        RunWithoutSelectionPersistence(() =>
        {
            RefreshMonitors();

            DisplayMonitor? monitor = ResolveProfileMonitor(profile);
            matchedSavedMonitor = MonitorMatchesIdentity(savedProfileStableId, savedProfileMonitor, monitor);
            if (profile is not null
                && matchedSavedMonitor
                && !ProfileTargetsPrimary(savedProfileStableId, savedProfileMonitor))
            {
                UpdateProfileMonitorIdentity(profile, monitor);
            }

            Set(ref _selectedMonitorForProfile, monitor, nameof(SelectedMonitorForProfile));

            if (profile is not null)
                MigrateVibranceMonitorIdentity(profile.GetModel());
            SyncVibranceTargetSelection();

            RefreshResolutions(monitor?.DeviceName);
            SyncResolutionSelectionsFromProfile();
            DetectAppliedState(profile, monitor?.DeviceName);
        });

        if (profile is not null)
        {
            // Preserve the saved profile values exactly. ComboBox collection refreshes
            // can briefly publish null selections, which must not erase the profile.
            if (!matchedSavedMonitor)
            {
                profile.TargetMonitorDeviceName = savedProfileMonitor;
                profile.TargetMonitorStableId = savedProfileStableId;
            }
            profile.TargetResolution = savedTargetResolution;
            profile.ExitResolution = savedExitResolution;
        }

        if (updateStatus)
        {
            RefreshPowerPlans();
            StatusMessage = $"Monitores redetectados: {Monitors.Count} (configurações preservadas)";
        }
    }

    /// <summary>
    /// Re-reads the monitors straight from Windows and refreshes the UI state only when the
    /// topology really changed. Called right before a game is opened/closed so the monitor a
    /// profile points to is always resolved against what is connected at that moment.
    /// </summary>
    private void EnsureMonitorsUpToDate()
    {
        try
        {
            IReadOnlyList<DisplayMonitor> live = _displaySvc.GetMonitors();
            bool same = live.Count == Monitors.Count
                && live.Zip(Monitors, (a, b) =>
                        a.DeviceName.Equals(b.DeviceName, StringComparison.OrdinalIgnoreCase)
                        && a.StableId.Equals(b.StableId, StringComparison.OrdinalIgnoreCase)
                        && a.IsPrimary == b.IsPrimary)
                    .All(match => match);

            if (!same)
            {
                AppLogger.Info("Monitor topology changed since the last scan; refreshing before applying settings.");
                RedetectMonitors(updateStatus: false);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not verify the monitor topology: {ex.Message}");
        }
    }

    /// <summary>Selects, in the vibrance picker, the entry that matches the profile's saved choice.</summary>
    private void SyncVibranceTargetSelection()
    {
        VibranceTargetOption? option = null;

        if (SelectedProfile is ProfileViewModel profile)
        {
            option = profile.VibranceTargetMode switch
            {
                VibranceTargetMode.All => VibranceTargets.FirstOrDefault(o => o.Mode == VibranceTargetMode.All),
                VibranceTargetMode.Specific => VibranceTargets.FirstOrDefault(o =>
                    o.Mode == VibranceTargetMode.Specific
                    && o.Monitor is not null
                    && MonitorMatchesIdentity(
                        profile.VibranceMonitorStableId, profile.VibranceMonitorDeviceName, o.Monitor)),
                _ => VibranceTargets.FirstOrDefault(o => o.Mode == VibranceTargetMode.SameAsResolution)
            };
        }

        Set(ref _selectedVibranceTarget, option, nameof(SelectedVibranceTarget));
        UpdateVibranceNotice();
    }

    /// <summary>Keeps a saved vibrance monitor pointing at the current identity of that monitor.</summary>
    private void MigrateVibranceMonitorIdentity(AppProfile profile)
    {
        if (profile.VibranceTargetMode != VibranceTargetMode.Specific)
            return;

        DisplayMonitor? monitor = ResolveMonitor(
            profile.VibranceMonitorStableId, profile.VibranceMonitorDeviceName, allowFallback: false);
        if (monitor is null)
            return;

        profile.VibranceMonitorDeviceName = monitor.DeviceName;
        if (!string.IsNullOrWhiteSpace(monitor.StableId))
            profile.VibranceMonitorStableId = monitor.StableId;
    }

    /// <summary>Warns when the chosen vibrance monitor is missing or not driven by the NVIDIA GPU.</summary>
    private void UpdateVibranceNotice()
    {
        if (SelectedProfile is null || !IsNvidiaAvailable)
        {
            VibranceMonitorNotice = string.Empty;
            return;
        }

        AppProfile model = SelectedProfile.GetModel();
        string? resolutionDevice = ResolveProfileMonitor(model, allowFallback: false)?.DeviceName;

        if (!TryResolveSaturationTargets(model, resolutionDevice, out var targets, out string error))
        {
            VibranceMonitorNotice = error;
            return;
        }

        var unsupported = targets
            .Where(t => !_displaySvc.SupportsVibrance(t.DeviceName))
            .Select(t => t.Label)
            .ToList();

        VibranceMonitorNotice = unsupported.Count == 0
            ? string.Empty
            : $"{string.Join(", ", unsupported)}: não está ligado à GPU NVIDIA — o Digital Vibrance não terá efeito.";
    }

    private void RunWithoutSelectionPersistence(Action action)
    {
        bool previous = _suppressSelectionPersistence;
        _suppressSelectionPersistence = true;
        try
        {
            action();
        }
        finally
        {
            _suppressSelectionPersistence = previous;
        }
    }

    private void RefreshMonitors()
    {
        AppLogger.Info("RefreshMonitors begin");
        Monitors.Clear();
        VibranceTargets.Clear();
        VibranceTargets.Add(new VibranceTargetOption { Mode = VibranceTargetMode.SameAsResolution });
        VibranceTargets.Add(new VibranceTargetOption { Mode = VibranceTargetMode.All });

        foreach (var m in _displaySvc.GetMonitors())
        {
            Monitors.Add(m);
            VibranceTargets.Add(new VibranceTargetOption { Mode = VibranceTargetMode.Specific, Monitor = m });
            AppLogger.Info(
                $"Monitor detected. Device={m.DeviceName}, StableId={m.StableId}, LegacyId={m.LegacyStableId}, " +
                $"Description={m.Description}, Size={m.Width}x{m.Height}, Primary={m.IsPrimary}");
        }
        AppLogger.Info($"RefreshMonitors complete. Count={Monitors.Count}");
    }

    private DisplayMonitor? ResolveProfileMonitor(ProfileViewModel? profile)
        => ResolveProfileMonitor(profile, allowFallback: true);

    private DisplayMonitor? ResolveProfileMonitor(ProfileViewModel? profile, bool allowFallback)
        => ResolveMonitor(profile?.TargetMonitorStableId, profile?.TargetMonitorDeviceName, allowFallback);

    private DisplayMonitor? ResolveProfileMonitor(AppProfile? profile, bool allowFallback)
        => ResolveMonitor(profile?.TargetMonitorStableId, profile?.TargetMonitorDeviceName, allowFallback);

    private DisplayMonitor? ResolveMonitor(string? stableId, string? deviceName, bool allowFallback)
    {
        if (!string.IsNullOrWhiteSpace(stableId))
        {
            var monitor = Monitors.FirstOrDefault(m => m.MatchesStableId(stableId));
            if (monitor is not null)
                return monitor;

            // A saved identity that matches nothing means that physical monitor is not connected.
            // Never fall back to the DISPLAYn name here: Windows may have handed that number to
            // a different monitor, which is how settings used to land on the wrong screen.
            return allowFallback
                ? Monitors.FirstOrDefault(m => m.IsPrimary) ?? Monitors.FirstOrDefault()
                : null;
        }

        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            var monitor = Monitors.FirstOrDefault(m => m.DeviceName.Equals(
                deviceName, StringComparison.OrdinalIgnoreCase));
            if (monitor is not null)
                return monitor;
        }

        return allowFallback
            ? Monitors.FirstOrDefault(m => m.IsPrimary) ?? Monitors.FirstOrDefault()
            : null;
    }

    private bool TryResolveProfileDeviceName(ProfileViewModel profile, out string? deviceName, out string error)
    {
        if (ProfileTargetsPrimary(profile.TargetMonitorStableId, profile.TargetMonitorDeviceName))
        {
            deviceName = null;
            error = string.Empty;
            return true;
        }

        DisplayMonitor? monitor = ResolveProfileMonitor(profile, allowFallback: false);
        if (monitor is null)
        {
            deviceName = null;
            error = "Monitor alvo salvo não encontrado. Use Redetectar e selecione o monitor novamente.";
            return false;
        }

        UpdateProfileMonitorIdentity(profile, monitor);
        deviceName = monitor.DeviceName;
        error = string.Empty;
        return true;
    }

    private bool TryResolveProfileDeviceName(AppProfile profile, out string? deviceName, out string error)
    {
        if (ProfileTargetsPrimary(profile.TargetMonitorStableId, profile.TargetMonitorDeviceName))
        {
            deviceName = null;
            error = string.Empty;
            return true;
        }

        DisplayMonitor? monitor = ResolveProfileMonitor(profile, allowFallback: false);
        if (monitor is null)
        {
            deviceName = null;
            error = "Monitor alvo salvo não encontrado. Use Redetectar e selecione o monitor novamente.";
            return false;
        }

        UpdateProfileMonitorIdentity(profile, monitor);
        deviceName = monitor.DeviceName;
        error = string.Empty;
        return true;
    }

    private static bool ProfileTargetsPrimary(string? stableId, string? deviceName)
        => string.IsNullOrWhiteSpace(stableId) && string.IsNullOrWhiteSpace(deviceName);

    private static bool MonitorMatchesProfile(ProfileViewModel profile, DisplayMonitor? monitor)
        => MonitorMatchesIdentity(profile.TargetMonitorStableId, profile.TargetMonitorDeviceName, monitor);

    private static bool MonitorMatchesIdentity(string? stableId, string? deviceName, DisplayMonitor? monitor)
    {
        if (monitor is null)
            return false;

        if (!string.IsNullOrWhiteSpace(stableId)
            && !string.IsNullOrWhiteSpace(monitor.StableId))
        {
            return monitor.MatchesStableId(stableId);
        }

        if (!string.IsNullOrWhiteSpace(deviceName))
            return monitor.DeviceName.Equals(deviceName, StringComparison.OrdinalIgnoreCase);

        return string.IsNullOrWhiteSpace(stableId) && monitor.IsPrimary;
    }

    private static void UpdateProfileMonitorIdentity(
        ProfileViewModel profile,
        DisplayMonitor? monitor,
        bool clearWhenNull = false)
    {
        if (monitor is null)
        {
            if (clearWhenNull)
            {
                profile.TargetMonitorDeviceName = null;
                profile.TargetMonitorStableId = null;
            }
            return;
        }

        profile.TargetMonitorDeviceName = monitor.DeviceName;
        if (!string.IsNullOrWhiteSpace(monitor.StableId))
            profile.TargetMonitorStableId = monitor.StableId;
    }

    private static void UpdateProfileMonitorIdentity(AppProfile profile, DisplayMonitor monitor)
    {
        profile.TargetMonitorDeviceName = monitor.DeviceName;
        if (!string.IsNullOrWhiteSpace(monitor.StableId))
            profile.TargetMonitorStableId = monitor.StableId;
    }

    /// <summary>
    /// Fills in the stable identity of profiles that predate it and migrates identities saved
    /// by older versions to the current (display-config based) format.
    /// </summary>
    private void BackfillMonitorStableIds()
    {
        bool changed = false;

        foreach (var profile in Profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.TargetMonitorStableId)
                && string.IsNullOrWhiteSpace(profile.TargetMonitorDeviceName))
            {
                // Targets the primary monitor; nothing to migrate.
            }
            else
            {
                DisplayMonitor? monitor = ResolveProfileMonitor(profile, allowFallback: false);
                if (monitor is not null
                    && !string.IsNullOrWhiteSpace(monitor.StableId)
                    && !monitor.StableId.Equals(profile.TargetMonitorStableId, StringComparison.OrdinalIgnoreCase))
                {
                    profile.TargetMonitorStableId = monitor.StableId;
                    profile.TargetMonitorDeviceName = monitor.DeviceName;
                    changed = true;
                }
            }

            AppProfile model = profile.GetModel();
            string? before = model.VibranceMonitorStableId;
            MigrateVibranceMonitorIdentity(model);
            changed |= !string.Equals(before, model.VibranceMonitorStableId, StringComparison.OrdinalIgnoreCase);
        }

        if (!changed)
            return;

        _config.Profiles = [.. Profiles.Select(p => p.GetModel())];
        _configSvc.Save(_config);
    }

    private void DetectAppliedState(ProfileViewModel? profile, string? deviceName)
    {
        if (profile is null)
        {
            SetAppliedState(resolutionApplied: false, saturationApplied: false, powerApplied: false);
            return;
        }

        bool resolutionApplied = IsPersistedResolutionActive(profile, deviceName)
            || IsResolutionProbablyActive(profile);

        bool saturationApplied = IsNvidiaAvailable
            && (IsPersistedSaturationActive(profile, deviceName)
                || IsSaturationProbablyActive(profile, deviceName));

        bool powerApplied = IsPowerPersistedFor(profile);

        SetAppliedState(resolutionApplied, saturationApplied, powerApplied);
    }

    private bool IsPersistedResolutionActive(ProfileViewModel profile, string? deviceName)
    {
        AppliedDisplayState state = _config.AppliedState;
        if (!state.ResolutionApplied || !PersistedStateMatchesProfile(state, profile, deviceName))
            return false;

        return profile.TargetResolution is not null
            && CurrentResolution?.Equals(profile.TargetResolution) == true;
    }

    private bool IsPersistedSaturationActive(ProfileViewModel profile, string? deviceName)
    {
        if (!IsNvidiaAvailable)
            return false;

        AppliedDisplayState state = _config.AppliedState;
        if (!state.SaturationApplied || !PersistedStateMatchesProfile(state, profile, deviceName))
            return false;

        if (!TryResolveSaturationTargets(profile.GetModel(), deviceName, out var targets, out _))
            return false;

        foreach (SaturationTarget target in targets)
        {
            if (_displaySvc.IsExtraSaturationActive(target.DeviceName))
                return true;

            SavedVibranceLevel? saved = FindSavedVibrance(state, target.DeviceName, target.StableId);
            int? currentRawLevel = _displaySvc.GetCurrentVibranceRawLevel(target.DeviceName);
            if (saved is null || currentRawLevel is null || currentRawLevel.Value != saved.RawLevel)
                return true;
        }

        return false;
    }

    private bool IsResolutionProbablyActive(ProfileViewModel profile)
    {
        if (profile.TargetResolution is null || CurrentResolution is null)
            return false;

        if (!CurrentResolution.Equals(profile.TargetResolution))
            return false;

        return profile.ExitResolution is not null && !CurrentResolution.Equals(profile.ExitResolution);
    }

    private bool IsSaturationProbablyActive(ProfileViewModel profile, string? deviceName)
    {
        if (!IsNvidiaAvailable)
            return false;

        int requestedVibrance = GetRequestedVibrance(profile);
        bool profileUsesSaturation = profile.VibranceEnabled || profile.ExtraSaturationEnabled;
        if (!profileUsesSaturation)
            return false;

        if (!TryResolveSaturationTargets(profile.GetModel(), deviceName, out var targets, out _))
            return false;

        foreach (SaturationTarget target in targets)
        {
            int? currentVibrance = _displaySvc.GetCurrentVibrance(target.DeviceName);
            if (currentVibrance is not null
                && Math.Abs(currentVibrance.Value - Math.Clamp(requestedVibrance, 0, 100)) <= 2)
            {
                return true;
            }

            if (profile.ExtraSaturationEnabled && _displaySvc.IsExtraSaturationActive(target.DeviceName))
                return true;
        }

        return false;
    }

    private static int GetRequestedVibrance(ProfileViewModel profile)
    {
        int baseVibrance = profile.VibranceEnabled ? profile.DigitalVibrance : 0;
        int extraVibrance = profile.ExtraSaturationEnabled ? profile.ExtraSaturation : 0;
        return Math.Clamp(baseVibrance + extraVibrance, 0, 100);
    }

    private static bool PersistedStateMatchesProfile(
        AppliedDisplayState state,
        ProfileViewModel profile,
        string? deviceName)
    {
        if (!string.IsNullOrWhiteSpace(state.ProfileId)
            && !state.ProfileId.Equals(profile.Id, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(state.TargetMonitorStableId)
            && !string.IsNullOrWhiteSpace(profile.TargetMonitorStableId))
        {
            return state.TargetMonitorStableId.Equals(profile.TargetMonitorStableId, StringComparison.OrdinalIgnoreCase);
        }

        string? effectiveDeviceName = deviceName ?? profile.TargetMonitorDeviceName;
        if (!string.IsNullOrWhiteSpace(state.TargetMonitorDeviceName)
            && !string.IsNullOrWhiteSpace(effectiveDeviceName))
        {
            return state.TargetMonitorDeviceName.Equals(effectiveDeviceName, StringComparison.OrdinalIgnoreCase);
        }

        return string.IsNullOrWhiteSpace(state.TargetMonitorStableId)
            && string.IsNullOrWhiteSpace(state.TargetMonitorDeviceName)
            && ProfileTargetsPrimary(profile.TargetMonitorStableId, profile.TargetMonitorDeviceName);
    }

    private DisplayResolution? GetResolutionRestoreTarget(ProfileViewModel profile)
    {
        if (profile.ExitResolution is not null)
            return profile.ExitResolution;

        return PersistedStateMatchesProfile(_config.AppliedState, profile, profile.TargetMonitorDeviceName)
            ? _config.AppliedState.OriginalResolution
            : null;
    }

    private void RememberResolutionApplied(ProfileViewModel profile, string? deviceName, DisplayResolution original)
    {
        AppliedDisplayState state = PrepareAppliedState(profile, deviceName);
        state.OriginalResolution ??= original;
        state.ResolutionApplied = true;
        state.UpdatedAt = DateTime.Now;
        _configSvc.Save(_config);
    }

    private void RememberSaturationApplied(
        ProfileViewModel profile,
        string? deviceName,
        IEnumerable<SavedVibranceLevel> originalLevels)
    {
        AppliedDisplayState state = PrepareAppliedState(profile, deviceName);

        // Keep the very first level seen for each monitor: that is the one to go back to.
        foreach (SavedVibranceLevel level in originalLevels)
        {
            if (FindSavedVibrance(state, level.DeviceName, level.StableId) is null)
                state.OriginalVibranceLevels.Add(level);
        }

        state.SaturationApplied = true;
        state.UpdatedAt = DateTime.Now;
        _configSvc.Save(_config);
    }

    private AppliedDisplayState PrepareAppliedState(ProfileViewModel profile, string? deviceName)
    {
        AppliedDisplayState state = _config.AppliedState;
        if (!PersistedStateMatchesProfile(state, profile, deviceName)
            || (!state.ResolutionApplied && !state.SaturationApplied))
        {
            // Only the display part is reset; a power plan that is active stays tracked.
            state.ProfileId = profile.Id;
            state.TargetMonitorDeviceName = deviceName;
            state.TargetMonitorStableId = profile.TargetMonitorStableId;
            state.OriginalResolution = null;
            state.OriginalVibranceLevels = [];
            state.ResolutionApplied = false;
            state.SaturationApplied = false;
        }

        return state;
    }

    private void ClearPersistedAppliedFlag(bool resolution = false, bool saturation = false)
    {
        AppliedDisplayState state = _config.AppliedState;

        if (resolution)
            state.ResolutionApplied = false;

        if (saturation)
        {
            state.SaturationApplied = false;
            state.OriginalVibranceLevels = [];
        }

        if (!state.ResolutionApplied && !state.SaturationApplied)
            _config.AppliedState = KeepOnlyPowerPlanState(state);

        _configSvc.Save(_config);
    }

    /// <summary>A fresh state that only carries over the active power plan bookkeeping.</summary>
    private static AppliedDisplayState KeepOnlyPowerPlanState(AppliedDisplayState previous)
        => new()
        {
            PowerPlanApplied = previous.PowerPlanApplied,
            PowerPlanProfileId = previous.PowerPlanProfileId,
            OriginalPowerPlanId = previous.OriginalPowerPlanId,
            UpdatedAt = previous.UpdatedAt
        };

    public void ClearPersistedAppliedState()
    {
        _config.AppliedState = new AppliedDisplayState();
        SetAppliedState(resolutionApplied: false, saturationApplied: false, powerApplied: false);
        _configSvc.Save(_config);
    }

    public void RestorePersistedAppliedState()
    {
        AppliedDisplayState state = _config.AppliedState;
        if (!state.ResolutionApplied && !state.SaturationApplied && !state.PowerPlanApplied)
            return;

        ProfileViewModel? profile = Profiles.FirstOrDefault(p =>
            !string.IsNullOrWhiteSpace(state.ProfileId)
            && p.Id.Equals(state.ProfileId, StringComparison.OrdinalIgnoreCase));

        DisplayMonitor? monitor = ResolveMonitor(
            state.TargetMonitorStableId,
            state.TargetMonitorDeviceName,
            allowFallback: false);
        string? deviceName = monitor?.DeviceName ?? state.TargetMonitorDeviceName;

        if (state.ResolutionApplied)
        {
            DisplayResolution? target = profile?.ExitResolution ?? state.OriginalResolution;
            if (target is not null)
                _displaySvc.RestoreResolution(deviceName, target);
        }

        if (state.SaturationApplied)
            RestorePersistedSaturation(state, profile, deviceName);

        if (state.PowerPlanApplied)
        {
            string? target = profile is not null && !string.IsNullOrWhiteSpace(profile.PowerPlanOnClose)
                ? profile.PowerPlanOnClose
                : state.OriginalPowerPlanId;

            if (!string.IsNullOrWhiteSpace(target) && _powerSvc.PlanExists(target))
                _powerSvc.SetActivePlan(target);
        }

        ClearPersistedAppliedState();
    }

    private void RestorePersistedSaturation(AppliedDisplayState state, ProfileViewModel? profile, string? deviceName)
    {
        if (!IsNvidiaAvailable)
        {
            _displaySvc.ResetExtraSaturation(deviceName);
            return;
        }

        if (state.OriginalVibranceLevels.Count > 0)
        {
            foreach (SavedVibranceLevel level in state.OriginalVibranceLevels)
            {
                string? device = ResolveMonitor(level.StableId, level.DeviceName, allowFallback: false)?.DeviceName
                                 ?? level.DeviceName;
                if (string.IsNullOrWhiteSpace(device))
                    continue;

                _displaySvc.RestoreVibranceLevel(device, level.RawLevel);
                _displaySvc.ResetExtraSaturation(device);
            }

            return;
        }

        // No recorded levels: fall back to the neutral level on the profile's vibrance monitor(s).
        if (profile is not null
            && TryResolveSaturationTargets(profile.GetModel(), deviceName, out var targets, out _))
        {
            foreach (SaturationTarget target in targets)
            {
                _displaySvc.SetVibrance(target.DeviceName, 0);
                _displaySvc.ResetExtraSaturation(target.DeviceName);
            }
        }
        else
        {
            _displaySvc.ResetExtraSaturation(deviceName);
        }
    }

    private void MarkResolutionApplied()
    {
        _resolutionApplied = true;
        RefreshAppliedState();
    }

    private void MarkSaturationApplied()
    {
        _saturationApplied = true;
        RefreshAppliedState();
    }

    private void MarkPowerApplied()
    {
        _powerApplied = true;
        RefreshAppliedState();
    }

    private void ClearAppliedState()
    {
        // Power plan bookkeeping survives: another running profile may still own the plan.
        _config.AppliedState = KeepOnlyPowerPlanState(_config.AppliedState);
        _configSvc.Save(_config);
        SetAppliedState(
            resolutionApplied: false,
            saturationApplied: false,
            powerApplied: SelectedProfile is not null && IsPowerPersistedFor(SelectedProfile));
    }

    private void SetAppliedState(bool resolutionApplied, bool saturationApplied, bool powerApplied)
    {
        _resolutionApplied = resolutionApplied;
        _saturationApplied = saturationApplied;
        _powerApplied = powerApplied;
        RefreshAppliedState();
    }

    private void RefreshAppliedState()
    {
        bool isApplied = _resolutionApplied || _saturationApplied || _powerApplied;
        if (_isApplied != isApplied)
        {
            _isApplied = isApplied;
            OnPropertyChanged(nameof(IsApplied));
            OnPropertyChanged(nameof(IsProfileEditable));
            OnPropertyChanged(nameof(ShowVibranceWarning));
        }

        OnPropertyChanged(nameof(IsResolutionEditable));
        OnPropertyChanged(nameof(IsSaturationEditable));
        OnPropertyChanged(nameof(IsMonitorSelectionEditable));
        OnPropertyChanged(nameof(IsPowerPlanEditable));
        OnPropertyChanged(nameof(IsPowerPlanSelectionEditable));

        RelayCommand.Refresh();
    }

    private void SyncResolutionSelectionsFromProfile()
    {
        Set(ref _selectedResolution,
            ResolveAvailableResolution(SelectedProfile?.TargetResolution),
            nameof(SelectedResolution));

        Set(ref _selectedExitResolution,
            ResolveAvailableResolution(SelectedProfile?.ExitResolution),
            nameof(SelectedExitResolution));
    }

    private DisplayResolution? ResolveAvailableResolution(DisplayResolution? resolution)
        => resolution is null
            ? null
            : AvailableResolutions.FirstOrDefault(r => r.Equals(resolution));

    private void RefreshResolutions(string? deviceName)
    {
        AppLogger.Info($"RefreshResolutions begin. Device={deviceName ?? "<primary>"}");
        AvailableResolutions.Clear();
        foreach (var r in _displaySvc.GetAvailableResolutions(deviceName))
            AvailableResolutions.Add(r);
        CurrentResolution = _displaySvc.GetCurrentResolution(deviceName);
        AppLogger.Info($"RefreshResolutions complete. Count={AvailableResolutions.Count}, Current={CurrentResolution}");
    }

    private void PersistConfig(bool? monitoringEnabled = null)
    {
        _config.Profiles              = [.. Profiles.Select(p => p.GetModel())];
        _config.MonitoringEnabled     = monitoringEnabled ?? IsMonitoring;
        _config.StartWithWindows        = _startWithWindows;
        _config.MinimizeToTray          = _minimizeToTray;
        _config.StartMinimized          = _startMinimized;
        _config.MonitorExeAlwaysEnabled = _monitorExeAlwaysEnabled;
        _config.CheckForUpdatesOnStartup = _checkForUpdatesOnStartup;
        _configSvc.Save(_config);
    }

    private static void ApplyStartWithWindows(bool enable)
    {
        const string keyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string valueName = "ResSync";
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
        if (key is null) return;
        if (enable)
        {
            string? exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (exe is not null) key.SetValue(valueName, $"\"{exe}\" --startup");
        }
        else
        {
            key.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }
}

