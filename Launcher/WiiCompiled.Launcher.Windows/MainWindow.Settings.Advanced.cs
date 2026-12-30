using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WiiCompiled.Setup.Common;

namespace WiiCompiled.Launcher.Windows;

public partial class MainWindow
{
    private bool _extendedSettingsLoading;
    private bool _extendedSettingsLoaded;
    private string? _extendedSettingsConfigPath;
    private bool _extendedSettingsLegacyPortable;
    private bool _graphicsSettingsDirty;
    private bool _gameplaySettingsDirty;
    private bool _controllerSettingsDirty;
    private bool _connectivitySettingsDirty;
    private RuntimeConfiguration.GraphicsSettings _originalGraphicsSettings = new();
    private RuntimeConfiguration.GameplaySettings _originalGameplaySettings = new();
    private RuntimeConfiguration.ControllerSettings _originalControllerSettings = new();
    private RuntimeConfiguration.ConnectivitySettings _originalConnectivitySettings = new();

    private bool HasExtendedSettingsChanges =>
        _graphicsSettingsDirty || _gameplaySettingsDirty || _controllerSettingsDirty || _connectivitySettingsDirty;

    private void LoadExtendedSettingsForCurrentInstall()
    {
        var configPath = RuntimeConfiguration.ResolveConfigPath(
            string.IsNullOrWhiteSpace(_installRoot) ? null : _installRoot);
        var legacyPortable = _portableDataRoot is not null;
        var legacyConfigKnown = !legacyPortable;
        string? legacyConfigReason = null;
        if (legacyPortable && RuntimeConfiguration.TryResolveLegacyPortableConfigPath(
                _installRoot, out var legacyConfigPath, out legacyConfigReason))
        {
            configPath = legacyConfigPath;
            legacyConfigKnown = true;
        }
        var editingBlocked = legacyPortable && !legacyConfigKnown;
        if (editingBlocked)
            configPath = string.Empty;
        var changedTarget = !string.Equals(_extendedSettingsConfigPath, configPath, StringComparison.OrdinalIgnoreCase)
            || _extendedSettingsLegacyPortable != editingBlocked;

        if (!changedTarget && _extendedSettingsLoaded)
        {
            ConfigPathText.Text = string.IsNullOrWhiteSpace(_extendedSettingsConfigPath)
                ? "Configuration path not verified for this installation."
                : _extendedSettingsConfigPath;
            return;
        }

        if (changedTarget && HasExtendedSettingsChanges)
        {
            var choice = MessageBox.Show(this,
                "The selected installation uses a different configuration file. Discard unsaved graphics, gameplay, controller and network edits and load the new installation's settings?",
                "Unsaved settings", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (choice != MessageBoxResult.Yes)
            {
                GraphicsSettingsStatus.Text = "Unsaved changes were kept. Save or discard them before loading another installation's settings.";
                return;
            }
        }

        _extendedSettingsLoading = true;
        try
        {
            _extendedSettingsConfigPath = configPath;
            _extendedSettingsLegacyPortable = editingBlocked;
            if (editingBlocked)
            {
                SetExtendedCardsEnabled(false);
                SetExtendedButtonsEnabled(false);
                var message = legacyConfigReason ?? "The legacy Config.toml location could not be identified. No configuration file was opened or created.";
                GraphicsSettingsStatus.Text = message;
                GameplaySettingsStatus.Text = message;
                ControllerSettingsStatus.Text = message;
                ConnectivitySettingsStatus.Text = message;
                _extendedSettingsLoaded = true;
                ClearExtendedDirtyState();
                return;
            }

            _originalGraphicsSettings = RuntimeConfiguration.ReadGraphicsSettings(configPath);
            _originalGameplaySettings = RuntimeConfiguration.ReadGameplaySettings(configPath);
            _originalControllerSettings = RuntimeConfiguration.ReadControllerSettings(configPath);
            _originalConnectivitySettings = RuntimeConfiguration.ReadConnectivitySettings(configPath);

            ApplyGraphicsSettings(_originalGraphicsSettings);
            ApplyGameplaySettings(_originalGameplaySettings);
            ApplyControllerSettings(_originalControllerSettings);
            ApplyConnectivitySettings(_originalConnectivitySettings);

            SetExtendedCardsEnabled(true);
            ClearExtendedDirtyState();
            var status = File.Exists(configPath)
                ? "Loaded the current runtime configuration. Edits remain in this page until saved. Saved values take effect on the next game launch."
                : "No Config.toml exists yet. Runtime defaults are shown; the file is created only when you save settings.";
            GraphicsSettingsStatus.Text = status;
            GameplaySettingsStatus.Text = status;
            ControllerSettingsStatus.Text = status;
            ConnectivitySettingsStatus.Text = status;
            ConfigPathText.Text = configPath;
            _extendedSettingsLoaded = true;
        }
        catch (Exception ex)
        {
            SetExtendedCardsEnabled(false);
            SetExtendedButtonsEnabled(false);
            var message = "Could not load settings: " + ex.Message;
            GraphicsSettingsStatus.Text = message;
            GameplaySettingsStatus.Text = message;
            ControllerSettingsStatus.Text = message;
            ConnectivitySettingsStatus.Text = message;
            Log("Could not load extended settings: " + ex);
            _extendedSettingsLoaded = false;
        }
        finally
        {
            _extendedSettingsLoading = false;
        }
    }

    private void SetExtendedCardsEnabled(bool enabled)
    {
        GraphicsSettingsCard.IsEnabled = enabled;
        GameplaySettingsCard.IsEnabled = enabled;
        ControllerSettingsCard.IsEnabled = enabled;
        ConnectivitySettingsCard.IsEnabled = enabled;
    }

    private void SetExtendedButtonsEnabled(bool enabled)
    {
        SaveGraphicsSettingsButton.IsEnabled = enabled && _graphicsSettingsDirty;
        DiscardGraphicsSettingsButton.IsEnabled = enabled && _graphicsSettingsDirty;
        SaveGameplaySettingsButton.IsEnabled = enabled && _gameplaySettingsDirty;
        DiscardGameplaySettingsButton.IsEnabled = enabled && _gameplaySettingsDirty;
        SaveControllerSettingsButton.IsEnabled = enabled && _controllerSettingsDirty;
        DiscardControllerSettingsButton.IsEnabled = enabled && _controllerSettingsDirty;
        SaveConnectivitySettingsButton.IsEnabled = enabled && _connectivitySettingsDirty;
        DiscardConnectivitySettingsButton.IsEnabled = enabled && _connectivitySettingsDirty;
    }

    private void ClearExtendedDirtyState()
    {
        _graphicsSettingsDirty = false;
        _gameplaySettingsDirty = false;
        _controllerSettingsDirty = false;
        _connectivitySettingsDirty = false;
        SetExtendedButtonsEnabled(!_extendedSettingsLegacyPortable);
    }

    private static string? SelectedTag(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString();

    private static void SelectTag(ComboBox combo, string value)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), value, StringComparison.Ordinal))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private void ApplyGraphicsSettings(RuntimeConfiguration.GraphicsSettings settings)
    {
        SelectTag(GraphicsDisplayModeCombo, settings.DisplayMode);
        SelectTag(GraphicsApiCombo, settings.GraphicsApi);
        SelectTag(GraphicsAspectRatioCombo, settings.AspectRatio);
        SelectTag(GraphicsResolutionCombo, settings.ResolutionMultiplier.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        SelectTag(GraphicsInterpolationCombo, settings.FrameInterpolationFps.ToString());
        GraphicsForceAspectCheckBox.IsChecked = settings.ForceAspect169;
        GraphicsVsyncCheckBox.IsChecked = settings.Vsync;
        GraphicsShowFpsCheckBox.IsChecked = settings.ShowFps;
        GraphicsSkipPipelinesCheckBox.IsChecked = settings.SkipUnreadyPipelines;
        GraphicsDisableCopyFilterCheckBox.IsChecked = settings.DisableCopyFilter;
        GraphicsDisableBloomCheckBox.IsChecked = settings.DisableBloom;
        GraphicsGxWorkerCheckBox.IsChecked = settings.GxWorker;
        GraphicsTextureReplacementsCheckBox.IsChecked = settings.TextureReplacements;
        GraphicsTextureDumpsCheckBox.IsChecked = settings.TextureDumps;
    }

    private void ApplyGameplaySettings(RuntimeConfiguration.GameplaySettings settings)
    {
        SelectTag(GameplayLanguageCombo, settings.Language);
        SelectTag(GameplayMyStuffCombo, settings.MyStuffMode.ToString());
        GameplaySeparateSaveCheckBox.IsChecked = settings.SeparateRetroSave;
    }

    private void ApplyControllerSettings(RuntimeConfiguration.ControllerSettings settings)
    {
        ControllerRumbleCheckBox.IsChecked = settings.Rumble;
        ControllerWiiRumbleCheckBox.IsChecked = settings.WiiRumble;
        ControllerWiiRemotesCheckBox.IsChecked = settings.WiiRemotes;
        ControllerWiiAutoPairCheckBox.IsChecked = settings.WiiAutoPair;
        SelectTag(ControllerSensorBarCombo, settings.WiiSensorBarAbove ? "above" : "below");
        ControllerSensitivitySlider.Value = settings.WiiIrSensitivity;
        ControllerSpeakerVolumeSlider.Value = settings.WiiSpeakerVolume;
        UpdateControllerSliderLabels();
    }

    private void ApplyConnectivitySettings(RuntimeConfiguration.ConnectivitySettings settings)
    {
        NetworkEnabledCheckBox.IsChecked = settings.NetworkEnabled;
        DiscordPresenceCheckBox.IsChecked = settings.DiscordPresenceEnabled;
    }

    private void ExtendedOption_Changed(object sender, RoutedEventArgs e) => MarkExtendedSettingsDirty(sender);
    private void ExtendedSelection_Changed(object sender, SelectionChangedEventArgs e) => MarkExtendedSettingsDirty(sender);

    private void ExtendedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_extendedSettingsLoading || !IsInitialized) return;
        UpdateControllerSliderLabels();
        MarkExtendedSettingsDirty(sender);
    }

    private void UpdateControllerSliderLabels()
    {
        ControllerSensitivityValue.Text = Math.Round(ControllerSensitivitySlider.Value).ToString();
        ControllerSpeakerVolumeValue.Text = Math.Round(ControllerSpeakerVolumeSlider.Value).ToString();
    }

    private void MarkExtendedSettingsDirty(object sender)
    {
        if (_extendedSettingsLoading || !IsInitialized) return;
        var name = (sender as FrameworkElement)?.Name ?? string.Empty;
        if (name.StartsWith("Graphics", StringComparison.Ordinal))
        {
            _graphicsSettingsDirty = true;
            SaveGraphicsSettingsButton.IsEnabled = true;
            DiscardGraphicsSettingsButton.IsEnabled = true;
            GraphicsSettingsStatus.Text = "Unsaved graphics changes. Save to Config.toml or discard to restore the loaded values.";
        }
        else if (name.StartsWith("Gameplay", StringComparison.Ordinal))
        {
            _gameplaySettingsDirty = true;
            SaveGameplaySettingsButton.IsEnabled = true;
            DiscardGameplaySettingsButton.IsEnabled = true;
            GameplaySettingsStatus.Text = "Unsaved gameplay changes. Save to Config.toml or discard to restore the loaded values.";
        }
        else if (name.StartsWith("Controller", StringComparison.Ordinal))
        {
            _controllerSettingsDirty = true;
            SaveControllerSettingsButton.IsEnabled = true;
            DiscardControllerSettingsButton.IsEnabled = true;
            ControllerSettingsStatus.Text = "Unsaved controller changes. Device discovery and remapping still happen in-game.";
        }
        else if (name.StartsWith("Network", StringComparison.Ordinal) || name.StartsWith("Discord", StringComparison.Ordinal))
        {
            _connectivitySettingsDirty = true;
            SaveConnectivitySettingsButton.IsEnabled = true;
            DiscardConnectivitySettingsButton.IsEnabled = true;
            ConnectivitySettingsStatus.Text = "Unsaved network changes. Save to Config.toml or discard to restore the loaded values.";
        }
    }

    private bool CanSaveExtendedSettings() =>
        !_extendedSettingsLegacyPortable && !string.IsNullOrWhiteSpace(_extendedSettingsConfigPath);

    private void SaveGraphicsSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!CanSaveExtendedSettings()) return;
        var settings = new RuntimeConfiguration.GraphicsSettings(
            SelectedTag(GraphicsDisplayModeCombo) ?? "windowed",
            SelectedTag(GraphicsApiCombo) ?? "auto",
            SelectedTag(GraphicsAspectRatioCombo) ?? "auto",
            float.Parse(SelectedTag(GraphicsResolutionCombo) ?? "1", System.Globalization.CultureInfo.InvariantCulture),
            uint.Parse(SelectedTag(GraphicsInterpolationCombo) ?? "0", System.Globalization.CultureInfo.InvariantCulture),
            GraphicsForceAspectCheckBox.IsChecked == true,
            GraphicsVsyncCheckBox.IsChecked == true,
            GraphicsShowFpsCheckBox.IsChecked == true,
            GraphicsSkipPipelinesCheckBox.IsChecked == true,
            GraphicsDisableCopyFilterCheckBox.IsChecked == true,
            GraphicsDisableBloomCheckBox.IsChecked == true,
            GraphicsGxWorkerCheckBox.IsChecked == true,
            GraphicsTextureReplacementsCheckBox.IsChecked == true,
            GraphicsTextureDumpsCheckBox.IsChecked == true);
        if (!RuntimeConfiguration.TrySaveGraphicsSettings(_extendedSettingsConfigPath!, settings, out var error))
        {
            ShowExtendedSaveFailure("Graphics", error);
            return;
        }
        _originalGraphicsSettings = settings;
        _graphicsSettingsDirty = false;
        SetExtendedButtonsEnabled(true);
        GraphicsSettingsStatus.Text = "Graphics settings saved safely. Restart the game for all changes to take effect.";
        ConfigPathText.Text = _extendedSettingsConfigPath;
        Log("Saved graphics settings to " + _extendedSettingsConfigPath);
    }

    private void DiscardGraphicsSettings_Click(object sender, RoutedEventArgs e)
    {
        _extendedSettingsLoading = true;
        try { ApplyGraphicsSettings(_originalGraphicsSettings); _graphicsSettingsDirty = false; SetExtendedButtonsEnabled(true); GraphicsSettingsStatus.Text = "Unsaved graphics changes discarded."; }
        finally { _extendedSettingsLoading = false; }
    }

    private void SaveGameplaySettings_Click(object sender, RoutedEventArgs e)
    {
        if (!CanSaveExtendedSettings()) return;
        var settings = new RuntimeConfiguration.GameplaySettings(
            SelectedTag(GameplayLanguageCombo) ?? "en",
            uint.Parse(SelectedTag(GameplayMyStuffCombo) ?? "0", System.Globalization.CultureInfo.InvariantCulture),
            GameplaySeparateSaveCheckBox.IsChecked == true);
        if (!RuntimeConfiguration.TrySaveGameplaySettings(_extendedSettingsConfigPath!, settings, out var error))
        {
            ShowExtendedSaveFailure("Gameplay", error);
            return;
        }
        _originalGameplaySettings = settings;
        _gameplaySettingsDirty = false;
        SetExtendedButtonsEnabled(true);
        GameplaySettingsStatus.Text = "Gameplay settings saved safely. Restart the game for changes to take effect.";
        ConfigPathText.Text = _extendedSettingsConfigPath;
        Log("Saved gameplay settings to " + _extendedSettingsConfigPath);
    }

    private void DiscardGameplaySettings_Click(object sender, RoutedEventArgs e)
    {
        _extendedSettingsLoading = true;
        try { ApplyGameplaySettings(_originalGameplaySettings); _gameplaySettingsDirty = false; SetExtendedButtonsEnabled(true); GameplaySettingsStatus.Text = "Unsaved gameplay changes discarded."; }
        finally { _extendedSettingsLoading = false; }
    }

    private void SaveControllerSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!CanSaveExtendedSettings()) return;
        var settings = new RuntimeConfiguration.ControllerSettings(
            ControllerRumbleCheckBox.IsChecked == true,
            ControllerWiiRemotesCheckBox.IsChecked == true,
            ControllerWiiAutoPairCheckBox.IsChecked == true,
            SelectedTag(ControllerSensorBarCombo) == "above",
            (int)Math.Round(ControllerSensitivitySlider.Value),
            (int)Math.Round(ControllerSpeakerVolumeSlider.Value),
            ControllerWiiRumbleCheckBox.IsChecked == true);
        if (!RuntimeConfiguration.TrySaveControllerSettings(_extendedSettingsConfigPath!, settings, out var error))
        {
            ShowExtendedSaveFailure("Controller", error);
            return;
        }
        _originalControllerSettings = settings;
        _controllerSettingsDirty = false;
        SetExtendedButtonsEnabled(true);
        ControllerSettingsStatus.Text = "Controller preferences saved. Wii Remote settings take effect on the next game launch; live detection and remapping remain in-game.";
        ConfigPathText.Text = _extendedSettingsConfigPath;
        Log("Saved controller settings to " + _extendedSettingsConfigPath);
    }

    private void DiscardControllerSettings_Click(object sender, RoutedEventArgs e)
    {
        _extendedSettingsLoading = true;
        try { ApplyControllerSettings(_originalControllerSettings); _controllerSettingsDirty = false; SetExtendedButtonsEnabled(true); ControllerSettingsStatus.Text = "Unsaved controller changes discarded."; }
        finally { _extendedSettingsLoading = false; }
    }

    private void SaveConnectivitySettings_Click(object sender, RoutedEventArgs e)
    {
        if (!CanSaveExtendedSettings()) return;
        var settings = new RuntimeConfiguration.ConnectivitySettings(
            NetworkEnabledCheckBox.IsChecked == true,
            DiscordPresenceCheckBox.IsChecked == true);
        if (!RuntimeConfiguration.TrySaveConnectivitySettings(_extendedSettingsConfigPath!, settings, out var error))
        {
            ShowExtendedSaveFailure("Network", error);
            return;
        }
        _originalConnectivitySettings = settings;
        _connectivitySettingsDirty = false;
        SetExtendedButtonsEnabled(true);
        ConnectivitySettingsStatus.Text = "Network and Discord preferences saved safely. They take effect on the next game launch.";
        ConfigPathText.Text = _extendedSettingsConfigPath;
        Log("Saved network settings to " + _extendedSettingsConfigPath);
    }

    private void DiscardConnectivitySettings_Click(object sender, RoutedEventArgs e)
    {
        _extendedSettingsLoading = true;
        try { ApplyConnectivitySettings(_originalConnectivitySettings); _connectivitySettingsDirty = false; SetExtendedButtonsEnabled(true); ConnectivitySettingsStatus.Text = "Unsaved network changes discarded."; }
        finally { _extendedSettingsLoading = false; }
    }

    private void ShowExtendedSaveFailure(string category, string? error)
    {
        var detail = error ?? "Unknown configuration error.";
        var message = $"The {category.ToLowerInvariant()} settings could not be saved. Your edits remain on screen. The existing configuration was not replaced if validation or writing failed.\n\n{detail}";
        Log("Could not save " + category.ToLowerInvariant() + " settings: " + detail);
        MessageBox.Show(this, message, category + " settings not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
        switch (category)
        {
            case "Graphics": GraphicsSettingsStatus.Text = "Save failed. Your edits are still on screen: " + detail; break;
            case "Gameplay": GameplaySettingsStatus.Text = "Save failed. Your edits are still on screen: " + detail; break;
            case "Controller": ControllerSettingsStatus.Text = "Save failed. Your edits are still on screen: " + detail; break;
            default: ConnectivitySettingsStatus.Text = "Save failed. Your edits are still on screen: " + detail; break;
        }
    }
}
